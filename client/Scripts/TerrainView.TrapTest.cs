using System;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-trap, as England): shows the placing preview of the Spike Pit under the
/// view, has the citizens build one, then sends an enemy soldier across it and reports whether
/// the pit sprang, what it did to the soldier and whether the pit is gone.
/// </summary>
public partial class TerrainView
{
    private int _trapTestStage = -1;
    private int _trapTestTick;
    private int _trapTestPit = -1;
    private int _trapTestWalker = -1;

    public string RunTrapTest()
    {
        if (_world is null || _humanPlayer < 0 || _resolveScenery is null)
        {
            return "Trap test: no match is running";
        }

        int pitType = _buildingFootprints.Keys.FirstOrDefault(type => _world.IsTrapType(type) && _world.IsTypeAvailable(_humanPlayer, type));
        if (pitType <= 0)
        {
            return "Trap test: this player can build no trap";
        }

        string preview = "no ground under the view";
        if (TryPickGround(Size / 2f, out _))
        {
            CancelPlacing();
            _placingType = pitType;
            ShowGhost(Size / 2f);
            int parts = _ghostModel is null ? 0 : _ghostModel.GetChildren().Count(child => child is MeshInstance3D);
            preview = $"preview {(_ghostModel is { Visible: true } ? "shown" : "missing")} with {parts} parts";
        }

        string build = RunBuildTest(_humanPlayer, _typeNames.TryGetValue(pitType, out string? name) ? name : "Booby");
        _trapTestStage = 0;
        _trapTestTick = _world.Tick;
        return $"Trap test: {_resolveScenery(pitType)?.Name} ({pitType}), {preview}; {build}";
    }

    private void StepTrapTest()
    {
        if (_trapTestStage < 0 || _world is null || _resolveScenery is null)
        {
            return;
        }

        switch (_trapTestStage)
        {
            case 0:
                if (_world.Tick == _trapTestTick + (10 * SimWorld.TicksPerSecond))
                {
                    // The preview is left up a moment for the screenshot, then put away.
                    CancelPlacing();
                }

                for (int id = 0; id < _playUnits.Count; id++)
                {
                    if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && _world.IsTrap(id) && !_world.IsUnderConstruction(id))
                    {
                        _trapTestPit = id;
                    }
                }

                if (_trapTestPit >= 0)
                {
                    int enemy = Enumerable.Range(0, _playUnits.Count).Select(_world.GetOwner).FirstOrDefault(owner => owner != _humanPlayer && owner != SimWorld.NeutralPlayer);
                    int soldier = _typeNames.Keys.FirstOrDefault(type => _resolveScenery(type) is { Speed: > 0f, Flies: false, Attack: > 0, HitPoints: > 200 } model
                        && model.Model.Frames.Count > 0 && !IsShipModel(model) && !_buildingFootprints.ContainsKey(type) && model.FamilyId != BuildingFamily);
                    FixVector2 at = _world.GetPosition(_trapTestPit);
                    var from = new FixVector2(at.X - Fix64.FromInt(4), at.Y);
                    _trapTestWalker = _world.SpawnUnit(enemy, soldier, from, Fix64.FromFloatData(Math.Max(0.5f * SpeedScale, WalkSpeed(_resolveScenery(soldier)!))), StatsFor(_resolveScenery(soldier)!) with { AttackDamage = 0 });
                    Issue(new PlayerCommand(_world.Tick + 1, enemy, CommandType.Move, new[] { _trapTestWalker }, new FixVector2(at.X + Fix64.FromInt(4), at.Y)));
                    GD.Print($"Trap test: pit {_trapTestPit} finished at {_world.Tick / SimWorld.TicksPerSecond} s; {_resolveScenery(soldier)!.Name} of player {enemy} walks across it");
                    _trapTestStage = 1;
                    _trapTestTick = _world.Tick;
                }
                else if (_world.Tick - _trapTestTick > 180 * SimWorld.TicksPerSecond)
                {
                    GD.Print("Trap test: the pit was not finished in 3 minutes");
                    _trapTestStage = -1;
                }

                break;
            case 1 when _world.Tick - _trapTestTick > 8 * SimWorld.TicksPerSecond:
                string walker = _world.IsAlive(_trapTestWalker) ? $"{_world.GetHitPoints(_trapTestWalker)}/{_world.GetMaxHitPoints(_trapTestWalker)}" : "dead";
                GD.Print($"Trap test: after 8 s the soldier is {walker}; the pit is {(_world.IsAlive(_trapTestPit) ? "still there" : "gone")}");
                _trapTestStage = -1;
                break;
        }
    }
}
