using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>The lobby's match settings put into the match: ages, population, teams and the rest.</summary>
public partial class TerrainView
{
    /// <summary>Nations that never need houses (the game's help texts 24160 to 24162: Franks, French, Germans).</summary>
    private static readonly string[] NoHouseNations = { "Franks", "France", "Germany" };

    /// <summary>The nation the human player became through a later starting age; told to the owner with the first epoch change.</summary>
    private Nation? _startNation;

    /// <summary>The lobby's settings for the next match; set before <see cref="StartSkirmish"/>.</summary>
    public MatchRules Rules { get; set; } = new();

    /// <summary>The speed the next match starts at, as a place in <see cref="GameSpeeds"/>.</summary>
    public int StartSpeed { get; set; } = NormalSpeed;

    /// <summary>True when a nation needs no houses for room.</summary>
    public static bool NeedsNoHouses(Nation nation) => Array.IndexOf(NoHouseNations, nation.Name) >= 0;

    /// <summary>
    /// Puts the settings in place once every player has their first units and stockpiles:
    /// advances to the starting age (each medieval nation joining a World War nation of its own
    /// side), then the simulation's own rules.
    /// </summary>
    private void ApplyMatchRules(SortedSet<int> players)
    {
        if (_world is null)
        {
            return;
        }

        ResetMatchEnd();
        int count = 0;
        foreach (int player in players)
        {
            if (player == SimWorld.NeutralPlayer)
            {
                continue;
            }

            count = Math.Max(count, player);
            if (Rules.StartEpoch > FirstEpoch && !_world.IsHerdPlayer(player))
            {
                AdvanceToStartingAge(player, Rules.StartEpoch);
            }
        }

        // The advances are done by hand above; the simulation only checks the epoch afterwards.
        _world.ApplyRules(Rules with { StartEpoch = 0 }, count);
        foreach (int player in players)
        {
            if (PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? nation))
            {
                _world.SetNoHousesNeeded(player, NeedsNoHouses(nation));
            }
        }

        GameSpeed = Math.Clamp(StartSpeed, 0, GameSpeeds.Count - 1);
        var told = new List<string>();
        foreach (int player in players)
        {
            if (player != SimWorld.NeutralPlayer)
            {
                string nation = PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? known) ? known.Name : "?";
                int room = _world.GetPopulationCapacity(player);
                told.Add($"{player}: {nation}, epoch {_world.GetEpoch(player)}, team {_world.GetTeam(player)}, people {_world.GetPopulation(player)}/{(room == int.MaxValue ? "-" : room.ToString(System.Globalization.CultureInfo.InvariantCulture))}, wood {_world.GetStockpile(player, ResourceKind.Wood)}, food {_world.GetStockpile(player, ResourceKind.Food)}, stone {_world.GetStockpile(player, ResourceKind.Stone)}");
            }
        }

        GD.Print($"Match rules: {Rules.Variant}, ages {Rules.StartEpoch}-{Rules.EndEpoch}, limit {Rules.PopulationLimit}, deathmatch {Rules.Deathmatch}, reveal {Rules.RevealMap}, lock {Rules.LockTeams}, wonders {Rules.WondersForVictory}, day cycle {Rules.DayCycleMinutes} min. " + string.Join("; ", told));
        if (Rules.StartEpoch > FirstEpoch && _humanPlayer > 0)
        {
            // The next look at the epoch tells the bar, music and nation art about the jump.
            _shownEpoch = FirstEpoch;
        }
    }

    /// <summary>Finishes a player's age advances one after another until the starting age.</summary>
    private void AdvanceToStartingAge(int player, int epoch)
    {
        // The pictures learn the types they were placed as first, so that the conversions below
        // (a modern nation's Town Centre for the English one) show on the next frame.
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].TypeId < 0)
            {
                _playUnits[id].TypeId = _world.GetTypeId(id);
                _playUnits[id].Owner = _world.GetOwner(id);
            }
        }

        for (int step = 0; step < 8 && _world!.GetEpoch(player) < epoch; step++)
        {
            int from = _world.GetEpoch(player);
            Research? advance = FindAdvance(player, from);
            if (advance is null)
            {
                _world.SetEpoch(player, epoch);
                return;
            }

            _world.GrantAdvance(player, advance.Id);
            if (_world.GetEpoch(player) <= from)
            {
                _world.SetEpoch(player, from + 1);
            }

            if (advance.Becomes is { } nation)
            {
                var nations = PlayerNations is null ? new Dictionary<int, Nation>() : new Dictionary<int, Nation>(PlayerNations);
                nations[player] = nation;
                PlayerNations = nations;
                if (player == _humanPlayer)
                {
                    _startNation = nation;
                }
            }
        }

        // The pictures follow the converted types on the next frame, as after a played advance.
    }

    /// <summary>
    /// The advance out of an epoch that one of the player's buildings offers. Where it is the
    /// choice of a World War nation, one of the player's own side, picked by player number so
    /// that every computer of a network match picks the same.
    /// </summary>
    private Research? FindAdvance(int player, int fromEpoch)
    {
        var choices = new List<Research>();
        Nation? own = PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? known) ? known : null;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world!.IsAlive(id) || _world.GetOwner(id) != player
                || !_researchAt.TryGetValue(_world.GetTypeId(id), out List<Research>? offered))
            {
                continue;
            }

            foreach (Research research in offered)
            {
                if (research.FromEpoch == fromEpoch && research.Effect is null && (research.Becomes is null || own is null || own.MayBecome(research.Becomes))
                    && !choices.Exists(other => other.Id == research.Id))
                {
                    choices.Add(research);
                }
            }

            if (choices.Count > 0)
            {
                break;
            }
        }

        return choices.Count == 0 ? null : choices[(player - 1) % choices.Count];
    }
}
