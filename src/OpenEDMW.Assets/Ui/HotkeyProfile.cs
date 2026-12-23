using OpenEDMW.Assets.Database;

namespace OpenEDMW.Assets.Ui;

/// <summary>
/// A key and the keys held with it, as the Customize Hotkeys screen keeps them: the key as a
/// DirectInput code and one bit for each of Shift (1), Ctrl (2) and Alt (4) (Empires_DMW.exe
/// 0x777444 and the tip text at 0x77779f, which names them in that order).
/// </summary>
/// <param name="Key">The key, as a DirectInput code; 0 or less for none.</param>
/// <param name="Held">The keys held with it: <see cref="Shift"/>, <see cref="Control"/> and <see cref="Alt"/>.</param>
public readonly record struct HotkeyBinding(int Key, int Held = 0)
{
    /// <summary>Bit of a held Shift key.</summary>
    public const int Shift = 1;

    /// <summary>Bit of a held Ctrl key.</summary>
    public const int Control = 2;

    /// <summary>Bit of a held Alt key.</summary>
    public const int Alt = 4;

    /// <summary>True when there is no key.</summary>
    public bool IsNone => Key <= 0;

    /// <summary>True when Shift is held with the key.</summary>
    public bool WithShift => (Held & Shift) != 0;

    /// <summary>True when Ctrl is held with the key.</summary>
    public bool WithControl => (Held & Control) != 0;

    /// <summary>True when Alt is held with the key.</summary>
    public bool WithAlt => (Held & Alt) != 0;

    /// <summary>The bits of the held keys of a table row, from their DirectInput codes (224 Ctrl, 225 Shift, 226 Alt).</summary>
    public static int HeldOf(IEnumerable<int> modifiers)
    {
        int held = 0;
        foreach (int modifier in modifiers)
        {
            held |= modifier switch
            {
                UiHotkey.Shift => Shift,
                UiHotkey.Control => Control,
                UiHotkey.Alt => Alt,
                _ => 0,
            };
        }

        return held;
    }

    /// <summary>The key of a row of <c>db/dbuihotkey.dat</c>.</summary>
    public static HotkeyBinding Of(UiHotkey row) => new(row.Key, HeldOf(row.Modifiers));
}

/// <summary>One command of the Customize Hotkeys screen.</summary>
/// <param name="Name">
/// Its name in the profile: the row name of a key that works everywhere ("Citizen Select"), or
/// <c>#</c> and the <see cref="TechEntry.Key"/> of a technology entry ("#14900" for the Barracks).
/// </param>
/// <param name="Group">The set of keys it belongs to (0 to 17; see <see cref="HotkeyProfile"/>).</param>
/// <param name="TextId">The string of its name on the screen.</param>
/// <param name="Default">Its key before the player changes anything.</param>
/// <param name="Place">Where a key that works everywhere stands in the table; technology entries have <see cref="int.MaxValue"/>.</param>
public sealed record HotkeyCommand(string Name, int Group, int TextId, HotkeyBinding Default, int Place);

/// <summary>A command with its key as the profile has it now.</summary>
/// <param name="Command">The command.</param>
/// <param name="Key">Its key.</param>
/// <param name="Valid">
/// False when another command took its key: the screen shows it in red and it does nothing in a
/// match until it gets a key of its own again.
/// </param>
public readonly record struct HotkeyState(HotkeyCommand Command, HotkeyBinding Key, bool Valid);

