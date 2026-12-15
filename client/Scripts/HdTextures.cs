using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Upscaled copies of the game's textures for the HD look. Nothing is stored or shipped: every
/// texture is read from the player's own install and enlarged on this computer when first
/// needed, on background threads, then swapped into the very texture the models already use,
/// so F2 switches the whole map between the original pictures and the sharper ones.
/// The enlarging is a premultiplied Catmull-Rom resample (no dark fringes round see-through
/// edges) followed by an unsharp mask, so edges and fine detail stay crisp at the larger size.
/// With the AI upscaler chosen (the default), Real-ESRGAN then redraws each texture at four times
/// its size on the graphics card (see <see cref="AiUpscaler"/>); the sharpened copy shows until the
/// AI copy is ready, and AI copies are kept on disk so later matches show them at once.
/// Interface pictures (buttons, cursors, menu backgrounds) are drawn at their own size and are
/// never enlarged.
/// </summary>
public static class HdTextures
{
    /// <summary>Textures this size or larger are already sharp enough and are left as they are.</summary>
    private const int LargestToEnlarge = 512;

    /// <summary>The biggest an enlarged texture gets on a side.</summary>
    private const int LargestResult = 1024;

    /// <summary>How strongly the unsharp mask brings back detail after enlarging.</summary>
    private const float SharpenAmount = 0.55f;

    private static readonly string[] InterfacePrefixes =
    {
        "but_", "cur_", "ui_", "3du_", "uib_", "int_", "gui", "menu", "mapfull", "scenfull", "popup", "civbuilder", "civtranny", "border", "camped",
    };

    private static readonly List<Entry> Entries = new();
    private static readonly ConcurrentQueue<(Entry Entry, Image Image, bool Ai)> Finished = new();
    private static readonly SemaphoreSlim Workers = new(Math.Max(1, System.Environment.ProcessorCount - 1));
    private static bool _wanted;
    private static volatile bool _useAi = true;
    private static int _groundReady;

    /// <summary>Raised on the main thread each time enlarged pictures were put in place.</summary>
    public static event Action? Swapped;

    /// <summary>Raised on the main thread when AI copies of ground layers are ready, so the ground can be packed again.</summary>
    public static event Action? GroundReady;

    /// <summary>True when HD uses the AI upscaler (Real-ESRGAN) and not only the sharpened enlarging.</summary>
    public static bool UseAi => _useAi;

    /// <summary>A line for the screen while AI textures are being made, or empty.</summary>
    public static string Progress => _wanted && _useAi && AiUpscaler.Left > 0
        ? $"AI upscaling textures on your graphics card: {AiUpscaler.Left} left"
        : string.Empty;

