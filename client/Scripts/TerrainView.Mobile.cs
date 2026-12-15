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
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { _movingBuilding }, target));
            ShowMoveArrows(tile);
        }

        _movingBuilding = -1;
        return true;
    }

    /// <summary>Keeps the drawing of a building that moves where the simulation has it.</summary>
    private void DrawMobileBuilding(PlayUnit unit, int id, float blend, float delta)
    {
        if (_world is null || !_world.IsMobileBuilding(id) || unit.Index >= unit.Group.Items.Count)
        {
            return;
        }

        Vector2 at = unit.Previous.Lerp(unit.Current, blend);
        Vector2 step = ToVector(_world.GetFacing(id));
        bool packed = _world.IsPacked(id);
        if (packed && step.LengthSquared() > 1e-8f)
        {
            unit.Yaw = Mathf.LerpAngle(unit.Yaw, MathF.Atan2(-step.X, step.Y), 0.15f);
        }
        else if (!packed)
        {
            // Set up again, the building stands square to the map like every other building, as
            // in the game, whichever way its wagon was rolling.
            unit.Yaw = 0f;
        }

        // A building with a walk animation in its unit file (China's War Camp, whose wheels turn)
        // is drawn on its own while it rolls, like a unit, and goes back among the others when it settles.
        // Every packed building is drawn on its own while it rolls, so its wheels can turn.
        SceneryModel model = unit.Group.Model;
        bool animated = model.Walk.IsValid && model.Walk.LastFrame < model.Model.Frames.Count && model.Walk.FrameCount > 1;
        if (packed)
        {
            if (!unit.Rolling)
            {
                unit.Rolling = true;
                HideInstance(unit);
            }

            float rolled = unit.Current.DistanceTo(unit.Previous);
            if (rolled > 1e-4f)
            {
                unit.AnimationTime += delta;
                // Wheels (parts named "wheel") turn with the ground covered; a wheel is about 0.3 tiles across.
                unit.WheelSpin = Mathf.Wrap(unit.WheelSpin + (rolled / 0.15f * (delta / (float)TickSeconds)), -Mathf.Pi, Mathf.Pi);
                PlayMoveSound(unit, model.MoveSounds.Count > 0 ? model.MoveSounds : RollingWheelSounds, 0.6f);
            }
            else
            {
                StopMoveSound(unit);
            }

            if (animated)
            {
                ShowAnimation(unit, model.Walk, unit.AnimationTime);
            }
            else
            {
                ShowFrame(unit, 0);
            }

            PlaceUnit(unit, at.X, at.Y, Math.Max(GroundHeight(at.X, at.Y), 0f), unit.Yaw);
        }
        else if (unit.Rolling)
        {
            unit.Rolling = false;
            StopMoveSound(unit);
            FreeRollingNodes(unit);
        }

        ScenarioObject item = unit.Group.Items[unit.Index];
        if (unit.Rolling || (MathF.Abs(item.X - at.X) < 1e-4f && MathF.Abs(item.Y - at.Y) < 1e-4f && MathF.Abs(item.Angle - unit.Yaw) < 1e-4f))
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

    private static void HideInstance(PlayUnit unit)
    {
        var hidden = new Transform3D(Basis.Identity.Scaled(Vector3.Zero), new Vector3(0f, -1000f, 0f));
        foreach ((MultiMesh instances, _) in unit.Group.Parts)
        {
            if (unit.Index < instances.InstanceCount)
            {
                instances.SetInstanceTransform(unit.Index, hidden);
            }
        }
    }

    /// <summary>Frees the nodes a rolling building was drawn with.</summary>
    private static void FreeRollingNodes(PlayUnit unit)
    {
        foreach (MeshInstance3D node in unit.Nodes)
        {
            node.QueueFree();
        }

        unit.Nodes.Clear();
        unit.ShownKey = -1;
        unit.ShownFrame = -1;
        unit.ShownBlend = 0f;
        unit.ShownStepKey = -1;
        unit.AnimationTime = 0;
    }

    private string? _moveTestBuilding;
    private Vector2 _moveTestDelta;

    /// <summary>
    /// Automated check: sends the human player's first building that can move some tiles away; with
    /// a building name, the citizens first put one up and that one is sent when finished.
    /// Returns a one-line summary.
    /// </summary>
    public string RunMoveBuildingTest(float dx, float dy, string? building = null)
    {
        if (_world is null)
        {
            return "Move building test: no match is running";
        }

        if (building is { Length: > 0 })
        {
            foreach (ResourceKind kind in new[] { ResourceKind.Wood, ResourceKind.Stone, ResourceKind.Food, ResourceKind.Gold })
            {
                _world.AddToStockpile(_humanPlayer, kind, 5000);
            }

            _moveTestBuilding = building;
            _moveTestDelta = new Vector2(dx, dy);
            return $"Move building test: {RunBuildTest(_humanPlayer, building)}";
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer && _world.IsMobileBuilding(id))
            {
                return SendBuildingAway(id, dx, dy);
            }
        }

        return "Move building test: the human player has no building that can move";
    }

    private string SendBuildingAway(int id, float dx, float dy)
    {
        FixVector2 from = _world!.GetPosition(id);
        var target = new FixVector2(from.X + Fix64.FromFloatData(dx), from.Y + Fix64.FromFloatData(dy));
        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, new[] { id }, target));
        _selected.Clear();
        _selected.Add(id);
        return $"Move building test: {_playUnits[id].Group.Model.Name.Trim()} (unit {id}) from {ToVector(from)} to {ToVector(target)}";
    }

    /// <summary>One tick of the named-building move check: sends the building once it stands.</summary>
    private void StepMoveTest()
    {
        if (_world is null || _moveTestBuilding is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_world.IsUnderConstruction(id)
                && _world.IsMobileBuilding(id) && _playUnits[id].Group.Model.Name.Contains(_moveTestBuilding, StringComparison.OrdinalIgnoreCase))
            {
                _moveTestBuilding = null;
                GD.Print($"{SendBuildingAway(id, _moveTestDelta.X, _moveTestDelta.Y)} at tick {_world.Tick}");
                return;
            }
        }
    }
}
