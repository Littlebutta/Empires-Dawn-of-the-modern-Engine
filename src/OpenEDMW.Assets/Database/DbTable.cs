using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Database;

/// <summary>One fixed-size record of a database table.</summary>
public readonly struct DbRecord
{
    private readonly ReadOnlyMemory<byte> _data;

    internal DbRecord(int index, ReadOnlyMemory<byte> data)
    {
        Index = index;
        _data = data;
    }

    /// <summary>Position of the record in its table.</summary>
    public int Index { get; }

    /// <summary>The record's raw bytes.</summary>
    public ReadOnlySpan<byte> Data => _data.Span;

    /// <summary>Record size in bytes.</summary>
    public int Length => _data.Length;

    /// <summary>The name stored at the start of the record, or an empty string when the record has none.</summary>
    public string Name => GetString(0, Math.Min(DbTable.NameFieldSize, _data.Length));

    /// <summary>Reads a little-endian 32-bit integer at a byte offset.</summary>
    public int GetInt32(int offset) => BinaryPrimitives.ReadInt32LittleEndian(_data.Span.Slice(offset, 4));

    /// <summary>Reads a little-endian 32-bit float at a byte offset.</summary>
    public float GetSingle(int offset) => BinaryPrimitives.ReadSingleLittleEndian(_data.Span.Slice(offset, 4));

    /// <summary>Reads a NUL-terminated Latin-1 string from a fixed-width field; empty if it is not printable text.</summary>
    public string GetString(int offset, int fieldSize)
    {
        ReadOnlySpan<byte> field = _data.Span.Slice(offset, fieldSize);
        int end = field.IndexOf((byte)0);
        if (end >= 0)
        {
            field = field[..end];
        }

        foreach (byte value in field)
        {
            if (value < 0x20 || value == 0x7F)
            {
                return string.Empty;
            }
        }

        return Encoding.Latin1.GetString(field);
    }
}

/// <summary>
/// A table from <c>db/*.dat</c>: a u32 record count followed by the records. Most tables use
/// fixed-size records that begin with a 100-byte name; a few (tech tree, graphics, sounds,
/// terrain, random map) use variable-size records and are exposed as raw data only.
/// </summary>
public sealed class DbTable
{
    /// <summary>Width of the name field at the start of a record.</summary>
    public const int NameFieldSize = 100;

    private readonly byte[] _data;

    private DbTable(string name, byte[] data, int recordCount, int recordSize)
    {
        Name = name;
        _data = data;
        RecordCount = recordCount;
        RecordSize = recordSize;
    }

    /// <summary>Table name, for example <c>dbobjects</c>.</summary>
    public string Name { get; }

    /// <summary>Number of records declared in the file header.</summary>
    public int RecordCount { get; }

    /// <summary>Size of each record in bytes, or 0 when records vary in size.</summary>
    public int RecordSize { get; }

    /// <summary>True when every record has the same size and can be indexed directly.</summary>
    public bool HasFixedRecords => RecordSize > 0;

    /// <summary>All bytes after the record count.</summary>
    public ReadOnlySpan<byte> Body => _data.AsSpan(4);

    /// <summary>Parses a table. <paramref name="name"/> is the file name without folder or extension.</summary>
    /// <exception cref="InvalidDataException">The file is too short to hold a record count.</exception>
    public static DbTable Read(string name, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(data);

        if (data.Length < 4)
        {
            throw new InvalidDataException($"Database table '{name}' is too short.");
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        int bodyLength = data.Length - 4;
        int recordSize = 0;

        if (count > 0 && count <= (uint)bodyLength && bodyLength % count == 0)
        {
            // Variable-size tables do not divide evenly in the shipped data, so an exact
            // division is taken to mean fixed-size records.
            int candidate = bodyLength / (int)count;
            if (candidate >= 4)
            {
                recordSize = candidate;
            }
        }

        return new DbTable(name, data, (int)Math.Min(count, int.MaxValue), recordSize);
    }

    /// <summary>Returns record <paramref name="index"/> of a fixed-size table.</summary>
    public DbRecord GetRecord(int index)
    {
        if (!HasFixedRecords)
        {
            throw new InvalidOperationException($"Table '{Name}' has variable-size records.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, RecordCount);
        return new DbRecord(index, _data.AsMemory(4 + (index * RecordSize), RecordSize));
    }

    /// <summary>Enumerates the records of a fixed-size table; empty for variable-size tables.</summary>
    public IEnumerable<DbRecord> Records
    {
        get
        {
            if (HasFixedRecords)
            {
                for (int i = 0; i < RecordCount; i++)
                {
                    yield return GetRecord(i);
                }
            }
        }
    }
}
