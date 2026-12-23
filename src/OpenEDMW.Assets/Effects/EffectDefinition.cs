using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Effects;

/// <summary>
/// One of the game's effects, read from an <c>effects/&lt;name&gt;.edf</c> file: a tree of nodes that
/// each emit, place or draw something.
/// <para>
/// The file starts with "ESTR" and a version number (26). Each node then begins with four texts (its
/// name, a model, a sound, a texture), each a length followed by
/// characters ending in two zero bytes. A block of at least 402 bytes follows; offsets below are
/// counted from the end of the four texts. Read from all 509 effects of the install (2026-12-11):
/// +0/+4/+8 turn, tilt and roll (radians); +12 milliseconds between bursts; +32 copies per burst;
/// +52/+72/+92 start offset x/y/z (game axes, z up) with the move over the node's life at +56/+76/+96
/// and its curve at +68/+88/+108; +152 speed of what an emitter sends out and +160 its spread;
/// +172/+176 size at birth and death, curve +188; +192/+196 opacity at birth and death, curve +208;
/// +212 spin; +244 drag; +252 fall (negative rises); +268 delay and +276 life in milliseconds, +280
/// extra random life; +292..+312 colour at birth and at death (RGB floats); +332 the colour's curve.
/// Then come single fields the game reads one by one (Empires_DMW.exe 0x553d33 for version 26,
/// 0x55467a for 27, 0x554fd7 for 28, which reads one more byte after +364): +379 (+380 in version 28)
/// says whether the node is drawn on the ground (<see cref="EffectNode.GroundMode"/>), and the byte at
/// +384 (+385) marks a node as blood, which the game leaves out while "Show Red Blood" is off
/// (<see cref="EffectNode.Blood"/>).
/// The tail varies in length
/// (records of 18 bytes for some textured nodes) and ends with the number of child nodes, which
/// follow in depth-first order. The meanings are mine, checked against effects whose look is known
/// (the nuke's mushroom cloud, a fountain, rings of ground dust); the game's own names are not in the
/// files.
/// </para>
/// </summary>
public sealed class EffectDefinition
{
    private const uint Magic = 0x52545345; // "ESTR"
    private const int LongestText = 128;
    private const int MaxChildren = 200;

    /// <summary>Where the blood mark of a node lies after its four texts (one byte later from version 28).</summary>
    private const int BloodAt = 384;

    /// <summary>Where the ground mode of a node lies after its four texts (one byte later from version 28).</summary>
    private const int GroundAt = 379;

    /// <summary>Where the facing of a node lies after its four texts (one byte later from version 28).</summary>
    private const int FacingAt = 367;

    private EffectDefinition(IReadOnlyList<EffectPart> parts, EffectNode? root)
    {
        Parts = parts;
        Root = root;
    }

    /// <summary>The parts in file order; the first is the root that the others hang from.</summary>
    public IReadOnlyList<EffectPart> Parts { get; }

    /// <summary>The node tree; null when the file holds no node.</summary>
    public EffectNode? Root { get; }

    /// <summary>Reads an effect. Throws <see cref="InvalidDataException"/> when the data is not one.</summary>
    public static EffectDefinition Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
        {
            throw new InvalidDataException("Not an effect definition: the file does not start with ESTR.");
        }

        int version = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        int bloodAt = version >= 28 ? BloodAt + 1 : BloodAt;
        int groundAt = version >= 28 ? GroundAt + 1 : GroundAt;
        int facingAt = version >= 28 ? FacingAt + 1 : FacingAt;
        var found = new List<(int Start, int BodyStart, string[] Texts)>();
        int offset = 8;
        while (offset < data.Length)
        {
            if (TryReadTexts(data, offset, out string[]? texts, out int end))
            {
                found.Add((offset, end, texts!));
                offset = end;
            }
            else
            {
                offset++;
            }
        }

