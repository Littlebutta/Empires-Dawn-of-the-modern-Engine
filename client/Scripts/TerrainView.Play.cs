using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Play test for a map: the units placed in the scenario become simulation units that can be
/// selected and ordered around. This file only draws the simulation and turns mouse input into
/// <see cref="PlayerCommand"/>s; every rule lives in <c>OpenEDMW.Sim</c>.
/// </summary>
public partial class TerrainView
{
    private const string ViewHelp = "   Drag to orbit, right-drag to pan, wheel to zoom.";
    private const string PlayHelp =
        "   Drag to select, right-click to move, WASD or arrows to pan, middle-drag to rotate, wheel to zoom.";

    /// <summary>Object table speeds are small numbers; this turns them into tiles per second. Not checked against the game.</summary>
    private const float SpeedScale = 4f;
    private const float MaxWalkableSlope = 0.45f;
    private const float WaterLine = -0.15f;
    private const float ClickRadiusPixels = 22f;
    private const double TickSeconds = 1.0 / SimWorld.TicksPerSecond;

    private sealed record PlacedGroup(
        SceneryModel Model,
        List<ScenarioObject> Items,
        List<(MultiMesh Instances, Transform3D Local)> Parts,
        float Scale);

    private sealed class PlayUnit
    {
        public required PlacedGroup Group { get; init; }

        public required int Index { get; init; }

        public Vector2 Previous { get; set; }

        public Vector2 Current { get; set; }

        public float Yaw { get; set; }

        public bool WasMoving { get; set; }
    }

    private readonly List<PlacedGroup> _placedGroups = new();
    private readonly List<PlayUnit> _playUnits = new();
    private readonly List<int> _selected = new();

    private CheckBox _playBox = null!;
    private Label _helpLabel = null!;
    private SimWorld? _world;
    private double _tickAccumulator;
    private MultiMesh? _selectionRings;
    private MultiMeshInstance3D? _selectionNode;
    private MeshInstance3D? _orderMarker;
    private double _orderMarkerTime;
    private Panel? _dragBox;
    private Vector2 _dragStart;
    private bool _dragging;

    public override void _Process(double delta)
    {
        if (_world is null || !IsVisibleInTree())
        {
            return;
        }

        PanWithKeys((float)delta);

        // The simulation runs at its own fixed rate; drawing only interpolates between two ticks.
        _tickAccumulator += Math.Min(delta, 0.25);
        while (_tickAccumulator >= TickSeconds)
        {
            _tickAccumulator -= TickSeconds;
            _world.Step();
            for (int unit = 0; unit < _playUnits.Count; unit++)
            {
                _playUnits[unit].Previous = _playUnits[unit].Current;
                _playUnits[unit].Current = ToVector(_world.GetPosition(unit));
            }
        }

        DrawUnits((float)(_tickAccumulator / TickSeconds));
        DrawSelection();
        if (_orderMarker is not null && _orderMarker.Visible)
        {
            _orderMarkerTime -= delta;
            _orderMarker.Visible = _orderMarkerTime > 0;
        }
    }

    /// <summary>
    /// Starts the play test, selects every movable unit of one player (or of all players when the
    /// index is negative) and orders them to a tile.
    /// Used by automated checks; returns a one-line summary.
    /// </summary>
    public string RunPlayTest(int playerIndex, float column, float row)
    {
        _playBox.ButtonPressed = true;
        if (_world is null)
        {
            return "Play test could not start";
        }

        _selected.Clear();
        for (int unit = 0; unit < _playUnits.Count; unit++)
        {
            if (playerIndex < 0 || _world.GetOwner(unit) == playerIndex)
            {
                _selected.Add(unit);
            }
        }

        OrderMove(new Vector2(column, row));
        return $"Play test: {_playUnits.Count} movable units, {_selected.Count} of player {playerIndex} ordered to {column},{row}";
    }

