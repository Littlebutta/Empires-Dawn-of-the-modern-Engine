using System.Buffers.Binary;
using System.Text;
using OpenEDMW.Assets.Database;

namespace OpenEDMW.Assets.Units;

/// <summary>
/// The start of a unit definition (<c>units/*.udf</c>): which model and textures a unit uses.
/// <para>
/// Layout: "USTR", version, length-prefixed name, one integer, then entries of one flag byte
/// and a length-prefixed string: model, texture, shadow texture. Effect attachments follow (not
/// decoded). The file ends with 35 animation records of 24 bytes (4 flag bytes, blend time,
/// first frame, last frame, milliseconds per frame, one more value) and 39 more bytes.
/// </para>
/// </summary>
/// <param name="Name">Name stored in the file.</param>
/// <param name="ModelName">Model in <c>models/</c> without extension.</param>
/// <param name="TextureName">Texture in <c>textures/</c> without extension; may be empty.</param>
/// <param name="ShadowTextureName">Shadow texture name; may be empty.</param>
public sealed record UnitDefinition(string Name, string ModelName, string TextureName, string ShadowTextureName)
{
    /// <summary>Number of animation records at the end of a unit definition.</summary>
    public const int AnimationSlotCount = 35;

    private const int AnimationRecordSize = 24;
    private const int TrailerSize = 39;
    private const int AttackSlot = 0;
    private const int CarryWalkSlot = 2;
    private const int DeathSlot = 4;
    private const int IdleSlot = 7;
    private const int WalkSlot = 13;

    /// <summary>
    /// The unit's animations by slot; empty when the file is too short to hold them. Slots that a
    /// unit does not use are not valid ranges.
    /// </summary>
    public IReadOnlyList<AnimationRange> Animations { get; init; } = Array.Empty<AnimationRange>();

    /// <summary>Frames of the attack.</summary>
    public AnimationRange Attack => Slot(AttackSlot);

    /// <summary>Frames of the walk cycle.</summary>
    public AnimationRange Walk => Slot(WalkSlot);

    /// <summary>Frames shown while standing.</summary>
    public AnimationRange Idle => Slot(IdleSlot);

    /// <summary>Frames of dying; the last one is the body on the ground.</summary>
    public AnimationRange Death => Slot(DeathSlot);

    /// <summary>Frames of walking with a load (citizens).</summary>
    public AnimationRange CarryWalk => Slot(CarryWalkSlot);

    /// <summary>Frames of hammering on a building site (citizens, kneeling with a hammer).</summary>
    public AnimationRange Build => Slot(1);

    /// <summary>Frames of chopping wood with an axe swung overhead (citizens).</summary>
    public AnimationRange Chop => Slot(3);

    /// <summary>Frames of farm work with a long-handled scythe or hoe (citizens).</summary>
    public AnimationRange Farm => Slot(6);

    /// <summary>Frames of mining with a pickaxe (citizens).</summary>
    public AnimationRange Mine => Slot(9);

    /// <summary>Frames of picking food from a bush, kneeling (citizens).</summary>
    public AnimationRange Forage => Slot(10);

    private AnimationRange Slot(int index) => index < Animations.Count ? Animations[index] : default;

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

        return new UnitDefinition(name, values[0], values[1], values[2])
        {
            Animations = ReadAnimations(data, position),
        };
    }

    private static IReadOnlyList<AnimationRange> ReadAnimations(ReadOnlySpan<byte> data, int headerEnd)
    {
        int start = data.Length - TrailerSize - (AnimationSlotCount * AnimationRecordSize);
        if (start < headerEnd)
        {
            return Array.Empty<AnimationRange>();
        }

        var animations = new AnimationRange[AnimationSlotCount];
        for (int slot = 0; slot < AnimationSlotCount; slot++)
        {
            ReadOnlySpan<byte> record = data.Slice(start + (slot * AnimationRecordSize), AnimationRecordSize);
            int first = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
            int last = BinaryPrimitives.ReadInt32LittleEndian(record[12..]);
            int milliseconds = BinaryPrimitives.ReadInt32LittleEndian(record[16..]);

            // An unused slot reads as frame 0 to 0; a single frame only counts when it is not frame 0.
            animations[slot] = last > first || first > 0 ? new AnimationRange(first, last, milliseconds) : default;
        }

        return animations;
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