    /// <summary>True for textures that are worth enlarging: world textures under 512 pixels on a side.</summary>
    public static bool Enlarges(string name, int width, int height)
    {
        if (Math.Max(width, height) >= LargestToEnlarge * 2 || Math.Min(width, height) < 4 || name.Contains(' '))
        {
            return false;
        }

        foreach (string prefix in InterfacePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Keeps track of a world texture so that it can switch between its original picture and an
    /// enlarged one. When HD is on, the enlarged picture is made in the background straight away.
    /// </summary>
    public static void Track(string name, ImageTexture texture, Image original)
    {
        if (!Enlarges(name, original.GetWidth(), original.GetHeight()))
        {
            return;
        }

        var entry = new Entry(name, texture, original);
        lock (Entries)
        {
            Entries.Add(entry);
        }

        if (_wanted)
        {
            StartEnlarging(entry);
        }
    }

    /// <summary>Forgets every texture (a new install or game data was opened).</summary>
    public static void Clear()
    {
        lock (Entries)
        {
            Entries.Clear();
        }

        while (Finished.TryDequeue(out _))
        {
        }
    }

    /// <summary>
    /// Switches every tracked texture to the HD picture (made in the background if needed) or back
    /// to the original. <paramref name="ai"/> picks the AI copies over the sharpened ones.
    /// </summary>
    public static void Apply(bool hd, bool ai = true)
    {
        _wanted = hd;
        _useAi = ai;
        Entry[] entries;
        lock (Entries)
        {
            entries = Entries.ToArray();
        }

        foreach (Entry entry in entries)
        {
            Image? want = hd ? entry.Best(ai) : entry.Original;
            if (want is not null)
            {
                if (!ReferenceEquals(entry.Shown, want))
                {
                    entry.Texture.SetImage(want);
                    entry.Shown = want;
                }
            }

            if (hd && (entry.Classic is null || (ai && entry.Ai is null)))
            {
                StartEnlarging(entry);
            }
        }
    }

    /// <summary>Puts finished pictures in place; call once a frame from the main thread.</summary>
    public static void Poll()
    {
        bool any = false;
        int budget = 24;
        while (budget-- > 0 && Finished.TryDequeue(out (Entry Entry, Image Image, bool Ai) done))
        {
            if (done.Ai)
            {
                done.Entry.Ai = done.Image;
            }
            else
            {
                done.Entry.Classic = done.Image;
            }

            Image? want = done.Entry.Best(_useAi);
            if (_wanted && want is not null && !ReferenceEquals(done.Entry.Shown, want) && GodotObject.IsInstanceValid(done.Entry.Texture))
            {
                done.Entry.Texture.SetImage(want);
                done.Entry.Shown = want;
                any = true;
            }
        }

        if (Interlocked.Exchange(ref _groundReady, 0) != 0 && _wanted && _useAi)
        {
            GroundReady?.Invoke();
        }

        if (any)
        {
            if (Finished.IsEmpty)
            {
                int classic = 0;
                int ai = 0;
                lock (Entries)
                {
                    foreach (Entry entry in Entries)
                    {
                        if (entry.Shown is not null && ReferenceEquals(entry.Shown, entry.Ai))
                        {
                            ai++;
                        }
                        else if (entry.Shown is not null && ReferenceEquals(entry.Shown, entry.Classic))
                        {
                            classic++;
                        }
                    }
                }

                GD.Print($"HD textures: {ai} AI and {classic} sharpened pictures in place");
            }

            Swapped?.Invoke();
        }
    }

    /// <summary>
    /// Enlarges a picture for the HD look right away (on the calling thread): the ground layers,
    /// which are packed into one array texture, use this. Returns the picture unchanged when it
    /// is already large enough.
    /// </summary>
    public static Image EnlargeNow(Image image, int side, string name = "")
    {
        if (image.GetFormat() != Image.Format.Rgba8 || image.HasMipmaps())
        {
            image = (Image)image.Duplicate();
            image.ClearMipmaps();
            image.Convert(Image.Format.Rgba8);
        }

        byte[] source = image.GetData();
        int sourceWidth = image.GetWidth();
        int sourceHeight = image.GetHeight();
        if (_useAi && name.Length > 0 && Math.Max(sourceWidth, sourceHeight) < side && !AiUpscaler.Unavailable)
        {
            int wantWidth = Math.Min(sourceWidth * 4, side);
            int wantHeight = Math.Min(sourceHeight * 4, side);
            string key = AiUpscaler.KeyOf(name, source, sourceWidth, sourceHeight, true);
            if (AiUpscaler.Cached(key) is { } cached && cached.GetWidth() == wantWidth && cached.GetHeight() == wantHeight)
            {
                return cached;
            }

            AiUpscaler.Request(key, source, sourceWidth, sourceHeight, true, wantWidth, wantHeight, _ => Interlocked.Exchange(ref _groundReady, 1));
        }

        byte[] pixels = Enlarge(source, sourceWidth, sourceHeight, side, side, true, out int width, out int height);
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
    }

    private static void StartEnlarging(Entry entry)
    {
        bool ai = _useAi && !AiUpscaler.Unavailable;
        if (entry.Started && (!ai || entry.AiAsked))
        {
            return;
        }

        bool classicToo = !entry.Started;
        entry.Started = true;
        entry.AiAsked |= ai;
        Image source = entry.Original;
        if (source.GetFormat() != Image.Format.Rgba8 || source.HasMipmaps())
        {
            source = (Image)source.Duplicate();
            source.ClearMipmaps();
            source.Convert(Image.Format.Rgba8);
        }

        int width = source.GetWidth();
        int height = source.GetHeight();
        byte[] data = source.GetData();
        int factor = Math.Max(width, height) <= 128 ? 4 : 2;
        int wantWidth = Math.Min(width * factor, LargestResult);
        int wantHeight = Math.Min(height * factor, LargestResult);
        int aiWidth = Math.Min(width * 4, LargestResult);
        int aiHeight = Math.Min(height * 4, LargestResult);
        bool mipmaps = entry.Original.HasMipmaps();
        Task.Run(async () =>
        {
            await Workers.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ai)
                {
                    string key = AiUpscaler.KeyOf(entry.Name, data, width, height, false);
                    if (AiUpscaler.Cached(key) is { } cached && cached.GetWidth() == aiWidth && cached.GetHeight() == aiHeight)
                    {
                        if (mipmaps)
                        {
                            cached.GenerateMipmaps();
                        }

                        Finished.Enqueue((entry, cached, true));
                        if (!classicToo || entry.Classic is not null)
                        {
                            return;
                        }
                    }
                    else
                    {
                        AiUpscaler.Request(key, data, width, height, false, aiWidth, aiHeight, image =>
                        {
                            if (mipmaps)
                            {
                                image.GenerateMipmaps();
                            }

                            Finished.Enqueue((entry, image, true));
                        });
                    }
                }

                if (classicToo)
                {
                    byte[] pixels = Enlarge(data, width, height, wantWidth, wantHeight, false, out int newWidth, out int newHeight);
                    Image image = Image.CreateFromData(newWidth, newHeight, false, Image.Format.Rgba8, pixels);
                    if (mipmaps)
                    {
                        image.GenerateMipmaps();
                    }

                    Finished.Enqueue((entry, image, false));
                }
            }
            catch (Exception ex)
            {
                GD.PushWarning($"HD texture '{entry.Name}' could not be enlarged: {ex.Message}");
            }
            finally
            {
                Workers.Release();
            }
        });
    }

