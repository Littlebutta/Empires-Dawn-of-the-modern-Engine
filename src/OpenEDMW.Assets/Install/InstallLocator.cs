using System.Diagnostics.CodeAnalysis;

namespace OpenEDMW.Assets.Install;

/// <summary>
/// Finds a local installation of Empires: Dawn of the Modern World (GOG or original disc)
/// and checks that the archives the engine needs are present.
/// </summary>
public static class InstallLocator
{
    /// <summary>Environment variable that overrides automatic detection.</summary>
    public const string EnvironmentVariableName = "OPENEDMW_GAME_DIR";

    /// <summary>Folder name used by both the GOG and the disc installer.</summary>
    public const string DefaultFolderName = "Empires Dawn of the Modern World";

    /// <summary>GOG.com product id of the game.</summary>
    public const string GogProductId = "1669042393";

    internal const string DataFolderName = "Data";
    internal const string MainArchiveName = "data.ssa";
    internal const string ExecutableName = "Empires_DMW.exe";
    internal const string VersionFileName = "version.inf";

    /// <summary>
    /// Returns the first valid installation, or null when none is found.
    /// </summary>
    /// <param name="explicitPath">Optional path from user settings; tried first.</param>
    /// <param name="extraSearchRoots">Optional extra folders to look in and directly under.</param>
    public static GameInstall? Locate(string? explicitPath = null, IEnumerable<string>? extraSearchRoots = null)
    {
        foreach (InstallCandidate candidate in EnumerateCandidates(explicitPath, extraSearchRoots))
        {
            if (TryValidate(candidate.Path, candidate.Source, out GameInstall? install, out _))
            {
                return install;
            }
        }

        return null;
    }

    /// <summary>
    /// Lists every directory worth testing, most trustworthy first, without duplicates.
    /// Directories are not validated here; pass them to <see cref="TryValidate"/>.
    /// </summary>
    public static IEnumerable<InstallCandidate> EnumerateCandidates(
        string? explicitPath = null,
        IEnumerable<string>? extraSearchRoots = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (InstallCandidate candidate in EnumerateRawCandidates(explicitPath, extraSearchRoots))
        {
            string? full = TryGetFullPath(candidate.Path);
            if (full is not null && seen.Add(full))
            {
                yield return new InstallCandidate(full, candidate.Source);
            }
        }
    }

    /// <summary>
    /// Checks that <paramref name="path"/> is a usable installation.
    /// Accepts the installation root, its <c>Data</c> folder, or the path of the game executable.
    /// </summary>
    /// <param name="path">Directory or file to test.</param>
    /// <param name="source">Recorded on the result as the discovery source.</param>
    /// <param name="install">The validated installation on success.</param>
    /// <param name="error">A short reason on failure.</param>
    public static bool TryValidate(
        string path,
        InstallSource source,
        [NotNullWhen(true)] out GameInstall? install,
        [NotNullWhen(false)] out string? error)
    {
        install = null;

        string? full = TryGetFullPath(path);
        if (full is null)
        {
            error = "The path is empty or malformed.";
            return false;
        }

        if (File.Exists(full))
        {
            full = Path.GetDirectoryName(full) ?? full;
        }

        if (!Directory.Exists(full))
        {
            error = $"Directory not found: {full}";
            return false;
        }

        string root = full;
        string? dataPath = FindChild(root, DataFolderName, wantDirectory: true);
        if (dataPath is null && FindChild(root, MainArchiveName, wantDirectory: false) is not null)
        {
            // The caller pointed at the Data folder itself.
            dataPath = root;
            root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? root;
        }

        if (dataPath is null)
        {
            error = $"No '{DataFolderName}' folder in {root}";
            return false;
        }

        string? mainArchive = FindChild(dataPath, MainArchiveName, wantDirectory: false);
        if (mainArchive is null)
        {
            error = $"Required archive '{MainArchiveName}' is missing from {dataPath}";
            return false;
        }

        if (new FileInfo(mainArchive).Length < 16)
        {
            error = $"Required archive '{MainArchiveName}' is empty or truncated.";
            return false;
        }

        install = new GameInstall(
            root,
            dataPath,
            source,
            FindChild(root, ExecutableName, wantDirectory: false),
            ReadVersion(root),
            CollectArchives(dataPath, mainArchive));
        error = null;
        return true;
    }

