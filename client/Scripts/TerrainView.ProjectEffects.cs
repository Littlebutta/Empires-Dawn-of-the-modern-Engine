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

    // Storm looks: a dark cloud over the place, heavy rain falling from high up across all of it,
    // and (except for a Monsoon) lightning bolts at random spots in it. The game's low rain
    // ("sfx_xcloud_rain") starts at the ground, so its drops stood on the grass like grey pillars
    // (Devin: "wierd looking pillars of smoke"); its high rain falls from four tiles up.
    private const string StormRainEffect = "sfx_xrain_highaltitude";
    private const string StormShadowEffect = "sfx_xcloud_shadow";
    private const string StormBoltEffect = "sfx_xlightning_large";
    private const float StormSpreadTiles = 4f;

    /// <summary>The rain alone in the game's high rain effect.</summary>
    private const string StormRainPart = "Rain emitter";

    /// <summary>How many rain loops stand round the middle of a storm, besides the one in it.</summary>
    private const int StormRainRing = 5;

    private readonly Random _projectRandom = new(1234);
    private readonly Dictionary<(Vector2 Centre, int Until), (int Loop, double NextBolt)> _stormLooks = new();

    /// <summary>The rain and cloud loops of each storm besides its first (see <see cref="StartStormLook"/>).</summary>
    private readonly Dictionary<(Vector2 Centre, int Until), List<int>> _stormRain = new();

    /// <summary>
    /// Starts the looks of a land storm: the dark cloud's shadow over all of it, rain in the
    /// middle and in a ring round it, so the whole area it covers is seen to be under the storm.
    /// Returns the first loop; the rest are kept in <see cref="_stormRain"/>.
    /// </summary>
    private int StartStormLook((Vector2 Centre, int Until) key, Vector3 middle, float reach)
    {
        var loops = new List<int>();
        // One dark mist every few seconds lies over the place (the whole file would lay one a second).
        int shadow = StartEffectLoop(StormShadowEffect, middle, Basis.Identity, reach / 4f, silent: true, part: "Cloud Generator");
        if (shadow > 0)
        {
            loops.Add(shadow);
        }

        for (int i = 0; i < StormRainRing; i++)
        {
            float angle = (float)(i * Math.Tau / StormRainRing);
            Vector2 spot = key.Centre + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach * 0.6f);
            int rain = StartEffectLoop(StormRainEffect, ToWorld(spot.X, spot.Y, GroundHeight(spot.X, spot.Y)), Basis.Identity, 1f, silent: true, part: StormRainPart);
            if (rain > 0)
            {
                loops.Add(rain);
            }
        }

        _stormRain[key] = loops;
        LayStormCloud(key, middle, reach);

        // The rest of the game's storm (low clouds, dim flashes, a rainbow as it clears) once, and the rain kept up.
        PlayEffect(StormRainEffect, middle, Basis.Identity, 1.2f);
        return StartEffectLoop(StormRainEffect, middle, Basis.Identity, 1.2f, part: StormRainPart);
    }
    /// <summary>
    /// The unseen cloud bank over each land storm and the ground point its shadow must cover
    /// (see <see cref="LayStormCloud"/>).
    /// </summary>
    private readonly Dictionary<(Vector2 Centre, int Until), (Node3D Bank, Vector3 Ground)> _stormClouds = new();

    private static StandardMaterial3D? _stormShadeLook;

    /// <summary>Height of a storm's cloud bank over the ground, in tiles.</summary>
    private const float StormCloudHeight = 6f;

    /// <summary>
    /// Hangs an unseen bank of cloud over a land storm whose shadow darkens the whole place it
    /// covers, so a Monsoon reads at a glance as weather (the rain falls from it). Only its
    /// shadow shows: a solid cloud would hide the fight beneath from the camera.
    /// </summary>
    private void LayStormCloud((Vector2 Centre, int Until) key, Vector3 middle, float reach)
    {
        RemoveStormCloud(key);
        _stormShadeLook ??= new StandardMaterial3D { AlbedoColor = Colors.Black };
        var bank = new Node3D { Name = "StormCloud" };
        var rng = new Random(((int)key.Centre.X * 7919) ^ ((int)key.Centre.Y * 104729));
        int puffs = Math.Clamp((int)(reach * reach * 0.6f), 8, 40);
        for (int i = 0; i < puffs; i++)
        {
            float angle = (float)(rng.NextDouble() * Math.Tau);
            float outward = (float)Math.Sqrt(rng.NextDouble()) * reach * 0.7f;
            float size = (0.25f + ((float)rng.NextDouble() * 0.2f)) * reach;
            bank.AddChild(new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = size, Height = size * 0.5f, RadialSegments = 12, Rings = 4 },
                MaterialOverride = _stormShadeLook,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
                Position = new Vector3(MathF.Cos(angle) * outward, (float)rng.NextDouble() * 0.6f, MathF.Sin(angle) * outward),
            });
        }

        EnsureEffectRoot();
        _effectRoot!.AddChild(bank);
        _stormClouds[key] = (bank, middle);
        PlaceStormCloud(bank, middle);
    }

    /// <summary>Puts a cloud bank up the sun's line from its ground point, so its shadow falls there.</summary>
    private void PlaceStormCloud(Node3D bank, Vector3 ground)
    {
        Vector3 shine = -_sun.GlobalTransform.Basis.Z;
        float down = Math.Max(-shine.Y, 0.25f);
        bank.Position = ground - (shine * (StormCloudHeight / down));
    }

    /// <summary>Keeps every cloud bank's shadow on its storm as the sun moves.</summary>
    private void FollowSunWithStormClouds()
    {
        foreach ((Node3D bank, Vector3 ground) in _stormClouds.Values)
        {
            PlaceStormCloud(bank, ground);
        }
    }

    /// <summary>Takes down a storm's cloud bank.</summary>
    private void RemoveStormCloud((Vector2 Centre, int Until) key)
    {
        if (_stormClouds.Remove(key, out (Node3D Bank, Vector3 Ground) cloud))
        {
            cloud.Bank.QueueFree();
        }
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
        foreach ((Node3D bank, _) in _stormClouds.Values)
        {
            bank.QueueFree();
        }

        _stormClouds.Clear();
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
        FollowSunWithStormClouds();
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

                    RemoveStormCloud(gone);
                }
            }
        }
    }
}
