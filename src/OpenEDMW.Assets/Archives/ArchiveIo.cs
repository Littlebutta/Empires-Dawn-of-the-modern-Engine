using Microsoft.Win32.SafeHandles;

namespace OpenEDMW.Assets.Archives;

/// <summary>Small positional-read helpers shared by the index readers.</summary>
internal static class ArchiveIo
{
    /// <summary>Fills <paramref name="buffer"/> from <paramref name="offset"/>; false if the file ends first.</summary>
    public static bool TryReadExactly(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        while (buffer.Length > 0)
        {
            int got = RandomAccess.Read(handle, buffer, offset);
            if (got <= 0)
            {
                return false;
            }

            buffer = buffer[got..];
            offset += got;
        }

        return true;
    }

    /// <summary>Returns the first <paramref name="count"/> bytes of a segment list as new segments.</summary>
    public static FileSegment[] Take(FileSegment[] segments, long count)
    {
        var result = new List<FileSegment>(segments.Length);
        foreach (FileSegment segment in segments)
        {
            if (count <= 0)
            {
                break;
            }

            long take = Math.Min(segment.Length, count);
            result.Add(new FileSegment(segment.Offset, take));
            count -= take;
        }

        return result.ToArray();
    }

    /// <summary>Returns a segment list with the first <paramref name="count"/> bytes removed.</summary>
    public static FileSegment[] Skip(FileSegment[] segments, long count)
    {
        var result = new List<FileSegment>(segments.Length);
        foreach (FileSegment segment in segments)
        {
            if (count >= segment.Length)
            {
                count -= segment.Length;
                continue;
            }

            result.Add(new FileSegment(segment.Offset + count, segment.Length - count));
            count = 0;
        }

        return result.ToArray();
    }
}
