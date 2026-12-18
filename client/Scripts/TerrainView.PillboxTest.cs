using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-pillbox, a French player): citizens build a pillbox, three ranged
/// soldiers are sent into it, then enemy soldiers come into its reach, and the log says how many
/// went in, whether the pillbox fired and what the enemies lost.
/// </summary>
public partial class TerrainView
{
    private int _pillboxTest;
    private int _pillboxTestTick;
    private int _pillbox = -1;
    private readonly List<int> _pillboxFoes = new();
    private int _pillboxFoesHitPoints;

    public string RunPillboxTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Pillbox test: no match is running";
        }

        UseCheat(CheatCode.Gooch);
        _pillboxTest = 1;
        _pillboxTestTick = _world.Tick;
        return $"Pillbox test: {RunBuildTest(_humanPlayer, "Pillbox")}";
    }

    private int SpawnForPillboxTest(int owner, int type, Vector2 tile)
    {
        SceneryModel model = _resolveScenery!(type)!;
        float speed = Math.Max(0f, model.Speed) * SpeedScale;
        return _world!.SpawnUnit(owner, type, new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)), Fix64.FromFloatData(speed), StatsFor(model));
    }

    private void StepPillboxTest()
    {
        if (_pillboxTest == 0 || _world is null || _resolveScenery is null)
        {
            return;
        }

        switch (_pillboxTest)
        {
            case 1 when OwnFinished(_world.AddsGarrisonFire) is int pillbox and >= 0:
            {
                _pillbox = pillbox;
                int type = _world.GetTypeId(pillbox);
                GD.Print($"Pillbox test: may go in: {string.Join(", ", _world.GetGarrisonListed(type).Select(t => $"{t} {_resolveScenery(t)?.Name} range {_resolveScenery(t)?.AttackRange}"))}");
                int rider = _world.GetGarrisonListed(type).FirstOrDefault(t => _resolveScenery(t) is { } m && m.Model.Frames.Count > 0 && m.AttackRange > 2f && m.Name.Contains("(France)", StringComparison.OrdinalIgnoreCase), -1);
                if (rider < 0)
                {
                    rider = _world.GetGarrisonListed(type).FirstOrDefault(t => _resolveScenery(t) is { } m && m.Model.Frames.Count > 0, -1);
                }

                Vector2 at = _playUnits[pillbox].Current;
                var riders = new List<int>();
                for (int i = 0; i < 3 && rider >= 0; i++)
                {
                    riders.Add(SpawnForPillboxTest(_humanPlayer, rider, at + new Vector2(3f + i, 3f)));
                }

                GD.Print($"Pillbox test: '{_playUnits[pillbox].Group.Model.Name}' {pillbox} finished at tick {_world.Tick}, holds {_world.GetTransportCapacity(pillbox)}, "
                    + $"{_world.GetGarrisonListed(type).Count} types may go in; sending 3 '{(rider >= 0 ? _resolveScenery(rider)!.Name : "none")}' in (may ride: {riders.Count(id => _world.MayRide(id, pillbox))})");
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Board, riders.ToArray(), FixVector2.Zero, pillbox));
                _pillboxTest = 2;
                _pillboxTestTick = _world.Tick;
                break;
            }

            case 1 when _world.Tick - _pillboxTestTick > 90 * SimWorld.TicksPerSecond:
                GD.Print("Pillbox test: no pillbox finished after 90 s");
                _pillboxTest = 0;
                break;
            case 2 when _world.Tick - _pillboxTestTick > 10 * SimWorld.TicksPerSecond:
            {
                int enemy = _humanPlayer == 1 ? 2 : 1;
                int foeType = _world.GetGarrisonListed(_world.GetTypeId(_pillbox)).First();
                Vector2 at = _playUnits[_pillbox].Current;
                for (int i = 0; i < 3; i++)
                {
                    int foe = SpawnForPillboxTest(enemy, foeType, at + new Vector2(-5f, -2f + (2 * i)));
                    _pillboxFoes.Add(foe);
                }

                _pillboxFoesHitPoints = _pillboxFoes.Sum(_world.GetHitPoints);
                GD.Print($"Pillbox test: {_world.GetPassengers(_pillbox).Count} inside after 10 s; 3 enemy soldiers placed 5 tiles away with {_pillboxFoesHitPoints} hit points");
                _pillboxTest = 3;
                _pillboxTestTick = _world.Tick;
                break;
            }

            case 3 when _world.Tick - _pillboxTestTick > 15 * SimWorld.TicksPerSecond:
                int left = _pillboxFoes.Where(_world.IsAlive).Sum(_world.GetHitPoints);
                GD.Print($"Pillbox test: after 15 s the enemies have {left}/{_pillboxFoesHitPoints} hit points, {_pillboxFoes.Count(_world.IsAlive)} alive; pillbox {_world.GetHitPoints(_pillbox)}/{_world.GetMaxHitPoints(_pillbox)} with {_world.GetPassengers(_pillbox).Count} inside");
                _pillboxTest = 0;
                break;
        }
    }
}
