using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Sounds;

/// <summary>
/// The game's list of music pieces, <c>db/dbmusic.dat</c>: a count, then records of 208 bytes
/// (id, index, folder name of 100 bytes, file name of 78 bytes, 22 one-byte marks).
/// The first 12 marks say in which epochs the piece plays, starting at epoch 5 (Middle Ages);
/// the last 10 say for which nations, starting at nation index 3 of
/// <c>db/dbphoenixcivtable.dat</c>. That reading comes from the three campaign pieces, which
/// are marked for exactly the nations and epochs of their campaigns.
/// </summary>
public sealed class MusicTable
{
    /// <summary>Size of one record in bytes.</summary>
    public const int RecordSize = 208;

    /// <summary>The epoch the first epoch mark stands for.</summary>
    public const int FirstEpoch = 5;

    /// <summary>The nation index the first nation mark stands for.</summary>
    public const int FirstNation = 3;

    private const int EpochMarks = 12;
    private const int NationMarks = 10;
    private const int MarksOffset = 186;

    private MusicTable(IReadOnlyList<MusicPiece> pieces) => Pieces = pieces;

    /// <summary>The pieces that have a file name, in table order.</summary>
    public IReadOnlyList<MusicPiece> Pieces { get; }

    /// <summary>Reads the table. Throws <see cref="InvalidDataException"/> when the size does not fit the count.</summary>
    public static MusicTable Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("The music table is shorter than its count.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || 4 + (long)count * RecordSize > data.Length)
        {
            throw new InvalidDataException($"The music table names {count} records but holds {data.Length} bytes.");
        }

        var pieces = new List<MusicPiece>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = data.Slice(4 + i * RecordSize, RecordSize);
            string file = Text(record.Slice(108, 78));
            if (file.Length == 0)
            {
                continue;
            }

            pieces.Add(new MusicPiece(
                BinaryPrimitives.ReadInt32LittleEndian(record),
                Text(record.Slice(8, 100)),
                file,
                record.Slice(MarksOffset, EpochMarks).ToArray(),
                record.Slice(MarksOffset + EpochMarks, NationMarks).ToArray()));
        }

        return new MusicTable(pieces);
    }

    /// <summary>The pieces the game plays for a nation in an epoch, in table order.</summary>
    public IReadOnlyList<MusicPiece> PiecesFor(int nationIndex, int epoch)
    {
        var result = new List<MusicPiece>();
        foreach (MusicPiece piece in Pieces)
        {
            if (piece.PlaysInEpoch(epoch) && piece.PlaysForNation(nationIndex))
            {
                result.Add(piece);
            }
        }

        return result;
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]);
    }
}

/// <summary>One piece of music of the game's list.</summary>
public sealed class MusicPiece
{
    private readonly byte[] _epochs;
    private readonly byte[] _nations;

    internal MusicPiece(int id, string folder, string file, byte[] epochs, byte[] nations)
    {
        Id = id;
        Folder = folder;
        File = file;
        _epochs = epochs;
        _nations = nations;
    }

    /// <summary>The id of the piece.</summary>
    public int Id { get; }

    /// <summary>The folder under <c>Data\Music</c>, such as "Song1".</summary>
    public string Folder { get; }

    /// <summary>The file name, such as "Heroic.spt".</summary>
    public string File { get; }

    /// <summary>True when the piece is marked for an epoch (5 Middle Ages to 9 World War II).</summary>
    public bool PlaysInEpoch(int epoch)
    {
        int mark = epoch - MusicTable.FirstEpoch;
        return mark >= 0 && mark < _epochs.Length && _epochs[mark] != 0;
    }

    /// <summary>True when the piece is marked for a nation, by its index in the nation table.</summary>
    public bool PlaysForNation(int nationIndex)
    {
        int mark = nationIndex - MusicTable.FirstNation;
        return mark >= 0 && mark < _nations.Length && _nations[mark] != 0;
    }
}
