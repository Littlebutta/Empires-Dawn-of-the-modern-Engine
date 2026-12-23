using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Database;

/// <summary>What a tech tree entry stands for. Values not listed here exist but are not understood yet.</summary>
public enum TechKind
{
    /// <summary>Scaffolding, hotkeys and other helper entries.</summary>
    Other = 0,

    /// <summary>A unit or building that can be produced.</summary>
    Object = 1,

    /// <summary>The entry that advances to an epoch.</summary>
    Epoch = 2,

    /// <summary>A command button such as move or stop.</summary>
    Action = 3,

    /// <summary>A wonder: a modern nation's great building ("b  Wonder (USA)").</summary>
    Wonder = 4,

    /// <summary>A calamity.</summary>
    Calamity = 5,

    /// <summary>A wall or gate segment.</summary>
    Wall = 6,

    /// <summary>An upgrade of a unit line.</summary>
    Upgrade = 7,

    /// <summary>An innovation ("IMP-", researched at the armoury) or a classified project ("1Shot-", at the university).</summary>
    Project = 8,

    /// <summary>A civilization power.</summary>
    CivilizationPower = 11,

    /// <summary>A civilization.</summary>
    Civilization = 12,
}

/// <summary>One entry of <c>db/dbtechtree.dat</c>.</summary>
/// <param name="Id">Unique tech id.</param>
/// <param name="Name">Editor name, for example "b  Barracks (English)".</param>
/// <param name="Kind">What the entry stands for.</param>
/// <param name="EpochIndex">Index of the epoch block that holds the entry (0 is the first epoch).</param>
/// <param name="ObjectId">Object type in <c>dbobjects.dat</c> that the entry produces, or 0 or less for none.</param>
/// <param name="Wood">Wood cost.</param>
/// <param name="Stone">Stone cost.</param>
/// <param name="Food">Food cost.</param>
/// <param name="Gold">Gold cost.</param>
/// <param name="BuildTimeMilliseconds">Time to build, train or research.</param>
/// <param name="BuiltByObjectIds">Object types that can build, train or research the entry.</param>
/// <param name="ExtraValues">A second list of numbers whose meaning is not known yet.</param>
/// <param name="ButtonIndex">Row of <c>db/dbbuttons.dat</c> with the picture and place of the entry's button; 0 or less for none.</param>
/// <param name="NameStringId">String number of the name people see; 0 for none.</param>
/// <param name="Epoch">Number of the first epoch in which the entry is on offer (5 to 7 are the medieval ones).</param>
/// <param name="LastEpoch">Number of the last epoch in which the entry is on offer (14 for entries that never go away).</param>
public sealed record TechEntry(
    int Id,
    string Name,
    TechKind Kind,
    int EpochIndex,
    int ObjectId,
    int Wood,
    int Stone,
    int Food,
    int Gold,
    int BuildTimeMilliseconds,
    IReadOnlyList<int> BuiltByObjectIds,
    IReadOnlyList<int> ExtraValues,
    int ButtonIndex = 0,
    int NameStringId = 0,
    int Epoch = 0,
    int LastEpoch = 0)
{
    /// <summary>True when the entry is the epoch advance itself.</summary>
    public bool IsEpoch => Kind == TechKind.Epoch;

    /// <summary>
    /// The entry's number in the table's own cross references (+104): the second list of other
    /// entries (<see cref="ExtraValues"/>) names the entries it unlocks by this number.
    /// </summary>
    public int Key { get; init; }

    /// <summary>For an upgrade, the object type that is upgraded (+284); 0 for none.</summary>
    public int UpgradeFrom { get; init; }

    /// <summary>For an upgrade, the object type it becomes (+308); 0 for none.</summary>
    public int UpgradeTo { get; init; }

    /// <summary>
    /// String number of the entry's help text (+240), shown when the pointer rests on its button:
    /// what it does, what it is good against. It uses the game's text codes (<c>/t[texture]</c>,
    /// <c>/fb</c>, <c>/co6</c>). 0 for none.
    /// </summary>
    public int HelpStringId { get; init; }

    /// <summary>
    /// +212: for a Classified Project, how many uses one purchase gives when more than one
    /// (Panic 3 in later epochs); 0 or 1 for one. My reading of the field: it is 0, 1 or 3 and
    /// only set on projects.
    /// </summary>
    public int UsesPerPurchase { get; init; }

    /// <summary>
    /// +148: the <see cref="Key"/> of the entry a player must have first (a Tank Factory needs
    /// the Barracks, a Highlander the Armory); 0 for none. Many entries name only their own
    /// civilization here.
    /// </summary>
    public int PrerequisiteKey { get; init; }

    /// <summary>
    /// +284..+304: every object an upgrade turns into <see cref="UpgradeTo"/> (up to six; the
    /// first is <see cref="UpgradeFrom"/>). Empty for entries that are not upgrades.
    /// </summary>
    public IReadOnlyList<int> UpgradeSources { get; init; } = Array.Empty<int>();

    /// <summary>
    /// +196: for an ability or a Classified Project, its row of <c>db/dbcalamity.dat</c> (how
    /// long it lasts, how far it reaches, what Power it costs); 0 for none.
    /// </summary>
    public int CalamityId { get; init; }

    /// <summary>
    /// +266: when someone employs it, every player is told ("[%s] has employed %s", string 7498):
    /// the Classified Projects and most civilization powers. Empires_DMW.exe reads the byte into
    /// bit 7 of the entry's flags (0x671d68) and tests it where a power is used (0x49f78f).
    /// </summary>
    public bool Announced { get; init; }

    /// <summary>
    /// +200: the key that presses the entry's button, as a DirectInput key code (48 is B for the
    /// Barracks, 37 is K for the Knight); 0 for none. Each entry carries its own, so the build,
    /// train, research and ability buttons all have one. Empires_DMW.exe keeps it at +0x134 of
    /// the entry (0x671d68) and adds the key, alone and with Shift, for every button on the bar
    /// (0x76c3xx).
    /// </summary>
    public int HotkeyKey { get; init; }

    /// <summary>
    /// +220: which set of keys the entry's key belongs to (1 soldiers' orders, 2 a citizen's,
    /// 3 the town centre's, 5 the barracks', 17 the abilities...): one key letter means one thing
    /// within a set. -1 when the entry has no key. The exe keeps it at +0xb4 and only takes keys
    /// whose set is below 18 and whose code is below 256.
    /// </summary>
    public int HotkeyGroup { get; init; } = -1;

    /// <summary>
    /// +224: the <see cref="Key"/> of the entry whose key this one uses on the Customize Hotkeys
    /// screen and in a match: every nation's Barracks names "HOTKEY - Barracks", a Mary Rose its
    /// first warship. -1 or a number no entry has when it stands for itself. Empires_DMW.exe
    /// keeps it at +0x138, follows the chain to its end for the key's name (0x671d32), and lists
    /// only entries whose link leads nowhere (0x66e3ee).
    /// </summary>
    public int HotkeyShares { get; init; } = -1;

    /// <summary>
    /// +228: the string of the command's name on the Customize Hotkeys screen ("Barracks" for
    /// "HOTKEY - Barracks"); 0 or less uses <see cref="TechEntry.NameStringId"/> (exe +0x13c, 0x66e3ee).
    /// </summary>
    public int HotkeyNameStringId { get; init; }

    /// <summary>
    /// The nations that have the entry, one bit per civilization number: China 3, Korea 4, the
    /// Franks 5, the United Kingdom 6, Germany 7, Russia 8, France 9, England 10, the USA 11.
    /// Bytes 315 to 323 give the nations one by one, byte 312 all of them; numbers 1 and 2 are
    /// never set (Empires_DMW.exe 0x671d68). The Customize Hotkeys screen lists a nation's
    /// commands by it (0x66e3ee).
    /// </summary>
    public int NationMask { get; init; }

    /// <summary>True when the entry belongs to the nation with the civilization number (see <see cref="NationMask"/>).</summary>
    public bool IsFor(int civilization) => civilization is >= 0 and < 31 && (NationMask & (1 << civilization)) != 0;
}

