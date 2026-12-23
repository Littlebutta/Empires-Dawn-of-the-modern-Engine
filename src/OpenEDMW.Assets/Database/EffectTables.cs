using System.Buffers.Binary;

namespace OpenEDMW.Assets.Database;

/// <summary>What an area effect does to the units around its owner (<c>dbareaeffect</c>, +108).</summary>
public enum AreaEffectKind
{
    /// <summary>Not one of the kinds read here.</summary>
    Other = 0,

    /// <summary>Gives hit points back: so many every interval, inside the radius.</summary>
    Heal = 1,

    /// <summary>
    /// Morale from a building: friendly units inside the radius take less battle damage
    /// (American houses; the Capitol of the original's forerunner).
    /// </summary>
    BuildingMorale = 5,

    /// <summary>Morale from a unit: the same, around a Sergeant, a Drummer Boy or a hero.</summary>
    UnitMorale = 6,

    /// <summary>Gives Power back to the units around: so much every interval (English houses, the supply wagon).</summary>
    Resupply = 9,

    /// <summary>Slows the units under a storm (the Monsoon's rain).</summary>
    Weather = 10,

    /// <summary>Finds stealthy units inside the radius ("Detects stealthy units").</summary>
    Detection = 12,

    /// <summary>
    /// The owner itself is stealthy: only the units of its unit set that come inside the radius
    /// see it (and detectors). With no radius, only detectors do.
    /// </summary>
    SelfCloak = 13,

    /// <summary>Makes the units around move faster (the Drummer Boy).</summary>
    Speed = 14,
}

/// <summary>One row of <c>db/dbareaeffect.dat</c>.</summary>
/// <param name="Index">Row number; objects name their effects by it (dbobjects +764..+792).</param>
/// <param name="Name">The table's own name for the row ("Q Ambulance Healing").</param>
/// <param name="Kind">+108.</param>
/// <param name="UnitSet">+120: row of the unit set table that says whom it works on; 0 for everybody.</param>
/// <param name="Amount">+140: hit points for a healing effect.</param>
/// <param name="IntervalMilliseconds">+144: how often the amount is given.</param>
/// <param name="Radius">+156: reach in tiles.</param>
/// <param name="Factor">+164: the multiplier of speed effects (1.5 for the Drummer Boy, 0.25 under rain).</param>
public sealed record AreaEffect(int Index, string Name, AreaEffectKind Kind, int UnitSet, int Amount, int IntervalMilliseconds, float Radius, float Factor)
{
    /// <summary>+136: the strength of a morale effect in levels (2 for a house, a Sergeant or a hero; 4 for the Capitol).</summary>
    public int Level { get; init; }
}

/// <summary>Reads <c>db/dbareaeffect.dat</c>: healing, morale, cloaking and speed effects that buildings and units spread around them.</summary>
public static class AreaEffectTable
{
    private const int KindOffset = 108;
    private const int UnitSetOffset = 120;
    private const int LevelOffset = 136;
    private const int AmountOffset = 140;
    private const int IntervalOffset = 144;
    private const int RadiusOffset = 156;
    private const int FactorOffset = 164;

    /// <summary>The rows by index; rows with no name are left out.</summary>
    /// <exception cref="InvalidDataException">The records are too short.</exception>
    public static IReadOnlyDictionary<int, AreaEffect> Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbareaeffect", data);
        if (table.RecordSize < FactorOffset + 4)
        {
            throw new InvalidDataException($"dbareaeffect has records of {table.RecordSize} bytes; too short.");
        }

