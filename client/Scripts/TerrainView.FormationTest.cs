using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-formation): puts nine foot soldiers on open land, presses Set
/// Formation and Long Line and sends them east; then puts them in a Deep Wedge and sends them
/// back with a facing, as a right-button drag would, together with one fast unit; and reports
/// where they drew up, which way they face and how far apart the fast unit ran.
/// </summary>
public partial class TerrainView
{
    private int _formationTestTick = -1;
    private int _formationTestStage;
    private int[] _formationTestUnits = Array.Empty<int>();
    private int _formationTestRider = -1;
    private Vector2 _formationTestHome;
    private bool _formationTestPaceShown;

    public string RunFormationTest()
    {
        if (_world is null || _humanPlayer < 0 || _resolveScenery is null)
        {
            return "Formation test: no match is running";
        }

        var taken = new List<Vector2>();
        var animals = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id))
            {
                (_world.GetOwner(id) != SimWorld.NeutralPlayer ? taken : animals).Add(_playUnits[id].Current);
            }
        }

        // Open land of 32 by 16 cells, away from everyone.
        Vector2 corner = Vector2.Zero;
        bool found = false;
        for (int row = 6; row < _world.Grid.Height - 22 && !found; row += 2)
        {
            for (int column = 6; column < _world.Grid.Width - 38 && !found; column += 2)
            {
                var middle = new Vector2(column + 16f, row + 8f);
                // Wild animals stand their ground and would be in the way of a place in the line.
                if (taken.Exists(spot => spot.DistanceTo(middle) < 22f)
                    || animals.Exists(spot => spot.X > column - 2 && spot.X < column + 35 && spot.Y > row - 2 && spot.Y < row + 19))
                {
                    continue;
                }

                bool open = true;
                for (int y = 0; y <= 16 && open; y++)
                {
                    for (int x = 0; x <= 32 && open; x++)
                    {
                        open = _world.Grid.IsWalkable(column + x, row + y) && !IsWaterCell(column + x, row + y);
                    }
                }

                if (open)
                {
                    corner = new Vector2(column, row);
                    found = true;
                }
            }
        }

        if (!found)
        {
            return "Formation test: no open land of 32 by 16 cells";
        }

        // A foot soldier, and the fastest land unit there is to go with them.
        int soldierType = -1;
        int riderType = -1;
        float riderSpeed = 0f;
        foreach ((int type, _) in _typeNames.OrderBy(pair => pair.Key))
        {
            if (_resolveScenery(type) is not { Speed: > 0f, Flies: false, Attack: > 0 } model || model.Model.Frames.Count == 0
                || IsShipModel(model) || _buildingFootprints.ContainsKey(type) || model.FamilyId == BuildingFamily)
            {
                continue;
            }

            if (soldierType < 0 && model.HitPoints > 200 && model.Speed < 1.5f)
            {
                soldierType = type;
            }

            if (model.Speed > riderSpeed && model.HitPoints > 100 && !model.Name.StartsWith("PROJ", StringComparison.OrdinalIgnoreCase))
            {
                riderSpeed = model.Speed;
                riderType = type;
            }
        }

        if (soldierType < 0 || riderType < 0)
        {
            return "Formation test: no soldier type with a model";
        }

        int Spawn(int type, Vector2 tile)
        {
            SceneryModel model = _resolveScenery(type)!;
            UnitStats stats = StatsFor(model) with { AttackDamage = 0 };
            return _world.SpawnUnit(_humanPlayer, type, new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)), Fix64.FromFloatData(Math.Max(0f, model.Speed) * SpeedScale), stats);
        }

        _formationTestHome = corner + new Vector2(7.5f, 8.5f);
        var units = new List<int>();
        for (int i = 0; i < 9; i++)
        {
            units.Add(Spawn(soldierType, _formationTestHome + new Vector2((i % 3) - 1, (i / 3) - 1)));
        }

        _formationTestRider = Spawn(riderType, _formationTestHome + new Vector2(0f, 4f));
        _formationTestUnits = units.ToArray();
        _formationTestTick = _world.Tick;
        _formationTestStage = 0;
        return $"Formation test: 9 x {_resolveScenery(soldierType)!.Name} (speed {_resolveScenery(soldierType)!.Speed:0.##}) and one {_resolveScenery(riderType)!.Name} (speed {riderSpeed:0.##}) at {_formationTestHome.X:0.#}, {_formationTestHome.Y:0.#}";
    }

    private string FormationTestPlaces(Vector2 around)
    {
        var parts = new List<string>();
        foreach (int id in _formationTestUnits)
        {
            if (_world!.IsAlive(id))
            {
                FixVector2 at = _world.GetPosition(id);
                FixVector2 facing = _world.GetFacing(id);
                parts.Add($"({at.X.FloorToInt() - (int)MathF.Floor(around.X)},{at.Y.FloorToInt() - (int)MathF.Floor(around.Y)} facing {facing.X.ToFloat():0.#},{facing.Y.ToFloat():0.#})");
            }
        }

        return string.Join(" ", parts);
    }

    private void StepFormationTest()
    {
        if (_formationTestTick < 0 || _world is null)
        {
            return;
        }

        int seconds = (_world.Tick - _formationTestTick) / SimWorld.TicksPerSecond;
        Vector2 east = _formationTestHome + new Vector2(18f, 0f);
        if (_formationTestStage == 0 && seconds >= 1 && _formationTestUnits.All(id => id < _playUnits.Count))
        {
            _formationTestStage = 1;
            _selected.Clear();
            _selected.AddRange(_formationTestUnits);
            CollectHudButtons();
            int button = _hudActions.FindIndex(action => action is ('f', -1));
            if (button < 0)
            {
                GD.Print($"Formation test: {_selected.Count} soldiers selected, no Set Formation button");
                _formationTestTick = -1;
                return;
            }

            string first = $"{_hudButtons[button].Name} on {_hudButtons[button].Control}, picture {_hudButtons[button].Icon ?? "none"}";
            PressActionButton('f', -1);
            CollectHudButtons();
            var offered = new List<string>();
            for (int i = 0; i < _hudActions.Count; i++)
            {
                if (_hudActions[i].Item1 == 'f' && _hudActions[i].Item2 > 0)
                {
                    offered.Add($"{_hudButtons[i].Name} [{_hudButtons[i].Control}, {_hudButtons[i].Icon}]");
                }
            }

            PressActionButton('f', (int)Formation.LongLine);
            _selected.Add(_formationTestRider);
            OrderMove(east);
            GD.Print($"Formation test: button \"{first}\"; pressed, the bar offers {offered.Count}: {string.Join("; ", offered)}; Long Line chosen, sent 18 tiles east");
        }
        else if (_formationTestStage == 1 && seconds >= 5 && !_formationTestPaceShown)
        {
            // A plain move: the fast unit keeps the others' pace only with "Use Group Speed".
            _formationTestPaceShown = true;
            float gap = _playUnits[_formationTestRider].Current.DistanceTo(_playUnits[_formationTestUnits[0]].Current);
            GD.Print($"Formation test at {seconds} s: on the way east (Use Group Speed {(GameSettings.UseGroupSpeed ? "on" : "off")}) the fast unit keeps pace: {_world.KeepsPace(_formationTestRider)}, {gap:0.#} tiles from the first soldier");
        }
        else if (_formationTestStage == 1 && seconds >= 28)
        {
            _formationTestStage = 2;
            _selected.Remove(_formationTestRider);
            CollectHudButtons();
            int button = _hudActions.FindIndex(action => action is ('f', -1));
            GD.Print($"Formation test at {seconds} s: Long Line, marching east, drew up at {FormationTestPlaces(east)}; the closed button now shows {(button >= 0 ? _hudButtons[button].Icon : "nothing")}");

            // Back west in a Deep Wedge with the fast unit, told to front south, as a right-button drag down the screen would.
            PressActionButton('f', -1);
            PressActionButton('f', (int)Formation.DeepWedge);
            _selected.Add(_formationTestRider);
            OrderMove(_formationTestHome, false, FacingToward(_formationTestHome, _formationTestHome + new Vector2(0f, 5f)));
        }
        else if (_formationTestStage == 2 && seconds >= 33)
        {
            _formationTestStage = 3;
            float gap = _playUnits[_formationTestRider].Current.DistanceTo(_playUnits[_formationTestUnits[0]].Current);
            GD.Print($"Formation test at {seconds} s: on the way back the fast unit keeps pace: {_world.KeepsPace(_formationTestRider)}, {gap:0.#} tiles from the first soldier");
        }
        else if (_formationTestStage == 3 && seconds >= 60)
        {
            _formationTestTick = -1;
            FixVector2 facing = _world.GetFacing(_formationTestRider);
            FixVector2 riderAt = _world.GetPosition(_formationTestRider);
            GD.Print($"Formation test at {seconds} s: Deep Wedge fronting south drew up at {FormationTestPlaces(_formationTestHome)}; fast unit at {riderAt.X.FloorToInt() - (int)MathF.Floor(_formationTestHome.X)},{riderAt.Y.FloorToInt() - (int)MathF.Floor(_formationTestHome.Y)} faces {facing.X.ToFloat():0.#},{facing.Y.ToFloat():0.#}, keeps pace: {_world.KeepsPace(_formationTestRider)}");
        }
    }
}
