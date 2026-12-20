using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Check option <c>--economy-report=N</c>: every N simulation ticks, one line per player with its age,
/// citizens (idle ones in brackets), soldiers, buildings, people against room, citizens on each
/// resource (wood, stone, food, gold, iron), what was handed in since the last line, the next age's
/// price, the building being saved for, and stockpile. Used to
/// watch how the computer players grow over a long automated match.
/// </summary>
public partial class TerrainView
{
    /// <summary>Ticks between economy lines; 0 prints none.</summary>
    public int EconomyReportEvery { get; set; }

    private readonly Dictionary<(int Player, ResourceKind Kind), long> _gatheredBefore = new();

    /// <summary>What the player's gatherers handed in of a resource since the last line.</summary>
    private long GatheredSinceLast(int player, ResourceKind kind)
    {
        long now = _world!.GetGathered(player, kind);
        long before = _gatheredBefore.GetValueOrDefault((player, kind));
        _gatheredBefore[(player, kind)] = now;
        return now - before;
    }

    private void PrintEconomyReport()
    {
        if (_world is null || EconomyReportEvery <= 0 || _world.Tick % EconomyReportEvery != 0)
        {
            return;
        }

        int players = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int owner = _world.GetOwner(id);
            if (owner != SimWorld.NeutralPlayer)
            {
                players = Math.Max(players, owner + 1);
            }
        }

        var citizens = new int[players];
        var idle = new int[players];
        var soldiers = new int[players];
        var buildings = new int[players];
        var onKind = new int[players, 5];
        var carrying = new int[players];
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int owner = _world.GetOwner(id);
            if (!_world.IsAlive(id) || owner == SimWorld.NeutralPlayer || owner >= players)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                buildings[owner]++;
            }
            else if (_world.IsGatherer(id))
            {
                citizens[owner]++;
                int node = _world.GetGatherNode(id);
                if (node >= 0)
                {
                    onKind[owner, Math.Clamp((int)_world.GetNodeKind(node), 0, 4)]++;
                }

                if (_world.GetCarriedAmount(id) > 0 && _world.IsMoving(id))
                {
                    carrying[owner]++;
                }
                if (_world.GetGatherNode(id) < 0 && !_world.IsMoving(id) && !_world.IsConstructing(id))
                {
                    idle[owner]++;
                }
            }
            else
            {
                soldiers[owner]++;
            }
        }

        var text = new StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"Economy at {_world.Tick / 20 / 60}:{_world.Tick / 20 % 60:00}");
        for (int player = 0; player < players; player++)
        {
            int room = _world.GetPopulationCapacity(player);
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $" | P{player + 1} {StyleOf(player)} age {_world.GetEpoch(player)}{(_world.IsAdvancing(player) ? "+" : string.Empty)} cit {citizens[player]}({idle[player]}) sol {soldiers[player]} bld {buildings[player]} pop {_world.GetPopulation(player)}/{(room == int.MaxValue ? "-" : room.ToString(System.Globalization.CultureInfo.InvariantCulture))}"
                + $" on[{onKind[player, 0]},{onKind[player, 1]},{onKind[player, 2]},{onKind[player, 3]},{onKind[player, 4]}] handed in W{GatheredSinceLast(player, ResourceKind.Wood)} S{GatheredSinceLast(player, ResourceKind.Stone)} F{GatheredSinceLast(player, ResourceKind.Food)} G{GatheredSinceLast(player, ResourceKind.Gold)} walking-loaded {carrying[player]} next {Short(NextAdvanceCost(player))} saving {Short(_computerSaving.TryGetValue(player, out TrainCost saving) ? saving : default)}"
                + $" F{_world.GetStockpile(player, ResourceKind.Food)} W{_world.GetStockpile(player, ResourceKind.Wood)} S{_world.GetStockpile(player, ResourceKind.Stone)} G{_world.GetStockpile(player, ResourceKind.Gold)}");
        }

        GD.Print(text.ToString());
    }

    private static string Short(TrainCost cost) => $"{cost.Wood}w {cost.Stone}s {cost.Food}f {cost.Gold}g";
}
