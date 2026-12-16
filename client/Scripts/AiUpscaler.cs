using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// AI enlarging of the game's textures for the HD look, done on the player's own computer.
/// It uses Real-ESRGAN (ncnn/Vulkan build, BSD-3 licence), which runs on the graphics card.
/// The program and its network are not part of this project: the first time they are needed
/// they are downloaded from the Real-ESRGAN GitHub release into the player's user folder and
/// checked against a known SHA-256. Each texture is read from the player's install, enlarged
/// once and kept in a cache in the user folder, so later matches load the results straight away.
/// Nothing made here is ever put in the repository.
/// </summary>
public static class AiUpscaler
{
    /// <summary>The network Real-ESRGAN uses: the general 4x model, best for painted and photographic textures.</summary>
    public const string ModelName = "realesrgan-x4plus";

    private const string ReleaseUrl = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/";

    /// <summary>How many textures go to one run of the program; one run loads the network once.</summary>
    private const int BatchSize = 48;

    private static readonly ConcurrentQueue<Job> Waiting = new();
    private static readonly Dictionary<string, List<Action<Image>>> Queued = new(StringComparer.Ordinal);
    private static readonly object WorkerLock = new();
    private static Task? _worker;
    private static int _left;
    private static int _done;
    private static volatile bool _unavailable;
    private static volatile string _problem = string.Empty;

    /// <summary>Textures waiting for the AI or being enlarged now.</summary>
    public static int Left => Volatile.Read(ref _left);

    /// <summary>Textures the AI finished this run.</summary>
    public static int Done => Volatile.Read(ref _done);

    /// <summary>True once the program could not be fetched or would not run here (no Vulkan graphics card, no network): the sharpened enlarging stays.</summary>
    public static bool Unavailable => _unavailable;

    /// <summary>Why the AI is not available, for the log and the settings.</summary>
    public static string Problem => _problem;

    /// <summary>Folder in the user data where the program lives.</summary>
    public static string ToolFolder => Path.Combine(OS.GetUserDataDir(), "tools", "realesrgan");

    /// <summary>Folder in the user data where finished textures are kept.</summary>
    public static string CacheFolder => Path.Combine(OS.GetUserDataDir(), "hd_cache", ModelName);

