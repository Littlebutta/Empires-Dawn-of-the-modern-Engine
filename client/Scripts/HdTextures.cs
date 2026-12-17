using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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

    /// <summary>The biggest an enlarged model texture gets on a side (for the start-up pass).</summary>
    public static int LargestSide => _largestAi;

    /// <summary>The biggest an AI copy gets with the "AI Ultra" choice.</summary>
    private const int LargestUltra = 2048;
    private static volatile int _largestAi = LargestResult;

    /// <summary>Sets the AI size before any texture is tracked (the start-up pass).</summary>
    public static void ChooseAiSize(bool large) => _largestAi = large ? LargestUltra : LargestResult;

    /// <summary>Side of an enlarged ground picture (TerrainView's HD ground layers).</summary>
    public const int GroundSide = 1024;

    /// <summary>How strongly the unsharp mask brings back detail after enlarging.</summary>
    private const float SharpenAmount = 0.55f;

    /// <summary>
    /// How much of the sharpened enlargement is always mixed into the AI copy. Real-ESRGAN redraws
    /// painted detail (metal, wood, faces, trim) beautifully, but it smooths fine grain (grass,
    /// gravel) and turns tiny repeating patterns (chain mail) into stripes. Where the AI copy strays
    /// far from the plain enlargement (it is inventing, not sharpening), the plain one takes over;
    /// elsewhere this share keeps a little of the original's grain.
    /// </summary>
    private const float ClassicShareModels = 0.2f;

    /// <inheritdoc cref="ClassicShareModels"/>
    private const float ClassicShareGround = 0.35f;

    /// <summary>Average colour difference (0-255) below which the AI copy is trusted fully, and above which the plain one wins.</summary>
    private const float TrustBelow = 12f;

    /// <inheritdoc cref="TrustBelow"/>
    private const float DistrustAbove = 30f;

    private static readonly string[] InterfacePrefixes =
    {
        "but_", "cur_", "ui_", "3du_", "act_", "ub_", "uicontrols", "miscicons", "eegeneric", "silverrivet", "uib_", "int_", "gui", "menu", "mapfull", "scenfull", "popup", "civbuilder", "civtranny", "border", "camped",
    };

    private static readonly List<Entry> Entries = new();
    private static readonly Dictionary<ulong, ImageTexture> Reliefs = new();

    /// <summary>How steep the relief made from a picture is, before the Video tab's strength.</summary>
    private const float ReliefSteepness = 3.5f;
    private static readonly ConcurrentQueue<(Entry Entry, Image Image, bool Ai, Image Relief)> Finished = new();
    /// <summary>Background threads the HD work may use: all the cores but two, which stay free for the game and the graphics driver.</summary>
    public static int SpareCores { get; } = Math.Max(1, System.Environment.ProcessorCount - 2);

    /// <summary>Shared by the texture and the model work, so together they never take every core.</summary>
    internal static readonly SemaphoreSlim Workers = new(SpareCores);
    private static volatile bool _stopping;

    /// <summary>
    /// Called as the program closes: lets the enlargements under way finish and starts no more, so
    /// that no worker thread calls into the engine while it shuts down (that crashed on exit).
    /// </summary>
    internal static void StopWorkers()
    {
        _stopping = true;
        DateTime until = DateTime.UtcNow.AddSeconds(8);
        for (int i = 0; i < SpareCores; i++)
        {
            TimeSpan left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !Workers.Wait(left))
            {
                break;
            }
        }
    }
    private static readonly Queue<Entry> ToSwap = new();

    /// <summary>Milliseconds a frame spent putting pictures on the graphics card.</summary>
    private const double SwapMilliseconds = 3.0;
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
        // The map type window's pictures are menu art: enlarged, all but a corner of each came out
        // dark (Devin: "map icons are broken"); the ones whose names hold a space never were enlarged.
        if (Math.Max(width, height) >= LargestToEnlarge * 2 || Math.Min(width, height) < 4 || name.Contains(' ') || MapTypePicker.IsPicture(name))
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
    /// The relief (normal map) that goes with a world texture in the HD look: flat until the HD
    /// picture is ready, then made from it. Null for textures that are not enlarged.
    /// </summary>
    public static Texture2D? NormalOf(Texture2D texture)
    {
        lock (Entries)
        {
            return Reliefs.TryGetValue(texture.GetInstanceId(), out ImageTexture? relief) ? relief : null;
        }
    }

    /// <summary>
    /// A normal map made from a picture's own shading: its fine light and dark detail is taken as
    /// height (broad shading is removed first, so a dark roof is not read as a pit), and the
    /// slopes of that height tilt the surface normal. Lit by the HD sun and sky, stones, thatch,
    /// bark, planks and cloth then catch light and shadow on their own. Y+ (OpenGL) convention.
    /// </summary>
    public static Image ReliefOf(Image picture, bool tiles)
    {
        Image source = picture;
        if (source.GetFormat() != Image.Format.Rgba8 || source.HasMipmaps())
        {
            source = (Image)source.Duplicate();
            source.ClearMipmaps();
            source.Convert(Image.Format.Rgba8);
        }

        int w = source.GetWidth();
        int h = source.GetHeight();
        byte[] rgba = source.GetData();
        var height = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            height[i] = ((0.299f * rgba[o]) + (0.587f * rgba[o + 1]) + (0.114f * rgba[o + 2])) / 255f;
        }

        int radius = Math.Max(2, Math.Max(w, h) / 48);
        float[] broad = BoxBlur(BoxBlur(height, w, h, radius, tiles, true), w, h, radius, tiles, false);
        for (int i = 0; i < height.Length; i++)
        {
            height[i] -= broad[i];
        }

        // Slopes are per texel; a larger picture of the same thing has gentler steps, so scale up.
        float steep = ReliefSteepness * Math.Max(w, h) / 256f;
        byte[] result = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        {
            int up = Edge(y - 1, h, tiles);
            int down = Edge(y + 1, h, tiles);
            for (int x = 0; x < w; x++)
            {
                int left = Edge(x - 1, w, tiles);
                int right = Edge(x + 1, w, tiles);
                float dx = (height[(y * w) + right] - height[(y * w) + left]) * 0.5f * steep;
                float dy = (height[(down * w) + x] - height[(up * w) + x]) * 0.5f * steep;
                float nx = -dx;
                float ny = dy;
                float length = MathF.Sqrt((nx * nx) + (ny * ny) + 1f);
                int o = ((y * w) + x) * 3;
                result[o] = (byte)Math.Clamp((int)(((nx / length) * 127.5f) + 127.5f), 0, 255);
                result[o + 1] = (byte)Math.Clamp((int)(((ny / length) * 127.5f) + 127.5f), 0, 255);
                result[o + 2] = (byte)Math.Clamp((int)(((1f / length) * 127.5f) + 127.5f), 0, 255);
            }
        }

        Image relief = Image.CreateFromData(w, h, false, Image.Format.Rgb8, result);
        relief.GenerateMipmaps(true);
        return relief;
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
            Reliefs[texture.GetInstanceId()] = entry.Relief;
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
            Reliefs.Clear();
        }

        ToSwap.Clear();

        while (Finished.TryDequeue(out _))
        {
        }
    }

    /// <summary>
    /// Switches every tracked texture to the HD picture (made in the background if needed) or back
    /// to the original. <paramref name="ai"/> picks the AI copies over the sharpened ones.
    /// </summary>
    public static void Apply(bool hd, bool ai = true, bool large = false)
    {
        _wanted = hd;
        _useAi = ai;
        int largest = large ? LargestUltra : LargestResult;
        bool resized = largest != _largestAi;
        _largestAi = largest;
        Entry[] entries;
        lock (Entries)
        {
            entries = Entries.ToArray();
        }

        if (resized)
        {
            // The other AI size was chosen: the AI copies are made (or read from the cache) again.
            foreach (Entry entry in entries)
            {
                if (ReferenceEquals(entry.Shown, entry.Ai))
                {
                    entry.Shown = null;
                }

                entry.Ai = null;
                entry.AiRelief = null;
                entry.AiAsked = false;
            }
        }

        // Putting a picture on the graphics card costs time, and there can be hundreds: they are
        // swapped a few a frame (see Poll) so switching looks never holds the game up.
        ToSwap.Clear();
        foreach (Entry entry in entries)
        {
            Image? want = hd ? entry.Best(ai) : entry.Original;
            if (want is not null && !ReferenceEquals(entry.Shown, want))
            {
                ToSwap.Enqueue(entry);
            }

            if (hd && (entry.Classic is null || (ai && entry.Ai is null)))
            {
                StartEnlarging(entry);
            }
        }
    }

    /// <summary>Shows the picture an entry should show now; false when it already did.</summary>
    private static bool Show(Entry entry)
    {
        Image? want = _wanted ? entry.Best(_useAi) : entry.Original;
        if (want is null || ReferenceEquals(entry.Shown, want) || !GodotObject.IsInstanceValid(entry.Texture))
        {
            return false;
        }

        entry.Texture.SetImage(want);
        entry.Shown = want;
        entry.ShowRelief();
        return true;
    }

    /// <summary>Puts finished pictures in place; call once a frame from the main thread.</summary>
    public static void Poll()
    {
        bool any = false;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalMilliseconds < SwapMilliseconds && ToSwap.TryDequeue(out Entry? waiting))
        {
            any |= Show(waiting);
        }

        while (watch.Elapsed.TotalMilliseconds < SwapMilliseconds && Finished.TryDequeue(out (Entry Entry, Image Image, bool Ai, Image Relief) done))
        {
            if (done.Ai)
            {
                done.Entry.Ai = done.Image;
                done.Entry.AiRelief = done.Relief;
            }
            else
            {
                done.Entry.Classic = done.Image;
                done.Entry.ClassicRelief = done.Relief;
            }

            if (_wanted)
            {
                any |= Show(done.Entry);
            }
        }

        if (Interlocked.Exchange(ref _groundReady, 0) != 0 && _wanted && _useAi)
        {
            GroundReady?.Invoke();
        }

        if (any)
        {
            if (Finished.IsEmpty && ToSwap.Count == 0)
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
                return Mixed(cached, source, sourceWidth, sourceHeight, true, ClassicShareGround);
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
        int aiWidth = Math.Min(width * 4, _largestAi);
        int aiHeight = Math.Min(height * 4, _largestAi);
        bool mipmaps = entry.Original.HasMipmaps();
        Task.Run(async () =>
        {
            await Workers.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_stopping)
                {
                    return;
                }

                if (ai)
                {
                    string key = AiUpscaler.KeyOf(entry.Name, data, width, height, false, Math.Max(aiWidth, aiHeight) > LargestResult);
                    if (AiUpscaler.Cached(key) is { } stored && stored.GetWidth() == aiWidth && stored.GetHeight() == aiHeight)
                    {
                        Image cached = Mixed(stored, data, width, height, false, ClassicShareModels);
                        if (mipmaps)
                        {
                            cached.GenerateMipmaps();
                        }

                        Finished.Enqueue((entry, cached, true, ReliefOf(cached, false)));
                        if (!classicToo || entry.Classic is not null)
                        {
                            return;
                        }
                    }
                    else
                    {
                        AiUpscaler.Request(key, data, width, height, false, aiWidth, aiHeight, made =>
                        {
                            if (_stopping)
                            {
                                return;
                            }

                            Image image = Mixed(made, data, width, height, false, ClassicShareModels);
                            if (mipmaps)
                            {
                                image.GenerateMipmaps();
                            }

                            Finished.Enqueue((entry, image, true, ReliefOf(image, false)));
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

                    Finished.Enqueue((entry, image, false, ReliefOf(image, false)));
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

    /// <summary>
    /// Mixes the sharpened enlargement into an AI copy of the same picture: at least
    /// <paramref name="classicShare"/>, and all of it where the AI copy strays far from it.
    /// </summary>
    internal static Image Mixed(Image ai, byte[] source, int width, int height, bool tiles, float classicShare)
    {
        int w = ai.GetWidth();
        int h = ai.GetHeight();
        byte[] classic = Enlarge(source, width, height, w, h, tiles, out int classicWidth, out int classicHeight);
        if (classicWidth != w || classicHeight != h)
        {
            Image resized = Image.CreateFromData(classicWidth, classicHeight, false, Image.Format.Rgba8, classic);
            resized.Resize(w, h, Image.Interpolation.Lanczos);
            classic = resized.GetData();
        }

        byte[] pixels = ai.GetData();
        MixPixels(pixels, classic, w, h, tiles, classicShare);
        return Image.CreateFromData(w, h, false, Image.Format.Rgba8, pixels);
    }

    /// <summary>The mixing itself, on RGBA bytes; <paramref name="ai"/> is overwritten with the result.</summary>
    internal static void MixPixels(byte[] ai, byte[] classic, int w, int h, bool tiles, float classicShare)
    {
        // How far apart the two are at each texel, then averaged over a small square so the
        // choice follows regions (a patch of chain mail), not single texels.
        var difference = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            difference[i] = (Math.Abs(ai[o] - classic[o]) + Math.Abs(ai[o + 1] - classic[o + 1]) + Math.Abs(ai[o + 2] - classic[o + 2])) / 3f;
        }

        int radius = Math.Max(2, Math.Max(w, h) / 170);
        float[] smooth = BoxBlur(BoxBlur(difference, w, h, radius, tiles, true), w, h, radius, tiles, false);
        for (int i = 0; i < w * h; i++)
        {
            float t = Math.Clamp((smooth[i] - TrustBelow) / (DistrustAbove - TrustBelow), 0f, 1f);
            float share = Math.Max(classicShare, t * t * (3f - (2f * t)));
            int o = i * 4;
            for (int c = 0; c < 4; c++)
            {
                ai[o + c] = (byte)Math.Clamp((int)((ai[o + c] * (1f - share)) + (classic[o + c] * share) + 0.5f), 0, 255);
            }
        }
    }

    private static float[] BoxBlur(float[] values, int w, int h, int radius, bool tiles, bool across)
    {
        var result = new float[values.Length];
        int length = across ? w : h;
        int lines = across ? h : w;
        float scale = 1f / ((radius * 2) + 1);
        for (int line = 0; line < lines; line++)
        {
            for (int k = 0; k < length; k++)
            {
                float sum = 0f;
                for (int d = -radius; d <= radius; d++)
                {
                    int at = Edge(k + d, length, tiles);
                    sum += across ? values[(line * w) + at] : values[(at * w) + line];
                }

                if (across)
                {
                    result[(line * w) + k] = sum * scale;
                }
                else
                {
                    result[(k * w) + line] = sum * scale;
                }
            }
        }

        return result;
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

        /// <summary>The relief the models draw with; flat until an HD picture is ready.</summary>
        public ImageTexture Relief { get; } = ImageTexture.CreateFromImage(Flat());

        public Image? ClassicRelief { get; set; }

        public Image? AiRelief { get; set; }

        /// <summary>Puts the relief of the HD picture now shown in place.</summary>
        public void ShowRelief()
        {
            Image? relief = ReferenceEquals(Shown, Ai) ? AiRelief : ReferenceEquals(Shown, Classic) ? ClassicRelief : null;
            if (relief is not null)
            {
                Relief.SetImage(relief);
            }
        }

        private static Image Flat()
        {
            Image flat = Image.CreateEmpty(4, 4, false, Image.Format.Rgb8);
            flat.Fill(new Color(0.5f, 0.5f, 1f));
            return flat;
        }

        /// <summary>The best HD picture there is so far: the AI copy when wanted and ready, else the sharpened one.</summary>
        public Image? Best(bool ai) => ai && Ai is not null ? Ai : Classic;
    }
}
