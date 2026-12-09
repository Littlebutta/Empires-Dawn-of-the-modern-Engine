using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Tools.Extract;

/// <summary>
/// Copies files out of the installed game's archives for study. Nothing it writes belongs in the
/// repository: the files stay the property of the game's owners.
/// Usage: edmwextract --out=&lt;dir&gt; [--game=&lt;dir&gt;] [--list] &lt;text&gt;...
/// A file is taken when its path contains any of the texts (case is ignored); "*" takes everything.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? gameDir = Option(args, "--game=");
        string? outDir = Option(args, "--out=");
        bool listOnly = args.Contains("--list");
        string[] texts = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (texts.Length == 0 || (outDir is null && !listOnly))
        {
            Console.Error.WriteLine("Usage: edmwextract --out=<dir> [--game=<dir>] [--list] <text>...");
            return 2;
        }

        GameInstall? install = InstallLocator.Locate(gameDir);
        if (install is null)
        {
            Console.Error.WriteLine("No game install found. Pass --game=<dir>.");
            return 1;
        }

        using GameFileSystem files = GameFileSystem.Mount(install, includeCampaigns: true);
        int count = 0;
        long bytes = 0;
        foreach (GameFile file in files.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (!texts.Any(text => text == "*" || file.Path.Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            count++;
            bytes += file.Length;
            if (listOnly || outDir is null)
            {
                Console.WriteLine($"{file.Length,10}  {file.Path}");
                continue;
            }

            // Archive paths use forward slashes; keep the folders but never leave the output folder.
            string relative = file.Path.Replace('/', Path.DirectorySeparatorChar);
            string target = Path.GetFullPath(Path.Combine(outDir, relative));
            if (!target.StartsWith(Path.GetFullPath(outDir), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, files.ReadAllBytes(file));
        }

        Console.WriteLine($"{count} files, {bytes:N0} bytes{(listOnly || outDir is null ? string.Empty : " written to " + outDir)}");
        return 0;
    }

    private static string? Option(string[] args, string prefix) =>
        args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
}
