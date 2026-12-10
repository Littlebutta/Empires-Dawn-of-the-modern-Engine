using System;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Buildings that move: the game's table gives China's town centre and War Camp a speed. The
/// "Move" button (the game's "ACTION - Move (TC)" picture) picks one up; the next left click on
/// the ground sends it there, a right click gives up.
/// </summary>
public partial class TerrainView
{
    private const string MoveActionName = "ACTION - Move (TC)";
    private const int MoveButtonSlot = 42;
    private int _movingBuilding = -1;

    /// <summary>True when a building model has a speed of its own in the game's table.</summary>
    private static bool IsMobileBuildingModel(SceneryModel model) =>
        model.FamilyId == BuildingFamily && model.Speed > 0.01f && float.IsFinite(model.Speed);

    /// <summary>Tells the simulation that a building type can move, with its footprint.</summary>
    private void DefineMobileBuildingType(SimWorld world, int typeId, SceneryModel model)
    {
        if (!IsMobileBuildingModel(model))
        {
            return;
        }

        (int halfWidth, int halfDepth) = Footprint(model);
        world.DefineMobileBuilding(typeId, Fix64.FromFloatData(model.Speed * SpeedScale), halfWidth, halfDepth);
    }

    private static (int HalfWidth, int HalfDepth) Footprint(SceneryModel model)
    {
        if (model.Model.Frames.Count == 0)
        {
            return (1, 1);
        }

        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        System.Numerics.Vector3 min = model.Model.Frames[0].BoundsMin * scale;
        System.Numerics.Vector3 max = model.Model.Frames[0].BoundsMax * scale;
        return (Math.Clamp((int)MathF.Round(((max.X - min.X) / 2f) - 0.5f), 0, 8), Math.Clamp((int)MathF.Round(((max.Y - min.Y) / 2f) - 0.5f), 0, 8));
    }

    /// <summary>The selected building of the human player that can be moved, or -1.</summary>
    private int SelectedMobileBuilding() =>
        _world is not null && _selected.Count == 1 && _world.GetOwner(_selected[0]) == _humanPlayer && _world.IsMobileBuilding(_selected[0])
            ? _selected[0]
            : -1;

    /// <summary>A left click while a building waits to be moved: sends it there. True when the click was used.</summary>
    private bool MoveBuildingTo(Vector2 screenPoint)
    {
        if (_movingBuilding < 0 || _world is null)
        {
            return false;
        }

        if (_world.IsMobileBuilding(_movingBuilding) && TryPickGround(screenPoint, out Vector2 tile))
        {
            var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
            _world.Enqueue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { _movingBuilding }, target));
            ShowMoveArrows(tile);
        }

        _movingBuilding = -1;
        return true;
    }

    /// <summary>Keeps the drawing of a building that moves where the simulation has it.</summary>
    private void DrawMobileBuilding(PlayUnit unit, int id, float blend)
    {
        if (_world is null || !_world.IsMobileBuilding(id) || unit.Index >= unit.Group.Items.Count)
        {
            return;
        }

        Vector2 at = unit.Previous.Lerp(unit.Current, blend);
        Vector2 step = ToVector(_world.GetFacing(id));
        if (_world.IsPacked(id) && step.LengthSquared() > 1e-8f)
        {
            unit.Yaw = Mathf.LerpAngle(unit.Yaw, MathF.Atan2(-step.X, step.Y), 0.15f);
        }

        ScenarioObject item = unit.Group.Items[unit.Index];
        if (MathF.Abs(item.X - at.X) < 1e-4f && MathF.Abs(item.Y - at.Y) < 1e-4f && MathF.Abs(item.Angle - unit.Yaw) < 1e-4f)
        {
            return;
        }

        item = item with { X = at.X, Y = at.Y, Z = GroundHeight(at.X, at.Y), Angle = unit.Yaw };
        unit.Group.Items[unit.Index] = item;
        Transform3D placement = Placement(unit.Group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
        foreach ((MultiMesh instances, Transform3D local) in unit.Group.Parts)
        {
            if (unit.Index < instances.InstanceCount)
            {
                instances.SetInstanceTransform(unit.Index, placement * local);
            }
        }
    }

    /// <summary>Automated check: sends the human player's first building that can move some tiles away. Returns a one-line summary.</summary>
    public string RunMoveBuildingTest(float dx, float dy)
    {
        if (_world is null)
        {
            return "Move building test: no match is running";
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer && _world.IsMobileBuilding(id))
            {
                FixVector2 from = _world.GetPosition(id);
                var target = new FixVector2(from.X + Fix64.FromFloatData(dx), from.Y + Fix64.FromFloatData(dy));
                _world.Enqueue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { id }, target));
                _selected.Clear();
                _selected.Add(id);
                return $"Move building test: {_playUnits[id].Group.Model.Name.Trim()} (unit {id}) from {ToVector(from)} to {ToVector(target)}";
            }
        }

        return "Move building test: the human player has no building that can move";
    }
}