/// <summary>
/// The keys of every command for every nation, as the original's Customize Hotkeys screen edits
/// them (Empires_DMW.exe, the 0xa30-byte hot key data at 0x7770e2: 12 nations by 18 sets, each
/// a map from the command's name to its key).
/// <para>
/// The 18 sets are the screen's groups (strings 27975 to 27992): 0 Global Commands, 1 Unit
/// Commands, 2 Citizen Commands, 3 Town Center, 4 House, 5 Barracks, 6 Stable, 7 Siege Factory,
/// 8 Tank Factory, 9 Dock, 10 Airport, 11 Granary/Farm, 12 Temple, 13 Aircraft Commands, 14 Wall,
/// 15 Tower, 16 Fortress, 17 Special Actions. The keys that work everywhere
/// (<c>db/dbuihotkey.dat</c>, the ones the player may change) are in every nation (0x777dd1);
/// a technology entry with a key is in the nations its <see cref="TechEntry.NationMask"/> names,
/// unless it uses another entry's key (<see cref="TechEntry.HotkeyShares"/>; 0x66e3ee).
/// </para>
/// <para>
/// Sets 0, 1, 2 and 17 are shared: a key given there is given to the same command in every
/// nation (0x777332), and a clash there is looked for in every nation (0x7779e7). A key in a
/// building's set clashes with the same set of that nation and with the global keys; unit
/// commands and special actions clash with each other; a global key clashes with every set
/// (0x777960, 0x754e0a). The command that loses its key is "invalidated": it stays in the list in
/// red and does nothing until it gets another (0x754cb3, 0x7778fd).
/// </para>
/// </summary>
public sealed class HotkeyProfile
{
    /// <summary>How many sets of keys there are.</summary>
    public const int GroupCount = 18;

    /// <summary>How many nation numbers the profile keeps (0 to 11; the nations are 3 to 11).</summary>
    public const int NationCount = 12;

    /// <summary>The keys that work everywhere.</summary>
    public const int GlobalGroup = 0;

    /// <summary>The orders of soldiers.</summary>
    public const int UnitGroup = 1;

    /// <summary>The orders and buildings of citizens.</summary>
    public const int CitizenGroup = 2;

    /// <summary>The abilities of units.</summary>
    public const int SpecialGroup = 17;

    /// <summary>The DirectInput code of the Tab key; Alt+Tab is never taken (0x754cb3).</summary>
    public const int TabKey = 15;

    private const char TechMark = '#';

    private readonly Dictionary<string, Slot>[,] _slots;
    private readonly HashSet<HotkeyBinding> _reserved;
    private readonly Dictionary<int, TechEntry> _techsByKey;

    private HotkeyProfile(Dictionary<string, Slot>[,] slots, HashSet<HotkeyBinding> reserved, Dictionary<int, TechEntry> techsByKey)
    {
        _slots = slots;
        _reserved = reserved;
        _techsByKey = techsByKey;
    }

    /// <summary>
    /// Builds the profile with every command at its default key.
    /// </summary>
    /// <param name="techs">The technology table.</param>
    /// <param name="rows">The rows of <c>db/dbuihotkey.dat</c>.</param>
    /// <param name="reserved">
    /// Keys this program keeps for itself (F2 switches the graphics); commands whose default is
    /// one of them start without a key, and the player cannot give them.
    /// </param>
    public static HotkeyProfile Build(IEnumerable<TechEntry> techs, IEnumerable<UiHotkey> rows, IEnumerable<HotkeyBinding>? reserved = null)
    {
        var slots = new Dictionary<string, Slot>[NationCount, GroupCount];
        for (int nation = 0; nation < NationCount; nation++)
        {
            for (int group = 0; group < GroupCount; group++)
            {
                slots[nation, group] = new Dictionary<string, Slot>(StringComparer.Ordinal);
            }
        }

        var taken = new HashSet<HotkeyBinding>(reserved ?? Array.Empty<HotkeyBinding>());
        var fixedKeys = new HashSet<HotkeyBinding>(taken);
        foreach (UiHotkey row in rows)
        {
            if (row.Fixed)
            {
                if (row.Key > 0)
                {
                    fixedKeys.Add(HotkeyBinding.Of(row));
                }

                continue;
            }

            // A row without a key (Toggle Tech Tree) is not on the screen (0x777444).
            if (row.Key < 0 || row.Group is < 0 or >= GroupCount)
            {
                continue;
            }

            HotkeyBinding key = HotkeyBinding.Of(row);
            if (taken.Contains(key))
            {
                key = default;
            }

            var command = new HotkeyCommand(row.Name, row.Group, row.TextId, key, row.Place);
            for (int nation = 0; nation < NationCount; nation++)
            {
                slots[nation, row.Group][row.Name] = new Slot(command);
            }
        }

        var byKey = new Dictionary<int, TechEntry>();
        var listed = new List<TechEntry>();
        foreach (TechEntry entry in techs)
        {
            byKey.TryAdd(entry.Key, entry);
            listed.Add(entry);
        }

        foreach (TechEntry entry in listed)
        {
            if (entry.HotkeyGroup is < 0 or >= GroupCount || byKey.ContainsKey(entry.HotkeyShares) && entry.HotkeyShares != entry.Key)
            {
                continue;
            }

            string name = TechName(entry.Key);
            HotkeyBinding key = new(entry.HotkeyKey);
            if (taken.Contains(key))
            {
                key = default;
            }

            var command = new HotkeyCommand(name, entry.HotkeyGroup, entry.HotkeyNameStringId > 0 ? entry.HotkeyNameStringId : entry.NameStringId, key, int.MaxValue);
            for (int nation = 0; nation < NationCount; nation++)
            {
                if (entry.IsFor(nation))
                {
                    slots[nation, entry.HotkeyGroup][name] = new Slot(command);
                }
            }
        }

        return new HotkeyProfile(slots, fixedKeys, byKey);
    }

