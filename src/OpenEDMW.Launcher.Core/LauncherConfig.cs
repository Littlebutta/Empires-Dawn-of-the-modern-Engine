using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenEDMW.Launcher.Core;

/// <summary>
/// Launcher settings. Defaults are compiled in; an optional <c>launcher.json</c> next to the launcher
/// overrides any of them, so the update source can be changed without rebuilding.
/// </summary>
public sealed class LauncherConfig
{
    /// <summary>File name of the optional override file.</summary>
    public const string FileName = "launcher.json";

    /// <summary>Environment variable holding an optional GitHub token (needed only for private repositories).</summary>
    public const string TokenEnvironmentVariable = "OPENEDMW_GITHUB_TOKEN";

    /// <summary>GitHub account that owns the repository whose Releases feed the updater.</summary>
    public string RepoOwner { get; set; } = "Littlebutta";

    /// <summary>GitHub repository name.</summary>
    public string RepoName { get; set; } = "Empires-Dawn-of-the-modern-Engine";

    /// <summary>Base address of the GitHub REST API.</summary>
    public string ApiBaseUrl { get; set; } = "https://api.github.com/";

    /// <summary>When true, releases flagged as pre-release on GitHub are also offered.</summary>
    public bool IncludePreReleases { get; set; }

    /// <summary>Release asset that contains the launcher itself.</summary>
    public string LauncherAssetName { get; set; } = "OpenEDMW-Launcher-win-x64.zip";

    /// <summary>Release asset that contains the game build.</summary>
    public string GameAssetName { get; set; } = "OpenEDMW-Game-win-x64.zip";

    /// <summary>Game executable, relative to the game directory.</summary>
    public string GameExecutable { get; set; } = "OpenEDMW.exe";

    /// <summary>Extra command-line arguments passed to the game.</summary>
    public string GameArguments { get; set; } = string.Empty;

    /// <summary>True when both repository owner and name are set.</summary>
    [JsonIgnore]
    public bool HasUpdateSource => !string.IsNullOrWhiteSpace(RepoOwner) && !string.IsNullOrWhiteSpace(RepoName);

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    /// <summary>Loads the override file if present; otherwise returns the defaults.</summary>
    /// <exception cref="InvalidDataException">The file exists but is not valid JSON.</exception>
    public static LauncherConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return new LauncherConfig();
        }

        try
        {
            return JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(path), JsonOptions) ?? new LauncherConfig();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Writes the settings to <paramref name="path"/>.</summary>
    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
}