    /// <summary>Enlarges RGBA pixels by whole doublings up to the wanted size, then sharpens.</summary>
    internal static byte[] Enlarge(byte[] rgba, int width, int height, int wantWidth, int wantHeight, bool tiles, out int newWidth, out int newHeight)
    {
        // Work premultiplied in floats so see-through texels lend no colour to their neighbours.
        float[] pixels = new float[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            float alpha = rgba[(i * 4) + 3] / 255f;
            pixels[(i * 4) + 0] = rgba[(i * 4) + 0] / 255f * alpha;
            pixels[(i * 4) + 1] = rgba[(i * 4) + 1] / 255f * alpha;
            pixels[(i * 4) + 2] = rgba[(i * 4) + 2] / 255f * alpha;
            pixels[(i * 4) + 3] = alpha;
        }

        bool grew = false;
        while (width * 2 <= wantWidth && height * 2 <= wantHeight)
        {
            pixels = Double(pixels, width, height, tiles);
            width *= 2;
            height *= 2;
            grew = true;
        }

        if (grew)
        {
            pixels = Sharpen(pixels, width, height, tiles);
        }

        newWidth = width;
        newHeight = height;
        byte[] result = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            float alpha = Math.Clamp(pixels[(i * 4) + 3], 0f, 1f);
            float divide = alpha > 0.002f ? 1f / alpha : 0f;
            result[(i * 4) + 0] = ToByte(pixels[(i * 4) + 0] * divide);
            result[(i * 4) + 1] = ToByte(pixels[(i * 4) + 1] * divide);
            result[(i * 4) + 2] = ToByte(pixels[(i * 4) + 2] * divide);
            result[(i * 4) + 3] = ToByte(alpha);
        }

