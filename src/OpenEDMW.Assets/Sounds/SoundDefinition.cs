using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Sounds;

/// <summary>
/// One sound of the game, read from a <c>sounds/&lt;name&gt;.sdf</c> file. The file starts with
/// "SSTR", then a count of wave files (each a length and a name that ends in two zero bytes),
/// the volume as a fraction, two numbers whose meaning is not known yet, the distance in tiles
/// over which the sound is heard, and a byte that is 1 for a sound that repeats.
/// The wave files themselves are in <c>sounds/high</c> and <c>sounds/low</c>.
/// </summary>
public sealed class SoundDefinition
{
    private const uint Magic = 0x52545353; // "SSTR"

    private SoundDefinition(IReadOnlyList<string> files, float volume, int priority, int category, int range, bool loop)
    {
        Files = files;
        Volume = volume;
        Priority = priority;
        Category = category;
        Range = range;
        Loop = loop;
    }

    /// <summary>Names of the wave files, without a folder. The game picks one.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>Loudness from 0 to 1.</summary>
    public float Volume { get; }

    /// <summary>First number after the volume (1 to 4 in the files seen); probably a priority.</summary>
    public int Priority { get; }

    /// <summary>Second number after the volume; not decoded.</summary>
    public int Category { get; }

    /// <summary>How far the sound carries, in tiles.</summary>
    public int Range { get; }

    /// <summary>True for a sound that repeats, such as an ambience or an engine.</summary>
    public bool Loop { get; }

    /// <summary>Reads a sound definition. Throws <see cref="InvalidDataException"/> when the data is not one.</summary>
    public static SoundDefinition Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
        {
            throw new InvalidDataException("Not a sound definition: the file does not start with SSTR.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (count < 0 || count > 64)
        {
            throw new InvalidDataException($"Sound definition names {count} files.");
        }

        int offset = 8;
        var files = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            if (offset + 4 > data.Length)
            {
                throw new InvalidDataException("Sound definition ends inside its file list.");
            }

            int length = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
            offset += 4;
            if (length < 0 || offset + length > data.Length)
            {
                throw new InvalidDataException("Sound definition has a file name that runs past the end.");
            }

            ReadOnlySpan<byte> name = data.Slice(offset, length);
            int end = name.IndexOf((byte)0);
            files.Add(Encoding.Latin1.GetString(end >= 0 ? name[..end] : name));
            offset += length;
        }

        if (offset + 18 > data.Length)
        {
            throw new InvalidDataException("Sound definition ends before its settings.");
        }

        float volume = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
        int priority = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
        int category = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 8)..]);
        int range = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 12)..]);
        bool loop = data[offset + 16] != 0;
        return new SoundDefinition(files, Math.Clamp(volume, 0f, 1f), priority, category, range, loop);
    }
}
