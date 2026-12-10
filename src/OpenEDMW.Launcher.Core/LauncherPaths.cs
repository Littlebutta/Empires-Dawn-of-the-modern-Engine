namespace OpenEDMW.Launcher.Core;

/// <summary>Well-known locations under the launcher's own directory.</summary>
public sealed class LauncherPaths
{
    /// <summary>Suffix given to files and directories that were replaced by an update and await deletion.</summary>
    public const string OldSuffix = ".old";

    /// <summary>Creates the layout rooted at <paramref name="root"/> (the directory containing the launcher).</summary>
    public LauncherPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    /// <summary>Directory containing the launcher executable.</summary>
    public string Root { get; }

    /// <summary>Optional settings override file.</summary>
    public string ConfigFile => Path.Combine(Root, LauncherConfig.FileName);

    /// <summary>Records which game version is installed.</summary>
    public string StateFile => Path.Combine(Root, "launcher-state.json");

    /// <summary>Installed game build.</summary>
    public string GameDirectory => Path.Combine(Root, "game");

    /// <summary>Scratch space for downloads and staged files; safe to delete at any time.</summary>
    public string WorkDirectory => Path.Combine(Root, ".update");
}
