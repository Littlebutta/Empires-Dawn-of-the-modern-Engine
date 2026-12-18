using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// How long a thrown or fired shot is in the air, as the original program works it out.
/// </summary>
/// <remarks>
/// Proven from Empires_DMW.exe:
/// <list type="bullet">
/// <item>0x729afe gives a shot its launch speed. A shot of object kind 11 (bombs) flies at its own
/// table speed (+148). Every other shot is thrown as if at 45 degrees (0x7ed824 = pi/4) to the
/// shooter's full reach: v = sqrt(g x reach), where g is the shot's table field +152 (EEUnitClass
/// +0x104) and the reach is the shooter's range (0x6b6e53: class range x factor + bonus).</item>
/// <item>0x72993d then solves the angle that lands the shot on its target with that speed, taking
/// the difference in height into account, and keeps the lower of the two angles (the higher one
/// only for classes flagged for it). With no solution it uses 45 degrees.</item>
/// <item>0x6e0aa2 launches the shot with a forward speed of v x cos(angle) (0x6bbe80).</item>
/// </list>
/// So the time in the air is the distance over v x cos(angle).
/// </remarks>
public sealed partial class SimWorld
{
    private readonly Dictionary<int, Fix64> _arcGravity = new();
    private readonly Dictionary<int, (Fix64 Top, Fix64 Acceleration)> _rocketShots = new();

    /// <summary>
    /// Marks a unit type's shot as a rocket (object kind 12: missiles, Katyusha rockets,
    /// Panzerfausts, tracers): it leaves at rest and speeds up by the shot's table acceleration
    /// (+152, x16 in Action games) to its table speed (+148) in tiles a second. Proven from
    /// Empires_DMW.exe: EEPMMissile slot 7 (0x5c022c) flies such shots by 0x5c0779, which moves the
    /// speed toward the top speed 0x6b6b80 by accel x dt each step; every unit starts at speed 0
    /// (0x6b754a). The program also slows a rocket in sharp turns while it homes in; a shot
    /// launched at its target barely turns, so that is left out.
    /// </summary>
    public void DefineRocketShot(int typeId, Fix64 topSpeed, Fix64 acceleration)
    {
        if (topSpeed > Fix64.Zero && acceleration > Fix64.Zero)
        {
            _rocketShots[typeId] = (topSpeed, acceleration);
        }
        else
        {
            _rocketShots.Remove(typeId);
        }
    }

    /// <summary>
    /// Marks a unit type's shot as one that is thrown in an arc (object kind 9), with the shot's
    /// table field +152 as its pull downward in tiles a second squared.
    /// </summary>
    public void DefineArcingShot(int typeId, Fix64 gravity)
    {
        if (gravity > Fix64.Zero)
        {
            _arcGravity[typeId] = gravity;
        }
        else
        {
            _arcGravity.Remove(typeId);
        }
    }

    /// <summary>Whether a unit type's shot flies in an arc whose time depends on the distance.</summary>
    public bool HasArcingShot(int typeId) => _arcGravity.ContainsKey(typeId);

    /// <summary>Ticks a unit's shot spends in the air over <paramref name="gap"/> tiles, between two places.</summary>
    private int ShotFlightTicks(int unit, Fix64 gap, FixVector2 from, FixVector2 to)
    {
        gap = Fix64.Max(Fix64.Zero, gap);
        if (_rocketShots.TryGetValue(_typeId[unit], out (Fix64 Top, Fix64 Acceleration) rocket))
        {
            return RocketFlightTicks(gap, rocket.Top, rocket.Acceleration * Fix64.FromInt(Rules.Variant == GameVariant.Action ? ActionAccelerationFactor : 1));
        }

        if (!_arcGravity.TryGetValue(_typeId[unit], out Fix64 gravity))
        {
            return Math.Max(1, (gap / _projectileSpeed[unit]).FloorToInt() + 1);
        }

        Fix64 speedSquared = gravity * RangeOf(unit);
        if (speedSquared <= Fix64.Zero || gap <= Fix64.Zero)
        {
            return 1;
        }

        Fix64 rise = GroundHeightAt(to) - GroundHeightAt(from);
        Fix64 two = Fix64.FromInt(2);

        // a t^2 + gap t + (a - rise) = 0 for t = tan(angle), with a = -gap^2 g / (2 v^2).
        Fix64 a = -(gap * gap * gravity) / (two * speedSquared);
        Fix64 disc = (gap * gap) - (Fix64.FromInt(4) * a * (a - rise));
        Fix64 tan = disc < Fix64.Zero || a == Fix64.Zero ? Fix64.One : (Fix64.Sqrt(disc) - gap) / (two * a);
        Fix64 seconds = gap * Fix64.Sqrt(Fix64.One + (tan * tan)) / Fix64.Sqrt(speedSquared);
        return Math.Max(1, (seconds * Fix64.FromInt(TicksPerSecond)).FloorToInt() + 1);
    }

    /// <summary>Ticks a rocket that starts at rest takes to cover a distance, speeding up to its top speed.</summary>
    private static int RocketFlightTicks(Fix64 gap, Fix64 top, Fix64 acceleration)
    {
        Fix64 two = Fix64.FromInt(2);
        Fix64 speedUpDistance = top * top / (two * acceleration);
        Fix64 seconds = gap <= speedUpDistance
            ? Fix64.Sqrt(two * gap / acceleration)
            : (top / acceleration) + ((gap - speedUpDistance) / top);
        return Math.Max(1, (seconds * Fix64.FromInt(TicksPerSecond)).FloorToInt() + 1);
    }
}
