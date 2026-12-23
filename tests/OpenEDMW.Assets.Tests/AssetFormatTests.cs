using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Textures;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Assets.Tests;

public sealed class AssetFormatTests
{
    [Fact]
    public void Tga_DecodesBottomUpTrueColour()
    {
        // 2 x 2, 24-bit, bottom-left origin: bottom row red, green; top row blue, white (stored B, G, R).
        byte[] tga = [.. TgaHeader(2, 2, 24, descriptor: 0), 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255];

        DecodedImage image = TgaDecoder.Decode(tga);

        Assert.Equal((2, 2, false), (image.Width, image.Height, image.HasAlpha));
        Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 255, 255, 255, 255, 0, 0, 255, 0, 255, 0, 255 }, image.Rgba);
        Assert.Equal(tga.Length, TgaDecoder.GetStoredLength(tga));
    }

    [Fact]
    public void Tga_DecodesRunLengthWithAlpha()
    {
        // 4 x 1, 32-bit, top-left origin: a run of three pixels, then one literal pixel.
        byte[] header = TgaHeader(4, 1, 32, descriptor: 0x28);
        header[2] = 10;
        byte[] tga = [.. header, 0x82, 10, 20, 30, 40, 0x00, 1, 2, 3, 4];

        DecodedImage image = TgaDecoder.Decode(tga);

        Assert.True(image.HasAlpha);
        Assert.Equal(new byte[] { 30, 20, 10, 40, 30, 20, 10, 40, 30, 20, 10, 40, 3, 2, 1, 4 }, image.Rgba);
    }

    [Fact]
    public void Tga_RejectsTruncatedData()
    {
        byte[] tga = [.. TgaHeader(2, 2, 24, 0), 1, 2, 3];
        Assert.Throws<InvalidDataException>(() => TgaDecoder.Decode(tga));
    }

    [Fact]
    public void Dds_DecodesDxt1Block()
    {
        // Colour 0 is pure red, colour 1 pure blue; pixel codes select 0, 1, 2, 3 along the first row.
        byte[] block = [0x00, 0xF8, 0x1F, 0x00, 0b11100100, 0, 0, 0];
        DecodedImage image = DdsDecoder.Decode([.. DdsHeader(4, 4, "DXT1"), .. block]);

        Assert.Equal((4, 4, false), (image.Width, image.Height, image.HasAlpha));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, image.Rgba[..4]);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, image.Rgba[4..8]);
        Assert.Equal(new byte[] { 170, 0, 85, 255 }, image.Rgba[8..12]);
        Assert.Equal(new byte[] { 85, 0, 170, 255 }, image.Rgba[12..16]);
    }

    [Fact]
    public void Dds_DecodesDxt3Alpha()
    {
        byte[] alpha = [0xF0, 0, 0, 0, 0, 0, 0, 0];
        byte[] colour = [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0];
        DecodedImage image = DdsDecoder.Decode([.. DdsHeader(4, 4, "DXT3"), .. alpha, .. colour]);

        Assert.True(image.HasAlpha);
        Assert.Equal(new byte[] { 255, 255, 255, 0 }, image.Rgba[..4]);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, image.Rgba[4..8]);
    }

    [Fact]
    public void Sst_ReadsHeaderAndEmbeddedImage()
    {
        byte[] tga = [.. TgaHeader(1, 1, 24, 0x20), 7, 8, 9];
        byte[] header = new byte[SstTexture.HeaderSize];
        header[1] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(10), 1);

        SstTexture texture = SstTexture.Read([.. header, .. tga]);

        Assert.Equal((SstPayload.Tga, 1, 1, 1, 1), (texture.Payload, texture.MipCount, texture.ImageCount, texture.Width, texture.Height));
        Assert.Equal(new byte[] { 9, 8, 7, 255 }, texture.Image.Rgba);
        Assert.Throws<InvalidDataException>(() => SstTexture.Read(new byte[40].Select(_ => (byte)9).ToArray()));
    }

    [Theory]
    [InlineData(5063, 1f, 0f, 0f)]
    [InlineData(5104, 0f, 1f, 0f)]
    [InlineData(5145, 0f, 0f, 1f)]
    [InlineData(4940, -1f, 0f, 0f)]
    [InlineData(4981, 0f, -1f, 0f)]
    [InlineData(5022, 0f, 0f, -1f)]
    [InlineData(20, -0.70710677f, -0.70710677f, 0f)]
    [InlineData(10024, 0.70710677f, 0.70710677f, 0f)]
    public void NormalTable_DecodesKnownDirections(int index, float x, float y, float z)
    {
        Vector3 normal = CemNormalTable.Decode((ushort)index);
        Assert.Equal(x, normal.X, 5);
        Assert.Equal(y, normal.Y, 5);
        Assert.Equal(z, normal.Z, 5);
    }

    [Fact]
    public void NormalTable_IsAllUnitLength()
    {
        for (int i = 0; i < CemNormalTable.Count; i++)
        {
            Assert.Equal(1f, CemNormalTable.Decode((ushort)i).Length(), 4);
        }

        Assert.Equal(Vector3.UnitZ, CemNormalTable.Decode(CemNormalTable.None));
    }

    [Fact]
    public void Cem_ReadsModelWithChild()
    {
        byte[] child = BuildModel("turret", childCount: 0, frameCount: 1);
        byte[] root = BuildModel("Scene Root", childCount: 1, frameCount: 2);

        CemModel model = CemModel.Read([.. root, .. child]);

        Assert.Equal("Scene Root", model.Name);
        Assert.Equal(3, model.VertexCount);
        Assert.Equal(2, model.Frames.Count);
        Assert.Equal(2, model.LodTriangles.Count);
        Assert.Equal(new ushort[] { 0, 1, 2 }, model.LodTriangles[0]);
        Assert.Empty(model.LodTriangles[1]);

        CemMaterial material = Assert.Single(model.Materials);
        Assert.Equal("hull_T", material.Name);
        Assert.False(material.IsPlayerColor);
        Assert.Equal(new CemTriangleRange(0, 1), material.LodRanges[0]);
        Assert.Equal((0, 3), (material.VertexOffset, material.VertexCount));

        Assert.Equal(["attack"], model.TagPointNames);
        Assert.Equal(new Vector2(0.25f, 0.75f), model.TexCoords[1]);

        // Frame 1 uses the second set of three points.
        Assert.Equal(new Vector3(1, 0, 0), model.GetPosition(0, 1));
        Assert.Equal(new Vector3(1, 0, 5), model.GetPosition(1, 1));
        Assert.Equal(Vector3.UnitZ, model.GetNormal(0, 0));
        Assert.Equal(7f, model.Frames[0].Transform.M14);
        Assert.Equal(new Vector3(9, 9, 9), model.Frames[1].TagPoints[0]);
        Assert.Equal(new Vector3(2, 2, 2), model.Frames[0].BoundsMax);

        CemModel turret = Assert.Single(model.Children);
        Assert.Equal("turret", turret.Name);
        Assert.Single(turret.Frames);
    }

    [Fact]
    public void Cem_RejectsDamagedData()
    {
        byte[] model = BuildModel("Scene Root", 0, 1);

        Assert.Throws<InvalidDataException>(() => CemModel.Read(model.AsSpan(0, model.Length - 20)));
        Assert.Throws<InvalidDataException>(() => CemModel.Read(Encoding.ASCII.GetBytes("not a model at all")));

        model[4] = 2;
        Assert.Throws<InvalidDataException>(() => CemModel.Read(model));
    }

    [Fact]
    public void DbTable_ReadsFixedRecords()
    {
        const int RecordSize = 108;
        byte[] data = new byte[4 + (2 * RecordSize)];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
        Encoding.ASCII.GetBytes("Citizen").CopyTo(data, 4);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4 + 100), 42);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4 + 104), 1.5f);
        Encoding.ASCII.GetBytes("Barracks").CopyTo(data, 4 + RecordSize);

        DbTable table = DbTable.Read("dbobjects", data);

        Assert.True(table.HasFixedRecords);
        Assert.Equal((2, RecordSize), (table.RecordCount, table.RecordSize));
        Assert.Equal(["Citizen", "Barracks"], table.Records.Select(r => r.Name));
        Assert.Equal(42, table.GetRecord(0).GetInt32(100));
        Assert.Equal(1.5f, table.GetRecord(0).GetSingle(104));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.GetRecord(2));
    }

    [Fact]
    public void DbTable_TreatsUnevenDataAsVariableSize()
    {
        byte[] data = new byte[4 + 31];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 3);

        DbTable table = DbTable.Read("dbtechtree", data);

        Assert.False(table.HasFixedRecords);
        Assert.Equal(3, table.RecordCount);
        Assert.Empty(table.Records);
        Assert.Equal(31, table.Body.Length);
        Assert.Throws<InvalidOperationException>(() => table.GetRecord(0));
        Assert.Throws<InvalidDataException>(() => DbTable.Read("short", new byte[2]));
    }

    [Fact]
    public void GameFileSystem_MergesArchivesAndLooseFiles()
    {
        using var temp = new TempDirectory();
        temp.Write(Path.Combine("Data", "data.ssa"), TestArchives.BuildRass(
            ("db\\a.dat", "base-a"u8.ToArray()),
            ("db\\b.dat", "base-b"u8.ToArray())));
        temp.Write(Path.Combine("Data", "moredata.ssa"), TestArchives.BuildRass(("db\\b.dat", "more-b"u8.ToArray())));
        temp.Write(Path.Combine("Data", "Campaigns", "c.ssa"), TestArchives.BuildRass(("scenarios\\c.scn", "camp"u8.ToArray())));
        string overlay = Path.Combine(temp.Path, "mod");
        temp.Write(Path.Combine("mod", "db", "A.DAT"), "mod-a"u8.ToArray());

        Assert.True(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out GameInstall? install, out _));

        using (GameFileSystem skirmish = GameFileSystem.Mount(install))
        {
            Assert.Equal(2, skirmish.Archives.Count);
            Assert.Equal(2, skirmish.Files.Count);
            Assert.False(skirmish.Exists("scenarios/c.scn"));
            Assert.Equal("base-a", Encoding.ASCII.GetString(skirmish.ReadAllBytes("DB\\A.dat")));
            Assert.Equal("more-b", Encoding.ASCII.GetString(skirmish.ReadAllBytes("db/b.dat")));
            Assert.True(skirmish.TryGetFile("db/b.dat", out GameFile? file));
            Assert.Equal("moredata.ssa", file.Source);

            Assert.Equal(1, skirmish.MountDirectory(overlay));
            Assert.Equal("mod-a", Encoding.ASCII.GetString(skirmish.ReadAllBytes("db/a.dat")));
            Assert.True(skirmish.TryGetFile("db/a.dat", out GameFile? loose));
            Assert.Equal("loose file", loose.Source);
            using Stream stream = skirmish.Open(loose);
            Assert.Equal(5, stream.Length);

            Assert.Throws<FileNotFoundException>(() => skirmish.ReadAllBytes("missing.txt"));
        }

        using GameFileSystem everything = GameFileSystem.Mount(install, includeCampaigns: true);
        Assert.True(everything.Exists("scenarios/c.scn"));
    }

    [Fact]
    public void GameFileSystem_ReadsThePatchesLooseTablesOverTheArchive()
    {
        using var temp = new TempDirectory();
        temp.Write(Path.Combine("Data", "data.ssa"), TestArchives.BuildRass(
            ("db\\dbobjects.dat", "disc"u8.ToArray()),
            ("db\\dbgamevariant.dat", "variant"u8.ToArray())));
        temp.Write(Path.Combine("Data", "db", "dbobjects.dat"), "patched"u8.ToArray());

        Assert.True(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out GameInstall? install, out _));

        using GameFileSystem files = GameFileSystem.Mount(install);
        Assert.Equal("patched", Encoding.ASCII.GetString(files.ReadAllBytes("db/dbobjects.dat")));
        Assert.Equal("variant", Encoding.ASCII.GetString(files.ReadAllBytes("db/dbgamevariant.dat")));
        Assert.True(files.TryGetFile("db/dbobjects.dat", out GameFile? table));
        Assert.Equal("loose file", table.Source);
    }

    private static byte[] TgaHeader(int width, int height, int depth, byte descriptor)
    {
        byte[] header = new byte[18];
        header[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)height);
        header[16] = (byte)depth;
        header[17] = descriptor;
        return header;
    }

    private static byte[] DdsHeader(int width, int height, string fourCc)
    {
        byte[] header = new byte[128];
        "DDS "u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(80), 4);
        Encoding.ASCII.GetBytes(fourCc).CopyTo(header, 84);
        return header;
    }

    /// <summary>Writes a one-triangle version 5 model in the layout the reader expects.</summary>
    private static byte[] BuildModel(string name, int childCount, int frameCount)
    {
        const int Vertices = 3;
        const int Lods = 2;
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);

        void WriteString(string text)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(text + "\0\0");
            writer.Write((uint)bytes.Length);
            writer.Write(bytes);
        }

        void WriteVector(float x, float y, float z)
        {
            writer.Write(x);
            writer.Write(y);
            writer.Write(z);
        }

        writer.Write("SSMF"u8);
        writer.Write((ushort)5);
        writer.Write((ushort)0);
        foreach (uint value in new uint[] { 1, Vertices, 1, 1, (uint)frameCount, (uint)childCount, Lods, (uint)(Vertices * frameCount) })
        {
            writer.Write(value);
        }

        WriteString(name);
        WriteVector(0, 0, 0);

        writer.Write((uint)Vertices);
        for (int v = 0; v < Vertices; v++)
        {
            writer.Write(0.25f * v);
            writer.Write(1f - (0.25f * v));
            writer.Write(new byte[56]);
            writer.Write(-1);
        }

        writer.Write(1u);
        foreach (ushort index in new ushort[] { 0, 1, 2 })
        {
            writer.Write(index);
        }

        writer.Write(0u);

        WriteString("hull_T");
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(1u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write((uint)Vertices);
        WriteString(string.Empty);

        WriteString("attack");

        for (int f = 0; f < frameCount; f++)
        {
            writer.Write(1.5f);
            writer.Write((ushort)5145);
            for (int v = 0; v < Vertices; v++)
            {
                writer.Write((ushort)((f * Vertices) + v));
                writer.Write((ushort)5145);
            }

            WriteVector(9 * f, 9 * f, 9 * f);
            for (int i = 0; i < 16; i++)
            {
                writer.Write(i == 3 ? 7f : i % 5 == 0 ? 1f : 0f);
            }

            writer.Write((byte)0);
            WriteVector(-1, -1, -1);
            WriteVector(2, 2, 2);
            writer.Write(new byte[Vertices * 4]);
        }

        for (int f = 0; f < frameCount; f++)
        {
            WriteVector(0, 0, 5 * f);
            WriteVector(1, 0, 5 * f);
            WriteVector(0, 1, 5 * f);
        }

        writer.Write(1u);
        writer.Write(new byte[12]);
        return stream.ToArray();
    }
}
