using System.Buffers.Binary;

namespace OpenEDMW.Assets.Textures;

/// <summary>Decoder for Truevision TGA images (true colour, greyscale and colour mapped, raw or RLE).</summary>
public static class TgaDecoder
{
    private const int HeaderSize = 18;

    /// <summary>Number of bytes an uncompressed TGA occupies, or -1 if that cannot be known without decoding.</summary>
    public static int GetStoredLength(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || data[2] is not (1 or 2 or 3))
        {
            return -1;
        }

        int colourMapBytes = data[1] == 0
            ? 0
            : BinaryPrimitives.ReadUInt16LittleEndian(data[5..]) * ((data[7] + 7) / 8);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        return HeaderSize + data[0] + colourMapBytes + (width * height * ((data[16] + 7) / 8));
    }

    /// <summary>Decodes a TGA file to RGBA.</summary>
    /// <exception cref="InvalidDataException">The data is not a supported TGA image.</exception>
    public static DecodedImage Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException("TGA data is shorter than its header.");
        }

        int idLength = data[0];
        int colourMapType = data[1];
        int imageType = data[2];
        int colourMapStart = BinaryPrimitives.ReadUInt16LittleEndian(data[3..]);
        int colourMapLength = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
        int colourMapDepth = data[7];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        int depth = data[16];
        int descriptor = data[17];

        bool rle = imageType is 9 or 10 or 11;
        int baseType = rle ? imageType - 8 : imageType;
        int pixelBytes = (depth + 7) / 8;

        bool supported = baseType switch
        {
            1 => colourMapType == 1 && depth == 8 && colourMapDepth is 15 or 16 or 24 or 32,
            2 => depth is 15 or 16 or 24 or 32,
            3 => depth == 8,
            _ => false,
        };

        if (!supported || width == 0 || height == 0)
        {
            throw new InvalidDataException($"Unsupported TGA image (type {imageType}, {depth} bits).");
        }

        int position = HeaderSize + idLength;
        int paletteEntryBytes = (colourMapDepth + 7) / 8;
        ReadOnlySpan<byte> palette = default;
        if (colourMapType == 1)
        {
            int paletteBytes = colourMapLength * paletteEntryBytes;
            if (position + paletteBytes > data.Length)
            {
                throw new InvalidDataException("TGA colour map is truncated.");
            }

            palette = data.Slice(position, paletteBytes);
            position += paletteBytes;
        }

        int pixelCount = width * height;
        byte[] raw = new byte[pixelCount * pixelBytes];
        if (rle)
        {
            DecodeRunLength(data[position..], raw, pixelBytes);
        }
        else
        {
            if (position + raw.Length > data.Length)
            {
                throw new InvalidDataException("TGA pixel data is truncated.");
            }

            data.Slice(position, raw.Length).CopyTo(raw);
        }

        bool topToBottom = (descriptor & 0x20) != 0;
        bool rightToLeft = (descriptor & 0x10) != 0;
        bool hasAlpha = (baseType == 2 && depth == 32) || (baseType == 1 && colourMapDepth == 32);
        byte[] rgba = new byte[pixelCount * 4];

        for (int y = 0; y < height; y++)
        {
            int sourceRow = topToBottom ? y : height - 1 - y;
            for (int x = 0; x < width; x++)
            {
                int sourceColumn = rightToLeft ? width - 1 - x : x;
                ReadOnlySpan<byte> pixel = raw.AsSpan(((sourceRow * width) + sourceColumn) * pixelBytes, pixelBytes);
                Span<byte> target = rgba.AsSpan(((y * width) + x) * 4, 4);

                switch (baseType)
                {
                    case 1:
                        int index = pixel[0] - colourMapStart;
                        if ((uint)index >= (uint)colourMapLength)
                        {
                            throw new InvalidDataException("TGA pixel refers to a colour outside the colour map.");
                        }

                        WriteColour(palette.Slice(index * paletteEntryBytes, paletteEntryBytes), colourMapDepth, target);
                        break;
                    case 2:
                        WriteColour(pixel, depth, target);
                        break;
                    default:
                        target[0] = target[1] = target[2] = pixel[0];
                        target[3] = 255;
                        break;
                }
            }
        }

        return new DecodedImage(width, height, rgba, hasAlpha);
    }

    private static void WriteColour(ReadOnlySpan<byte> source, int depth, Span<byte> target)
    {
        if (depth is 15 or 16)
        {
            int value = source[0] | (source[1] << 8);
            target[0] = Expand5((value >> 10) & 31);
            target[1] = Expand5((value >> 5) & 31);
            target[2] = Expand5(value & 31);
            target[3] = 255;
        }
        else
        {
            target[0] = source[2];
            target[1] = source[1];
            target[2] = source[0];
            target[3] = depth == 32 ? source[3] : (byte)255;
        }
    }

    private static byte Expand5(int value) => (byte)((value << 3) | (value >> 2));

    private static void DecodeRunLength(ReadOnlySpan<byte> source, Span<byte> target, int pixelBytes)
    {
        int read = 0;
        int written = 0;

        while (written < target.Length)
        {
            if (read >= source.Length)
            {
                throw new InvalidDataException("TGA run-length data is truncated.");
            }

            int packet = source[read++];
            int count = (packet & 0x7F) + 1;
            int bytes = count * pixelBytes;
            if (written + bytes > target.Length)
            {
                throw new InvalidDataException("TGA run-length data overruns the image.");
            }

            if ((packet & 0x80) != 0)
            {
                if (read + pixelBytes > source.Length)
                {
                    throw new InvalidDataException("TGA run-length data is truncated.");
                }

                ReadOnlySpan<byte> pixel = source.Slice(read, pixelBytes);
                read += pixelBytes;
                for (int i = 0; i < count; i++)
                {
                    pixel.CopyTo(target[(written + (i * pixelBytes))..]);
                }
            }
            else
            {
                if (read + bytes > source.Length)
                {
                    throw new InvalidDataException("TGA run-length data is truncated.");
                }

                source.Slice(read, bytes).CopyTo(target[written..]);
                read += bytes;
            }

            written += bytes;
        }
    }
}
