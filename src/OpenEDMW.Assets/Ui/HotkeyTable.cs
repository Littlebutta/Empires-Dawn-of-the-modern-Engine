using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Ui;

/// <summary>
/// One key of <c>db/dbuihotkey.dat</c>: a command the player can give from anywhere on the map,
/// such as "Citizen Select" (Tab) or "Barracks Select" (Ctrl+B).
/// </summary>
/// <param name="Command">The game's number for the command (28 selects group 1, 68 the town centre...).</param>
/// <param name="Name">The command's name in the table, such as "Idle Military Select"; game strings name keys by it (<c>/hk0[Flare]</c>).</param>
/// <param name="Key">The key, as a DirectInput key code (15 Tab, 35 H, 199 Home); 0 or less for none.</param>
/// <param name="Modifiers">The keys held with it, as DirectInput codes of the left Ctrl (224), Shift (225) and Alt (226); empty for none.</param>
/// <param name="TextId">The string of the command's name in the key list; 0 or less for none.</param>
/// <param name="Group">
/// Which set of keys the command belongs to: 0 for the keys that work everywhere, 1 for the
/// behaviour keys of soldiers, 13 for the aircraft keys. Game strings name the set in their key
/// codes (<c>/hk1[Scout]</c>).
/// </param>
/// <param name="Fixed">True for the keys the player cannot change ("NOTUSABLE - Escape", the arrow keys, F1).</param>
public sealed record UiHotkey(int Command, string Name, int Key, IReadOnlyList<int> Modifiers, int TextId, int Group, bool Fixed)
{
    /// <summary>
    /// The command's place in the table's own order (+4); the Customize Hotkeys screen lists the
    /// keys that work everywhere in this order (Empires_DMW.exe 0x77a5bc).
    /// </summary>
    public int Place { get; init; }

    /// <summary>DirectInput code of the left Ctrl key.</summary>
    public const int Control = 224;

    /// <summary>DirectInput code of the left Shift key.</summary>
    public const int Shift = 225;

    /// <summary>DirectInput code of the left Alt key.</summary>
    public const int Alt = 226;

    /// <summary>True when the command needs Ctrl held.</summary>
    public bool WithControl => Modifiers.Contains(Control);

    /// <summary>True when the command needs Shift held.</summary>
    public bool WithShift => Modifiers.Contains(Shift);

    /// <summary>True when the command needs Alt held.</summary>
    public bool WithAlt => Modifiers.Contains(Alt);
}

/// <summary>
/// Reads <c>db/dbuihotkey.dat</c>: a count, then records of 136 bytes. +0 the command, +4 its
/// place in the list, +8 its name (100 bytes), +108, +112 and +116 the keys held with it (224 Ctrl,
/// 225 Shift, 226 Alt; 0, -1 or 32767 for none; Empires_DMW.exe 0x777444 reads all three), +120 the key, +124 the string of its name,
/// +128 the set of keys it belongs to and +132 1 when the player cannot change it. Unused records
/// have a place below zero.
/// </summary>
public static class HotkeyTable
{
    private const int RecordSize = 136;
    private const int NameSize = 100;
    private const int NameOffset = 8;
    private const int ModifierOffset = 108;
    private const int SecondModifierOffset = 112;
    private const int ThirdModifierOffset = 116;
    private const int KeyOffset = 120;
    private const int TextOffset = 124;
    private const int GroupOffset = 128;
    private const int FixedOffset = 132;

    /// <summary>Reads the used keys in the table's order.</summary>
    /// <exception cref="InvalidDataException">The table is damaged.</exception>
    public static IReadOnlyList<UiHotkey> Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("Hot key table is too short.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || 4 + ((long)count * RecordSize) > data.Length)
        {
            throw new InvalidDataException("Hot key table has an invalid count.");
        }

        var keys = new List<UiHotkey>(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = data.Slice(4 + (i * RecordSize), RecordSize);
            int place = BinaryPrimitives.ReadInt32LittleEndian(record[4..]);
            string name = ReadText(record.Slice(NameOffset, NameSize));
            if (place < 0 || name.Length == 0)
            {
                continue;
            }

            var modifiers = new List<int>(3);
            foreach (int offset in new[] { ModifierOffset, SecondModifierOffset, ThirdModifierOffset })
            {
                int held = BinaryPrimitives.ReadInt32LittleEndian(record[offset..]);
                if (held is UiHotkey.Control or UiHotkey.Shift or UiHotkey.Alt && !modifiers.Contains(held))
                {
                    modifiers.Add(held);
                }
            }

            keys.Add(new UiHotkey(
                BinaryPrimitives.ReadInt32LittleEndian(record),
                name,
                BinaryPrimitives.ReadInt32LittleEndian(record[KeyOffset..]),
                modifiers,
                BinaryPrimitives.ReadInt32LittleEndian(record[TextOffset..]),
                BinaryPrimitives.ReadInt32LittleEndian(record[GroupOffset..]),
                BinaryPrimitives.ReadInt32LittleEndian(record[FixedOffset..]) == 1)
            {
                Place = place,
            });
        }

        return keys;
    }

    private static string ReadText(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }
}
