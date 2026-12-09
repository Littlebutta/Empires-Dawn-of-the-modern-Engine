using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Scenarios;

/// <summary>A player (or the neutral "World") found in a scenario.</summary>
/// <param name="Name">Player name as shown in the scenario.</param>
/// <param name="Red">Player colour, red part from 0 to 1.</param>
/// <param name="Green">Player colour, green part from 0 to 1.</param>
/// <param name="Blue">Player colour, blue part from 0 to 1.</param>
/// <param name="DeclaredObjectCount">Number of objects the scenario says the player owns.</param>
public sealed record ScenarioPlayer(string Name, float Red, float Green, float Blue, int DeclaredObjectCount);

/// <summary>An object placed on a scenario map.</summary>
/// <param name="TypeId">Object type: an index into <c>db/dbobjects.dat</c>.</param>
/// <param name="InstanceId">Unique id of this object within the scenario.</param>
/// <param name="X">Position along grid columns, in grid points.</param>
/// <param name="Y">Position along grid rows, in grid points.</param>
/// <param name="Z">Height above water level.</param>
/// <param name="Angle">Facing in radians around the vertical axis.</param>
/// <param name="IsUnit">True for units and buildings (records with live state), false for plain scenery.</param>
/// <param name="PlayerIndex">Index into <see cref="ScenarioObjectSet.Players"/>, or -1 when unknown.</param>
public readonly record struct ScenarioObject(int TypeId, int InstanceId, float X, float Y, float Z, float Angle, bool IsUnit, int PlayerIndex);

/// <summary>Players and placed objects of a scenario.</summary>
/// <param name="Players">Players in file order; the first is normally "World".</param>
/// <param name="Objects">All objects found, in file order.</param>
public sealed record ScenarioObjectSet(IReadOnlyList<ScenarioPlayer> Players, IReadOnlyList<ScenarioObject> Objects)
{
    /// <summary>An empty set.</summary>
    public static ScenarioObjectSet Empty { get; } = new(Array.Empty<ScenarioPlayer>(), Array.Empty<ScenarioObject>());
}

/// <summary>
/// Finds players and placed objects in the player block (type 5) of a scenario.
/// <para>
/// The block is a full dump of each player's state and is not decoded as a whole. Two
/// structures are recognised inside it. A player's object list starts with the player colour
/// (three floats), a length-prefixed name and the object count. An object record starts with
/// its type, a byte 1, a kind byte (0 scenery, 1 unit or building), tile column, tile row and
/// instance id, with the exact position and facing 80 or 96 bytes after the type.
/// </para>
/// </summary>
public static class ScenarioObjects
{
    /// <summary>Block type that holds the players and their objects.</summary>
    public const int PlayersChunkType = 5;

    private const int HeaderSize = 18;
    private const int NearPositionOffset = 80;
    private const int FarPositionOffset = 96;
    private const int MaxPlayerNameLength = 64;
    private const int MaxDeclaredObjects = 1_000_000;

    /// <summary>
    /// Scans a player block. <paramref name="gridSize"/> is the terrain grid size and
    /// <paramref name="maxTypeId"/> the highest valid object type; records outside either are rejected.
    /// </summary>
    public static ScenarioObjectSet Read(ReadOnlySpan<byte> data, int gridSize, int maxTypeId = ushort.MaxValue)
    {
        // Players first, in their own pass, so that a misread object can never hide a player.
        var players = new List<ScenarioPlayer>();
        var playerStarts = new List<int>();
        for (int position = 13; position < data.Length - 8; position++)
        {
            if (TryReadPlayer(data, position, out ScenarioPlayer? player, out int playerEnd))
            {
                players.Add(player!);
                playerStarts.Add(position);
                position = playerEnd - 1;
            }
        }

        var objects = new List<ScenarioObject>();
        var seen = new HashSet<int>();
        int limit = data.Length - (FarPositionOffset + 16);
        int owner = -1;
        for (int position = 0; position <= limit; position++)
        {
            while (owner + 1 < playerStarts.Count && playerStarts[owner + 1] <= position)
            {
                owner++;
            }

            if (data[position + 4] == 1
                && data[position + 5] <= 1
                && TryReadObject(data, position, gridSize, maxTypeId, owner, out ScenarioObject item, out int objectEnd))
            {
                if (seen.Add(item.InstanceId))
                {
                    objects.Add(item);
                }

                position = objectEnd - 1;
            }
        }

        return new ScenarioObjectSet(players, objects);
    }

    private static bool TryReadObject(
        ReadOnlySpan<byte> data, int position, int gridSize, int maxTypeId, int playerIndex, out ScenarioObject item, out int end)
    {
        item = default;
        end = position;
        ReadOnlySpan<byte> header = data.Slice(position, HeaderSize);
        int typeId = BinaryPrimitives.ReadInt32LittleEndian(header);
        int column = BinaryPrimitives.ReadInt32LittleEndian(header[6..]);
        int row = BinaryPrimitives.ReadInt32LittleEndian(header[10..]);
        if (typeId <= 0 || typeId > maxTypeId || (uint)column >= (uint)gridSize || (uint)row >= (uint)gridSize)
        {
            return false;
        }

        Span<int> offsets = stackalloc int[2] { NearPositionOffset, FarPositionOffset };
        foreach (int offset in offsets)
        {
            ReadOnlySpan<byte> place = data.Slice(position + offset, 16);
            float x = BinaryPrimitives.ReadSingleLittleEndian(place);
            float y = BinaryPrimitives.ReadSingleLittleEndian(place[4..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(place[8..]);
            float angle = BinaryPrimitives.ReadSingleLittleEndian(place[12..]);

            // The stored tile is the one the position falls in, give or take rounding at tile edges.
            if (MathF.Abs(x - column - 0.5f) <= 1f
                && MathF.Abs(y - row - 0.5f) <= 1f
                && MathF.Abs(z) < 64f
                && MathF.Abs(angle) < 7f)
            {
                int instanceId = BinaryPrimitives.ReadInt32LittleEndian(header[14..]);
                item = new ScenarioObject(typeId, instanceId, x, y, z, angle, header[5] == 1, playerIndex);
                end = position + offset + 16;
                return true;
            }
        }

        return false;
    }

    private static bool TryReadPlayer(ReadOnlySpan<byte> data, int position, out ScenarioPlayer? player, out int end)
    {
        player = null;
        end = position;
        byte marker = data[position - 13];
        if (marker != 0xFF && marker != 0xFE)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
        if (length < 3 || length > MaxPlayerNameLength || position + 4 + length + 4 > data.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> name = data.Slice(position + 4, length);
        if (name[^1] != 0 || name[^2] != 0)
        {
            return false;
        }

        name = name[..^2];
        foreach (byte value in name)
        {
            if (value < 0x20 || value == 0x7F)
            {
                return false;
            }
        }

        float red = BinaryPrimitives.ReadSingleLittleEndian(data[(position - 12)..]);
        float green = BinaryPrimitives.ReadSingleLittleEndian(data[(position - 8)..]);
        float blue = BinaryPrimitives.ReadSingleLittleEndian(data[(position - 4)..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[(position + 4 + length)..]);
        if (!IsColorPart(red) || !IsColorPart(green) || !IsColorPart(blue) || count < 0 || count > MaxDeclaredObjects)
        {
            return false;
        }

        player = new ScenarioPlayer(Encoding.Latin1.GetString(name), red, green, blue, count);
        end = position + 4 + length + 4;
        return true;
    }

    private static bool IsColorPart(float value) => value >= 0f && value <= 1f;
}