    /// <summary>A copy to edit; the copy shares nothing that changes with this profile.</summary>
    public HotkeyProfile Copy()
    {
        var slots = new Dictionary<string, Slot>[NationCount, GroupCount];
        for (int nation = 0; nation < NationCount; nation++)
        {
            for (int group = 0; group < GroupCount; group++)
            {
                var copy = new Dictionary<string, Slot>(_slots[nation, group].Count, StringComparer.Ordinal);
                foreach ((string name, Slot slot) in _slots[nation, group])
                {
                    copy[name] = slot with { };
                }

                slots[nation, group] = copy;
            }
        }

        return new HotkeyProfile(slots, _reserved, _techsByKey);
    }

    /// <summary>Puts every command back to its default key ("Reset Defaults").</summary>
    public void Reset()
    {
        foreach (Dictionary<string, Slot> set in _slots)
        {
            foreach (Slot slot in set.Values)
            {
                slot.Key = slot.Command.Default;
                slot.Valid = true;
            }
        }
    }

    /// <summary>The profile's name of a technology entry's command (the entry at the end of its <see cref="TechEntry.HotkeyShares"/> chain).</summary>
    public string NameOf(TechEntry entry)
    {
        TechEntry root = entry;
        var seen = new HashSet<int> { root.Key };
        while (_techsByKey.TryGetValue(root.HotkeyShares, out TechEntry? next) && seen.Add(next.Key))
        {
            root = next;
        }

        return TechName(root.Key);
    }

    /// <summary>
    /// The key of a technology entry's button for a nation in a match: the key of the command it
    /// stands for, in the entry's own set (0x76c3xx calls 0x7778fd with the entry's set and the
    /// name 0x671d32 finds). False when it has none, or lost it to another command.
    /// </summary>
    public bool TryGetKey(int nation, TechEntry entry, out HotkeyBinding key)
    {
        key = default;
        return entry.HotkeyGroup is >= 0 and < GroupCount && TryGetKey(nation, entry.HotkeyGroup, NameOf(entry), out key);
    }

    /// <summary>The key of a command for a nation; false when it has none, or lost it to another command.</summary>
    public bool TryGetKey(int nation, int group, string name, out HotkeyBinding key)
    {
        key = default;
        if (!InRange(nation, group) || !_slots[nation, group].TryGetValue(name, out Slot? slot) || !slot.Valid || slot.Key.IsNone)
        {
            return false;
        }

        key = slot.Key;
        return true;
    }

