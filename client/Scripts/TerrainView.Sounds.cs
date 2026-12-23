using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// What a match sounds like: unit voices on selection, orders and death, the tools of working
/// citizens, and a background ambience that follows what the camera looks at. Only reports to
/// <see cref="GameSounds"/>; nothing here changes the match.
/// </summary>
public partial class TerrainView
{
    private const float AmbientReach = 9f;

    private static readonly string[] ChopSounds = { "cit-wood chop 1", "cit-wood chop 2", "cit-wood chop 3", "cit-wood chop 4", "cit-wood chop 5" };
    private static readonly string[] MineSounds = { "cit-mine 1", "cit-mine 2", "cit-mine 3", "cit-mine 4", "cit-mine 5" };
    private static readonly string[] ForageSounds = { "cit-forage", "cit-forage 2", "cit-forage 3" };

    // The nation in a unit's name, and the letters its voice files start with.
    private static readonly (string Tag, string Voice)[] NationVoices =
    {
        ("(English)", "ve"), ("(ENG)", "ve"), ("(UK)", "vb"), ("(France)", "vfr"), ("(FRA)", "vfr"),
        ("(French)", "vf"), ("(FRE)", "vf"), ("(German)", "vg"), ("(GER)", "vg"), ("(Germany)", "vg"),
        ("(Russia)", "vr"), ("(RUS)", "vr"), ("(Korea)", "vk"), ("(KOR)", "vk"), ("(China)", "vc"),
        ("(CHI)", "vc"), ("(USA)", "vus"),
    };

    private double _ambientCheck;
    private double _voiceQuiet;

    /// <summary>Where sounds go. Null leaves the match silent.</summary>
    public GameSounds? Sounds
    {
        get => _sounds;
        set
        {
            _sounds = value;
            if (value is not null)
            {
                // Sounds with a place grow and fade with the camera while they play.
                value.Hearing = Loudness;
            }
        }
    }

    private GameSounds? _sounds;

    /// <summary>
    /// The farthest a sound is heard from the middle of the view, in tiles, however far the camera
    /// is zoomed out: from high over a 20-player map only what is round the view is heard, not
    /// every battle in sight (Devin: sounds by the camera's place and distance).
    /// </summary>
    private const float MostEarshot = 36f;

