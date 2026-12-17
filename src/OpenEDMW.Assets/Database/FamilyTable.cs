using System.Buffers.Binary;

namespace OpenEDMW.Assets.Database;

/// <summary>
/// Reads the family damage table from <c>db/dbfamily.dat</c> (fixed records of 412 bytes).
/// <para>
/// Each record is one family of objects (Tank, Building, Aircraft, ...): its name, its text id, its
/// id, then one percent per weapon class saying how much of an attack of that class the family
/// takes. A weapon class is the column an object names at dbobjects +228 (4 tanks, 7 anti-aircraft
/// guns, 31 bombers, 41 fighters, 55 artillery). 0 means that weapon cannot hurt the family at all:
/// the Aircraft row is 0 for every class but anti-aircraft guns, fighters, riflemen and a few others.
/// </para>
/// </summary>
public static class FamilyTable
{
    /// <summary>Size of one record in bytes.</summary>
    public const int RecordSize = 412;

    private const int FirstPercentOffset = 108;

    /// <summary>Number of weapon-class columns in each record.</summary>
    public const int WeaponClassCount = (RecordSize - FirstPercentOffset) / 4;

    /// <summary>
    /// The damage percents, indexed [family id, weapon class]. Families are placed by the id stored in
    /// each record (which equals its position in every known copy of the table).
    /// </summary>
    /// <exception cref="InvalidDataException">The table does not have the expected record size.</exception>
    public static int[,] ReadDamagePercent(byte[] data)
    {
        DbTable table = DbTable.Read("dbfamily", data);
        if (table.RecordSize != RecordSize)
        {
            throw new InvalidDataException($"dbfamily has records of {table.RecordSize} bytes; expected {RecordSize}.");
        }

        var percent = new int[table.RecordCount, WeaponClassCount];
        for (int index = 0; index < table.RecordCount; index++)
        {
            ReadOnlySpan<byte> bytes = table.GetRecord(index).Data;
            int family = BinaryPrimitives.ReadInt32LittleEndian(bytes[104..]);
            if (family < 0 || family >= table.RecordCount)
            {
                family = index;
            }

            for (int weapon = 0; weapon < WeaponClassCount; weapon++)
            {
                percent[family, weapon] = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(bytes[(FirstPercentOffset + (weapon * 4))..]));
            }
        }

        return percent;
    }
}

/// <summary>
/// Reads <c>db/dbweapontohit.dat</c>: one record for each kind of damage a defender deals itself
/// (shock, arrow, pierce, gun, laser, missile), holding the percent of an attack of each of those
/// kinds that gets through to it.
/// </summary>
public static class WeaponToHitTable
{
    /// <summary>Kinds of damage in the table.</summary>
    public const int DamageTypeCount = 6;

    private const int TypeOffset = 104;
    private const int FirstPercentOffset = 108;

    /// <summary>Percent by the defender's kind (first index) and the attack's kind (second).</summary>
    /// <exception cref="InvalidDataException">The records are too short to hold the percents.</exception>
    public static int[,] Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbweapontohit", data);
        if (table.RecordSize < FirstPercentOffset + (DamageTypeCount * 4))
        {
            throw new InvalidDataException($"dbweapontohit has records of {table.RecordSize} bytes; too short.");
        }

        var percent = new int[DamageTypeCount, DamageTypeCount];
        for (int defender = 0; defender < DamageTypeCount; defender++)
        {
            for (int attack = 0; attack < DamageTypeCount; attack++)
            {
                percent[defender, attack] = 100;
            }
        }

        for (int index = 0; index < table.RecordCount; index++)
        {
            ReadOnlySpan<byte> bytes = table.GetRecord(index).Data;
            int defender = BinaryPrimitives.ReadInt32LittleEndian(bytes[TypeOffset..]);
            if (defender < 0 || defender >= DamageTypeCount)
            {
                continue;
            }

            for (int attack = 0; attack < DamageTypeCount; attack++)
            {
                percent[defender, attack] = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(bytes[(FirstPercentOffset + (attack * 4))..]));
            }
        }

        return percent;
    }
}
