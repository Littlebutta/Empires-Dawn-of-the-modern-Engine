using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// The original's height bonus (0x7020f5, applied at 0x7011e3 and in blasts): a ground soldier or
/// citizen that stands well above its target hits harder, one well below hits softer.
/// <list type="bullet">
/// <item>Attacker: object kind 5 (ground units) or 6 (citizens), dbobjects +292. For a shot, the
/// kind of the unit that fired it, and the height it fired from (the shot keeps the shooter's
/// height, 0x706787).</item>
/// <item>Target: object kinds 2, 5, 6, 13, 15, 16, 19, 23, 24, 25, 29 and 30 (land objects; 0x7091ae
/// sets their flag 12).</item>
/// <item>Higher by 2.0 x 0.408 or more (dbworld rows 53 and the height step): x1.25 (row 55) plus
/// the owner's bonus, which starts at 0 (0x5cd801; what raises it is not traced, so it stays 0).
/// Lower by 1.0 x 0.408 or more (row 54): x0.8 (row 56).</item>
/// <item>The factor works on the damage after armour and moves it by at least one point.</item>
/// </list>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How much higher an attacker must stand for its bonus: dbworld row 53 (2.0) x the height step 0.408.</summary>
    public static readonly Fix64 HigherGroundRise = Fix64.FromRatio(816, 1000);

    /// <summary>How much lower an attacker must stand for its penalty: dbworld row 54 (1.0) x the height step 0.408.</summary>
    public static readonly Fix64 LowerGroundDrop = Fix64.FromRatio(408, 1000);

    /// <summary>Damage from higher ground, in thousandths: dbworld row 55 (1.25).</summary>
    public const int HigherGroundPermille = 1250;

    /// <summary>Damage from lower ground, in thousandths: dbworld row 56 (0.8).</summary>
    public const int LowerGroundPermille = 800;

    private const byte HeightAttacker = 1;
    private const byte HeightTarget = 2;

    private readonly SortedDictionary<int, byte> _heightKinds = new();
    private Fix64[]? _groundHeights;
    private int _heightSide;
    private FixVector2? _strikeFrom;

    /// <summary>
    /// The ground's height at every grid point, <paramref name="side"/> points a row, in tiles; the
    /// height bonus reads it. Without it every unit stands at the same height.
    /// </summary>
    public void SetGroundHeights(int side, Fix64[] heights)
    {
        if (side < 2 || heights.Length < side * side)
        {
            throw new ArgumentException("One height for every grid point is needed.", nameof(heights));
        }

        _heightSide = side;
        _groundHeights = heights;
    }

    /// <summary>
    /// Gives a type its part in the height bonus from its object kind (dbobjects +292): kinds 5
    /// and 6 earn it as attackers; land objects take it as targets.
    /// </summary>
    public void DefineObjectKind(int typeId, int objectKind)
    {
        byte flags = 0;
        if (objectKind is 5 or 6)
        {
            flags |= HeightAttacker;
        }

        if (objectKind is 2 or 5 or 6 or 13 or 15 or 16 or 19 or 23 or 24 or 25 or 29 or 30)
        {
            flags |= HeightTarget;
        }

        if (flags == 0)
        {
            _heightKinds.Remove(typeId);
        }
        else
        {
            _heightKinds[typeId] = flags;
        }
    }

    /// <summary>The ground's height under a place, between the four grid points around it.</summary>
    public Fix64 GroundHeightAt(FixVector2 at)
    {
        if (_groundHeights is null)
        {
            return Fix64.Zero;
        }

        int cells = _heightSide - 1;
        Fix64 x = Grid.Wraps ? WrapX(at.X) : Fix64.Max(Fix64.Zero, Fix64.Min(Fix64.FromInt(cells), at.X));
        Fix64 y = Grid.Wraps ? WrapY(at.Y) : Fix64.Max(Fix64.Zero, Fix64.Min(Fix64.FromInt(cells), at.Y));
        int column = Math.Clamp(x.FloorToInt(), 0, cells - 1);
        int row = Math.Clamp(y.FloorToInt(), 0, cells - 1);
        Fix64 fx = x - Fix64.FromInt(column);
        Fix64 fy = y - Fix64.FromInt(row);
        Fix64 a = _groundHeights[(row * _heightSide) + column];
        Fix64 b = _groundHeights[(row * _heightSide) + column + 1];
        Fix64 c = _groundHeights[((row + 1) * _heightSide) + column];
        Fix64 d = _groundHeights[((row + 1) * _heightSide) + column + 1];
        Fix64 top = a + ((b - a) * fx);
        Fix64 bottom = c + ((d - c) * fx);
        return top + ((bottom - top) * fy);
    }

    /// <summary>
    /// The height factor, in thousandths, for a blow from <paramref name="attacker"/> standing at
    /// <paramref name="from"/> on <paramref name="target"/>: 1000 when the bonus does not apply.
    /// </summary>
    private int HeightPermille(int attacker, FixVector2 from, int target)
    {
        if (_groundHeights is null
            || attacker < 0 || attacker >= _typeId.Count || target < 0 || target >= _typeId.Count
            || !_heightKinds.TryGetValue(_typeId[attacker], out byte attackerKind) || (attackerKind & HeightAttacker) == 0
            || !_heightKinds.TryGetValue(_typeId[target], out byte targetKind) || (targetKind & HeightTarget) == 0)
        {
            return 1000;
        }

        Fix64 rise = GroundHeightAt(from) - GroundHeightAt(new FixVector2(_x[target], _y[target]));
        if (rise >= HigherGroundRise)
        {
            return HigherGroundPermille;
        }

        return rise <= -LowerGroundDrop ? LowerGroundPermille : 1000;
    }

    /// <summary>Where the blow being dealt comes from: the shot's start, or else where the hitter stands.</summary>
    private FixVector2 StrikeOrigin() =>
        _strikeFrom ?? (_hitter >= 0 && _hitter < _x.Count ? new FixVector2(_x[_hitter], _y[_hitter]) : default);
}