    /// <summary>The names a unit's voice lines may have, for "s" (selected), "c" (ordered) or "d" (dying).</summary>
    private List<string> VoiceNames(SceneryModel model, string kind)
    {
        var names = new List<string>();
        foreach ((string tag, string voice) in NationVoices)
        {
            if (!model.Name.Contains(tag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (VoiceStem(model.Name, voice) is { } stem)
            {
                for (int i = 1; i <= 3; i++)
                {
                    names.Add($"{voice}_{stem}_{kind}{i}");
                }

                if (kind == "c")
                {
                    names.Add($"{voice}_{stem}_sp");
                }

                names.RemoveAll(name => Sounds?.Has(name) != true);
            }

            break;
        }

        return names;
    }

    private readonly Dictionary<string, string?> _voiceStemOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Which voice lines a unit speaks: the longest unit name among the nation's voice files that
    /// its own name holds ("Inf06 - Longbowman (English)" speaks the "longbow" lines, "Pri06 -
    /// Priest (English)" the "priest" ones); null when none fits.
    /// </summary>
    private string? VoiceStem(string unitName, string voice)
    {
        string key = voice + "|" + unitName;
        if (_voiceStemOf.TryGetValue(key, out string? known))
        {
            return known;
        }

        int dash = unitName.IndexOf(" - ", StringComparison.Ordinal);
        int bracket = unitName.IndexOf('(', StringComparison.Ordinal);
        string core = unitName[(dash >= 0 ? dash + 3 : 0)..(bracket > dash + 3 ? bracket : unitName.Length)];
        var letters = new System.Text.StringBuilder();
        foreach (char c in core)
        {
            if (char.IsLetterOrDigit(c))
            {
                letters.Append(char.ToLowerInvariant(c));
            }
        }

        string plain = letters.ToString();
        string? best = null;
        if (Sounds is not null && plain.Length > 0)
        {
            foreach (string stem in Sounds.VoiceStems(voice))
            {
                if (stem.Length >= 3 && plain.Contains(stem, StringComparison.Ordinal) && (best is null || stem.Length > best.Length))
                {
                    best = stem;
                }
            }
        }

        _voiceStemOf[key] = best;
        return best;
    }

    /// <summary>How loud something at a tile is for the camera: 1 at the centre of the view, 0 out of earshot.</summary>
    private float Loudness(Vector2 tile)
    {
        float reach = Math.Min(MostEarshot, 10f + (_distance * 0.9f));
        float away = TileStep(new Vector2(_target.X, -_target.Z), tile).Length();
        float near = Math.Clamp(1f - (away / reach), 0f, 1f);

        // From high above everything is fainter.
        float height = Math.Clamp(40f / Math.Max(40f, _distance), 0.25f, 1f);
        return near * near * height;
    }

    private void PlaySelectionSound()
    {
        if (Sounds is null || _selected.Count == 0)
        {
            return;
        }

        PlayUnit unit = _playUnits[_selected[0]];
        if (unit.Building)
        {
            Sounds.Play("game-select building");
        }
        else if (!Sounds.PlayAny(VoiceNames(unit.Group.Model, "s")))
        {
            Sounds.Play("game-select unit");
        }

        _voiceQuiet = 0.4;
    }

    private void PlayOrderSound()
    {
        if (Sounds is null || _selected.Count == 0 || _voiceQuiet > 0)
        {
            return;
        }

        foreach (int id in _selected)
        {
            if (!_playUnits[id].Building)
            {
                Sounds.PlayAny(VoiceNames(_playUnits[id].Group.Model, "c"));
                _voiceQuiet = 0.6;
                return;
            }
        }
    }

    private void PlayDeathSound(PlayUnit unit)
    {
        // Out of earshot nothing is looked up at all (many die at once on a 20-player map).
        if (Sounds is not null && Loudness(unit.Current) > 0.01f)
        {
            Sounds.PlayAny(VoiceNames(unit.Group.Model, "d"), 1f, unit.Current);
        }
    }

    /// <summary>One tool sound per swing of a working citizen, timed to the middle of the animation loop.</summary>
    private void PlayWorkSound(PlayUnit unit, int id, AnimationRange action)
    {
        if (Sounds is null || _world is null || !action.IsValid)
        {
            return;
        }

        double loop = action.FrameCount * action.MillisecondsPerFrame / 1000.0;
        if (loop <= 0.05)
        {
            return;
        }

        int beat = (int)Math.Floor((unit.AnimationTime / loop) + 0.5);
        if (beat == unit.WorkBeat)
        {
            return;
        }

        unit.WorkBeat = beat;
        float loudness = Loudness(unit.Current);
        if (loudness <= 0.01f)
        {
            return;
        }

        string[] sounds = _world.IsConstructing(id)
            ? HammerSounds
            : _world.GetNodeKind(_world.GetGatherNode(id)) switch
            {
                ResourceKind.Wood => ChopSounds,
                ResourceKind.Food => ForageSounds,
                _ => MineSounds,
            };
        Sounds.PlayAny(sounds, 1f, unit.Current);
    }

    /// <summary>At most this many units are heard moving at once, so a column of tanks is not a roar.</summary>
    private const int MaxMoveVoices = 3;

    private readonly double[] _moveVoiceEnds = new double[MaxMoveVoices];

    /// <summary>
    /// The sound of a unit on the move from its unit file (a tank's engine, a horse's trot),
    /// played again each time it ends while the unit keeps moving; only near units are heard.
    /// </summary>
    private void PlayMoveSound(PlayUnit unit) => PlayMoveSound(unit, unit.Group.Model.MoveSounds, 1f);

    /// <summary>The game's creaking wheels, for a building on the move (its own files give it no moving sound).</summary>
    private static readonly string[] RollingWheelSounds = { "Mov-Wood Siege 1", "Mov-Wood Siege 2", "Mov-Wood Siege 3", "Mov-Wood Siege 4" };

    private void PlayMoveSound(PlayUnit unit, IReadOnlyList<string> sounds, float gain)
    {
        if (Sounds is null || sounds.Count == 0)
        {
            return;
        }

        double now = Time.GetTicksMsec() / 1000.0;
        if (now < unit.MoveSoundEnds)
        {
            return;
        }

        float loudness = Loudness(unit.Current) * MoveSoundGain * gain;
        int voice = -1;
        for (int i = 0; i < _moveVoiceEnds.Length; i++)
        {
            if (_moveVoiceEnds[i] <= now)
            {
                voice = i;
                break;
            }
        }

        if (loudness < 0.05f || voice < 0)
        {
            // Out of earshot or all voices busy: try again in a moment.
            unit.MoveSoundEnds = now + 0.5;
            return;
        }

        double length = Sounds.PlayAnyTimed(sounds, MoveSoundGain * gain, unit.Current);
        unit.MoveSoundEnds = now + (length > 0 ? length : 5.0);
        unit.MoveVoice = length > 0 ? Sounds.LastVoice : null;
        unit.MoveStream = unit.MoveVoice?.Stream;
        _moveVoiceEnds[voice] = length > 0 ? unit.MoveSoundEnds : now;
    }

    /// <summary>How loud moving sounds are against the other sounds (Devin: they were far too loud at 0.6).</summary>
    private const float MoveSoundGain = 0.18f;

    /// <summary>Cuts a unit's moving sound off when it stops, and frees its voice.</summary>
    private void StopMoveSound(PlayUnit unit)
    {
        if (unit.MoveVoice is not { } voice)
        {
            return;
        }

        if (IsInstanceValid(voice) && voice.Playing && voice.Stream == unit.MoveStream)
        {
            voice.Stop();
        }

        double now = Time.GetTicksMsec() / 1000.0;
        for (int i = 0; i < _moveVoiceEnds.Length; i++)
        {
            if (Math.Abs(_moveVoiceEnds[i] - unit.MoveSoundEnds) < 1e-6)
            {
                _moveVoiceEnds[i] = now;
                break;
            }
        }

        unit.MoveVoice = null;
        unit.MoveSoundEnds = 0;
    }

    private static readonly string[] ArrowSounds = { "gun-arrow 1", "gun-arrow 2", "gun-arrow 3", "gun-arrow 4", "gun-arrow 5" };
    private static readonly string[] CrossbowSounds = { "gun-crossbow 1", "gun-crossbow 2", "gun-crossbow 3" };
    private static readonly string[] CannonSounds = { "gun-cannon 1", "gun-cannon 2", "gun-cannon 3", "gun-cannon 4", "gun-cannon 5", "gun-cannon 6" };
    private static readonly string[] StoneSounds = { "gun-catapult fire 1", "gun-catapult fire 2", "gun-catapult fire 3" };
    private static readonly string[] ShipGunSounds = { "Ship Turret Blast2", "Cannon Fire1" };
    private static readonly string[] GreatWarFighterGuns = { "gun-ww1 fighter 1", "gun-ww1 fighter 2", "gun-ww1 fighter 3" };
    private static readonly string[] WorldWarFighterGuns = { "gun-ww2 fighter 1", "gun-ww2 fighter 2", "gun-ww2 fighter 3" };

    /// <summary>
    /// How much louder a plane's guns are than the sound file's own volume: they rattle high
    /// above the battle under the engine's drone, and at 1 they were barely heard (Devin).
    /// </summary>
    private const float AircraftGunGain = 2f;

    /// <summary>
    /// A unit's weapon sounds: its unit file's, or for a fighter whose unit file names none (the
    /// Spitfire, Sopwith, SPAD, JN4, Hellcat and Mustang: their guns hit at once, with no shot
    /// object to give a sound) the install's fighter guns of its war, told by its table name
    /// ("Fighter09" the Great War) or its engine sound ("Mov-WW1 Fighter").
    /// Bombers keep none: their bombs are heard where they burst.
    /// </summary>
    private IReadOnlyList<string> WeaponSounds(SceneryModel model)
    {
        IReadOnlyList<string> own = model.AttackSounds;
        if (!model.Flies || model.ProjectileId > 0 || model.Attack <= 0f || Sounds is null || System.Linq.Enumerable.Any(own, name => Sounds.Has(name)))
        {
            // Planes that drop or fire something (bombs, the Kite's arrows) are heard by what they let go.
            return own;
        }

        bool greatWar = model.Name.Contains("Fighter09", StringComparison.OrdinalIgnoreCase)
            || System.Linq.Enumerable.Any(model.MoveSounds, name => name.Contains("WW1", StringComparison.OrdinalIgnoreCase));
        return greatWar ? GreatWarFighterGuns : WorldWarFighterGuns;
    }

    /// <summary>Gain for a unit's weapon sound: planes' guns louder (<see cref="AircraftGunGain"/>).</summary>
    private static float WeaponGain(SceneryModel model) => model.Flies ? AircraftGunGain : 1f;

    /// <summary>
    /// The sound of a shot leaving, once per shot: the shooter's own weapon sound when its unit file
    /// names one, otherwise one that fits what flies (arrow, bolt, stone, cannon ball or shell).
    /// </summary>
    private void PlayShotSound(PlayUnit shooter, Projectile shot)
    {
        Vector2 from = ToVector(shot.From);
        if (Sounds is null || shot.LaunchTick <= shooter.AttackSoundTick || Loudness(from) <= 0.01f)
        {
            // Nothing is looked up for a shot out of earshot.
            return;
        }

        IReadOnlyList<string> sounds = WeaponSounds(shooter.Group.Model);
        bool ship = IsShipModel(shooter.Group.Model);
        bool known = sounds.Count > 0 && System.Linq.Enumerable.Any(sounds, name => Sounds?.Has(name) == true);
        if (known && !shooter.Building && !ship)
        {
            // Soldiers with a weapon sound of their own are heard as the blow lands (PlayAttackSound).
            return;
        }

        shooter.AttackSoundTick = shot.LaunchTick;

        if (!known)
        {
            string shotName = _resolveScenery?.Invoke(shot.Type)?.Name ?? string.Empty;
            sounds = shotName.Contains("Crossbow", StringComparison.OrdinalIgnoreCase) || shotName.Contains("Bolt", StringComparison.OrdinalIgnoreCase) ? CrossbowSounds
                : shotName.Contains("Arrow", StringComparison.OrdinalIgnoreCase) ? ArrowSounds
                : shotName.Contains("Stone", StringComparison.OrdinalIgnoreCase) || shotName.Contains("Rock", StringComparison.OrdinalIgnoreCase) ? StoneSounds
                : ship && !shotName.Contains("Cannon Ball", StringComparison.OrdinalIgnoreCase) && System.Linq.Enumerable.Any(ShipGunSounds, name => Sounds.Has(name)) ? ShipGunSounds
                : shotName.Contains("Cannon", StringComparison.OrdinalIgnoreCase) || shotName.Contains("Shell", StringComparison.OrdinalIgnoreCase) ? CannonSounds
                : Array.Empty<string>();
        }

        if (sounds.Count > 0)
        {
            Sounds.PlayAny(sounds, WeaponGain(shooter.Group.Model), from);
        }
    }

    /// <summary>The weapon sound of a unit's unit file (sword, bow, gun), once per attack.</summary>
    private void PlayAttackSound(PlayUnit unit, int id)
    {
        if (Sounds is null || _world is null)
        {
            return;
        }

        int started = _world.GetLastAttackTick(id);
        if (started < 0 || started == unit.AttackSoundTick || _world.Tick < started + GunfireOf(unit.Group.Model).Windup)
        {
            // The weapon is heard as the blow lands or the shot leaves (the frame its sound is set
            // on in the unit file), not as the swing begins.
            return;
        }

        IReadOnlyList<string> sounds = WeaponSounds(unit.Group.Model);
        if (!System.Linq.Enumerable.Any(sounds, name => Sounds.Has(name)))
        {
            // No weapon sound of its own in the install (a ship's guns): the shot's sound is heard as it leaves.
            return;
        }

        unit.AttackSoundTick = started;
        if (sounds.Count > 0 && Loudness(unit.Current) > 0.01f)
        {
            Sounds.PlayAny(sounds, WeaponGain(unit.Group.Model), unit.Current);
        }
    }

    /// <summary>
    /// A unit of the person's has been trained, or a building of theirs is finished: its "made"
    /// sound from its unit file ("obj-create archer", "ve_completearmory"), heard wherever the
    /// camera is. Others' units are made in silence.
    /// </summary>
    private void PlayTrainedSound(int owner, SceneryModel model)
    {
        if (Sounds is null || _humanPlayer < 0 || owner != _humanPlayer)
        {
            return;
        }

        if (model.MadeSounds.Count > 0)
        {
            Sounds.PlayAny(model.MadeSounds);
        }
        else if (model.Name.Contains("Citizen", StringComparison.OrdinalIgnoreCase))
        {
            Sounds.Play("obj-create citizen");
        }
    }

    /// <summary>How many researches the person had finished when last looked at (-1 before the first look).</summary>
    private int _researchesHeard = -1;

    /// <summary>
    /// Rings the install's "completion bell" when one of the person's technologies, upgrades or
    /// innovations is finished. The original's tables never point at this sound and its code plays
    /// nothing then (only an age advance has its herald, see <see cref="WatchEpoch"/>); the bell is
    /// the game's own unused sound for it. An advance finished in the same moment keeps its herald
    /// alone.
    /// </summary>
    private void WatchResearch(bool advanced)
    {
        if (_world is null || _humanPlayer < 0)
        {
            return;
        }

        int finished = _world.GetStatistics(_humanPlayer).Researches;
        if (_researchesHeard >= 0 && finished > _researchesHeard && !advanced)
        {
            Sounds?.Play("game-completion bell");
        }

        _researchesHeard = finished;
    }

    /// <summary>
    /// Picks the background sound from what is near the centre of the view: a town, a forest,
    /// open water or plain country. The names are the ones dbambientsounds points at.
    /// </summary>
    private void UpdateAmbience(double delta)
    {
        _voiceQuiet = Math.Max(0, _voiceQuiet - delta);
        if (Sounds is null)
        {
            return;
        }

        _ambientCheck -= delta;
        if (_ambientCheck > 0)
        {
            return;
        }

        _ambientCheck = 1.5;
        var centre = new Vector2(_target.X, -_target.Z);
        float reach = AmbientReach + (_distance * 0.25f);
        if (_water is not null && _water.Visible && GroundHeight(centre.X, centre.Y) < _water.Position.Y - 0.3f)
        {
            Sounds.SetAmbient("amb-ocean", "Ocean");
            return;
        }

        int trees = 0;
        int buildings = 0;
        foreach (PlacedGroup group in _placedGroups)
        {
            bool building = group.Model.FamilyId == BuildingFamily;
            if (!building && group.Model.FamilyId != TreeFamily)
            {
                continue;
            }

            foreach (OpenEDMW.Assets.Scenarios.ScenarioObject item in group.Items)
            {
                if (TileStep(centre, new Vector2(item.X, item.Y)).LengthSquared() <= reach * reach)
                {
                    buildings += building ? 1 : 0;
                    trees += building ? 0 : 1;
                }
            }
        }

        // The crowd murmur of "Day Town" belongs to a real town, not to a lone town centre.
        if (buildings >= 4)
        {
            Sounds.SetAmbient("amb-village", "Day Town");
        }
        else if (trees >= 8)
        {
            Sounds.SetAmbient("amb-jungle", "Forest");
        }
        else
        {
            Sounds.SetAmbient("amb-country", "Daytime");
        }
    }
}
