using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Check option <c>--economy-report=N</c>: every N simulation ticks, one line per player with its age,
/// citizens (in brackets the idle ones, and those sheltering in houses or carried aboard), soldiers (aircraft among them), buildings, people against room, citizens on each
/// resource (wood, stone, food, gold, iron) and how many of them are at work there or standing, what was handed in since the last line, the
/// average tiles from the worked resources to the nearest drop-off (trip), the next age's
/// price, the building being saved for, farms (granaries, plots with food, plots used up) and stockpile. Used to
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
        var sheltered = new int[players];
        var soldiers = new int[players];
        var aircraft = new int[players];
        var buildings = new int[players];
        var onKind = new int[players, 5];
        var carrying = new int[players];
        var harvesting = new int[players, 5];
        var standing = new int[players, 5];
        var trip = new float[players, 5];
        // England's food warehouses pay food by themselves instead of planting plots.
        var warehouses = new int[players];
        var drops = new Dictionary<(int, ResourceKind), List<Vector2>>();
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
                if (IsFoodWarehouse(_world.GetTypeId(id)) && !_world.IsUnderConstruction(id))
                {
                    warehouses[owner]++;
                }
            }
            else if (_world.IsGatherer(id))
            {
                citizens[owner]++;
                int node = _world.GetGatherNode(id);
                if (node >= 0)
                {
                    int kind = Math.Clamp((int)_world.GetNodeKind(node), 0, 4);
                    onKind[owner, kind]++;
                    ResourceKind nodeKind = _world.GetNodeKind(node);
                    if (!drops.TryGetValue((owner, nodeKind), out List<Vector2>? places))
                    {
                        places = DropOffsOf(owner, nodeKind);
                        drops[(owner, nodeKind)] = places;
                    }

                    FixVector2 at = _world.GetNodePosition(node);
                    var spot = new Vector2(at.X.ToFloat(), at.Y.ToFloat());
                    float nearest = 0f;
                    foreach (Vector2 place in places)
                    {
                        float distance = MapDistance(place, spot);
                        nearest = nearest == 0f || distance < nearest ? distance : nearest;
                    }

                    trip[owner, kind] += nearest;
                    if (_world.IsHarvesting(id))
                    {
                        harvesting[owner, kind]++;
                    }
                    else if (!_world.IsMoving(id))
                    {
                        standing[owner, kind]++;
                    }
                }

                if (_world.GetCarriedAmount(id) > 0 && _world.IsMoving(id))
                {
                    carrying[owner]++;
                }
                if (_world.IsStowed(id) || _world.IsSheltering(id))
                {
                    sheltered[owner]++;
                }
                else if (_world.GetGatherNode(id) < 0 && !_world.IsMoving(id) && !_world.IsConstructing(id) && _world.GetTarget(id) < 0)
                {
                    idle[owner]++;
                }
            }
            else
            {
                soldiers[owner]++;
                aircraft[owner] += _world.IsAircraft(id) ? 1 : 0;
            }
        }

        // Granaries standing, their plots with food left, and plots used up (waiting to be replanted).
        var granaries = new HashSet<int>[players];
        var plotsLeft = new int[players];
        var plotsSpent = new int[players];
        for (int player = 0; player < players; player++)
        {
            granaries[player] = new HashSet<int>();
        }

        foreach (FarmPlot plot in _world.FarmPlots)
        {
            int owner = _world.GetOwner(plot.Granary);
            if (!_world.IsAlive(plot.Granary) || owner <= SimWorld.NeutralPlayer || owner >= players)
            {
                continue;
            }

            granaries[owner].Add(plot.Granary);
            if (_world.GetNodeAmount(plot.Node) > 0)
            {
                plotsLeft[owner]++;
            }
            else
            {
                plotsSpent[owner]++;
            }
        }

        var text = new StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"Economy at {_world.Tick / 20 / 60}:{_world.Tick / 20 % 60:00}");
        // Player 0 is the world; the players keep the numbers the rest of the log gives them.
        for (int player = 1; player < players; player++)
        {
            // Average tiles from the worked resource to the nearest drop-off, by kind.
            int who = player;
            string Trip(int kind) => (trip[who, kind] / Math.Max(1, onKind[who, kind])).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            int room = _world.GetPopulationCapacity(player);
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $" | P{player} {StyleOf(player)} age {_world.GetEpoch(player)}{(_world.IsAdvancing(player) ? "+" : string.Empty)} cit {citizens[player]}({idle[player]} idle{(sheltered[player] > 0 ? $", {sheltered[player]} sheltered" : string.Empty)}) sol {soldiers[player]}(air {aircraft[player]}) bld {buildings[player]} pop {_world.GetPopulation(player)}/{(room == int.MaxValue ? "-" : room.ToString(System.Globalization.CultureInfo.InvariantCulture))}"
                + $" on[{onKind[player, 0]},{onKind[player, 1]},{onKind[player, 2]},{onKind[player, 3]},{onKind[player, 4]}] working[{harvesting[player, 0]},{harvesting[player, 1]},{harvesting[player, 2]},{harvesting[player, 3]},{harvesting[player, 4]}] standing[{standing[player, 0]},{standing[player, 1]},{standing[player, 2]},{standing[player, 3]},{standing[player, 4]}] handed in W{GatheredSinceLast(player, ResourceKind.Wood)} S{GatheredSinceLast(player, ResourceKind.Stone)} F{GatheredSinceLast(player, ResourceKind.Food)} G{GatheredSinceLast(player, ResourceKind.Gold)} trip[{Trip(0)},{Trip(1)},{Trip(2)},{Trip(3)}] walking-loaded {carrying[player]} next {Short(NextAdvanceCost(player))} saving {Short(_computerSaving.TryGetValue(player, out TrainCost saving) ? saving : default)}{(_computerSavingFor.TryGetValue(player, out string? savingFor) ? $" ({savingFor})" : string.Empty)} techs {TechsResearched(player)} farms[{granaries[player].Count} granaries, {plotsLeft[player]} plots, {plotsSpent[player]} used up{(warehouses[player] > 0 ? $", {warehouses[player]} food warehouses" : string.Empty)}]"
                + $" F{_world.GetStockpile(player, ResourceKind.Food)} W{_world.GetStockpile(player, ResourceKind.Wood)} S{_world.GetStockpile(player, ResourceKind.Stone)} G{_world.GetStockpile(player, ResourceKind.Gold)}");
        }

        GD.Print(text.ToString());
    }

    private static string Short(TrainCost cost) => $"{cost.Wood}w {cost.Stone}s {cost.Food}f {cost.Gold}g";

    /// <summary>How many technologies (not advances) the player has finished.</summary>
    private string TechsResearched(int player)
    {
        var done = new HashSet<int>();
        var upgrades = new HashSet<int>();
        foreach (List<Research> list in _researchAt.Values)
        {
            foreach (Research item in list)
            {
                if (item.Effect is not null && _world!.HasResearched(player, item.Id))
                {
                    done.Add(item.Id);
                    if (item.Effect.Kind == ResearchEffectKind.Upgrade)
                    {
                        upgrades.Add(item.Id);
                    }
                }
            }
        }

        // Kinds of the player's units given an innovation.
        var innovated = new HashSet<int>();
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == player && _world.GetInnovation(player, _world.GetTypeId(id)) is not null)
            {
                innovated.Add(_world.GetTypeId(id));
            }
        }

        return $"{done.Count} (upgrades {upgrades.Count}, innovated kinds {innovated.Count})";
    }
}