    /// <summary>The commands of a set for a nation, in no particular order (the screen sorts them).</summary>
    public IReadOnlyList<HotkeyState> Commands(int nation, int group)
    {
        if (!InRange(nation, group))
        {
            return Array.Empty<HotkeyState>();
        }

        var states = new List<HotkeyState>(_slots[nation, group].Count);
        foreach (Slot slot in _slots[nation, group].Values)
        {
            states.Add(new HotkeyState(slot.Command, slot.Key, slot.Valid));
        }

        return states;
    }

    /// <summary>True when a command of the set lost its key: the screen shows the set's name in red (0x777b10).</summary>
    public bool HasInvalid(int nation, int group)
    {
        if (!InRange(nation, group))
        {
            return false;
        }

        foreach (Slot slot in _slots[nation, group].Values)
        {
            if (!slot.Valid)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the player cannot give the key: a key of the table's fixed rows (Esc, the arrow
    /// keys, Enter, F6 to F12...), alone or with the same held keys, or one this program keeps
    /// (0x777b63; the screen says string 10075).
    /// </summary>
    public bool IsReserved(HotkeyBinding key) => _reserved.Contains(new HotkeyBinding(key.Key)) || _reserved.Contains(key);

    /// <summary>
    /// The command that already has the key where giving it to a command of the set would clash,
    /// or null (0x754e0a with 0x777960 and 0x7779e7). The command itself does not count.
    /// </summary>
    public HotkeyCommand? Clash(int nation, int group, string name, HotkeyBinding key)
    {
        if (!InRange(nation, group) || key.IsNone)
        {
            return null;
        }

        if (group == GlobalGroup)
        {
            for (int other = 0; other < NationCount; other++)
            {
                for (int set = 0; set < GroupCount; set++)
                {
                    if (FindHolder(other, set, key, name) is { } holder)
                    {
                        return holder;
                    }
                }
            }

            return null;
        }

        if (group != SpecialGroup && FindIn(nation, group, key, name) is { } same)
        {
            return same;
        }

        if (FindIn(nation, GlobalGroup, key, name) is { } global)
        {
            return global;
        }

        return group switch
        {
            SpecialGroup => FindIn(nation, UnitGroup, key, name),
            UnitGroup => FindIn(nation, SpecialGroup, key, name),
            _ => null,
        };
    }

    /// <summary>
    /// Gives a command a key (0x754cb3). The commands that clashed with its old key get theirs
    /// back; when <paramref name="takeFromOthers"/>, the commands that have the new key where it
    /// clashes lose it. In the shared sets the command gets the key in every nation that has it.
    /// Alt+Tab is never taken.
    /// </summary>
    public void Assign(int nation, int group, string name, HotkeyBinding key, bool takeFromOthers)
    {
        if (!InRange(nation, group) || !_slots[nation, group].TryGetValue(name, out Slot? own) || (key.Key == TabKey && key.WithAlt))
        {
            return;
        }

        if (own.Valid && !own.Key.IsNone)
        {
            MarkClashes(nation, group, own.Key, valid: true);
        }

        if (takeFromOthers)
        {
            MarkClashes(nation, group, key, valid: false);
        }

        if (group == GlobalGroup || IsShared(group))
        {
            for (int other = 0; other < NationCount; other++)
            {
                if (_slots[other, group].TryGetValue(name, out Slot? slot))
                {
                    slot.Key = key;
                    slot.Valid = true;
                }
            }
        }
        else
        {
            own.Key = key;
            own.Valid = true;
        }
    }

    /// <summary>
    /// The commands whose key differs from the default, to keep in the settings: nation, set,
    /// name and the value the original kept in the registry (held keys, the key times 256, and
    /// 65536 while the command has its key; 0x777c81). The global set is kept once, as nation 0.
    /// </summary>
    public IReadOnlyList<(int Nation, int Group, string Name, int Value)> Changes()
    {
        var changes = new List<(int, int, string, int)>();
        for (int nation = 0; nation < NationCount; nation++)
        {
            for (int group = 0; group < GroupCount; group++)
            {
                if (group == GlobalGroup && nation > 0)
                {
                    continue;
                }

                foreach ((string name, Slot slot) in _slots[nation, group])
                {
                    if (slot.Key != slot.Command.Default || !slot.Valid)
                    {
                        changes.Add((nation, group, name, Encode(slot.Key, slot.Valid)));
                    }
                }
            }
        }

        return changes;
    }

    /// <summary>Puts back a change kept by <see cref="Changes"/>; unknown commands are left out.</summary>
    public void Restore(int nation, int group, string name, int value)
    {
        if (!InRange(nation, group))
        {
            return;
        }

        var key = new HotkeyBinding((value >> 8) & 0xff, value & 0xff);
        bool valid = (value & 0xff0000) != 0;
        int first = group == GlobalGroup ? 0 : nation;
        int last = group == GlobalGroup ? NationCount - 1 : nation;
        for (int other = first; other <= last; other++)
        {
            if (_slots[other, group].TryGetValue(name, out Slot? slot))
            {
                slot.Key = key;
                slot.Valid = valid;
            }
        }
    }

    /// <summary>The value kept for a key: held keys, the key times 256, and 65536 while valid.</summary>
    public static int Encode(HotkeyBinding key, bool valid) => (key.Held & 0xff) | ((Math.Max(0, key.Key) & 0xff) << 8) | (valid ? 0x10000 : 0);

    private static string TechName(int key) => TechMark + key.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static bool InRange(int nation, int group) => nation is >= 0 and < NationCount && group is >= 0 and < GroupCount;

    private static bool IsShared(int group) => group is GlobalGroup or UnitGroup or CitizenGroup or SpecialGroup;

    /// <summary>A command of the set with the key, looked for in every nation when the set is shared.</summary>
    private HotkeyCommand? FindIn(int nation, int group, HotkeyBinding key, string except)
    {
        if (!IsShared(group))
        {
            return FindHolder(nation, group, key, except);
        }

        for (int other = 0; other < NationCount; other++)
        {
            if (FindHolder(other, group, key, except) is { } holder)
            {
                return holder;
            }
        }

        return null;
    }

    private HotkeyCommand? FindHolder(int nation, int group, HotkeyBinding key, string except)
    {
        foreach ((string name, Slot slot) in _slots[nation, group])
        {
            if (slot.Valid && slot.Key == key && name != except)
            {
                return slot.Command;
            }
        }

        return null;
    }

    /// <summary>Sets whether the commands with the key keep it, where a key of the set clashes (0x777ec1, 0x777f2e).</summary>
    private void MarkClashes(int nation, int group, HotkeyBinding key, bool valid)
    {
        if (group == GlobalGroup)
        {
            foreach (Dictionary<string, Slot> set in _slots)
            {
                Mark(set, key, valid);
            }

            return;
        }

        MarkSet(nation, GlobalGroup, key, valid);
        MarkSet(nation, group == SpecialGroup ? UnitGroup : group, key, valid);
        if (group == UnitGroup)
        {
            MarkSet(nation, SpecialGroup, key, valid);
        }
    }

    private void MarkSet(int nation, int group, HotkeyBinding key, bool valid)
    {
        if (!IsShared(group))
        {
            Mark(_slots[nation, group], key, valid);
            return;
        }

        for (int other = 0; other < NationCount; other++)
        {
            Mark(_slots[other, group], key, valid);
        }
    }

    private static void Mark(Dictionary<string, Slot> set, HotkeyBinding key, bool valid)
    {
        foreach (Slot slot in set.Values)
        {
            if (slot.Key == key)
            {
                slot.Valid = valid;
            }
        }
    }

    private sealed record Slot(HotkeyCommand Command)
    {
        public HotkeyBinding Key { get; set; } = Command.Default;

        public bool Valid { get; set; } = true;
    }
}
