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

    /// <summary>
    /// The unit's sounds: a counted list of entries (u32 length, name ending in two zero bytes,
    /// u32 kind, u32 frame, u32 1). Kind 0 sounds play when the unit's animation reaches their frame
    /// (weapon blows, work tools; one of those sharing a frame at random, 0x706ec3), 1 firing;
    /// 2 order voices, 7 death, 16 selection, 122 being made, 14 moving.
    /// Empty when the list is not found.
    /// </summary>
    public IReadOnlyList<UnitSound> Sounds { get; init; } = Array.Empty<UnitSound>();

    /// <summary>The effects the unit plays and when (see <see cref="UnitEffect"/>); empty when the list is not found.</summary>
    public IReadOnlyList<UnitEffect> Effects { get; init; } = Array.Empty<UnitEffect>();

    /// <summary>The sounds of the unit's weapon: kind 1 (firing) and kind 0 sounds that are not a citizen's work tools.</summary>
    public IEnumerable<string> AttackSounds => Sounds
        .Where(sound => sound.Kind == 1 || (sound.Kind == 0 && !sound.Name.StartsWith("cit-", StringComparison.OrdinalIgnoreCase)))
        .Select(sound => sound.Name);

    /// <summary>
    /// The sounds of the unit being made (kind 122): "Obj-Create Archer" when a bowman leaves the
    /// barracks, "ve_completearmory" when an English armoury is finished. The game plays them on the
    /// object's event 0x7a (0x0070684a, sound picked in 0x00738df9), which it raises when the object
    /// is complete (its +0x61b mark).
    /// </summary>
    public IEnumerable<string> MadeSounds => Sounds
        .Where(sound => sound.Kind == 122)
        .Select(sound => sound.Name);

    /// <summary>The sounds of the unit on the move (kind 14: a tank's engine, a horse's trot; kind 13: an aircraft's engine drone); those for water are left out.</summary>
    public IEnumerable<string> MoveSounds => Sounds
        .Where(sound => (sound.Kind == 14 || sound.Kind == 13) && !sound.Name.EndsWith("-Water", StringComparison.OrdinalIgnoreCase))
        .Select(sound => sound.Name);

    /// <summary>Frames of the attack.</summary>
    public AnimationRange Attack => Slot(AttackSlot);

    /// <summary>
    /// The frame of the attack on which the blow lands or the shot leaves, or -1 when it is the
    /// attack's first frame. The game lists, for each animation, the frames inside it that a kind 0
    /// sound plays on (0x715660, from the per-frame sound lists that 0x715a60 and 0x715d80 read),
    /// and an attack fires when the unit's drawn frame reaches the first of them (0x6e4839 with
    /// 0x6d165d, then 0x70cd5b as the frames go by); with none listed it fires as the swing begins.
    /// For a spearman that is the sword's clang six frames in; most guns and bows fire at once.
    /// </summary>
    public int AttackBlowFrame => FirstSoundFrame(Attack);

    /// <summary>The first frame inside an animation that a kind 0 sound plays on; -1 for none.</summary>
    public int FirstSoundFrame(AnimationRange range)
    {
        if (!range.IsValid)
        {
            return -1;
        }

        int first = -1;
        foreach (UnitSound sound in Sounds)
        {
            if (sound.Kind == 0 && sound.Animation >= range.FirstFrame && sound.Animation <= range.LastFrame
                && (first < 0 || sound.Animation < first))
            {
                first = sound.Animation;
            }
        }

        return first;
    }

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
            Sounds = ReadSounds(data, position),
            Effects = ReadEffects(data, position),
        };
    }

    /// <summary>
    /// Finds the effect list: a count, then per entry the effect's name, the event it plays on (u32),
    /// 8 bytes, the tag point it sits at (may be empty), u32 1, its scale (float), the animation slot it
    /// goes with (u32, 0x7FFFFFFF for any) and one more u32. Empty when the list is not found.
    /// </summary>
    private static IReadOnlyList<UnitEffect> ReadEffects(ReadOnlySpan<byte> data, int headerEnd)
    {
        for (int start = headerEnd; start + 8 < data.Length; start++)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(data[start..]);
            if (count < 1 || count > 200)
            {
                continue;
            }

            var effects = new List<UnitEffect>(count);
            int position = start + 4;
            for (int i = 0; i < count; i++)
            {
                if (!TryReadText(data, position, out string? name, out int afterName) || name!.Length == 0
                    || afterName + 12 > data.Length)
                {
                    break;
                }

                int kind = BinaryPrimitives.ReadInt32LittleEndian(data[afterName..]);
                if (!TryReadText(data, afterName + 12, out string? tag, out int afterTag) || afterTag + 16 > data.Length)
                {
                    break;
                }

                float scale = BinaryPrimitives.ReadSingleLittleEndian(data[(afterTag + 4)..]);
                int slot = BinaryPrimitives.ReadInt32LittleEndian(data[(afterTag + 8)..]);
                if (!float.IsFinite(scale) || scale <= 0f || scale > 1000f || kind < 0 || kind > 1000)
                {
                    break;
                }

                effects.Add(new UnitEffect(name, kind, tag!, scale, slot is >= 0 and < AnimationSlotCount ? slot : -1));
                position = afterTag + 16;
            }

            if (effects.Count == count)
            {
                return effects;
            }
        }

        return Array.Empty<UnitEffect>();
    }

    /// <summary>A length-prefixed text ending in two zero bytes (length 2 is the empty text).</summary>
    private static bool TryReadText(ReadOnlySpan<byte> data, int position, out string? text, out int end)
    {
        text = null;
        end = position;
        if (position + 4 > data.Length)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
        if (length < 2 || length > 120 || position + 4 + length > data.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> bytes = data.Slice(position + 4, length);
        if (bytes[^1] != 0 || bytes[^2] != 0 || (length > 2 && !IsPrintable(bytes[..^2])))
        {
            return false;
        }

        text = Encoding.Latin1.GetString(bytes[..^2]);
        end = position + 4 + length;
        return true;
    }

    /// <summary>Finds the sound list: the first place after the header where a count is followed by that many well-formed entries.</summary>
    private static IReadOnlyList<UnitSound> ReadSounds(ReadOnlySpan<byte> data, int headerEnd)
    {
        for (int start = headerEnd; start + 8 < data.Length; start++)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(data[start..]);
            if (count < 1 || count > 200)
            {
                continue;
            }

            var sounds = new List<UnitSound>(count);
            int position = start + 4;
            for (int i = 0; i < count; i++)
            {
                if (position + 4 > data.Length)
                {
                    break;
                }

                int length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
                if (length < 3 || length > 100 || position + 4 + length + 12 > data.Length)
                {
                    break;
                }

                ReadOnlySpan<byte> text = data.Slice(position + 4, length);
                if (text[^1] != 0 || text[^2] != 0 || !IsPrintable(text[..^2]))
                {
                    break;
                }

                int kind = BinaryPrimitives.ReadInt32LittleEndian(data[(position + 4 + length)..]);
                if (i < count - 1 && BinaryPrimitives.ReadInt32LittleEndian(data[(position + 12 + length)..]) != 1)
                {
                    break;
                }

                int animation = BinaryPrimitives.ReadInt32LittleEndian(data[(position + 8 + length)..]);
                sounds.Add(new UnitSound(Encoding.Latin1.GetString(text[..^2]), kind, animation));
                position += 4 + length + 12;
            }

            if (sounds.Count == count)
            {
                return sounds;
            }
        }

        return Array.Empty<UnitSound>();
    }

    private static bool IsPrintable(ReadOnlySpan<byte> text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (byte c in text)
        {
            if (c < 32 || c > 126)
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<AnimationRange> ReadAnimations(ReadOnlySpan<byte> data, int headerEnd)
    {
        int start = FindAnimationTable(data, headerEnd);
        if (start < 0)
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

    /// <summary>
    /// Finds where the 35 animation records begin. Every record but the first (the attack) carries the
    /// blend time 300 at +4, so the table is the last place where 34 such values follow each other 24 bytes
    /// apart. What follows the table is not always the same length (one 36 byte block per attached part, and
    /// more), so it cannot be counted from the end. Returns -1 when there is no table.
    /// </summary>
    private static int FindAnimationTable(ReadOnlySpan<byte> data, int headerEnd)
    {
        const int BlendMilliseconds = 300;
        int chain = (AnimationSlotCount - 2) * AnimationRecordSize;
        for (int last = data.Length - 4; last - chain >= headerEnd; last--)
        {
            bool all = true;
            for (int at = last; at >= last - chain; at -= AnimationRecordSize)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(data[at..]) != BlendMilliseconds)
                {
                    all = false;
                    break;
                }
            }

            if (all)
            {
                int start = last - chain - 4 - AnimationRecordSize;
                return start >= headerEnd ? start : -1;
            }
        }

        // Older files: the fixed trailer of 39 bytes.
        int fixedStart = data.Length - TrailerSize - (AnimationSlotCount * AnimationRecordSize);
        return fixedStart >= headerEnd ? fixedStart : -1;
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

/// <summary>A sound named in a unit definition.</summary>
/// <param name="Name">The sound's name in <c>sounds/</c> (an .sdf), any case.</param>
/// <param name="Kind">When it plays: 0 with an animation, 1 when firing, 2 order voice, 7 death, 16 selection, 122 when made, 14 while moving.</param>
/// <param name="Animation">The frame (counted over the whole model) a kind 0 sound plays on; other kinds play on their event and leave it unused.</param>
public readonly record struct UnitSound(string Name, int Kind, int Animation);

/// <summary>
/// An effect named in a unit definition. <paramref name="Event"/> says when it plays; the values seen
/// across the install's 770 unit files (meanings read from which effects use them): 0 with an
/// animation (<paramref name="AnimationSlot"/>: footprints while walking, a blood pool while dying), 1
/// firing, 3 being converted, 4 dying or landing on ground, 5 dying or landing in water, 6 always, 7
/// dying, 8 being healed, 9 being hit, 14 moving on land, 15 moving on water, 17 siege building, 18 a
/// tree being chopped, 19 a tree falling, 29 the ground under a building, 50 burning, 54 working
/// (training or researching), 82 to 85 burning as a building loses its health, 90 veteran, 97
/// garrisoned, 98 to 108 the further guns of a ship firing, 122 standing finished; the rest go with
/// civilization powers.
/// </summary>
/// <param name="Name">The effect in <c>effects/</c>, without extension, any case.</param>
/// <param name="Event">When it plays.</param>
/// <param name="TagPoint">The model's tag point it sits at, such as "weapon_mount_01"; empty for the unit's own place.</param>
/// <param name="Scale">How big it is drawn.</param>
/// <param name="AnimationSlot">For event 0, the animation it goes with; -1 for any.</param>
public readonly record struct UnitEffect(string Name, int Event, string TagPoint, float Scale, int AnimationSlot);
