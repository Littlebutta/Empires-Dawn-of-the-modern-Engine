using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Database;

/// <summary>One terrain type from <c>db/dbterrain.dat</c>.</summary>
/// <param name="Id">Index of the type; scenario terrain refers to it.</param>
/// <param name="Name">Editor name, for example "Grass Base". Empty for unused slots.</param>
/// <param name="TextureName">Ground texture without folder or extension, for example "Base Grass".</param>
/// <param name="UiTextureName">Editor button texture without folder or extension.</param>
/// <param name="TextureGroup">Types that share a ground texture share this number.</param>
/// <param name="SurfaceClass">Kind of ground: 0 grass and water, 2 gravel, 8 floors, 9 cliff, 11 sand.</param>
public sealed record TerrainType(int Id, string Name, string TextureName, string UiTextureName, int TextureGroup, int SurfaceClass = 0)
{
    /// <summary>True for cliff faces, which nothing can walk on.</summary>
    public bool IsCliff => SurfaceClass == 9;

    /// <summary>True for the water types, which are drawn below the water surface.</summary>
    public bool IsWater => Name.StartsWith("Water", StringComparison.OrdinalIgnoreCase)
        || Name.StartsWith("Coral", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads <c>db/dbterrain.dat</c>.
/// <para>
/// Layout: record count, then per record a length-prefixed texture path, a 100-byte name,
/// a 100-byte editor texture path and 104 bytes of values (the third integer is the texture group).
/// </para>
/// </summary>
public static class TerrainTable
{
    private const int NameSize = 100;
    private const int ValuesSize = 104;

    /// <summary>Reads all terrain types; the list index equals <see cref="TerrainType.Id"/>.</summary>
    /// <exception cref="InvalidDataException">The table is damaged.</exception>
    public static IReadOnlyList<TerrainType> Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("Terrain table is too short.");
        }

        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || count > 65536)
        {
            throw new InvalidDataException("Terrain table has an invalid record count.");
        }

        var types = new List<TerrainType>(count);
        int position = 4;
        for (int index = 0; index < count; index++)
        {
            if (position + 4 > data.Length)
            {
                throw new InvalidDataException("Terrain table ended early.");
            }

            int textureLength = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
            position += 4;
            if (textureLength < 0 || position + (long)textureLength + NameSize + NameSize + ValuesSize > data.Length)
            {
                throw new InvalidDataException("Terrain table ended early.");
            }

            string texture = ReadText(data.Slice(position, textureLength));
            position += textureLength;
            string name = ReadText(data.Slice(position, NameSize));
            position += NameSize;
            string uiTexture = ReadText(data.Slice(position, NameSize));
            position += NameSize;
            int group = BinaryPrimitives.ReadInt32LittleEndian(data[(position + 8)..]);
            int surfaceClass = BinaryPrimitives.ReadInt32LittleEndian(data[(position + 20)..]);
            position += ValuesSize;

            types.Add(new TerrainType(index, name, StripFolder(texture), StripFolder(uiTexture), group, surfaceClass));
        }

        return types;
    }

    private static string ReadText(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? field[..end] : field);
    }

    private static string StripFolder(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? path[(slash + 1)..] : path;
    }
}
