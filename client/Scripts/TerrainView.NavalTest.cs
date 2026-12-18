using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check of docks and transports: builds a dock (with the build cheat on), trains a
/// transport, puts three citizens on board, and sails them back to land, logging whether the
/// dock stands on the shore, whether the ship ever leaves the water and where the passengers
/// come ashore.
/// </summary>
public partial class TerrainView
{
    private bool _navalTest;
    private int _navalTestDock = -1;
    private int _navalTestShip = -1;
    private int _navalTestStage;
    private int _navalTestStageTick;
    private int _navalTestDryTicks;
    private readonly List<int> _navalTestRiders = new();
    private readonly NavalLog _navalTestLog = new();

    /// <summary>The check's notes, each printed as it is made.</summary>
    private sealed class NavalLog : List<string>
    {
        public new void Add(string line)
        {
            base.Add(line);
            GD.Print($"Naval test: {line}");
        }
    }

    /// <summary>Starts the check. Returns a one-line summary.</summary>
    public string RunNavalTest(int epoch)
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Naval test: no match is running";
        }

        if (epoch > 0)
        {
            _world.SetEpoch(_humanPlayer, epoch);
        }

        UseCheat(CheatCode.Gooch);
        _navalTest = true;
        return $"Naval test: {RunBuildTest(_humanPlayer, "Dock")}";
    }

    /// <summary>What the check saw so far.</summary>
    public string NavalTestSummary() => $"Naval test: {string.Join("; ", _navalTestLog)}";

    /// <summary>True when every corner of a cell lies under the water line.</summary>
    private bool IsWaterCell(int column, int row) =>
        _terrain is not null && _terrain.HasPoint(column + 1, row + 1)
        && PointHeight(column, row) < WaterLine && PointHeight(column + 1, row) < WaterLine
        && PointHeight(column, row + 1) < WaterLine && PointHeight(column + 1, row + 1) < WaterLine;

    private void StepNavalTest()
    {
        StepFishingTest();
        StepGarrisonTest();
        StepPillboxTest();
        StepAbilityTest();
        StepTributeTest();
        StepFormationTest();
        StepSwimTest();
        StepClimbTest();
        if (!_navalTest || _world is null)
        {
            return;
        }

        if (_navalTestDock < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_world.IsUnderConstruction(id)
                    && _world.IsShoreBuildingType(_world.GetTypeId(id)))
                {
                    _navalTestDock = id;
                    Production? transport = _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? made)
                        ? made.Find(item => _resolveScenery?.Invoke(item.TypeId)?.Name.Contains("Transport", StringComparison.OrdinalIgnoreCase) == true)
                        : null;
                    if (transport is null)
                    {
                        _navalTestLog.Add($"the dock makes no transport (it makes {string.Join(", ", made?.ConvertAll(item => $"{item.TypeId} {item.Name}") ?? new List<string>())})");
                        _navalTest = false;
                        return;
                    }

                    if (!_world.IsTypeAvailable(_humanPlayer, transport.TypeId))
                    {
                        _world.SetEpoch(_humanPlayer, transport.FirstEpoch);
                    }

                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Train, new[] { id }, FixVector2.Zero, transport.TypeId));
                    Vector2 at = _playUnits[id].Current;
                    _navalTestLog.Add($"dock {id} finished at tick {_world.Tick} at {at.X:0.0}, {at.Y:0.0}; training '{transport.Name}'");
                    _navalTestStageTick = _world.Tick;
                    break;
                }
            }

            return;
        }

        if (_navalTestShip >= 0 && _world.IsAlive(_navalTestShip))
        {
            Vector2 shipAt = ToVector(_world.GetPosition(_navalTestShip));
            if (!IsWaterCell(Mathf.FloorToInt(shipAt.X), Mathf.FloorToInt(shipAt.Y)))
            {
                _navalTestDryTicks++;
            }
        }

        int since = _world.Tick - _navalTestStageTick;
        switch (_navalTestStage)
        {
            case 0:
                for (int id = 0; id < _playUnits.Count; id++)
                {
                    if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && _world.IsShip(id) && _world.GetTransportCapacity(id) > 0)
                    {
                        _navalTestShip = id;
                        Vector2 shipAt = ToVector(_world.GetPosition(id));
                        _navalTestRiders.AddRange(Enumerable.Range(0, _playUnits.Count)
                            .Where(other => _world.IsAlive(other) && _world.GetOwner(other) == _humanPlayer && _world.IsGatherer(other)).Take(3));
                        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Board, _navalTestRiders.ToArray(), FixVector2.Zero, id));
                        _navalTestLog.Add($"transport {id} launched at tick {_world.Tick} at {shipAt.X:0.0}, {shipAt.Y:0.0} "
                            + $"(water {IsWaterCell(Mathf.FloorToInt(shipAt.X), Mathf.FloorToInt(shipAt.Y))}); {_navalTestRiders.Count} citizens told to board");
                        _selected.Clear();
                        _selected.Add(id);
                        Next();
                        break;
                    }
                }

                break;
            case 1 when _world.GetPassengers(_navalTestShip).Count >= _navalTestRiders.Count:
                _navalTestLog.Add($"{_world.GetPassengers(_navalTestShip).Count} aboard at tick {_world.Tick}, hidden {_navalTestRiders.All(id => _playUnits[id].FogHidden)}");
                Vector2 home = _playUnits[_navalTestDock].Current;
                Vector2 shore = home;
                for (int ring = 12; ring < 40; ring += 2)
                {
                    bool found = false;
                    for (int step = 0; step < 16 && !found; step++)
                    {
                        float angle = step * Mathf.Tau / 16f;
                        var spot = new Vector2(home.X + (MathF.Cos(angle) * ring), home.Y + (MathF.Sin(angle) * ring));
                        int column = Mathf.FloorToInt(spot.X);
                        int row = Mathf.FloorToInt(spot.Y);
                        if (_world.Grid.IsWalkable(column, row) && !IsWaterCell(column, row) && ring >= 12)
                        {
                            // Prefer land beside water, so the ship has a shore to sail to.
                            bool coast = IsWaterCell(column + 2, row) || IsWaterCell(column - 2, row) || IsWaterCell(column, row + 2) || IsWaterCell(column, row - 2);
                            if (coast)
                            {
                                shore = spot;
                                found = true;
                            }
                        }
                    }

                    if (found)
                    {
                        break;
                    }
                }

                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Unload, new[] { _navalTestShip },
                    new FixVector2(Fix64.FromFloatData(shore.X), Fix64.FromFloatData(shore.Y))));
                _navalTestLog.Add($"unload ordered at {shore.X:0.0}, {shore.Y:0.0}");
                Next();
                break;
            case 1 when since % (5 * SimWorld.TicksPerSecond) == 0:
                _navalTestLog.Add($"tick {_world.Tick}: " + string.Join(", ", _navalTestRiders.Select(id =>
                    $"{id} at {ToVector(_world.GetPosition(id)).X:0.0},{ToVector(_world.GetPosition(id)).Y:0.0} moving {_world.IsMoving(id)} boarding {_world.GetBoardingTarget(id)} aboard {_world.IsAboard(id)} ({_world.DescribeBoarding(id)})")));
                if (since > 60 * SimWorld.TicksPerSecond)
                {
                    _navalTestLog.Add($"only {_world.GetPassengers(_navalTestShip).Count} aboard after a minute");
                    _navalTest = false;
                }

                break;
            case 1 when since > 60 * SimWorld.TicksPerSecond:
                _navalTestLog.Add($"only {_world.GetPassengers(_navalTestShip).Count} aboard after a minute");
                _navalTest = false;
                break;
            case 2 when _world.GetPassengers(_navalTestShip).Count == 0:
                Vector2 landed = _navalTestRiders.Count > 0 ? ToVector(_world.GetPosition(_navalTestRiders[0])) : Vector2.Zero;
                Vector2 ship = ToVector(_world.GetPosition(_navalTestShip));
                _navalTestLog.Add($"all ashore at tick {_world.Tick}; first at {landed.X:0.0}, {landed.Y:0.0} (land {!IsWaterCell(Mathf.FloorToInt(landed.X), Mathf.FloorToInt(landed.Y))}), "
                    + $"ship at {ship.X:0.0}, {ship.Y:0.0}; ship ticks off the water: {_navalTestDryTicks}");
                _navalTest = false;
                break;
            case 2 when since > 90 * SimWorld.TicksPerSecond:
                _navalTestLog.Add($"still {_world.GetPassengers(_navalTestShip).Count} aboard after 90 s; ship ticks off the water: {_navalTestDryTicks}");
                _navalTest = false;
                break;
        }

        void Next()
        {
            _navalTestStage++;
            _navalTestStageTick = _world.Tick;
        }
    }
}
