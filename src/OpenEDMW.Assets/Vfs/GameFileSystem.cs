using System.Diagnostics.CodeAnalysis;
using OpenEDMW.Assets.Archives;
using OpenEDMW.Assets.Install;

namespace OpenEDMW.Assets.Vfs;

/// <summary>A file visible through the virtual file system, and where it comes from.</summary>
public sealed class GameFile
{
    internal GameFile(string path, long length, SsaArchive? archive, SsaEntry? entry, string? loosePath)
    {
        Path = path;
        Length = length;
        Archive = archive;
        Entry = entry;
        LoosePath = loosePath;
    }

    /// <summary>Virtual path with forward slashes, for example <c>models/men_xcinfantry_07.cem</c>.</summary>
    public string Path { get; }

    /// <summary>Stored size in bytes (compressed size for packed archive entries).</summary>
    public long Length { get; }

    /// <summary>Archive holding the file, or null for a loose file on disk.</summary>
    public SsaArchive? Archive { get; }

    /// <summary>Archive entry, or null for a loose file on disk.</summary>
    public SsaEntry? Entry { get; }

    /// <summary>Full path of a loose file on disk, or null for an archive entry.</summary>
    public string? LoosePath { get; }

    /// <summary>Short description of the source, for display.</summary>
    public string Source => Archive is not null ? System.IO.Path.GetFileName(Archive.FilePath) : "loose file";
}

/// <summary>
/// Read-only view over a game installation: every mounted <c>.ssa</c> archive merged into one
/// tree of virtual paths. Later mounts override earlier ones, and loose files under an overlay
/// folder override archives, which is how the original game and mods replace assets.
/// </summary>
public sealed class GameFileSystem : IDisposable
{
    private readonly List<SsaArchive> _archives = [];
    private readonly Dictionary<string, GameFile> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Archives mounted so far, in mount order.</summary>
    public IReadOnlyList<SsaArchive> Archives => _archives;

    /// <summary>Every visible file. Order is not defined; sort as needed.</summary>
    public IReadOnlyCollection<GameFile> Files => _files.Values;

    /// <summary>
    /// Mounts the archives of an installation. Campaign archives are skipped unless
    /// <paramref name="includeCampaigns"/> is set, because skirmish play does not need them.
    /// </summary>
    public static GameFileSystem Mount(GameInstall install, bool includeCampaigns = false)
    {
        ArgumentNullException.ThrowIfNull(install);

        var fileSystem = new GameFileSystem();
        try
        {
            foreach (string path in includeCampaigns ? install.ArchivePaths : install.SkirmishArchivePaths)
            {
                fileSystem.MountArchive(path);
            }

            return fileSystem;
        }
        catch
        {
            fileSystem.Dispose();
            throw;
        }
    }

    /// <summary>Mounts one archive on top of everything mounted before it.</summary>
    public SsaArchive MountArchive(string archivePath)
    {
        SsaArchive archive = SsaArchive.Open(archivePath);
        _archives.Add(archive);
        foreach (SsaEntry entry in archive.Entries)
        {
            _files[entry.Name] = new GameFile(entry.Name, entry.Length, archive, entry, null);
        }

        return archive;
    }

    /// <summary>
    /// Mounts a folder of loose files on top of everything mounted before it. Paths are taken
    /// relative to <paramref name="directory"/>; archive files inside it are ignored.
    /// </summary>
    /// <returns>The number of files added or overridden.</returns>
    public int MountDirectory(string directory)
    {
        string root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            return 0;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        int count = 0;
        foreach (string file in Directory.EnumerateFiles(root, "*", options))
        {
            if (file.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string virtualPath = SsaEntry.NormalizeName(Path.GetRelativePath(root, file));
            _files[virtualPath] = new GameFile(virtualPath, new FileInfo(file).Length, null, null, file);
            count++;
        }

        return count;
    }

    /// <summary>Looks up a file by virtual path. Case and slash direction do not matter.</summary>
    public bool TryGetFile(string path, [NotNullWhen(true)] out GameFile? file)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _files.TryGetValue(SsaEntry.NormalizeName(path), out file);
    }

    /// <summary>True if a file with this virtual path exists.</summary>
    public bool Exists(string path) => TryGetFile(path, out _);

    /// <summary>Opens a file's content, unpacked if it is a packed archive entry.</summary>
    public Stream Open(GameFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Archive is not null && file.Entry is not null
            ? file.Archive.OpenEntry(file.Entry)
            : new FileStream(file.LoosePath!, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    /// <summary>Reads a file's whole content, unpacked if necessary.</summary>
    public byte[] ReadAllBytes(GameFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Archive is not null && file.Entry is not null
            ? file.Archive.ReadAllBytes(file.Entry)
            : File.ReadAllBytes(file.LoosePath!);
    }

    /// <summary>Reads a file by virtual path.</summary>
    /// <exception cref="FileNotFoundException">No file has that path.</exception>
    public byte[] ReadAllBytes(string path)
    {
        if (!TryGetFile(path, out GameFile? file))
        {
            throw new FileNotFoundException($"'{path}' was not found in the mounted game data.", path);
        }

        return ReadAllBytes(file);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (SsaArchive archive in _archives)
        {
            archive.Dispose();
        }

        _archives.Clear();
        _files.Clear();
    }
}
