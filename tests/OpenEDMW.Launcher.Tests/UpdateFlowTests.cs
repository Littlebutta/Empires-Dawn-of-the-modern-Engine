using System.Net;
using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher.Tests;

public class UpdateFlowTests
{
    private const string LauncherAsset = "OpenEDMW-Launcher-win-x64.zip";
    private const string GameAsset = "OpenEDMW-Game-win-x64.zip";

    private static UpdateService Service(FakeGitHub github, TempDirectory root, string launcherVersion, LauncherConfig? config = null)
    {
        config ??= FakeGitHub.Config();
        return new UpdateService(github.CreateClient(config), config, new LauncherPaths(root.Path), SemanticVersion.Parse(launcherVersion));
    }

    [Fact]
    public async Task ReleasesAreFilteredAndSortedNewestFirst()
    {
        var github = new FakeGitHub()
            .AddRelease("v0.2.0")
            .AddRelease("v0.10.0")
            .AddRelease("v0.11.0", draft: true)
            .AddRelease("v0.12.0-beta.1", preRelease: true)
            .AddRelease("nightly")
            .AddRelease("v0.3.0");

        IReadOnlyList<ReleaseInfo> stable = await github.CreateClient(FakeGitHub.Config()).GetReleasesAsync();
        Assert.Equal(["v0.10.0", "v0.3.0", "v0.2.0"], stable.Select(r => r.Tag));

        LauncherConfig beta = FakeGitHub.Config();
        beta.IncludePreReleases = true;
        IReadOnlyList<ReleaseInfo> all = await github.CreateClient(beta).GetReleasesAsync();
        Assert.Equal("v0.12.0-beta.1", all[0].Tag);
        Assert.DoesNotContain(all, r => r.Tag == "v0.11.0");
    }

