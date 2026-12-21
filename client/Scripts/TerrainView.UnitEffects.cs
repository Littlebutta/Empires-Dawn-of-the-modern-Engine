using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Effects;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Units;

namespace OpenEDMW.Client;

/// <summary>
/// Plays the effects each unit file ties to game events: the muzzle flash when it fires, sparks,
/// blood or falling plaster where it is hit, its death (a tank blowing up, a building collapsing in
/// dust, a plane crashing on land or in the sea), dust and wakes on the move, chimney smoke, glows
/// and the fires that break out of a building's windows as it is damaged. Shots and missiles play
/// their own unit file's impact effects where they land. Only effects the player can see are started.
/// </summary>
public partial class TerrainView
{
    // Event numbers in the unit files (the effect list of a .udf).
    private const int FxAnimation = 0;
    private const int FxFire = 1;
    private const int FxConverting = 3;
    private const int FxLand = 4;
    private const int FxWater = 5;
    private const int FxAlways = 6;
    private const int FxDeath = 7;
    private const int FxHealed = 8;
    private const int FxHit = 9;
    private const int FxMoveLand = 14;
    private const int FxMoveWater = 15;
    private const int FxGrounding = 29;
    private const int FxBurning = 50;
    private const int FxWorking = 54;
    private const int FxFinished = 122;

    /// <summary>The animation slot of a death; animation-linked effects in it (pools of blood) play at death.</summary>
    private const int DeathSlot = 4;

    /// <summary>Seconds between two hit effects on one unit.</summary>
    private const float HitEffectGap = 0.3f;

    /// <summary>Seconds between the checks of a unit's lasting effects (smoke, fire, glows).</summary>
    private const float LastingCheckGap = 0.25f;

    private sealed class UnitFx
    {
        public int LastHitPoints = -1;

        /// <summary>The effect list (of the unit's kind) that <see cref="Loops"/> and <see cref="Heard"/> number into.</summary>
        public IReadOnlyList<UnitEffect>? Effects;

        public float HitWait;
        public float HealWait;
        public int FireTick = -1;
        public bool Died;
        public float LastingWait;

        /// <summary>Lasting effects running for the unit: entry index in its list to the loop's handle.</summary>
        public readonly Dictionary<int, int> Loops = new();

        /// <summary>When each lasting effect last made its sound (effect clock), so a loop that stops and starts again is not heard each time.</summary>
        public readonly Dictionary<int, float> Heard = new();
    }

    /// <summary>Seconds before a lasting effect of a unit may be heard again when it starts anew.</summary>
    private const float LastingSoundRest = 30f;

    private readonly Dictionary<int, UnitFx> _unitFx = new();
    private readonly Dictionary<(CemModel Model, string Tag), (Transform3D PartLocal, Vector3 Point, bool OnTurret)?> _tagPoints = new();
    private readonly List<int> _loopsToStop = new();

