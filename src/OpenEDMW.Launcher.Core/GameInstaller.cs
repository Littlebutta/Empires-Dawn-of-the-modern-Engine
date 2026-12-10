namespace OpenEDMW.Launcher.Core;

/// <summary>Installs a game build by swapping whole directories, so a failed update never leaves a half-written game.</summary>
public static class GameInstaller
{
    /// <summary>
    /// Replaces <paramref name="gameDirectory"/> with <paramref name="stagedDirectory"/>.
    /// The previous build is kept aside until the new one is in place and restored if the swap fails.
    /// </summary>
    public static void Install(string stagedDirectory, string gameDirectory)
    {
        string staged = Path.GetFullPath(stagedDirectory);
        string game = Path.GetFullPath(gameDirectory);
        string backup = game + LauncherPaths.OldSuffix;

        if (!Directory.Exists(staged))
        {
            throw new UpdateException("The downloaded game build is missing.");
        }

        try
        {
            if (Directory.Exists(backup))
            {
                Directory.Delete(backup, recursive: true);
            }

            bool hadPrevious = Directory.Exists(game);
            if (hadPrevious)
            {
                Directory.Move(game, backup);
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(game)!);
                Directory.Move(staged, game);
            }
            catch
            {
                if (hadPrevious && !Directory.Exists(game))
                {
                    Directory.Move(backup, game);
                }

                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(
                $"The game could not be updated. Close the game if it is running and try again. ({ex.Message})", ex);
        }

        try
        {
            if (Directory.Exists(backup))
            {
                Directory.Delete(backup, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The new build is installed; the stale backup is removed by the next update.
        }
    }
}
