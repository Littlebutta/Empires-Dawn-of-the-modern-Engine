using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Effects;
using OpenEDMW.Assets.Models;

namespace OpenEDMW.Client;

/// <summary>
/// Plays the game's own effects (<c>effects/*.edf</c>) as the effect files describe them: each node
/// lives its life, places or sends out copies of its children in bursts, and draws its picture or
/// model growing, fading and changing colour from birth to death. Effect space is the game's (x
/// east, y north, z up) in tiles, times the scale the unit file gives. Only what is seen is kept
/// here; nothing of it touches the simulation.
/// </summary>
public partial class TerrainView
{
    /// <summary>Copies (live nodes) kept at once; new copies past this are dropped.</summary>
    private const int MaxEffectCopies = 6000;

    /// <summary>Pictures drawn at once; copies past this live on unseen.</summary>
    private const int MaxEffectSprites = 1400;

    /// <summary>Models (chunks, gibs, props) drawn at once.</summary>
    private const int MaxEffectModels = 160;

    /// <summary>How far from the view centre, in tiles, repeating effects still start (one-off effects always do).</summary>
    private const float EffectReach = 70f;

    /// <summary>
    /// Out of view, a puff that sends out nothing is stepped once in this many frames, with the time
    /// it waited (a power of two). A late match with eight players had 2,000 puffs alive, three in
    /// four out of view, and stepping each of them every frame was its largest cost.
    /// </summary>
    private const int UnseenStepEvery = 4;

    /// <summary>Reads an effect by its name (no folder or extension); null when the install has none. Set by the host.</summary>
    public Func<string, EffectDefinition?>? EffectFileLookup { get; set; }

    private sealed class EffectCopy
    {
        public required EffectNode Node { get; init; }

        /// <summary>Share of its file's lifetimes the copy and its children live (below 1 for small bursts).</summary>
        public float LifeShare { get; init; } = 1f;

        /// <summary>A prop that stands still (a building's barrels and crates): placed once, it does not move, fade or shrink.</summary>
        public bool Still { get; init; }

        /// <summary>
        /// Part of the atomic bomb's cloud, which climbs, spreads and swells by <see cref="TowerReach"/>.
        /// </summary>
        public bool Towering { get; init; }

        /// <summary>Turn of the copy in the world: its parent's times its own turn, tilt and roll.</summary>
        public Basis Frame { get; set; }

        public float Scale { get; init; }

        /// <summary>Where it was born, in the world.</summary>
        public Vector3 Origin { get; set; }

        public Vector3 Velocity { get; set; }

        /// <summary>How far its speed has carried it.</summary>
        public Vector3 Drift { get; set; }

        public float Age { get; set; }

        public float Life { get; init; }

        public float NextBurst { get; set; }

        public float Seed { get; init; }

        public EffectSprite? Sprite { get; set; }

        public EffectModel? Model { get; set; }

        /// <summary>A flat picture lies on the ground at this height instead of floating.</summary>
        public bool Flat { get; init; }

        public Vector3 Position { get; set; }

        /// <summary>True once its sound (if it has one) has played.</summary>
        public bool Sounded { get; set; }

        /// <summary>The loop that started it (0 for none); a copy that lives for ever dies with its loop.</summary>
        public int Loop { get; init; }

        /// <summary>
        /// True when its last step found it out of the camera's view and it sends out nothing of its
        /// own (a puff of smoke, a spark): it is then stepped only every <see cref="UnseenStepEvery"/> frames.
        /// </summary>
        public bool Unseen { get; set; }

        /// <summary>Time it has not been stepped for while it waited its turn out of view.</summary>
        public float Owed { get; set; }

        /// <summary>Which of the <see cref="UnseenStepEvery"/> frames it is stepped on while unseen.</summary>
        public int Slot { get; init; }
    }

    private sealed class EffectSprite
    {
        public required MeshInstance3D Node { get; init; }

        public required StandardMaterial3D Material { get; init; }

        public bool InUse { get; set; }

        /// <summary>What <see cref="Node"/>'s visibility was last set to (each set crosses into the engine).</summary>
        public bool Shown { get; set; }

        /// <summary>True when the picture is laid over by its alpha (darkens at night); false when added (glows, fire).</summary>
        public bool Mixed { get; set; }

        /// <summary>The colour last given to the material, so an unchanged one is not sent again.</summary>
        public Color Tint { get; set; }

        public void Show(bool shown)
        {
            if (Shown != shown)
            {
                Shown = shown;
                Node.Visible = shown;
            }
        }
    }

    private sealed class EffectModel
    {
        public required Node3D Node { get; init; }

        public required string Key { get; init; }

        public bool InUse { get; set; }

        /// <summary>What <see cref="Node"/>'s visibility was last set to (each set crosses into the engine).</summary>
        public bool Shown { get; set; }

