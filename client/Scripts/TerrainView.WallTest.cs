using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>Automated check of walls, gates and roads (<c>--play-wall</c>).</summary>
public partial class TerrainView
{
    private int _wallTestPlayer = -1;
    private int _wallTestGateTick = -1;
    private int _wallTestGate = -1;
    private bool _wallTestSentAway;
    private string _wallTestFocus = string.Empty;
    private readonly List<string> _wallTestLog = new();

    /// <summary>
    /// Has a player's citizens lay a wall with a turn and a diagonal run next to the town centre and
    /// put up a house (for a road); the player builds at once (the /gooch cheat). Some seconds
    /// later a section in the middle of a run is made a gate. Returns a one-line summary.
    /// </summary>
    public string RunWallTest(int player, float distance = 22f, string? focus = null)
    {
        _wallTestFocus = focus ?? string.Empty;
        if (_world is null)
        {
            return "Wall test: no match is running";
        }

        var builders = new List<int>();
        Vector2 home = Vector2.Zero;
        int wallType = -1;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                home = _playUnits[id].Current;
            }
            else if (_makes.TryGetValue(_world.GetTypeId(id), out List<Production>? can))
            {
                builders.Add(id);
                wallType = can.Find(item => item.IsWall && _world.IsTypeAvailable(player, item.TypeId))?.TypeId ?? wallType;
            }
        }

        if (wallType < 0 || builders.Count == 0)
        {
            return $"Wall test: the citizens of player {player} have no wall to build";
        }

        int previousHuman = _humanPlayer;
        _humanPlayer = player;
        if (_wallTestFocus == "afford")
        {
            // "afford": with the player's own stockpile, the wall tool is held over a line longer
            // than it can pay for; the ghost shows the unpaid part and the note.
            _selected.Clear();
            _selected.AddRange(builders);
            _placingType = wallType;
            int ax = (int)MathF.Floor(home.X);
            int ay = (int)MathF.Floor(home.Y);
            List<Vector2I> line = WallLine(new Vector2I(ax + 4, ay), new Vector2I(ax + 4, ay + 70));
            int paid = PaidWallCells(line, builders.ToArray()).Count;
            ShowWallGhost(line);
            (int wood, int stone, int food, int gold) = _world.GetBuildingPrice(player, wallType);
            _target = ToWorld(ax + 4f, ay + 50f, 0f);
            _distance = distance;
            UpdateCamera();
            return $"Wall test (afford): a line of {line.Count} cells, {paid} paid for with stone {_world.GetStockpile(player, ResourceKind.Stone)} "
                + $"at {wood}/{stone}/{food}/{gold} a section; ghost has {_wallGhost?.GetChildCount() ?? 0} parts";
        }

        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        _selected.Clear();
        _selected.AddRange(builders);
        _placingType = wallType;
        int cx = (int)MathF.Floor(home.X);
        int cy = (int)MathF.Floor(home.Y);

        // An L: a straight run, a turn, a run the other way; then a diagonal run off the far end.
        LayWall(WallLine(new Vector2I(cx + 8, cy - 6), new Vector2I(cx + 8, cy + 7)));
        LayWall(WallLine(new Vector2I(cx + 8, cy + 7), new Vector2I(cx - 4, cy + 7)));
        LayWall(WallLine(new Vector2I(cx - 4, cy + 7), new Vector2I(cx - 9, cy + 12)));
        _placingType = -1;
        _humanPlayer = previousHuman;
        string house = RunBuildTest(player, "House");
        _wallTestPlayer = player;
        _wallTestGateTick = _world.Tick + (SimWorld.TicksPerSecond * 4);
        _target = _wallTestFocus == "diagonal" ? ToWorld(cx - 6f, cy + 9.5f, 0f) : ToWorld(home.X + 1.5f, home.Y + 3f, 0f);
        _distance = distance;
        UpdateCamera();
        return $"Wall test: {builders.Count} citizens of player {player} lay wall type {wallType} around {cx},{cy}; {house}";
    }

    /// <summary>One tick of the wall check: makes the gate when its time comes.</summary>
    private void StepWallTest()
    {
        if (_world is not null && _wallTestGate >= 0 && !_wallTestSentAway && _wallTestFocus.StartsWith("gateshut", StringComparison.Ordinal)
            && _world.IsOpenGate(_wallTestGate))
        {
            // "gateshut": once the gate stands, its builders walk well away so that it shuts.
            _wallTestSentAway = true;
            var walkers = new List<int>();
            for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
            {
                if (!_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _wallTestPlayer)
                {
                    walkers.Add(id);
                }
            }

            FixVector2 gate = _world.GetPosition(_wallTestGate);
            Issue(new PlayerCommand(_world.Tick + 1, _wallTestPlayer, CommandType.Move, walkers.ToArray(),
                new FixVector2(gate.X - Fix64.FromInt(18), gate.Y), -1));
            _wallTestLog.Add($"{walkers.Count} units sent away from the gate");
        }

        if (_world is null || _wallTestPlayer < 0 || _wallTestGateTick < 0 || _world.Tick < _wallTestGateTick)
        {
            return;
        }

        Dictionary<(int, int), (int Id, int Owner, bool Gate)> cells = WallCells();
        foreach (((int x, int y), (int id, int owner, bool gate)) in cells.OrderBy(entry => entry.Key.Item1).ThenBy(entry => entry.Key.Item2))
        {
            // A section in the middle of the first (north to south) run.
            if (owner == _wallTestPlayer && !gate && !_world.IsUnderConstruction(id) && _world.GetGateFor(_world.GetTypeId(id)) is int gateType and >= 0
                && cells.ContainsKey((x, y - 1)) && cells.ContainsKey((x, y + 1)) && !cells.ContainsKey((x - 1, y)) && !cells.ContainsKey((x + 1, y)))
            {
                if (!FindGateRun(cells, (x, y), gateType, owner, out int[] run, out (int X, int Y)[] runCells, out _))
                {
                    continue;
                }

                Issue(new PlayerCommand(_world.Tick + 1, _wallTestPlayer, CommandType.MakeGate, run, FixVector2.Zero, gateType));
                _wallTestLog.Add($"gate ordered on {run.Length} sections from {runCells[0].X},{runCells[0].Y} to {runCells[^1].X},{runCells[^1].Y} (type {gateType})");
                _wallTestGate = id;
                _wallTestGateTick = -1;
                if (_wallTestFocus.StartsWith("gate", StringComparison.Ordinal))
                {
                    // "gate,yaw,pitch" also turns the camera.
                    string[] parts = _wallTestFocus.Split(',');
                    float? yaw = parts.Length > 2 && float.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out float y0) ? y0 : null;
                    float? pitch = parts.Length > 2 && float.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out float p0) ? p0 : null;
                    FocusOn(((runCells[0].X + runCells[^1].X) * 0.5f) + 0.5f, ((runCells[0].Y + runCells[^1].Y) * 0.5f) + 0.5f, _distance, yaw, pitch);
                }
                break;
            }
        }
    }

    /// <summary>What the wall check has to show: sections by piece, gates and roads.</summary>
    public string WallSummary()
    {
        if (_world is null)
        {
            return "Wall summary: no match";
        }

        var pieces = new SortedDictionary<string, int>();
        int unfinished = 0;
        foreach ((int Id, int Owner, bool Gate) wall in WallCells().Values)
        {
            string key = _wallPieceShown.TryGetValue(wall.Id, out string? shown) ? shown[(shown.IndexOf('|') + 1)..] : "?";
            key = key.Length > 0 ? key[0] switch { 'c' => "pillar", 'g' => key.EndsWith('o') ? "gate open" : "gate shut", _ => key.Contains('d') && key[1] == 'd' ? "diagonal" + Slope(key) : "straight" + Slope(key) } : key;
            pieces[key] = pieces.TryGetValue(key, out int count) ? count + 1 : 1;
            unfinished += _world.IsUnderConstruction(wall.Id) ? 1 : 0;
        }

        int roadCells = 0;
        foreach (HashSet<(int X, int Y)> roads in _roadCells.Values)
        {
            roadCells += roads.Count;
        }

        if (_wallTestGate >= 0)
        {
            _wallTestLog.Add($"gate section {_wallTestGate} is type {_world.GetTypeId(_wallTestGate)}, alive {_world.IsAlive(_wallTestGate)}, open {_world.IsOpenGate(_wallTestGate)}, "
                + $"group '{_playUnits[_wallTestGate].Group.Model.Name}', shown '{(_wallPieceShown.TryGetValue(_wallTestGate, out string? gateShown) ? gateShown : "-")}'");
        }

        return $"Wall summary: {string.Join(", ", pieces.Select(entry => $"{entry.Key} x{entry.Value}"))}; unfinished {unfinished}; "
            + $"roads {_roadLines.Count} ({roadCells} cells); {string.Join("; ", _wallTestLog)}";

        static string Slope(string key) => key.EndsWith("_down_up", StringComparison.Ordinal) ? " (steep)" : key.EndsWith("_up", StringComparison.Ordinal) ? " (sloped)" : string.Empty;
    }
}