        var rows = new Dictionary<int, AreaEffect>();
        for (int index = 0; index < table.RecordCount; index++)
        {
            DbRecord record = table.GetRecord(index);
            if (record.Name.Length == 0)
            {
                continue;
            }

            int kind = record.GetInt32(KindOffset);
            float radius = record.GetSingle(RadiusOffset);
            float factor = record.GetSingle(FactorOffset);
            rows[index] = new AreaEffect(
                index,
                record.Name,
                Enum.IsDefined(typeof(AreaEffectKind), kind) ? (AreaEffectKind)kind : AreaEffectKind.Other,
                record.GetInt32(UnitSetOffset),
                Math.Clamp(record.GetInt32(AmountOffset), 0, 100000),
                Math.Clamp(record.GetInt32(IntervalOffset), 0, 3600000),
                float.IsFinite(radius) ? Math.Clamp(radius, 0f, 100f) : 0f,
                float.IsFinite(factor) ? Math.Clamp(factor, 0f, 100f) : 0f)
            {
                Level = Math.Clamp(record.GetInt32(LevelOffset), 0, 100000),
            };
        }

        return rows;
    }
}

/// <summary>
/// Reads <c>db/dbunitset.dat</c>: named groups of units that effects and abilities work on. A row
/// lists object families (+108, 15 slots), single objects (+168, 15 slots), other sets it takes
/// in (+228, 5 slots) and sets it leaves out (+248, 5 slots); -1 marks an empty slot. A row that
/// names nothing to take in means every unit but those it leaves out.
/// </summary>
public sealed class UnitSetTable
{
    private const int FamilyOffset = 108;
    private const int ObjectOffset = 168;
    private const int IncludeOffset = 228;
    private const int ExcludeOffset = 248;
    private const int WideSlots = 15;
    private const int SetSlots = 5;
    private const int MaxDepth = 8;

    private readonly Dictionary<int, (int[] Families, int[] Objects, int[] Includes, int[] Excludes)> _rows = new();

    private UnitSetTable()
    {
    }

    /// <summary>How many rows were read.</summary>
    public int Count => _rows.Count;

    /// <summary>True when the table has a row for the set.</summary>
    public bool Has(int set) => _rows.ContainsKey(set);

    /// <summary>Reads the table.</summary>
    /// <exception cref="InvalidDataException">The records are too short.</exception>
    public static UnitSetTable Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbunitset", data);
        if (table.RecordSize < ExcludeOffset + (SetSlots * 4))
        {
            throw new InvalidDataException($"dbunitset has records of {table.RecordSize} bytes; too short.");
        }

        var sets = new UnitSetTable();
        for (int index = 0; index < table.RecordCount; index++)
        {
            DbRecord record = table.GetRecord(index);
            if (record.Name.Length == 0)
            {
                continue;
            }

            sets._rows[index] = (
                Slots(record, FamilyOffset, WideSlots),
                Slots(record, ObjectOffset, WideSlots),
                Slots(record, IncludeOffset, SetSlots),
                Slots(record, ExcludeOffset, SetSlots));
        }

