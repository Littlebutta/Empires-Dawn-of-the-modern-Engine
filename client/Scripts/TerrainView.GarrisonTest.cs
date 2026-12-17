using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-garrison): the human player builds a house and a settlement, rings
/// the Town Bell and sends everyone back to work, then fills the settlement with citizens until
/// it becomes a town centre. Each step is reported in the log.
/// </summary>
public partial class TerrainView
{
    private int _garrisonTest;
    private int _garrisonHouse = -1;
    private int _garrisonSettlement = -1;
    private int _garrisonTick;

    public string RunGarrisonTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Garrison test: no match is running";
        }

        UseCheat(CheatCode.Gooch);
        _garrisonTest = 1;
        return $"Garrison test: {RunBuildTest(_humanPlayer, "House")}";
    }

    private int OwnFinished(Predicate<int> wanted)
    {
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_world.IsUnderConstruction(id) && wanted(id))
            {
                return id;
            }
        }

        return -1;
    }

    private void StepGarrisonTest()
    {
        if (_garrisonTest == 0 || _world is null)
        {
            return;
        }

        switch (_garrisonTest)
        {
            case 1 when OwnFinished(_world.IsBellHouse) is int house and >= 0:
                _garrisonHouse = house;
                GD.Print($"Garrison test: house {house} finished at tick {_world.Tick}, holds {_world.GetTransportCapacity(house)}; {RunBuildTest(_humanPlayer, "Settlement")}");
                _garrisonTest = 2;
                _garrisonTick = _world.Tick;
                break;
            case 2 when OwnFinished(_world.IsSettlement) is int settlement and >= 0:
                _garrisonSettlement = settlement;
                int centre = OwnFinished(id => _playUnits[id].Group.Model.Name.Contains(TrainerName, StringComparison.OrdinalIgnoreCase));
                if (centre >= 0 && _makes.TryGetValue(_world.GetTypeId(centre), out List<Production>? trained) && trained.Count > 0)
                {
                    // Enough citizens to fill the settlement and leave one over.
                    for (int i = 0; i < 3; i++)
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Train, new[] { centre }, FixVector2.Zero, trained[0].TypeId));
                    }
                }

                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, 1));
                GD.Print($"Garrison test: settlement {settlement} finished at tick {_world.Tick}; Town Bell rung");
                _garrisonTest = 3;
                _garrisonTick = _world.Tick;
                break;
            case 2 when _world.Tick - _garrisonTick > 30 * SimWorld.TicksPerSecond:
                GD.Print("Garrison test: no settlement after 30 s (this nation may have none)");
                _garrisonTest = 0;
                break;
            case 3 when _world.Tick - _garrisonTick > 25 * SimWorld.TicksPerSecond:
                int hidden = 0;
                foreach (int id in _world.GetPassengers(_garrisonHouse))
                {
                    hidden += _playUnits[id].FogHidden ? 1 : 0;
                }

                GD.Print($"Garrison test: {_world.GetPassengers(_garrisonHouse).Count} citizens in the house ({hidden} hidden), bell rung {_world.HasRungBell(_humanPlayer)}, population {_world.GetPopulation(_humanPlayer)}");
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, 0));
                _garrisonTest = 4;
                _garrisonTick = _world.Tick;
                break;
            case 4 when _world.Tick - _garrisonTick > 2 * SimWorld.TicksPerSecond:
                var citizens = new List<int>();
                for (int id = 0; id < _world.UnitCount && citizens.Count < SimWorld.SettlementCitizens + 1; id++)
                {
                    if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && _world.MayRide(id, _garrisonSettlement))
                    {
                        citizens.Add(id);
                    }
                }

                GD.Print($"Garrison test: {_world.GetPassengers(_garrisonHouse).Count} left in the house after Return to Work; sending {citizens.Count} citizens into the settlement");
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Board, citizens.ToArray(), FixVector2.Zero, _garrisonSettlement));
                _garrisonTest = 5;
                _garrisonTick = _world.Tick;
                break;
            case 5 when !_world.IsSettlement(_garrisonSettlement) || _world.Tick - _garrisonTick > 60 * SimWorld.TicksPerSecond:
                GD.Print($"Garrison test: the settlement is now '{_playUnits[_garrisonSettlement].Group.Model.Name}' (type {_world.GetTypeId(_garrisonSettlement)}), settlers left to go {_world.GetSettlers(_garrisonSettlement)}, "
                    + $"hit points {_world.GetHitPoints(_garrisonSettlement)}/{_world.GetMaxHitPoints(_garrisonSettlement)}, population {_world.GetPopulation(_humanPlayer)}, trains {(_makes.TryGetValue(_world.GetTypeId(_garrisonSettlement), out List<Production>? made) ? made.Count : 0)} things");
                _garrisonTest = 6;
                _garrisonTick = _world.Tick;
                break;
            case 6 when _world.Tick - _garrisonTick > SimWorld.TicksPerSecond:
                GD.Print($"Garrison test: drawn as '{_playUnits[_garrisonSettlement].Group.Model.Name}'");
                _garrisonTest = 0;
                break;
        }
    }
}