        var parts = new List<EffectPart>(found.Count);
        var nodes = new List<(EffectNode Node, int Children)>(found.Count);
        for (int i = 0; i < found.Count; i++)
        {
            int bodyEnd = i + 1 < found.Count ? found[i + 1].Start : data.Length;
            ReadOnlySpan<byte> body = data[found[i].BodyStart..bodyEnd];
            string[] texts = found[i].Texts;
            float turn = body.Length >= 4 ? Float(body, 0) : 0f;
            parts.Add(new EffectPart(texts[0], texts[1], texts[3], turn));
            EffectNode node = ReadNode(body, texts);
            node.Blood = body.Length > bloodAt + 4 && body[bloodAt] != 0;
            if (body.Length >= groundAt + 4)
            {
                int ground = BinaryPrimitives.ReadInt32LittleEndian(body[groundAt..]);
                node.GroundMode = ground is >= 0 and <= 4 ? ground : -1;
                int facing = BinaryPrimitives.ReadInt32LittleEndian(body[facingAt..]);
                node.Facing = facing is >= 0 and <= 2 ? facing : -1;
            }
            nodes.Add((node, ChildCount(body)));
        }

        return new EffectDefinition(parts, BuildTree(nodes));
    }

    /// <summary>Links the nodes by their child counts; when the counts do not add up, every node hangs from the first.</summary>
    private static EffectNode? BuildTree(List<(EffectNode Node, int Children)> nodes)
    {
        if (nodes.Count == 0)
        {
            return null;
        }

        int open = 1;
        bool consistent = true;
        foreach ((_, int children) in nodes)
        {
            open += children - 1;
            if (children < 0 || open < 0)
            {
                consistent = false;
                break;
            }
        }

        consistent &= open == 0;
        if (!consistent)
        {
            EffectNode root = nodes[0].Node;
            for (int i = 1; i < nodes.Count; i++)
            {
                root.Children.Add(nodes[i].Node);
            }

            return root;
        }

        var stack = new Stack<(EffectNode Node, int Left)>();
        foreach ((EffectNode node, int children) in nodes)
        {
            if (stack.Count > 0)
            {
                (EffectNode parent, int left) = stack.Pop();
                parent.Children.Add(node);
                if (left > 1)
                {
                    stack.Push((parent, left - 1));
                }
            }

            if (children > 0)
            {
                stack.Push((node, children));
            }
        }

        return nodes[0].Node;
    }

    /// <summary>The number of children, the last whole number of the block (a few blocks end one to three bytes later).</summary>
    private static int ChildCount(ReadOnlySpan<byte> body)
    {
        for (int shift = 0; shift < 4; shift++)
        {
            int at = body.Length - 4 - shift;
            if (at < 300)
            {
                break;
            }

            int value = BinaryPrimitives.ReadInt32LittleEndian(body[at..]);
            if (value is >= 0 and <= MaxChildren)
            {
                return value;
            }
        }

        return 0;
    }

    private static EffectNode ReadNode(ReadOnlySpan<byte> body, string[] texts)
    {
        var node = new EffectNode
        {
            Name = texts[0],
            ModelName = texts[1],
            SoundName = texts[2],
            TextureName = texts[3],
        };

        if (body.Length < 316)
        {
            node.Turn = body.Length >= 4 ? Float(body, 0) : 0f;
            return node;
        }

        node.Turn = Float(body, 0);
        node.Tilt = Float(body, 4);
        node.Roll = Float(body, 8);
        node.PeriodMs = Int(body, 12, 0, 1_000_000);
        node.Count = Int(body, 32, 1, 1000);
        node.Offset = (Float(body, 52), Float(body, 72), Float(body, 92));
        node.Move = (Float(body, 56), Float(body, 76), Float(body, 96));
        node.MoveCurve = Math.Max(Int(body, 68, 0, 9), Math.Max(Int(body, 88, 0, 9), Int(body, 108, 0, 9)));
        node.Cone = Float(body, 112);
        node.Speed = Float(body, 152);
        node.Spread = Float(body, 160);
        node.SizeStart = Float(body, 172);
        node.SizeEnd = Float(body, 176);
        node.SizeCurve = Int(body, 188, 0, 9);
        node.OpacityStart = Float(body, 192);
        node.OpacityEnd = Float(body, 196);
        node.OpacityCurve = Int(body, 208, 0, 9);
        node.Spin = Float(body, 212);
        node.Drag = Float(body, 244);
        node.Fall = Float(body, 252);
        node.DelayMs = Int(body, 268, 0, 1_000_000);
        node.LifeMs = Int(body, 276, 0, 1_000_000);
        node.ExtraLifeMs = Int(body, 280, 0, 1_000_000);
        node.ColorStart = (Float(body, 292), Float(body, 296), Float(body, 300));
        node.ColorEnd = (Float(body, 304), Float(body, 308), Float(body, 312));
        if (body.Length >= 336)
        {
            node.ColorCurve = Int(body, 332, 0, 9);
        }

        return node;
    }

    private static float Float(ReadOnlySpan<byte> body, int at)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(body[at..]);
        return float.IsFinite(value) && MathF.Abs(value) < 1e6f ? value : 0f;
    }

    private static int Int(ReadOnlySpan<byte> body, int at, int min, int max) =>
        Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(body[at..]), min, max);

    private static bool TryReadTexts(ReadOnlySpan<byte> data, int offset, out string[]? texts, out int end)
    {
        texts = null;
        end = offset;
        var found = new string[4];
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

            found[i] = Encoding.Latin1.GetString(data.Slice(end + 4, length - 2));
            end += 4 + length;
        }

        if (found[0].Length == 0 || end + 4 > data.Length)
        {
            return false;
        }

        float turn = BinaryPrimitives.ReadSingleLittleEndian(data[end..]);
        if (float.IsNaN(turn) || MathF.Abs(turn) > 7f)
        {
            return false;
        }

        texts = found;
        return true;
    }
}

