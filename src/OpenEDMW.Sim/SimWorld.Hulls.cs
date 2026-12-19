using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// Tracked and wheeled vehicles: a tank swings its hull round to the way it must go before it
/// drives off, instead of sliding sideways or backwards along its path, and a turret with nothing
/// to shoot at comes back round to point over the front of the hull. Both turn by a fixed small
/// angle each tick (cosine and sine worked out once), so every computer gets the same answer.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Cosine of the widest angle between hull and path at which a vehicle still drives on (60
    /// degrees): it takes the 45 degree kinks of a path on the move, but never drives sideways.
    /// </summary>
    private static readonly Fix64 HullDriveCos = Fix64.FromRatio(1, 2);

    /// <summary>
    /// How many times faster units turn in an Action game: the Tournament row of dbgamevariant
    /// (+244 = 8; the original multiplies turn rates by it at 0x7130e2). Standard (Empire Builder) is 1.
    /// </summary>
    public const int ActionTurnFactor = 8;

    private readonly SortedDictionary<int, (Fix64 Cos, Fix64 Sin)> _hullTurnTypes = new();
    private readonly SortedDictionary<int, (Fix64 Cos, Fix64 Sin)> _hullTurnTypesAction = new();
    private readonly List<int> _restingGuns = new();

    /// <summary>
    /// Makes a vehicle type turn its hull toward its path, at <paramref name="radiansPerSecond"/>,
    /// before it drives (tanks, armoured cars, towed guns).
    /// </summary>
    public void DefineTurnsInPlace(int typeId, float radiansPerSecond)
    {
        float step = Math.Clamp(radiansPerSecond / TicksPerSecond, 0.001f, 1f);
        _hullTurnTypes[typeId] = (Fix64.FromFloatData(MathF.Cos(step)), Fix64.FromFloatData(MathF.Sin(step)));
        float actionStep = Math.Clamp(radiansPerSecond * ActionTurnFactor / TicksPerSecond, 0.001f, 1f);
        _hullTurnTypesAction[typeId] = (Fix64.FromFloatData(MathF.Cos(actionStep)), Fix64.FromFloatData(MathF.Sin(actionStep)));
    }

    /// <summary>True when a unit's type turns on the spot before driving off.</summary>
    public bool TurnsInPlace(int unitId) => unitId >= 0 && unitId < _typeId.Count && _hullTurnTypes.ContainsKey(_typeId[unitId]);

    /// <summary>
    /// For a vehicle whose hull points well away from where it must go: turns the hull one step
    /// toward it and returns true, so it holds its place this tick. False lets it drive.
    /// </summary>
    private bool TurnHullFirst(int unit, FixVector2 toward)
    {
        if (!(Rules.Variant == GameVariant.Action ? _hullTurnTypesAction : _hullTurnTypes).TryGetValue(_typeId[unit], out (Fix64 Cos, Fix64 Sin) turn) || IsShip(unit))
        {
            return false;
        }

        Fix64 length = toward.Length;
        if (length <= Fix64.Zero)
        {
            return false;
        }

        Fix64 wantX = toward.X / length;
        Fix64 wantY = toward.Y / length;
        FixVector2 facing = GetFacing(unit);
        Fix64 facingLength = facing.Length;
        (Fix64 x, Fix64 y) hull = facingLength > Fix64.Zero ? (facing.X / facingLength, facing.Y / facingLength) : (Fix64.Zero, Fix64.One);
        Fix64 dot = (hull.x * wantX) + (hull.y * wantY);
        if (dot >= HullDriveCos)
        {
            return false;
        }

        (Fix64 x, Fix64 y) turned = TurnStep(hull, (wantX, wantY), turn.Cos, turn.Sin);
        _facingX[unit] = turned.x;
        _facingY[unit] = turned.y;
        // It stands while it turns, so it picks up pace again from a standstill.
        _pacePermille.Remove(unit);
        return true;
    }

    /// <summary>Turns a unit vector one step toward another, the short way round; lines up exactly when within a step.</summary>
    private static (Fix64 X, Fix64 Y) TurnStep((Fix64 X, Fix64 Y) from, (Fix64 X, Fix64 Y) to, Fix64 stepCos, Fix64 stepSin)
    {
        Fix64 dot = (from.X * to.X) + (from.Y * to.Y);
        if (dot >= stepCos)
        {
            return to;
        }

        Fix64 cross = (from.X * to.Y) - (from.Y * to.X);
        Fix64 sin = cross >= Fix64.Zero ? stepSin : -stepSin;
        Fix64 x = (from.X * stepCos) - (from.Y * sin);
        Fix64 y = (from.X * sin) + (from.Y * stepCos);
        Fix64 norm = new FixVector2(x, y).Length;
        return norm > Fix64.Zero ? (x / norm, y / norm) : to;
    }

    /// <summary>
    /// Guns with nothing to shoot at swing back over the front of the hull; once there they
    /// follow the hull again (the unit's aim is then simply its facing).
    /// </summary>
    private void StepGunRest()
    {
        if (_aim.Count == 0)
        {
            return;
        }

        _restingGuns.Clear();
        foreach (int unit in _aim.Keys)
        {
            _restingGuns.Add(unit);
        }

        foreach (int unit in _restingGuns)
        {
            if (!IsAlive(unit))
            {
                _aim.Remove(unit);
                continue;
            }

            if (_target[unit] >= 0 || _broadsideTypes.Contains(_typeId[unit]) || !AimingTypes.TryGetValue(_typeId[unit], out AimingGun gun))
            {
                continue;
            }

            FixVector2 facing = GetFacing(unit);
            Fix64 length = facing.Length;
            if (length <= Fix64.Zero)
            {
                _aim.Remove(unit);
                continue;
            }

            (Fix64 X, Fix64 Y) ahead = (facing.X / length, facing.Y / length);
            (Fix64 X, Fix64 Y) aim = _aim[unit];
            (Fix64 X, Fix64 Y) turned = TurnStep(aim, ahead, gun.StepCos, gun.StepSin);
            if (turned == ahead)
            {
                _aim.Remove(unit);
            }
            else
            {
                _aim[unit] = turned;
            }
        }
    }
}
