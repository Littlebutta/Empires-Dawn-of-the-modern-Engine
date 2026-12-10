namespace OpenEDMW.Launcher.Core;

/// <summary>
/// Replaces the launcher's own files while it is running. Windows refuses to overwrite a running
/// executable but allows renaming it, so each existing file is renamed to <c>*.old</c>, the new file is
/// moved into place, and the leftovers are deleted the next time the launcher starts.
/// </summary>
public static class SelfUpdater
{
    /// <summary>
    /// Moves every file under <paramref name="stagedDirectory"/> into <paramref name="installDirectory"/>.
    /// If any step fails, all files already swapped are restored and the error is rethrown.
    /// </summary>
    /// <param name="stagedDirectory">Directory holding the extracted new launcher.</param>
    /// <param name="installDirectory">Directory of the running launcher.</param>
    /// <param name="preserve">Relative paths that must never be replaced when they already exist (user settings).</param>
    /// <returns>Relative paths of the files that were installed.</returns>
    public static IReadOnlyList<string> Apply(string stagedDirectory, string installDirectory, IEnumerable<string>? preserve = null)
    {
        string staged = Path.GetFullPath(stagedDirectory);
        string install = Path.GetFullPath(installDirectory);
        var keep = new HashSet<string>(
            (preserve ?? []).Select(static p => p.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase);

        var applied = new List<(string Target, string? Backup)>();
        var installed = new List<string>();

        try
        {
            foreach (string source in Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string relative = Path.GetRelativePath(staged, source);
                string target = Path.Combine(install, relative);
                if (keep.Contains(relative.Replace('\\', '/')) && File.Exists(target))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = target + LauncherPaths.OldSuffix;
                    File.Move(target, backup, overwrite: true);
                }

                applied.Add((target, backup));
                File.Move(source, target);
                installed.Add(relative);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Rollback(applied);
            throw new UpdateException($"The launcher could not replace its own files: {ex.Message}", ex);
        }

        return installed;
    }

    /// <summary>Deletes <c>*.old</c> files left behind by an earlier <see cref="Apply"/>. Never throws.</summary>
    /// <returns>Number of files removed.</returns>
    public static int CleanupOldFiles(string installDirectory, bool recursive = false)
    {
        int removed = 0;
        try
        {
            SearchOption option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (string file in Directory.EnumerateFiles(installDirectory, "*" + LauncherPaths.OldSuffix, option))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Still locked by the previous launcher process; the next start removes it.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Directory vanished or is unreadable: nothing to clean.
        }

        return removed;
    }

    private static void Rollback(List<(string Target, string? Backup)> applied)
    {
        for (int i = applied.Count - 1; i >= 0; i--)
        {
            (string target, string? backup) = applied[i];
            try
            {
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                if (backup is not null && File.Exists(backup))
                {
                    File.Move(backup, target);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep restoring the remaining files; the original failure is what gets reported.
            }
        }
    }
}
