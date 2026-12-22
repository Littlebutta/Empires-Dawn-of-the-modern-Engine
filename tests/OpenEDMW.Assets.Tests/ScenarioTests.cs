using System.Text;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Assets.Units;
using Xunit;

namespace OpenEDMW.Assets.Tests;

public class ScenarioTests
{
    [Fact]
    public void Terrain_reads_diamond_grid_with_heights_and_types()
    {
        byte[] block = BuildTerrainBlock(width: 1, height: 1, environment: "test env");

        ScenarioTerrain terrain = ScenarioTerrain.Read(block);

        Assert.Equal(1, terrain.Width);
        Assert.Equal(1, terrain.Height);
        Assert.Equal(3, terrain.GridSize);
        Assert.Equal(5, terrain.PointCount);
        Assert.True(terrain.HasPoint(1, 1));
        Assert.False(terrain.HasPoint(0, 0));
        Assert.False(terrain.HasPoint(-1, 5));
        Assert.Equal(1.5f, terrain.GetHeight(1, 1));
        Assert.Equal(7, terrain.GetTerrainId(1, 1));
        Assert.Equal(3, terrain.GetTerrainId(1, 0));
        Assert.Equal(1f, terrain.GetNormal(1, 1).Z, 3);
        Assert.Equal(new byte[] { 3, 7 }, terrain.GetUsedTerrainIds());
        Assert.Equal("test env", terrain.EnvironmentName);
    }

    [Fact]
    public void Terrain_rejects_unknown_version_and_truncated_data()
    {
        byte[] block = BuildTerrainBlock(1, 1, "x");
        byte[] wrongVersion = (byte[])block.Clone();
        wrongVersion[8] = 99;

        Assert.Throws<InvalidDataException>(() => ScenarioTerrain.Read(wrongVersion));
        Assert.Throws<InvalidDataException>(() => ScenarioTerrain.Read(block.AsSpan(0, 40)));
    }

    [Fact]
    public void Scenario_finds_blocks_after_a_free_form_header()
    {
        byte[] terrainBlock = BuildTerrainBlock(1, 1, "env");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("header text of any length \u0002\0\0\0 and more"));
        WriteChunk(writer, 1, new byte[] { 1, 2, 3 });
        WriteChunk(writer, ScenarioFile.TerrainChunkType, terrainBlock);
        WriteChunk(writer, 8, TestArchives.Packed(TestArchives.ImplodedSample, TestArchives.ImplodedSampleText.Length));
        writer.Write(new byte[10]);

        ScenarioFile scenario = ScenarioFile.Read(stream.ToArray());

