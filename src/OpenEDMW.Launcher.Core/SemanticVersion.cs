using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace OpenEDMW.Launcher.Core;

/// <summary>
/// Minimal Semantic Versioning 2.0 value used to order release tags such as <c>v1.2.3</c> or <c>1.2.3-beta.1</c>.
/// Build metadata (<c>+abc</c>) is parsed and ignored for ordering.
/// </summary>
public readonly struct SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    /// <summary>Major component.</summary>
    public int Major { get; }

    /// <summary>Minor component.</summary>
    public int Minor { get; }

    /// <summary>Patch component.</summary>
    public int Patch { get; }

    /// <summary>Dot-separated pre-release identifiers, or an empty string for a final release.</summary>
    public string PreRelease { get; }

    /// <summary>Creates a version from its components.</summary>
    public SemanticVersion(int major, int minor, int patch, string? preRelease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease ?? string.Empty;
    }

    /// <summary>True when the version carries a pre-release suffix.</summary>
    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    /// <summary>Parses a version, accepting an optional leading <c>v</c> and missing minor or patch parts.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
        {
            span = span[1..];
        }

        int plus = span.IndexOf('+');
        if (plus >= 0)
        {
            span = span[..plus];
        }

        string preRelease = string.Empty;
        int dash = span.IndexOf('-');
        if (dash >= 0)
        {
            preRelease = span[(dash + 1)..].ToString();
            span = span[..dash];
            if (preRelease.Length == 0 || preRelease.Split('.').Any(static id => id.Length == 0))
            {
                return false;
            }
        }

        Span<int> parts = stackalloc int[3];
        int count = 0;
        while (true)
        {
            if (count == 3)
            {
                return false;
            }

            int dot = span.IndexOf('.');
            ReadOnlySpan<char> piece = dot >= 0 ? span[..dot] : span;
            if (!int.TryParse(piece, NumberStyles.None, CultureInfo.InvariantCulture, out parts[count]))
            {
                return false;
            }

            count++;
            if (dot < 0)
            {
                break;
            }

            span = span[(dot + 1)..];
        }

        version = new SemanticVersion(parts[0], parts[1], parts[2], preRelease);
        return true;
    }

    /// <summary>Parses a version or throws <see cref="FormatException"/>.</summary>
    public static SemanticVersion Parse(string text) =>
        TryParse(text, out SemanticVersion version)
            ? version
            : throw new FormatException($"'{text}' is not a valid semantic version.");

    /// <inheritdoc />
    public int CompareTo(SemanticVersion other)
    {
        int result = Major.CompareTo(other.Major);
        if (result == 0)
        {
            result = Minor.CompareTo(other.Minor);
        }

        if (result == 0)
        {
            result = Patch.CompareTo(other.Patch);
        }

        if (result != 0)
        {
            return result;
        }

        if (!IsPreRelease || !other.IsPreRelease)
        {
            // A final release sorts above any of its pre-releases.
            return other.IsPreRelease.CompareTo(IsPreRelease);
        }

        string[] left = PreRelease.Split('.');
        string[] right = other.PreRelease.Split('.');
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            bool leftNumeric = long.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out long l);
            bool rightNumeric = long.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out long r);
            if (leftNumeric && rightNumeric)
            {
                result = l.CompareTo(r);
            }
            else if (leftNumeric != rightNumeric)
            {
                result = leftNumeric ? -1 : 1;
            }
            else
            {
                result = string.CompareOrdinal(left[i], right[i]);
            }

            if (result != 0)
            {
                return result;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    /// <inheritdoc />
    public bool Equals(SemanticVersion other) => CompareTo(other) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SemanticVersion other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);

    /// <inheritdoc />
    public override string ToString() =>
        IsPreRelease ? $"{Major}.{Minor}.{Patch}-{PreRelease}" : $"{Major}.{Minor}.{Patch}";

    /// <summary>Equality operator.</summary>
    public static bool operator ==(SemanticVersion left, SemanticVersion right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(SemanticVersion left, SemanticVersion right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
}
