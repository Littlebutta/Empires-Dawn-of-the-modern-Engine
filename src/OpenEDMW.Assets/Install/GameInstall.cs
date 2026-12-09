namespace OpenEDMW.Assets.Install;

/// <summary>How an installation directory was discovered.</summary>
public enum InstallSource
{
    /// <summary>Path passed in by the caller (settings file, command line).</summary>
    Explicit,

    /// <summary>The <c>OPENEDMW_GAME_DIR</c> environment variable.</summary>
    EnvironmentVariable,

    /// <summary>GOG.com registry entry written by the GOG installer or Galaxy.</summary>
    GogRegistry,

    /// <summary>Registry entry written by the original Stainless Steel Studios disc installer.</summary>
    RetailRegistry,

    /// <summary>A well-known default installation folder.</summary>
    CommonLocation,

    /// <summary>A folder next to the running application or the working directory.</summary>
    NearApplication,
}

/// <summary>A directory that may contain the game, and where the hint came from.</summary>
/// <param name="Path">Directory to test.</param>
/// <param name="Source">Where the hint came from.</param>
public readonly record struct InstallCandidate(string Path, InstallSource Source);

/// <summary>
/// A validated local installation of Empires: Dawn of the Modern World.
/// Nothing is copied from it; archives are opened in place at runtime.
/// </summary>
public sealed class GameInstall
{
    internal GameInstall(
        string rootPath,
        string dataPath,
        InstallSource source,
        string? executablePath,
        string? version,
        IReadOnlyList<string> archivePaths)
    {
        RootPath = rootPath;
        DataPath = dataPath;
        Source = source;
        ExecutablePath = executablePath;
        Version = version;
        ArchivePaths = archivePaths;
    }

    /// <summary>Installation root (the folder that holds <c>Empires_DMW.exe</c>).</summary>
    public string RootPath { get; }

    /// <summary>The <c>Data</c> folder inside <see cref="RootPath"/>.</summary>
    public string DataPath { get; }

    /// <summary>How this installation was found.</summary>
    public InstallSource Source { get; }

    /// <summary>Full path of <c>Empires_DMW.exe</c>, or null if it is missing.</summary>
    public string? ExecutablePath { get; }

    /// <summary>Version string from <c>version.inf</c> (for example "1.3 (4.51e)"), or null if unavailable.</summary>
    public string? Version { get; }

    /// <summary>
    /// Every <c>.ssa</c> archive under <see cref="DataPath"/>, in mount order:
    /// <c>data.ssa</c> first, then the other top-level archives, then archives in subfolders.
    /// </summary>
    public IReadOnlyList<string> ArchivePaths { get; }

    /// <summary>Full path of the main archive, <c>Data/data.ssa</c>.</summary>
    public string MainArchivePath => ArchivePaths[0];

    /// <summary>
    /// Archives needed for skirmish play: the top-level archives in <see cref="DataPath"/>,
    /// leaving out the single-player campaign archives in subfolders.
    /// </summary>
    public IEnumerable<string> SkirmishArchivePaths =>
        ArchivePaths.Where(p => string.Equals(
            System.IO.Path.GetDirectoryName(p), DataPath, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public override string ToString() => $"{RootPath} ({Source}, {ArchivePaths.Count} archives)";
}
