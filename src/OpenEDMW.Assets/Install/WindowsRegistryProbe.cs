using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace OpenEDMW.Assets.Install;

/// <summary>Reads installation hints that the GOG and disc installers leave in the Windows registry.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRegistryProbe
{
    private const string GogGameKey = @"SOFTWARE\GOG.com\Games\" + InstallLocator.GogProductId;
    private const string RetailKey = @"SOFTWARE\SSSI\Empires";

    private static readonly string[] GogValueNames = ["path", "workingDir", "exe"];

    public static IEnumerable<InstallCandidate> EnumerateCandidates()
    {
        var results = new List<InstallCandidate>();

        // The game is 32-bit, so its keys normally sit in the 32-bit view (WOW6432Node).
        RegistryView[] views = [RegistryView.Registry32, RegistryView.Registry64];
        RegistryHive[] hives = [RegistryHive.LocalMachine, RegistryHive.CurrentUser];

        foreach (RegistryHive hive in hives)
        {
            foreach (RegistryView view in views)
            {
                Collect(hive, view, GogGameKey, GogValueNames, InstallSource.GogRegistry, results);

                // The value names used by the disc installer are not documented, so every
                // string value under the key that looks like a rooted path is offered as a hint.
                Collect(hive, view, RetailKey, valueNames: null, InstallSource.RetailRegistry, results);
            }
        }

        return results;
    }

    private static void Collect(
        RegistryHive hive,
        RegistryView view,
        string subKey,
        string[]? valueNames,
        InstallSource source,
        List<InstallCandidate> results)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? key = baseKey.OpenSubKey(subKey);
            if (key is null)
            {
                return;
            }

            foreach (string valueName in valueNames ?? key.GetValueNames())
            {
                if (key.GetValue(valueName) is not string text)
                {
                    continue;
                }

                text = text.Trim().Trim('"');
                if (text.Length >= 3 && Path.IsPathRooted(text) && text.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                {
                    results.Add(new InstallCandidate(text, source));
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // An unreadable key is the same as a missing hint.
        }
    }
}