/// <summary>
/// Reads <c>db/dbtechtree.dat</c>.
/// <para>
/// Layout: one block per epoch until the end of the file. A block is a count N followed by N + 1
/// entries, the first being the epoch itself. An entry is a 100-byte name, 336 bytes of values,
/// a counted list of object ids that can produce it and a second counted list of numbers.
/// </para>
/// </summary>
public static class TechTreeTable
{
    private const int NameSize = 100;
    private const int FixedSize = 436;
    private const int IdOffset = 100;
    private const int WoodOffset = 124;
    private const int StoneOffset = 128;
    private const int FoodOffset = 140;
    private const int GoldOffset = 132;
    private const int BuildTimeOffset = 144;
    private const int ObjectIdOffset = 164;
    private const int KindOffset = 180;
    private const int ButtonOffset = 168;
    private const int NameStringOffset = 176;
    private const int EpochOffset = 108;
    private const int LastEpochOffset = 112;
    private const int KeyOffset = 104;
    private const int UpgradeFromOffset = 284;
    private const int UpgradeToOffset = 308;
    private const int HelpStringOffset = 240;
    private const int UsesOffset = 212;
    private const int PrerequisiteOffset = 148;
    private const int CalamityOffset = 196;
    private const int AnnouncedOffset = 266;
    private const int HotkeyKeyOffset = 200;
    private const int HotkeyGroupOffset = 220;
    private const int HotkeySharesOffset = 224;
    private const int HotkeyNameOffset = 228;
    private const int AllNationsOffset = 312;

    // Nation n (3 to 11) has its byte at 312 + n.
    private const int NationByteBase = 312;
    private const int FirstNation = 3;
    private const int LastNation = 11;
    private const int HotkeyGroupCount = 18;
    private const int HotkeyKeyCount = 256;
    private const int UpgradeSourceCount = 6;
    private const int MaxListLength = 4096;

