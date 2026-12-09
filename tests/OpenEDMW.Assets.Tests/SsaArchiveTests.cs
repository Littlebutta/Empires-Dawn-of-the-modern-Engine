using System.Text;
using OpenEDMW.Assets.Archives;

namespace OpenEDMW.Assets.Tests;

public sealed class SsaArchiveTests
{
    [Fact]
    public void Explode_DecodesReferenceVector()
    {
        byte[] output = new byte[TestArchives.ImplodedSampleText.Length];
        int written = PkwareExplode.Decompress(TestArchives.ImplodedSample, output);

        Assert.Equal(output.Length, written);
        Assert.Equal(TestArchives.ImplodedSampleText, Encoding.ASCII.GetString(output));
    }

    [Fact]
    public void Explode_RejectsTruncatedInput()
    {
        byte[] output = new byte[TestArchives.ImplodedSampleText.Length];
        Assert.Throws<InvalidDataException>(
            () => PkwareExplode.Decompress(TestArchives.ImplodedSample.AsSpan(0, 5), output));
    }

    [Fact]
    public void Rass_ReadsIndexAndContent()
    {
        byte[] plain = Encoding.ASCII.GetBytes("plain file body, longer than twelve bytes");
        byte[] packed = TestArchives.Packed(TestArchives.ImplodedSample, TestArchives.ImplodedSampleText.Length);

        using var temp = new TempDirectory();
        string path = temp.Write("test.ssa", TestArchives.BuildRass(
            ("db\\Units.txt", plain),
            ("textures\\empty.tga", []),
            ("scripts\\packed.txt", packed)));

        using SsaArchive archive = SsaArchive.Open(path);

        Assert.Equal(SsaFormat.Rass, archive.Format);
        Assert.Equal(["db/Units.txt", "textures/empty.tga", "scripts/packed.txt"], archive.Entries.Select(e => e.Name));
        Assert.Equal("db\\Units.txt", archive.Entries[0].RawName);

        Assert.True(archive.TryGetEntry("DB\\units.TXT", out SsaEntry? units));
        Assert.Equal(plain.Length, units.Length);
        Assert.Equal(new SsaEntryEncoding(false, plain.Length), archive.GetEncoding(units));
        Assert.Equal(plain, archive.ReadAllBytes(units));

        Assert.True(archive.TryGetEntry("textures/empty.tga", out SsaEntry? empty));
        Assert.Equal(0, empty.Length);
        Assert.Empty(archive.ReadAllBytes(empty));

        SsaEntry packedEntry = archive.Entries[2];
        Assert.Equal(new SsaEntryEncoding(true, 13), archive.GetEncoding(packedEntry));
        Assert.Equal(packed, ReadAll(archive.OpenRaw(packedEntry)));
        Assert.Equal(TestArchives.ImplodedSampleText, Encoding.ASCII.GetString(ReadAll(archive.OpenEntry("scripts/packed.txt"))));

        Assert.False(archive.Contains("missing.txt"));
        Assert.Throws<FileNotFoundException>(() => archive.OpenEntry("missing.txt"));
    }

    [Fact]
    public void Rass_EntryStreamSupportsSeeking()
    {
        byte[] data = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();
        using var temp = new TempDirectory();
        using SsaArchive archive = SsaArchive.Open(temp.Write("seek.ssa", TestArchives.BuildRass(("a.bin", data))));

        using Stream stream = archive.OpenRaw(archive.Entries[0]);
        stream.Seek(-10, SeekOrigin.End);
        Assert.Equal(190, stream.ReadByte());
        stream.Position = 50;
        byte[] buffer = new byte[500];
        Assert.Equal(150, stream.Read(buffer));
        Assert.Equal(data.AsSpan(50).ToArray(), buffer.AsSpan(0, 150).ToArray());
        Assert.Equal(0, stream.Read(buffer));
    }

    [Fact]
    public void Rass_RejectsEntryOutsideFile()
    {
        byte[] archive = TestArchives.BuildRass(("a.bin", new byte[64]));
        using var temp = new TempDirectory();
        string path = temp.Write("cut.ssa", archive.AsSpan(0, archive.Length - 10).ToArray());

        Assert.Throws<SsaFormatException>(() => SsaArchive.Open(path));
    }

    [Fact]
    public void Open_RejectsUnknownSignature()
    {
        using var temp = new TempDirectory();
        string path = temp.Write("bad.ssa", Encoding.ASCII.GetBytes("this is not an archive at all"));

        Assert.Throws<SsaFormatException>(() => SsaArchive.Open(path));
    }

    [Fact]
    public void CompoundFile_ReadsStreamsAndSkipsPrefix()
    {
        byte[] junk = Encoding.ASCII.GetBytes("0123456789ABCDEF01234567");
        byte[] big = Enumerable.Range(0, 6000).Select(i => (byte)(i * 7)).ToArray();
        byte[] small = Encoding.ASCII.GetBytes("small stream that lives in the mini stream and spans more than one mini sector.");

        using var temp = new TempDirectory();
        string path = temp.Write("cfb.ssa", TestArchives.BuildCompoundFile(junk, "Big File.dls", big, "sub", "small.txt", small));

        using SsaArchive archive = SsaArchive.Open(path);

        Assert.Equal(SsaFormat.CompoundFile, archive.Format);
        Assert.Equal(junk, archive.StreamPrefix.ToArray());
        Assert.Equal(["Big File.dls", "sub/small.txt"], archive.Entries.Select(e => e.Name));

        SsaEntry bigEntry = archive.Entries[0];
        Assert.Equal(big.Length, bigEntry.Length);
        Assert.False(bigEntry.IsContiguous);
        Assert.Equal(big, archive.ReadAllBytes(bigEntry));

        Assert.True(archive.TryGetEntry("SUB\\SMALL.TXT", out SsaEntry? smallEntry));
        Assert.Equal(small, ReadAll(archive.OpenEntry(smallEntry)));
    }

    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }
}
