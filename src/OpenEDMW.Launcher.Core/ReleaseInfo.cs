namespace OpenEDMW.Launcher.Core;

/// <summary>A downloadable file attached to a GitHub release.</summary>
/// <param name="Name">Asset file name.</param>
/// <param name="DownloadUrl">Public browser download URL.</param>
/// <param name="ApiUrl">REST API URL of the asset (used for authenticated downloads).</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Sha256">Lower-case hex SHA-256 published by GitHub, or null when unavailable.</param>
public sealed record ReleaseAsset(string Name, Uri DownloadUrl, Uri? ApiUrl, long Size, string? Sha256);

/// <summary>A published GitHub release whose tag is a semantic version.</summary>
/// <param name="Tag">Raw tag name, e.g. <c>v0.3.0</c>.</param>
/// <param name="Version">Version parsed from the tag.</param>
/// <param name="Title">Release title.</param>
/// <param name="Notes">Release notes (Markdown).</param>
/// <param name="IsPreRelease">True when flagged as a pre-release on GitHub.</param>
/// <param name="Assets">Attached files.</param>
public sealed record ReleaseInfo(
    string Tag,
    SemanticVersion Version,
    string Title,
    string Notes,
    bool IsPreRelease,
    IReadOnlyList<ReleaseAsset> Assets)
{
    /// <summary>Finds an asset by exact (case-insensitive) file name.</summary>
    public ReleaseAsset? FindAsset(string name) =>
        Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>An update that can be downloaded: the release it belongs to and the asset to fetch.</summary>
/// <param name="Release">Release that carries the asset.</param>
/// <param name="Asset">Package to download.</param>
public sealed record AvailablePackage(ReleaseInfo Release, ReleaseAsset Asset)
{
    /// <summary>Version of the package.</summary>
    public SemanticVersion Version => Release.Version;
}

/// <summary>Result of comparing what is installed with what GitHub offers.</summary>
/// <param name="LauncherVersion">Version of the running launcher.</param>
/// <param name="InstalledGameVersion">Installed game version, or null when not installed.</param>
/// <param name="LauncherUpdate">Newer launcher package, or null when up to date.</param>
/// <param name="GameUpdate">Newer (or first) game package, or null when up to date or none is published.</param>
/// <param name="LatestGame">Newest published game package regardless of what is installed, or null when none exists.</param>
public sealed record UpdateCheckResult(
    SemanticVersion LauncherVersion,
    SemanticVersion? InstalledGameVersion,
    AvailablePackage? LauncherUpdate,
    AvailablePackage? GameUpdate,
    AvailablePackage? LatestGame);

/// <summary>Progress of a download.</summary>
/// <param name="BytesReceived">Bytes downloaded so far.</param>
/// <param name="TotalBytes">Expected total, or null when unknown.</param>
public readonly record struct DownloadProgress(long BytesReceived, long? TotalBytes)
{
    /// <summary>Completion in the range 0..1, or null when the total is unknown.</summary>
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0d, 1d) : null;
}

/// <summary>Raised when an update cannot be checked, downloaded, verified or applied.</summary>
public sealed class UpdateException : Exception
{
    /// <summary>Creates the exception.</summary>
    public UpdateException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner cause.</summary>
    public UpdateException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
