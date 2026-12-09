using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Tests;

/// <summary>Builds small synthetic archives so tests never need original game data.</summary>
internal static class TestArchives
{
    /// <summary>A PKWARE implode stream that expands to "AIAIAIAIAIAIA" (the well-known blast test vector).</summary>
    public static readonly byte[] ImplodedSample = [0x00, 0x04, 0x82, 0x24, 0x25, 0x8F, 0x80, 0x7F];

    public const string ImplodedSampleText = "AIAIAIAIAIAIA";

    public static byte[] Packed(byte[] imploded, int unpackedSize)
    {
        byte[] result = new byte[12 + imploded.Length];
        "PK01"u8.CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)unpackedSize);
        imploded.CopyTo(result, 12);
        return result;
    }

    public static byte[] BuildRass(params (string Name, byte[] Data)[] files)
    {
        var index = new MemoryStream();
        var writer = new BinaryWriter(index);

        int indexSize = files.Sum(f => 4 + f.Name.Length + 2 + 12);
        const int Padding = 7; // The real archives leave a gap between the index and the first file.
        long offset = 16 + indexSize + Padding;

        foreach ((string name, byte[] data) in files)
        {
            byte[] nameBytes = Encoding.Latin1.GetBytes(name + "\0\0");
            writer.Write((uint)nameBytes.Length);
            writer.Write(nameBytes);
            writer.Write((uint)offset);
            writer.Write((uint)(offset + data.Length - 1));
            writer.Write((uint)data.Length);
            offset += data.Length;
        }

        var archive = new MemoryStream();
        var archiveWriter = new BinaryWriter(archive);
        archiveWriter.Write("rass"u8);
        archiveWriter.Write(1u);
        archiveWriter.Write(0u);
        archiveWriter.Write((uint)index.Length);
        archiveWriter.Write(index.ToArray());
        archiveWriter.Write(new byte[Padding]);
        foreach ((_, byte[] data) in files)
        {
            archiveWriter.Write(data);
        }

        return archive.ToArray();
    }

    /// <summary>
    /// Builds a version 3 compound file with a root "junk" stream, one large stream and one
    /// small stream inside a storage. Every stream other than junk starts with the junk bytes.
    /// </summary>
    public static byte[] BuildCompoundFile(byte[] junk, string bigName, byte[] big, string storage, string smallName, byte[] small)
    {
        const int Sector = 512;
        const uint End = 0xFFFFFFFE;
        const uint Free = 0xFFFFFFFF;
        const uint FatMarker = 0xFFFFFFFD;

        byte[] bigStream = [.. junk, .. big];
        byte[] smallStream = [.. junk, .. small];
        Assert.True(bigStream.Length >= 4096 && smallStream.Length < 4096 && junk.Length <= 64);

        // Mini stream: junk in mini sector 0, the small stream in the following mini sectors.
        int smallMiniSectors = (smallStream.Length + 63) / 64;
        byte[] miniStream = new byte[(1 + smallMiniSectors) * 64];
        junk.CopyTo(miniStream, 0);
        smallStream.CopyTo(miniStream, 64);

        int miniStreamSectors = (miniStream.Length + Sector - 1) / Sector;
        int bigSectors = (bigStream.Length + Sector - 1) / Sector;

        // Sector map: 0 FAT, 1-2 directory, 3 mini FAT, then the mini stream, then the big
        // stream written in two fragments with a free sector between them.
        const int FirstMini = 4;
        int firstBig = FirstMini + miniStreamSectors;
        int bigFirstFragment = bigSectors / 2;
        int gapSector = firstBig + bigFirstFragment;
        int secondBig = gapSector + 1;
        int totalSectors = secondBig + (bigSectors - bigFirstFragment);

        uint[] fat = Enumerable.Repeat(Free, Sector / 4).ToArray();
        fat[0] = FatMarker;
        fat[1] = 2;
        fat[2] = End;
        fat[3] = End;
        Chain(fat, FirstMini, miniStreamSectors, End);
        Chain(fat, firstBig, bigFirstFragment, (uint)secondBig);
        Chain(fat, secondBig, bigSectors - bigFirstFragment, End);

        uint[] miniFat = Enumerable.Repeat(Free, Sector / 4).ToArray();
        miniFat[0] = End;
        Chain(miniFat, 1, smallMiniSectors, End);

        byte[] file = new byte[(totalSectors + 1) * Sector];
        Span<byte> header = file.AsSpan(0, Sector);
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x18..], 0x3E);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x1A..], 3);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x1C..], 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x1E..], 9);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x20..], 6);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x2C..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x30..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x38..], 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x3C..], 3);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x40..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x44..], End);
        header[0x4C..].Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x4C..], 0);

        WriteTable(file.AsSpan(SectorOffset(0)), fat);
        WriteTable(file.AsSpan(SectorOffset(3)), miniFat);
        miniStream.CopyTo(file, SectorOffset(FirstMini));

        int firstLength = bigFirstFragment * Sector;
        bigStream.AsSpan(0, firstLength).CopyTo(file.AsSpan(SectorOffset(firstBig)));
        bigStream.AsSpan(firstLength).CopyTo(file.AsSpan(SectorOffset(secondBig)));

        // Directory tree: root -> junk, with the big stream and the storage as its siblings.
        Span<byte> directory = file.AsSpan(SectorOffset(1), 2 * Sector);
        directory.Fill(0);
        WriteDirectoryEntry(directory, 0, "Root Entry", 5, Free, Free, 1, FirstMini, (uint)miniStream.Length);
        WriteDirectoryEntry(directory, 1, "junk", 2, 2, 3, Free, 0, (uint)junk.Length);
        WriteDirectoryEntry(directory, 2, bigName, 2, Free, Free, Free, (uint)firstBig, (uint)bigStream.Length);
        WriteDirectoryEntry(directory, 3, storage, 1, Free, Free, 4, 0, 0);
        WriteDirectoryEntry(directory, 4, smallName, 2, Free, Free, Free, 1, (uint)smallStream.Length);
        for (int i = 5; i < 8; i++)
        {
            WriteDirectoryEntry(directory, i, string.Empty, 0, Free, Free, Free, 0, 0);
        }

        return file;

        static int SectorOffset(int sector) => (sector + 1) * Sector;

        static void Chain(uint[] table, int first, int count, uint terminator)
        {
            for (int i = 0; i < count; i++)
            {
                table[first + i] = i == count - 1 ? terminator : (uint)(first + i + 1);
            }
        }

        static void WriteTable(Span<byte> target, uint[] table)
        {
            for (int i = 0; i < table.Length; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(target[(i * 4)..], table[i]);
            }
        }

        static void WriteDirectoryEntry(
            Span<byte> directory, int index, string name, byte type, uint left, uint right, uint child, uint start, uint size)
        {
            Span<byte> entry = directory.Slice(index * 128, 128);
            byte[] nameBytes = Encoding.Unicode.GetBytes(name);
            nameBytes.CopyTo(entry);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[0x40..], (ushort)(name.Length == 0 ? 0 : nameBytes.Length + 2));
            entry[0x42] = type;
            entry[0x43] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[0x44..], left);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[0x48..], right);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[0x4C..], child);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[0x74..], start);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[0x78..], size);
        }
    }
}

/// <summary>A temporary directory that is deleted when the test ends.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "openedmw-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Write(string relativePath, byte[] content)
    {
        string full = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Leftover temp files are harmless.
        }
    }
}
