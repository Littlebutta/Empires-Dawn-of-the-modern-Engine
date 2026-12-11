namespace OpenEDMW.Sim;

/// <summary>
/// Globe maps: the east edge of the map joins the west edge and the north edge joins the south,
/// so every distance and direction is measured the short way round. On a normal map these
/// helpers are plain subtraction.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>True on a globe map, where walking off one edge comes back in at the opposite one.</summary>
    public bool Wraps => Grid.Wraps;

    /// <summary>The shortest way along the columns from <paramref name="from"/> to <paramref name="to"/>, in tiles.</summary>
    public Fix64 DeltaX(Fix64 from, Fix64 to) => WrapDelta(to - from, Grid.Width);

    /// <summary>The shortest way along the rows from <paramref name="from"/> to <paramref name="to"/>, in tiles.</summary>
    public Fix64 DeltaY(Fix64 from, Fix64 to) => WrapDelta(to - from, Grid.Height);

    /// <summary>The shortest step from one point to another, going round the globe when that is shorter.</summary>
    public FixVector2 Offset(FixVector2 from, FixVector2 to) => new(DeltaX(from.X, to.X), DeltaY(from.Y, to.Y));

    /// <summary>The shortest step from (<paramref name="fromX"/>, <paramref name="fromY"/>) to (<paramref name="toX"/>, <paramref name="toY"/>).</summary>
    public FixVector2 Offset(Fix64 fromX, Fix64 fromY, Fix64 toX, Fix64 toY) => new(DeltaX(fromX, toX), DeltaY(fromY, toY));

    /// <summary>Distance between two points, the short way round on a globe.</summary>
    public Fix64 Distance(Fix64 fromX, Fix64 fromY, Fix64 toX, Fix64 toY) => Offset(fromX, fromY, toX, toY).Length;

    /// <summary>On a globe map, the point brought back onto the map; otherwise unchanged.</summary>
    public FixVector2 WrapPoint(FixVector2 point) => new(WrapX(point.X), WrapY(point.Y));

    /// <summary>On a globe map, a column brought into 0..width; otherwise unchanged.</summary>
    public Fix64 WrapX(Fix64 x) => Grid.Wraps ? WrapCoordinate(x, Grid.Width) : x;

    /// <summary>On a globe map, a row brought into 0..height; otherwise unchanged.</summary>
    public Fix64 WrapY(Fix64 y) => Grid.Wraps ? WrapCoordinate(y, Grid.Height) : y;

    private Fix64 WrapDelta(Fix64 delta, int side)
    {
        if (!Grid.Wraps)
        {
            return delta;
        }

        long period = Fix64.FromInt(side).Raw;
        long raw = ((delta.Raw % period) + period) % period;
        if (raw > period / 2)
        {
            raw -= period;
        }

        return Fix64.FromRaw(raw);
    }

    private static Fix64 WrapCoordinate(Fix64 value, int side)
    {
        long period = Fix64.FromInt(side).Raw;
        return Fix64.FromRaw(((value.Raw % period) + period) % period);
    }

    /// <summary>Brings a unit that stepped past an edge of a globe map back onto it.</summary>
    private void WrapUnit(int unit)
    {
        if (Grid.Wraps)
        {
            _x[unit] = WrapCoordinate(_x[unit], Grid.Width);
            _y[unit] = WrapCoordinate(_y[unit], Grid.Height);
        }
    }
}