/// <summary>One part of an effect: a model with a texture, turned about the upright axis.</summary>
/// <param name="Name">The part's name in the effect editor, such as "Arrows" or "New".</param>
/// <param name="ModelName">The model in <c>models/</c>, without extension; empty for a part that only groups others.</param>
/// <param name="TextureName">The texture in <c>textures/</c>, without extension; may be empty.</param>
/// <param name="Turn">The turn about the upright axis in radians.</param>
public sealed record EffectPart(string Name, string ModelName, string TextureName, float Turn);

/// <summary>
/// A node of an effect. A node with a texture or model draws one picture (or model) per copy; a node
/// without one only places or sends out its children. Each copy lives <see cref="LifeMs"/>, and
/// every <see cref="PeriodMs"/> of that life it starts <see cref="Count"/> copies of each child.
/// Positions and speeds are in the game's tile units with z up, times the scale the unit file gives.
/// </summary>
public sealed class EffectNode
{
    /// <summary>The node's name in the effect editor.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Model in <c>models/</c> the node draws; empty for none.</summary>
    public string ModelName { get; init; } = string.Empty;

    /// <summary>Texture in <c>textures/</c> the node draws; empty for none.</summary>
    public string TextureName { get; init; } = string.Empty;

    /// <summary>Sound in <c>sounds/</c> the node plays when it starts (such as "game-fire 3"); empty for none.</summary>
    public string SoundName { get; init; } = string.Empty;

    /// <summary>
    /// Blood (a pool of blood, a red splash where a soldier is hit, the blood of the Korean fire ox
    /// and of the bio cow's blast): the game starts neither the node nor what it sends out while its
    /// "Show Red Blood" setting is off (Empires_DMW.exe 0x5277e1 and its neighbours check the
    /// effect's +0x23d byte against the setting, live +0x750, on at first). Ten nodes of five
    /// effects carry the mark in the install.
    /// </summary>
    public bool Blood { get; set; }

    /// <summary>True when the node draws something.</summary>
    public bool Draws => TextureName.Length > 0 || ModelName.Length > 0;

    /// <summary>Turn about the upright axis (radians, +0).</summary>
    public float Turn { get; set; }

    /// <summary>Tilt (radians, +4).</summary>
    public float Tilt { get; set; }

    /// <summary>Roll (radians, +8).</summary>
    public float Roll { get; set; }

    /// <summary>Milliseconds between bursts of children (+12).</summary>
    public int PeriodMs { get; set; }

    /// <summary>Copies of each child per burst (+32).</summary>
    public int Count { get; set; } = 1;

    /// <summary>Where a copy starts, from its parent (+52/+72/+92).</summary>
    public (float X, float Y, float Z) Offset { get; set; }

    /// <summary>How far a copy moves over its life (+56/+76/+96).</summary>
    public (float X, float Y, float Z) Move { get; set; }

    /// <summary>How the move is paced (+68/+88/+108; 0 none, 1 even, 2 fast then slow, 3 slow then fast).</summary>
    public int MoveCurve { get; set; }

    /// <summary>Half-angle of the cone an emitter sends its children out in (radians); 0 for its default.</summary>
    public float Cone { get; set; }

    /// <summary>Speed of the children an emitter sends out (+152).</summary>
    public float Speed { get; set; }

    /// <summary>Random part of that speed, in every direction (+160).</summary>
    public float Spread { get; set; }

