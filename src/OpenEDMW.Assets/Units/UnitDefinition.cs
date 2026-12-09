using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Units;

/// <summary>
/// The start of a unit definition (<c>units/*.udf</c>): which model and textures a unit uses.
/// <para>
/// Layout: "USTR", version, length-prefixed name, one integer, then entries of one flag byte
/// and a length-prefixed string: model, texture, shadow texture. The rest is not decoded yet.
/// </para>
/// </summary>
/// <param name="Name">Name stored in the file.</param>
/// <param name="ModelName">Model in <c>models/</c> without extension.</param>
/// <param name="TextureName">Texture in <c>textures/</c> without extension; may be empty.</param>
/// <param name="ShadowTextureName">Shadow texture name; may be empty.</param>
public sealed record UnitDefinition(string Name, string ModelName, string TextureName, string ShadowTextureName)
{
    /// <summary>Reads the header of a unit definition.</summary>
    /// <exception cref="InvalidDataException">The file is not a unit definition.</exception>
    public static UnitDefinition Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("USTR"u8))
        {
            throw new InvalidDataException("Not a unit definition: missing 'USTR' signature.");
        }

        int position = 8;
        string name = ReadString(data, ref position);
        position += 4;

        var values = new string[3];
        for (int i = 0; i < values.Length; i++)
        {
            if (position >= data.Length)
            {
                throw new InvalidDataException("Unit definition ended early.");
            }

            position++; // flag byte
            values[i] = ReadString(data, ref position);
        }

        return new UnitDefinition(name, values[0], values[1], values[2]);
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int position)
    {
        if (position + 4 > data.Length)
        {
            throw new InvalidDataException("Unit definition ended early.");
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
        position += 4;
        if (length < 0 || length > data.Length - position)
        {
            throw new InvalidDataException("Unit definition has a damaged string.");
        }

        ReadOnlySpan<byte> text = data.Slice(position, length);
        position += length;
        int end = text.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? text[..end] : text);
    }
}