        public void Show(bool shown)
        {
            if (Shown != shown)
            {
                Shown = shown;
                Node.Visible = shown;
            }
        }
    }

    /// <summary>An effect that starts again and again at one place until stopped.</summary>
    private sealed class EffectLoop
    {
        public required string Name { get; init; }

        /// <summary>When set, only the root's child of this name is sent out each time (a storm's rain without its rainbow).</summary>
        public string? Part { get; init; }

        /// <summary>When set, children of this name are left out (a storm's rain without the splashes on the ground).</summary>
        public string? Skip { get; init; }

        public Vector3 At { get; set; }

        public Basis Facing { get; set; }

        public float Scale { get; init; }

        public float Every { get; init; }

        /// <summary>A loop of still props, placed once (see <see cref="IsStillProp"/>).</summary>
        public bool Still { get; init; }

        public float Next { get; set; }

        /// <summary>Times the loop has sent its effect out; only the first burst is heard.</summary>
        public int Bursts { get; set; }

        /// <summary>True when even the first burst stays quiet (the unit's loop was heard a moment ago).</summary>
        public bool Silent { get; init; }
    }

    private readonly List<EffectCopy> _effectCopies = new();
    private readonly List<EffectCopy> _effectBorn = new();
    private readonly List<EffectCopy> _effectBornSwap = new();
    private readonly List<EffectSprite> _effectSprites = new();

    /// <summary>Pictures not in use, ready to be taken (a scan of all 1,400 for a free one took 9% of a busy frame).</summary>
    private readonly Stack<EffectSprite> _freeSprites = new();

    /// <summary>Effect models not in use, by model and picture.</summary>
    private readonly Dictionary<string, Stack<EffectModel>> _freeModels = new(StringComparer.Ordinal);
    private readonly List<EffectModel> _effectModels = new();
    private readonly Dictionary<string, EffectDefinition?> _effectFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(ArrayMesh Mesh, Transform3D Local)>?> _effectModelMeshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, EffectLoop> _effectLoops = new();
    private readonly Random _effectRandom = new(20031021);
    private Node3D? _effectRoot;
    private int _nextEffectLoop = 1;
    private float _effectClock;
    private int _effectFrame;
    private int _nextEffectSlot;

    /// <summary>Effects started since the match began, by name; for the automated checks.</summary>
    private readonly Dictionary<string, int> _effectsPlayed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Blood nodes not started because "Show Red Blood" is off, and blood nodes started, for the checks.</summary>
    private int _bloodLeftOut;
    private int _bloodShown;

    /// <summary>The effect file by name, read once; null when the install has none.</summary>
    private EffectDefinition? EffectFile(string name)
    {
        if (!_effectFiles.TryGetValue(name, out EffectDefinition? effect))
        {
            effect = EffectFileLookup?.Invoke(name);
            _effectFiles[name] = effect;
        }

        return effect;
    }

    /// <summary>
    /// Plays an effect once. <paramref name="facing"/> turns effect space into the world (its up is the
    /// effect's z); <paramref name="scale"/> is the unit file's scale. False when there is no such effect.
    /// </summary>
    private bool PlayEffect(string name, Vector3 at, Basis facing, float scale, float lifeShare = 1f)
    {
        EffectDefinition? effect = EffectFile(name);
        if (effect?.Root is null || scale <= 0f)
        {
            return false;
        }

        _effectsPlayed[name] = _effectsPlayed.TryGetValue(name, out int count) ? count + 1 : 1;
        bool towering = Array.IndexOf(NukeEffects, name.ToLowerInvariant()) >= 0;
        if (!towering && !NearView(at) && IsBrief(effect.Root))
        {
            // Out of sight and gone before the camera could get there (a puff of dust, falling
            // leaves, a muzzle flash): every woodcutter and gun of a big match made thousands of
            // these, which took the effects 18 ms a frame with 16 players.
            return true;
        }

        Spawn(effect.Root, at, facing.Orthonormalized(), scale, Vector3.Zero, 0, lifeShare, towering: towering);
        return true;
    }

    /// <summary>Longest an effect may run, in milliseconds, to be left out when it plays out of view.</summary>
    private const int BriefEffectMs = 10_000;