        Assert.Equal(new[] { 1, 4, 8 }, scenario.Chunks.Select(chunk => chunk.Type));
        Assert.Equal(new byte[] { 1, 2, 3 }, scenario.Chunks[0].Data);
        Assert.Equal(TestArchives.ImplodedSampleText, Encoding.ASCII.GetString(scenario.Chunks[2].Data));
        Assert.Equal(5, scenario.ReadTerrain().PointCount);
        Assert.Null(scenario.FindChunk(99));
    }

    [Fact]
    public void Scenario_reads_the_version_from_its_header()
    {
        // Some campaign chapters were saved as version 2.21: their blocks carry 2, 21.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        WriteText(writer, "Richard_Ch4A.scn");
        WriteText(writer, "No game description provided.");
        writer.Write(2);
        writer.Write(21);
        WriteText(writer, "England England unused");
        WriteChunk(writer, 1, new byte[] { 1, 2, 3 }, minorVersion: 21);
        WriteChunk(writer, 3, new byte[12], minorVersion: 21);

        ScenarioFile scenario = ScenarioFile.Read(stream.ToArray());

        Assert.Equal(2, scenario.MajorVersion);
        Assert.Equal(21, scenario.MinorVersion);
        Assert.Equal(new[] { 1, 3 }, scenario.Chunks.Select(chunk => chunk.Type));
    }

    [Fact]
    public void Scenario_without_blocks_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => ScenarioFile.Read(new byte[200]));
    }

    [Fact]
    public void TerrainTable_reads_variable_length_records()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3);
        WriteTerrainType(writer, "\0\0", string.Empty, string.Empty, 0);
        WriteTerrainType(writer, "textures\\Base Grass\0\0", "Grass Base", "textures\\UI_xBasegrass_00", 12);
        WriteTerrainType(writer, "textures\\GrasslandsCliff\0", "Grasslands Cliff //", "textures\\UI_x", 17, surfaceClass: 9);

        IReadOnlyList<TerrainType> types = TerrainTable.Read(stream.ToArray());

        Assert.Equal(3, types.Count);
        Assert.True(types[2].IsCliff);
        Assert.False(types[1].IsCliff);
        Assert.Equal(string.Empty, types[0].TextureName);
        Assert.Equal(new TerrainType(1, "Grass Base", "Base Grass", "UI_xBasegrass_00", 12), types[1]);
        Assert.False(types[1].IsWater);
        Assert.Throws<InvalidDataException>(() => TerrainTable.Read(stream.ToArray().AsSpan(0, 50)));
    }

    [Fact]
    public void TechTreeTable_reads_epoch_blocks_costs_and_lists()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1);
        WriteTechEntry(writer, "Epoch Middle", 8, 2, -1, 0, 0, 725, 1450, 145000, new[] { 35, 41 }, Array.Empty<int>());
        WriteTechEntry(writer, "Cav06 - Knight (English)", 1521, 1, 810, 0, 0, 85, 65, 45000, new[] { 806 }, new[] { 7, 9 });
        writer.Write(0);
        WriteTechEntry(writer, "Epoch Renaissance", 9, 2, -1, 0, 0, 825, 1650, 150000, Array.Empty<int>(), Array.Empty<int>());

        IReadOnlyList<TechEntry> entries = TechTreeTable.Read(stream.ToArray());

        Assert.Equal(3, entries.Count);
        Assert.True(entries[0].IsEpoch);
        Assert.Equal(new[] { 35, 41 }, entries[0].BuiltByObjectIds);
        TechEntry knight = entries[1];
        Assert.Equal((1521, "Cav06 - Knight (English)", TechKind.Object, 0, 810), (knight.Id, knight.Name, knight.Kind, knight.EpochIndex, knight.ObjectId));
        Assert.Equal((0, 0, 85, 65, 45000), (knight.Wood, knight.Stone, knight.Food, knight.Gold, knight.BuildTimeMilliseconds));
        Assert.Equal(new[] { 806 }, knight.BuiltByObjectIds);
        Assert.Equal(new[] { 7, 9 }, knight.ExtraValues);
        Assert.Equal(1, entries[2].EpochIndex);
        Assert.Throws<InvalidDataException>(() => TechTreeTable.Read(stream.ToArray().AsSpan(0, 500)));
    }

    [Fact]
    public void TechTreeTable_reads_the_prerequisite_and_every_upgrade_source()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1);
        WriteTechEntry(writer, "Epoch WW2", 12, 2, -1, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>());
        WriteTechEntry(
            writer, "UP-Fleet Upgrade 3 (ENG)", 900, 7, 0, 0, 0, 0, 100, 30000, Array.Empty<int>(), Array.Empty<int>(),
            prerequisite: 4321, sources: new[] { 828, 831, 828, 0, 0, 0 });

        TechEntry upgrade = TechTreeTable.Read(stream.ToArray())[1];

        Assert.Equal(4321, upgrade.PrerequisiteKey);
        Assert.Equal(828, upgrade.UpgradeFrom);
        // Empty slots and repeats are left out.
        Assert.Equal(new[] { 828, 831 }, upgrade.UpgradeSources);
    }

    [Fact]
    public void TechTreeTable_reads_which_powers_are_announced_to_every_player()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1);
        WriteTechEntry(writer, "Epoch Middle", 8, 2, -1, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>());
        WriteTechEntry(writer, "1Shot-Nightfall - Mid - FRA", 3015, 8, 0, 300, 0, 0, 160, 43200, Array.Empty<int>(), Array.Empty<int>(), announced: true);

        IReadOnlyList<TechEntry> entries = TechTreeTable.Read(stream.ToArray());

        Assert.False(entries[0].Announced);
        Assert.True(entries[1].Announced);
    }

    [Fact]
    public void TechTreeTable_reads_the_key_of_each_button_and_its_set()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3);
        WriteTechEntry(writer, "Epoch Middle", 8, 2, -1, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>(), hotkey: (0, 0));
        // The Knight of the stable's set (6): K, DirectInput code 37.
        WriteTechEntry(writer, "Cav06 - Knight (English)", 1521, 1, 810, 0, 0, 85, 65, 45000, new[] { 806 }, Array.Empty<int>(), hotkey: (37, 6));
        // Out of the ranges the game takes (set 18 and up, codes 256 and up): no key.
        WriteTechEntry(writer, "Broken", 1522, 1, 811, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>(), hotkey: (37, 18));
        WriteTechEntry(writer, "Broken too", 1523, 1, 812, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>(), hotkey: (300, 2));

        IReadOnlyList<TechEntry> entries = TechTreeTable.Read(stream.ToArray());

        Assert.Equal((0, -1), (entries[0].HotkeyKey, entries[0].HotkeyGroup));
        Assert.Equal((37, 6), (entries[1].HotkeyKey, entries[1].HotkeyGroup));
        Assert.Equal((0, -1), (entries[2].HotkeyKey, entries[2].HotkeyGroup));
        Assert.Equal((0, -1), (entries[3].HotkeyKey, entries[3].HotkeyGroup));
    }

    [Fact]
    public void TechTreeTable_reads_which_nations_have_an_entry_and_whose_key_it_uses()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(2);
        WriteTechEntry(writer, "Epoch Middle", 8, 2, -1, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>());
        // England (byte 322) and China (315); the Barracks' key comes from entry 14900, and the
        // screen names it with string 1038.
        WriteTechEntry(writer, "b  Barracks (English)", 1600, 1, 820, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>(),
            hotkey: (48, 2), nations: new[] { 10, 3 }, shares: 14900, hotkeyName: 1038);
        // Byte 312: every nation.
        WriteTechEntry(writer, "HOTKEY - Wall", 1601, 0, 0, 0, 0, 0, 0, 1000, Array.Empty<int>(), Array.Empty<int>(), allNations: true);

        IReadOnlyList<TechEntry> entries = TechTreeTable.Read(stream.ToArray());

        Assert.Equal((1 << 10) | (1 << 3), entries[1].NationMask);
        Assert.True(entries[1].IsFor(10));
        Assert.False(entries[1].IsFor(5));
        Assert.Equal((14900, 1038), (entries[1].HotkeyShares, entries[1].HotkeyNameStringId));
        Assert.Equal(0b1111_1111_1000, entries[2].NationMask);
        Assert.False(entries[2].IsFor(1) || entries[2].IsFor(2) || entries[2].IsFor(12));
        Assert.Equal(-1, entries[2].HotkeyShares);
        Assert.Equal(0, entries[0].NationMask);
    }

    private static void WriteTechEntry(
        BinaryWriter writer, string name, int id, int kind, int objectId, int wood, int stone, int food, int gold, int time, int[] builtBy, int[] extra,
        int prerequisite = 0, int[]? sources = null, bool announced = false, (int Key, int Group)? hotkey = null,
        int[]? nations = null, bool allNations = false, int shares = -1, int hotkeyName = 0)
    {
        var record = new byte[436];
        BitConverter.TryWriteBytes(record.AsSpan(224), shares);
        BitConverter.TryWriteBytes(record.AsSpan(228), hotkeyName);
        record[312] = allNations ? (byte)1 : (byte)0;
        foreach (int nation in nations ?? Array.Empty<int>())
        {
            record[312 + nation] = 1;
        }

        record[266] = announced ? (byte)1 : (byte)0;
        BitConverter.TryWriteBytes(record.AsSpan(200), hotkey?.Key ?? 0);
        BitConverter.TryWriteBytes(record.AsSpan(220), hotkey?.Group ?? -1);
        BitConverter.TryWriteBytes(record.AsSpan(148), prerequisite);
        for (int i = 0; sources is not null && i < sources.Length; i++)
        {
            BitConverter.TryWriteBytes(record.AsSpan(284 + (i * 4)), sources[i]);
        }

        Encoding.Latin1.GetBytes(name, record);
        BitConverter.TryWriteBytes(record.AsSpan(100), id);
        BitConverter.TryWriteBytes(record.AsSpan(124), wood);
        BitConverter.TryWriteBytes(record.AsSpan(128), stone);
        BitConverter.TryWriteBytes(record.AsSpan(140), food);
        BitConverter.TryWriteBytes(record.AsSpan(132), gold);
        BitConverter.TryWriteBytes(record.AsSpan(144), time);
        BitConverter.TryWriteBytes(record.AsSpan(164), objectId);
        BitConverter.TryWriteBytes(record.AsSpan(180), kind);
        writer.Write(record);
        writer.Write(builtBy.Length);
        foreach (int value in builtBy)
        {
            writer.Write(value);
        }

        writer.Write(extra.Length);
        foreach (int value in extra)
        {
            writer.Write(value);
        }
    }

    [Fact]
    public void GameObjectTable_reads_mapped_fields_and_skips_unused_slots()
    {
        var data = new byte[4 + (GameObjectTable.RecordSize * 2)];
        BitConverter.TryWriteBytes(data, 2);
        Span<byte> record = data.AsSpan(4 + GameObjectTable.RecordSize, GameObjectTable.RecordSize);
        Encoding.Latin1.GetBytes("Test Tank", record);
        BitConverter.TryWriteBytes(record[104..], 2);
        BitConverter.TryWriteBytes(record[116..], 1);
        BitConverter.TryWriteBytes(record[120..], 2775);
        BitConverter.TryWriteBytes(record[132..], 5f);
        BitConverter.TryWriteBytes(record[136..], 6f);
        BitConverter.TryWriteBytes(record[148..], 0.7f);
        BitConverter.TryWriteBytes(record[196..], 120);
        BitConverter.TryWriteBytes(record[236..], 0.88f);
        BitConverter.TryWriteBytes(record[296..], 5440);
        BitConverter.TryWriteBytes(record[304..], 896);

        IReadOnlyList<GameObject> objects = GameObjectTable.Read(data);

        GameObject tank = Assert.Single(objects);
        // The armour list is a new array for every record, so it is compared by its values.
        Assert.Equal(new[] { 0, 0, 0, 0, 0, 0 }, tank.Armour);
        Assert.Equal(new GameObject(1, "Test Tank", 2, 2775, 120, 5f, 6f, 0.7f, 0.88f, 5440, 896), tank with { Armour = Array.Empty<int>(), AreaEffects = Array.Empty<int>() });
        Assert.False(tank.IsStationary);
        Assert.Throws<InvalidDataException>(() => GameObjectTable.Read(new byte[4 + 300]));
    }

    [Fact]
    public void GameObjectTable_reads_the_action_button_keys()
    {
        // A soldier's nine action slots at +368: Stop, an empty slot, Set Unit Behavior.
        var data = new byte[4 + GameObjectTable.RecordSize];
        BitConverter.TryWriteBytes(data, 1);
        Span<byte> record = data.AsSpan(4, GameObjectTable.RecordSize);
        Encoding.Latin1.GetBytes("Test Soldier", record);
        BitConverter.TryWriteBytes(record[116..], 7);
        for (int slot = 0; slot < 9; slot++)
        {
            BitConverter.TryWriteBytes(record[(368 + (slot * 4))..], slot switch { 0 => 1700, 2 => 1703, _ => -1 });
        }

        GameObject soldier = Assert.Single(GameObjectTable.Read(data));
        Assert.Equal(new[] { 1700, 1703 }, soldier.ActionKeys);
    }

    [Fact]
    public void GameObjectTable_reads_the_fastest_turn_not_how_quickly_it_is_reached()
    {
        // A tank's row: +156 "Ang Accel" 200 degrees a second squared, +160 "Max Ang Vel" 100
        // degrees a second, +164 the turret's traverse 50 degrees a second.
        var data = new byte[4 + (GameObjectTable.RecordSize * 2)];
        BitConverter.TryWriteBytes(data, 2);
        Span<byte> record = data.AsSpan(4 + GameObjectTable.RecordSize, GameObjectTable.RecordSize);
        Encoding.Latin1.GetBytes("Test Tank", record);
        BitConverter.TryWriteBytes(record[116..], 1);
        BitConverter.TryWriteBytes(record[156..], 3.491f);
        BitConverter.TryWriteBytes(record[160..], 1.745f);
        BitConverter.TryWriteBytes(record[164..], 0.873f);

        GameObject tank = Assert.Single(GameObjectTable.Read(data));
        Assert.Equal(1.745f, tank.TurnRate);
        Assert.Equal(0.873f, tank.GunTraverse);
    }

    [Fact]
    public void UnitDefinition_lands_the_blow_on_the_first_weapon_sound_inside_the_attack()
    {
        // A spearman's file: the attack runs over frames 20 to 30 and its sword sounds are set on
        // frames 26 and 28; a footstep on frame 12 belongs to the walk.
        var slots = new AnimationRange[UnitDefinition.AnimationSlotCount];
        slots[0] = new AnimationRange(20, 30, 182);
        var spearman = new UnitDefinition("Spearman", "men_xcspearman_06", string.Empty, string.Empty)
        {
            Animations = slots,
            Sounds = new[]
            {
                new UnitSound("sword 2", 0, 28),
                new UnitSound("sword 1", 0, 26),
                new UnitSound("footstep", 0, 12),
                new UnitSound("vc_infantryman1_c1", 2, 0),
            },
        };
        Assert.Equal(26, spearman.AttackBlowFrame);

        // A longbowman's firing sounds play on the firing itself (kind 1), not on a frame, and its
        // kind 0 sound sits in its second attack: the arrow leaves as the swing begins.
        var longbow = spearman with
        {
            Sounds = new[] { new UnitSound("Gun-Arrow 1", 1, 20), new UnitSound("gun-arrow 1", 0, 31) },
        };
        Assert.Equal(-1, longbow.AttackBlowFrame);

        // No attack at all.
        Assert.Equal(-1, (spearman with { Animations = Array.Empty<AnimationRange>() }).AttackBlowFrame);
    }

    [Fact]
    public void GameObjectTable_reads_who_survives_a_unit_and_the_shares_of_its_special_blows()
    {
        var data = new byte[4 + (GameObjectTable.RecordSize * 2)];
        BitConverter.TryWriteBytes(data, 2);
        Span<byte> record = data.AsSpan(4 + GameObjectTable.RecordSize, GameObjectTable.RecordSize);
        Encoding.Latin1.GetBytes("Test Rider", record);
        BitConverter.TryWriteBytes(record[116..], 1);
        BitConverter.TryWriteBytes(record[784..], 0.4f);
        BitConverter.TryWriteBytes(record[788..], 0.5f);
        BitConverter.TryWriteBytes(record[968..], 861);
        BitConverter.TryWriteBytes(record[912..], 662);
        record[744] = 1;
        record[755] = 1;

        GameObject rider = Assert.Single(GameObjectTable.Read(data));
        Assert.Equal(662, rider.ExplosionId);
        // The movement bytes: over land, not over water, and up cliffs.
        Assert.True(rider.MovesOnLand);
        Assert.False(rider.MovesOnWater);
        Assert.True(rider.CrossesCliffs);

        Assert.Equal(0.4f, rider.LifeStealShare);
        Assert.Equal(0.5f, rider.FinishingShare);
        Assert.Equal(861, rider.SurvivorId);
        // The two shares sit where other objects keep whole numbers; those are not area effects.
        Assert.Empty(rider.AreaEffects);

        // A whole number in the same place (another object's use of the field) is no share.
        BitConverter.TryWriteBytes(record[784..], 15f);
        BitConverter.TryWriteBytes(record[968..], -1);
        BitConverter.TryWriteBytes(record[912..], -1);
        record[745] = 1;
        record[755] = 0;
        GameObject other = Assert.Single(GameObjectTable.Read(data));
        Assert.Equal(0, other.ExplosionId);
        Assert.True(other.MovesOnWater);
        Assert.False(other.CrossesCliffs);
        Assert.Equal(0f, other.LifeStealShare);
        Assert.Equal(0, other.SurvivorId);
    }

    [Fact]
    public void SpecialUnitTable_reads_the_second_and_third_number_and_the_count()
    {
        const int size = 148;
        var data = new byte[4 + (size * 2)];
        BitConverter.TryWriteBytes(data, 2);
        Span<byte> record = data.AsSpan(4 + size, size);
        Encoding.Latin1.GetBytes("Q Test Crew", record);
        BitConverter.TryWriteBytes(record[108..], 70f);
        BitConverter.TryWriteBytes(record[112..], 0.25f);
        BitConverter.TryWriteBytes(record[116..], 30f);
        BitConverter.TryWriteBytes(record[120..], 5000);
        BitConverter.TryWriteBytes(record[128..], 4);

        SpecialUnit row = Assert.Single(SpecialUnitTable.Read(data)).Value;

        Assert.Equal(new SpecialUnit(1, "Q Test Crew", 70f, 5000, 0) { Second = 0.25f, Third = 30f, Count = 4 }, row);
    }

    [Fact]
    public void CalamityTable_reads_an_ability_row_and_skips_unnamed_rows()
    {
        const int size = 264;
        var data = new byte[4 + (size * 2)];
        BitConverter.TryWriteBytes(data, 2);
        Span<byte> record = data.AsSpan(4 + size, size);
        Encoding.Latin1.GetBytes("Test Barrage", record);
        BitConverter.TryWriteBytes(record[100..], 0.5f);
        BitConverter.TryWriteBytes(record[104..], float.NaN);
        BitConverter.TryWriteBytes(record[108..], 2f);
        BitConverter.TryWriteBytes(record[120..], 9f);
        BitConverter.TryWriteBytes(record[132..], 32);
        BitConverter.TryWriteBytes(record[140..], 7500);
        BitConverter.TryWriteBytes(record[172..], 6f);
        BitConverter.TryWriteBytes(record[176..], 366);
        BitConverter.TryWriteBytes(record[180..], 20);
        BitConverter.TryWriteBytes(record[184..], 300);
        BitConverter.TryWriteBytes(record[188..], -4);
        BitConverter.TryWriteBytes(record[192..], 1000);
        BitConverter.TryWriteBytes(record[224..], 100);
        BitConverter.TryWriteBytes(record[240..], 1569);

        IReadOnlyDictionary<int, Calamity> rows = CalamityTable.Read(data);

        Calamity row = Assert.Single(rows).Value;
        Assert.Equal(new Calamity(1, "Test Barrage", 32, 0.5f, 0f, 2f, 9f, 7500, 6f, 366, 20, 300, 0, 1000, 100, 1569), row);
        Assert.False(row.ShowsCountdown);
        record[208] = 1;
        Assert.True(Assert.Single(CalamityTable.Read(data)).Value.ShowsCountdown);
        Assert.Throws<InvalidDataException>(() => CalamityTable.Read(new byte[4 + 200]));
    }

    [Fact]
    public void ScenarioObjects_finds_players_scenery_and_units()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[200]);
        WritePlayer(writer, "World", 1f, 1f, 1f, 2);
        writer.Write(1);
        WriteObject(writer, typeId: 1779, kind: 0, column: 28, row: 33, instanceId: 0x900, x: 28.4f, y: 33.2f, z: 0.21f, angle: 0.785f, padding: 78);
        writer.Write(0);
        writer.Write(-6);
        WriteObject(writer, typeId: 1726, kind: 0, column: 500, row: 6, instanceId: 0x902, x: 500.5f, y: 6.5f, z: 0f, angle: 0f, padding: 62);
        WritePlayer(writer, "Korea", 0.8f, 0.6f, 0f, 1);
        WriteObject(writer, typeId: 359, kind: 1, column: 18, row: 62, instanceId: 0x9AF, x: 17.8f, y: 62.4f, z: 1.9f, angle: 0.3f, padding: 62);
        writer.Write(new byte[900]);
        writer.Write(-6);
        writer.Write(new byte[200]);

        ScenarioObjectSet set = ScenarioObjects.Read(stream.ToArray(), gridSize: 131, maxTypeId: 1990);

        Assert.Equal(new[] { "World", "Korea" }, set.Players.Select(player => player.Name));
        Assert.Equal(new ScenarioPlayer("Korea", 0.8f, 0.6f, 0f, 1), set.Players[1]);
        Assert.Equal(2, set.Objects.Count);
        Assert.Equal(new ScenarioObject(1779, 0x900, 28.4f, 33.2f, 0.21f, 0.785f, false, 0), set.Objects[0]);
        Assert.Equal(new ScenarioObject(359, 0x9AF, 17.8f, 62.4f, 1.9f, 0.3f, true, 1), set.Objects[1]);
    }

    [Fact]
    public void GraphicsTable_and_UnitDefinition_link_an_object_to_its_model()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3);
        WriteGraphic(writer, "Airfield (runway)", "models\\fx_runway_00", "XXXAirfield (runway)");
        WriteGraphic(writer, "Q Amb - Fern 2", string.Empty, "amb_xfern02");
        WriteGraphic(writer, "Q Citizen (English)", string.Empty, "men_xecitizen_06", walkLastFrame: 15);

        IReadOnlyList<GraphicEntry> graphics = GraphicsTable.Read(stream.ToArray());

        Assert.Equal(new GraphicEntry(0, "Airfield (runway)", string.Empty, "models\\fx_runway_00"), graphics[0]);
        Assert.Equal(new GraphicEntry(1, "Q Amb - Fern 2", "amb_xfern02", string.Empty), graphics[1]);
        Assert.False(graphics[1].Walk.IsValid);
        Assert.Equal(new AnimationRange(0, 15, 69), graphics[2].Walk);
        Assert.Equal(16, graphics[2].Walk.FrameCount);
        Assert.Equal(new AnimationRange(16, 18, 1166), graphics[2].Idle);
        Assert.Throws<InvalidDataException>(() => GraphicsTable.Read(stream.ToArray().AsSpan(0, 300)));

        using var unitStream = new MemoryStream();
        using var unitWriter = new BinaryWriter(unitStream);
        unitWriter.Write(Encoding.ASCII.GetBytes("USTR"));
        unitWriter.Write(22);
        WritePrefixed(unitWriter, "Fern");
        unitWriter.Write(34);
        foreach (string value in new[] { "amb_xFern02", "amb_xFern02T", string.Empty })
        {
            unitWriter.Write((byte)1);
            WritePrefixed(unitWriter, value);
        }

        unitWriter.Write(new byte[64]);

        UnitDefinition unit = UnitDefinition.Read(unitStream.ToArray());

        Assert.Equal(new UnitDefinition("Fern", "amb_xFern02", "amb_xFern02T", string.Empty), unit);
        Assert.Empty(unit.Animations);
        Assert.False(unit.Walk.IsValid);
        Assert.Throws<InvalidDataException>(() => UnitDefinition.Read(new byte[40]));

        // A full unit definition ends with 35 animation records and a 39-byte trailer.
        unitStream.SetLength(unitStream.Length - 64);
        unitStream.Position = unitStream.Length;
        var slots = new Dictionary<int, (int First, int Last, int Milliseconds)>
        {
            [0] = (18, 30, 100),
            [4] = (44, 60, 150),
            [7] = (16, 17, 3000),
            [13] = (0, 15, 60),
        };
        for (int slot = 0; slot < UnitDefinition.AnimationSlotCount; slot++)
        {
            slots.TryGetValue(slot, out (int First, int Last, int Milliseconds) range);
            unitWriter.Write(new byte[] { 1, 1, 0, 1 });
            unitWriter.Write(300);
            unitWriter.Write(range.First);
            unitWriter.Write(range.Last);
            unitWriter.Write(range.Milliseconds == 0 ? 100 : range.Milliseconds);
            unitWriter.Write(0);
        }

        unitWriter.Write(new byte[39]);
        UnitDefinition animated = UnitDefinition.Read(unitStream.ToArray());

        Assert.Equal("amb_xFern02", animated.ModelName);
        Assert.Equal(UnitDefinition.AnimationSlotCount, animated.Animations.Count);
        Assert.Equal(new AnimationRange(18, 30, 100), animated.Attack);
        Assert.Equal(new AnimationRange(44, 60, 150), animated.Death);
        Assert.Equal(new AnimationRange(16, 17, 3000), animated.Idle);
        Assert.Equal(new AnimationRange(0, 15, 60), animated.Walk);
        Assert.False(animated.CarryWalk.IsValid);
    }

    private static void WritePrefixed(BinaryWriter writer, string text)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(text + "\0\0");
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteGraphic(BinaryWriter writer, string name, string modelPath, string unitFile, int walkLastFrame = 0)
    {
        WritePrefixed(writer, name);
        WritePrefixed(writer, modelPath);
        for (int i = 2; i < 33; i++)
        {
            WritePrefixed(writer, string.Empty);
        }

        writer.Write(Fixed(name, 100));
        writer.Write(Fixed(unitFile, 100));
        var rest = new byte[616];
        if (walkLastFrame > 0)
        {
            // Offsets are from the start of the 816-byte block; 200 bytes of names come first.
            BitConverter.TryWriteBytes(rest.AsSpan(264 - 200 + 4), walkLastFrame);
            BitConverter.TryWriteBytes(rest.AsSpan(264 - 200 + 8), 69);
            BitConverter.TryWriteBytes(rest.AsSpan(304 - 200), walkLastFrame + 1);
            BitConverter.TryWriteBytes(rest.AsSpan(304 - 200 + 4), walkLastFrame + 3);
            BitConverter.TryWriteBytes(rest.AsSpan(304 - 200 + 8), 1166);
        }

        writer.Write(rest);
    }

    private static void WritePlayer(BinaryWriter writer, string name, float red, float green, float blue, int count)
    {
        writer.Write((byte)0xFF);
        writer.Write(red);
        writer.Write(green);
        writer.Write(blue);
        WritePrefixed(writer, name);
        writer.Write(count);
    }

    private static void WriteObject(BinaryWriter writer, int typeId, byte kind, int column, int row, int instanceId, float x, float y, float z, float angle, int padding)
    {
        writer.Write(typeId);
        writer.Write((byte)1);
        writer.Write(kind);
        writer.Write(column);
        writer.Write(row);
        writer.Write(instanceId);
        writer.Write(new byte[padding]);
        writer.Write(x);
        writer.Write(y);
        writer.Write(z);
        writer.Write(angle);
    }

    private static void WriteText(BinaryWriter writer, string text)
    {
        // Texts in scenario headers: a length that counts two closing zero bytes, then the bytes.
        writer.Write(text.Length + 2);
        writer.Write(Encoding.Latin1.GetBytes(text));
        writer.Write((short)0);
    }

    private static void WriteChunk(BinaryWriter writer, int type, byte[] payload, int minorVersion = 22)
    {
        writer.Write(2);
        writer.Write(minorVersion);
        writer.Write(type);
        writer.Write(payload.Length);
        writer.Write(payload);
    }

    private static void WriteTerrainType(BinaryWriter writer, string texture, string name, string uiTexture, int group, int surfaceClass = 0)
    {
        writer.Write(texture.Length);
        writer.Write(Encoding.Latin1.GetBytes(texture));
        writer.Write(Fixed(name, 100));
        writer.Write(Fixed(uiTexture, 100));
        var values = new byte[104];
        BitConverter.TryWriteBytes(values.AsSpan(8), group);
        BitConverter.TryWriteBytes(values.AsSpan(20), surfaceClass);
        writer.Write(values);
    }

    private static byte[] Fixed(string text, int size)
    {
        var field = new byte[size];
        Encoding.Latin1.GetBytes(text, field);
        return field;
    }

    /// <summary>A map whose used points form a plus shape; the centre is higher and has its own type.</summary>
    private static byte[] BuildTerrainBlock(int width, int height, string environment)
    {
        int size = width + height + 1;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(width);
        writer.Write(height);
        writer.Write(ScenarioTerrain.SupportedVersion);

        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                if (!InPlus(column, row, size))
                {
                    writer.Write((byte)0);
                    continue;
                }

                writer.Write((byte)1);
                writer.Write(HeightAt(column, row, size));
                writer.Write(new byte[40]);
            }
        }

        writer.Write(width);
        writer.Write(height);
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                if (!InPlus(column, row, size))
                {
                    writer.Write((byte)0);
                    continue;
                }

                bool centre = column == size / 2 && row == size / 2;
                writer.Write((byte)1);
                writer.Write(HeightAt(column, row, size));
                writer.Write(-1);
                writer.Write((ushort)5145); // straight up in the normal table
                writer.Write((ushort)0);
                writer.Write((byte)(centre ? 7 : 3));
                writer.Write(new byte[4]);
                writer.Write((byte)1);
                writer.Write((byte)(centre ? 7 : 3));
                writer.Write(new byte[4]);
            }
        }

        writer.Write(new byte[20]);
        writer.Write(4);
        byte[] name = Encoding.Latin1.GetBytes(environment + "\0\0");
        writer.Write(name.Length);
        writer.Write(name);
        writer.Write(new byte[4]);
        return stream.ToArray();
    }

    private static bool InPlus(int column, int row, int size) => column == size / 2 || row == size / 2;

    private static float HeightAt(int column, int row, int size) => column == size / 2 && row == size / 2 ? 1.5f : 0.5f;
}
