using System.Buffers.Binary;

namespace OpenEDMW.Assets.Database;

/// <summary>
/// One unit, building or other object from <c>db/dbobjects.dat</c>.
/// <para>
/// Only the fields below are mapped. They were identified by comparing well-known units
/// (the family reference and the id are confirmed against other tables; the combat values
/// are consistent across units but have not been checked against the running game yet).
/// </para>
/// </summary>
/// <param name="Id">Object id; equals the record's position in the table.</param>
/// <param name="Name">Internal name, for example "Tnk10 - Sherman V (USA)".</param>
/// <param name="FamilyId">Index into <c>db/dbfamily.dat</c> (Citizen, Tank, Building, ...).</param>
/// <param name="HitPoints">Maximum hit points.</param>
/// <param name="Attack">Base attack strength.</param>
/// <param name="AttackRange">Attack range in tiles.</param>
/// <param name="LineOfSight">Sight radius in tiles.</param>
/// <param name="Speed">Movement speed; 0 for buildings.</param>
/// <param name="ModelScale">Scale applied to the object's model.</param>
/// <param name="NameTextId">Id of the display name in the game's text table.</param>
/// <param name="GraphicId">Index into <c>db/dbgraphics.dat</c> (confirmed by matching names).</param>
public sealed record GameObject(
    int Id,
    string Name,
    int FamilyId,
    int HitPoints,
    int Attack,
    float AttackRange,
    float LineOfSight,
    float Speed,
    float ModelScale,
    int NameTextId,
    int GraphicId)
{
    /// <summary>Seconds from one attack to the next (+140; Cho-ku-nu 0.2, crossbow 3, citizen 2, war elephant 4).</summary>
    public float ReloadSeconds { get; init; }

    /// <summary>Object id of the shot the unit fires (+224; 98 is "PROJ - Arrow"); only used when it fights at range.</summary>
    public int ProjectileId { get; init; }

    /// <summary>
    /// What the object holds or makes on its own (+412): 1 for England's food warehouse, which
    /// makes food by itself, 2 for farm plots, which hold food to gather; 0 for most objects.
    /// </summary>
    public int YieldKind { get; init; }

    /// <summary>
    /// Half the width (+520) and depth (+524) of a building's ground, in tiles: 1 for houses and
    /// towers, 1.5 by 2 for the English food storehouse, 2 for town centres and granaries.
    /// </summary>
    public float FootprintX { get; init; }

    /// <inheritdoc cref="FootprintX"/>
    public float FootprintY { get; init; }

    /// <summary>+712: people a building houses (10 for every nation's house).</summary>
    public int Housing { get; init; }

    /// <summary>1 for objects that fly (aircraft, kites, balloons), at +172.</summary>
    public bool Flies { get; init; }

    /// <summary>Seconds an aircraft can stay up, at +176; 0 for those that need no fuel.</summary>
    public int FuelSeconds { get; init; }

    /// <summary>+964: the type this one turns into with the Change Mode action (a machine gun team and its dug-in form); 0 or its own id when none. Ships name their flagship here.</summary>
    public int ModeChangeId { get; init; }

    /// <summary>The amount that goes with <see cref="YieldKind"/> (+416): 10 food per payment for the warehouse, 90000 food in a farm plot.</summary>
    public float YieldAmount { get; init; }

    /// <summary>True when the object cannot move.</summary>
    public bool IsStationary => Speed <= 0f;
}

/// <summary>Reads the mapped fields of <c>db/dbobjects.dat</c> (fixed records of 1936 bytes).</summary>
public static class GameObjectTable
{
    /// <summary>Size of one record in bytes.</summary>
    public const int RecordSize = 1936;

    private const int FamilyOffset = 104;
    private const int IdOffset = 116;
    private const int HitPointsOffset = 120;
    private const int AttackRangeOffset = 132;
    private const int LineOfSightOffset = 136;
    private const int SpeedOffset = 148;
    private const int ReloadOffset = 140;
    private const int AttackOffset = 196;
    private const int ProjectileOffset = 224;
    private const int YieldKindOffset = 412;
    private const int YieldAmountOffset = 416;
    private const int FootprintXOffset = 520;
    private const int FootprintYOffset = 524;
    private const int HousingOffset = 712;
    private const int FliesOffset = 172;
    private const int FuelOffset = 176;
    private const int ModeChangeOffset = 964;
    private const int ModelScaleOffset = 236;
    private const int NameTextIdOffset = 296;
    private const int GraphicIdOffset = 304;

    /// <summary>Reads every named object. Unused (unnamed) slots are skipped.</summary>
    /// <exception cref="InvalidDataException">The table does not have the expected record size.</exception>
    public static IReadOnlyList<GameObject> Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbobjects", data);
        if (table.RecordSize != RecordSize)
        {
            throw new InvalidDataException(
                $"dbobjects has records of {table.RecordSize} bytes; expected {RecordSize}. This game version is not supported yet.");
        }

        var objects = new List<GameObject>(table.RecordCount);
        for (int index = 0; index < table.RecordCount; index++)
        {
            DbRecord record = table.GetRecord(index);
            string name = record.Name;
            if (name.Length == 0)
            {
                continue;
            }

            ReadOnlySpan<byte> bytes = record.Data;
            objects.Add(new GameObject(
                BinaryPrimitives.ReadInt32LittleEndian(bytes[IdOffset..]),
                name,
                BinaryPrimitives.ReadInt32LittleEndian(bytes[FamilyOffset..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[HitPointsOffset..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[AttackOffset..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[AttackRangeOffset..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[LineOfSightOffset..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[SpeedOffset..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[ModelScaleOffset..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[NameTextIdOffset..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[GraphicIdOffset..]))
            {
                ReloadSeconds = BinaryPrimitives.ReadSingleLittleEndian(bytes[ReloadOffset..]),
                ProjectileId = BinaryPrimitives.ReadInt32LittleEndian(bytes[ProjectileOffset..]),
                YieldKind = BinaryPrimitives.ReadInt32LittleEndian(bytes[YieldKindOffset..]),
                YieldAmount = BinaryPrimitives.ReadSingleLittleEndian(bytes[YieldAmountOffset..]),
                FootprintX = BinaryPrimitives.ReadSingleLittleEndian(bytes[FootprintXOffset..]),
                FootprintY = BinaryPrimitives.ReadSingleLittleEndian(bytes[FootprintYOffset..]),
                Housing = BinaryPrimitives.ReadInt32LittleEndian(bytes[HousingOffset..]),
                Flies = BinaryPrimitives.ReadInt32LittleEndian(bytes[FliesOffset..]) == 1,
                FuelSeconds = BinaryPrimitives.ReadInt32LittleEndian(bytes[FuelOffset..]),
                ModeChangeId = BinaryPrimitives.ReadInt32LittleEndian(bytes[ModeChangeOffset..]),
            });
        }

        return objects;
    }
}
