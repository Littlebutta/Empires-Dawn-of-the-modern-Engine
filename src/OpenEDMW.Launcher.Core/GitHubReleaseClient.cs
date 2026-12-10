using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace OpenEDMW.Launcher.Core;

/// <summary>Reads the Releases of one GitHub repository and downloads their assets.</summary>
public sealed class GitHubReleaseClient
{
    private const int DownloadBufferSize = 81920;

    private readonly HttpClient _http;
    private readonly LauncherConfig _config;
    private readonly string? _token;

    /// <summary>Creates a client.</summary>
    /// <param name="http">HTTP client to use; the caller owns its lifetime.</param>
    /// <param name="config">Launcher settings naming the repository.</param>
    /// <param name="token">Optional GitHub token, required only for private repositories.</param>
    public GitHubReleaseClient(HttpClient http, LauncherConfig config, string? token = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
    }

    /// <summary>
    /// Lists published releases whose tag is a semantic version, newest version first.
    /// Drafts are always skipped; pre-releases are skipped unless enabled in the settings.
    /// </summary>
    public async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        if (!_config.HasUpdateSource)
        {
            throw new UpdateException($"No update source is configured. Set repoOwner and repoName in {LauncherConfig.FileName}.");
        }

        var uri = new Uri(
            new Uri(AppendSlash(_config.ApiBaseUrl)),
            $"repos/{Uri.EscapeDataString(_config.RepoOwner)}/{Uri.EscapeDataString(_config.RepoName)}/releases?per_page=30");

        using HttpRequestMessage request = CreateRequest(uri, "application/vnd.github+json");
        using HttpResponseMessage response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new UpdateException(
                $"GitHub repository {_config.RepoOwner}/{_config.RepoName} was not found. " +
                $"If it is private, set the {LauncherConfig.TokenEnvironmentVariable} environment variable.");
        }

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new UpdateException("GitHub refused the update check (rate limit reached or access denied). Try again later.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException($"GitHub answered the update check with HTTP {(int)response.StatusCode}.");
        }

        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseReleases(json, _config.IncludePreReleases);
    }

    /// <summary>Downloads an asset to <paramref name="destinationPath"/> and verifies its size and SHA-256 when known.</summary>
    public async Task DownloadAssetAsync(
        ReleaseAsset asset,
        string destinationPath,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        // Private repositories only serve assets through the authenticated API endpoint.
        Uri uri = _token is not null && asset.ApiUrl is not null ? asset.ApiUrl : asset.DownloadUrl;
        if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
        {
            throw new UpdateException($"Refusing to download {asset.Name} over an insecure connection.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        string hash;
        long received = 0;

        try
        {
            using HttpRequestMessage request = CreateRequest(uri, "application/octet-stream");
            using HttpResponseMessage response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"Downloading {asset.Name} failed with HTTP {(int)response.StatusCode}.");
            }

            long? total = response.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : null);
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            byte[] buffer = new byte[DownloadBufferSize];

            await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, DownloadBufferSize, useAsync: true))
            {
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    received += read;
                    progress?.Report(new DownloadProgress(received, total));
                }
            }

            hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            TryDelete(destinationPath);
            throw new UpdateException($"Downloading {asset.Name} failed: {ex.Message}", ex);
        }
        catch
        {
            TryDelete(destinationPath);
            throw;
        }

        if (asset.Size > 0 && received != asset.Size)
        {
            TryDelete(destinationPath);
            throw new UpdateException($"{asset.Name} is incomplete: received {received} of {asset.Size} bytes.");
        }

        if (asset.Sha256 is not null && !string.Equals(asset.Sha256, hash, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(destinationPath);
            throw new UpdateException($"{asset.Name} failed its integrity check (SHA-256 mismatch). The download was discarded.");
        }
    }

    internal static IReadOnlyList<ReleaseInfo> ParseReleases(string json, bool includePreReleases)
    {
        var releases = new List<ReleaseInfo>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new UpdateException("GitHub returned an unexpected response to the update check.");
            }

            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (GetBool(element, "draft"))
                {
                    continue;
                }

                bool preRelease = GetBool(element, "prerelease");
                string tag = GetString(element, "tag_name");
                if (!SemanticVersion.TryParse(tag, out SemanticVersion version))
                {
                    continue;
                }

                if (!includePreReleases && (preRelease || version.IsPreRelease))
                {
                    continue;
                }

                var assets = new List<ReleaseAsset>();
                if (element.TryGetProperty("assets", out JsonElement assetArray) && assetArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement assetElement in assetArray.EnumerateArray())
                    {
                        string name = GetString(assetElement, "name");
                        if (name.Length == 0
                            || !Uri.TryCreate(GetString(assetElement, "browser_download_url"), UriKind.Absolute, out Uri? downloadUrl))
                        {
                            continue;
                        }

                        Uri.TryCreate(GetString(assetElement, "url"), UriKind.Absolute, out Uri? apiUrl);
                        long size = assetElement.TryGetProperty("size", out JsonElement sizeElement) && sizeElement.TryGetInt64(out long s) ? s : 0;
                        assets.Add(new ReleaseAsset(name, downloadUrl, apiUrl, size, ParseDigest(GetString(assetElement, "digest"))));
                    }
                }

                string title = GetString(element, "name");
                releases.Add(new ReleaseInfo(tag, version, title.Length > 0 ? title : tag, GetString(element, "body"), preRelease, assets));
            }
        }
        catch (JsonException ex)
        {
            throw new UpdateException("GitHub returned an unreadable response to the update check.", ex);
        }

        releases.Sort(static (a, b) => b.Version.CompareTo(a.Version));
        return releases;
    }

    private static string? ParseDigest(string digest)
    {
        const string Prefix = "sha256:";
        if (!digest.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string hex = digest[Prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }

    private static string GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool GetBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static string AppendSlash(string url) => url.EndsWith('/') ? url : url + "/";

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover partial download lives in the scratch directory and is cleared on the next run.
        }
    }

    private HttpRequestMessage CreateRequest(Uri uri, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("OpenEDMW-Launcher", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(request, completion, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"Could not reach GitHub: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("GitHub did not answer in time.", ex);
        }
    }
}