    /// <summary>True when no part of an effect lives longer than <see cref="BriefEffectMs"/> (nor for ever).</summary>
    private static bool IsBrief(EffectNode node)
    {
        if (node.LifeMs <= 0 || node.LifeMs + node.ExtraLifeMs > BriefEffectMs)
        {
            return false;
        }

        foreach (EffectNode child in node.Children)
        {
            if (!IsBrief(child))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The first child of an effect's root with this name, or null.</summary>
    private static EffectNode? PartOf(EffectNode root, string part) =>
        root.Children.Find(child => string.Equals(child.Name, part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Starts an effect that plays again each time its root has run its course; returns a handle for <see cref="StopEffectLoop"/>, 0 when there is no such effect.</summary>
    private int StartEffectLoop(string name, Vector3 at, Basis facing, float scale, bool silent = false, string? part = null, string? skip = null)
    {
        EffectDefinition? effect = EffectFile(name);
        if (effect?.Root is null || (part is not null && PartOf(effect.Root, part) is null))
        {
            return 0;
        }

        EffectNode root = part is null ? effect.Root : PartOf(effect.Root, part)!;
        // A root that lives for ever (a building's ground decal) is placed once and stays while the
        // loop does. A lone picture (a wake, a puff of wheel dust) is laid down every burst period;
        // a root with children starts anew once its life (or its burst period) has passed.
        float every = root.LifeMs <= 0 && root.ExtraLifeMs <= 0 ? float.PositiveInfinity
            : root.Children.Count == 0 ? Math.Max(0.2f, root.PeriodMs / 1000f)
            : Math.Max(0.25f, Math.Max(root.LifeMs, root.PeriodMs) / 1000f);
        bool still = IsStillProp(name);
        if (still)
        {
            // A building's barrels and crates are put down once and stay where they are.
            every = float.PositiveInfinity;
        }

        int handle = _nextEffectLoop++;
        _effectsPlayed[name] = _effectsPlayed.TryGetValue(name, out int count) ? count + 1 : 1;
        _effectLoops[handle] = new EffectLoop { Name = name, Part = part, At = at, Facing = facing.Orthonormalized(), Scale = scale, Every = every, Next = _effectClock, Silent = silent, Still = still, Skip = skip };
        return handle;
    }

    private void StopEffectLoop(int handle) => _effectLoops.Remove(handle);

    /// <summary>Moves a loop with the unit it belongs to; what it already sent out stays where it was born.</summary>
    private void MoveEffectLoop(int handle, Vector3 at, Basis facing)
    {
        if (_effectLoops.TryGetValue(handle, out EffectLoop? loop))
        {
            loop.At = at;
            loop.Facing = facing.Orthonormalized();
        }
    }

    /// <summary>
    /// Moves a loop and everything it has placed with the thing that carries it: the flags and
    /// barrels of a wagon ride along and turn with it.
    /// </summary>
    private void CarryEffectLoop(int handle, Vector3 at, Basis facing)
    {
        if (!_effectLoops.TryGetValue(handle, out EffectLoop? loop))
        {
            return;
        }

        Basis turned = facing.Orthonormalized();
        if (loop.At.IsEqualApprox(at) && loop.Facing.IsEqualApprox(turned))
        {
            return;
        }

        Basis turn = turned * loop.Facing.Inverse();
        foreach (List<EffectCopy> copies in new[] { _effectCopies, _effectBorn })
        {
            foreach (EffectCopy copy in copies)
            {
                if (copy.Loop == handle)
                {
                    copy.Origin = at + (turn * (copy.Origin - loop.At));
                    copy.Frame = turn * copy.Frame;
                }
            }
        }

        loop.At = at;
        loop.Facing = turned;
    }

    /// <summary>
    /// How much further the atomic bomb's cloud climbs, spreads and swells than its file's numbers
    /// alone give: the square root of each puff's drag (1.9 for the cap). The numbers alone left a low
    /// dark puff under the flash (Devin: "only the light shows up"); the drag in full sent the cap
    /// some 20 tiles up, out of the view. MY READING: about 11 tiles high and 8 across for the B-29's bomb.
    /// </summary>
    private static float TowerReach(bool towering, EffectNode node) => towering && node.Drag > 1f ? MathF.Sqrt(node.Drag) : 1f;

    /// <summary>Starts one copy of a node and, through its bursts, its children.</summary>
    private void Spawn(EffectNode node, Vector3 parentAt, Basis parentFrame, float scale, Vector3 velocity, int loop, float lifeShare = 1f, bool still = false, bool towering = false)
    {
        if (node.Blood && !GameSettings.ShowBlood)
        {
            // "Show Red Blood" off: as in the original, a node marked as blood is not started, so
            // neither is anything it would send out.
            _bloodLeftOut++;
            return;
        }

        // Lasting loops (chimney smoke, fires, wakes) stop at the cap; a one-off blast (a shell, the
        // atomic bomb's mushroom cloud) may go past it, so that a busy map never swallows it.
        if (_effectCopies.Count + _effectBorn.Count >= (loop > 0 ? MaxEffectCopies : MaxEffectCopies * 2))
        {
            return;
        }

        if (node.Blood)
        {
            _bloodShown++;
        }

        Basis frame = parentFrame * new Basis(Vector3.Up, node.Turn) * new Basis(Vector3.Right, node.Tilt) * new Basis(Vector3.Back, node.Roll);
        // The atomic cloud's puffs stand as far apart as they climb, so its cap spreads with its height.
        Vector3 offset = parentFrame * FromEffectSpace(node.Offset) * scale * TowerReach(towering, node);
        float life = (node.LifeMs + (node.ExtraLifeMs * (float)_effectRandom.NextDouble())) / 1000f;
        if (life <= 0f)
        {
            // A life of 0 is for ever: as long as the loop that placed it, or a while when played once.
            life = loop > 0 ? float.PositiveInfinity : 20f;
        }

        life *= lifeShare;
        if (still)
        {
            life = float.PositiveInfinity;
            velocity = Vector3.Zero;
        }

        string texture = node.TextureName;
        var copy = new EffectCopy
        {
            Node = node,
            Frame = frame,
            Scale = scale,
            Origin = parentAt + offset,
            Velocity = velocity,
            Age = -node.DelayMs / 1000f,
            Life = Math.Max(0.001f, life),
            LifeShare = lifeShare,
            Still = still,
            Towering = towering,
            Loop = loop,
            Slot = _nextEffectSlot++ & (UnseenStepEvery - 1),
            Seed = (float)_effectRandom.NextDouble(),
            Flat = LiesFlat(node, texture),
        };
        copy.Position = copy.Origin;
        _effectBorn.Add(copy);
    }

    /// <summary>
    /// The game's ambient props ("amb_xbarrel_06", "amb_xStackCrates_06" and the like, on docks,
    /// stables and settlements): models of barrels, boxes and crates that stand still by a building.
    /// Their files read like sparks (a speed, a short life, a fade), which made them float off and
    /// come back over and over (Devin), so they are put down once instead.
    /// </summary>
    private static bool IsStillProp(string effectName) =>
        effectName.StartsWith("amb_x", StringComparison.OrdinalIgnoreCase)
        && (effectName.Contains("barrel", StringComparison.OrdinalIgnoreCase) || effectName.Contains("box", StringComparison.OrdinalIgnoreCase)
            || effectName.Contains("crate", StringComparison.OrdinalIgnoreCase) || effectName.Contains("sack", StringComparison.OrdinalIgnoreCase)
            || effectName.Contains("hay", StringComparison.OrdinalIgnoreCase) || effectName.Contains("log", StringComparison.OrdinalIgnoreCase)
            || effectName.Contains("stack", StringComparison.OrdinalIgnoreCase) || effectName.Contains("pile", StringComparison.OrdinalIgnoreCase));

    /// <summary>Game (x, y, z up) to Godot (x, y up, -z).</summary>
    private static Vector3 FromEffectSpace((float X, float Y, float Z) value) => new(value.X, value.Z, -value.Y);

    /// <summary>
    /// Whether a node's picture lies flat: the file's ground mode says so for craters, blast rings, the
    /// glow an explosion leaves on the ground, wakes and the like (an explosion's 2-second glow stood
    /// in the air as a ball before, which read as the blast glowing far too long: Devin), and a picture
    /// the file turns to the camera never does (a cannon's muzzle flash). The rest, turned by their own
    /// angles, and files that do not say, go by the picture's name as before.
    /// </summary>
    private static bool LiesFlat(EffectNode node, string texture)
    {
        if (node.GroundMode > 0)
        {
            return true;
        }

        if (node.GroundMode == 0 && node.Facing == 2)
        {
            return false;
        }

        // The ground pictures under buildings are "Grass Tuft Base" nodes; the USA wonder's picture
        // is spelt "Gounding", so it is known by its node as well as by its name.
        return IsFlatPicture(texture) || node.Name.Contains("Tuft Base", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Pictures that lie on the ground: craters, blast rings, scorch marks, ripples, wakes, prints.</summary>
    private static bool IsFlatPicture(string texture)
    {
        if (texture.Length == 0)
        {
            return false;
        }

        string name = texture.ToLowerInvariant();
        foreach (string part in FlatPictureNames)
        {
            if (name.Contains(part, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] FlatPictureNames =
    {
        "crater", "blastwave", "blast wave", "tread", "print", "blood", "ripple", "wake", "scorch", "grounding", "gounding", "earthglow",
        "cracked", "oilslick", "oil slick", "shadow", "rubble", "dirtpile", "decal", "ring", "puddle", "pool", "burnmark", "burn mark",
    };

    private readonly Dictionary<string, bool> _effectAlpha = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when a picture has an alpha channel (some see-through pixels), read once per picture.</summary>
    private bool HasAlpha(string name, Texture2D picture)
    {
        if (!_effectAlpha.TryGetValue(name, out bool alpha))
        {
            // The game's textures all load as RGBA; one with no alpha of its own is opaque everywhere.
            alpha = picture.GetImage() is not { } image || image.DetectAlpha() != Image.AlphaMode.None;
            _effectAlpha[name] = alpha;
        }

        return alpha;
    }

    /// <summary>Moves every effect on: ages copies, starts their bursts, moves and draws them, restarts loops.</summary>
    private void StepEffects(float delta)
    {
        _effectClock += delta;
        StepNukeFlashes(delta);
        foreach ((int handle, EffectLoop loop) in _effectLoops)
        {
            if (loop.Next <= _effectClock)
            {
                bool near = NearView(loop.At);
                if (!near && float.IsPositiveInfinity(loop.Every) && loop.Bursts == 0)
                {
                    // Something placed once waits until it is in view.
                    continue;
                }

                loop.Next = _effectClock + loop.Every;
                EffectDefinition? effect = EffectFile(loop.Name);
                EffectNode? sent = effect?.Root is null ? null : loop.Part is null ? effect.Root : PartOf(effect.Root, loop.Part);
                if (sent is not null && near)
                {
                    loop.Bursts++;
                    Spawn(sent, loop.At, loop.Facing, loop.Scale, Vector3.Zero, handle, 1f, loop.Still);
                }
            }
        }

        Vector3 camera = _camera?.GlobalPosition ?? Vector3.Zero;
        _effectFrame++;
        for (int i = 0; i < _effectCopies.Count; i++)
        {
            EffectCopy copy = _effectCopies[i];
            float step = delta;
            if (copy.Unseen)
            {
                // Hidden, it only has to be in the right place by the time it comes into view again.
                copy.Owed += delta;
                if (((_effectFrame + copy.Slot) & (UnseenStepEvery - 1)) != 0)
                {
                    continue;
                }

                step = copy.Owed;
                copy.Owed = 0f;
            }

            if (!StepCopy(copy, step, camera))
            {
                Release(copy);
                _effectCopies[i] = _effectCopies[^1];
                _effectCopies.RemoveAt(_effectCopies.Count - 1);
                i--;
            }
        }

        // Copies born this frame (by loops, by bursts above or by game events) start next to the rest;
        // their first step happens now so that a burst at age 0 is seen at once.
        while (_effectBorn.Count > 0)
        {
            List<EffectCopy> born = _effectBornSwap;
            born.Clear();
            born.AddRange(_effectBorn);
            _effectBorn.Clear();
            foreach (EffectCopy copy in born)
            {
                if (StepCopy(copy, 0f, camera))
                {
                    _effectCopies.Add(copy);
                }
                else
                {
                    Release(copy);
                }
            }
        }
    }

    /// <summary>One step of one copy; false when it has died.</summary>
    private bool StepCopy(EffectCopy copy, float delta, Vector3 camera)
    {
        EffectNode node = copy.Node;
        copy.Age += delta;
        if (copy.Age < 0f)
        {
            return true;
        }

        if ((copy.Age >= copy.Life && copy.NextBurst > 0f) || (copy.Loop > 0 && float.IsPositiveInfinity(copy.Life) && !_effectLoops.ContainsKey(copy.Loop)))
        {
            return false;
        }

        if (!copy.Sounded)
        {
            copy.Sounded = true;
            // A lasting effect (a building's smoke, its broken windows, a forge at work) is heard
            // when it starts, not again with every burst it sends out while it lasts.
            bool quiet = copy.Loop > 0 && _effectLoops.TryGetValue(copy.Loop, out EffectLoop? from) && (from.Silent || from.Bursts > 1);
            if (!quiet)
            {
                PlayEffectSound(node.SoundName, copy.Position);
            }
        }

        float share = float.IsPositiveInfinity(copy.Life) ? 0f : Math.Clamp(copy.Age / copy.Life, 0f, 1f);

        // Speed it was sent out with slows by its drag and is pulled down (or up) by its fall.
        if (copy.Velocity != Vector3.Zero || node.Fall != 0f)
        {
            Vector3 velocity = copy.Velocity;
            velocity += Vector3.Down * node.Fall * copy.Scale * delta;
            if (node.Drag > 0f)
            {
                velocity *= MathF.Exp(-node.Drag * delta);
            }

            copy.Velocity = velocity;
            copy.Drift += velocity * delta;
        }

        // The move is made over the node's damping time when it has one (a mushroom cloud's cap
        // climbs in a few seconds and then hangs for a minute), otherwise over its whole life.
        float moveShare = node.Drag > 0f ? Math.Clamp(copy.Age / node.Drag, 0f, 1f) : share;
        float reach = TowerReach(copy.Towering, node);
        Vector3 move = node.Move != (0f, 0f, 0f) && !copy.Still
            ? copy.Frame * FromEffectSpace(node.Move) * copy.Scale * reach * Curve(Math.Max(1, node.MoveCurve), moveShare)
            : Vector3.Zero;
        copy.Position = copy.Origin + copy.Drift + move;

        // Bursts of children: the first at birth, then every period while the copy lives.
        if (node.Children.Count > 0)
        {
            int guard = 0;
            while (copy.NextBurst <= copy.Age && (copy.NextBurst < copy.Life || copy.NextBurst == 0f) && guard++ < 64)
            {
                Burst(copy);
                copy.NextBurst = node.PeriodMs > 0 && !copy.Still ? copy.NextBurst + (node.PeriodMs / 1000f) : float.MaxValue;
                if (copy.NextBurst == 0f)
                {
                    copy.NextBurst = float.Epsilon;
                }
            }
        }
        else if (copy.NextBurst == 0f)
        {
            copy.NextBurst = float.Epsilon;
        }

        if (copy.Age >= copy.Life)
        {
            return false;
        }

        if (node.Draws)
        {
            DrawEffectCopy(copy, share, camera);
        }

        return true;
    }

    /// <summary>The sound an effect node names ("Exp-Nuke", "game-fire 3"), as loud as the place is near; the same sound at most every tenth of a second.</summary>
    private void PlayEffectSound(string sound, Vector3 at)
    {
        if (sound.Length == 0 || Sounds is null)
        {
            return;
        }

        if (_effectSoundAt.TryGetValue(sound, out float last) && _effectClock - last < 0.1f)
        {
            return;
        }

        _effectSoundAt[sound] = _effectClock;
        Sounds.Play(sound, 1f, new Vector2(at.X / GridSpacing, -at.Z / GridSpacing));
    }

    private readonly Dictionary<string, float> _effectSoundAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sends out <see cref="EffectNode.Count"/> copies of each child from where the copy is now.</summary>
    private void Burst(EffectCopy copy)
    {
        EffectNode node = copy.Node;
        string? skip = copy.Loop > 0 && _effectLoops.TryGetValue(copy.Loop, out EffectLoop? loop) ? loop.Skip : null;
        for (int n = 0; n < node.Count; n++)
        {
            foreach (EffectNode child in node.Children)
            {
                if (skip is not null && string.Equals(child.Name, skip, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // A cone turns each child a random way (all round the emitter's up, and tipped from
                // it by up to the cone), so its own move and the speed it is sent with point that way.
                Basis frame = copy.Frame;
                if (node.Cone > 0f)
                {
                    float around = Mathf.Tau * (float)_effectRandom.NextDouble();
                    float tilt = node.Cone * (float)_effectRandom.NextDouble();
                    frame = frame * new Basis(Vector3.Up, around) * new Basis(Vector3.Right, tilt);
                }

                Vector3 velocity = Vector3.Zero;
                if (node.Speed != 0f || node.Spread != 0f)
                {
                    // Up the emitter's own axis at its speed, scattered by its spread in every direction.
                    var local = new Vector3(Signed() * node.Spread, node.Speed + (Signed() * node.Spread), Signed() * node.Spread);
                    velocity = frame * local * copy.Scale;
                }

                Spawn(child, copy.Position, frame, copy.Scale, copy.Still ? Vector3.Zero : velocity, copy.Loop, copy.LifeShare, copy.Still, copy.Towering);
            }
        }
    }

    private float Signed() => ((float)_effectRandom.NextDouble() * 2f) - 1f;

    /// <summary>How far a change has gone at <paramref name="share"/> of a life, by the file's curve number.</summary>
    private static float Curve(int curve, float share) => EffectNode.CurveShare(curve, share);

    private void DrawEffectCopy(EffectCopy copy, float share, Vector3 camera)
    {
        EffectNode node = copy.Node;
        float size = node.SizeCurve > 0 ? Mathf.Lerp(node.SizeStart, node.SizeEnd, Curve(node.SizeCurve, share)) : node.SizeStart;
        size *= copy.Scale * TowerReach(copy.Towering, node);
        Vector3 at = copy.Position;

        // Out of the camera's view (past its own size and a margin): hidden, and nothing is sent
        // to the renderer for it until it is in view again (placing every puff of smoke and every
        // fire on the map each frame was the largest cost of a late match at normal speed).
        // A prop's model reaches some way past its scale.
        bool model = node.ModelName.Length > 0;
        float reach = Math.Abs(model ? Math.Max(size, copy.Scale) * 4f : size) + ViewMargin;
        if (!InCameraView(NearCamera(at), reach))
        {
            copy.Sprite?.Show(false);
            copy.Model?.Show(false);
            copy.Unseen = node.Children.Count == 0;
            return;
        }

        copy.Unseen = false;
        if (model)
        {
            DrawEffectModel(copy, at, size, share);
            return;
        }

        // As the game does it (Empires_DMW.exe 0x55a5ca): curve 0 keeps the value at birth, the others
        // go from it toward the value at death by the curve; opacity stays within 0 and 1.
        float opacity = node.OpacityCurve == 0
            ? node.OpacityStart
            : Math.Clamp(Mathf.Lerp(node.OpacityStart, node.OpacityEnd, Curve(node.OpacityCurve, share)), 0f, 1f);
        if (size <= 0.001f || opacity <= 0.002f)
        {
            copy.Sprite?.Show(false);
            return;
        }

        if (copy.Sprite is null)
        {
            Texture2D? picture = IsStandIn(node.TextureName) ? null : _textureLoader?.Invoke(node.TextureName);
            if (picture is null)
            {
                return;
            }

            copy.Sprite = TakeSprite();
            if (copy.Sprite is null)
            {
                return;
            }

            StandardMaterial3D material = copy.Sprite.Material;
            bool alpha = HasAlpha(node.TextureName, picture);
            bool marks = !alpha && IsOnWhiteGround(picture);
            material.AlbedoTexture = EffectPicture(picture, alpha, marks);
            // Pictures without an alpha channel (fire, glows, the bright smoke) are black where they are
            // clear and are added to what is behind them; the rest, and dark marks on white (the
            // scorch, given an alpha from its darkness), are laid over by their alpha.
            copy.Sprite.Mixed = alpha || marks;
            material.BlendMode = copy.Sprite.Mixed ? BaseMaterial3D.BlendModeEnum.Mix : BaseMaterial3D.BlendModeEnum.Add;
            material.BillboardMode = copy.Flat ? BaseMaterial3D.BillboardModeEnum.Disabled : BaseMaterial3D.BillboardModeEnum.Enabled;
            material.RenderPriority = 0;
            copy.Sprite.Tint = new Color(-1f, -1f, -1f, -1f);
        }

        MeshInstance3D sprite = copy.Sprite.Node;
        copy.Sprite.Show(true);
        // Pictures laid over by their alpha are lit things (stone, dust, smoke) and darken at
        // night; added ones are glows and fire, which keep their brightness.
        Color shade = copy.Sprite.Mixed ? _pictureShade : Colors.White;
        var start = new Color(node.ColorStart.R, node.ColorStart.G, node.ColorStart.B);
        var end = new Color(node.ColorEnd.R, node.ColorEnd.G, node.ColorEnd.B);
        Color color = node.ColorCurve == 0 ? start : start.Lerp(end, Curve(node.ColorCurve, share));
        var tint = new Color(color.R * shade.R, color.G * shade.G, color.B * shade.B, Math.Clamp(opacity, 0f, 1f));
        if (tint != copy.Sprite.Tint)
        {
            copy.Sprite.Tint = tint;
            copy.Sprite.Material.AlbedoColor = tint;
        }
        if (copy.Flat)
        {
            // On the ground, turned as the effect is, tilted to the slope it lies on (a crater on
            // a hillside would otherwise sink into it on one side and hang in the air on the other),
            // a hair above the terrain so it is not cut by it. One the file lays on the ground lies
            // on it (or on the water over it) wherever the node is, as the game cuts it out of the
            // ground's own triangles; the others lie flat where they are.
            float turn = copy.Frame.GetEuler().Y + (node.Spin * copy.Age);
            Vector3 spot = node.GroundMode > 0 ? new Vector3(at.X, 0f, at.Z) : at;
            Transform3D placed = GroundPicture(spot, size, turn, 0.03f + (copy.Seed * 0.02f));
            sprite.Transform = new Transform3D(placed.Basis * Basis.FromScale(new Vector3(size, size, 1f)), placed.Origin);
        }
        else
        {
            // Pictures that stand in the air face the camera; one born on the ground (dust, a blast
            // cloud) is held up by a third of its size so the ground does not cut it in strips.
            float ground = GroundHeight(at.X / GridSpacing, -at.Z / GridSpacing);
            var lifted = new Vector3(at.X, Math.Max(at.Y, ground + (size * 0.35f)), at.Z);
            sprite.Transform = new Transform3D(Basis.FromScale(new Vector3(size, size, 1f)), lifted);
        }
    }

    private void DrawEffectModel(EffectCopy copy, Vector3 at, float size, float share)
    {
        EffectNode node = copy.Node;
        if (copy.Model is null)
        {
            copy.Model = IsStandIn(node.ModelName) ? null : TakeEffectModel(node.ModelName, node.TextureName);
            if (copy.Model is null)
            {
                return;
            }
        }

        // Thrown pieces tumble as they fly; placed props keep the effect's turn.
        float tumble = copy.Velocity.LengthSquared() > 0.01f ? copy.Age * (2f + (copy.Seed * 4f)) : 0f;
        Basis basis = copy.Frame * new Basis(new Vector3(1f, copy.Seed, 0.3f).Normalized(), tumble) * new Basis(Vector3.Up, node.Spin * copy.Age);
        float modelScale = Math.Max(0.01f, size > 0f ? size : copy.Scale);
        copy.Model.Show(true);
        copy.Model.Node.Transform = new Transform3D(basis.Scaled(Vector3.One * modelScale), at);
    }

    private EffectSprite? TakeSprite()
    {
        if (_freeSprites.TryPop(out EffectSprite? free))
        {
            free.InUse = true;
            return free;
        }

        if (_effectSprites.Count >= MaxEffectSprites)
        {
            return null;
        }

        EnsureEffectRoot();
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            BillboardKeepScale = true,
            VertexColorUseAsAlbedo = false,
            // Clamped, not repeated: a repeating picture blends its far edge into the near one,
            // which drew a faint frame round every puff of smoke.
            TextureRepeat = false,
        };
        var node = new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = Vector2.One },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        _effectRoot!.AddChild(node);
        var sprite = new EffectSprite { Node = node, Material = material, InUse = true };
        _effectSprites.Add(sprite);
        return sprite;
    }

    private EffectModel? TakeEffectModel(string modelName, string textureName)
    {
        string key = modelName + "|" + textureName;
        if (_freeModels.TryGetValue(key, out Stack<EffectModel>? spare) && spare.TryPop(out EffectModel? free))
        {
            free.InUse = true;
            return free;
        }

        if (_effectModels.Count >= MaxEffectModels)
        {
            return null;
        }

        if (!_effectModelMeshes.TryGetValue(key, out List<(ArrayMesh Mesh, Transform3D Local)>? parts))
        {
            parts = null;
            CemModel? model = ModelLookup?.Invoke(modelName);
            if (model is not null && model.Frames.Count > 0 && _textureLoader is not null)
            {
                parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
                string texture = textureName.Length > 0 ? textureName : modelName;
                CollectParts(model, 0, texture, _textureLoader, _textureLoader(texture), Colors.White, parts);
                if (parts.Count == 0)
                {
                    parts = null;
                }
            }

            _effectModelMeshes[key] = parts;
        }

        if (parts is null)
        {
            return null;
        }

        EnsureEffectRoot();
        var node = new Node3D { Visible = false };
        foreach ((ArrayMesh mesh, Transform3D local) in parts)
        {
            node.AddChild(new MeshInstance3D { Mesh = mesh, Transform = local, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }

        _effectRoot!.AddChild(node);
        var made = new EffectModel { Node = node, Key = key, InUse = true };
        _effectModels.Add(made);
        return made;
    }

    private void EnsureEffectRoot()
    {
        if (_effectRoot is null)
        {
            _effectRoot = new Node3D { Name = "Effects" };
            _scenery.AddChild(_effectRoot);
        }
    }

    private void Release(EffectCopy copy)
    {
        if (copy.Sprite is not null)
        {
            copy.Sprite.Show(false);
            copy.Sprite.InUse = false;
            _freeSprites.Push(copy.Sprite);
            copy.Sprite = null;
        }

        if (copy.Model is not null)
        {
            copy.Model.Show(false);
            copy.Model.InUse = false;
            if (!_freeModels.TryGetValue(copy.Model.Key, out Stack<EffectModel>? spare))
            {
                spare = new Stack<EffectModel>();
                _freeModels[copy.Model.Key] = spare;
            }

            spare.Push(copy.Model);
            copy.Model = null;
        }
    }

    /// <summary>True when a place is close enough to the view centre for repeating effects to be worth starting.</summary>
    private bool NearView(Vector3 at)
    {
        float reach = EffectReach + _distance;
        Vector3 near = NearCamera(at);
        return new Vector2(near.X - _target.X, near.Z - _target.Z).LengthSquared() < reach * reach;
    }

    /// <summary>Removes every effect (a new match starts).</summary>
    private void ClearEffects()
    {
        foreach (EffectCopy copy in _effectCopies)
        {
            Release(copy);
        }

        _effectCopies.Clear();
        _effectBorn.Clear();
        _effectLoops.Clear();
        _effectsPlayed.Clear();
        _bloodLeftOut = 0;
        _bloodShown = 0;
    }

    /// <summary>One line on the effects played so far, for the automated checks.</summary>
    private string EffectSummary()
    {
        int sprites = 0;
        foreach (EffectSprite sprite in _effectSprites)
        {
            if (sprite.InUse)
            {
                sprites++;
            }
        }

        var names = new List<string>();
        foreach ((string name, int count) in _effectsPlayed)
        {
            names.Add($"{name} x{count}");
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        string blood = _bloodLeftOut + _bloodShown > 0 ? $"; blood parts {(GameSettings.ShowBlood ? "shown" : "left out")} {_bloodShown + _bloodLeftOut}" : string.Empty;
        return $"Effects: {_effectCopies.Count} live copies, {sprites} pictures, {_effectLoops.Count} loops{blood}; played {string.Join(", ", names)}";
    }
}
