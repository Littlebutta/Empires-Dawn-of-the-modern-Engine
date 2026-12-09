using System.Buffers.Binary;

namespace OpenEDMW.Assets.Textures;

/// <summary>Payload type stored inside an <c>.sst</c> texture.</summary>
public enum SstPayload
{
    /// <summary>A complete TGA file.</summary>
    Tga = 0,

    /// <summary>A complete DDS file.</summary>
    Dds = 1,
}

/// <summary>
/// A Stainless Steel Studios <c>.sst</c> texture: a 15-byte header in front of one or more
/// ordinary TGA or DDS files.
/// <para>
/// Header: u8 payload type, u8 mip level count, u32 image count, u32 width, u32 height, u8 flags.
/// </para>
/// </summary>
public sealed class SstTexture
{
    /// <summary>Size of the header that precedes the embedded image.</summary>
    public const int HeaderSize = 15;

    private SstTexture(SstPayload payload, int mipCount, int imageCount, int width, int height, byte flags, DecodedImage image)
    {
        Payload = payload;
        MipCount = mipCount;
        ImageCount = imageCount;
        Width = width;
        Height = height;
        Flags = flags;
        Image = image;
    }

    /// <summary>Embedded file type.</summary>
    public SstPayload Payload { get; }

    /// <summary>Mip level count recorded in the header.</summary>
    public int MipCount { get; }

    /// <summary>Number of images recorded in the header. Only the first is decoded.</summary>
    public int ImageCount { get; }

    /// <summary>Width recorded in the header.</summary>
    public int Width { get; }

    /// <summary>Height recorded in the header.</summary>
    public int Height { get; }

    /// <summary>Format flags byte from the header (0 for TGA, 4 or 5 for DXT1, 7 for DXT3 in shipped files).</summary>
    public byte Flags { get; }

    /// <summary>The first image, decoded to RGBA.</summary>
    public DecodedImage Image { get; }

    /// <summary>Parses an <c>.sst</c> file and decodes its first image.</summary>
    /// <exception cref="InvalidDataException">The data is not a supported texture.</exception>
    public static SstTexture Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize + 18)
        {
            throw new InvalidDataException("SST texture is too short.");
        }

        byte payload = data[0];
        int mipCount = data[1];
        uint imageCount = BinaryPrimitives.ReadUInt32LittleEndian(data[2..]);
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(data[6..]);
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(data[10..]);
        byte flags = data[14];

        if (payload > 1 || imageCount == 0 || imageCount > 4096 || width > 16384 || height > 16384)
        {
            throw new InvalidDataException("SST texture header is not recognised.");
        }

        ReadOnlySpan<byte> body = data[HeaderSize..];
        DecodedImage image = payload == (byte)SstPayload.Dds ? DdsDecoder.Decode(body) : TgaDecoder.Decode(body);
        return new SstTexture((SstPayload)payload, mipCount, (int)imageCount, (int)width, (int)height, flags, image);
    }
}