    private void StartPlay()
    {
        if (_world is not null || _terrain is null)
        {
            return;
        }

        ScenarioTerrain terrain = _terrain;
        int size = terrain.GridSize;
        var walkable = new bool[size * size];
        for (int row = 0; row < size - 1; row++)
        {
            for (int column = 0; column < size - 1; column++)
            {
                walkable[(row * size) + column] = IsLandCell(terrain, column, row);
            }
        }

        // Buildings, walls, trees and rocks block the cells they stand on.
        foreach (PlacedGroup group in _placedGroups)
        {
            if (IsMobile(group))
            {
                continue;
            }

            foreach (ScenarioObject item in group.Items)
            {
                BlockFootprint(walkable, size, group, item);
            }
        }

        _world = new SimWorld(new NavGrid(size, size, walkable));
        _playUnits.Clear();
        _selected.Clear();
        foreach (PlacedGroup group in _placedGroups)
        {
            if (!IsMobile(group))
            {
                continue;
            }

            for (int i = 0; i < group.Items.Count; i++)
            {
                ScenarioObject item = group.Items[i];
                if (item.Z < WaterLine)
                {
                    // Ships stay where they are until the simulation knows about water movement.
                    continue;
                }

                var position = new FixVector2(Fix64.FromFloatData(item.X), Fix64.FromFloatData(item.Y));
                _world.SpawnUnit(item.PlayerIndex, item.TypeId, position, Fix64.FromFloatData(group.Model.Speed * SpeedScale));
                Vector2 start = ToVector(position);
                _playUnits.Add(new PlayUnit { Group = group, Index = i, Previous = start, Current = start, Yaw = item.Angle });
            }
        }

        _tickAccumulator = 0;
        BuildPlayNodes();
        _helpLabel.Text = PlayHelp + $"   {_playUnits.Count:N0} movable units. You command every player in this test.";
    }

