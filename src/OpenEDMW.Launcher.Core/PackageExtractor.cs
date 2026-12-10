using System.IO.Compression;

namespace OpenEDMW.Launcher.Core;

/// <summary>Extracts update packages without letting entries escape the destination directory.</summary>
public static class PackageExtractor
{
    /// <summary>Extracts <paramref name="zipPath"/> into a fresh <paramref name="destinationDirectory"/>.</summary>
    /// <exception cref="UpdateException">The archive is corrupt, empty or contains an unsafe path.</exception>
    public static void Extract(string zipPath, string destinationDirectory)
    {
        string root = Path.GetFullPath(destinationDirectory);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Directory.CreateDirectory(root);
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            int files = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string relative = entry.FullName.Replace('\\', '/');
                string target = Path.GetFullPath(Path.Combine(root, relative));
                if (!target.StartsWith(rootPrefix, StringComparison.Ordinal))
                {
                    throw new UpdateException($"Update package contains an unsafe path: {entry.FullName}");
                }

                if (relative.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                files++;
            }

            if (files == 0)
            {
                throw new UpdateException("Update package is empty.");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateException("Update package is corrupt.", ex);
        }
    }
}
