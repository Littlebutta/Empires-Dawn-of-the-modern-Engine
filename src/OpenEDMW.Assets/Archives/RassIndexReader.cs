using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenEDMW.Assets.Archives;

/// <summary>
/// Reads the file table of a flat <c>rass</c> archive.
/// <para>
/// Layout (little endian): <c>"rass"</c>, u32 major version, u32 minor version, u32 index size in bytes,
/// then the index. Each index record is u32 name length, the name (Latin-1, NUL padded, backslash
/// separated), u32 first byte offset, u32 last byte offset (inclusive), u32 stored size.
/// Offsets are absolute file positions.
/// </para>
/// </summary>
internal static class RassIndexReader
{
    public const int HeaderSize = 16;
    public const uint SupportedMajorVersion = 1;

    private const int MaxIndexSize = 256 * 1024 * 1024;
    private const int MinRecordSize = 4 + 12;

    public static ReadOnlySpan<byte> Magic => "rass"u8;

    public static List<SsaEntry> Read(SafeFileHandle handle, long fileLength, string archiveName)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        if (fileLength < HeaderSize || !ArchiveIo.TryReadExactly(handle, header, 0))
        {
            throw new SsaFormatException($"{archiveName}: file is too short to be an SSA archive.");
        }

        if (!header[..4].SequenceEqual(Magic))
        {
            throw new SsaFormatException($"{archiveName}: missing 'rass' signature.");
        }

        uint major = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        uint minor = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint indexSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);

        if (major != SupportedMajorVersion)
        {
            throw new SsaFormatException($"{archiveName}: unsupported SSA version {major}.{minor}.");
        }

        if (indexSize > MaxIndexSize || HeaderSize + (long)indexSize > fileLength)
        {
            throw new SsaFormatException($"{archiveName}: index size {indexSize} does not fit in the file.");
        }

        byte[] index = new byte[indexSize];
        if (!ArchiveIo.TryReadExactly(handle, index, HeaderSize))
        {
            throw new SsaFormatException($"{archiveName}: index is truncated.");
        }

        var entries = new List<SsaEntry>(Math.Min(index.Length / 48, 1 << 20));
        ReadOnlySpan<byte> span = index;
        int position = 0;

        while (index.Length - position >= MinRecordSize)
        {
            uint nameLength = BinaryPrimitives.ReadUInt32LittleEndian(span[position..]);
            position += 4;

            if (nameLength > (uint)(index.Length - position - 12))
            {
                throw new SsaFormatException(
                    $"{archiveName}: entry {entries.Count} has a name that runs past the end of the index.");
            }

            ReadOnlySpan<byte> nameBytes = span.Slice(position, (int)nameLength);
            position += (int)nameLength;

            int terminator = nameBytes.IndexOf((byte)0);
            if (terminator >= 0)
            {
                nameBytes = nameBytes[..terminator];
            }

            string name = Encoding.Latin1.GetString(nameBytes);

            long first = BinaryPrimitives.ReadUInt32LittleEndian(span[position..]);
            long last = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 4)..]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 8)..]);
            position += 12;

            // The end offset is inclusive, so an empty file has last == first - 1.
            long spanLength = last - first + 1;
            if (spanLength < 0 || first > fileLength || first + spanLength > fileLength)
            {
                throw new SsaFormatException(
                    $"{archiveName}: entry '{name}' points outside the file ({first}..{last}).");
            }

            long length = Math.Min(size, spanLength);
            FileSegment[] segments = length > 0 ? [new FileSegment(first, length)] : [];
            entries.Add(new SsaEntry(name, segments, length));
        }

        return entries;
    }
}
