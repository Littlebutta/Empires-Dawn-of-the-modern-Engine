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
    /// The resource the object holds or takes (+412): 2 food, 3 wood, 4 stone, 5 gold, 6 iron;
    /// 1 on drop-off buildings that take every resource (town centres, capitols) and on England's
    /// and the UK's mine shafts, which mine by themselves; 0 for most objects.
    /// </summary>
    public int YieldKind { get; init; }

    /// <summary>+408: 1 for resources (and units), 2 for buildings where gatherers drop off.</summary>
    public int ResourceRole { get; init; }

    /// <summary>
    /// Half the width (+520) and depth (+524) of a building's ground, in tiles: 1 for houses and
    /// towers, 1.5 by 2 for the English food storehouse, 2 for town centres and granaries.
    /// </summary>
    public float FootprintX { get; init; }

    /// <inheritdoc cref="FootprintX"/>
    public float FootprintY { get; init; }

    /// <summary>
    /// +644: room for people the object gives its owner: 10 for town centres and houses; 0 for
    /// buildings that give none (the German and French "NO POP SUPPORT" houses hold -1 there).
    /// (+712 holds 10 on every house, those included, so it is not the population field.)
    /// </summary>
    public int Housing { get; init; }

    /// <summary>
    /// +594: a building that keeps its owner in the game. Empires_DMW.exe copies it to the class
    /// (+0x332, constructor 0x6fdcdd) and counts each player's finished ones (0x5c95a8); a player
    /// with none left is defeated (0x59654e). Town centres, settlements, the Capitol, barracks,
    /// stables, docks, workshops and factories, airports, temples, fortresses, armories,
    /// universities, wonders, England's food warehouse, France's pillbox and Germany's missile
    /// base have it; houses, walls, towers, farms and markets do not.
    /// </summary>
    public bool KeepsOwnerIn { get; init; }

    /// <summary>
    /// +428: on gatherers, how much they carry back at once (30 for every nation's citizen and
    /// fishing boat, 10 for the base citizen); on trees (2) and animals or fish (5) the field holds
    /// another small number, probably how many may gather at once.
    /// </summary>
    public float CarryCapacity { get; init; }

    /// <summary>
    /// +308..+336: milliseconds of work per unit of each task, in this order: build, hunt, wood,
    /// gold, stone, farm, fish, forage (the English citizen: 750, 2500, 2700, 2550, 4000, 2065,
    /// 1500, 1850). Matched to the nations' stated bonuses: Koreans and Germans build faster (640),
    /// Germans cut wood (2180) and farm (1375) faster, Koreans and Americans mine gold faster (2040),
    /// the French mine stone faster (3200), Russians fish faster (1200), Americans and Chinese forage
    /// faster (1500). Fishing boats fill only the fish slot. Empty when the object has none.
    /// </summary>
    public IReadOnlyList<float> WorkMilliseconds { get; init; } = Array.Empty<float>();

    /// <summary>1 for objects that fly (aircraft, kites, balloons), at +172.</summary>
    public bool Flies { get; init; }

    /// <summary>Seconds an aircraft can stay up, at +176; 0 for those that need no fuel.</summary>
    public int FuelSeconds { get; init; }

    /// <summary>+964: the type this one turns into with the Change Mode action (a machine gun team and its dug-in form); 0 or its own id when none. Ships name their flagship here.</summary>
    public int ModeChangeId { get; init; }

    /// <summary>The amount that goes with <see cref="YieldKind"/> (+416): 10 food per payment for the warehouse, 90000 food in a farm plot.</summary>
    public float YieldAmount { get; init; }

    /// <summary>+228: weapon class, the column of the family damage table (dbfamily) its attacks use.</summary>
    public int WeaponClass { get; init; }

    /// <summary>
    /// +144: radius in tiles of the blast its attack makes (B-17 1.4, artillery 1.6, B-29 3.5, battleships 1;
    /// 0 for weapons that hurt only their target).
    /// </summary>
    public float BlastRadius { get; init; }

    /// <summary>+872: 0.25 on most weapons with a blast; read as the share of damage dealt at the blast's rim (a guess).</summary>
    public float BlastEdgeShare { get; init; }

    /// <summary>+540: bombs a bomber carries (B-17 and Caproni 8, Heinkel 4, Lancaster 3, Katyusha 12 rockets); unit +0x584 in the program.</summary>
    public int ShotsPerAttack { get; init; }

    /// <summary>
    /// +496: bombs a bomber drops on one pass (B-17 4, Heinkel 4, Lancaster 3, Sikorsky 2, B-29 1).
    /// EEUnitClass +0x2b8 (ctor 0x6fda92); "BombingLoadComplete" (0x6d4820) ends the stick when
    /// this many have been dropped.
    /// </summary>
    public int BombsPerPass { get; init; }

    /// <summary>People this unit counts as toward the population limit (infantry 1, cavalry and tanks 2, the King Tiger 4).</summary>
    public int PopulationCost { get; init; } = 1;

    /// <summary>Seconds a unit with a magazine (rocket launchers, repeating crossbows) takes to refill it; 0 for none.</summary>
    public float RefillSeconds { get; init; }

    /// <summary>+436: units a transport, house, tower or fortress can hold (sea transports 14, the APC 8); 0 for none.</summary>
    public int Capacity { get; init; }

    /// <summary>+484: hit points a healer or repairer gives back each second (Vicar 10, Medic 15, Repair Ship 66); 0 for none.</summary>
    public int HealRate { get; init; }

    /// <summary>+796: above 0 for units that win enemies over (priests, monks).</summary>
    public int ConvertPower { get; init; }

    /// <summary>+924: row of the behaviour table the unit starts in (1 Stand Ground, 2 Guard, 5 Aggressive, 8 No Fight No Flee).</summary>
    public int DefaultBehaviour { get; init; }

    /// <summary>
    /// +368..+400: the keys (technology table +104) of the unit's nine action buttons, such as
    /// "ACTION - Stop" or "ACTION - Set Unit Behavior"; empty slots are left out.
    /// </summary>
    public IReadOnlyList<int> ActionKeys { get; init; } = Array.Empty<int>();

    /// <summary>+764..+792: rows of the area effect table the object spreads around it (healing, morale, speed); empty for none.</summary>
    public IReadOnlyList<int> AreaEffects { get; init; } = Array.Empty<int>();

    /// <summary>+1092: row of the special unit table for a unit's special form (dug in, behind a pavise); 0 for none.</summary>
    public int SpecialUnitRow { get; init; }

    /// <summary>+784: share of the harm its blows do that it wins back as hit points (0.4 on the Korean Twin-Sword Cavalryman); 0 for none.</summary>
    public float LifeStealShare { get; init; }

    /// <summary>+788: an enemy with less than this share of its hit points left dies from one blow (0.5 on the Koryo Hwarang); 0 for none.</summary>
    public float FinishingShare { get; init; }

    /// <summary>
    /// +968: the object that comes out when this one is destroyed: a tank's crew, the rider of
    /// a French horseman, the guard of a French building, the soldier under a parachute. 0 for none.
    /// </summary>
    public int SurvivorId { get; init; }

    /// <summary>
    /// +912: the bomb the object is, as an object of its own: the Russian Revolutionary, the
    /// Korean Fire Ox and the Chinese Thunder Boat blow up with it, as do mines. 0 for none.
    /// </summary>
    public int ExplosionId { get; init; }

    /// <summary>
    /// +820: the object that comes out where this one comes down or falls: the Korean grenade's
    /// timed bomb, the V-2's and the atomic bomb's look at the crater ("V2 LOS death bomb"), the
    /// caltrops' mine, a tree's stump, a building's rubble. 0 for none.
    /// </summary>
    public int LandingObjectId { get; init; }

    /// <summary>+648: how long the object lasts once it is made, in milliseconds (5000 for the grenade's bomb, 20000 for the V-2's look); 0 for always. Reading it as milliseconds is ours.</summary>
    public int LifetimeMilliseconds { get; init; }

    /// <summary>+744 (one byte): the object moves over land.</summary>
    public bool MovesOnLand { get; init; }

    /// <summary>+745 (one byte): the object moves over water: ships, and with <see cref="MovesOnLand"/> the SAS Operative and the Amphibious Tank.</summary>
    public bool MovesOnWater { get; init; }

    /// <summary>
    /// +755 (one byte): ground that stops others does not stop it. Set on aircraft and on the
    /// two soldiers the manual says scale cliffs, the Commando and the Army Ranger.
    /// </summary>
    public bool CrossesCliffs { get; init; }

    /// <summary>+916: the most Power the unit holds for its abilities (100 on most casters, 200 on the Cardinal); 0 for none.</summary>
    public int PowerMax { get; init; }

    /// <summary>+168: Power won back each second (0.25 to 1).</summary>
    public float PowerRecharge { get; init; }

    /// <summary>
    /// +292: the object kind the program sorts objects by (EEUnitClass +0x1a8): 1 resources, 2
    /// buildings, 3 aircraft, 4 ships, 5 ground units and animals, 6 citizens, 9/11/12/20 shots,
    /// bombs, missiles and the torpedo, and so on.
    /// </summary>
    public int ObjectKind { get; init; }

    /// <summary>+152: acceleration (infantry 2, cavalry 4, tanks 0.8, ships 0.3), in the units of the speed field per second.</summary>
    public float Acceleration { get; init; }

    /// <summary>
    /// +160: the fastest the unit turns, in radians a second ("Max Ang Vel" in the original's
    /// out-of-sync dump, unit attributes +0xf8 = class +0x10c = this field, 0x7130e2). Tanks 1.75,
    /// a trebuchet 0.35, infantry 14. The field before it (+156) is "Ang Accel", how quickly the
    /// unit gets up to that turning pace.
    /// </summary>
    public float TurnRate { get; init; }

    /// <summary>+164: how fast its gun turns, in radians a second (tanks 0.87, anti-aircraft guns 5.2).</summary>
    public float GunTraverse { get; init; }

    /// <summary>What kind of damage the unit deals: 0 shock, 1 arrow, 2 pierce, 3 gun, 4 laser, 5 missile.</summary>
    public int DamageType { get; init; }

    /// <summary>
    /// Armour against shock, arrow, pierce, gun, laser and missile damage (+200..+220). The original
    /// program keeps six armour values per unit, one for each kind of damage; tanks and guns use the fifth.
    /// </summary>
    public IReadOnlyList<int> Armour { get; init; } = Array.Empty<int>();

    /// <summary>+128: probably the shortest range it can fire at, in tiles (2 or 3 for siege guns and artillery).</summary>
    public float MinimumRange { get; init; }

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
    private const int ActionKeysOffset = 368;
    private const int ActionSlots = 9;
    private const int HitPointsOffset = 120;
    private const int AttackRangeOffset = 132;
    private const int LineOfSightOffset = 136;
    private const int SpeedOffset = 148;
    private const int ReloadOffset = 140;
    private const int AttackOffset = 196;
    private const int ProjectileOffset = 224;
    private const int WeaponClassOffset = 228;
    private const int BlastRadiusOffset = 144;
    private const int BlastEdgeOffset = 872;
    private const int ShotsPerAttackOffset = 540;
    private const int BombsPerPassOffset = 496;
    private const int PopulationCostOffset = 432;
    private const int RefillOffset = 536;
    private const int DamageTypeOffset = 192;
    private const int ArmourOffset = 200;
    private const int MinimumRangeOffset = 128;
    private const int YieldKindOffset = 412;
    private const int YieldAmountOffset = 416;
    private const int FootprintXOffset = 520;
    private const int FootprintYOffset = 524;
    private const int HousingOffset = 644;
    private const int KeepsOwnerInOffset = 594;
    private const int ResourceRoleOffset = 408;
    private const int CarryOffset = 428;
    private const int WorkTimesOffset = 308;
    private const int WorkTimeCount = 8;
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
                Housing = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(bytes[HousingOffset..])),
                KeepsOwnerIn = bytes[KeepsOwnerInOffset] != 0,
                ResourceRole = BinaryPrimitives.ReadInt32LittleEndian(bytes[ResourceRoleOffset..]),
                CarryCapacity = FloatOrInt(bytes[CarryOffset..]),
                WorkMilliseconds = ReadWorkTimes(bytes),
                Flies = BinaryPrimitives.ReadInt32LittleEndian(bytes[FliesOffset..]) == 1,
                FuelSeconds = BinaryPrimitives.ReadInt32LittleEndian(bytes[FuelOffset..]),
                ModeChangeId = BinaryPrimitives.ReadInt32LittleEndian(bytes[ModeChangeOffset..]),
                WeaponClass = BinaryPrimitives.ReadInt32LittleEndian(bytes[WeaponClassOffset..]),
                BlastRadius = Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[BlastRadiusOffset..])),
                BlastEdgeShare = Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[BlastEdgeOffset..])),
                ShotsPerAttack = BinaryPrimitives.ReadInt32LittleEndian(bytes[ShotsPerAttackOffset..]),
                BombsPerPass = BinaryPrimitives.ReadInt32LittleEndian(bytes[BombsPerPassOffset..]),
                PopulationCost = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(bytes[PopulationCostOffset..]), 1, 20),
                RefillSeconds = Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[RefillOffset..])),
                Capacity = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(bytes[436..]), 0, 1000),
                HealRate = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(bytes[484..]), 0, 10000),
                ConvertPower = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(bytes[796..])),
                DefaultBehaviour = BinaryPrimitives.ReadInt32LittleEndian(bytes[924..]),
                ActionKeys = ReadActionKeys(bytes),
                AreaEffects = ReadAreaEffects(bytes),
                SpecialUnitRow = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(bytes[1092..]), 0, 10000),
                LifeStealShare = Share(BinaryPrimitives.ReadSingleLittleEndian(bytes[784..])),
                FinishingShare = Share(BinaryPrimitives.ReadSingleLittleEndian(bytes[788..])),
                SurvivorId = BinaryPrimitives.ReadInt32LittleEndian(bytes[968..]) is > 0 and < 100000 and var survivor ? survivor : 0,
                ExplosionId = BinaryPrimitives.ReadInt32LittleEndian(bytes[912..]) is > 0 and < 100000 and var explosion ? explosion : 0,
                LandingObjectId = BinaryPrimitives.ReadInt32LittleEndian(bytes[820..]) is > 0 and < 100000 and var landing ? landing : 0,
                LifetimeMilliseconds = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(bytes[648..]), 0, 10_000_000),
                MovesOnLand = bytes[744] == 1,
                MovesOnWater = bytes[745] == 1,
                CrossesCliffs = bytes[755] == 1,
                PowerMax = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(bytes[916..]), 0, 100000),
                PowerRecharge = Math.Clamp(Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[168..])), 0f, 1000f),
                Acceleration = Math.Clamp(Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[152..])), 0f, 1000f),
                ObjectKind = BinaryPrimitives.ReadInt32LittleEndian(bytes[292..]),
                TurnRate = Math.Clamp(Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[160..])), 0f, 1000f),
                GunTraverse = Math.Clamp(Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[164..])), 0f, 1000f),
                DamageType = BinaryPrimitives.ReadInt32LittleEndian(bytes[DamageTypeOffset..]),
                Armour = new[]
                {
                    BinaryPrimitives.ReadInt32LittleEndian(bytes[ArmourOffset..]),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes[(ArmourOffset + 4)..]),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes[(ArmourOffset + 8)..]),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes[(ArmourOffset + 12)..]),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes[(ArmourOffset + 16)..]),
                    BinaryPrimitives.ReadInt32LittleEndian(bytes[(ArmourOffset + 20)..]),
                },
                MinimumRange = Sane(BinaryPrimitives.ReadSingleLittleEndian(bytes[MinimumRangeOffset..])),
            });
        }

        return objects;
    }

    /// <summary>
    /// A number field that may be written as a float or as an int: a float that reads as
    /// a tiny denormal (an int's bit pattern) is taken as the int instead.
    /// </summary>
    private static float FloatOrInt(ReadOnlySpan<byte> bytes)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
        if (float.IsFinite(value) && (value == 0f || MathF.Abs(value) >= 1e-6f))
        {
            return value;
        }

        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    private static IReadOnlyList<float> ReadWorkTimes(ReadOnlySpan<byte> bytes)
    {
        var times = new float[WorkTimeCount];
        bool any = false;
        for (int i = 0; i < WorkTimeCount; i++)
        {
            float value = FloatOrInt(bytes[(WorkTimesOffset + (i * 4))..]);
            times[i] = value is > 0f and < 1_000_000f ? value : 0f;
            any |= times[i] > 0f;
        }

        return any ? times : Array.Empty<float>();
    }

    private static int[] ReadActionKeys(ReadOnlySpan<byte> bytes)
    {
        var keys = new List<int>(ActionSlots);
        for (int slot = 0; slot < ActionSlots; slot++)
        {
            int key = BinaryPrimitives.ReadInt32LittleEndian(bytes[(ActionKeysOffset + (slot * 4))..]);
            if (key > 0)
            {
                keys.Add(key);
            }
        }

        return keys.Count == 0 ? Array.Empty<int>() : keys.ToArray();
    }

    /// <summary>A float field that holds a small distance or share; anything else (an int in that slot) reads as 0.</summary>
    private static int[] ReadAreaEffects(ReadOnlySpan<byte> bytes)
    {
        var rows = new List<int>(8);
        for (int offset = 764; offset <= 792; offset += 4)
        {
            int row = BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
            if (row > 0 && row < 10000 && !rows.Contains(row))
            {
                rows.Add(row);
            }
        }

        return rows.ToArray();
    }

    private static float Share(float value) => float.IsFinite(value) && value > 0.001f && value <= 1f ? value : 0f;

    private static float Sane(float value) => float.IsFinite(value) && value > 0f && value < 100f ? value : 0f;
}