        return result;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)((value * 255f) + 0.5f), 0, 255);

    /// <summary>
    /// Doubles a picture with a Catmull-Rom filter. Ground textures tile, so their samples wrap round the edges.
    /// Each new texel sits a quarter texel from the old centres, so the weights are fixed.
    /// </summary>
    private static float[] Double(float[] source, int width, int height, bool tiles)
    {
        // Catmull-Rom weights at offsets of a quarter and three quarters of a texel.
        float[] near = { -0.0703125f, 0.8671875f, 0.2265625f, -0.0234375f };
        float[] far = { -0.0234375f, 0.2265625f, 0.8671875f, -0.0703125f };
        int newWidth = width * 2;
        int newHeight = height * 2;

        // Across first, then down, each a 4-tap pass.
        float[] across = new float[newWidth * height * 4];
        Parallel.For(0, height, row =>
        {
            for (int x = 0; x < newWidth; x++)
            {
                int from = (x >> 1) - ((x & 1) == 0 ? 2 : 1);
                float[] weights = (x & 1) == 0 ? far : near;
                for (int channel = 0; channel < 4; channel++)
                {
                    float sum = 0f;
                    for (int tap = 0; tap < 4; tap++)
                    {
                        int column = Edge(from + tap, width, tiles);
                        sum += source[(((row * width) + column) * 4) + channel] * weights[tap];
                    }

                    across[(((row * newWidth) + x) * 4) + channel] = sum;
                }
            }
        });

        float[] result = new float[newWidth * newHeight * 4];
        Parallel.For(0, newHeight, y =>
        {
            int from = (y >> 1) - ((y & 1) == 0 ? 2 : 1);
            float[] weights = (y & 1) == 0 ? far : near;
            for (int x = 0; x < newWidth; x++)
            {
                for (int channel = 0; channel < 4; channel++)
                {
                    float sum = 0f;
                    for (int tap = 0; tap < 4; tap++)
                    {
                        int row = Edge(from + tap, height, tiles);
                        sum += across[(((row * newWidth) + x) * 4) + channel] * weights[tap];
                    }

                    result[(((y * newWidth) + x) * 4) + channel] = sum;
                }
            }
        });

        return result;
    }

    /// <summary>An unsharp mask over a 3x3 blur, on colour only (the see-through edge stays smooth).</summary>
    private static float[] Sharpen(float[] source, int width, int height, bool tiles)
    {
        float[] result = (float[])source.Clone();
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int index = ((y * width) + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    float blur = 0f;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int row = Edge(y + dy, height, tiles);
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int column = Edge(x + dx, width, tiles);
                            float weight = (dx == 0 ? 2f : 1f) * (dy == 0 ? 2f : 1f) / 16f;
                            blur += source[(((row * width) + column) * 4) + channel] * weight;
                        }
                    }

                    float value = source[index + channel] + ((source[index + channel] - blur) * SharpenAmount);
                    // Premultiplied colour never exceeds its own alpha.
                    result[index + channel] = Math.Clamp(value, 0f, Math.Max(0f, source[index + 3]));
                }

                result[index + 3] = Math.Clamp(source[index + 3], 0f, 1f);
            }
        });

        return result;
    }

    /// <summary>A sample past the edge wraps round on tiling ground textures and is held at the edge on model pictures.</summary>
    private static int Edge(int value, int size, bool tiles) => tiles ? ((value % size) + size) % size : Math.Clamp(value, 0, size - 1);

    private sealed class Entry
    {
        public Entry(string name, ImageTexture texture, Image original)
        {
            Name = name;
            Texture = texture;
            Original = original;
            Shown = original;
        }

        public string Name { get; }

        public ImageTexture Texture { get; }

        public Image Original { get; }

        /// <summary>The sharpened enlarged copy.</summary>
        public Image? Classic { get; set; }

        /// <summary>The copy Real-ESRGAN made.</summary>
        public Image? Ai { get; set; }

        /// <summary>The picture the texture holds now.</summary>
        public Image? Shown { get; set; }

        public bool Started { get; set; }

        public bool AiAsked { get; set; }

        /// <summary>The best HD picture there is so far: the AI copy when wanted and ready, else the sharpened one.</summary>
        public Image? Best(bool ai) => ai && Ai is not null ? Ai : Classic;
    }
}
