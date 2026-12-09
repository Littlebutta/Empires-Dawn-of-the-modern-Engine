using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Win32.SafeHandles;

namespace OpenEDMW.Assets.Archives;

/// <summary>Storage details of an entry, learned by peeking at its first bytes.</summary>
/// <param name="IsCompressed">True when the entry is stored as a <c>PK01</c> packed block.</param>
/// <param name="UncompressedLength">Size after unpacking; equals the stored size when not packed.</param>
public readonly record struct SsaEntryEncoding(bool IsCompressed, long UncompressedLength);

/// <summary>
/// An opened <c>.ssa</c> archive from the user's installation. Opening reads only the file
/// index; entry data is streamed straight from the archive on demand and never unpacked to disk.
/// Safe to read from several threads at once.
/// </summary>
public sealed class SsaArchive : IDisposable
{
    private const int PackedHeaderSize = 12;
    private const int MaxUnpackedSize = 1 << 30;

    private readonly SafeFileHandle _handle;
    private readonly Dictionary<string, SsaEntry> _byName;

    private SsaArchive(
        string path,
        SafeFileHandle handle,
        long fileLength,
        SsaFormat format,
        List<SsaEntry> entries,
        byte[] streamPrefix)
    {
        FilePath = path;
        FileLength = fileLength;
        Format = format;
        Entries = entries;
        StreamPrefix = streamPrefix;
        _handle = handle;

        _byName = new Dictionary<string, SsaEntry>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (SsaEntry entry in entries)
        {
            // A later duplicate replaces an earlier one, matching patch-style appends.
            _byName[entry.Name] = entry;
        }
    }

    private static ReadOnlySpan<byte> PackedMagic => "PK01"u8;

    /// <summary>Full path of the archive file.</summary>
    public string FilePath { get; }

    /// <summary>Size of the archive file in bytes.</summary>
    public long FileLength { get; }

    /// <summary>Which container layout this archive uses.</summary>
    public SsaFormat Format { get; }

    /// <summary>Every file in the archive, in index order.</summary>
    public IReadOnlyList<SsaEntry> Entries { get; }

    /// <summary>
    /// For compound-file archives, the marker bytes (from the <c>junk</c> stream) that precede
    /// each stream's payload and are skipped automatically. Empty for other archives.
    /// </summary>
    public ReadOnlyMemory<byte> StreamPrefix { get; }

    /// <summary>Opens an archive and reads its index. The container layout is detected from the file signature.</summary>
    /// <exception cref="SsaFormatException">The file is not a recognised archive or its index is damaged.</exception>
    public static SsaArchive Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string fullPath = Path.GetFullPath(path);
        string displayName = Path.GetFileName(fullPath);
        SafeFileHandle handle = File.OpenHandle(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);

        try
        {
            long fileLength = RandomAccess.GetLength(handle);

            Span<byte> signature = stackalloc byte[8];
            if (!ArchiveIo.TryReadExactly(handle, signature, 0))
            {
                throw new SsaFormatException($"{displayName}: file is too short to be an SSA archive.");
            }

            if (signature[..4].SequenceEqual(RassIndexReader.Magic))
            {
                List<SsaEntry> entries = RassIndexReader.Read(handle, fileLength, displayName);
                return new SsaArchive(fullPath, handle, fileLength, SsaFormat.Rass, entries, []);
            }

            if (signature.SequenceEqual(CompoundFileIndexReader.Magic))
            {
                List<SsaEntry> entries = CompoundFileIndexReader.Read(handle, fileLength, displayName, out byte[] prefix);
                return new SsaArchive(fullPath, handle, fileLength, SsaFormat.CompoundFile, entries, prefix);
            }

            throw new SsaFormatException($"{displayName}: unrecognised archive signature.");
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Looks up an entry by virtual path. Case and slash direction do not matter.</summary>
    public bool TryGetEntry(string name, [NotNullWhen(true)] out SsaEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _byName.TryGetValue(SsaEntry.NormalizeName(name), out entry);
    }

    /// <summary>True if the archive holds an entry with this virtual path.</summary>
    public bool Contains(string name) => TryGetEntry(name, out _);

    /// <summary>Reports whether an entry is packed and how large it is once unpacked.</summary>
    public SsaEntryEncoding GetEncoding(SsaEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Length < PackedHeaderSize)
        {
            return new SsaEntryEncoding(false, entry.Length);
        }

        Span<byte> header = stackalloc byte[PackedHeaderSize];
        using (Stream raw = OpenRaw(entry))
        {
            raw.ReadExactly(header);
        }

        return header[..4].SequenceEqual(PackedMagic)
            ? new SsaEntryEncoding(true, BinaryPrimitives.ReadUInt32LittleEndian(header[4..]))
            : new SsaEntryEncoding(false, entry.Length);
    }

    /// <summary>Opens the entry's bytes exactly as stored, without unpacking.</summary>
    public Stream OpenRaw(SsaEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        return new SegmentedFileStream(_handle, entry.Segments);
    }

    /// <summary>
    /// Opens the entry's content. Plain entries stream directly from the archive;
    /// packed entries are unpacked into memory first.
    /// </summary>
    public Stream OpenEntry(SsaEntry entry)
    {
        SsaEntryEncoding encoding = GetEncoding(entry);
        return encoding.IsCompressed
            ? new MemoryStream(Unpack(entry, encoding), writable: false)
            : OpenRaw(entry);
    }

    /// <summary>Opens an entry's content by virtual path.</summary>
    /// <exception cref="FileNotFoundException">No entry has that name.</exception>
    public Stream OpenEntry(string name)
    {
        if (!TryGetEntry(name, out SsaEntry? entry))
        {
            throw new FileNotFoundException($"'{name}' is not in {Path.GetFileName(FilePath)}.", name);
        }

        return OpenEntry(entry);
    }

    /// <summary>Reads an entry's whole content, unpacked if necessary.</summary>
    public byte[] ReadAllBytes(SsaEntry entry)
    {
        SsaEntryEncoding encoding = GetEncoding(entry);
        if (encoding.IsCompressed)
        {
            return Unpack(entry, encoding);
        }

        if (entry.Length > Array.MaxLength)
        {
            throw new IOException($"Entry '{entry.Name}' is too large to read into one buffer; use OpenEntry.");
        }

        byte[] data = new byte[entry.Length];
        using Stream raw = OpenRaw(entry);
        raw.ReadExactly(data);
        return data;
    }

    /// <inheritdoc />
    public void Dispose() => _handle.Dispose();

    /// <inheritdoc />
    public override string ToString() => $"{Path.GetFileName(FilePath)} ({Format}, {Entries.Count} entries)";

    private byte[] Unpack(SsaEntry entry, SsaEntryEncoding encoding)
    {
        if (encoding.UncompressedLength > MaxUnpackedSize || entry.Length - PackedHeaderSize > Array.MaxLength)
        {
            throw new SsaFormatException($"Entry '{entry.Name}' reports an implausible unpacked size.");
        }

        byte[] packed = new byte[entry.Length - PackedHeaderSize];
        using (Stream raw = OpenRaw(entry))
        {
            raw.Position = PackedHeaderSize;
            raw.ReadExactly(packed);
        }

        byte[] output = new byte[encoding.UncompressedLength];
        try
        {
            int written = PkwareExplode.Decompress(packed, output);
            if (written != output.Length)
            {
                throw new SsaFormatException(
                    $"Entry '{entry.Name}' unpacked to {written} bytes, expected {output.Length}.");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new SsaFormatException($"Entry '{entry.Name}' could not be unpacked: {ex.Message}", ex);
        }

        return output;
    }
}
