using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>How a picture is turned into its winter look.</summary>
public enum SnowLook
{
    /// <summary>Ground: the whole picture becomes snow, with the grain of the grass or earth under it showing as drifts.</summary>
    Ground,

    /// <summary>Plants, logs and rocks: leaves and grass turn white, wood and stone get a dusting.</summary>
    Frosted,

    /// <summary>Firs and pines: snow lies on the needles but much of their green still shows.</summary>
    Dusted,
}

/// <summary>
/// The winter biome's pictures. The game has no snow ground or snowy plants, so they are made on
/// the player's computer from the grass, plant and rock pictures of their own install: nothing
/// is shipped. A texture name with one of the prefixes below means "the winter look of the
/// texture named after the prefix"; the texture loaders make it on demand, and the HD look then
/// enlarges it like any other picture.
/// </summary>
public static class SnowArt
{
    /// <summary>Prefix of a snow-covered ground picture.</summary>
    public const string GroundPrefix = "wntr_";

    /// <summary>Prefix of a frosted plant, log or rock picture.</summary>
    public const string FrostedPrefix = "frst_";

    /// <summary>Prefix of a fir's picture with snow on its needles.</summary>
    public const string DustedPrefix = "dust_";

    /// <summary>Fresh snow in the light, and snow in shade (bluer and darker).</summary>
    // Kept well under full white: the sun's light is added on top, and brighter snow burns out to a blank sheet.
    private static readonly Color SnowLight = new(0.68f, 0.62f, 0.57f);
    private static readonly Color SnowShade = new(0.38f, 0.39f, 0.44f);

