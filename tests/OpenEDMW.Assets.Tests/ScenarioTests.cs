using System.Text;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Scenarios;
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
    public void Scenario_without_blocks_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => ScenarioFile.Read(new byte[200]));
    }

    [Fact]
    public void TerrainTable_reads_variable_length_records()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(2);
        WriteTerrainType(writer, "\0\0", string.Empty, string.Empty, 0);
        WriteTerrainType(writer, "textures\\Base Grass\0\0", "Grass Base", "textures\\UI_xBasegrass_00", 12);

        IReadOnlyList<TerrainType> types = TerrainTable.Read(stream.ToArray());

        Assert.Equal(2, types.Count);
        Assert.Equal(string.Empty, types[0].TextureName);
        Assert.Equal(new TerrainType(1, "Grass Base", "Base Grass", "UI_xBasegrass_00", 12), types[1]);
        Assert.False(types[1].IsWater);
        Assert.Throws<InvalidDataException>(() => TerrainTable.Read(stream.ToArray().AsSpan(0, 50)));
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

        IReadOnlyList<GameObject> objects = GameObjectTable.Read(data);

        GameObject tank = Assert.Single(objects);
        Assert.Equal(new GameObject(1, "Test Tank", 2, 2775, 120, 5f, 6f, 0.7f, 0.88f, 5440), tank);
        Assert.False(tank.IsStationary);
        Assert.Throws<InvalidDataException>(() => GameObjectTable.Read(new byte[4 + 300]));
    }

    private static void WriteChunk(BinaryWriter writer, int type, byte[] payload)
    {
        writer.Write(2);
        writer.Write(22);
        writer.Write(type);
        writer.Write(payload.Length);
        writer.Write(payload);
    }

    private static void WriteTerrainType(BinaryWriter writer, string texture, string name, string uiTexture, int group)
    {
        writer.Write(texture.Length);
        writer.Write(Encoding.Latin1.GetBytes(texture));
        writer.Write(Fixed(name, 100));
        writer.Write(Fixed(uiTexture, 100));
        var values = new byte[104];
        BitConverter.TryWriteBytes(values.AsSpan(8), group);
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