    [Fact]
    public async Task RequestsCarryUserAgentAndOptionalToken()
    {
        var github = new FakeGitHub().AddRelease("v1.0.0");
        await github.CreateClient(FakeGitHub.Config(), token: "secret").GetReleasesAsync();

        HttpRequestMessage request = Assert.Single(github.Requests);
        Assert.Contains("OpenEDMW-Launcher", request.Headers.UserAgent.ToString());
        Assert.Equal("Bearer secret", request.Headers.Authorization!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task FailedCheckSurfacesAsUpdateException(HttpStatusCode status)
    {
        var github = new FakeGitHub { ReleaseListStatus = status };
        await Assert.ThrowsAsync<UpdateException>(() => github.CreateClient(FakeGitHub.Config()).GetReleasesAsync());
    }

    [Fact]
    public async Task MissingUpdateSourceIsReported()
    {
        var config = new LauncherConfig { RepoOwner = "", RepoName = "" };
        var github = new FakeGitHub();
        UpdateException ex = await Assert.ThrowsAsync<UpdateException>(() => github.CreateClient(config).GetReleasesAsync());
        Assert.Contains("launcher.json", ex.Message);
        Assert.Empty(github.Requests);
    }

    [Fact]
    public async Task LauncherAndGameAreTrackedIndependently()
    {
        using var root = new TempDirectory();
        byte[] game = FakeGitHub.Zip(("OpenEDMW.exe", "game 0.2"));
        byte[] launcher = FakeGitHub.Zip(("OpenEDMW.Launcher.exe", "launcher 0.3"));
        var github = new FakeGitHub()
            .AddRelease("v0.2.0", assets: [(GameAsset, game, false), (LauncherAsset, launcher, false)])
            .AddRelease("v0.3.0", assets: [(LauncherAsset, launcher, false)]);

        UpdateCheckResult result = await Service(github, root, "0.2.0").CheckAsync();

        Assert.Equal("v0.3.0", result.LauncherUpdate!.Release.Tag);
        Assert.Equal("v0.2.0", result.GameUpdate!.Release.Tag);
        Assert.Null(result.InstalledGameVersion);
    }

    [Fact]
    public async Task NothingOfferedWhenUpToDate()
    {
        using var root = new TempDirectory();
        root.File("game/OpenEDMW.exe", "game");
        new LauncherState { GameVersion = "0.3.0" }.Save(new LauncherPaths(root.Path).StateFile);
        byte[] zip = FakeGitHub.Zip(("OpenEDMW.exe", "x"));
        var github = new FakeGitHub().AddRelease("v0.3.0", assets: [(GameAsset, zip, false), (LauncherAsset, zip, false)]);

        UpdateCheckResult result = await Service(github, root, "0.3.0").CheckAsync();

        Assert.Null(result.LauncherUpdate);
        Assert.Null(result.GameUpdate);
        Assert.NotNull(result.LatestGame);
        Assert.Equal(SemanticVersion.Parse("0.3.0"), result.InstalledGameVersion);
    }

    [Fact]
    public async Task GameInstallThenUpdateReplacesTheWholeDirectory()
    {
        using var root = new TempDirectory();
        var paths = new LauncherPaths(root.Path);
        var github = new FakeGitHub().AddRelease(
            "v0.1.0",
            assets: [(GameAsset, FakeGitHub.Zip(("OpenEDMW.exe", "one"), ("data/old.pck", "old")), false)]);
        UpdateService service = Service(github, root, "0.1.0");

        var progress = new List<DownloadProgress>();
        UpdateCheckResult first = await service.CheckAsync();
        await service.InstallGameAsync(first.GameUpdate!, new SynchronousProgress(progress));

        Assert.Equal("one", File.ReadAllText(service.GameExecutablePath));
        Assert.Equal(SemanticVersion.Parse("0.1.0"), service.InstalledGameVersion);
        Assert.NotEmpty(progress);
        Assert.Equal(1d, progress[^1].Fraction);

        github.AddRelease("v0.2.0", assets: [(GameAsset, FakeGitHub.Zip(("OpenEDMW.exe", "two"), ("data/new.pck", "new")), false)]);
        UpdateCheckResult second = await service.CheckAsync();
        Assert.Equal("v0.2.0", second.GameUpdate!.Release.Tag);
        await service.InstallGameAsync(second.GameUpdate!);

        Assert.Equal("two", File.ReadAllText(service.GameExecutablePath));
        Assert.True(File.Exists(Path.Combine(paths.GameDirectory, "data", "new.pck")));
        Assert.False(File.Exists(Path.Combine(paths.GameDirectory, "data", "old.pck")));
        Assert.False(Directory.Exists(paths.GameDirectory + ".old"));
        Assert.Null((await service.CheckAsync()).GameUpdate);
    }

    [Fact]
    public async Task CorruptedDownloadIsRejectedAndInstalledGameSurvives()
    {
        using var root = new TempDirectory();
        var paths = new LauncherPaths(root.Path);
        root.File("game/OpenEDMW.exe", "good");
        new LauncherState { GameVersion = "0.1.0" }.Save(paths.StateFile);
        var github = new FakeGitHub().AddRelease("v0.2.0", assets: [(GameAsset, FakeGitHub.Zip(("OpenEDMW.exe", "evil")), true)]);
        UpdateService service = Service(github, root, "0.1.0");

        UpdateCheckResult check = await service.CheckAsync();
        UpdateException ex = await Assert.ThrowsAsync<UpdateException>(() => service.InstallGameAsync(check.GameUpdate!));

        Assert.Contains("integrity", ex.Message);
        Assert.Equal("good", File.ReadAllText(service.GameExecutablePath));
        Assert.Equal(SemanticVersion.Parse("0.1.0"), service.InstalledGameVersion);
        Assert.False(File.Exists(Path.Combine(paths.WorkDirectory, "game.zip")));
    }

    [Fact]
    public async Task GamePackageWithoutExecutableIsRejected()
    {
        using var root = new TempDirectory();
        var github = new FakeGitHub().AddRelease("v0.2.0", assets: [(GameAsset, FakeGitHub.Zip(("readme.txt", "hi")), false)]);
        UpdateService service = Service(github, root, "0.1.0");

        UpdateCheckResult check = await service.CheckAsync();
        await Assert.ThrowsAsync<UpdateException>(() => service.InstallGameAsync(check.GameUpdate!));
        Assert.Null(service.InstalledGameVersion);
        Assert.False(Directory.Exists(new LauncherPaths(root.Path).GameDirectory));
    }

    [Fact]
    public async Task LauncherSelfUpdateSwapsFilesAndKeepsUserSettings()
    {
        using var root = new TempDirectory();
        var paths = new LauncherPaths(root.Path);
        root.File("OpenEDMW.Launcher.exe", "old launcher");
        root.File("launcher.json", "{ \"repoOwner\": \"mine\" }");
        byte[] package = FakeGitHub.Zip(
            ("OpenEDMW.Launcher.exe", "new launcher"),
            ("launcher.json", "{ \"repoOwner\": \"shipped\" }"),
            ("extra/readme.txt", "new file"));
        var github = new FakeGitHub().AddRelease("v0.2.0", assets: [(LauncherAsset, package, false)]);
        UpdateService service = Service(github, root, "0.1.0");

        UpdateCheckResult check = await service.CheckAsync();
        await service.ApplyLauncherUpdateAsync(check.LauncherUpdate!);

        Assert.Equal("new launcher", File.ReadAllText(Path.Combine(root.Path, "OpenEDMW.Launcher.exe")));
        Assert.Equal("old launcher", File.ReadAllText(Path.Combine(root.Path, "OpenEDMW.Launcher.exe.old")));
        Assert.Contains("mine", File.ReadAllText(paths.ConfigFile));
        Assert.Equal("new file", File.ReadAllText(Path.Combine(root.Path, "extra", "readme.txt")));

        service.CleanupAfterUpdate();
        Assert.False(File.Exists(Path.Combine(root.Path, "OpenEDMW.Launcher.exe.old")));
        Assert.False(Directory.Exists(paths.WorkDirectory));
    }

    [Fact]
    public async Task AuthenticatedDownloadsUseTheApiAssetUrl()
    {
        using var root = new TempDirectory();
        byte[] zip = FakeGitHub.Zip(("OpenEDMW.exe", "x"));
        var github = new FakeGitHub().AddRelease("v1.0.0", assets: [(GameAsset, zip, false)]);
        GitHubReleaseClient client = github.CreateClient(FakeGitHub.Config(), token: "secret");

        ReleaseAsset asset = (await client.GetReleasesAsync())[0].FindAsset(GameAsset)!;
        await client.DownloadAssetAsync(asset, Path.Combine(root.Path, "a.zip"));

        HttpRequestMessage download = github.Requests[^1];
        Assert.Equal("api.test", download.RequestUri!.Host);
        Assert.Contains(download.Headers.Accept, a => a.MediaType == "application/octet-stream");
    }

    [Fact]
    public async Task InsecureDownloadUrlIsRefused()
    {
        using var root = new TempDirectory();
        var asset = new ReleaseAsset("a.zip", new Uri("http://downloads.test/a.zip"), null, 0, null);
        GitHubReleaseClient client = new FakeGitHub().CreateClient(FakeGitHub.Config());
        await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAssetAsync(asset, Path.Combine(root.Path, "a.zip")));
    }

    private sealed class SynchronousProgress(List<DownloadProgress> sink) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => sink.Add(value);
    }
}
