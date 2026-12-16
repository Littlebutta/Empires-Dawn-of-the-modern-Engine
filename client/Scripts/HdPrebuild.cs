using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Textures;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// Gets every world texture of the install AI-upscaled before the main menu opens (HD look with
/// the AI upscaler only): the title logo stays up with a progress bar while Real-ESRGAN is
/// fetched and runs over the textures that are not in the cache yet. The first start of a new
/// install takes a while; after that everything is in the cache and the logo goes as usual.
/// Files are read a few a frame on the main thread (the archive reader is not shared across
/// threads); decoding and hashing run in the background.
/// </summary>
public static class HdPrebuild
{
    private static readonly Queue<(string Name, string Path, bool Tiles)> ToRead = new();
    private static int _decoding;
    private static int _asked;
    private static int _found;
    private static bool _running;

    /// <summary>True while textures are still being read or upscaled.</summary>
    public static bool Busy => _running && (ToRead.Count > 0 || Volatile.Read(ref _decoding) > 0 || (AiUpscaler.Left > 0 && !AiUpscaler.Unavailable));

    /// <summary>Share of the work done, 0 to 1.</summary>
    public static float Progress
    {
        get
        {
            int asked = Volatile.Read(ref _asked);
            int total = _found;
            if (total == 0)
            {
                return 1f;
            }

            int read = total - ToRead.Count - Volatile.Read(ref _decoding);
            float reading = (float)read / total;
            float upscaling = asked == 0 ? 1f : 1f - ((float)Math.Min(AiUpscaler.Left, asked) / asked);
            return Math.Clamp((reading * 0.1f) + (upscaling * 0.9f), 0f, 1f);
        }
    }

    /// <summary>A line for the screen.</summary>
    public static string Status
    {
        get
        {
            if (AiUpscaler.Unavailable)
            {
                return "AI upscaling is not available on this computer; using sharpened textures.";
            }

            int asked = Volatile.Read(ref _asked);
            if (ToRead.Count > 0 || Volatile.Read(ref _decoding) > 0)
            {
                return $"Preparing HD textures: checking {_found - ToRead.Count} of {_found}...";
            }

            int done = Math.Max(0, asked - AiUpscaler.Left);
            return $"AI upscaling HD textures : {done} of {asked} (first start only, any key skips)";
        }
    }

    /// <summary>
    /// Lists the install's world textures and ground pictures and starts the pass, when HD and the
    /// AI upscaler are chosen. Returns false when there is nothing to do.
    /// </summary>
    public static bool Start(GameFileSystem files)
    {
        ToRead.Clear();
        _asked = 0;
        _found = 0;
        _running = false;
        if (!GameSettings.Hd || GameSettings.HdChoices.Upscaler < 1 || AiUpscaler.Unavailable)
        {
            return false;
        }

        HdTextures.ChooseAiSize(GameSettings.HdChoices.Upscaler == 2);
        foreach (GameFile file in files.Files)
        {
            string path = file.Path.Replace('\\', '/');
            if (!path.StartsWith("textures/", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".sst", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string name = Path.GetFileNameWithoutExtension(path);
            if (HdTextures.Enlarges(name, 256, 256))
            {
                ToRead.Enqueue((name, file.Path, false));
            }
        }

        // Ground pictures tile, so they are enlarged as tiles (their own cache entries).
        if (files.TryGetFile("db/dbterrain.dat", out GameFile? terrainFile))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (TerrainType type in TerrainTable.Read(files.ReadAllBytes(terrainFile)))
                {
                    if (type.TextureName.Length > 0 && seen.Add(type.TextureName) && files.TryGetFile($"textures/{type.TextureName}.sst", out GameFile? ground))
                    {
                        ToRead.Enqueue((type.TextureName, ground.Path, true));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                GD.PushWarning($"HD textures: the ground table could not be read: {ex.Message}");
            }
        }

        _found = ToRead.Count;
        _running = _found > 0;
        GD.Print($"HD textures: checking {_found} textures for AI copies");
        return _running;
    }

    /// <summary>Reads the next few files; call once a frame from the main thread.</summary>
    public static void Step(GameFileSystem files)
    {
        if (!_running)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        while (ToRead.Count > 0 && watch.Elapsed.TotalMilliseconds < 12.0)
        {
            (string name, string path, bool tiles) = ToRead.Dequeue();
            byte[] data;
            try
            {
                data = files.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                continue;
            }

            Interlocked.Increment(ref _decoding);
            Task.Run(() =>
            {
                try
                {
                    DecodedImage image = SstTexture.Read(data).Image;
                    int width = image.Width;
                    int height = image.Height;
                    if (!tiles && !HdTextures.Enlarges(name, width, height))
                    {
                        return;
                    }

                    // The same sizes the match asks for, so the cache entries are the ones it looks up.
                    int largest = tiles ? HdTextures.GroundSide : HdTextures.LargestSide;
                    int wantWidth = Math.Min(width * 4, largest);
                    int wantHeight = Math.Min(height * 4, largest);
                    if (tiles && Math.Max(width, height) >= largest)
                    {
                        return;
                    }

                    string key = AiUpscaler.KeyOf(name, image.Rgba, width, height, tiles, !tiles && Math.Max(wantWidth, wantHeight) > 1024);
                    if (File.Exists(Path.Combine(AiUpscaler.CacheFolder, key + ".png")))
                    {
                        return;
                    }

                    Interlocked.Increment(ref _asked);
                    AiUpscaler.Request(key, image.Rgba, width, height, tiles, wantWidth, wantHeight, _ => { });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
                {
                }
                finally
                {
                    Interlocked.Decrement(ref _decoding);
                }
            });
        }

        if (!Busy)
        {
            _running = false;
            GD.Print($"HD textures: start-up pass done, {Volatile.Read(ref _asked)} textures upscaled");
        }
    }
}
