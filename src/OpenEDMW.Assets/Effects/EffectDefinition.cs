using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Effects;

/// <summary>
/// The parts of one of the game's effects, read from an <c>effects/&lt;name&gt;.edf</c> file.
/// The file starts with "ESTR" and a version number; each part then begins with four texts
/// (its name, a model, a second model that is empty in the files seen, a texture), each a
/// length followed by characters ending in two zero bytes, and a turn about the upright axis in
/// radians. The many numbers after that (sizes, timings, colours) are not decoded yet, so the
/// parts are found by looking for the next such group of four texts.
/// </summary>
public sealed class EffectDefinition
{
    private const uint Magic = 0x52545345; // "ESTR"
    private const int LongestText = 128;

    private EffectDefinition(IReadOnlyList<EffectPart> parts) => Parts = parts;

    /// <summary>The parts in file order; the first is the root that the others hang from.</summary>
    public IReadOnlyList<EffectPart> Parts { get; }

    /// <summary>Reads an effect. Throws <see cref="InvalidDataException"/> when the data is not one.</summary>
    public static EffectDefinition Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
        {
            throw new InvalidDataException("Not an effect definition: the file does not start with ESTR.");
        }

        var parts = new List<EffectPart>();
        int offset = 8;
        while (offset < data.Length)
        {
            if (TryReadPart(data, offset, out EffectPart? part, out int end))
            {
                parts.Add(part!);
                offset = end;
            }
            else
            {
                offset++;
            }
        }

        return new EffectDefinition(parts);
    }

    private static bool TryReadPart(ReadOnlySpan<byte> data, int offset, out EffectPart? part, out int end)
    {
        part = null;
        end = offset;
        Span<int> starts = stackalloc int[4];
        Span<int> lengths = stackalloc int[4];
        for (int i = 0; i < 4; i++)
        {
            if (end + 4 > data.Length)
            {
                return false;
            }

            int length = BinaryPrimitives.ReadInt32LittleEndian(data[end..]);
            if (length < 2 || length > LongestText || end + 4 + length > data.Length
                || data[end + 4 + length - 1] != 0 || data[end + 4 + length - 2] != 0)
            {
                return false;
            }

            for (int c = 0; c < length - 2; c++)
            {
                byte letter = data[end + 4 + c];
                if (letter < 32 || letter > 126)
                {
                    return false;
                }
            }

            starts[i] = end + 4;
            lengths[i] = length - 2;
            end += 4 + length;
        }

        if (lengths[0] == 0 || end + 4 > data.Length)
        {
            return false;
        }

        float turn = BinaryPrimitives.ReadSingleLittleEndian(data[end..]);
        if (float.IsNaN(turn) || MathF.Abs(turn) > 7f)
        {
            return false;
        }

        end += 4;
        part = new EffectPart(
            Encoding.Latin1.GetString(data.Slice(starts[0], lengths[0])),
            Encoding.Latin1.GetString(data.Slice(starts[1], lengths[1])),
            Encoding.Latin1.GetString(data.Slice(starts[3], lengths[3])),
            turn);
        return true;
    }
}

/// <summary>One part of an effect: a model with a texture, turned about the upright axis.</summary>
/// <param name="Name">The part's name in the effect editor, such as "Arrows" or "New".</param>
/// <param name="ModelName">The model in <c>models/</c>, without extension; empty for a part that only groups others.</param>
/// <param name="TextureName">The texture in <c>textures/</c>, without extension; may be empty.</param>
/// <param name="Turn">The turn about the upright axis in radians.</param>
public sealed record EffectPart(string Name, string ModelName, string TextureName, float Turn);
