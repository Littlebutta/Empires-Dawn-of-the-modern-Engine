namespace OpenEDMW.Sim;

/// <summary>
/// A signed fixed-point number with 32 integer bits and 32 fraction bits. All simulation maths
/// uses it so that every computer produces exactly the same results.
/// </summary>
public readonly struct Fix64 : IEquatable<Fix64>, IComparable<Fix64>
{
    private const int FractionBits = 32;

    /// <summary>The number 0.</summary>
    public static readonly Fix64 Zero = new(0);

    /// <summary>The number 1.</summary>
    public static readonly Fix64 One = new(1L << FractionBits);

    /// <summary>The number 0.5.</summary>
    public static readonly Fix64 Half = new(1L << (FractionBits - 1));

    private Fix64(long raw) => Raw = raw;

    /// <summary>The underlying bits; this is what state checksums hash.</summary>
    public long Raw { get; }

    /// <summary>Wraps raw bits.</summary>
    public static Fix64 FromRaw(long raw) => new(raw);

    /// <summary>Converts a whole number.</summary>
    public static Fix64 FromInt(int value) => new((long)value << FractionBits);

    /// <summary>Builds the exact fraction <paramref name="numerator"/> / <paramref name="denominator"/>.</summary>
    public static Fix64 FromRatio(long numerator, long denominator)
    {
        if (denominator == 0)
        {
            throw new DivideByZeroException();
        }

        return new Fix64((long)(((Int128)numerator << FractionBits) / denominator));
    }

    /// <summary>
    /// Converts data loaded from game files. The value is rounded to 1/1024 first so that tiny
    /// differences in how a float was parsed can never reach the simulation.
    /// </summary>
    public static Fix64 FromFloatData(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        return FromRatio((long)MathF.Round(value * 1024f), 1024);
    }

    /// <summary>Converts to a float for drawing only. Never feed the result back into the simulation.</summary>
    public float ToFloat() => (float)(Raw / (double)(1L << FractionBits));

    /// <summary>The largest whole number that is not greater than this value.</summary>
    public int FloorToInt() => (int)(Raw >> FractionBits);

    /// <summary>The absolute value.</summary>
    public static Fix64 Abs(Fix64 value) => new(value.Raw < 0 ? -value.Raw : value.Raw);

    /// <summary>The smaller of two values.</summary>
    public static Fix64 Min(Fix64 a, Fix64 b) => a.Raw < b.Raw ? a : b;

    /// <summary>The larger of two values.</summary>
    public static Fix64 Max(Fix64 a, Fix64 b) => a.Raw > b.Raw ? a : b;

    /// <summary>The square root, rounded down to the nearest representable value. Negative input gives 0.</summary>
    /// <remarks>
    /// The whole-number root of raw x 2^32, found from the processor's double-precision root and
    /// then put right by whole-number checks, so it is exact and the same on every computer. It
    /// gives the same answers as the bit-by-bit loop it replaces (see the tests), several times faster.
    /// </remarks>
    public static Fix64 Sqrt(Fix64 value)
    {
        if (value.Raw <= 0)
        {
            return Zero;
        }

        // sqrt(raw / 2^32) * 2^32 = sqrt(raw * 2^32)
        UInt128 number = (UInt128)(ulong)value.Raw << FractionBits;

        // A double holds 53 bits, so this is within a step or two of the true root (at most 2^47.5).
        ulong root = (ulong)Math.Sqrt((double)number);
        while ((UInt128)root * root > number)
        {
            root--;
        }

        while ((UInt128)(root + 1) * (root + 1) <= number)
        {
            root++;
        }

        return new Fix64((long)root);
    }

    /// <summary>Adds two values.</summary>
    public static Fix64 operator +(Fix64 a, Fix64 b) => new(a.Raw + b.Raw);

    /// <summary>Subtracts two values.</summary>
    public static Fix64 operator -(Fix64 a, Fix64 b) => new(a.Raw - b.Raw);

    /// <summary>Negates a value.</summary>
    public static Fix64 operator -(Fix64 a) => new(-a.Raw);

    /// <summary>Multiplies two values.</summary>
    public static Fix64 operator *(Fix64 a, Fix64 b) => new((long)(((Int128)a.Raw * b.Raw) >> FractionBits));

    /// <summary>Divides two values.</summary>
    public static Fix64 operator /(Fix64 a, Fix64 b)
    {
        if (b.Raw == 0)
        {
            throw new DivideByZeroException();
        }

        return new Fix64((long)(((Int128)a.Raw << FractionBits) / b.Raw));
    }

    /// <summary>Compares two values.</summary>
    public static bool operator ==(Fix64 a, Fix64 b) => a.Raw == b.Raw;

    /// <summary>Compares two values.</summary>
    public static bool operator !=(Fix64 a, Fix64 b) => a.Raw != b.Raw;

    /// <summary>Compares two values.</summary>
    public static bool operator <(Fix64 a, Fix64 b) => a.Raw < b.Raw;

    /// <summary>Compares two values.</summary>
    public static bool operator >(Fix64 a, Fix64 b) => a.Raw > b.Raw;

    /// <summary>Compares two values.</summary>
    public static bool operator <=(Fix64 a, Fix64 b) => a.Raw <= b.Raw;

    /// <summary>Compares two values.</summary>
    public static bool operator >=(Fix64 a, Fix64 b) => a.Raw >= b.Raw;

    /// <inheritdoc />
    public bool Equals(Fix64 other) => Raw == other.Raw;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Fix64 other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Raw.GetHashCode();

    /// <inheritdoc />
    public int CompareTo(Fix64 other) => Raw.CompareTo(other.Raw);

    /// <inheritdoc />
    public override string ToString() => ToFloat().ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A point or direction on the map, in tiles, using fixed-point numbers.</summary>
/// <param name="X">Position along the map columns.</param>
/// <param name="Y">Position along the map rows.</param>
public readonly record struct FixVector2(Fix64 X, Fix64 Y)
{
    /// <summary>The origin.</summary>
    public static readonly FixVector2 Zero = new(Fix64.Zero, Fix64.Zero);

    /// <summary>Builds a vector from whole numbers.</summary>
    public static FixVector2 FromInts(int x, int y) => new(Fix64.FromInt(x), Fix64.FromInt(y));

    /// <summary>The length.</summary>
    public Fix64 Length => Fix64.Sqrt((X * X) + (Y * Y));

    /// <summary>Adds two vectors.</summary>
    public static FixVector2 operator +(FixVector2 a, FixVector2 b) => new(a.X + b.X, a.Y + b.Y);

    /// <summary>Subtracts two vectors.</summary>
    public static FixVector2 operator -(FixVector2 a, FixVector2 b) => new(a.X - b.X, a.Y - b.Y);

    /// <summary>Scales a vector.</summary>
    public static FixVector2 operator *(FixVector2 a, Fix64 scale) => new(a.X * scale, a.Y * scale);
}
