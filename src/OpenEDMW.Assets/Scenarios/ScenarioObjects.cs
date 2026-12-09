using System.Buffers.Binary;

namespace OpenEDMW.Assets.Scenarios;

/// <summary>An object placed on a scenario map.</summary>
/// <param name="TypeId">Object type: an index into <c>db/dbobjects.dat</c>.</param>
/// <param name="InstanceId">Unique id of this object within the scenario.</param>
/// <param name="X">Position along grid columns, in grid points.</param>
/// <param name="Y">Position along grid rows, in grid points.</param>
/// <param name="Z">Height above water level.</param>
/// <param name="Angle">Facing in radians around the vertical axis.</param>
public readonly record struct ScenarioObject(int TypeId, int InstanceId, float X, float Y, float Z, float Angle);

/// <summary>
/// Finds placed objects in the player block (type 5) of a scenario.
/// <para>
/// The block is a full dump of each player's state and is not decoded as a whole. Scenery
/// records are recognised by their fixed ending (position, angle, 0, -6) and a header
/// 80 to 100 bytes earlier (type, 1, tile column, tile row, instance id). This finds
/// trees, rocks and other scenery; units and buildings use a longer record and are not found yet.
/// </para>
/// </summary>
public static class ScenarioObjects
{
    /// <summary>Block type that holds the players and their objects.</summary>
    public const int PlayersChunkType = 5;

    private const int HeaderSize = 18;
    private const int MinHeaderDistance = 72;
    private const int MaxHeaderDistance = 132;
    private const int EndMarker = -6;

    /// <summary>Scans a player block. <paramref name="gridSize"/> is the terrain grid size; positions outside it are rejected.</summary>
    public static IReadOnlyList<ScenarioObject> Read(ReadOnlySpan<byte> data, int gridSize, int maxTypeId = ushort.MaxValue)
    {
        var objects = new List<ScenarioObject>();
        var seen = new HashSet<int>();

        for (int marker = MaxHeaderDistance + 20; marker + 4 <= data.Length; marker++)
        {
            if (data[marker] != 0xFA
                || BinaryPrimitives.ReadInt32LittleEndian(data[marker..]) != EndMarker
                || BinaryPrimitives.ReadInt32LittleEndian(data[(marker - 4)..]) != 0)
            {
                continue;
            }

            int positionOffset = marker - 20;
            float x = BinaryPrimitives.ReadSingleLittleEndian(data[positionOffset..]);
            float y = BinaryPrimitives.ReadSingleLittleEndian(data[(positionOffset + 4)..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(data[(positionOffset + 8)..]);
            float angle = BinaryPrimitives.ReadSingleLittleEndian(data[(positionOffset + 12)..]);
            if (!(x >= 0f && x < gridSize && y >= 0f && y < gridSize && MathF.Abs(z) < 64f && MathF.Abs(angle) < 7f))
            {
                continue;
            }

            int column = (int)MathF.Floor(x);
            int row = (int)MathF.Floor(y);
            for (int distance = MinHeaderDistance; distance <= MaxHeaderDistance; distance++)
            {
                ReadOnlySpan<byte> header = data.Slice(positionOffset - distance, HeaderSize);
                if (BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) != 1)
                {
                    continue;
                }

                int typeId = BinaryPrimitives.ReadInt32LittleEndian(header);
                int tileColumn = BinaryPrimitives.ReadInt32LittleEndian(header[6..]);
                int tileRow = BinaryPrimitives.ReadInt32LittleEndian(header[10..]);
                if (typeId <= 0 || typeId > maxTypeId || Math.Abs(tileColumn - column) > 1 || Math.Abs(tileRow - row) > 1)
                {
                    continue;
                }

                int instanceId = BinaryPrimitives.ReadInt32LittleEndian(header[14..]);
                if (seen.Add(instanceId))
                {
                    objects.Add(new ScenarioObject(typeId, instanceId, x, y, z, angle));
                }

                break;
            }
        }

        return objects;
    }
}