    private void StopPlay()
    {
        if (_world is null)
        {
            return;
        }

        // Put every unit back where the scenario placed it.
        foreach (PlayUnit unit in _playUnits)
        {
            ScenarioObject item = unit.Group.Items[unit.Index];
            SetUnitTransform(unit, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
        }

        _world = null;
        _playUnits.Clear();
        _selected.Clear();
        _selectionNode?.QueueFree();
        _selectionNode = null;
        _selectionRings = null;
        _orderMarker?.QueueFree();
        _orderMarker = null;
        _dragBox?.QueueFree();
        _dragBox = null;
        _dragging = false;
        _helpLabel.Text = ViewHelp;
        if (_playBox.ButtonPressed)
        {
            _playBox.SetPressedNoSignal(false);
        }
    }

    private static bool IsMobile(PlacedGroup group) =>
        group.Items.Count > 0 && group.Items[0].IsUnit && group.Model.Speed > 0.01f && float.IsFinite(group.Model.Speed);

    private static bool IsLandCell(ScenarioTerrain terrain, int column, int row)
    {
        float low = float.MaxValue;
        float high = float.MinValue;
        for (int dy = 0; dy <= 1; dy++)
        {
            for (int dx = 0; dx <= 1; dx++)
            {
                if (!terrain.HasPoint(column + dx, row + dy))
                {
                    return false;
                }

                float height = terrain.GetHeight(column + dx, row + dy);
                low = Math.Min(low, height);
                high = Math.Max(high, height);
            }
        }

        return low > WaterLine && high - low <= MaxWalkableSlope;
    }

    private static void BlockFootprint(bool[] walkable, int size, PlacedGroup group, ScenarioObject item)
    {
        int centerColumn = (int)MathF.Floor(item.X);
        int centerRow = (int)MathF.Floor(item.Y);
        CemModel model = group.Model.Model;
        if (!item.IsUnit || model.Frames.Count == 0)
        {
            Block(walkable, size, centerColumn, centerRow);
            return;
        }

        // Buildings block the cells whose centre lies inside the model's outline, turned to its facing.
        System.Numerics.Vector3 min = model.Frames[0].BoundsMin * group.Scale;
        System.Numerics.Vector3 max = model.Frames[0].BoundsMax * group.Scale;
        const float Margin = 0.15f;
        float reach = MathF.Max(MathF.Max(MathF.Abs(min.X), MathF.Abs(max.X)), MathF.Max(MathF.Abs(min.Y), MathF.Abs(max.Y)));
        int radius = Math.Min(12, (int)MathF.Ceiling(reach * 1.5f));
        float cos = MathF.Cos(item.Angle);
        float sin = MathF.Sin(item.Angle);
        bool any = false;
        for (int row = centerRow - radius; row <= centerRow + radius; row++)
        {
            for (int column = centerColumn - radius; column <= centerColumn + radius; column++)
            {
                float dx = column + 0.5f - item.X;
                float dy = row + 0.5f - item.Y;
                float localX = (dx * cos) + (dy * sin);
                float localY = (-dx * sin) + (dy * cos);
                if (localX > min.X + Margin && localX < max.X - Margin && localY > min.Y + Margin && localY < max.Y - Margin)
                {
                    Block(walkable, size, column, row);
                    any = true;
                }
            }
        }

        if (!any)
        {
            Block(walkable, size, centerColumn, centerRow);
        }
    }

    private static void Block(bool[] walkable, int size, int column, int row)
    {
        if ((uint)column < (uint)size && (uint)row < (uint)size)
        {
            walkable[(row * size) + column] = false;
        }
    }

    private void BuildPlayNodes()
    {
        var ring = new TorusMesh { InnerRadius = 0.36f, OuterRadius = 0.44f, Rings = 24, RingSegments = 6 };
        var ringMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.3f, 1f, 0.35f),
            NoDepthTest = true,
        };
        ring.SurfaceSetMaterial(0, ringMaterial);
        _selectionRings = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = ring,
            InstanceCount = Math.Max(1, _playUnits.Count),
            VisibleInstanceCount = 0,
        };
        _selectionNode = new MultiMeshInstance3D
        {
            Multimesh = _selectionRings,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_selectionNode);

        var marker = new TorusMesh { InnerRadius = 0.2f, OuterRadius = 0.32f, Rings = 20, RingSegments = 6 };
        var markerMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1f, 0.9f, 0.2f),
            NoDepthTest = true,
        };
        marker.SurfaceSetMaterial(0, markerMaterial);
        _orderMarker = new MeshInstance3D
        {
            Mesh = marker,
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _viewport.AddChild(_orderMarker);

        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.3f, 1f, 0.35f, 0.12f),
            BorderColor = new Color(0.3f, 1f, 0.35f),
        };
        style.SetBorderWidthAll(1);
        _dragBox = new Panel { Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        _dragBox.AddThemeStyleboxOverride("panel", style);
        _container.AddChild(_dragBox);
    }

    private void DrawUnits(float blend)
    {
        if (_world is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            bool moving = _world.IsMoving(id) || unit.Previous != unit.Current;
            if (!moving && !unit.WasMoving)
            {
                continue;
            }

            unit.WasMoving = moving;
            Vector2 position = unit.Previous.Lerp(unit.Current, blend);
            Vector2 step = unit.Current - unit.Previous;
            if (step.LengthSquared() > 1e-8f)
            {
                // Unit models face along their own -Y axis.
                float wanted = MathF.Atan2(step.X, -step.Y);
                unit.Yaw = Mathf.LerpAngle(unit.Yaw, wanted, 0.25f);
            }

            SetUnitTransform(unit, position.X, position.Y, GroundHeight(position.X, position.Y), unit.Yaw);
        }
    }

    private void SetUnitTransform(PlayUnit unit, float column, float row, float height, float yaw)
    {
        float scale = unit.Group.Scale;
        Basis basis = new Basis(Vector3.Up, yaw).Scaled(new Vector3(scale, scale, scale));
        var placement = new Transform3D(basis, ToWorld(column, row, height));
        foreach ((MultiMesh instances, Transform3D local) in unit.Group.Parts)
        {
            instances.SetInstanceTransform(unit.Index, placement * local);
        }
    }

    private void DrawSelection()
    {
        if (_selectionRings is null)
        {
            return;
        }

        float blend = (float)(_tickAccumulator / TickSeconds);
        for (int i = 0; i < _selected.Count; i++)
        {
            PlayUnit unit = _playUnits[_selected[i]];
            Vector2 position = unit.Previous.Lerp(unit.Current, blend);
            Vector3 world = ToWorld(position.X, position.Y, GroundHeight(position.X, position.Y) + 0.06f);
            _selectionRings.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(new Vector3(1f, 0.2f, 1f)), world));
        }

        _selectionRings.VisibleInstanceCount = _selected.Count;
    }

    /// <summary>Terrain height at a point between grid points, never below the water level.</summary>
    private float GroundHeight(float column, float row)
    {
        if (_terrain is null)
        {
            return 0f;
        }

        int c = (int)MathF.Floor(column);
        int r = (int)MathF.Floor(row);
        float fc = column - c;
        float fr = row - r;
        float h00 = PointHeight(c, r);
        float h10 = PointHeight(c + 1, r);
        float h01 = PointHeight(c, r + 1);
        float h11 = PointHeight(c + 1, r + 1);
        float height = Mathf.Lerp(Mathf.Lerp(h00, h10, fc), Mathf.Lerp(h01, h11, fc), fr);
        return Math.Max(height, 0f);
    }

    private float PointHeight(int column, int row) =>
        _terrain is not null && _terrain.HasPoint(column, row) ? _terrain.GetHeight(column, row) : 0f;

    private static Vector2 ToVector(FixVector2 value) => new(value.X.ToFloat(), value.Y.ToFloat());

    private void PanWithKeys(float delta)
    {
        if (GetViewport().GuiGetFocusOwner() is LineEdit)
        {
            return;
        }

        var direction = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up))
        {
            direction.Y += 1f;
        }

        if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down))
        {
            direction.Y -= 1f;
        }

        if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right))
        {
            direction.X += 1f;
        }

        if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left))
        {
            direction.X -= 1f;
        }

        if (direction == Vector2.Zero)
        {
            return;
        }

        Basis basis = _camera.GlobalTransform.Basis;
        Vector3 right = new Vector3(basis.X.X, 0f, basis.X.Z).Normalized();
        Vector3 forward = new Vector3(-basis.Z.X, 0f, -basis.Z.Z).Normalized();
        _target += ((right * direction.X) + (forward * direction.Y)) * _distance * 0.6f * delta;
        UpdateCamera();
    }

    private void OnPlayInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventMouseMotion motion)
        {
            if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
            {
                _yaw -= motion.Relative.X * 0.01f;
                _pitch += motion.Relative.Y * 0.01f;
                UpdateCamera();
            }
            else if (_dragging && _dragBox is not null)
            {
                Rect2 box = new Rect2(_dragStart, motion.Position - _dragStart).Abs();
                _dragBox.Position = box.Position;
                _dragBox.Size = box.Size;
                _dragBox.Visible = box.Size.X > 4f || box.Size.Y > 4f;
            }

            return;
        }

        if (inputEvent is not InputEventMouseButton button)
        {
            return;
        }

        if (button.ButtonIndex == MouseButton.WheelUp && button.Pressed)
        {
            _distance *= 0.88f;
            UpdateCamera();
        }
        else if (button.ButtonIndex == MouseButton.WheelDown && button.Pressed)
        {
            _distance *= 1.14f;
            UpdateCamera();
        }
        else if (button.ButtonIndex == MouseButton.Left && button.Pressed)
        {
            _dragging = true;
            _dragStart = button.Position;
        }
        else if (button.ButtonIndex == MouseButton.Left && _dragging)
        {
            _dragging = false;
            if (_dragBox is not null)
            {
                _dragBox.Visible = false;
            }

            SelectUnits(new Rect2(_dragStart, button.Position - _dragStart).Abs(), button.ShiftPressed);
        }
        else if (button.ButtonIndex == MouseButton.Right && button.Pressed && TryPickGround(button.Position, out Vector2 tile))
        {
            OrderMove(tile);
        }
    }

    private void SelectUnits(Rect2 box, bool addToSelection)
    {
        if (!addToSelection)
        {
            _selected.Clear();
        }

        bool click = box.Size.X <= 4f && box.Size.Y <= 4f;
        int nearest = -1;
        float nearestDistance = ClickRadiusPixels;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            Vector2 tile = _playUnits[id].Current;
            Vector3 world = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + 0.4f);
            if (_camera.IsPositionBehind(world))
            {
                continue;
            }

            Vector2 screen = _camera.UnprojectPosition(world);
            if (click)
            {
                float distance = screen.DistanceTo(box.Position);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = id;
                }
            }
            else if (box.HasPoint(screen) && !_selected.Contains(id))
            {
                _selected.Add(id);
            }
        }

        if (click && nearest >= 0 && !_selected.Contains(nearest))
        {
            _selected.Add(nearest);
        }
    }

    /// <summary>Hands the simulation one move command per owning player; it runs on the next tick.</summary>
    private void OrderMove(Vector2 tile)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        var byOwner = new SortedDictionary<int, List<int>>();
        foreach (int id in _selected)
        {
            int owner = _world.GetOwner(id);
            if (!byOwner.TryGetValue(owner, out List<int>? units))
            {
                units = new List<int>();
                byOwner[owner] = units;
            }

            units.Add(id);
        }

        var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        foreach ((int owner, List<int> units) in byOwner)
        {
            _world.Enqueue(new PlayerCommand(_world.Tick + 1, owner, CommandType.Move, units, target));
        }

        if (_orderMarker is not null)
        {
            _orderMarker.Position = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + 0.08f);
            _orderMarker.Scale = new Vector3(1f, 0.2f, 1f);
            _orderMarker.Visible = true;
            _orderMarkerTime = 0.8;
        }
    }

    /// <summary>Finds the tile under a point of the view by walking along the camera ray.</summary>
    private bool TryPickGround(Vector2 screenPoint, out Vector2 tile)
    {
        tile = Vector2.Zero;
        if (_terrain is null)
        {
            return false;
        }

        Vector3 origin = _camera.ProjectRayOrigin(screenPoint);
        Vector3 direction = _camera.ProjectRayNormal(screenPoint);
        const float Step = 0.5f;
        float previous = 0f;
        for (float travelled = 0f; travelled < 6000f; travelled += Step)
        {
            Vector3 point = origin + (direction * travelled);
            if (point.Y <= GroundHeight(point.X, -point.Z))
            {
                // Narrow the hit down between the last point above ground and this one.
                float low = previous;
                float high = travelled;
                for (int i = 0; i < 12; i++)
                {
                    float middle = (low + high) * 0.5f;
                    Vector3 probe = origin + (direction * middle);
                    if (probe.Y <= GroundHeight(probe.X, -probe.Z))
                    {
                        high = middle;
                    }
                    else
                    {
                        low = middle;
                    }
                }

                Vector3 hit = origin + (direction * high);
                int column = (int)MathF.Floor(hit.X);
                int row = (int)MathF.Floor(-hit.Z);
                if (!_terrain.HasPoint(column, row))
                {
                    return false;
                }

                tile = new Vector2(hit.X, -hit.Z);
                return true;
            }

            previous = travelled;
        }

        return false;
    }
}
