using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// Guns that must be aimed: a tank's turret, or a field gun's barrel, turns toward its target at
/// a steady rate, and the gun fires only once it points at the target. The aim is a direction
/// kept as a unit vector and turned by a fixed small angle each tick, so every computer gets the
/// same answer without trigonometry at run time.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, AimingGun> _aimingTypes = new();
    private readonly SortedDictionary<int, AimingGun> _aimingTypesAction = new();
    private readonly SortedDictionary<int, (Fix64 X, Fix64 Y)> _aim = new();
    private readonly SortedSet<int> _broadsideTypes = new();

    /// <summary>How a type's gun turns: the cosine and sine of its turn in one tick, and of the widest miss it still fires at.</summary>
    private readonly record struct AimingGun(Fix64 StepCos, Fix64 StepSin, Fix64 FireCos);

    /// <summary>
    /// Makes a unit type aim before it fires: its gun turns at <paramref name="radiansPerSecond"/>
    /// and fires when it points within <paramref name="toleranceRadians"/> of the target.
    /// </summary>
    public void DefineAimingGun(int typeId, float radiansPerSecond, float toleranceRadians)
    {
        // Action games turn guns and hulls ActionTurnFactor times faster (0x71216d, 0x7130e2).
        Fix64 fireCos = Fix64.FromFloatData(MathF.Cos(Math.Clamp(toleranceRadians, 0.01f, 1.5f)));
        float step = Math.Clamp(radiansPerSecond / TicksPerSecond, 0.001f, 1f);
        _aimingTypes[typeId] = new AimingGun(Fix64.FromFloatData(MathF.Cos(step)), Fix64.FromFloatData(MathF.Sin(step)), fireCos);
        float actionStep = Math.Clamp(radiansPerSecond * ActionTurnFactor / TicksPerSecond, 0.001f, 1f);
        _aimingTypesAction[typeId] = new AimingGun(Fix64.FromFloatData(MathF.Cos(actionStep)), Fix64.FromFloatData(MathF.Sin(actionStep)), fireCos);
    }

    private SortedDictionary<int, AimingGun> AimingTypes => Rules.Variant == GameVariant.Action ? _aimingTypesAction : _aimingTypes;

    /// <summary>
    /// Makes a sailing warship fire broadsides: it turns side-on to its target (whichever side is
    /// nearer) before its row of cannon fires. Its aim is then the way the hull points.
    /// </summary>
    public void DefineBroadside(int typeId, float radiansPerSecond, float toleranceRadians)
    {
        DefineAimingGun(typeId, radiansPerSecond, toleranceRadians);
        _broadsideTypes.Add(typeId);
    }

    /// <summary>True when a unit's type fires broadsides (turns side-on to fire).</summary>
    public bool FiresBroadside(int unitId) => unitId >= 0 && unitId < _typeId.Count && _broadsideTypes.Contains(_typeId[unitId]);

    /// <summary>True when a unit's type aims its gun before firing.</summary>
    public bool AimsGun(int unitId) => unitId >= 0 && unitId < _typeId.Count && _aimingTypes.ContainsKey(_typeId[unitId]);

    /// <summary>Where a unit's gun points (a unit vector), or its facing when it has no gun of its own to aim.</summary>
    public FixVector2 GetAim(int unitId)
    {
        if (_aim.TryGetValue(unitId, out (Fix64 X, Fix64 Y) aim))
        {
            return new FixVector2(aim.X, aim.Y);
        }

        return GetFacing(unitId);
    }

    /// <summary>
    /// Turns a unit's gun a step toward a target; true when it points at it (or the unit has no
    /// gun to aim). A new gun starts out pointing where the unit faces.
    /// </summary>
    private bool AimAt(int unit, FixVector2 toTarget)
    {
        if (!AimingTypes.TryGetValue(_typeId[unit], out AimingGun gun))
        {
            return true;
        }

        Fix64 length = toTarget.Length;
        if (length <= Fix64.Zero)
        {
            return true;
        }

        if (IsMoving(unit) && _broadsideTypes.Contains(_typeId[unit]))
        {
            // Under way the hull points where the ship sails; the broadside starts from there.
            _aim.Remove(unit);
        }

        Fix64 wantX = toTarget.X / length;
        Fix64 wantY = toTarget.Y / length;
        if (!_aim.TryGetValue(unit, out (Fix64 X, Fix64 Y) aim))
        {
            FixVector2 facing = GetFacing(unit);
            Fix64 facingLength = facing.Length;
            // Units face their own +Y until they first turn.
            aim = facingLength > Fix64.Zero ? (facing.X / facingLength, facing.Y / facingLength) : (Fix64.Zero, Fix64.One);
        }

        if (_broadsideTypes.Contains(_typeId[unit]))
        {
            // The hull turns side-on: of the two ways at right angles to the target, the nearer one.
            Fix64 leftX = -wantY;
            Fix64 leftY = wantX;
            bool left = (aim.X * leftX) + (aim.Y * leftY) >= Fix64.Zero;
            wantX = left ? leftX : -leftX;
            wantY = left ? leftY : -leftY;
        }

        Fix64 dot = (aim.X * wantX) + (aim.Y * wantY);
        if (dot >= gun.StepCos)
        {
            // Within one step: it lines up exactly.
            aim = (wantX, wantY);
        }
        else
        {
            // Turn the short way round: by the sign of the cross product.
            Fix64 cross = (aim.X * wantY) - (aim.Y * wantX);
            Fix64 sin = cross >= Fix64.Zero ? gun.StepSin : -gun.StepSin;
            Fix64 x = (aim.X * gun.StepCos) - (aim.Y * sin);
            Fix64 y = (aim.X * sin) + (aim.Y * gun.StepCos);
            Fix64 norm = new FixVector2(x, y).Length;
            aim = norm > Fix64.Zero ? (x / norm, y / norm) : (wantX, wantY);
            dot = (aim.X * wantX) + (aim.Y * wantY);
        }

        _aim[unit] = aim;
        return dot >= gun.FireCos;
    }

    private void MixAimState(Action<long> mix)
    {
        mix(_aim.Count);
        foreach ((int unit, (Fix64 x, Fix64 y)) in _aim)
        {
            mix(unit);
            mix(x.Raw);
            mix(y.Raw);
        }
    }
}
