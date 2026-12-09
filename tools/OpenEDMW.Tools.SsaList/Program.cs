using System.Diagnostics;
using OpenEDMW.Assets.Archives;
using OpenEDMW.Assets.Install;

// Usage:
//   ssalist                      locate the install and summarise every archive
//   ssalist <game dir>           same, using an explicit install folder
//   ssalist <file.ssa> [filter]  list the entries of one archive (optional substring filter)
//   ssalist <file.ssa> --extract=<out dir> [--per-ext=N] [filter ...]
//                                unpack matching entries (any filter may match) to a folder,
//                                optionally at most N per file extension
//   add --verify to also read and unpack every entry as an integrity check

bool verify = args.Contains("--verify", StringComparer.OrdinalIgnoreCase);
string[] positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
string? target = positional.Length > 0 ? positional[0] : null;

try
{
    string? extractTo = args.FirstOrDefault(a => a.StartsWith("--extract=", StringComparison.OrdinalIgnoreCase))?[10..];
    string? perExtText = args.FirstOrDefault(a => a.StartsWith("--per-ext=", StringComparison.OrdinalIgnoreCase))?[10..];
    int perExtension = int.TryParse(perExtText, out int parsed) && parsed > 0 ? parsed : int.MaxValue;

    if (target is not null && extractTo is not null && File.Exists(target))
    {
        Extract(target, extractTo, positional.Skip(1).ToArray(), perExtension);
        return 0;
    }

    if (target is not null && File.Exists(target) && target.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase))
    {
        ListArchive(target, positional.Length > 1 ? positional[1] : null, verify);
        return 0;
    }

    GameInstall? install = InstallLocator.Locate(target);
    if (install is null)
    {
        Console.Error.WriteLine("No Empires: Dawn of the Modern World installation found. Looked in:");
        foreach (InstallCandidate candidate in InstallLocator.EnumerateCandidates(target))
        {
            InstallLocator.TryValidate(candidate.Path, candidate.Source, out _, out string? reason);
            Console.Error.WriteLine($"  [{candidate.Source}] {candidate.Path}: {reason}");
        }

        Console.Error.WriteLine($"Pass the folder as an argument or set {InstallLocator.EnvironmentVariableName}.");
        return 1;
    }

    Console.WriteLine($"Install : {install.RootPath}");
    Console.WriteLine($"Found by: {install.Source}");
    Console.WriteLine($"Version : {install.Version ?? "unknown"}");
    Console.WriteLine($"Exe     : {install.ExecutablePath ?? "missing"}");
    Console.WriteLine();

    foreach (string archivePath in install.ArchivePaths)
    {
        Summarise(archivePath, install.DataPath, verify);
    }

    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 2;
}

static void Summarise(string archivePath, string dataPath, bool verify)
{
    var timer = Stopwatch.StartNew();
    using SsaArchive archive = SsaArchive.Open(archivePath);
    timer.Stop();

    Console.WriteLine(
        $"{Path.GetRelativePath(dataPath, archivePath),-28} {archive.Format,-12} " +
        $"{archive.Entries.Count,7} entries  {archive.FileLength / (1024.0 * 1024.0),8:F1} MB  index read in {timer.ElapsedMilliseconds} ms");

    var byExtension = archive.Entries
        .GroupBy(e => Path.GetExtension(e.Name).ToLowerInvariant())
        .OrderByDescending(g => g.Count())
        .Take(12)
        .Select(g => $"{(g.Key.Length == 0 ? "(none)" : g.Key)} x{g.Count()}");
    Console.WriteLine($"    {string.Join(", ", byExtension)}");

    if (verify)
    {
        Verify(archive);
    }
}

static void ListArchive(string archivePath, string? filter, bool verify)
{
    using SsaArchive archive = SsaArchive.Open(archivePath);
    Console.WriteLine($"{archive.FilePath}: {archive.Format}, {archive.Entries.Count} entries");

    foreach (SsaEntry entry in archive.Entries)
    {
        if (filter is not null && !entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        SsaEntryEncoding encoding = archive.GetEncoding(entry);
        string size = encoding.IsCompressed
            ? $"{entry.Length,11} -> {encoding.UncompressedLength,11}"
            : $"{entry.Length,11}    {string.Empty,11}";
        Console.WriteLine($"{entry.Offset,11}  {size}  {entry.Name}");
    }

    if (verify)
    {
        Verify(archive);
    }
}

static void Extract(string archivePath, string outputDirectory, string[] filters, int perExtension)
{
    using SsaArchive archive = SsaArchive.Open(archivePath);
    string root = Path.GetFullPath(outputDirectory);
    var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    int written = 0;

    foreach (SsaEntry entry in archive.Entries)
    {
        if (filters.Length > 0 && !filters.Any(f => entry.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            continue;
        }

        string extension = Path.GetExtension(entry.Name);
        int seen = counts.GetValueOrDefault(extension);
        if (seen >= perExtension)
        {
            continue;
        }

        string destination = Path.GetFullPath(Path.Combine(root, entry.Name));
        if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            Console.WriteLine($"skipped unsafe name: {entry.Name}");
            continue;
        }

        counts[extension] = seen + 1;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using Stream content = archive.OpenEntry(entry);
        using FileStream output = File.Create(destination);
        content.CopyTo(output);
        written++;
    }

    Console.WriteLine($"Extracted {written} entries to {root}");
}

static void Verify(SsaArchive archive)
{
    var timer = Stopwatch.StartNew();
    int packed = 0;
    int failed = 0;
    long bytes = 0;
    byte[] buffer = new byte[1 << 16];

    foreach (SsaEntry entry in archive.Entries)
    {
        try
        {
            if (archive.GetEncoding(entry).IsCompressed)
            {
                packed++;
            }

            using Stream content = archive.OpenEntry(entry);
            int read;
            while ((read = content.Read(buffer)) > 0)
            {
                bytes += read;
            }
        }
        catch (IOException ex)
        {
            failed++;
            Console.WriteLine($"    FAILED {entry.Name}: {ex.Message}");
        }
    }

    Console.WriteLine(
        $"    verified {archive.Entries.Count - failed}/{archive.Entries.Count} entries " +
        $"({packed} packed, {bytes / (1024.0 * 1024.0):F1} MB of content) in {timer.ElapsedMilliseconds} ms");
}
