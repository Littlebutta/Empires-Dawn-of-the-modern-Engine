using System.Buffers.Binary;

namespace OpenEDMW.Assets.Textures;

/// <summary>
/// Decoder for DirectDraw Surface files as used by the game: DXT1, DXT3 and DXT5 block
/// compression plus uncompressed 16/24/32-bit layouts. Only the largest mip level is decoded.
/// </summary>
public static class DdsDecoder
{
    private const int HeaderSize = 128;
    private const uint FlagFourCc = 0x4;
    private const uint FlagAlphaPixels = 0x1;

    /// <summary>Decodes the top mip level of a DDS file to RGBA.</summary>
    /// <exception cref="InvalidDataException">The data is not a supported DDS image.</exception>
    public static DecodedImage Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || !data[..4].SequenceEqual("DDS "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 124)
        {
            throw new InvalidDataException("Not a DDS image.");
        }

        int height = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        int width = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        uint formatFlags = BinaryPrimitives.ReadUInt32LittleEndian(data[80..]);
        ReadOnlySpan<byte> fourCc = data.Slice(84, 4);
        int bitCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[88..]);
        uint redMask = BinaryPrimitives.ReadUInt32LittleEndian(data[92..]);
        uint greenMask = BinaryPrimitives.ReadUInt32LittleEndian(data[96..]);
        uint blueMask = BinaryPrimitives.ReadUInt32LittleEndian(data[100..]);
        uint alphaMask = BinaryPrimitives.ReadUInt32LittleEndian(data[104..]);

        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
        {
            throw new InvalidDataException("DDS image has invalid dimensions.");
        }

        ReadOnlySpan<byte> pixels = data[HeaderSize..];
        byte[] rgba = new byte[width * height * 4];

        if ((formatFlags & FlagFourCc) != 0)
        {
            int kind = fourCc.SequenceEqual("DXT1"u8) ? 1
                : fourCc.SequenceEqual("DXT2"u8) || fourCc.SequenceEqual("DXT3"u8) ? 3
                : fourCc.SequenceEqual("DXT4"u8) || fourCc.SequenceEqual("DXT5"u8) ? 5
                : 0;
            if (kind == 0)
            {
                throw new InvalidDataException("Unsupported DDS compression.");
            }

            bool sawTransparency = DecodeBlocks(pixels, rgba, width, height, kind);
            return new DecodedImage(width, height, rgba, kind != 1 || sawTransparency);
        }

        if (bitCount is not (16 or 24 or 32))
        {
            throw new InvalidDataException($"Unsupported DDS bit depth {bitCount}.");
        }

        bool hasAlpha = (formatFlags & FlagAlphaPixels) != 0 && alphaMask != 0;
        int pixelBytes = bitCount / 8;
        if (pixels.Length < (long)width * height * pixelBytes)
        {
            throw new InvalidDataException("DDS pixel data is truncated.");
        }

        for (int i = 0; i < width * height; i++)
        {
            ReadOnlySpan<byte> source = pixels.Slice(i * pixelBytes, pixelBytes);
            uint value = pixelBytes switch
            {
                2 => BinaryPrimitives.ReadUInt16LittleEndian(source),
                3 => (uint)(source[0] | (source[1] << 8) | (source[2] << 16)),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(source),
            };

            rgba[i * 4] = Extract(value, redMask);
            rgba[(i * 4) + 1] = Extract(value, greenMask);
            rgba[(i * 4) + 2] = Extract(value, blueMask);
            rgba[(i * 4) + 3] = hasAlpha ? Extract(value, alphaMask) : (byte)255;
        }

        return new DecodedImage(width, height, rgba, hasAlpha);
    }

    private static byte Extract(uint value, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift;
        return (byte)((((value & mask) >> shift) * 255) / max);
    }

    private static bool DecodeBlocks(ReadOnlySpan<byte> source, byte[] rgba, int width, int height, int kind)
    {
        int blockBytes = kind == 1 ? 8 : 16;
        int blocksWide = (width + 3) / 4;
        int blocksHigh = (height + 3) / 4;
        if (source.Length < (long)blocksWide * blocksHigh * blockBytes)
        {
            throw new InvalidDataException("DDS block data is truncated.");
        }

        bool sawTransparency = false;
        Span<byte> colours = stackalloc byte[16];
        Span<byte> alphas = stackalloc byte[8];
        int position = 0;

        for (int blockY = 0; blockY < blocksHigh; blockY++)
        {
            for (int blockX = 0; blockX < blocksWide; blockX++)
            {
                ReadOnlySpan<byte> block = source.Slice(position, blockBytes);
                position += blockBytes;
                ReadOnlySpan<byte> colourBlock = kind == 1 ? block : block[8..];

                int c0 = colourBlock[0] | (colourBlock[1] << 8);
                int c1 = colourBlock[2] | (colourBlock[3] << 8);
                Unpack565(c0, colours);
                Unpack565(c1, colours[4..]);

                // Only DXT1 has the three-colour mode with a transparent fourth entry.
                if (kind != 1 || c0 > c1)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        colours[8 + i] = (byte)(((2 * colours[i]) + colours[4 + i] + 1) / 3);
                        colours[12 + i] = (byte)((colours[i] + (2 * colours[4 + i]) + 1) / 3);
                    }

                    colours[11] = 255;
                    colours[15] = 255;
                }
                else
                {
                    for (int i = 0; i < 3; i++)
                    {
                        colours[8 + i] = (byte)((colours[i] + colours[4 + i]) / 2);
                        colours[12 + i] = 0;
                    }

                    colours[11] = 255;
                    colours[15] = 0;
                }

                uint colourBits = BinaryPrimitives.ReadUInt32LittleEndian(colourBlock[4..]);
                ulong alphaBits = 0;

                if (kind == 3)
                {
                    alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(block);
                }
                else if (kind == 5)
                {
                    alphas[0] = block[0];
                    alphas[1] = block[1];
                    if (alphas[0] > alphas[1])
                    {
                        for (int i = 1; i < 7; i++)
                        {
                            alphas[1 + i] = (byte)((((7 - i) * alphas[0]) + (i * alphas[1]) + 3) / 7);
                        }
                    }
                    else
                    {
                        for (int i = 1; i < 5; i++)
                        {
                            alphas[1 + i] = (byte)((((5 - i) * alphas[0]) + (i * alphas[1]) + 2) / 5);
                        }

                        alphas[6] = 0;
                        alphas[7] = 255;
                    }

                    alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
                }

                for (int pixel = 0; pixel < 16; pixel++)
                {
                    int x = (blockX * 4) + (pixel & 3);
                    int y = (blockY * 4) + (pixel >> 2);
                    if (x >= width || y >= height)
                    {
                        continue;
                    }

                    int code = (int)((colourBits >> (pixel * 2)) & 3);
                    int target = ((y * width) + x) * 4;
                    rgba[target] = colours[code * 4];
                    rgba[target + 1] = colours[(code * 4) + 1];
                    rgba[target + 2] = colours[(code * 4) + 2];

                    byte alpha = kind switch
                    {
                        1 => colours[(code * 4) + 3],
                        3 => (byte)(((alphaBits >> (pixel * 4)) & 0xF) * 17),
                        _ => alphas[(int)((alphaBits >> (pixel * 3)) & 7)],
                    };

                    rgba[target + 3] = alpha;
                    sawTransparency |= alpha != 255;
                }
            }
        }

        return sawTransparency;
    }

    private static void Unpack565(int value, Span<byte> target)
    {
        int r = (value >> 11) & 31;
        int g = (value >> 5) & 63;
        int b = value & 31;
        target[0] = (byte)((r << 3) | (r >> 2));
        target[1] = (byte)((g << 2) | (g >> 4));
        target[2] = (byte)((b << 3) | (b >> 2));
        target[3] = 255;
    }
}
