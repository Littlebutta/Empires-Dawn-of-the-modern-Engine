using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check of airports and planes: builds an airport (with the build cheat on), trains a
/// few planes into its hangar, launches them, sends them off, and brings them back to land,
/// logging the runway, the hangar and the flight. The airport stays selected so the hangar
/// pictures show.
/// </summary>
public partial class TerrainView
{
    private bool _airTest;
    private int _airTestBase = -1;
    private int _airTestStage;
    private int _airTestStageTick;
    private int _airTestMostOnRunway;
    private readonly List<int> _airTestPlanes = new();
    private readonly AirLog _airTestLog = new();

    /// <summary>The check's notes, each printed as it is made.</summary>
    private sealed class AirLog : List<string>
    {
        public new void Add(string line)
        {
            base.Add(line);
            GD.Print($"Air test: {line}");
        }
    }

    /// <summary>Starts the check. Returns a one-line summary.</summary>
    public string RunAirTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Air test: no match is running";
        }

        UseCheat(CheatCode.Gooch);
        _airTest = true;
        return $"Air test: {RunBuildTest(_humanPlayer, "Airport")}";
    }

    /// <summary>What the check saw so far.</summary>
    public string AirTestSummary() => $"Air test: {string.Join("; ", _airTestLog)}";

    private void StepAirTest()
    {
        if (!_airTest || _world is null)
        {
            return;
        }

        if (_airTestBase < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_world.IsAlive(id) && _world.IsAirbase(id) && _world.GetOwner(id) == _humanPlayer && !_world.IsUnderConstruction(id))
                {
                    _airTestBase = id;
                    _selected.Clear();
                    _selected.Add(id);
                    int epoch = _world.GetEpoch(_humanPlayer);
                    Production? plane = _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? made)
                        ? made.Find(item => _resolveScenery?.Invoke(item.TypeId)?.Flies == true && item.FirstEpoch <= epoch && epoch <= item.LastEpoch
                            && _resolveScenery?.Invoke(item.TypeId)?.FuelSeconds > 0)
                        : null;
                    if (plane is null)
                    {
                        _airTestLog.Add("the airport trains no aircraft");
                        _airTest = false;
                        return;
                    }

                    for (int i = 0; i < 3; i++)
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Train, new[] { id }, FixVector2.Zero, plane.TypeId));
                    }

                    _airTestLog.Add($"airport {id} finished at tick {_world.Tick}, training 3 x '{plane.Name}'");
                    _airTestStageTick = _world.Tick;
                    break;
                }
            }

            return;
        }

        foreach (int plane in _airTestPlanes)
        {
            if (_world.TryGetRunwayRoll(plane, out _, out _))
            {
                _airTestMostOnRunway = Math.Max(_airTestMostOnRunway, _airTestPlanes.Count(other => _world.TryGetRunwayRoll(other, out _, out _)));
            }
        }

        int since = _world.Tick - _airTestStageTick;
        IReadOnlyList<int> stowed = _world.GetStowedAircraft(_airTestBase);
        switch (_airTestStage)
        {
            case 0 when stowed.Count >= 3 && stowed.All(id => id < _playUnits.Count):
                _airTestPlanes.AddRange(stowed);
                _airTestLog.Add($"3 planes in the hangar at tick {_world.Tick}, hidden {stowed.All(id => _playUnits[id].FogHidden)}");
                Next();
                break;
            case 1 when since >= 2 * SimWorld.TicksPerSecond:
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LaunchAircraft, new[] { _airTestBase }, FixVector2.Zero));
                _airTestLog.Add($"launch ordered at tick {_world.Tick}");
                Next();
                break;
            case 2 when _airTestPlanes.All(id => _world.IsFlying(id)):
                _airTestLog.Add($"all up at tick {_world.Tick}, at most {_airTestMostOnRunway} on the runway at once");
                FixVector2 home = _world.GetPosition(_airTestBase);
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, _airTestPlanes.ToArray(),
                    new FixVector2(home.X + Fix64.FromInt(8), home.Y + Fix64.FromInt(6))));
                _selected.Clear();
                _selected.AddRange(_airTestPlanes);
                Next();
                break;
            case 3 when since >= 5 * SimWorld.TicksPerSecond:
                _airTestLog.Add($"flying at tick {_world.Tick}: " + string.Join(", ", _airTestPlanes.Select(id => $"{id} at {ToVector(_world.GetPosition(id))} bank {_playUnits[id].Bank:0.00}")));
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LandAircraft, _airTestPlanes.ToArray(), FixVector2.Zero, _airTestBase));
                _airTestMostOnRunway = 0;
                Next();
                break;
            case 4 when stowed.Count >= 3:
                _airTestLog.Add($"all landed at tick {_world.Tick}, at most {_airTestMostOnRunway} on the runway at once");
                _selected.Clear();
                _selected.Add(_airTestBase);
                Next();
                break;
        }

        void Next()
        {
            _airTestStage++;
            _airTestStageTick = _world.Tick;
        }
    }
}
