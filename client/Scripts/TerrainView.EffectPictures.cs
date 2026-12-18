using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// How effect pictures are made ready to draw. The game's smoke and steam pictures are not quite
/// clear at their edges (up to 15% opaque and bright there), which showed every puff as a square;
/// a picture with no alpha on a white ground (the scorch mark) is a darkening, not a glow; and a
/// few unfinished effects in the install still name the developers' stand-in smiley.
/// </summary>
public partial class TerrainView
{
    /// <summary>Share of a picture's side over which its edges fade out.</summary>
    private const float PictureFeather = 0.14f;

    /// <summary>Brightness at the edge (0 to 1) above which a picture without alpha counts as a white ground.</summary>
    private const float WhiteGround = 0.8f;

    private readonly Dictionary<ulong, Texture2D> _featheredPictures = new();
    private readonly Dictionary<ulong, bool> _whiteGroundPictures = new();

    /// <summary>
    /// True for the stand-in pictures and models of unfinished effects ("StandinSmile", a yellow
    /// smiley; "standinbox"): the game never shows them, so neither do we.
    /// </summary>
    private static bool IsStandIn(string name) => name.StartsWith("standin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The picture as an effect draws it: with alpha, its edges faded to clear so no puff shows
    /// its square; dark marks on white (<paramref name="marks"/>) given an alpha from their
    /// darkness, white clear and black solid, then faded at the edges the same way; any other
    /// picture without alpha as it is. Made once per loaded picture.
    /// </summary>
    private Texture2D EffectPicture(Texture2D picture, bool alpha, bool marks)
    {
        if (!alpha && !marks)
        {
            return picture;
        }

        ulong key = picture.GetInstanceId();
        if (_featheredPictures.TryGetValue(key, out Texture2D? done))
        {
            return done;
        }

        Texture2D result = picture;
        if (picture.GetImage() is { } source && source.GetWidth() > 2 && source.GetHeight() > 2)
        {
            Image image = (Image)source.Duplicate();
            if (image.IsCompressed())
            {
                image.Decompress();
            }

            bool mipmaps = image.HasMipmaps();
            if (mipmaps)
            {
                image.ClearMipmaps();
            }

            image.Convert(Image.Format.Rgba8);
            int width = image.GetWidth();
            int height = image.GetHeight();
            for (int y = 0; y < height; y++)
            {
                float v = (y + 0.5f) / height;
                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    float edge = Math.Min(Math.Min(u, 1f - u), Math.Min(v, 1f - v));
                    if (edge >= PictureFeather && !marks)
                    {
                        continue;
                    }

                    float fade = Mathf.SmoothStep(0f, PictureFeather, edge);
                    Color pixel = image.GetPixel(x, y);
                    if (marks)
                    {
                        float bright = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                        pixel.A = 1f - bright;
                    }

                    pixel.A *= fade;
                    image.SetPixel(x, y, pixel);
                }
            }

            if (mipmaps)
            {
                image.GenerateMipmaps();
            }

            result = ImageTexture.CreateFromImage(image);
        }

        _featheredPictures[key] = result;
        return result;
    }

    /// <summary>
    /// True for a picture without alpha whose edges are white: dark marks drawn on white (the
    /// scorch), which darken what lies under them instead of being added to it.
    /// </summary>
    private bool IsOnWhiteGround(Texture2D picture)
    {
        ulong key = picture.GetInstanceId();
        if (_whiteGroundPictures.TryGetValue(key, out bool white))
        {
            return white;
        }

        white = false;
        if (picture.GetImage() is { } source)
        {
            Image image = source;
            if (image.IsCompressed())
            {
                image = (Image)source.Duplicate();
                image.Decompress();
            }

            int width = image.GetWidth();
            int height = image.GetHeight();
            float sum = 0f;
            int count = 0;
            for (int i = 0; i < width; i++)
            {
                foreach (Color pixel in new[] { image.GetPixel(i, 0), image.GetPixel(i, height - 1) })
                {
                    sum += Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                    count++;
                }
            }

            for (int i = 0; i < height; i++)
            {
                foreach (Color pixel in new[] { image.GetPixel(0, i), image.GetPixel(width - 1, i) })
                {
                    sum += Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                    count++;
                }
            }

            white = count > 0 && sum / count >= WhiteGround;
        }

        _whiteGroundPictures[key] = white;
        return white;
    }
}

public partial class TerrainView
{
    /// <summary>Samples across a ground picture, each way, that it must clear.</summary>
    private const int GroundPictureSamples = 5;

    /// <summary>
    /// Where a picture lying on the ground goes: tilted to the slope under it and raised just
    /// enough to clear every bump of the ground under its visible middle, so the ground never
    /// cuts a straight edge through it (a crater on uneven ground showed a hard square side).
    /// The basis has no scale: <paramref name="size"/> is only how far it reaches.
    /// </summary>
    private Transform3D GroundPicture(Vector3 at, float size, float turn, float lift)
    {
        float column = at.X / GridSpacing;
        float row = -at.Z / GridSpacing;
        float ground = GroundHeight(column, row);
        float reach = Math.Max(0.25f, size * 0.5f) / GridSpacing;
        float east = GroundHeight(column + reach, row);
        float west = GroundHeight(column - reach, row);
        float north = GroundHeight(column, row + reach);
        float south = GroundHeight(column, row - reach);
        float slopeX = (east - west) / (2f * reach * GridSpacing);
        float slopeZ = -(north - south) / (2f * reach * GridSpacing);
        Vector3 normal = new Vector3(-slopeX, 1f, -slopeZ).Normalized();

        // The plane through the middle with that slope; lift it over the highest point it would cut.
        float rest = Math.Max(at.Y, ground);
        float clear = 0f;
        float half = reach * 0.85f;
        for (int j = 0; j < GroundPictureSamples; j++)
        {
            for (int i = 0; i < GroundPictureSamples; i++)
            {
                float dx = (((2f * i) / (GroundPictureSamples - 1)) - 1f) * half;
                float dy = (((2f * j) / (GroundPictureSamples - 1)) - 1f) * half;
                float plane = rest + (slopeX * dx * GridSpacing) + (slopeZ * -dy * GridSpacing);
                clear = Math.Max(clear, GroundHeight(column + dx, row + dy) - plane);
            }
        }

        Basis tilt = new Basis(new Quaternion(Vector3.Up, normal));
        return new Transform3D(tilt * new Basis(Vector3.Up, turn) * new Basis(Vector3.Right, -Mathf.Pi / 2f),
            new Vector3(at.X, rest + clear + lift, at.Z));
    }
}
