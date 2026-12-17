using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-swim, on a map with a shore): puts one unit of every type that
/// crosses water, and one plain soldier, at the water's edge, sends them eight tiles out to
/// sea and back, and reports who went in, how low each lies in the water and what is drawn.
/// </summary>
public partial class TerrainView
{
    private int _swimTestTick = -1;
    private int _swimTestStage;
    private readonly List<(int Unit, string Name, Vector2 Shore, Vector2 Sea)> _swimTestUnits = new();

    public string RunSwimTest()
    {
        if (_world is null || _humanPlayer < 0 || _resolveScenery is null)
        {
            return "Swim test: no match is running";
        }

        var types = new List<int>();
        foreach ((int type, string note) in _specialNotes)
        {
            if (note.Contains("crosses water", StringComparison.Ordinal) && _resolveScenery(type) is { } model && model.Model.Frames.Count > 0)
            {
                types.Add(type);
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

        if (soldierType >= 0)
        {
            types.Add(soldierType);
        }

        var taken = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) != SimWorld.NeutralPlayer)
            {
                taken.Add(_playUnits[id].Current);
            }
        }

        // A shore: three cells of land, then nine of water, three cells wide, in any of the four directions.
        bool Shore(out Vector2 shore, out Vector2 sea)
        {
            (int X, int Y)[] ways = { (1, 0), (-1, 0), (0, 1), (0, -1) };
            for (int row = 14; row < _world.Grid.Height - 14; row += 2)
            {
                for (int column = 14; column < _world.Grid.Width - 14; column++)
                {
                    var here = new Vector2(column, row);
                    if (taken.Exists(spot => spot.DistanceTo(here) < 12f))
                    {
                        continue;
                    }

                    foreach ((int wayX, int wayY) in ways)
                    {
                        bool fits = true;
                        for (int side = -1; side <= 1 && fits; side++)
                        {
                            for (int along = 0; along < 12 && fits; along++)
                            {
                                int x = column + (wayX * along) + (wayY * side);
                                int y = row + (wayY * along) + (wayX * side);
                                fits = along < 3
                                    ? _world.Grid.IsWalkable(x, y) && !IsWaterCell(x, y)
                                    : IsWaterCell(x, y) && !_world.Grid.IsWalkable(x, y);
                            }
                        }

                        if (fits)
                        {
                            shore = here + new Vector2(0.5f + wayX, 0.5f + wayY);
                            sea = here + new Vector2(0.5f + (wayX * 9), 0.5f + (wayY * 9));
                            taken.Add(here);
                            return true;
                        }
                    }
                }
            }

            shore = Vector2.Zero;
            sea = Vector2.Zero;
            return false;
        }

        _swimTestUnits.Clear();
        foreach (int type in types)
        {
            if (!Shore(out Vector2 shore, out Vector2 sea))
            {
                break;
            }

            SceneryModel model = _resolveScenery(type)!;
            int unit = _world.SpawnUnit(_humanPlayer, type, new FixVector2(Fix64.FromFloatData(shore.X), Fix64.FromFloatData(shore.Y)),
                Fix64.FromFloatData(Math.Max(0f, model.Speed) * SpeedScale), StatsFor(model) with { AttackDamage = 0 });
            _swimTestUnits.Add((unit, model.Name, shore, sea));
        }

        _swimTestTick = _world.Tick;
        _swimTestStage = 0;
        return _swimTestUnits.Count == 0
            ? $"Swim test: no shore with three cells of land and nine of water ({types.Count} types to try)"
            : $"Swim test: {string.Join(", ", _swimTestUnits.Select(entry => $"{entry.Name} at {entry.Shore.X:0.#},{entry.Shore.Y:0.#}"))}";
    }

    private void StepSwimTest()
    {
        if (_swimTestTick < 0 || _world is null)
        {
            return;
        }

        int seconds = (_world.Tick - _swimTestTick) / SimWorld.TicksPerSecond;
        string Report() => string.Join("; ", _swimTestUnits.Select(entry =>
        {
            if (!_world.IsAlive(entry.Unit) || entry.Unit >= _playUnits.Count)
            {
                return $"{entry.Name}: gone";
            }

            PlayUnit shown = _playUnits[entry.Unit];
            Vector2 at = ToVector(_world.GetPosition(entry.Unit));
            float sunk = (shown.ShownHeight - GroundHeight(at.X, at.Y)) / GridSpacing;
            bool stroke = _world.IsSwimming(entry.Unit) && IsUsable(shown.Group.Model.Swim, shown.Group.Model);
            return $"{entry.Name}: {(_world.IsSwimming(entry.Unit) ? "afloat" : "on land")}{(_world.IsUnarmedHere(entry.Unit) ? " (cannot fight here)" : string.Empty)}, {at.DistanceTo(entry.Shore):0.#} tiles from where it stood, drawn {sunk:0.##} tiles {(sunk < 0f ? "under" : "over")} the surface{(stroke ? $", swimming stroke frames {shown.Group.Model.Swim.FirstFrame}-{shown.Group.Model.Swim.LastFrame}" : string.Empty)}";
        }));

        if (_swimTestStage == 0 && seconds >= 1)
        {
            _swimTestStage = 1;
            foreach ((int unit, _, _, Vector2 sea) in _swimTestUnits)
            {
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { unit }, new FixVector2(Fix64.FromFloatData(sea.X), Fix64.FromFloatData(sea.Y))));
            }
        }
        else if (_swimTestStage == 1 && seconds >= 12)
        {
            _swimTestStage = 2;
            GD.Print($"Swim test at {seconds} s, sent eight tiles out to sea: {Report()}");
            foreach ((int unit, _, Vector2 shore, _) in _swimTestUnits)
            {
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { unit }, new FixVector2(Fix64.FromFloatData(shore.X), Fix64.FromFloatData(shore.Y))));
            }
        }
        else if (_swimTestStage == 2 && seconds >= 26)
        {
            _swimTestTick = -1;
            GD.Print($"Swim test at {seconds} s, called back: {Report()}");
        }
    }
}
