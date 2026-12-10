using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Ui;

/// <summary>One button of <c>db/dbbuttons.dat</c>: the picture and the place of something a unit or building can make or do.</summary>
/// <param name="Index">Position in the table; the technology table refers to it.</param>
/// <param name="Id">Unique number of the button.</param>
/// <param name="Name">Designer name, usually that of the technology entry, for example "Q Citizen (English)".</param>
/// <param name="Texture">Texture path such as <c>textures\but_xEcitizen_06T</c>.</param>
/// <param name="Slot">Number of the button place on the in-game bar, from 1; 0 or less when it has none.</param>
public sealed record GameButton(int Index, int Id, string Name, string Texture, int Slot)
{
    /// <summary>The texture name without folder, lower case.</summary>
    public string TextureName
    {
        get
        {
            int slash = Texture.LastIndexOfAny(['\\', '/']);
            return (slash >= 0 ? Texture[(slash + 1)..] : Texture).ToLowerInvariant();
        }
    }
}

/// <summary>
/// Reads <c>db/dbbuttons.dat</c>: a count, then records of 228 bytes (name of 100 bytes, texture
/// of 100 bytes, then numbers: id, index, two not understood, the place on the bar, two more).
/// Unused records have an index below zero.
/// </summary>
public static class ButtonTable
{
    private const int RecordSize = 228;
    private const int TextSize = 100;

    /// <summary>Reads the used buttons, keyed by their index.</summary>
    /// <exception cref="InvalidDataException">The table is damaged.</exception>
    public static IReadOnlyDictionary<int, GameButton> Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("Button table is too short.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || 4 + ((long)count * RecordSize) > data.Length)
        {
            throw new InvalidDataException("Button table has an invalid count.");
        }

        var buttons = new Dictionary<int, GameButton>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = data.Slice(4 + (i * RecordSize), RecordSize);
            int index = BinaryPrimitives.ReadInt32LittleEndian(record[204..]);
            string name = ReadText(record[..TextSize]);
            if (index < 0 || name.Length == 0)
            {
                continue;
            }

            buttons[index] = new GameButton(
                index,
                BinaryPrimitives.ReadInt32LittleEndian(record[200..]),
                name,
                ReadText(record.Slice(TextSize, TextSize)),
                BinaryPrimitives.ReadInt32LittleEndian(record[216..]));
        }

        return buttons;
    }

    private static string ReadText(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }
}
