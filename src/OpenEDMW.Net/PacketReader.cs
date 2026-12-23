using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Net;

/// <summary>Reads a message written by <see cref="PacketWriter"/>; a short or damaged message throws <see cref="InvalidDataException"/>.</summary>
public ref struct PacketReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    /// <summary>Starts reading at the first byte.</summary>
    public PacketReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _position = 0;
    }

    /// <summary>Bytes not read yet.</summary>
    public readonly int Remaining => _data.Length - _position;

    /// <summary>Reads one byte.</summary>
    public byte ReadByte() => Take(1)[0];

    /// <summary>Reads a true/false.</summary>
    public bool ReadBool() => ReadByte() != 0;

    /// <summary>Reads a 16-bit number.</summary>
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    /// <summary>Reads a 32-bit number.</summary>
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    /// <summary>Reads a 64-bit number.</summary>
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

    /// <summary>Reads an unsigned 64-bit number.</summary>
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    /// <summary>Reads a number written by <c>WriteVarUInt</c>.</summary>
    public uint ReadVarUInt()
    {
        uint value = 0;
        for (int shift = 0; shift < 35; shift += 7)
        {
            byte part = ReadByte();
            value |= (uint)(part & 0x7F) << shift;
            if (part < 0x80)
            {
                return value;
            }
        }

        throw new InvalidDataException("A number in a network message is too long.");
    }

    /// <summary>Reads a number written by <c>WriteVarInt</c>.</summary>
    public int ReadVarInt()
    {
        uint raw = ReadVarUInt();
        return (int)(raw >> 1) ^ -(int)(raw & 1);
    }

    /// <summary>Reads a text.</summary>
    public string ReadString() => Encoding.UTF8.GetString(Take(ReadUInt16()));

    /// <summary>Reads a block of bytes written by <c>WriteBytes</c>.</summary>
    public byte[] ReadBytes()
    {
        uint count = ReadVarUInt();
        if (count > (uint)Remaining)
        {
            throw new InvalidDataException("The network message ended too soon.");
        }

        return Take((int)count).ToArray();
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _position + count > _data.Length)
        {
            throw new InvalidDataException("The network message ended too soon.");
        }

        ReadOnlySpan<byte> span = _data.Slice(_position, count);
        _position += count;
        return span;
    }
}
