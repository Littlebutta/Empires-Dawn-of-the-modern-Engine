using System.IO.Compression;
using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher.Tests;

public class FileOperationTests
{
    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("a/../../escape.txt")]
    [InlineData("..\\escape.txt")]
    public void ExtractRejectsPathsThatLeaveTheDestination(string entryName)
    {
        using var root = new TempDirectory();
        string zip = Path.Combine(root.Path, "bad.zip");
        using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry(entryName).Open());
            writer.Write("x");
        }

        Assert.Throws<UpdateException>(() => PackageExtractor.Extract(zip, Path.Combine(root.Path, "out", "inner")));
        Assert.False(File.Exists(Path.Combine(root.Path, "out", "escape.txt")));
        Assert.False(File.Exists(Path.Combine(root.Path, "escape.txt")));
    }

    [Fact]
    public void ExtractRejectsCorruptAndEmptyPackages()
    {
        using var root = new TempDirectory();
        string corrupt = root.File("corrupt.zip", "this is not a zip");
        Assert.Throws<UpdateException>(() => PackageExtractor.Extract(corrupt, Path.Combine(root.Path, "a")));

        string empty = Path.Combine(root.Path, "empty.zip");
        ZipFile.Open(empty, ZipArchiveMode.Create).Dispose();
        Assert.Throws<UpdateException>(() => PackageExtractor.Extract(empty, Path.Combine(root.Path, "b")));
    }

    [Fact]
    public void SelfUpdateRollsBackWhenAFileCannotBeReplaced()
    {
        using var root = new TempDirectory();
        string install = Path.Combine(root.Path, "install");
        string staged = Path.Combine(root.Path, "staged");
        root.File("install/a.exe", "old a");
        root.File("staged/a.exe", "new a");
        root.File("staged/z/b.dll", "new b");
        // A file where the update needs a directory makes the second move fail.
        root.File("install/z", "blocker");

        Assert.Throws<UpdateException>(() => SelfUpdater.Apply(staged, install));

        Assert.Equal("old a", File.ReadAllText(Path.Combine(install, "a.exe")));
        Assert.False(File.Exists(Path.Combine(install, "a.exe.old")));
        Assert.Equal("blocker", File.ReadAllText(Path.Combine(install, "z")));
    }

    [Fact]
    public void GameInstallRestoresPreviousBuildWhenStagedBuildIsMissing()
    {
        using var root = new TempDirectory();
        root.File("game/OpenEDMW.exe", "old");
        Assert.Throws<UpdateException>(() => GameInstaller.Install(Path.Combine(root.Path, "missing"), Path.Combine(root.Path, "game")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root.Path, "game", "OpenEDMW.exe")));
    }

    [Fact]
    public void ConfigFallsBackToDefaultsAndRoundTrips()
    {
        using var root = new TempDirectory();
        string path = Path.Combine(root.Path, LauncherConfig.FileName);

        LauncherConfig defaults = LauncherConfig.Load(path);
        Assert.True(defaults.HasUpdateSource);
        Assert.Equal("OpenEDMW-Launcher-win-x64.zip", defaults.LauncherAssetName);

        File.WriteAllText(path, "{ // comment\n \"repoOwner\": \"someone\", \"includePreReleases\": true, }");
        LauncherConfig partial = LauncherConfig.Load(path);
        Assert.Equal("someone", partial.RepoOwner);
        Assert.True(partial.IncludePreReleases);
        Assert.Equal(defaults.RepoName, partial.RepoName);

        partial.Save(path);
        Assert.Equal("someone", LauncherConfig.Load(path).RepoOwner);

        File.WriteAllText(path, "{ not json");
        Assert.Throws<InvalidDataException>(() => LauncherConfig.Load(path));
    }

    [Fact]
    public void CorruptStateFileMeansNothingInstalled()
    {
        using var root = new TempDirectory();
        string path = root.File("launcher-state.json", "garbage");
        Assert.Null(LauncherState.Load(path).GameVersion);
    }
}
