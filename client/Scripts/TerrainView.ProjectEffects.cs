using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// What the player sees and hears when a university project (a "calamity" in the game's tables)
/// is used, by anyone: the game's casting effect where it lands and its "Pow-" sound, and storms
/// that rage with cloud, rain, lightning and thunder for as long as they last. The sounds are the
/// ones the game's dbcalamity table names for each (its cast and ambient sound indexes into
/// dbsounds); the effects are the matching .edf files of the install.
/// </summary>
public partial class TerrainView
{
    /// <summary>The effect and sound of each project; empty where the game has none.</summary>
    private static readonly Dictionary<ProjectKind, (string Effect, string Sound, string Extra)> ProjectLooks = new()
    {
        [ProjectKind.HealAll] = ("sfx_xbuildingheal", "pow - veteran status", ""),
        [ProjectKind.Mercenaries] = ("sfx_xuniversitytrain", "obj-create citizen", ""),
        [ProjectKind.FinishQueues] = ("sfx_xuniversitytrain", "pow - veteran status", ""),
        [ProjectKind.Embargo] = ("sfx_xinflation", "pow-inflation", ""),
        [ProjectKind.NightOperations] = ("sfx_xnightfall", "pow-nightfall", ""),
        [ProjectKind.BlackMarket] = ("sfx_xgoldsparkle", "pow-inflation", ""),
        [ProjectKind.CollapseMine] = ("sfx_xearthquake2", "exp-rock 1", ""),
        [ProjectKind.Rebellion] = ("sfx_xrebellion", "pow-rebellion", "pow-propaganda"),
        [ProjectKind.SlashAndBurn] = ("sfx_xforestfirespread", "exp-flame burst", "game-fire 2"),
        [ProjectKind.Lightning] = ("sfx_xlightning_large", "amb-thunder-near", ""),
        [ProjectKind.KiHap] = ("sfx_xbattlecry2", "pow-battlecry", ""),
        [ProjectKind.Prospecting] = ("sfx_xprospecting", "pow-deep mining", ""),
        [ProjectKind.Arson] = ("sfx_xarsonspread", "exp-flame burst", "game-fire 2"),
        [ProjectKind.Plunder] = ("", "pow-stealth", ""),
        [ProjectKind.SpecializedTools] = ("sfx_xgoldsparkle", "pow-deep mining", ""),
        [ProjectKind.Rage] = ("sfx_xdbdishonor", "pow-rage", ""),
        [ProjectKind.Typhoon] = ("sfx_xlightning_large", "pow-thunderstorm", "amb-thunder-med near"),
        [ProjectKind.ChannelStorm] = ("sfx_xhurricane", "pow-hurricane", "amb-thunder-near"),
        [ProjectKind.Fireworks] = ("sfx_xfireworks", "pow-fireworks", ""),
        [ProjectKind.WarDrums] = ("sfx_xwardrums", "pow-panic war drum", ""),
        [ProjectKind.Infiltration] = ("sfx_xfieldreport", "pow-infiltration", ""),
        [ProjectKind.UnitEspionage] = ("", "pow-unit espionage", ""),
        [ProjectKind.BuildingEspionage] = ("", "pow-building espionage", ""),
        [ProjectKind.Resupply] = ("", "pow - veteran status", ""),
        [ProjectKind.Heroism] = ("sfx_xzenmaster_cast", "pow-fanaticism", ""),
        [ProjectKind.NewForest] = ("sfx_xprospecting", "pow-deep mining", ""),
        [ProjectKind.Buddhism] = ("sfx_xforce", "pow-force", ""),
    };

    // Storm looks: the ground darkens softly under the storm, heavy rain falls from high up across
    // all of it, and (except for a Monsoon) lightning bolts strike at random spots in it. The game's
    // low rain ("sfx_xcloud_rain") starts at the ground, so its drops stood on the grass like grey
    // pillars (Devin: "wierd looking pillars of smoke"); its high rain falls from four tiles up.
    // Devin (2026-12-18, "monsoon art style needs more work"): the whole high-rain file brought a
    // rainbow column and glows, its splashes and the dark mist showed as grey squares on the
    // ground, and the shadow of a hidden cloud bank lay as one hard-edged blue blot. Now only the
    // rain falls, over the whole area, and the ground under it is shaded by the terrain itself.
    private const string StormRainEffect = "sfx_xrain_highaltitude";
    private const string StormBoltEffect = "sfx_xlightning_large";
    private const float StormSpreadTiles = 4f;

    /// <summary>The rain alone in the game's high rain effect, and its splashes left out.</summary>
    private const string StormRainPart = "Rain emitter";
    private const string StormSplashPart = "Splashes";

    /// <summary>Rain loops on the inner and outer rings round the middle of a storm (one more falls in the middle).</summary>
    private const int StormInnerRing = 4;
    private const int StormOuterRing = 7;

    /// <summary>How big each rain loop is drawn.</summary>
    private const float StormRainScale = 1.3f;