    /// <summary>One frame of a unit's effects. Called for every unit that is not gone, before it is drawn.</summary>
    private void StepUnitEffects(PlayUnit unit, int id, float delta)
    {
        if (_world is null)
        {
            return;
        }

        IReadOnlyList<UnitEffect> effects = unit.Group.Model.Effects;
        if (_unitFx.TryGetValue(id, out UnitFx? fx) && !ReferenceEquals(fx.Effects, effects))
        {
            // The unit became another kind (a line upgrade, a settlement grown into a town
            // centre): the old kind's loops end, and their places in its list mean nothing in
            // the new one's (a looping effect's place past the end of the new list threw every
            // frame once computer players bought upgrades).
            StopUnitLoops(fx);
            fx.Heard.Clear();
            fx.Effects = effects;
        }

        if (effects.Count == 0)
        {
            return;
        }

        if (fx is null)
        {
            fx = new UnitFx { LastHitPoints = _world.GetHitPoints(id), Effects = effects };
            _unitFx[id] = fx;
        }

        if (!_world.IsAlive(id))
        {
            if (!fx.Died)
            {
                fx.Died = true;
                StopUnitLoops(fx);
                if (SeenAt(unit.Current) && !_world.HasLeftMap(id))
                {
                    PlayDeathEffects(unit, id);
                }
            }

            return;
        }

        bool seen = !IsFogged(id);
        int hitPoints = _world.GetHitPoints(id);
        fx.HitWait -= delta;
        fx.HealWait -= delta;
        if (seen && NearView(UnitSpot(unit)))
        {
            if (hitPoints < fx.LastHitPoints && fx.HitWait <= 0f)
            {
                fx.HitWait = HitEffectGap;
                PlayOneOf(unit, effects, FxHit, upright: true);
            }
            else if (hitPoints > fx.LastHitPoints && fx.LastHitPoints >= 0 && fx.HealWait <= 0f && !_world.IsUnderConstruction(id))
            {
                fx.HealWait = 1.5f;
                PlayAllOf(unit, effects, FxHealed, upright: true);
            }

            StepFireEffects(unit, id, fx, effects);
        }

        fx.LastHitPoints = hitPoints;
        fx.LastingWait -= delta;
        if (fx.LastingWait <= 0f)
        {
            fx.LastingWait = LastingCheckGap;
            UpdateLastingEffects(unit, id, fx, effects, seen);
        }
        else if (fx.Loops.Count > 0 && (!unit.Building || _world.IsMobileBuilding(id)))
        {
            // Wakes and dust follow the unit between checks; what a wagon carries (flags, barrels)
            // rides and turns with it.
            bool carried = unit.Building;
            foreach ((int index, int handle) in fx.Loops)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effects[index].TagPoint, upright: true);
                if (carried)
                {
                    CarryEffectLoop(handle, at, facing);
                }
                else
                {
                    MoveEffectLoop(handle, at, facing);
                }
            }
        }
    }

    /// <summary>The muzzle flash (and the extra guns of ships) once the shot of a swing leaves.</summary>
    private void StepFireEffects(PlayUnit unit, int id, UnitFx fx, IReadOnlyList<UnitEffect> effects)
    {
        int started = _world!.GetLastAttackTick(id);
        if (started < 0 || started == fx.FireTick || !HasFireEffects(unit.Group.Model))
        {
            return;
        }

        int windup = StatsFor(unit.Group.Model).AttackWindupTicks;
        if (_world.Tick < started + windup)
        {
            return;
        }

        fx.FireTick = started;
        if (_world.Tick > started + windup + 6)
        {
            return;
        }

        foreach (UnitEffect effect in effects)
        {
            if (effect.Event == FxFire || effect.Event is >= 98 and <= 108)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effect.TagPoint, upright: false);
                PlayEffect(effect.Name, at, facing, EffectScale(unit, effect));
            }
        }
    }

    /// <summary>True when the unit's file has a firing effect of its own (then the hand-made muzzle flash is not drawn).</summary>
    private static bool HasFireEffects(SceneryModel model)
    {
        foreach (UnitEffect effect in model.Effects)
        {
            if (effect.Event == FxFire)
            {
                return true;
            }
        }

        return false;
    }

    private void PlayDeathEffects(PlayUnit unit, int id)
    {
        IReadOnlyList<UnitEffect> effects = unit.Group.Model.Effects;
        bool water = InWater(unit.Current);
        // A plane's crash plays where it comes down (DrawFallingPlane); a falcon or a balloon falls where it is.
        bool falls = !unit.Building && _world!.IsAircraft(id) && (!_world.IsPlane(id) || IsFalconModel(unit.Group.Model));
        foreach (UnitEffect effect in effects)
        {
            bool play = effect.Event == FxDeath
                || (effect.Event == FxAnimation && effect.AnimationSlot == DeathSlot && !water)
                || (falls && effect.Event == (water ? FxWater : FxLand));
            if (play)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effect.TagPoint, upright: true);
                PlayEffect(effect.Name, at, facing, EffectScale(unit, effect));
            }
        }
    }

    /// <summary>A shot-down plane meets the ground or the sea: its unit file's crash effect there, and the blast's light.</summary>
    private void PlayCrashEffects(PlayUnit unit, Vector3 at, bool water)
    {
        bool any = false;
        foreach (UnitEffect effect in unit.Group.Model.Effects)
        {
            if (effect.Event == (water ? FxWater : FxLand))
            {
                any |= PlayEffect(effect.Name, at, new Basis(Vector3.Up, unit.Yaw), Math.Max(effect.Scale, 0.5f));
            }
        }

        if (!any && !water)
        {
            ShowExplosion(at, 1.5f);
        }
        else if (!water)
        {
            HdExplosion(at, 2f);
        }

        var heardAt = new Vector2(at.X / GridSpacing, -at.Z / GridSpacing);
        if (!water && Sounds is not null && Loudness(heardAt) > 0.01f)
        {
            Sounds.PlayAny(MediumBlastSounds, 1f, heardAt);
        }
        else if (water)
        {
            Sounds?.Play("exp-water", 1f, heardAt);
        }
    }

    /// <summary>Starts and stops the effects that last while a state holds: smoke, glows, fires, dust and wakes.</summary>
    private void UpdateLastingEffects(PlayUnit unit, int id, UnitFx fx, IReadOnlyList<UnitEffect> effects, bool seen)
    {
        SimWorldView world = new(_world!, id);
        bool moving = !unit.Building && (world.Moving || unit.Previous != unit.Current);
        bool water = InWater(unit.Current);
        bool building = world.UnderConstruction;
        float health = world.Health;
        bool near = seen && NearView(UnitSpot(unit));
        for (int i = 0; i < effects.Count; i++)
        {
            UnitEffect effect = effects[i];
            bool want = near && effect.Event switch
            {
                FxAlways => true,
                FxGrounding => unit.Building && !building,
                FxFinished => !building,
                FxWorking => world.Working,
                // A priest or monk preaching to win an enemy over.
                FxConverting => !unit.Building && _world!.GetConvertProgressPermille(id) > 0,
                FxMoveLand => moving && !water && !IsDrawnTrack(effect.Name),
                FxMoveWater => moving && water,
                // A building catches fire window by window as it is knocked down.
                82 => unit.Building && !building && health < 0.8f,
                83 => unit.Building && !building && health < 0.6f,
                84 => unit.Building && !building && health < 0.45f,
                85 => unit.Building && !building && health < 0.3f,
                FxBurning => unit.Building && !building && health < 0.2f,
                _ => false,
            };

            bool running = fx.Loops.TryGetValue(i, out int handle);
            if (want && !running)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effect.TagPoint, upright: true);
                bool heard = fx.Heard.TryGetValue(i, out float when) && _effectClock - when < LastingSoundRest;
                int started = StartEffectLoop(effect.Name, at, facing, EffectScale(unit, effect), silent: heard);
                if (started > 0)
                {
                    fx.Loops[i] = started;
                    if (!heard)
                    {
                        fx.Heard[i] = _effectClock;
                    }
                }
            }
            else if (!want && running)
            {
                StopEffectLoop(handle);
                fx.Loops.Remove(i);
            }
            else if (running && !unit.Building)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effect.TagPoint, upright: true);
                MoveEffectLoop(handle, at, facing);
            }
        }
    }

    /// <summary>The few things the lasting effects ask of the simulation about one unit.</summary>
    private readonly struct SimWorldView
    {
        public SimWorldView(OpenEDMW.Sim.SimWorld world, int id)
        {
            Moving = world.IsMoving(id);
            UnderConstruction = world.IsUnderConstruction(id);
            int most = world.GetMaxHitPoints(id);
            Health = most > 0 ? world.GetHitPoints(id) / (float)most : 1f;
            Working = world.GetTrainQueueLength(id) > 0 || world.IsConstructing(id) || world.IsHarvesting(id);
        }

        public bool Moving { get; }

        public bool UnderConstruction { get; }

        public float Health { get; }

        public bool Working { get; }
    }

    /// <summary>Footprints and tread marks are drawn as tracks already.</summary>
    private static bool IsDrawnTrack(string name) =>
        name.Contains("tread", StringComparison.OrdinalIgnoreCase) || name.Contains("print", StringComparison.OrdinalIgnoreCase);

    private void StopUnitLoops(UnitFx fx)
    {
        foreach (int handle in fx.Loops.Values)
        {
            StopEffectLoop(handle);
        }

        fx.Loops.Clear();
    }

    /// <summary>One of the unit's effects for an event, picked at random (a hit lands at one of the impact points).</summary>
    private void PlayOneOf(PlayUnit unit, IReadOnlyList<UnitEffect> effects, int kind, bool upright)
    {
        int count = 0;
        foreach (UnitEffect effect in effects)
        {
            if (effect.Event == kind)
            {
                count++;
            }
        }

        if (count == 0)
        {
            return;
        }

        int pick = _effectRandom.Next(count);
        foreach (UnitEffect effect in effects)
        {
            if (effect.Event == kind && pick-- == 0)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effect.TagPoint, upright);
                PlayEffect(effect.Name, at, facing, EffectScale(unit, effect));
                return;
            }
        }
    }

    private void PlayAllOf(PlayUnit unit, IReadOnlyList<UnitEffect> effects, int kind, bool upright)
    {
        foreach (UnitEffect effect in effects)
        {
            if (effect.Event == kind)
            {
                (Vector3 at, Basis facing) = EffectPlace(unit, effect.TagPoint, upright);
                PlayEffect(effect.Name, at, facing, EffectScale(unit, effect));
            }
        }
    }

    /// <summary>The unit file's scale for the effect times the model's own.</summary>
    private static float EffectScale(PlayUnit unit, UnitEffect effect) => effect.Scale * unit.Group.Scale;

    /// <summary>Where the unit stands, on the ground or in the air.</summary>
    private Vector3 UnitSpot(PlayUnit unit) => ToWorld(unit.Current.X, unit.Current.Y, unit.ShownHeight);

    /// <summary>True when the player sees the tile (always without fog of war).</summary>
    private bool SeenAt(Vector2 tile) =>
        _world is null || _humanPlayer <= 0 || !ShowFog || _world.IsTileVisible(_humanPlayer, (int)MathF.Floor(tile.X), (int)MathF.Floor(tile.Y));

    /// <summary>True when the ground under a tile is below the water.</summary>
    private bool InWater(Vector2 tile)
    {
        if (_terrain is null)
        {
            return false;
        }

        int column = Math.Clamp((int)MathF.Round(tile.X), 0, _terrain.GridSize - 1);
        int row = Math.Clamp((int)MathF.Round(tile.Y), 0, _terrain.GridSize - 1);
        return PointHeight(column, row) < -0.05f;
    }

    /// <summary>
    /// Where an effect of a unit plays and how it is turned: at the model's tag point of that name
    /// (turned with the turret when it is on one), else at the unit's feet. Upright effects keep the
    /// game's z up; firing effects are tipped so their up points out of the muzzle.
    /// </summary>
    private (Vector3 At, Basis Facing) EffectPlace(PlayUnit unit, string tag, bool upright)
    {
        Vector2 spot = unit.Building && unit.DrawnSpot is { } drawn ? drawn : unit.Current;
        float height = unit.Building ? Math.Max(GroundHeight(spot.X, spot.Y), unit.DrawnSpot is null ? float.MinValue : 0f) : unit.ShownHeight;
        Transform3D placement = Placement(unit.Group.Scale, spot.X, spot.Y, height, unit.Yaw);
        var turn = new Basis(Vector3.Up, unit.Yaw);
        Vector3 at = placement.Origin;
        if (tag.Length > 0 && TagPoint(unit.Group.Model.Model, tag) is { } found)
        {
            Transform3D local = found.PartLocal;
            if (found.OnTurret)
            {
                Basis turret = TurretTurn(unit, found.PartLocal.Basis);
                local *= new Transform3D(turret, Vector3.Zero);
                turn *= new Basis(Vector3.Up, unit.TurretYaw);
            }

            at = placement * local * found.Point;
        }

        // Models face their own +Y, which is -Z here; tipping up back by a quarter turn points it there.
        return (at, upright ? turn : turn * new Basis(Vector3.Right, -Mathf.Pi / 2f));
    }

    /// <summary>A tag point of a model by name (exact, else the first that starts with it), in the model's frame 0.</summary>
    private (Transform3D PartLocal, Vector3 Point, bool OnTurret)? TagPoint(CemModel model, string tag)
    {
        if (!_tagPoints.TryGetValue((model, tag), out (Transform3D, Vector3, bool)? found))
        {
            found = FindTag(model, Transform3D.Identity, tag, exact: true) ?? FindTag(model, Transform3D.Identity, tag, exact: false);
            _tagPoints[(model, tag)] = found;
        }

        return found;
    }

    private static (Transform3D PartLocal, Vector3 Point, bool OnTurret)? FindTag(CemModel model, Transform3D parent, string tag, bool exact)
    {
        if (model.Frames.Count == 0)
        {
            return null;
        }

        Transform3D local = parent * GodotAssetConverter.ToGodot(model.Frames[0].Transform);
        for (int i = 0; i < model.TagPointNames.Count && i < model.Frames[0].TagPoints.Count; i++)
        {
            string name = model.TagPointNames[i];
            if (exact ? name.Equals(tag, StringComparison.OrdinalIgnoreCase) : name.StartsWith(tag, StringComparison.OrdinalIgnoreCase))
            {
                return (local, GodotAssetConverter.ToGodot(model.Frames[0].TagPoints[i]), PartKindOf(model.Name) == MovingPart.Turret);
            }
        }

        foreach (CemModel child in model.Children)
        {
            if (FindTag(child, local, tag, exact) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// A shot or missile lands: plays its own unit file's impact effects (on land or in the water,
    /// and its "death" ones), true when it had any. The B-29's atomic bomb brings its mushroom cloud
    /// this way, with the game's own sound.
    /// </summary>
    private bool PlayImpactEffects(int typeId, Vector3 at, float blastSize, bool onDeck = false)
    {
        if (_resolveScenery?.Invoke(typeId) is not { } model || model.Effects.Count == 0)
        {
            return false;
        }

        Vector2 tile = new(at.X / GridSpacing, -at.Z / GridSpacing);
        if (!SeenAt(tile) || (!NearView(at) && blastSize < 3f))
        {
            return true;
        }

        bool water = InWater(tile) && !onDeck;
        int surface = water ? FxWater : FxLand;
        var played = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool any = false;
        bool nuke = false;
        bool sounded = false;
        float ground = GroundHeight(tile.X, tile.Y) + (onDeck ? DeckHeight : 0f);
        var floor = new Vector3(at.X, ground, at.Z);
        foreach (UnitEffect effect in model.Effects)
        {
            // Land or water first, then the death effects, unless the same one already played.
            if ((effect.Event == surface || effect.Event == FxDeath) && played.Add(effect.Name))
            {
                bool atomic = effect.Scale >= 1f && Array.IndexOf(NukeEffects, effect.Name.ToLowerInvariant()) >= 0;
                float scale = atomic ? effect.Scale : ImpactScale(effect.Name, effect.Scale, blastSize);
                // Only the atomic bomb's cloud hangs about; a shell's or a small bomb's burst dies out quickly (Devin).
                any |= PlayEffect(effect.Name, floor, Basis.Identity, scale, atomic ? 1f : ImpactLifeShare(blastSize));
                nuke |= atomic;
                sounded |= EffectHasSound(effect.Name);
            }
        }

        if (any && !sounded && !nuke)
        {
            PlayImpactSound(model.Name, water, blastSize, at);
        }

        if (any && blastSize > 0f)
        {
            HdExplosion(floor, Math.Min(blastSize, 6f));
        }

        if (nuke)
        {
            ShowNukeFlash(floor);
        }

        return any;
    }

    /// <summary>
    /// The scale an impact effect is drawn at. The unit files' numbers (a trebuchet stone's dust at
    /// 80, a tower's cannon ball at 10) would spread their smoke over the whole screen as this
    /// player draws them, so the effect is held to the size of the shot's blast: its largest
    /// picture spans at most about twice the blast (at least a tile and a half).
    /// </summary>
    private float ImpactScale(string effectName, float fileScale, float blastSize)
    {
        float largest = LargestPicture(effectName);
        if (largest <= 0f)
        {
            return fileScale;
        }

        float span = Math.Max(1.5f, 2f * Math.Max(blastSize, 0.6f));
        return Math.Min(fileScale, span / largest);
    }

    /// <summary>The largest size any picture of an effect grows to at scale 1; 0 when it draws nothing.</summary>
    private float LargestPicture(string effectName)
    {
        if (_largestPicture.TryGetValue(effectName, out float known))
        {
            return known;
        }

        float largest = 0f;
        if (EffectFile(effectName)?.Root is { } root)
        {
            foreach (EffectNode node in root.Descendants())
            {
                if (node.Draws)
                {
                    largest = Math.Max(largest, Math.Max(node.SizeStart, node.SizeEnd));
                }
            }
        }

        _largestPicture[effectName] = largest;
        return largest;
    }

    /// <summary>How far above the water a shot bursts on a ship's deck.</summary>
    private const float DeckHeight = 0.4f;

    private readonly Dictionary<string, float> _largestPicture = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when some part of an effect names a sound of its own (the atomic bomb's "Exp-Nuke").</summary>
    private bool EffectHasSound(string effectName)
    {
        if (EffectFile(effectName)?.Root is not { } root)
        {
            return false;
        }

        foreach (EffectNode node in root.Descendants())
        {
            if (node.SoundName.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] SmallBlastSounds = { "exp-small 1", "exp-small 2" };
    private static readonly string[] MediumBlastSounds = { "exp-medium 1", "exp-medium 2", "exp-medium 3", "exp-medium 4", "exp-medium 5" };
    private static readonly string[] LargeBlastSounds = { "exp-large 1", "exp-large 2", "exp-large 3", "exp-large 4", "exp-large 5", "exp-large 6", "exp-large 7", "exp-large 8", "exp-large 9", "exp-large 10" };
    private static readonly string[] RockBlastSounds = { "exp-rock 1", "exp-rock 2" };

    /// <summary>
    /// The bang of a shot landing whose effect has no sound of its own: a splash in the water, the
    /// crash of a stone, or a small, medium or large explosion by the size of its blast.
    /// </summary>
    private void PlayImpactSound(string shotName, bool water, float blastSize, Vector3 at)
    {
        var heardAt = new Vector2(at.X / GridSpacing, -at.Z / GridSpacing);
        if (Sounds is null || Loudness(heardAt) <= 0.01f)
        {
            return;
        }

        if (water)
        {
            Sounds.Play("exp-water", 1f, heardAt);
            return;
        }

        IReadOnlyList<string> sounds = shotName.Contains("Stone", StringComparison.OrdinalIgnoreCase) || shotName.Contains("Rock", StringComparison.OrdinalIgnoreCase) ? RockBlastSounds
            : shotName.Contains("Arrow", StringComparison.OrdinalIgnoreCase) || shotName.Contains("Bolt", StringComparison.OrdinalIgnoreCase) || shotName.Contains("Bullet", StringComparison.OrdinalIgnoreCase) ? Array.Empty<string>()
            : blastSize >= 2f ? LargeBlastSounds
            : blastSize >= 1f ? MediumBlastSounds
            : SmallBlastSounds;
        if (sounds.Count > 0)
        {
            Sounds.PlayAny(sounds, 1f, heardAt);
        }
    }

    private static readonly string[] NukeEffects = { "sfx_xnuketrail2", "sfx_xnukewater" };

    /// <summary>
    /// The light of an atomic blast: a white flash over everything near, fading to orange over a few
    /// seconds (drawn with or without the HD graphics; the effect file has the glow, not a light).
    /// </summary>
    private void ShowNukeFlash(Vector3 at)
    {
        EnsureEffectRoot();
        var light = new OmniLight3D
        {
            LightColor = new Color(1f, 0.95f, 0.8f),
            LightEnergy = 12f,
            OmniRange = 60f * GridSpacing,
            OmniAttenuation = 0.6f,
            ShadowEnabled = false,
            Position = at + (Vector3.Up * 6f * GridSpacing),
        };
        _effectRoot!.AddChild(light);
        _nukeFlashes.Add((light, 0f));
    }

    private readonly List<(OmniLight3D Light, float Age)> _nukeFlashes = new();

    /// <summary>Seconds a nuke's flash takes to die away.</summary>
    private const float NukeFlashSeconds = 6f;

    private void StepNukeFlashes(float delta)
    {
        for (int i = _nukeFlashes.Count - 1; i >= 0; i--)
        {
            (OmniLight3D light, float age) = _nukeFlashes[i];
            age += delta;
            if (age >= NukeFlashSeconds || !IsInstanceValid(light))
            {
                if (IsInstanceValid(light))
                {
                    light.QueueFree();
                }

                _nukeFlashes.RemoveAt(i);
                continue;
            }

            float share = age / NukeFlashSeconds;
            light.LightEnergy = 12f * (1f - share) * (1f - share);
            light.LightColor = new Color(1f, 0.95f, 0.8f).Lerp(new Color(1f, 0.45f, 0.15f), Math.Min(1f, share * 2f));
            _nukeFlashes[i] = (light, age);
        }
    }

    /// <summary>Forgets every unit's effects (a new match starts).</summary>
    private void ClearUnitEffects()
    {
        _unitFx.Clear();
        foreach ((OmniLight3D light, _) in _nukeFlashes)
        {
            if (IsInstanceValid(light))
            {
                light.QueueFree();
            }
        }

        _nukeFlashes.Clear();
        ClearEffects();
    }
}