    /// <summary>
    /// The cache name of a texture: its name plus a hash of its pixels, so a changed install or a
    /// mod never shows a stale picture.
    /// </summary>
    public static string KeyOf(string name, byte[] rgba, int width, int height, bool tiles, bool large = false)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(rgba, hash);
        string safe = SafeName(name);
        return $"{safe}_{width}x{height}{(tiles ? "_tile" : string.Empty)}{(large ? "_2k" : string.Empty)}_{Convert.ToHexString(hash[..8]).ToLowerInvariant()}";
    }

    /// <summary>The finished picture of a texture, if the cache already holds it.</summary>
    public static Image? Cached(string key)
    {
        string path = Path.Combine(CacheFolder, key + ".png");
        if (!File.Exists(path))
        {
            return null;
        }

        Image? image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty())
        {
            return null;
        }

        if (image.GetFormat() != Image.Format.Rgba8)
        {
            image.Convert(Image.Format.Rgba8);
        }

        return image;
    }

    /// <summary>
    /// Asks for an AI enlarged copy of a picture (plain RGBA, no mipmaps). <paramref name="done"/> is
    /// called on a background thread with the result, sized <paramref name="wantWidth"/> by
    /// <paramref name="wantHeight"/>; it is never called when the AI is not available.
    /// Pictures that tile (ground layers) are padded with their own opposite edges first, so the
    /// enlarged copy still tiles without seams.
    /// </summary>
    public static void Request(string key, byte[] rgba, int width, int height, bool tiles, int wantWidth, int wantHeight, Action<Image> done)
    {
        if (_unavailable)
        {
            return;
        }

        lock (Queued)
        {
            // Asked for already (say by the start-up pass and then by a match): one run, every asker told.
            if (Queued.TryGetValue(key, out List<Action<Image>>? waiting))
            {
                waiting.Add(done);
                return;
            }

            Queued[key] = new List<Action<Image>> { done };
        }

        Interlocked.Increment(ref _left);
        Waiting.Enqueue(new Job(key, rgba, width, height, tiles, wantWidth, wantHeight));
        lock (WorkerLock)
        {
            if (_worker is null || _worker.IsCompleted)
            {
                _worker = Task.Run(Work);
            }
        }
    }

    private static async Task Work()
    {
        while (!Waiting.IsEmpty)
        {
            string? tool = await EnsureTool().ConfigureAwait(false);
            if (tool is null)
            {
                Drop();
                return;
            }

            var batch = new List<Job>();
            // The first run is small, so the first AI pictures (and any problem) show up quickly.
            int size = Done == 0 ? 4 : BatchSize;
            while (batch.Count < size && Waiting.TryDequeue(out Job? job))
            {
                // Another request may have finished the same picture already.
                if (Cached(job.Key) is { } ready)
                {
                    Finish(job, ready);
                    continue;
                }

                batch.Add(job);
            }

            if (batch.Count > 0)
            {
                RunBatch(tool, batch);
            }
        }
    }

    private static void RunBatch(string tool, List<Job> batch)
    {
        string root = Path.Combine(OS.GetUserDataDir(), "hd_cache", "work", Guid.NewGuid().ToString("N")[..12]);
        string input = Path.Combine(root, "in");
        string output = Path.Combine(root, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var pads = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            // Several cores write the pictures out, and read and store the results below.
            var cores = new ParallelOptions { MaxDegreeOfParallelism = HdTextures.SpareCores };
            foreach (Job job in batch)
            {
                pads[job.Key] = job.Tiles ? Math.Max(4, Math.Min(job.Width, job.Height) / 8) : 0;
            }

            Parallel.ForEach(batch, cores, job =>
            {
                int pad = pads[job.Key];
                Image source = pad > 0
                    ? Image.CreateFromData(job.Width + (pad * 2), job.Height + (pad * 2), false, Image.Format.Rgba8, Padded(job.Rgba, job.Width, job.Height, pad))
                    : Image.CreateFromData(job.Width, job.Height, false, Image.Format.Rgba8, job.Rgba);
                source.SavePng(Path.Combine(input, job.Key + ".png"));
            });

            // Threads that load, upscale and save inside the tool (its own default is 1:2:2): more of
            // each keeps the graphics card busy instead of waiting on the disk.
            int threads = Math.Clamp(HdTextures.SpareCores, 2, 8);
            var start = new ProcessStartInfo(tool)
            {
                WorkingDirectory = Path.GetDirectoryName(tool)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            foreach (string argument in new[] { "-i", input, "-o", output, "-n", ModelName, "-s", "4", "-f", "png", "-m", Path.Combine(Path.GetDirectoryName(tool)!, "models"), "-j", $"{threads}:{Math.Min(threads, 4)}:{threads}" })
            {
                start.ArgumentList.Add(argument);
            }

            var watch = Stopwatch.StartNew();
            using Process process = Process.Start(start) ?? throw new IOException("the program did not start");
            Task<string> errors = process.StandardError.ReadToEndAsync();
            Task<string> _ = process.StandardOutput.ReadToEndAsync();
            process.WaitForExit();
            string log = errors.Result;

            int made = 0;
            Directory.CreateDirectory(CacheFolder);
            Parallel.ForEach(batch, cores, job =>
            {
                string result = Path.Combine(output, job.Key + ".png");
                Image? image = File.Exists(result) ? Image.LoadFromFile(result) : null;
                if (image is null || image.IsEmpty())
                {
                    Forget(job);
                    return;
                }

                if (image.GetFormat() != Image.Format.Rgba8)
                {
                    image.Convert(Image.Format.Rgba8);
                }

                int pad = pads[job.Key] * 4;
                if (pad > 0)
                {
                    image = image.GetRegion(new Rect2I(pad, pad, job.Width * 4, job.Height * 4));
                }

                if (image.GetWidth() != job.WantWidth || image.GetHeight() != job.WantHeight)
                {
                    image.Resize(job.WantWidth, job.WantHeight, Image.Interpolation.Lanczos);
                }

                image.SavePng(Path.Combine(CacheFolder, job.Key + ".png"));
                Finish(job, image);
                Interlocked.Increment(ref made);
            });

            if (made == 0)
            {
                // Nothing came out: no Vulkan device, or the program cannot run here. Fall back for good.
                _problem = $"Real-ESRGAN made no pictures (exit code {process.ExitCode}): {LastLine(log)}";
                _unavailable = true;
                GD.PushWarning($"AI upscale: {_problem}");
                Drop();
            }
            else
            {
                GD.Print($"AI upscale: {made} textures in {watch.Elapsed.TotalSeconds:0.0} s, {Left} left");
            }
        }
        catch (Exception ex)
        {
            _problem = $"Real-ESRGAN could not run: {ex.Message}";
            _unavailable = true;
            GD.PushWarning($"AI upscale: {_problem}");
            foreach (Job job in batch)
            {
                Forget(job);
            }

            Drop();
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>A tiling picture with a border copied from its opposite edges.</summary>
    internal static byte[] Padded(byte[] rgba, int width, int height, int pad)
    {
        int newWidth = width + (pad * 2);
        int newHeight = height + (pad * 2);
        byte[] result = new byte[newWidth * newHeight * 4];
        for (int y = 0; y < newHeight; y++)
        {
            int sourceY = (((y - pad) % height) + height) % height;
            for (int x = 0; x < newWidth; x++)
            {
                int sourceX = (((x - pad) % width) + width) % width;
                Buffer.BlockCopy(rgba, ((sourceY * width) + sourceX) * 4, result, ((y * newWidth) + x) * 4, 4);
            }
        }

        return result;
    }

    private static void Finish(Job job, Image image)
    {
        Interlocked.Decrement(ref _left);
        Interlocked.Increment(ref _done);
        List<Action<Image>>? callbacks;
        lock (Queued)
        {
            Queued.Remove(job.Key, out callbacks);
        }

        foreach (Action<Image> callback in callbacks ?? new List<Action<Image>>())
        {
            try
            {
                // Each asker gets its own copy: they mix and mipmap it in their own ways.
                callback((Image)image.Duplicate());
            }
            catch (Exception ex)
            {
                GD.PushWarning($"AI upscale: '{job.Key}' could not be put in place: {ex.Message}");
            }
        }
    }

    private static void Forget(Job job)
    {
        Interlocked.Decrement(ref _left);
        lock (Queued)
        {
            Queued.Remove(job.Key);
        }
    }

    private static void Drop()
    {
        while (Waiting.TryDequeue(out Job? job))
        {
            Forget(job);
        }
    }

    private static string LastLine(string log)
    {
        string[] lines = log.Trim().Split('\n');
        return lines.Length == 0 ? "no message" : lines[^1].Trim();
    }

    private static string SafeName(string name)
    {
        char[] chars = name.ToLowerInvariant().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsAsciiLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-')
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private static readonly SemaphoreSlim ToolLock = new(1, 1);
    private static string? _tool;

    /// <summary>The program, downloaded and checked the first time it is needed; null when that failed.</summary>
    private static async Task<string?> EnsureTool()
    {
        if (_tool is not null || _unavailable)
        {
            return _tool;
        }

        await ToolLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_tool is not null || _unavailable)
            {
                return _tool;
            }

            (string File, string Sha256)? package = OS.GetName() switch
            {
                "Windows" => ("realesrgan-ncnn-vulkan-20220424-windows.zip", "abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d"),
                "Linux" => ("realesrgan-ncnn-vulkan-20220424-ubuntu.zip", "e5aa6eb131234b87c0c51f82b89390f5e3e642b7b70f2b9bbe95b6a285a40c96"),
                _ => null,
            };
            string exe = Path.Combine(ToolFolder, OS.GetName() == "Windows" ? "realesrgan-ncnn-vulkan.exe" : "realesrgan-ncnn-vulkan");
            string network = Path.Combine(ToolFolder, "models", ModelName + ".bin");
            if (File.Exists(exe) && File.Exists(network))
            {
                _tool = exe;
                return _tool;
            }

            if (package is null)
            {
                throw new PlatformNotSupportedException($"no Real-ESRGAN build for {OS.GetName()}");
            }

            GD.Print($"AI upscale: downloading Real-ESRGAN ({package.Value.File}) into {ToolFolder}");
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenEDMW");
            byte[] zip = await client.GetByteArrayAsync(ReleaseUrl + package.Value.File).ConfigureAwait(false);
            string sum = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
            if (sum != package.Value.Sha256)
            {
                throw new InvalidDataException($"the download did not match its checksum ({sum})");
            }

            Directory.CreateDirectory(Path.Combine(ToolFolder, "models"));
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    bool wanted = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                        || name == "realesrgan-ncnn-vulkan"
                        || name.StartsWith("models/" + ModelName + ".", StringComparison.Ordinal);
                    if (!wanted || name.Contains("..", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string target = Path.Combine(ToolFolder, name.Replace('/', Path.DirectorySeparatorChar));
                    entry.ExtractToFile(target, true);
                }
            }

            if (!OperatingSystem.IsWindows() && File.Exists(exe))
            {
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            }

            if (!File.Exists(exe) || !File.Exists(network))
            {
                throw new FileNotFoundException("the download did not hold the program and its network");
            }

            GD.Print("AI upscale: Real-ESRGAN is ready");
            _tool = exe;
            return _tool;
        }
        catch (Exception ex)
        {
            _problem = $"Real-ESRGAN is not available: {ex.Message}";
            _unavailable = true;
            GD.PushWarning($"AI upscale: {_problem}");
            return null;
        }
        finally
        {
            ToolLock.Release();
        }
    }

    private sealed record Job(string Key, byte[] Rgba, int Width, int Height, bool Tiles, int WantWidth, int WantHeight);
}
