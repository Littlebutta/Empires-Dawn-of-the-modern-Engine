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

    // Storm looks: a cloud with rain over the middle, and lightning bolts at random spots in it.
    private const string StormCloudEffect = "sfx_xcloud_rain";
    private const string StormBoltEffect = "sfx_xlightning_large";
    private const float StormSpreadTiles = 4f;

    private readonly Random _projectRandom = new(1234);
    private readonly Dictionary<(Vector2 Centre, int Until), (int Loop, double NextBolt)> _stormLooks = new();
    private int _projectsShown;

    /// <summary>Forgets what the last match showed.</summary>
    private void ResetProjectLooks()
    {
        foreach ((int loop, _) in _stormLooks.Values)
        {
            StopEffectLoop(loop);
        }

        _stormLooks.Clear();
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
        var live = new HashSet<(Vector2, int)>();
        foreach (SimWorld.Storm storm in storms)
        {
            Vector2 centre = ToVector(storm.Centre);
            var key = (centre, storm.Until);
            live.Add(key);
            if (!_stormLooks.TryGetValue(key, out (int Loop, double NextBolt) look))
            {
                Vector3 middle = ToWorld(centre.X, centre.Y, GroundHeight(centre.X, centre.Y));
                int loop = StartEffectLoop(storm.Naval ? "sfx_xhurricane" : StormCloudEffect, middle, Basis.Identity, storm.Rain ? 1.5f : 1f);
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
                }
            }
        }
    }
}