    /// <summary>Splits a winter texture name into the game texture it is made from and the look; false for any other name.</summary>
    public static bool TryParse(string name, out string source, out SnowLook look)
    {
        (string Prefix, SnowLook Look)[] kinds = { (GroundPrefix, SnowLook.Ground), (FrostedPrefix, SnowLook.Frosted), (DustedPrefix, SnowLook.Dusted) };
        foreach ((string prefix, SnowLook kind) in kinds)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length)
            {
                source = name[prefix.Length..];
                look = kind;
                return true;
            }
        }

        source = name;
        look = SnowLook.Ground;
        return false;
    }

    /// <summary>The prefix for a look.</summary>
    public static string PrefixOf(SnowLook look) => look switch
    {
        SnowLook.Ground => GroundPrefix,
        SnowLook.Frosted => FrostedPrefix,
        _ => DustedPrefix,
    };

    /// <summary>The winter look of a picture (RGBA, 8 bits a channel); the picture given is left as it is.</summary>
    public static Image Make(Image original, SnowLook look, string sourceName)
    {
        var image = (Image)original.Duplicate();
        if (image.IsCompressed())
        {
            image.Decompress();
        }

        if (image.HasMipmaps())
        {
            image.ClearMipmaps();
        }

        image.Convert(Image.Format.Rgba8);
        byte[] data = image.GetData();
        int width = image.GetWidth();
        int height = image.GetHeight();
        if (look == SnowLook.Ground)
        {
            SnowGround(data, EarthShowing(sourceName));
        }
        else
        {
            Frost(data, look == SnowLook.Dusted);
        }

        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, data);
    }

    /// <summary>How much of the ground under the snow shows through: more on bare earth, forest floors and dying grass than on meadows.</summary>
    /// <remarks>
    /// Raised from 0.3 / 0.2 / 0.08 when winter maps became snow all over: the ground kinds are
    /// what keeps such a map from looking flat and grey (Devin: "too grey and bland").
    /// </remarks>
    private static float EarthShowing(string sourceName)
    {
        if (sourceName.Contains("Dark Sand", StringComparison.OrdinalIgnoreCase) || sourceName.Contains("Undergrowth", StringComparison.OrdinalIgnoreCase))
        {
            return 0.6f;
        }

        if (sourceName.Contains("Dying", StringComparison.OrdinalIgnoreCase) || sourceName.Contains("patch", StringComparison.OrdinalIgnoreCase))
        {
            return 0.45f;
        }

        if (sourceName.Contains("Rock", StringComparison.OrdinalIgnoreCase) || sourceName.Contains("Dirt", StringComparison.OrdinalIgnoreCase) || sourceName.Contains("Log", StringComparison.OrdinalIgnoreCase))
        {
            return 0.55f;
        }

        return sourceName.Contains("Grass2", StringComparison.OrdinalIgnoreCase) || sourceName.Contains("Beach", StringComparison.OrdinalIgnoreCase) ? 0.25f : 0.14f;
    }

    private static float Brightness(byte r, byte g, byte b) => ((0.299f * r) + (0.587f * g) + (0.114f * b)) / 255f;

    /// <summary>
    /// Ground under snow: the picture's own light and dark (grass blades, pebbles, cracks) becomes
    /// the snow's drifts and hollows, stretched to its full range so every ground kind reads as
    /// snow of the same brightness; the darkest parts let a little of the earth through.
    /// </summary>
    /// <summary>Snow over dark, lush ground: wind-packed and blue.</summary>
    private static readonly Color PackedTone = new(0.86f, 0.92f, 1.05f);

    /// <summary>Snow over pale, dry ground: old and crusted, a little grey-warm.</summary>
    private static readonly Color CrustedTone = new(0.95f, 0.9f, 0.84f);

    private static void SnowGround(byte[] data, float earth)
    {
        float low = 1f;
        float high = 0f;
        double sum = 0;
        int pixels = data.Length / 4;
        for (int i = 0; i < data.Length; i += 4)
        {
            float light = Brightness(data[i], data[i + 1], data[i + 2]);
            low = MathF.Min(low, light);
            high = MathF.Max(high, light);
            sum += light;
        }

        float mean = pixels > 0 ? (float)(sum / pixels) : 0.5f;
        float range = MathF.Max(0.08f, MathF.Max(high - mean, mean - low));
        // Each ground kind keeps a cast of its own, so a winter map's broad soft areas read as
        // different snow rather than one flat white (Devin: "too grey and bland").
        Color tone = PackedTone.Lerp(CrustedTone, Math.Clamp((mean - 0.3f) / 0.25f, 0f, 1f));
        for (int i = 0; i < data.Length; i += 4)
        {
            float light = Brightness(data[i], data[i + 1], data[i + 2]);
            // -1 (the deepest hollow) to 1 (the brightest crest) round the picture's own middle.
            float relief = Math.Clamp((light - mean) / range, -1f, 1f);
            // Snow is bright nearly everywhere; only real hollows fall into blue shade.
            float lit = Math.Clamp(0.6f + (relief * 0.75f), 0f, 1f);
            Color snow = SnowShade.Lerp(SnowLight, lit) * tone;
            // The earth shows in the hollows most, and a little in the middle tones too.
            float through = earth * Math.Clamp((0.3f - relief) / 1.3f, 0f, 1f);
            data[i] = Channel(Mathf.Lerp(snow.R, data[i] / 255f * 0.8f, through));
            data[i + 1] = Channel(Mathf.Lerp(snow.G, data[i + 1] / 255f * 0.8f, through));
            data[i + 2] = Channel(Mathf.Lerp(snow.B, data[i + 2] / 255f * 0.85f, through));
        }
    }

    /// <summary>
    /// Plants, wood and stone in winter. Leaves, needles and grass (green or straw-yellow pixels)
    /// carry snow; bark and rock (brown and grey) get a light dusting, more where they are bright,
    /// which is where the light, and so the snow, falls. See-through parts stay see-through.
    /// </summary>
    private static void Frost(byte[] data, bool needles)
    {
        for (int i = 0; i < data.Length; i += 4)
        {
            float r = data[i] / 255f;
            float g = data[i + 1] / 255f;
            float b = data[i + 2] / 255f;
            float light = (0.299f * r) + (0.587f * g) + (0.114f * b);
            // Leafy: green leads red and blue (leaves, needles), or red and green both lead blue (straw, dry grass).
            float green = Math.Clamp((g - MathF.Max(r, b)) * 6f, 0f, 1f);
            float straw = Math.Clamp((MathF.Min(r, g) - b - 0.12f) * 4f, 0f, 1f) * Math.Clamp((g - (r * 0.8f)) * 5f, 0f, 1f);
            float leafy = MathF.Max(green, straw);
            float cover;
            if (needles)
            {
                // Snow sits on the lit boughs; the shaded needles keep their dark green.
                cover = leafy * Math.Clamp((light - 0.18f) * 3.2f, 0f, 0.85f);
                cover = MathF.Max(cover, Math.Clamp((light - 0.45f) * 0.8f, 0f, 0.3f));
            }
            else
            {
                cover = MathF.Max(leafy * 0.9f, Math.Clamp(0.12f + ((light - 0.3f) * 0.9f), 0.1f, 0.55f));
            }

            Color snow = SnowShade.Lerp(SnowLight, Math.Clamp(0.35f + (light * 1.3f), 0f, 1f));
            data[i] = Channel(Mathf.Lerp(r, snow.R, cover));
            data[i + 1] = Channel(Mathf.Lerp(g, snow.G, cover));
            data[i + 2] = Channel(Mathf.Lerp(b, snow.B, cover));
        }
    }

    private static byte Channel(float value) => (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
}
