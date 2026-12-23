using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players and the modern nations' wonders (Trafalgar Square, the Brandenburg Gate, the
/// Lincoln Memorial, the Kremlin, Notre Dame: 1000 of each resource, 15 minutes of one citizen's
/// work, and a power for as long as they stand). Before, no computer player ever built one: a
/// town in its last age went on saving thousands it had no use for. Now a town in its last age
/// with half of a wonder's price in stock puts one at the end of its plan; with Wonders For
/// Victory on, early in the plan as soon as the wonder is on offer, and its armies go for an enemy
/// wonder they know of before anything else. Several citizens work on a wonder at once, beside
/// the rest of the plan.
/// </summary>
public partial class TerrainView
{
    /// <summary>The name of the wonder's build plan entry.</summary>
    private const string WonderEntry = "Wonder";

    /// <summary>Citizens a computer player keeps at work on its wonder (about two and a half minutes for 15 minutes of work).</summary>
    private const int WonderHands = 6;

    /// <summary>How much nearer an enemy wonder counts when an army picks its target with Wonders For Victory on.</summary>
    private const float WonderTargetPull = 0.05f;

    /// <summary>The wonder types, noted as the productions are read.</summary>
    private readonly HashSet<int> _wonderTypes = new();

    /// <summary>The wonder the player's citizens can put up now, or null.</summary>
    private Production? WonderOf(int player, List<Production> can) =>
        can.Find(item => _wonderTypes.Contains(item.TypeId) && _world!.IsTypeAvailable(player, item.TypeId));

    /// <summary>
    /// When the player can put up a wonder and has none (standing or begun): with Wonders For
    /// Victory on, one after the first entries of the plan; otherwise, in the last age and with
    /// half of each resource it costs in stock, one at the plan's end, saved for once all else stands.
    /// </summary>
    private void AddWonder(int player, List<Production> can, Dictionary<int, int> have, List<(string Name, int Count)> plan)
    {
        Production? wonder = WonderOf(player, can);
        if (wonder is null || have.GetValueOrDefault(wonder.TypeId) > 0)
        {
            return;
        }

        if (_world!.Rules.WondersForVictory)
        {
            plan.Insert(Math.Min(8, plan.Count), (WonderEntry, 1));
            return;
        }

        // The last age: no advance on offer (with no age limit set, the last is World War II).
        TrainCost cost = wonder.Cost;
        if ((_world.IsBeyondLastEpoch(_world.GetEpoch(player) + 1) || NextAdvanceCost(player) == default)
            && _world.GetStockpile(player, ResourceKind.Food) * 2 >= cost.Food
            && _world.GetStockpile(player, ResourceKind.Wood) * 2 >= cost.Wood
            && _world.GetStockpile(player, ResourceKind.Stone) * 2 >= cost.Stone
            && _world.GetStockpile(player, ResourceKind.Gold) * 2 >= cost.Gold)
        {
            plan.Add((WonderEntry, 1));
        }
    }

    /// <summary>
    /// Keeps <see cref="WonderHands"/> citizens on a begun wonder: the nearest ones not already
    /// building, boarding or sheltering are sent from their work.
    /// </summary>
    private void StaffWonder(int player, int site)
    {
        if (_world is null)
        {
            return;
        }

        int hands = 0;
        var free = new List<(float Distance, int Id)>();
        Vector2 at = _playUnits[site].Current;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            if (_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player || !_world.IsGatherer(id) || _world.IsShip(id))
            {
                continue;
            }

            int job = _world.GetBuildJob(id);
            if (job == site)
            {
                hands++;
            }
            else if (job < 0 && !_world.IsStowed(id) && !_world.IsSheltering(id) && _world.GetBoardingTarget(id) < 0
                && _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? makes) && makes.Count > 0)
            {
                free.Add((MapDistanceSquared(_playUnits[id].Current, at), id));
            }
        }

        // Never the town's last few hands on the fields and in the woods.
        int wanted = Math.Min(WonderHands - hands, free.Count - WonderHands);
        if (wanted <= 0)
        {
            return;
        }

        free.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Id.CompareTo(b.Id));
        var sent = new int[wanted];
        for (int i = 0; i < wanted; i++)
        {
            sent[i] = free[i].Id;
        }

        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Assist, sent, FixVector2.Zero, site));
    }

    /// <summary>True when Wonders For Victory is on and the unit is a wonder.</summary>
    private bool IsVictoryWonder(int id) =>
        _world is not null && _world.Rules.WondersForVictory && _playUnits[id].Building && _wonderTypes.Contains(_world.GetTypeId(id));
}
