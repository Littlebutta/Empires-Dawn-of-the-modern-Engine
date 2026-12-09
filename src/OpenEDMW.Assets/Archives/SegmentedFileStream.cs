using Microsoft.Win32.SafeHandles;

namespace OpenEDMW.Assets.Archives;

/// <summary>
/// Read-only, seekable view over one or more byte ranges of an archive file.
/// Uses positional reads, so any number of these can share one file handle across threads.
/// </summary>
internal sealed class SegmentedFileStream : Stream
{
    private readonly SafeFileHandle _handle;
    private readonly FileSegment[] _segments;
    private readonly long[] _segmentStarts;
    private readonly long _length;
    private long _position;
    private int _segmentIndex;

    public SegmentedFileStream(SafeFileHandle handle, FileSegment[] segments)
    {
        _handle = handle;
        _segments = segments;
        _segmentStarts = new long[segments.Length];

        long total = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            _segmentStarts[i] = total;
            total += segments[i].Length;
        }

        _length = total;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        int total = 0;

        while (buffer.Length > 0 && _position < _length)
        {
            int index = FindSegment(_position);
            FileSegment segment = _segments[index];
            long within = _position - _segmentStarts[index];
            int want = (int)Math.Min(buffer.Length, segment.Length - within);

            int got = RandomAccess.Read(_handle, buffer[..want], segment.Offset + within);
            if (got <= 0)
            {
                throw new EndOfStreamException("Archive file ended before the end of the entry.");
            }

            total += got;
            _position += got;
            buffer = buffer[got..];
        }

        return total;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

        if (target < 0)
        {
            throw new IOException("Cannot seek before the start of the entry.");
        }

        _position = target;
        return target;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int FindSegment(long position)
    {
        // Sequential reads stay in the current segment or move to the next one.
        int i = _segmentIndex;
        if (position >= _segmentStarts[i] && position < _segmentStarts[i] + _segments[i].Length)
        {
            return i;
        }

        int found = Array.BinarySearch(_segmentStarts, position);
        if (found < 0)
        {
            found = ~found - 1;
        }

        // Skip zero-length segments that share a start position.
        while (found < _segments.Length - 1 && _segments[found].Length == 0)
        {
            found++;
        }

        _segmentIndex = found;
        return found;
    }
}
