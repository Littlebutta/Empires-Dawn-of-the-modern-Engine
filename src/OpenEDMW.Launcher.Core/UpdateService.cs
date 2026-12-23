using System.Diagnostics;
using System.Reflection;

namespace OpenEDMW.Launcher.Core;

/// <summary>Coordinates update checks, the launcher's self-update, game installs and starting the game.</summary>
public sealed class UpdateService
{
    private readonly GitHubReleaseClient _client;
    private readonly LauncherConfig _config;
    private readonly LauncherPaths _paths;

    /// <summary>Creates the service.</summary>
    /// <param name="client">Source of releases.</param>
    /// <param name="config">Launcher settings.</param>
    /// <param name="paths">Directory layout.</param>
    /// <param name="launcherVersion">Version of the running launcher.</param>
    public UpdateService(GitHubReleaseClient client, LauncherConfig config, LauncherPaths paths, SemanticVersion launcherVersion)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        LauncherVersion = launcherVersion;
    }

    /// <summary>Version of the running launcher.</summary>
    public SemanticVersion LauncherVersion { get; }

    /// <summary>Installed game version, or null when the game is not installed or its executable is missing.</summary>
    public SemanticVersion? InstalledGameVersion
    {
        get
        {
            string? text = LauncherState.Load(_paths.StateFile).GameVersion;
            return File.Exists(GameExecutablePath) && SemanticVersion.TryParse(text, out SemanticVersion version)
                ? version
                : null;
        }
    }

    /// <summary>Full path of the game executable.</summary>
    public string GameExecutablePath => Path.Combine(_paths.GameDirectory, _config.GameExecutable);

    /// <summary>Reads the version stamped into an assembly at build time (<c>-p:Version=1.2.3</c>).</summary>
    public static SemanticVersion GetAssemblyVersion(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (SemanticVersion.TryParse(informational, out SemanticVersion version))
        {
            return version;
        }

        Version? plain = assembly.GetName().Version;
        return plain is null ? default : new SemanticVersion(plain.Major, plain.Minor, Math.Max(plain.Build, 0));
    }

    /// <summary>Removes leftovers of earlier updates. Call once at startup. Never throws.</summary>
    public void CleanupAfterUpdate()
    {
        SelfUpdater.CleanupOldFiles(_paths.Root);
        try
        {
            if (Directory.Exists(_paths.WorkDirectory))
            {
                Directory.Delete(_paths.WorkDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Scratch files are overwritten by the next update anyway.
        }
    }

    /// <summary>
    /// Asks GitHub what is available. The launcher and the game are tracked independently: each uses the
    /// newest release that actually carries its asset, so a launcher-only release does not hide a game build.
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ReleaseInfo> releases = await _client.GetReleasesAsync(cancellationToken).ConfigureAwait(false);

        AvailablePackage? launcher = Newest(releases, _config.LauncherAssetName);
        AvailablePackage? game = Newest(releases, _config.GameAssetName);
        SemanticVersion? installedGame = InstalledGameVersion;

        return new UpdateCheckResult(
            LauncherVersion,
            installedGame,
            launcher is not null && launcher.Version > LauncherVersion ? launcher : null,
            game is not null && (installedGame is null || game.Version > installedGame.Value) ? game : null,
            game);
    }

    /// <summary>
    /// Downloads a launcher package and swaps it in over the running launcher.
    /// The caller must restart the launcher afterwards (see <see cref="RestartLauncher"/>).
    /// </summary>
    public async Task ApplyLauncherUpdateAsync(
        AvailablePackage package,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        string zip = Path.Combine(_paths.WorkDirectory, "launcher.zip");
        string staged = Path.Combine(_paths.WorkDirectory, "launcher");

        await _client.DownloadAssetAsync(package.Asset, zip, progress, cancellationToken).ConfigureAwait(false);
        await Task.Run(
            () =>
            {
                PackageExtractor.Extract(zip, staged);
                SelfUpdater.Apply(staged, _paths.Root, [LauncherConfig.FileName]);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Downloads a game package, verifies it contains the game executable and installs it.</summary>
    public async Task InstallGameAsync(
        AvailablePackage package,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        string zip = Path.Combine(_paths.WorkDirectory, "game.zip");
        string staged = Path.Combine(_paths.WorkDirectory, "game");

        await _client.DownloadAssetAsync(package.Asset, zip, progress, cancellationToken).ConfigureAwait(false);
        await Task.Run(
            () =>
            {
                PackageExtractor.Extract(zip, staged);
                if (!File.Exists(Path.Combine(staged, _config.GameExecutable)))
                {
                    throw new UpdateException(
                        $"The game package for {package.Release.Tag} does not contain {_config.GameExecutable}.");
                }

                GameInstaller.Install(staged, _paths.GameDirectory);
                new LauncherState { GameVersion = package.Version.ToString() }.Save(_paths.StateFile);
                File.Delete(zip);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts the installed game and returns its process.</summary>
    public Process StartGame()
    {
        string executable = GameExecutablePath;
        if (!File.Exists(executable))
        {
            throw new UpdateException("The game is not installed yet.");
        }

        return Process.Start(CreateGameStartInfo(executable, _config.GameArguments))
            ?? throw new UpdateException("The game could not be started.");
    }

    /// <summary>
    /// Settings the game is started with. <c>DOTNET_GCgen0size</c> fixes the young generation of .NET's memory
    /// collector at 16 MB. By default its size follows the processor's largest cache (half of it, roughly), so on
    /// processors with very large caches each clean-up of it copies tens of megabytes and freezes a long match for
    /// 40-60 ms at a time; at 16 MB, about what a desktop with a 32 MB cache gets anyway, the pauses take 3-17 ms
    /// for the same total time. .NET reads this setting only from the environment (not from the game's
    /// runtimeconfig.json), so the launcher passes it. A value already set on the computer is left as it is.
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> GameEnvironment { get; } =
    [
        new("DOTNET_GCgen0size", "0x1000000"),
    ];

    /// <summary>How <see cref="StartGame"/> starts the game executable.</summary>
    internal static ProcessStartInfo CreateGameStartInfo(string executable, string arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            Arguments = arguments,
            UseShellExecute = false,
        };

        foreach ((string name, string value) in GameEnvironment)
        {
            if (string.IsNullOrEmpty(startInfo.Environment.TryGetValue(name, out string? existing) ? existing : null))
            {
                startInfo.Environment[name] = value;
            }
        }

        return startInfo;
    }

    /// <summary>Starts a fresh copy of the launcher (after a self-update). The caller should then exit.</summary>
    public static void RestartLauncher(string launcherExecutable, string arguments = "--updated")
    {
        Process.Start(new ProcessStartInfo(launcherExecutable)
        {
            WorkingDirectory = Path.GetDirectoryName(launcherExecutable)!,
            Arguments = arguments,
            UseShellExecute = false,
        });
    }

    private static AvailablePackage? Newest(IReadOnlyList<ReleaseInfo> releases, string assetName)
    {
        foreach (ReleaseInfo release in releases)
        {
            ReleaseAsset? asset = release.FindAsset(assetName);
            if (asset is not null)
            {
                return new AvailablePackage(release, asset);
            }
        }

        return null;
    }
}
