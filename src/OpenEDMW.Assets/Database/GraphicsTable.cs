using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Database;

/// <summary>One entry of <c>db/dbgraphics.dat</c>.</summary>
/// <param name="Id">Index of the entry; objects refer to it.</param>
/// <param name="Name">Internal name, for example "Q Tnk10 - Sherman V (USA)".</param>
/// <param name="UnitFileName">Name of the unit definition in <c>units/</c> without extension; may be empty.</param>
/// <param name="ModelPath">Direct model path for entries that have no unit definition; may be empty.</param>
/// <param name="Walk">Model frames of the walk cycle; not valid when the entry has none.</param>
/// <param name="Idle">Model frames shown while standing; not valid when the entry has none.</param>
public sealed record GraphicEntry(
    int Id,
    string Name,
    string UnitFileName,
    string ModelPath,
    AnimationRange Walk = default,
    AnimationRange Idle = default);

/// <summary>A run of model frames that plays as one animation.</summary>
/// <param name="FirstFrame">First frame of the run.</param>
/// <param name="LastFrame">Last frame of the run.</param>
/// <param name="MillisecondsPerFrame">How long each frame is shown.</param>
public readonly record struct AnimationRange(int FirstFrame, int LastFrame, int MillisecondsPerFrame)
{
    /// <summary>True when the range names at least one frame and has a frame time.</summary>
    public bool IsValid => FirstFrame >= 0 && LastFrame >= FirstFrame && MillisecondsPerFrame > 0;

    /// <summary>Number of frames in the run.</summary>
    public int FrameCount => LastFrame - FirstFrame + 1;
}

/// <summary>
/// Reads <c>db/dbgraphics.dat</c>.
/// <para>
/// Layout: record count, then per record 33 length-prefixed strings (name, model path, textures)
/// followed by 816 bytes: a 100-byte name, a 100-byte unit definition name and values.
/// </para>
/// </summary>
public static class GraphicsTable
{
    private const int StringCount = 33;
    private const int TailSize = 816;
    private const int NameSize = 100;
    private const int WalkAnimationOffset = 264;
    private const int IdleAnimationOffset = 304;

    /// <summary>Reads all entries; the list index equals <see cref="GraphicEntry.Id"/>.</summary>
    /// <exception cref="InvalidDataException">The table is damaged.</exception>
    public static IReadOnlyList<GraphicEntry> Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("Graphics table is too short.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || count > 1 << 20)
        {
            throw new InvalidDataException("Graphics table has an invalid record count.");
        }

        var entries = new List<GraphicEntry>(count);
        int position = 4;
        for (int index = 0; index < count; index++)
        {
            string modelPath = string.Empty;
            for (int s = 0; s < StringCount; s++)
            {
                if (position + 4 > data.Length)
                {
                    throw new InvalidDataException("Graphics table ended early.");
                }

                int length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
                position += 4;
                if (length < 0 || length > data.Length - position)
                {
                    throw new InvalidDataException($"Graphics table record {index} is damaged.");
                }

                if (s == 1)
                {
                    modelPath = ReadText(data.Slice(position, length));
                }

                position += length;
            }

            if (position + TailSize > data.Length)
            {
                throw new InvalidDataException("Graphics table ended early.");
            }

            string name = ReadText(data.Slice(position, NameSize));
            string unitFile = ReadText(data.Slice(position + NameSize, NameSize));
            AnimationRange walk = ReadAnimation(data.Slice(position + WalkAnimationOffset, 12));
            AnimationRange idle = ReadAnimation(data.Slice(position + IdleAnimationOffset, 12));
            position += TailSize;

            // Placeholder entries carry an "XXX" marker instead of a unit definition.
            if (unitFile.StartsWith("XXX", StringComparison.Ordinal))
            {
                unitFile = string.Empty;
            }

            entries.Add(new GraphicEntry(index, name, unitFile, modelPath, walk, idle));
        }

        return entries;
    }

    private static AnimationRange ReadAnimation(ReadOnlySpan<byte> field) => new(
        BinaryPrimitives.ReadInt32LittleEndian(field),
        BinaryPrimitives.ReadInt32LittleEndian(field[4..]),
        BinaryPrimitives.ReadInt32LittleEndian(field[8..]));

    private static string ReadText(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? field[..end] : field);
    }
}
