using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-climb, on a map with cliffs and woods): for every unit type that
/// climbs cliffs, finds a cliff face with open land on both sides, puts the climber and a plain
/// soldier before it and sends both straight across; types that cross forests get the same
/// with a belt of trees. Reports where both are six seconds after the order and again at twenty.
/// </summary>
public partial class TerrainView
{
    private int _climbTestTick = -1;
    private int _climbTestSeconds;
    private readonly List<(int Climber, int Soldier, string Name, string Across, Vector2 From, Vector2 To)> _climbTestLanes = new();

    public string RunClimbTest()
    {
        if (_world is null || _humanPlayer < 0 || _resolveScenery is null)
        {
            return "Climb test: no match is running";
        }

        var climbers = new List<(int Type, bool Forests)>();
        foreach ((int type, string note) in _specialNotes)
        {
            if (note.Contains("climbs cliffs", StringComparison.Ordinal) && _resolveScenery(type) is { } model && model.Model.Frames.Count > 0)
            {
                climbers.Add((type, note.Contains("crosses forests", StringComparison.Ordinal)));
            }
        }

        int soldierType = -1;
        foreach ((int type, _) in _typeNames.OrderBy(pair => pair.Key))
        {
            if (_resolveScenery(type) is { Speed: > 0f, Flies: false, Attack: > 0, HitPoints: > 200 } model && model.Model.Frames.Count > 0
                && !IsShipModel(model) && !_buildingFootprints.ContainsKey(type) && model.FamilyId != BuildingFamily && !_specialNotes.ContainsKey(type))
            {
                soldierType = type;
                break;
            }
        }

        if (climbers.Count == 0 || soldierType < 0)
        {
            return $"Climb test: {climbers.Count} climbing types, soldier type {soldierType}";
        }

        var taken = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) != SimWorld.NeutralPlayer)
            {
                taken.Add(_playUnits[id].Current);
            }
        }

        // Two cells of open land, one to five cells closed to walkers but open to the pass, then two of open land again.
        bool Barrier(GroundPass pass, out Vector2 from, out Vector2 to, out int deep)
        {
            (int X, int Y)[] ways = { (1, 0), (-1, 0), (0, 1), (0, -1) };
            for (int row = 12; row < _world.Grid.Height - 12; row++)
            {
                for (int column = 12; column < _world.Grid.Width - 12; column++)
                {
                    var here = new Vector2(column, row);
                    if (!_world.Grid.IsWalkable(column, row) || IsWaterCell(column, row) || taken.Exists(spot => spot.DistanceTo(here) < 12f))
                    {
                        continue;
                    }

                    foreach ((int wayX, int wayY) in ways)
                    {
                        if (!_world.Grid.IsWalkable(column + wayX, row + wayY))
                        {
                            continue;
                        }

                        int closed = 0;
                        while (closed <= 5 && !_world.Grid.IsWalkable(column + (wayX * (2 + closed)), row + (wayY * (2 + closed)))
                            && _world.IsOpenFor(pass, column + (wayX * (2 + closed)), row + (wayY * (2 + closed)))
                            && !IsWaterCell(column + (wayX * (2 + closed)), row + (wayY * (2 + closed))))
                        {
                            closed++;
                        }

                        int farX = column + (wayX * (2 + closed));
                        int farY = row + (wayY * (2 + closed));
                        if (closed is >= 1 and <= 5 && _world.Grid.IsWalkable(farX, farY) && _world.Grid.IsWalkable(farX + wayX, farY + wayY)
                            && !IsWaterCell(farX + wayX, farY + wayY))
                        {
                            from = here + new Vector2(0.5f, 0.5f);
                            to = new Vector2(farX + wayX + 0.5f, farY + wayY + 0.5f);
                            deep = closed;
                            taken.Add(here);
                            return true;
                        }
                    }
                }
            }

            from = to = Vector2.Zero;
            deep = 0;
            return false;
        }

        int Spawn(int type, Vector2 tile)
        {
            SceneryModel model = _resolveScenery(type)!;
            return _world.SpawnUnit(_humanPlayer, type, new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)),
                Fix64.FromFloatData(Math.Max(0f, model.Speed) * SpeedScale), StatsFor(model) with { AttackDamage = 0 });
        }

        _climbTestLanes.Clear();
        var missing = new List<string>();
        foreach ((int type, bool forests) in climbers)
        {
            string name = _resolveScenery(type)!.Name;
            foreach (GroundPass pass in forests ? new[] { GroundPass.Cliffs, GroundPass.Forests } : new[] { GroundPass.Cliffs })
            {
                if (!Barrier(pass, out Vector2 from, out Vector2 to, out int deep))
                {
                    missing.Add($"{name}: no {(pass == GroundPass.Cliffs ? "cliff face" : "belt of trees")} with land on both sides");
                    continue;
                }

                _climbTestLanes.Add((Spawn(type, from), Spawn(soldierType, from), name,
                    $"{deep} cell{(deep == 1 ? string.Empty : "s")} of {(pass == GroundPass.Cliffs ? "cliff" : "forest")}", from, to));
            }
        }

        _climbTestTick = _world.Tick;
        _climbTestSeconds = 0;
        return $"Climb test: {_climbTestLanes.Count} lanes against {_resolveScenery(soldierType)!.Name}{(missing.Count > 0 ? "; " + string.Join("; ", missing) : string.Empty)}";
    }

    private void StepClimbTest()
    {
        if (_climbTestTick < 0 || _world is null)
        {
            return;
        }

        int seconds = (_world.Tick - _climbTestTick) / SimWorld.TicksPerSecond;
        if (_climbTestSeconds == 0 && seconds >= 1)
        {
            _climbTestSeconds = 1;
            foreach ((int climber, int soldier, _, _, _, Vector2 to) in _climbTestLanes)
            {
                // One order each, so that both make for the very same spot.
                var spot = new FixVector2(Fix64.FromFloatData(to.X), Fix64.FromFloatData(to.Y));
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { climber }, spot));
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { soldier }, spot));
            }
        }
        else if ((_climbTestSeconds == 1 && seconds >= 7) || (_climbTestSeconds == 2 && seconds >= 20))
        {
            _climbTestSeconds++;
            if (_climbTestSeconds == 3)
            {
                _climbTestTick = -1;
            }

            foreach ((int climber, int soldier, string name, string across, Vector2 from, Vector2 to) in _climbTestLanes)
            {
                float climberLeft = ToVector(_world.GetPosition(climber)).DistanceTo(to);
                float soldierLeft = ToVector(_world.GetPosition(soldier)).DistanceTo(to);
                GD.Print($"Climb test at {seconds} s: {name} over {across} ({from.DistanceTo(to):0.#} tiles straight): climber {climberLeft:0.#} tiles from the far side{(_world.IsMoving(climber) ? " and walking" : string.Empty)}, soldier {soldierLeft:0.#}{(_world.IsMoving(soldier) ? " and walking" : string.Empty)}");
            }
        }
    }
}
