namespace OpenEDMW.Assets.Textures;

/// <summary>An image decoded to 8-bit RGBA, rows stored top to bottom.</summary>
public sealed class DecodedImage
{
    /// <summary>Creates an image over an existing RGBA buffer of <c>width * height * 4</c> bytes.</summary>
    public DecodedImage(int width, int height, byte[] rgba, bool hasAlpha)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (width <= 0 || height <= 0 || rgba.Length != (long)width * height * 4)
        {
            throw new ArgumentException("Pixel buffer does not match the image dimensions.");
        }

        Width = width;
        Height = height;
        Rgba = rgba;
        HasAlpha = hasAlpha;
    }

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    /// <summary>Pixels as R, G, B, A bytes, top row first.</summary>
    public byte[] Rgba { get; }

    /// <summary>True when the source carried an alpha channel.</summary>
    public bool HasAlpha { get; }
}
