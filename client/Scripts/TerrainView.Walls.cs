using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Walls and gates, as in the game: a citizen drags a wall out as a line of one-cell sections.
/// The game's wall set (units/bld_xwallset_06.udf and the like) has a pillar ("connector") with
/// short arms, straight and diagonal sections, and sloped versions of each ("_up", "_down_up").
/// Each section is drawn as the piece its neighbours call for: a straight or diagonal piece in
/// the middle of a run, a pillar where the wall ends, turns or branches. A finished section can be
/// made into a gate (the gate is an entry the wall itself makes in the technology table); a gate
/// opens its door while its owner's side walks through.
/// </summary>
public partial class TerrainView
{
    private const string ConnectorSuffix = "_connector";
    private const string GateSuffix = "_straight";

    // Height differences across a section that call for a sloped piece. The game's sloped pieces
    // rise 0.29 ("_up") and 0.58 ("_down_up") over their length.
    private const float SlopeStep = 0.14f;
    private const float SteepStep = 0.43f;

    // How near one of its side's units has to be for a gate to stand open, in tiles.
    private const float GateOpenRange = 1.8f;

    private static readonly (int X, int Y)[] WallDirections =
    {
        (0, 1), (1, 0), (0, -1), (-1, 0), (1, 1), (1, -1), (-1, -1), (-1, 1),
    };

    /// <summary>A wall type's pieces and the gate it can become.</summary>
    private sealed class WallSet
    {
        public required int WallType { get; init; }

        /// <summary>Start of the piece model names, such as "wall_06"; empty when the pieces are not known.</summary>
        public required string Prefix { get; init; }

        public required string TextureName { get; init; }

        public required float Scale { get; init; }

        public int GateType { get; set; } = -1;

        public Production? Gate { get; set; }

        /// <summary>Start of the gate's model names, such as "Gate_06".</summary>
        public string GatePrefix { get; set; } = string.Empty;
    }

    private readonly Dictionary<int, WallSet> _wallSets = new();
    private readonly Dictionary<int, WallSet> _wallSetOfGate = new();
    private readonly HashSet<PlacedGroup> _wallPieceGroups = new();
    private readonly Dictionary<(int Type, int Owner, string Key), PlacedGroup> _pieceGroups = new();
    private readonly Dictionary<int, string> _wallPieceShown = new();
    private readonly Dictionary<(string Model, int Owner), List<(ArrayMesh Mesh, Transform3D Local, string Name)>?> _pieceParts = new();
    private int _wallsSeenVersion = -1;

    // Placing a wall: the first cell of the line, once the player has pressed on the ground.
    private Vector2I? _wallStart;
    private Vector2I _wallEnd;
    private bool _wallDragged;
    private Node3D? _wallGhost;
    private StandardMaterial3D? _ghostUnpaidMaterial;
    private string _wallGhostKey = string.Empty;

    /// <summary>True for a wall section or gate type.</summary>
    private bool IsWallOrGateType(int typeId) => _wallSets.ContainsKey(typeId) || _wallSetOfGate.ContainsKey(typeId);

    /// <summary>Notes a wall type that citizens build, with the names of its pieces.</summary>
    private void DefineWall(SimWorld world, Production item, SceneryModel model)
    {
        string file = model.ModelFile;
        string prefix = file.EndsWith(ConnectorSuffix, StringComparison.OrdinalIgnoreCase) ? file[..^ConnectorSuffix.Length] : string.Empty;
        _wallSets[item.TypeId] = new WallSet
        {
            WallType = item.TypeId,
            Prefix = prefix,
            TextureName = model.TextureName,
            Scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f,
        };
        world.DefineWallType(item.TypeId, -1);
    }