    private static IEnumerable<InstallCandidate> EnumerateRawCandidates(
        string? explicitPath,
        IEnumerable<string>? extraSearchRoots)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            yield return new InstallCandidate(explicitPath, InstallSource.Explicit);
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            yield return new InstallCandidate(fromEnvironment, InstallSource.EnvironmentVariable);
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (InstallCandidate candidate in WindowsRegistryProbe.EnumerateCandidates())
            {
                yield return candidate;
            }
        }

        if (extraSearchRoots is not null)
        {
            foreach (string searchRoot in extraSearchRoots)
            {
                if (string.IsNullOrWhiteSpace(searchRoot))
                {
                    continue;
                }

                yield return new InstallCandidate(searchRoot, InstallSource.Explicit);
                yield return new InstallCandidate(Path.Combine(searchRoot, DefaultFolderName), InstallSource.Explicit);
            }
        }

        foreach (string path in EnumerateCommonLocations())
        {
            yield return new InstallCandidate(path, InstallSource.CommonLocation);
        }

        foreach (string path in EnumerateNearApplication())
        {
            yield return new InstallCandidate(path, InstallSource.NearApplication);
        }
    }

    private static IEnumerable<string> EnumerateCommonLocations()
    {
        string[] relativeFolders =
        [
            Path.Combine("GOG Games", DefaultFolderName),
            Path.Combine("GOG Galaxy", "Games", DefaultFolderName),
            Path.Combine("Games", DefaultFolderName),
            Path.Combine("Activision", DefaultFolderName),
            Path.Combine("Sierra", DefaultFolderName),
            DefaultFolderName,
        ];

        var bases = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            AddIfSet(bases, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            AddIfSet(bases, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

            DriveInfo[] drives;
            try
            {
                drives = DriveInfo.GetDrives();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                drives = [];
            }

            foreach (DriveInfo drive in drives)
            {
                if (drive.DriveType == DriveType.Fixed)
                {
                    bases.Add(drive.RootDirectory.FullName);
                    bases.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)"));
                }
            }
        }
        else
        {
            // Wine and Proton prefixes, plus the usual GOG location on Linux and macOS.
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                bases.Add(home);
                bases.Add(Path.Combine(home, ".wine", "drive_c"));
                bases.Add(Path.Combine(home, ".wine", "drive_c", "Program Files (x86)"));
                bases.Add(Path.Combine(home, "Games"));
            }
        }

        foreach (string baseFolder in bases)
        {
            foreach (string relative in relativeFolders)
            {
                yield return Path.Combine(baseFolder, relative);
            }
        }
    }

    private static IEnumerable<string> EnumerateNearApplication()
    {
        string[] starts = [AppContext.BaseDirectory, Environment.CurrentDirectory];

        foreach (string start in starts)
        {
            string? current = TryGetFullPath(start);

            // Walk a few levels up so a development checkout that sits beside the game is found.
            for (int depth = 0; depth < 6 && current is not null; depth++)
            {
                yield return current;
                yield return Path.Combine(current, DefaultFolderName);
                current = Path.GetDirectoryName(current);
            }
        }
    }

    private static IReadOnlyList<string> CollectArchives(string dataPath, string mainArchive)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
        };

        var others = Directory
            .EnumerateFiles(dataPath, "*.ssa", options)
            .Where(p => !string.Equals(p, mainArchive, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => Path.GetRelativePath(dataPath, p).Count(c => c == Path.DirectorySeparatorChar))
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase);

        var result = new List<string> { mainArchive };
        result.AddRange(others);
        return result;
    }

    private static string? ReadVersion(string root)
    {
        string? versionFile = FindChild(root, VersionFileName, wantDirectory: false);
        if (versionFile is null)
        {
            return null;
        }

        try
        {
            string? external = null;
            string? internalVersion = null;

            foreach (string rawLine in File.ReadLines(versionFile))
            {
                string line = rawLine.Trim();
                int equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string key = line[..equals].Trim();
                string value = line[(equals + 1)..].Trim();

                if (key.Equals("ExtVersion", StringComparison.OrdinalIgnoreCase))
                {
                    external = value;
                }
                else if (key.Equals("IntVersion", StringComparison.OrdinalIgnoreCase))
                {
                    internalVersion = value;
                }
            }

            return (external, internalVersion) switch
            {
                (not null, not null) => $"{external} ({internalVersion})",
                (not null, null) => external,
                (null, not null) => internalVersion,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finds a direct child by name without regard to case, so installs copied to
    /// case-sensitive file systems (Linux, Steam Deck) still validate.
    /// </summary>
    private static string? FindChild(string directory, string name, bool wantDirectory)
    {
        string direct = Path.Combine(directory, name);
        if (wantDirectory ? Directory.Exists(direct) : File.Exists(direct))
        {
            return direct;
        }

        try
        {
            IEnumerable<string> children = wantDirectory
                ? Directory.EnumerateDirectories(directory)
                : Directory.EnumerateFiles(directory);

            return children.FirstOrDefault(
                child => string.Equals(Path.GetFileName(child), name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            string full = Path.GetFullPath(path.Trim().Trim('"'));
            string trimmed = Path.TrimEndingDirectorySeparator(full);
            return trimmed.Length == 0 ? full : trimmed;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static void AddIfSet(List<string> list, string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            list.Add(value);
        }
    }
}