        return sets;
    }

    /// <summary>
    /// True when an object of a family belongs to a set. Set 0, and a set the table does not
    /// have, hold every unit.
    /// </summary>
    public bool Contains(int set, int familyId, int objectId) => Contains(set, familyId, objectId, 0);

    private bool Contains(int set, int familyId, int objectId, int depth)
    {
        if (set <= 0 || !_rows.TryGetValue(set, out (int[] Families, int[] Objects, int[] Includes, int[] Excludes) row))
        {
            return depth == 0;
        }

        if (depth >= MaxDepth)
        {
            return false;
        }

        foreach (int left in row.Excludes)
        {
            if (Contains(left, familyId, objectId, depth + 1))
            {
                return false;
            }
        }

        if (row.Families.Length == 0 && row.Objects.Length == 0 && row.Includes.Length == 0)
        {
            return true;
        }

        if (Array.IndexOf(row.Families, familyId) >= 0 || Array.IndexOf(row.Objects, objectId) >= 0)
        {
            return true;
        }

        foreach (int taken in row.Includes)
        {
            if (Contains(taken, familyId, objectId, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static int[] Slots(DbRecord record, int offset, int count)
    {
        var values = new List<int>(count);
        for (int slot = 0; slot < count; slot++)
        {
            int value = record.GetInt32(offset + (slot * 4));
            if (value > 0)
            {
                values.Add(value);
            }
        }

        return values.ToArray();
    }
}

/// <summary>One row of <c>db/dbspecialunittable.dat</c>: the numbers of a unit's special form (dug in, behind a pavise, set up to fire high).</summary>
/// <param name="Index">Row number; objects name it at dbobjects +1092.</param>
/// <param name="Name">The table's own name ("Q Infantry Entrenchment").</param>
/// <param name="Share">+108: for the forms that give cover, the share of damage kept off (0.25 dug in, 0.5 sandbags, 0.99 pavise).</param>
/// <param name="EnterMilliseconds">+120: time to take the form.</param>
/// <param name="LeaveMilliseconds">+124: time to leave it; 0 where the table gives none.</param>
public sealed record SpecialUnit(int Index, string Name, float Share, int EnterMilliseconds, int LeaveMilliseconds)
{
    /// <summary>+112: a second number (the Longswordsman's raised shield: 0.25 more harm from blows; the Commando: 0.5).</summary>
    public float Second { get; init; }

    /// <summary>+116: a third number (the Commando: 30).</summary>
    public float Third { get; init; }

    /// <summary>+128: a count (French aircraft: 2 crew in a fighter, 4 in a bomber).</summary>
    public int Count { get; init; }
}

/// <summary>Reads <c>db/dbspecialunittable.dat</c>.</summary>
public static class SpecialUnitTable
{
    private static float Finite(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 100000f) : 0f;

    private const int ShareOffset = 108;
    private const int EnterOffset = 120;
    private const int LeaveOffset = 124;

    /// <summary>The rows by index.</summary>
    /// <exception cref="InvalidDataException">The records are too short.</exception>
    public static IReadOnlyDictionary<int, SpecialUnit> Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbspecialunittable", data);
        if (table.RecordSize < LeaveOffset + 4)
        {
            throw new InvalidDataException($"dbspecialunittable has records of {table.RecordSize} bytes; too short.");
        }

        var rows = new Dictionary<int, SpecialUnit>();
        for (int index = 0; index < table.RecordCount; index++)
        {
            DbRecord record = table.GetRecord(index);
            if (record.Name.Length == 0)
            {
                continue;
            }

            float share = record.GetSingle(ShareOffset);
            rows[index] = new SpecialUnit(
                index,
                record.Name,
                float.IsFinite(share) ? Math.Clamp(share, 0f, 100f) : 0f,
                Math.Clamp(record.GetInt32(EnterOffset), 0, 3600000),
                Math.Clamp(record.GetInt32(LeaveOffset), 0, 3600000))
            {
                Second = Finite(record.GetSingle(112)),
                Third = Finite(record.GetSingle(116)),
                Count = table.RecordSize >= 132 ? Math.Clamp(record.GetInt32(128), 0, 1000) : 0,
            };
        }

        return rows;
    }
}

/// <summary>
/// One row of <c>db/dbcalamity.dat</c>: the numbers of a unit ability or a Classified Project.
/// Only the columns whose meaning the entries' own help texts bear out are named for what they
/// are; the others keep their place in the row, because what they mean differs from kind to kind.
/// </summary>
/// <param name="Index">Row number; technology entries name their ability by it (+196).</param>
/// <param name="Name">The table's own name for the row ("Q Chokunu Arrow Barrage").</param>
/// <param name="Kind">+132: what sort of ability it is (10 a fire, 16 a cloud, 17 a blow or a spell on units, 19 a bomb...).</param>
/// <param name="First">+100: a number whose meaning depends on the kind (9 shots for a barrage, 20 shells for an artillery barrage).</param>
/// <param name="Second">+104: a second such number (0.2 for the chance a plague spreads).</param>
/// <param name="Third">+108: a third (1.5 for how far a barrage's shots spread).</param>
/// <param name="Range">+120: how far from its user it can be aimed, in tiles; 0 for the reach of the user's weapon.</param>
/// <param name="DurationMilliseconds">+140: how long it lasts.</param>
/// <param name="Radius">+172: how far around its target it works, in tiles.</param>
/// <param name="SpawnObjectId">+176: the object it leaves on the map (a cloud, a storm); 0 or less for none.</param>
/// <param name="Count">+180: a whole number that depends on the kind (100 for a bomb, 300 for a powder keg).</param>
/// <param name="ValueA">+184: another (50 for a Panzerfaust, 70 for a torpedo run, 300 for Whirling Thunder).</param>
/// <param name="ValueB">+188: another (20 for a flaming bolt's damage each time).</param>
/// <param name="ValueC">+192: another (1000 for the milliseconds between a fire's damage).</param>
/// <param name="PowerCost">+224: the Power its user pays.</param>
/// <param name="ProjectileId">+240: the object type of its shot; 0 or less for none.</param>
public sealed record Calamity(
    int Index,
    string Name,
    int Kind,
    float First,
    float Second,
    float Third,
    float Range,
    int DurationMilliseconds,
    float Radius,
    int SpawnObjectId,
    int Count,
    int ValueA,
    int ValueB,
    int ValueC,
    int PowerCost,
    int ProjectileId)
{
    /// <summary>
    /// +208: while it lasts, every player sees how many seconds are left ("Night Operations: 59"
    /// at the top left of the screen) when it is announced. Empires_DMW.exe keeps the byte at
    /// +0x49 of the ability (0x4cf5e3) and lists the countdown when it is set (0x4954fc).
    /// </summary>
    public bool ShowsCountdown { get; init; }
}

/// <summary>Reads <c>db/dbcalamity.dat</c>.</summary>
public static class CalamityTable
{
    private const int FirstOffset = 100;
    private const int SecondOffset = 104;
    private const int ThirdOffset = 108;
    private const int RangeOffset = 120;
    private const int KindOffset = 132;
    private const int DurationOffset = 140;
    private const int RadiusOffset = 172;
    private const int SpawnOffset = 176;
    private const int CountOffset = 180;
    private const int ValueAOffset = 184;
    private const int ValueBOffset = 188;
    private const int ValueCOffset = 192;
    private const int PowerOffset = 224;
    private const int ProjectileOffset = 240;
    private const int CountdownOffset = 208;

    /// <summary>The rows by index; rows with no name are left out.</summary>
    /// <exception cref="InvalidDataException">The records are too short.</exception>
    public static IReadOnlyDictionary<int, Calamity> Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbcalamity", data);
        if (table.RecordSize < ProjectileOffset + 4)
        {
            throw new InvalidDataException($"dbcalamity has records of {table.RecordSize} bytes; too short.");
        }

        static float Number(float value, float most) => float.IsFinite(value) ? Math.Clamp(value, 0f, most) : 0f;

        var rows = new Dictionary<int, Calamity>();
        for (int index = 0; index < table.RecordCount; index++)
        {
            DbRecord record = table.GetRecord(index);
            if (record.Name.Length == 0)
            {
                continue;
            }

            rows[index] = new Calamity(
                index,
                record.Name,
                record.GetInt32(KindOffset),
                Number(record.GetSingle(FirstOffset), 100000f),
                Number(record.GetSingle(SecondOffset), 100000f),
                Number(record.GetSingle(ThirdOffset), 100000f),
                Number(record.GetSingle(RangeOffset), 100f),
                Math.Clamp(record.GetInt32(DurationOffset), 0, 3600000),
                Number(record.GetSingle(RadiusOffset), 100f),
                record.GetInt32(SpawnOffset),
                Math.Clamp(record.GetInt32(CountOffset), 0, 1000000),
                Math.Clamp(record.GetInt32(ValueAOffset), 0, 1000000),
                Math.Clamp(record.GetInt32(ValueBOffset), 0, 1000000),
                Math.Clamp(record.GetInt32(ValueCOffset), 0, 1000000),
                Math.Clamp(record.GetInt32(PowerOffset), 0, 100000),
                record.GetInt32(ProjectileOffset))
            {
                ShowsCountdown = record.Data[CountdownOffset] != 0,
            };
        }

        return rows;
    }
}