    /// <summary>Reads every entry in file order.</summary>
    /// <exception cref="InvalidDataException">The table is damaged.</exception>
    public static IReadOnlyList<TechEntry> Read(ReadOnlySpan<byte> data)
    {
        var entries = new List<TechEntry>();
        int position = 0;
        int epochIndex = 0;
        while (position < data.Length)
        {
            int count = ReadInt(data, ref position);
            if (count < 0 || count > 65536)
            {
                throw new InvalidDataException("Tech tree has an invalid entry count.");
            }

            for (int i = 0; i <= count; i++)
            {
                if (position + (long)FixedSize > data.Length)
                {
                    throw new InvalidDataException("Tech tree ended early.");
                }

                ReadOnlySpan<byte> record = data.Slice(position, FixedSize);
                position += FixedSize;
                int[] builtBy = ReadList(data, ref position);
                int[] extra = ReadList(data, ref position);
                int hotkey = BinaryPrimitives.ReadInt32LittleEndian(record[HotkeyKeyOffset..]);
                int hotkeyGroup = BinaryPrimitives.ReadInt32LittleEndian(record[HotkeyGroupOffset..]);
                bool hasHotkey = hotkey is > 0 and < HotkeyKeyCount && hotkeyGroup is >= 0 and < HotkeyGroupCount;
                entries.Add(new TechEntry(
                    BinaryPrimitives.ReadInt32LittleEndian(record[IdOffset..]),
                    ReadText(record[..NameSize]),
                    (TechKind)BinaryPrimitives.ReadInt32LittleEndian(record[KindOffset..]),
                    epochIndex,
                    BinaryPrimitives.ReadInt32LittleEndian(record[ObjectIdOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[WoodOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[StoneOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[FoodOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[GoldOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[BuildTimeOffset..]),
                    builtBy,
                    extra,
                    BinaryPrimitives.ReadInt32LittleEndian(record[ButtonOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[NameStringOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[EpochOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(record[LastEpochOffset..]))
                {
                    Key = BinaryPrimitives.ReadInt32LittleEndian(record[KeyOffset..]),
                    UpgradeFrom = BinaryPrimitives.ReadInt32LittleEndian(record[UpgradeFromOffset..]),
                    UpgradeTo = BinaryPrimitives.ReadInt32LittleEndian(record[UpgradeToOffset..]),
                    UsesPerPurchase = BinaryPrimitives.ReadInt32LittleEndian(record[UsesOffset..]),
                    HelpStringId = BinaryPrimitives.ReadInt32LittleEndian(record[HelpStringOffset..]),
                    PrerequisiteKey = BinaryPrimitives.ReadInt32LittleEndian(record[PrerequisiteOffset..]),
                    UpgradeSources = ReadSources(record),
                    CalamityId = BinaryPrimitives.ReadInt32LittleEndian(record[CalamityOffset..]),
                    Announced = record[AnnouncedOffset] == 1,
                    HotkeyKey = hasHotkey ? hotkey : 0,
                    HotkeyGroup = hasHotkey ? hotkeyGroup : -1,
                    HotkeyShares = BinaryPrimitives.ReadInt32LittleEndian(record[HotkeySharesOffset..]),
                    HotkeyNameStringId = BinaryPrimitives.ReadInt32LittleEndian(record[HotkeyNameOffset..]),
                    NationMask = ReadNations(record),
                });
            }

            epochIndex++;
        }

        return entries;
    }

    /// <summary>The nation bits: byte 312 for all nations, else bytes 315 to 323 for the nations 3 to 11.</summary>
    private static int ReadNations(ReadOnlySpan<byte> record)
    {
        bool all = record[AllNationsOffset] != 0;
        int mask = 0;
        for (int nation = FirstNation; nation <= LastNation; nation++)
        {
            if (all || record[NationByteBase + nation] != 0)
            {
                mask |= 1 << nation;
            }
        }

        return mask;
    }

    private static int[] ReadSources(ReadOnlySpan<byte> record)
    {
        var sources = new List<int>(UpgradeSourceCount);
        for (int i = 0; i < UpgradeSourceCount; i++)
        {
            int id = BinaryPrimitives.ReadInt32LittleEndian(record[(UpgradeFromOffset + (i * 4))..]);
            if (id > 0 && !sources.Contains(id))
            {
                sources.Add(id);
            }
        }

        return sources.ToArray();
    }

    private static int[] ReadList(ReadOnlySpan<byte> data, ref int position)
    {
        int length = ReadInt(data, ref position);
        if (length < 0 || length > MaxListLength || position + ((long)length * 4) > data.Length)
        {
            throw new InvalidDataException("Tech tree has an invalid list.");
        }

        var values = new int[length];
        for (int i = 0; i < length; i++)
        {
            values[i] = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
            position += 4;
        }

        return values;
    }

    private static int ReadInt(ReadOnlySpan<byte> data, ref int position)
    {
        if (position + 4 > data.Length)
        {
            throw new InvalidDataException("Tech tree ended early.");
        }

        int value = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
        position += 4;
        return value;
    }

    private static string ReadText(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }
}