    /// <summary>Defines the gate a wall type can become: a one-cell building that the wall itself puts up.</summary>
    private void DefineGate(SimWorld world, int wallType, Production item, SceneryModel model)
    {
        if (!_wallSets.TryGetValue(wallType, out WallSet? set) || set.Gate is not null)
        {
            return;
        }

        if (!_buildingFootprints.ContainsKey(item.TypeId))
        {
            world.DefineBuildingType(new BuildingType(
                item.TypeId,
                HitPointsForVariant(model.HitPoints > 0 ? model.HitPoints : BuildingHitPoints, item.TypeId, model.FamilyId),
                Fix64.Half,
                Fix64.FromFloatData(model.LineOfSight),
                wallType,
                item.Cost.Wood,
                item.Cost.Stone,
                item.Cost.Food,
                item.Cost.Gold,
                Math.Max(1, item.Cost.Milliseconds * SimWorld.TicksPerSecond / 1000),
                0,
                0,
                false)
            {
                Width = 1,
                Depth = 1,
            });
            _buildingFootprints[item.TypeId] = (1, 1);
            _typeNames.TryAdd(item.TypeId, item.Name);
            world.DefineDefensiveType(item.TypeId);
            world.SetTypeEpochs(item.TypeId, item.FirstEpoch, item.LastEpoch);
        }

        string file = model.ModelFile;
        set.GateType = item.TypeId;
        set.Gate = item;
        set.GatePrefix = file.EndsWith(GateSuffix, StringComparison.OrdinalIgnoreCase) ? file[..^GateSuffix.Length] : string.Empty;
        _wallSetOfGate[item.TypeId] = set;
        world.DefineWallType(wallType, item.TypeId);
    }

    /// <summary>The gate button on the bar while one finished wall section of the player is selected.</summary>
    private void AddGateButton(int section, HashSet<int> used)
    {
        if (_world is null || !_wallSets.TryGetValue(_world.GetTypeId(section), out WallSet? set) || set.Gate is not { } gate
            || _world.IsUnderConstruction(section) || !_world.IsTypeAvailable(_humanPlayer, gate.TypeId))
        {
            return;
        }

        int slot = gate.Slot > 0 ? gate.Slot : 1;
        while (!used.Add(slot))
        {
            slot++;
        }

        _hudButtons.Add(new HudButton(slot, gate.Icon, gate.Name, $"{gate.Name} ({CostText(gate.Cost)})", CanAfford(_humanPlayer, gate.Cost), 0, -1f)
        {
            Help = gate.Help,
            Key = gate.KeyNow(TechKey),
        });
        _hudActions.Add(('g', gate.TypeId));
    }

