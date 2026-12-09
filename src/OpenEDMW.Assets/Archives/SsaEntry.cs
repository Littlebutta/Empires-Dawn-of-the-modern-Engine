namespace OpenEDMW.Assets.Archives;

/// <summary>Container layout of an <c>.ssa</c> file. The game ships both under the same extension.</summary>
public enum SsaFormat
{
    /// <summary>Stainless Steel Studios flat archive: <c>rass</c> header followed by a name/offset table.</summary>
    Rass,

    /// <summary>OLE structured storage (compound file) with one stream per asset.</summary>
    CompoundFile,
}

/// <summary>A contiguous byte range inside an archive file.</summary>
internal readonly record struct FileSegment(long Offset, long Length);

/// <summary>One file listed in an archive index. Holds no data, only where the data lives.</summary>
public sealed class SsaEntry
{
    internal SsaEntry(string rawName, FileSegment[] segments, long length)
    {
        RawName = rawName;
        Name = NormalizeName(rawName);
        Segments = segments;
        Length = length;
    }

    /// <summary>Virtual path with forward slashes, original casing kept (for example <c>db/dbobjects.dat</c>).</summary>
    public string Name { get; }

    /// <summary>The name exactly as stored in the archive (backslash separators).</summary>
    public string RawName { get; }

    /// <summary>Stored size in bytes. For packed entries this is the compressed size.</summary>
    public long Length { get; }

    /// <summary>Absolute file offset of the first stored byte, or -1 for an empty entry.</summary>
    public long Offset => Segments.Length > 0 ? Segments[0].Offset : -1;

    /// <summary>True when the stored bytes form one unbroken range in the archive file.</summary>
    public bool IsContiguous => Segments.Length <= 1;

    internal FileSegment[] Segments { get; }

    /// <summary>Converts an archive name to the canonical virtual path form used for lookups.</summary>
    public static string NormalizeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Replace('\\', '/').Trim('/');
    }

    /// <inheritdoc />
    public override string ToString() => $"{Name} ({Length} bytes)";
}

/// <summary>Thrown when an archive is damaged or is not a known <c>.ssa</c> layout.</summary>
public sealed class SsaFormatException : IOException
{
    /// <summary>Creates the exception.</summary>
    public SsaFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner cause.</summary>
    public SsaFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
