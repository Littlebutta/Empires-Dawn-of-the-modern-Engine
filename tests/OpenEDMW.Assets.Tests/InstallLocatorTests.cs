using OpenEDMW.Assets.Install;

namespace OpenEDMW.Assets.Tests;

public sealed class InstallLocatorTests
{
    private static readonly byte[] FakeArchive = TestArchives.BuildRass(("a.txt", new byte[20]));

    [Fact]
    public void TryValidate_AcceptsRootDataFolderAndExecutablePath()
    {
        using var temp = new TempDirectory();
        string main = temp.Write(Path.Combine("Data", "data.ssa"), FakeArchive);
        string more = temp.Write(Path.Combine("Data", "moredata.ssa"), FakeArchive);
        string campaign = temp.Write(Path.Combine("Data", "Campaigns", "Yi.ssa"), FakeArchive);
        string exe = temp.Write("Empires_DMW.exe", [0x4D, 0x5A]);
        temp.Write("version.inf", "[Version Info]\r\nExtVersion=1.3\r\nIntVersion=4.51e\r\n"u8.ToArray());

        Assert.True(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out GameInstall? install, out string? error));
        Assert.Null(error);
        Assert.Equal(temp.Path, install.RootPath);
        Assert.Equal(Path.Combine(temp.Path, "Data"), install.DataPath);
        Assert.Equal(exe, install.ExecutablePath);
        Assert.Equal("1.3 (4.51e)", install.Version);
        Assert.Equal([main, more, campaign], install.ArchivePaths);
        Assert.Equal(main, install.MainArchivePath);
        Assert.Equal([main, more], install.SkirmishArchivePaths);

        Assert.True(InstallLocator.TryValidate(Path.Combine(temp.Path, "Data"), InstallSource.Explicit, out GameInstall? fromData, out _));
        Assert.Equal(temp.Path, fromData.RootPath);

        Assert.True(InstallLocator.TryValidate(exe, InstallSource.Explicit, out GameInstall? fromExe, out _));
        Assert.Equal(temp.Path, fromExe.RootPath);
    }

    [Fact]
    public void TryValidate_IgnoresCaseOfFolderAndArchiveNames()
    {
        using var temp = new TempDirectory();
        temp.Write(Path.Combine("data", "DATA.SSA"), FakeArchive);

        Assert.True(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out GameInstall? install, out _));
        Assert.Single(install.ArchivePaths);
        Assert.Null(install.ExecutablePath);
        Assert.Null(install.Version);
    }

    [Fact]
    public void TryValidate_ExplainsWhatIsMissing()
    {
        using var temp = new TempDirectory();

        Assert.False(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out _, out string? noData));
        Assert.Contains("Data", noData);

        temp.Write(Path.Combine("Data", "moredata.ssa"), FakeArchive);
        Assert.False(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out _, out string? noArchive));
        Assert.Contains("data.ssa", noArchive);

        Assert.False(InstallLocator.TryValidate(Path.Combine(temp.Path, "nope"), InstallSource.Explicit, out _, out string? noDirectory));
        Assert.Contains("not found", noDirectory);
    }

    [Fact]
    public void Locate_PrefersExplicitPathAndSearchesUnderExtraRoots()
    {
        using var temp = new TempDirectory();
        temp.Write(Path.Combine(InstallLocator.DefaultFolderName, "Data", "data.ssa"), FakeArchive);
        string expectedRoot = Path.Combine(temp.Path, InstallLocator.DefaultFolderName);

        GameInstall? direct = InstallLocator.Locate(expectedRoot);
        Assert.NotNull(direct);
        Assert.Equal(expectedRoot, direct.RootPath);
        Assert.Equal(InstallSource.Explicit, direct.Source);

        InstallCandidate first = InstallLocator.EnumerateCandidates(expectedRoot).First();
        Assert.Equal(new InstallCandidate(expectedRoot, InstallSource.Explicit), first);

        IEnumerable<InstallCandidate> candidates = InstallLocator.EnumerateCandidates(null, [temp.Path]);
        Assert.Contains(candidates, c => c.Path == expectedRoot);
    }
}
