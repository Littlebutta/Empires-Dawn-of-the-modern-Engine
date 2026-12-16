using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-fishing): the human player builds a dock, makes a fishing boat, and
/// sends it to the nearest fish the way a right-click does; the catch is reported as it comes in.
/// </summary>
public partial class TerrainView
{
    private bool _fishingTest;
    private int _fishingDock = -1;
    private int _fishingBoat = -1;
    private int _fishingNode = -1;
    private int _fishingFoodBefore;
    private int _fishingSentTick;

    public string RunFishingTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Fishing test: no match is running";
        }

        UseCheat(CheatCode.Gooch);
        _fishingTest = true;
        return $"Fishing test: {RunBuildTest(_humanPlayer, "Dock")}";
    }

    private void StepFishingTest()
    {
        if (!_fishingTest || _world is null)
        {
            return;
        }

        if (_fishingDock < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_world.IsUnderConstruction(id)
                    && _world.IsShoreBuildingType(_world.GetTypeId(id)))
                {
                    _fishingDock = id;
                    Production? boat = _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? made)
                        ? made.Find(item => item.Name.Contains("Fishing", StringComparison.OrdinalIgnoreCase))
                        : null;
                    if (boat is null)
                    {
                        GD.Print("Fishing test: the dock makes no fishing boat");
                        _fishingTest = false;
                        return;
                    }

                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Train, new[] { id }, FixVector2.Zero, boat.TypeId));
                    GD.Print($"Fishing test: dock {id} finished at tick {_world.Tick}; training '{boat.Name}'");
                    break;
                }
            }

            return;
        }

        if (_fishingBoat < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && _world.IsShip(id) && _world.IsGatherer(id))
                {
                    _fishingBoat = id;
                    Vector2 at = ToVector(_world.GetPosition(id));
                    float best = float.MaxValue;
                    for (int node = 0; node < _world.ResourceNodeCount; node++)
                    {
                        if (_world.IsWaterNode(node) && _world.GetNodeAmount(node) > 0)
                        {
                            float away = ToVector(_world.GetNodePosition(node)).DistanceTo(at);
                            if (away < best)
                            {
                                best = away;
                                _fishingNode = node;
                            }
                        }
                    }

                    if (_fishingNode < 0)
                    {
                        GD.Print("Fishing test: no fish on the map");
                        foreach (PlacedGroup g in _placedGroups)
                        {
                            if (g.Model.Name.Contains("Fish", StringComparison.OrdinalIgnoreCase))
                            {
                                GD.Print($"Fishing test: group {g.Model.Name} fam {g.Model.FamilyId} yield {g.Model.YieldKind} speed {g.Model.Speed} items {g.Items.Count}");
                            }
                        }
                        _fishingTest = false;
                        return;
                    }

                    _selected.Clear();
                    _selected.Add(id);
                    _fishingFoodBefore = _world.GetStockpile(_humanPlayer, ResourceKind.Food);
                    _fishingSentTick = _world.Tick;
                    bool sent = OrderGather(_fishingNode);
                    GD.Print($"Fishing test: boat {id} at {at.X:0.0}, {at.Y:0.0} sent ({sent}) to fish {_fishingNode} {best:0.0} tiles away; may gather {_world.MayGather(id, _fishingNode)}");
                    break;
                }
            }

            return;
        }

        int since = _world.Tick - _fishingSentTick;
        if (since > 0 && since % (10 * SimWorld.TicksPerSecond) == 0)
        {
            Vector2 at = ToVector(_world.GetPosition(_fishingBoat));
            GD.Print($"Fishing test: {since / SimWorld.TicksPerSecond} s: boat at {at.X:0.0}, {at.Y:0.0}, gathering {_world.IsGathering(_fishingBoat)}, carrying {_world.GetCarriedAmount(_fishingBoat)}, "
                + $"fish left {_world.GetNodeAmount(_fishingNode)}, food +{_world.GetStockpile(_humanPlayer, ResourceKind.Food) - _fishingFoodBefore}");
        }
    }
}
