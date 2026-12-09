using System.Buffers.Binary;

namespace OpenEDMW.Assets.Sounds;

/// <summary>
/// The plain (uncompressed) sound inside a RIFF .wav file: its format and its sample bytes.
/// 8-bit samples are unsigned and 16-bit samples are signed little-endian, as in the file.
/// </summary>
public sealed class WaveFile
{
    private WaveFile(int channels, int sampleRate, int bitsPerSample, byte[] samples)
    {
        Channels = channels;
        SampleRate = sampleRate;
        BitsPerSample = bitsPerSample;
        Samples = samples;
    }

    /// <summary>1 for mono, 2 for stereo.</summary>
    public int Channels { get; }

    /// <summary>Samples per second.</summary>
    public int SampleRate { get; }

    /// <summary>8 or 16.</summary>
    public int BitsPerSample { get; }

    /// <summary>The sample bytes as stored in the file.</summary>
    public byte[] Samples { get; }

    /// <summary>
    /// Reads a .wav file. Returns false for anything that is not plain 8-bit or 16-bit PCM,
    /// for example a compressed wave.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> data, out WaveFile? wave)
    {
        wave = null;
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            return false;
        }

        int channels = 0;
        int sampleRate = 0;
        int bits = 0;
        bool plain = false;
        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            ReadOnlySpan<byte> id = data.Slice(offset, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            int start = offset + 8;
            long available = Math.Min(size, data.Length - start);
            if (id.SequenceEqual("fmt "u8) && available >= 16)
            {
                plain = BinaryPrimitives.ReadUInt16LittleEndian(data[start..]) == 1;
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data[(start + 2)..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(data[(start + 4)..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(data[(start + 14)..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!plain || channels is < 1 or > 2 || sampleRate <= 0 || bits is not (8 or 16))
                {
                    return false;
                }

                int frame = channels * bits / 8;
                int length = (int)(available - (available % frame));
                wave = new WaveFile(channels, sampleRate, bits, data.Slice(start, length).ToArray());
                return true;
            }

            offset = start + (int)Math.Min(size + (size & 1), int.MaxValue - start);
            if (offset < start)
            {
                break;
            }
        }

        return false;
    }
}