    /// <summary>Seconds the shade takes to come over a storm's ground and to lift again.</summary>
    private const float StormShadeFade = 2.5f;

    /// <summary>At most this many storms shade the ground at once (the terrain shader's list).</summary>
    private const int StormShadeSlots = 8;

    private readonly Random _projectRandom = new(1234);
    private readonly Dictionary<(Vector2 Centre, int Until), (int Loop, double NextBolt)> _stormLooks = new();

    /// <summary>The rain loops of each storm besides its first (see <see cref="StartStormLook"/>).</summary>
    private readonly Dictionary<(Vector2 Centre, int Until), List<int>> _stormRain = new();

    /// <summary>
    /// The shaded ground of each storm: its middle (world x and z), how far it reaches, when it
    /// came and, once over, when it ended (the shade lifts over <see cref="StormShadeFade"/>).
    /// </summary>
    private readonly Dictionary<(Vector2 Centre, int Until), (Vector2 Middle, float Reach, float Came, float Ended)> _stormShades = new();

    private bool _stormShadeSet;

    /// <summary>
    /// Starts the looks of a land storm: the shaded ground under all of it, and rain in the middle
    /// and on two rings round it, so the whole area it covers is seen to be under the storm.
    /// Returns the first loop; the rest are kept in <see cref="_stormRain"/>.
    /// </summary>
    private int StartStormLook((Vector2 Centre, int Until) key, Vector3 middle, float reach)
    {
        var loops = new List<int>();
        foreach ((int count, float outward, float turn) in new[] { (StormInnerRing, 0.4f, 0.3f), (StormOuterRing, 0.78f, 0f) })
        {
            for (int i = 0; i < count; i++)
            {
                float angle = (float)((i + turn) * Math.Tau / count);
                Vector2 spot = key.Centre + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach * outward);
                int rain = StartEffectLoop(StormRainEffect, ToWorld(spot.X, spot.Y, GroundHeight(spot.X, spot.Y)), Basis.Identity, StormRainScale,
                    silent: true, part: StormRainPart, skip: StormSplashPart);
                if (rain > 0)
                {
                    loops.Add(rain);
                }
            }
        }