    /// <summary>
    /// The wall sections a gate being placed would replace, for a point on the screen: a straight
    /// run of <see cref="GateWidth"/> finished sections of the player's own wall of the right kind
    /// through the section under the pointer (or the wall cell nearest it), along the wall's line
    /// where there is a choice. False when there is no such run.
    /// </summary>
    private bool TryGateSpot(Vector2 screenPoint, int gateType, out int[] sections, out (int X, int Y)[] runCells, out (int X, int Y) along, out (int X, int Y) cell)
    {
        sections = Array.Empty<int>();
        runCells = Array.Empty<(int, int)>();
        along = (0, 1);
        cell = default;
        if (_world is null || !TryPickGround(screenPoint, out Vector2 tile))
        {
            return false;
        }

        cell = (Mathf.FloorToInt(tile.X), Mathf.FloorToInt(tile.Y));
        Dictionary<(int, int), (int Id, int Owner, bool Gate)> cells = WallCells();
        if (FindGateRun(cells, cell, gateType, _humanPlayer, out sections, out runCells, out along))
        {
            return true;
        }

        // Near a wall but not on it: try the wall cells around the pointer, nearest first.
        var near = new List<((int X, int Y) Cell, float Distance)>();
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                (int X, int Y) other = (cell.X + dx, cell.Y + dy);
                if ((dx != 0 || dy != 0) && cells.ContainsKey(other))
                {
                    near.Add((other, new Vector2(other.X + 0.5f - tile.X, other.Y + 0.5f - tile.Y).LengthSquared()));
                }
            }
        }

        near.Sort((p, q) => p.Distance.CompareTo(q.Distance));
        foreach (((int X, int Y) other, _) in near)
        {
            if (FindGateRun(cells, other, gateType, _humanPlayer, out sections, out runCells, out along))
            {
                cell = other;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Mouse input while a place for a gate is chosen: the gate shows on the wall where one fits
    /// (red where it does not), a left click turns those sections into the gate (Shift keeps
    /// placing more), a right click gives up. True when the input was used up.
    /// </summary>
    private bool GatePlacingInput(InputEvent inputEvent)
    {
        if (_world is null)
        {
            return false;
        }

        int gateType = _placingType;
        if (inputEvent is InputEventMouseMotion motion)
        {
            if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
            {
                return false;
            }

            ShowGateGhost(motion.Position, gateType);
            return true;
        }

        if (inputEvent is not InputEventMouseButton button || button.ButtonIndex is not (MouseButton.Left or MouseButton.Right))
        {
            return false;
        }

        if (!button.Pressed)
        {
            return true;
        }

        if (button.ButtonIndex == MouseButton.Right)
        {
            CancelPlacing();
            return true;
        }

        if (!TryGateSpot(button.Position, gateType, out int[] sections, out _, out _, out _))
        {
            return true;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.MakeGate, sections, FixVector2.Zero, gateType));
        PlayOrderSound();
        if (!button.ShiftPressed)
        {
            CancelPlacing();
        }
        else
        {
            ClearWallGhost();
        }

        return true;
    }

    /// <summary>
    /// Shows the gate being placed: its two pillars and shut doors along the wall where it fits,
    /// the same in red on the cells under the pointer where it does not.
    /// </summary>
    private void ShowGateGhost(Vector2 screenPoint, int gateType)
    {
        if (!_wallSetOfGate.TryGetValue(gateType, out WallSet? set))
        {
            return;
        }

        bool fits = TryGateSpot(screenPoint, gateType, out _, out (int X, int Y)[] runCells, out (int X, int Y) along, out (int X, int Y) cell);
        if (!fits)
        {
            if (!TryPickGround(screenPoint, out Vector2 tile))
            {
                return;
            }

            cell = (Mathf.FloorToInt(tile.X), Mathf.FloorToInt(tile.Y));
            along = (0, 1);
            runCells = new (int X, int Y)[GateWidth];
            for (int i = 0; i < GateWidth; i++)
            {
                runCells[i] = (cell.X, cell.Y + i - 1);
            }
        }

        ShowGateRunGhost(set, runCells, along, fits);
    }

    /// <summary>
    /// Mouse input while a wall is placed: press on the ground where it starts, drag (or move and
    /// click again) to where it ends, and it is laid in a line of cells at whatever angle that is.
    /// Shift keeps the wall tool for another line; a right click gives up.
    /// </summary>
    private bool WallPlacingInput(InputEvent inputEvent)
    {
        if (_world is null)
        {
            return false;
        }

        if (inputEvent is InputEventMouseMotion motion)
        {
            if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
            {
                return false;
            }

            if (TryPickGround(motion.Position, out Vector2 over))
            {
                Vector2I cell = new((int)MathF.Floor(over.X), (int)MathF.Floor(over.Y));
                if (_wallStart is { } start && cell != _wallEnd)
                {
                    _wallDragged |= (motion.ButtonMask & MouseButtonMask.Left) != 0 && cell != start;
                }

                _wallEnd = cell;
                ShowWallGhost(WallLine(_wallStart ?? cell, cell));
            }

            return true;
        }

        if (inputEvent is not InputEventMouseButton button || button.ButtonIndex is not (MouseButton.Left or MouseButton.Right))
        {
            return false;
        }

        if (button.ButtonIndex == MouseButton.Right)
        {
            if (button.Pressed)
            {
                CancelPlacing();
            }

            return true;
        }

        if (!TryPickGround(button.Position, out Vector2 tile))
        {
            return true;
        }

        Vector2I here = new((int)MathF.Floor(tile.X), (int)MathF.Floor(tile.Y));
        if (button.Pressed && _wallStart is null)
        {
            _wallStart = here;
            _wallEnd = here;
            _wallDragged = false;
            ShowWallGhost(WallLine(here, here));
            return true;
        }

        if (_wallStart is not { } from)
        {
            return true;
        }

        // A press and release on one cell leaves the start set: the end is the next click.
        if (!button.Pressed && !_wallDragged && here == from)
        {
            return true;
        }

        if (!button.Pressed && !_wallDragged)
        {
            return true;
        }

        LayWall(WallLine(from, here));
        _wallStart = null;
        _wallDragged = false;
        if (!button.ShiftPressed)
        {
            CancelPlacing();
        }
        else
        {
            ShowWallGhost(WallLine(here, here));
        }

        return true;
    }

    /// <summary>
    /// The cells of a wall from one cell to another at any angle: a line of cells each touching
    /// the one before (side or corner), ending on the other cell itself.
    /// </summary>
    private static List<Vector2I> WallLine(Vector2I from, Vector2I to)
    {
        var cells = new List<Vector2I> { from };
        int dx = Math.Abs(to.X - from.X);
        int dy = -Math.Abs(to.Y - from.Y);
        int stepX = Math.Sign(to.X - from.X);
        int stepY = Math.Sign(to.Y - from.Y);
        int error = dx + dy;
        int x = from.X;
        int y = from.Y;
        while ((x != to.X || y != to.Y) && cells.Count <= MaxWallCells)
        {
            int doubled = 2 * error;
            if (doubled >= dy)
            {
                error += dy;
                x += stepX;
            }

            if (doubled <= dx)
            {
                error += dx;
                y += stepY;
            }

            cells.Add(new Vector2I(x, y));
        }

        return cells;
    }

    /// <summary>The longest wall one drag lays, in cells.</summary>
    private const int MaxWallCells = 200;

    /// <summary>
    /// Orders the selected citizens to build a wall along cells: one building per free cell, as
    /// many as the player can pay for, nearest the builders first (so a wall too long to afford
    /// is laid from their end without gaps, and the rest shows on the ghost as unpaid). The
    /// orders go far end first so that the builders start at the near end and work along.
    /// </summary>
    private void LayWall(List<Vector2I> cells)
    {
        if (_world is null)
        {
            return;
        }

        int[] builders = SelectedBuilders();
        if (builders.Length == 0)
        {
            return;
        }

        List<int> chosen = PaidWallCells(cells, builders);
        bool any = false;
        for (int n = chosen.Count - 1; n >= 0; n--)
        {
            Vector2I cell = cells[chosen[n]];
            FixVector2 spot = _world.SnapBuildingPosition(_placingType, new FixVector2(Fix64.FromFloatData(cell.X + 0.5f), Fix64.FromFloatData(cell.Y + 0.5f)));
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Build, builders, spot, _placingType));
            any = true;
        }

        if (any)
        {
            PlayOrderSound();
        }
    }

    /// <summary>
    /// The cells of a wall line (by index) that would be built: the free ones, nearest the
    /// builders first, as many as the player can pay for.
    /// </summary>
    private List<int> PaidWallCells(List<Vector2I> cells, int[] builders)
    {
        var chosen = new List<int>();
        if (_world is null)
        {
            return chosen;
        }

        int nearest = 0;
        if (builders.Length > 0)
        {
            float best = float.MaxValue;
            Vector2 middle = Vector2.Zero;
            foreach (int id in builders)
            {
                middle += _playUnits[id].Current;
            }

            middle /= builders.Length;
            for (int i = 0; i < cells.Count; i++)
            {
                float distance = middle.DistanceSquaredTo(new Vector2(cells[i].X + 0.5f, cells[i].Y + 0.5f));
                if (distance < best)
                {
                    best = distance;
                    nearest = i;
                }
            }
        }

        var order = new List<int>();
        for (int i = 0; i < cells.Count; i++)
        {
            order.Add(i);
        }

        order.Sort((a, b) => Math.Abs(a - nearest) != Math.Abs(b - nearest) ? Math.Abs(a - nearest).CompareTo(Math.Abs(b - nearest)) : a.CompareTo(b));
        int affordable = _world.BuildingsAffordable(_humanPlayer, _placingType);
        foreach (int i in order)
        {
            if (chosen.Count >= affordable)
            {
                break;
            }

            if (_world.CanPlaceBuilding(_placingType, _world.SnapBuildingPosition(_placingType, new FixVector2(Fix64.FromFloatData(cells[i].X + 0.5f), Fix64.FromFloatData(cells[i].Y + 0.5f)))))
            {
                chosen.Add(i);
            }
        }

        return chosen;
    }

    /// <summary>
    /// Shows the wall that would be laid: the real pieces it would be made of, red where a
    /// section cannot go.
    /// </summary>
    private void ShowWallGhost(List<Vector2I> cells)
    {
        if (_world is null || !_wallSets.TryGetValue(_placingType, out WallSet? set) || _textureLoader is null)
        {
            return;
        }

        var free = new bool[cells.Count];
        var unpaid = new bool[cells.Count];
        var paid = new HashSet<int>(PaidWallCells(cells, SelectedBuilders()));
        int unpaidCount = 0;
        int firstUnpaid = -1;
        var key = new StringBuilder();
        for (int i = 0; i < cells.Count; i++)
        {
            free[i] = _world.CanPlaceBuilding(_placingType, new FixVector2(Fix64.FromFloatData(cells[i].X + 0.5f), Fix64.FromFloatData(cells[i].Y + 0.5f)));
            unpaid[i] = free[i] && !paid.Contains(i);
            if (unpaid[i])
            {
                unpaidCount++;
                firstUnpaid = firstUnpaid < 0 || IsNearerBuilders(i, firstUnpaid, paid) ? i : firstUnpaid;
            }

            key.Append(cells[i].X).Append(',').Append(cells[i].Y).Append(!free[i] ? '-' : unpaid[i] ? '$' : '+').Append(';');
        }

        if (key.ToString() == _wallGhostKey && _wallGhost is not null && IsInstanceValid(_wallGhost))
        {
            return;
        }

        ClearWallGhost();
        _wallGhostKey = key.ToString();
        _wallGhost = new Node3D();
        _viewport.AddChild(_wallGhost);
        _ghostBlockedMaterial ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.1f, 0.05f, 0.45f),
        };
        _ghostUnpaidMaterial ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.62f, 0f, 0.75f),
        };

        // The line on its own decides the pieces, joined to the player's own wall where it meets it.
        var line = new HashSet<(int, int)>();
        foreach (Vector2I cell in cells)
        {
            line.Add((cell.X, cell.Y));
        }

        Dictionary<(int, int), (int Id, int Owner, bool Gate)> standing = WallCells();
        for (int i = 0; i < cells.Count; i++)
        {
            (int, int) at = (cells[i].X, cells[i].Y);
            bool Joined((int X, int Y) other) =>
                line.Contains(other) || (standing.TryGetValue(other, out var wall) && wall.Owner == _humanPlayer);
            (string key2, float z, float angle, List<(string Model, string? Part, Transform3D Local)> pieces) = ChoosePiece(set, at, Joined, gate: false, open: false);
            _ = key2;
            Transform3D placement = Placement(set.Scale, at.Item1 + 0.5f, at.Item2 + 0.5f, Math.Max(z, 0f), angle);
            foreach ((string model, string? part, Transform3D local) in pieces)
            {
                foreach ((ArrayMesh mesh, Transform3D partLocal, string name) in PieceParts(model, _humanPlayer, set))
                {
                    if (part is not null ? name != part : name.StartsWith("sub", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    _wallGhost.AddChild(new MeshInstance3D
                    {
                        Mesh = mesh,
                        Transform = placement * local * partLocal,
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                        MaterialOverlay = !free[i] ? _ghostBlockedMaterial : unpaid[i] ? _ghostUnpaidMaterial : null,
                    });
                }
            }
        }

        if (unpaidCount > 0 && firstUnpaid >= 0)
        {
            // The note goes over the end being dragged when that end is unpaid, else where the paid part stops.
            Vector2I noteAt = unpaid[cells.Count - 1] ? cells[^1] : cells[firstUnpaid];
            ShowUnpaidWallNote(noteAt, paid.Count, paid.Count + unpaidCount);
        }
    }

    /// <summary>
    /// The note over a wall line the player cannot pay for in full: which resources run short
    /// and how many of its sections will be built.
    /// </summary>
    private void ShowUnpaidWallNote(Vector2I at, int built, int wanted)
    {
        if (_world is null || _wallGhost is null)
        {
            return;
        }

        (int wood, int stone, int food, int gold) = _world.GetBuildingPrice(_humanPlayer, _placingType);
        var lacking = new List<string>();
        foreach ((ResourceKind kind, int price, string name) in new[]
            { (ResourceKind.Wood, wood, "wood"), (ResourceKind.Stone, stone, "stone"), (ResourceKind.Food, food, "food"), (ResourceKind.Gold, gold, "gold") })
        {
            if (price > 0 && _world.GetStockpile(_humanPlayer, kind) < (long)price * wanted)
            {
                lacking.Add(name);
            }
        }

        _wallGhost.AddChild(new Label3D
        {
            Text = $"Not enough {string.Join(" and ", lacking)}: {built} of {wanted} sections",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FontSize = 40,
            OutlineSize = 10,
            PixelSize = 0.012f,
            Modulate = new Color(1f, 0.78f, 0.2f),
            Position = ToWorld(at.X + 0.5f, at.Y + 0.5f, GroundHeight(at.X + 0.5f, at.Y + 0.5f) + 2.4f),
        });
    }

    /// <summary>True when cell a of a wall line lies nearer the paid part (the builders' end) than cell b.</summary>
    private static bool IsNearerBuilders(int a, int b, HashSet<int> paid)
    {
        int Distance(int i)
        {
            int best = int.MaxValue;
            foreach (int p in paid)
            {
                best = Math.Min(best, Math.Abs(p - i));
            }

            return best == int.MaxValue ? i : best;
        }

        return Distance(a) < Distance(b);
    }

    private void ClearWallGhost()
    {
        if (_wallGhost is not null && IsInstanceValid(_wallGhost))
        {
            _wallGhost.QueueFree();
        }

        _wallGhost = null;
        _wallGhostKey = string.Empty;
        if (_placingType < 0)
        {
            _wallStart = null;
            _wallDragged = false;
        }
    }

    /// <summary>Forgets the pieces drawn in a match; called when the match's groups go.</summary>
    private void ResetWalls()
    {
        _wallPieceGroups.Clear();
        _pieceGroups.Clear();
        _wallPieceShown.Clear();
        _pieceParts.Clear();
        _wallsSeenVersion = -1;
        _wallStart = null;
        _gateSlide.Clear();
        _gateSlideAt = 0;
    }

    /// <summary>Cells under the wall sections and gates standing now, by cell.</summary>
    private Dictionary<(int, int), (int Id, int Owner, bool Gate)> WallCells()
    {
        var cells = new Dictionary<(int, int), (int Id, int Owner, bool Gate)>();
        if (_world is null)
        {
            return cells;
        }

        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (!unit.Building || unit.Gone || !_world.IsAlive(id))
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            bool gate = _wallSetOfGate.ContainsKey(type);
            if (!gate && !_wallSets.ContainsKey(type))
            {
                continue;
            }

            FixVector2 at = _world.GetPosition(id);
            cells[(at.X.FloorToInt(), at.Y.FloorToInt())] = (id, _world.GetOwner(id), gate);
        }

        return cells;
    }

    /// <summary>
    /// Draws every wall section and gate as the piece its neighbours call for, moving it to the
    /// drawing group of that piece when the piece changes.
    /// </summary>
    private void UpdateWalls()
    {
        if (_world is null || _wallSets.Count == 0)
        {
            return;
        }

        Dictionary<(int, int), (int Id, int Owner, bool Gate)> cells = WallCells();
        int version = cells.Count;
        foreach (((int x, int y), (int id, int owner, bool gate)) in cells)
        {
            version = unchecked((version * 31) + (x * 7919) + (y * 104729) + (id * 13) + (gate ? 1 : 0) + _world.GetTypeId(id));
        }

        bool anyGate = false;
        foreach ((int Id, int Owner, bool Gate) wall in cells.Values)
        {
            anyGate |= wall.Gate;
        }

        // Gates open and shut with the units around them, so a map with gates looks every frame.
        if (version == _wallsSeenVersion && !anyGate)
        {
            return;
        }

        _wallsSeenVersion = version;
        if (anyGate)
        {
            StepGateSlides(cells);
        }

        var resized = new HashSet<PlacedGroup>();
        foreach (((int x, int y), (int id, int owner, bool gate)) in cells)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.FogHidden || unit.FogFrozen)
            {
                // Out of sight a wall keeps the look it was last seen with.
                continue;
            }

            int type = _world.GetTypeId(id);
            WallSet? set = gate ? _wallSetOfGate[type] : _wallSets[type];
            if ((gate ? set.GatePrefix : set.Prefix).Length == 0)
            {
                continue;
            }

            bool Joined((int X, int Y) other) => cells.TryGetValue(other, out var wall) && wall.Owner == owner;
            (string key, float z, float angle, List<(string Model, string? Part, Transform3D Local)> pieces) piece;
            if (!gate || !TryGateRunPiece(set, id, GateSlideOf(id), Joined, out piece))
            {
                bool open = gate && !_world.IsUnderConstruction(id) && FriendNearGate(owner, x + 0.5f, y + 0.5f);
                piece = ChoosePiece(set, (x, y), Joined, gate, open);
            }

            (string key, float z, float angle, List<(string Model, string? Part, Transform3D Local)> pieces) = piece;
            key = $"{type}|{key}";
            if (_wallPieceShown.TryGetValue(id, out string? shown) && shown == key && unit.TypeId == type)
            {
                continue;
            }

            PlacedGroup? group = PieceGroup(type, owner, key, set, pieces);
            if (group is null)
            {
                continue;
            }

            _wallPieceShown[id] = key;
            if (ReferenceEquals(group, unit.Group))
            {
                continue;
            }

            if (!_runtimeGroups.Contains(group) && !_itemCounts.Exists(entry => ReferenceEquals(entry.Group, group)))
            {
                _itemCounts.Add((group, group.Items.Count));
            }

            _retired.Add((unit.Group, unit.Index));
            resized.Add(unit.Group);
            group.Items.Add(new ScenarioObject(type, 1_000_000 + id, x + 0.5f, y + 0.5f, z, angle, true, owner));
            resized.Add(group);
            _playUnits[id] = new PlayUnit
            {
                Group = group,
                Index = group.Items.Count - 1,
                Previous = unit.Previous,
                Current = unit.Current,
                Yaw = angle,
                Building = true,
                Trained = true,
                TypeId = type,
                Owner = owner,
                Spotted = unit.Spotted,
            };
        }

        foreach (PlacedGroup group in resized)
        {
            ResizeInstances(group);
        }
    }

    /// <summary>True when a unit of the gate owner's side (not a building) stands near the gate.</summary>
    private bool FriendNearGate(int owner, float column, float row, float reach = GateOpenRange)
    {
        if (_world is null)
        {
            return false;
        }

        float range = reach * reach;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.Building || unit.Gone || !_world.IsAlive(id) || !_world.AreAllies(owner, _world.GetOwner(id)))
            {
                continue;
            }

            Vector2 at = unit.Current;
            float dx = at.X - column;
            float dy = at.Y - row;
            if ((dx * dx) + (dy * dy) <= range)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The piece a section is drawn as, given which of the eight cells around it hold its side's
    /// wall: its key, height and turn, and the models (and model parts) it is made of, each with
    /// its own turn. A part of null means the model's main body without its arms.
    /// </summary>
    private (string Key, float Z, float Angle, List<(string Model, string? Part, Transform3D Local)> Pieces) ChoosePiece(
        WallSet set, (int X, int Y) cell, Func<(int X, int Y), bool> joined, bool gate, bool open)
    {
        var around = new List<(int X, int Y)>();
        foreach ((int dx, int dy) in WallDirections)
        {
            if (!joined((cell.X + dx, cell.Y + dy)))
            {
                continue;
            }

            // A corner neighbour that is also beside one of the side neighbours is joined through
            // that one; the pillar does not reach for it.
            if (dx != 0 && dy != 0 && (joined((cell.X + dx, cell.Y)) || joined((cell.X, cell.Y + dy))))
            {
                continue;
            }

            around.Add((dx, dy));
        }

        float centreX = cell.X + 0.5f;
        float centreY = cell.Y + 0.5f;
        var pieces = new List<(string Model, string? Part, Transform3D Local)>();
        if (gate)
        {
            // A gate lies along its wall: through a pair of opposite neighbours if it has one.
            (int X, int Y) along = (0, 1);
            bool found = false;
            foreach ((int X, int Y) side in around)
            {
                if (around.Contains((-side.X, -side.Y)) && (!found || (side.X == 0 || side.Y == 0)))
                {
                    along = side;
                    found = true;
                }
            }

            if (!found && around.Count > 0)
            {
                along = around[0];
            }

            bool diagonal = along.X != 0 && along.Y != 0;
            string model = set.GatePrefix + (diagonal ? "_diagonal" : "_straight");
            // The gatehouse lies along the wall; its door ('sub 7') fills the wall line when shut.
            float yaw = DirectionYaw(along);
            pieces.Add((model, null, Transform3D.Identity));
            if (!open)
            {
                pieces.Add((model, "sub 7", Transform3D.Identity));
            }

            return ($"g{(diagonal ? 'd' : 's')}{along.X},{along.Y}{(open ? 'o' : 'c')}", GroundHeight(centreX, centreY), yaw, pieces);
        }

        if (around.Count == 2 && around[0].X == -around[1].X && around[0].Y == -around[1].Y)
        {
            // In the middle of a straight run: a straight or diagonal section, sloped to the ground.
            (int X, int Y) along = around[0];
            bool diagonal = along.X != 0 && along.Y != 0;
            float lowX = centreX - (along.X * 0.5f);
            float lowY = centreY - (along.Y * 0.5f);
            float highX = centreX + (along.X * 0.5f);
            float highY = centreY + (along.Y * 0.5f);
            float low = GroundHeight(lowX, lowY);
            float high = GroundHeight(highX, highY);
            if (high < low)
            {
                along = (-along.X, -along.Y);
                (low, high) = (high, low);
            }

            float rise = (high - low) * (diagonal ? 0.75f : 1f);
            string slope = rise < SlopeStep ? string.Empty : rise < SteepStep ? "_up" : "_down_up";
            float z = slope switch
            {
                "_up" => low,
                _ => (low + high) * 0.5f,
            };
            string model = set.Prefix + (diagonal ? "_diagonal" : "_straight") + slope;
            pieces.Add((model, null, Transform3D.Identity));
            return ($"w{(diagonal ? 'd' : 's')}{along.X},{along.Y}{slope}", z, DirectionYaw(along), pieces);
        }

        // An end, a turn or a branch: a pillar, with an arm out to each neighbour.
        float here = GroundHeight(centreX, centreY);
        string connector = set.Prefix + ConnectorSuffix;
        pieces.Add((connector, null, Transform3D.Identity));
        var key = new StringBuilder("c");
        foreach ((int dx, int dy) in around)
        {
            bool diagonal = dx != 0 && dy != 0;
            float there = GroundHeight(centreX + dx, centreY + dy) - here;
            float step = diagonal ? SlopeStep * 1.4f : SlopeStep;
            int arm = (diagonal ? 4 : 1) + (there > step ? 1 : there < -step ? 2 : 0);
            pieces.Add((connector, $"sub {arm}", new Transform3D(new Basis(Vector3.Up, DirectionYaw((dx, dy))), Vector3.Zero)));
            key.Append(dx + 1).Append(dy + 1).Append(arm);
        }

        return (key.ToString(), here, 0f, pieces);
    }

    /// <summary>The turn that points a model's +Y (the way wall pieces run) along a direction on the map.</summary>
    private static float DirectionYaw((int X, int Y) direction) => MathF.Atan2(-direction.X, direction.Y);

    /// <summary>The drawing group of one piece of a wall type for a player, made the first time it is needed.</summary>
    private PlacedGroup? PieceGroup(int type, int owner, string key, WallSet set, List<(string Model, string? Part, Transform3D Local)> pieces)
    {
        if (_pieceGroups.TryGetValue((type, owner, key), out PlacedGroup? made))
        {
            return made;
        }

        SceneryModel? model = _resolveScenery?.Invoke(type);
        if (model is null || _objects is null)
        {
            return null;
        }

        var groupParts = new List<(InstanceSet Instances, Transform3D Local)>();
        foreach ((string file, string? part, Transform3D local) in pieces)
        {
            foreach ((ArrayMesh mesh, Transform3D partLocal, string name) in PieceParts(file, owner, set))
            {
                // The pillar's and the gate's own body is the model's root; their arms and the
                // gate's door are the parts named "sub n".
                if (part is not null ? name != part : name.StartsWith("sub", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var multiMesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = 0 };
                var node = new MultiMeshInstance3D { Multimesh = multiMesh };
                _scenery.AddChild(node);
                _runtimeNodes.Add(node);
                groupParts.Add((new InstanceSet(multiMesh), local * partLocal));
            }
        }

        if (groupParts.Count == 0)
        {
            return null;
        }

        Color teamColor = owner >= 0 && owner < _objects.Players.Count
            ? new Color(_objects.Players[owner].Red, _objects.Players[owner].Green, _objects.Players[owner].Blue)
            : new Color(0.75f, 0.75f, 0.75f);
        made = new PlacedGroup(model, new List<ScenarioObject>(), groupParts, set.Scale, teamColor);
        _placedGroups.Add(made);
        _runtimeGroups.Add(made);
        _wallPieceGroups.Add(made);
        _pieceGroups[(type, owner, key)] = made;
        return made;
    }

    /// <summary>The meshes of one of the game's wall or gate models in a player's colour, with their part names.</summary>
    private List<(ArrayMesh Mesh, Transform3D Local, string Name)> PieceParts(string modelName, int owner, WallSet set)
    {
        if (_pieceParts.TryGetValue((modelName, owner), out List<(ArrayMesh Mesh, Transform3D Local, string Name)>? cached))
        {
            return cached ?? new List<(ArrayMesh, Transform3D, string)>();
        }

        List<(ArrayMesh Mesh, Transform3D Local, string Name)>? result = null;
        CemModel? model = ModelLookup?.Invoke(modelName);
        if (model is not null && _textureLoader is not null && _objects is not null)
        {
            Color teamColor = owner >= 0 && owner < _objects.Players.Count
                ? new Color(_objects.Players[owner].Red, _objects.Players[owner].Green, _objects.Players[owner].Blue)
                : new Color(0.75f, 0.75f, 0.75f);
            var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            var names = new List<string>();
            CollectParts(model, 0, set.TextureName, _textureLoader, null, teamColor, parts, -1, names);
            result = new List<(ArrayMesh, Transform3D, string)>();
            for (int i = 0; i < parts.Count; i++)
            {
                result.Add((parts[i].Mesh, parts[i].Local, i < names.Count ? names[i] : string.Empty));
            }
        }
        else
        {
            GD.PushWarning($"Wall piece {modelName} is not in the install.");
        }

        _pieceParts[(modelName, owner)] = result;
        return result ?? new List<(ArrayMesh, Transform3D, string)>();
    }
}
