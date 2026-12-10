using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher.Tests;

/// <summary>A throwaway directory deleted when the test ends.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "openedmw-launcher-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, string content)
    {
        string full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>In-memory stand-in for GitHub: serves a release list and asset bytes, and records requests.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    private readonly List<object> _releases = [];
    private readonly Dictionary<string, byte[]> _assets = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public HttpStatusCode ReleaseListStatus { get; set; } = HttpStatusCode.OK;

    public static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

    /// <param name="assets">Asset name, served bytes, and whether to advertise a wrong digest.</param>
    public FakeGitHub AddRelease(string tag, bool preRelease = false, bool draft = false, string notes = "", params (string Name, byte[] Bytes, bool BadDigest)[] assets)
    {
        var assetObjects = new List<object>();
        foreach ((string name, byte[] bytes, bool badDigest) in assets)
        {
            string url = $"https://downloads.test/{tag}/{name}";
            _assets[url] = bytes;
            _assets[$"https://api.test/assets/{tag}/{name}"] = bytes;
            string digest = Convert.ToHexString(SHA256.HashData(badDigest ? [1, 2, 3] : bytes)).ToLowerInvariant();
            assetObjects.Add(new
            {
                name,
                browser_download_url = url,
                url = $"https://api.test/assets/{tag}/{name}",
                size = bytes.Length,
                digest = "sha256:" + digest,
            });
        }

        _releases.Add(new { tag_name = tag, name = "Release " + tag, body = notes, draft, prerelease = preRelease, assets = assetObjects });
        return this;
    }

    public GitHubReleaseClient CreateClient(LauncherConfig config, string? token = null) =>
        new(new HttpClient(this), config, token);

    public static LauncherConfig Config() => new() { RepoOwner = "owner", RepoName = "repo", ApiBaseUrl = "https://api.test" };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        string url = request.RequestUri!.ToString();
        if (url.StartsWith("https://api.test/repos/owner/repo/releases", StringComparison.Ordinal))
        {
            return Task.FromResult(new HttpResponseMessage(ReleaseListStatus)
            {
                Content = new StringContent(JsonSerializer.Serialize(_releases)),
            });
        }

        return Task.FromResult(_assets.TryGetValue(url, out byte[]? bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
