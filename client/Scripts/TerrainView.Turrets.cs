using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>What a part of a model does on its own while the unit is drawn.</summary>
public enum MovingPart
{
    /// <summary>Moves with the body.</summary>
    Fixed,

    /// <summary>A turret ("turret_01" in the tank models): turns toward what the unit shoots at.</summary>
    Turret,

    /// <summary>A road wheel ("wheel"): rolls as the unit drives.</summary>
    Wheel,
}

/// <summary>
/// Tanks and other turreted models: the game's models carry the turret and the road wheels as
/// child models of their own, each pivoting on its own origin. The hull of a tank that stands
/// and fights stays put while the turret swings onto the target, and the wheels roll as it drives.
/// </summary>
public partial class TerrainView
{
    /// <summary>How fast a turret swings, in radians per second (my choice: a half turn in under 1.3 s).</summary>
    private const float TurretTurnRate = 2.5f;

    private static MovingPart PartKindOf(string name)
    {
        if (name.StartsWith("turret", StringComparison.OrdinalIgnoreCase))
        {
            return MovingPart.Turret;
        }

        return name.Equals("wheel", StringComparison.OrdinalIgnoreCase) || name.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)
            ? MovingPart.Wheel
            : MovingPart.Fixed;
    }

    /// <summary>Swings the turret toward where it should point: the target while fighting, straight ahead on the move.</summary>
    private void TurnTurret(PlayUnit unit, int id, bool moving, float delta)
    {
        if (!unit.Group.HasTurret || _world is null)
        {
            return;
        }

        if (moving || _world.GetTarget(id) < 0)
        {
            unit.TurretWanted = moving ? 0f : unit.TurretWanted;
        }

        float gap = Mathf.Wrap(unit.TurretWanted - unit.TurretYaw, -Mathf.Pi, Mathf.Pi);
        float most = TurretTurnRate * delta;
        unit.TurretYaw = Mathf.Wrap(unit.TurretYaw + Math.Clamp(gap, -most, most), -Mathf.Pi, Mathf.Pi);
    }

    /// <summary>How quickly a drawn vehicle catches up with its simulated place, per second.</summary>
    private const float VehicleFollowRate = 10f;

    /// <summary>How fast a vehicle's hull turns, in radians per second.</summary>
    private const float VehicleTurnRate = 3f;

    /// <summary>Tanks, guns and other wheeled or turreted units.</summary>
    private static bool IsHeavyVehicle(PlacedGroup group) =>
        group.HasTurret || (group.PartKinds is { } kinds && Array.IndexOf(kinds, MovingPart.Wheel) >= 0);
}
