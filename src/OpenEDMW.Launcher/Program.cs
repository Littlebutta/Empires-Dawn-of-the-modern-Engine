using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // Only one launcher may touch the install directory at a time.
        using var mutex = new Mutex(initiallyOwned: false, "OpenEDMW.Launcher." + StableHash(AppContext.BaseDirectory));
        bool owned = false;
        try
        {
            try
            {
                // After a self-update the previous launcher may still be shutting down; give it a moment.
                owned = mutex.WaitOne(TimeSpan.FromSeconds(10));
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }

            if (!owned)
            {
                MessageBox.Show("The OpenEDMW launcher is already running.", "OpenEDMW", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var paths = new LauncherPaths(AppContext.BaseDirectory);
            LauncherConfig config;
            try
            {
                config = LauncherConfig.Load(paths.ConfigFile);
            }
            catch (InvalidDataException ex)
            {
                MessageBox.Show(ex.Message + "\n\nThe built-in settings are used instead.", "OpenEDMW", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                config = new LauncherConfig();
            }

            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var client = new GitHubReleaseClient(http, config, Environment.GetEnvironmentVariable(LauncherConfig.TokenEnvironmentVariable));
            var service = new UpdateService(client, config, paths, UpdateService.GetAssemblyVersion(typeof(Program).Assembly));

            bool justUpdated = args.Contains("--updated", StringComparer.OrdinalIgnoreCase);
            Application.Run(new MainForm(service, config, justUpdated));
        }
        finally
        {
            if (owned)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static string StableHash(string text)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToUpperInvariant()));
        return Convert.ToHexString(hash, 0, 8);
    }
}
