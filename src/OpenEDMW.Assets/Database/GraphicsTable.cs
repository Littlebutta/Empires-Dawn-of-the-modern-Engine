using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Database;

/// <summary>One entry of <c>db/dbgraphics.dat</c>.</summary>
/// <param name="Id">Index of the entry; objects refer to it.</param>
/// <param name="Name">Internal name, for example "Q Tnk10 - Sherman V (USA)".</param>
/// <param name="UnitFileName">Name of the unit definition in <c>units/</c> without extension; may be empty.</param>
/// <param name="ModelPath">Direct model path for entries that have no unit definition; may be empty.</param>
public sealed record GraphicEntry(int Id, string Name, string UnitFileName, string ModelPath);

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
            position += TailSize;

            // Placeholder entries carry an "XXX" marker instead of a unit definition.
            if (unitFile.StartsWith("XXX", StringComparison.Ordinal))
            {
                unitFile = string.Empty;
            }

            entries.Add(new GraphicEntry(index, name, unitFile, modelPath));
        }

        return entries;
    }

    private static string ReadText(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? field[..end] : field);
    }
}