        _stormRain[key] = loops;
        LayStormShade(key, middle, reach);
        return StartEffectLoop(StormRainEffect, middle, Basis.Identity, StormRainScale, part: StormRainPart, skip: StormSplashPart);
    }

    /// <summary>Shades the ground under a land storm (the terrain shader darkens it, with soft, drifting edges).</summary>
    private void LayStormShade((Vector2 Centre, int Until) key, Vector3 middle, float reach)
    {
        _stormShades[key] = (new Vector2(middle.X, middle.Z), reach * GridSpacing, _effectClock, float.NaN);
    }

    /// <summary>Lets a storm's shade lift.</summary>
    private void RemoveStormShade((Vector2 Centre, int Until) key)
    {
        if (_stormShades.TryGetValue(key, out (Vector2 Middle, float Reach, float Came, float Ended) shade) && float.IsNaN(shade.Ended))
        {
            _stormShades[key] = shade with { Ended = _effectClock };
        }
    }

    /// <summary>Hands the terrain shader the storms that shade the ground now, each as strong as its fade allows.</summary>
    private void UpdateStormShade()
    {
        if (_ground.MaterialOverride is not ShaderMaterial ground)
        {
            return;
        }

        if (_stormShades.Count == 0)
        {
            if (_stormShadeSet)
            {
                ground.SetShaderParameter("storm_count", 0);
                _stormShadeSet = false;
            }

            return;
        }

        var spots = new Vector4[StormShadeSlots];
        int count = 0;
        List<(Vector2, int)>? lifted = null;
        foreach (((Vector2, int) key, (Vector2 middle, float reach, float came, float ended)) in _stormShades)
        {
            float strength = Math.Clamp((_effectClock - came) / StormShadeFade, 0f, 1f);
            if (!float.IsNaN(ended))
            {
                strength = Math.Min(strength, 1f - Math.Clamp((_effectClock - ended) / StormShadeFade, 0f, 1f));
                if (strength <= 0f)
                {
                    (lifted ??= new List<(Vector2, int)>()).Add(key);
                    continue;
                }
            }

            if (count < StormShadeSlots)
            {
                spots[count++] = new Vector4(middle.X, middle.Y, reach, strength);
            }
        }

        if (lifted is not null)
        {
            lifted.ForEach(key => _stormShades.Remove(key));
        }

        ground.SetShaderParameter("storm_spots", spots);
        ground.SetShaderParameter("storm_count", count);
        _stormShadeSet = true;
    }

    private int _projectsShown;

    /// <summary>Forgets what the last match showed.</summary>
    private void ResetProjectLooks()
    {
        foreach ((int loop, _) in _stormLooks.Values)
        {
            StopEffectLoop(loop);
        }

        _stormLooks.Clear();
        foreach (List<int> loops in _stormRain.Values)
        {
            loops.ForEach(StopEffectLoop);
        }

        _stormRain.Clear();
        _stormShades.Clear();
        UpdateStormShade();
        _projectsShown = 0;
    }

    /// <summary>Shows projects used since the last frame and keeps the storms going.</summary>
    private void ShowProjects()
    {
        if (_world is null)
        {
            return;
        }

        IReadOnlyList<SimWorld.ProjectUse> used = _world.ProjectsUsed;
        for (; _projectsShown < used.Count; _projectsShown++)
        {
            ShowProject(used[_projectsShown]);
        }

        ShowStorms();
    }

    private void ShowProject(SimWorld.ProjectUse use)
    {
        if (!ProjectLooks.TryGetValue(use.Kind, out (string Effect, string Sound, string Extra) look))
        {
            return;
        }

        // A project with no place happens at the user's town centre; one aimed at a place, there.
        Vector2 tile = use.At == FixVector2.Zero ? HomeOf(use.Player) : ToVector(use.At);
        bool seen = use.Player == _humanPlayer || _humanPlayer < 0
            || _world!.IsTileExplored(_humanPlayer, (int)tile.X, (int)tile.Y);
        if (!seen)
        {
            return;
        }

        Vector3 at = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y));
        if (look.Effect.Length > 0 && use.Kind is not (ProjectKind.Typhoon or ProjectKind.ChannelStorm))
        {
            PlayEffect(look.Effect, at, Basis.Identity, 1f);
        }

        // The user hears their own project wherever they look; others' only near the view.
        Vector2? heardAt = use.Player == _humanPlayer ? null : tile;
        if (look.Sound.Length > 0)
        {
            Sounds?.Play(look.Sound, 1f, heardAt);
        }

        if (look.Extra.Length > 0)
        {
            Sounds?.Play(look.Extra, 1f, heardAt);
        }
    }

    /// <summary>The middle of a player's town centre (or the view's centre when it has none).</summary>
    private Vector2 HomeOf(int player)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world!.IsAlive(id) && _world.GetOwner(id) == player
                && _playUnits[id].Group.Model.Name.Contains("Town Center", StringComparison.OrdinalIgnoreCase))
            {
                return _playUnits[id].Current;
            }
        }

        return new Vector2(_target.X / GridSpacing, -_target.Z / GridSpacing);
    }

    /// <summary>Clouds, rain and lightning over every storm that rages now; stops the looks of those that ended.</summary>
    private void ShowStorms()
    {
        IReadOnlyList<SimWorld.Storm> storms = _world!.Storms;
        UpdateStormShade();
        var live = new HashSet<(Vector2, int)>();
        foreach (SimWorld.Storm storm in storms)
        {
            Vector2 centre = ToVector(storm.Centre);
            var key = (centre, storm.Until);
            live.Add(key);
            if (!_stormLooks.TryGetValue(key, out (int Loop, double NextBolt) look))
            {
                Vector3 middle = ToWorld(centre.X, centre.Y, GroundHeight(centre.X, centre.Y));
                int loop = storm.Naval
                    ? StartEffectLoop("sfx_xhurricane", middle, Basis.Identity, 1f)
                    : StartStormLook(key, middle, storm.Rain ? SimWorld.MonsoonRadius.ToFloat() : StormSpreadTiles);
                look = (loop, _effectClock);
            }

            // A Monsoon is rain alone; the other storms throw lightning.
            if (!storm.Rain && _effectClock >= look.NextBolt)
            {
                // A bolt somewhere in the storm, and its thunder, every second or so.
                float angle = (float)(_projectRandom.NextDouble() * Math.Tau);
                float reach = (float)Math.Sqrt(_projectRandom.NextDouble()) * StormSpreadTiles;
                Vector2 spot = centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach;
                bool seen = _humanPlayer < 0 || storm.Owner == _humanPlayer || _world.IsTileExplored(_humanPlayer, (int)spot.X, (int)spot.Y);
                if (seen)
                {
                    PlayEffect(StormBoltEffect, ToWorld(spot.X, spot.Y, GroundHeight(spot.X, spot.Y)), Basis.Identity, 1f);
                    PlayEffectSound(storm.Naval ? "amb-thunder-near" : "amb-thunder-med near", ToWorld(spot.X, spot.Y, 0f));
                }

                look.NextBolt = _effectClock + 0.7 + (_projectRandom.NextDouble() * 1.1);
            }

            _stormLooks[key] = look;
        }

        if (_stormLooks.Count > live.Count)
        {
            foreach ((Vector2, int) gone in new List<(Vector2, int)>(_stormLooks.Keys))
            {
                if (!live.Contains(gone))
                {
                    StopEffectLoop(_stormLooks[gone].Loop);
                    _stormLooks.Remove(gone);
                    if (_stormRain.Remove(gone, out List<int>? rest))
                    {
                        rest.ForEach(StopEffectLoop);
                    }

                    RemoveStormShade(gone);
                }
            }
        }
    }
}