    /// <summary>Size at birth (+172).</summary>
    public float SizeStart { get; set; } = 0.5f;

    /// <summary>Size at death (+176).</summary>
    public float SizeEnd { get; set; } = 0.5f;

    /// <summary>How the size changes (+188, 0 not at all; see <see cref="EffectNode.CurveShare"/>).</summary>
    public int SizeCurve { get; set; }

    /// <summary>Opacity at birth (+192).</summary>
    public float OpacityStart { get; set; } = 1f;

    /// <summary>Opacity at death (+196).</summary>
    public float OpacityEnd { get; set; }

    /// <summary>How the opacity changes (+208, 0 not at all; 4 goes to the end value and back again).</summary>
    public int OpacityCurve { get; set; }

    /// <summary>Turns per second of the picture (+212).</summary>
    public float Spin { get; set; }

    /// <summary>How fast a moving copy slows (+244).</summary>
    public float Drag { get; set; }

    /// <summary>Pull down per second (+252); negative rises.</summary>
    public float Fall { get; set; }

    /// <summary>Milliseconds before the first copy (+268).</summary>
    public int DelayMs { get; set; }

    /// <summary>Life of a copy in milliseconds (+276).</summary>
    public int LifeMs { get; set; } = 1000;

    /// <summary>Random extra life (+280).</summary>
    public int ExtraLifeMs { get; set; }

    /// <summary>Colour at birth (+292).</summary>
    public (float R, float G, float B) ColorStart { get; set; } = (1f, 1f, 1f);

    /// <summary>Colour at death (+304).</summary>
    public (float R, float G, float B) ColorEnd { get; set; } = (1f, 1f, 1f);

    /// <summary>
    /// How the colour changes (+332, mem +0x180): 0 keeps the colour at birth all its life, as size
    /// and opacity do with curve 0 (Empires_DMW.exe 0x55a5ca reads the start values alone then). An
    /// explosion's glow (curve 0) stays orange as it fades instead of turning white. Files too short
    /// to hold it change the colour evenly, as before.
    /// </summary>
    public int ColorCurve { get; set; } = 1;

    /// <summary>
    /// Whether the picture is laid on the ground (+379, mem +0x210; +380 from version 28): 0 it faces
    /// the camera; 1 it lies on the ground (craters, scorch marks, prints, the ground under trees and
    /// buildings); 2 on the ground or the water over it (blast rings, the glow of an explosion, wakes,
    /// rallying rings); 3 the ground pictures of buildings; 4 on the water (a ship's track, sonar
    /// rings). Empires_DMW.exe 0x559308 cuts the picture out of the ground's own triangles for 1-4,
    /// with heights under the water raised to it for 2 and all at the water for 4. -1 when the file
    /// does not say (too short, or a value out of that range).
    /// </summary>
    public int GroundMode { get; set; } = -1;

    /// <summary>
    /// How a picture that is not on the ground is turned (+367, mem +0x214; +368 from version 28):
    /// 0 by the node's own turn, tilt and roll, 1 along the way it moves, 2 to face the camera (the
    /// muzzle flash of a cannon, an explosion's glow). Empires_DMW.exe 0x55a5ca. -1 when unknown.
    /// </summary>
    public int Facing { get; set; } = -1;

    /// <summary>
    /// How far a change has gone at <paramref name="share"/> of a life, by the file's curve number
    /// (Empires_DMW.exe 0x55927c): 2 fast then slow, 3 slow then fast, 4 there and back (sin of
    /// share x pi), 5 from the end value back to the start (half of 1 + cos of share x pi), the rest
    /// evenly. Never more than 1.
    /// </summary>
    public static float CurveShare(int curve, float share)
    {
        float value = curve switch
        {
            2 => 1f - ((1f - share) * (1f - share)),
            3 => share * share,
            4 => MathF.Cos((MathF.PI / 2f) - (share * MathF.PI)),
            5 => (MathF.Cos(share * MathF.PI) + 1f) * 0.5f,
            _ => share,
        };
        return Math.Min(value, 1f);
    }

    /// <summary>The child nodes.</summary>
    public List<EffectNode> Children { get; } = new();

    /// <summary>All nodes below and including this one.</summary>
    public IEnumerable<EffectNode> Descendants()
    {
        yield return this;
        foreach (EffectNode child in Children)
        {
            foreach (EffectNode node in child.Descendants())
            {
                yield return node;
            }
        }
    }
}
