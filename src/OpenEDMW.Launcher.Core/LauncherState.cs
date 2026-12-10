using System.Text.Json;

namespace OpenEDMW.Launcher.Core;

/// <summary>Persistent launcher state: what is currently installed.</summary>
public sealed class LauncherState
{
    /// <summary>Version of the installed game build, or null when no game is installed.</summary>
    public string? GameVersion { get; set; }

    /// <summary>Loads the state file, treating a missing or corrupt file as "nothing installed".</summary>
    public static LauncherState Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<LauncherState>(File.ReadAllText(path), LauncherConfig.JsonOptions) ?? new LauncherState()
                : new LauncherState();
        }
        catch (JsonException)
        {
            return new LauncherState();
        }
    }

    /// <summary>Writes the state atomically.</summary>
    public void Save(string path)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, LauncherConfig.JsonOptions));
        File.Move(temp, path, overwrite: true);
    }
}
