using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenEDMW.Assets.Models;

namespace OpenEDMW.Assets.Scenarios;

/// <summary>
/// The terrain of a scenario: a square grid of points of which a diamond-shaped part is used.
/// <para>
/// A map of <see cref="Width"/> by <see cref="Height"/> tiles is stored turned by 45 degrees
/// inside a grid of (Width + Height + 1) points per side. Points outside the map are absent.
/// Each point has a height, a normal and a terrain type (an index into <c>db/dbterrain.dat</c>).
/// </para>
/// </summary>
public sealed class ScenarioTerrain
{
    /// <summary>The only terrain block version seen so far.</summary>
    public const int SupportedVersion = 17;

    private const int HeaderSize = 12;
    private const int HeightRecordSize = 45;
    private const int PointRecordSize = 24;

    private readonly bool[] _present;
    private readonly float[] _heights;
    private readonly ushort[] _normals;
    private readonly byte[] _terrainIds;

    private ScenarioTerrain(int width, int height, int version, bool[] present, float[] heights, ushort[] normals, byte[] terrainIds, string environmentName)
    {
        Width = width;
        Height = height;
        Version = version;
        GridSize = width + height + 1;
        _present = present;
        _heights = heights;
        _normals = normals;
        _terrainIds = terrainIds;
        EnvironmentName = environmentName;
    }

    /// <summary>Map width in tiles.</summary>
    public int Width { get; }

    /// <summary>Map height in tiles.</summary>
    public int Height { get; }

    /// <summary>Terrain block version.</summary>
    public int Version { get; }

    /// <summary>Number of grid points along each side of the stored square.</summary>
    public int GridSize { get; }

    /// <summary>Name of the lighting environment the map uses, or an empty string.</summary>
    public string EnvironmentName { get; }

    /// <summary>Number of grid points that belong to the map.</summary>
    public int PointCount { get; private init; }

    /// <summary>True when the grid point belongs to the map.</summary>
    public bool HasPoint(int column, int row) =>
        (uint)column < (uint)GridSize && (uint)row < (uint)GridSize && _present[row * GridSize + column];

    /// <summary>Ground height at a grid point (0 for absent points). Water level is 0.</summary>
    public float GetHeight(int column, int row) => _heights[row * GridSize + column];

    /// <summary>Changes the ground height at a grid point (an airport levelling its strip).</summary>
    public void SetHeight(int column, int row, float height)
    {
        if ((uint)column < (uint)GridSize && (uint)row < (uint)GridSize)
        {
            _heights[row * GridSize + column] = height;
        }
    }

    /// <summary>Terrain type at a grid point: an index into <c>db/dbterrain.dat</c>.</summary>
    public byte GetTerrainId(int column, int row) => _terrainIds[row * GridSize + column];

    /// <summary>Stored surface normal at a grid point (Z is up).</summary>
    public Vector3 GetNormal(int column, int row) => CemNormalTable.Decode(_normals[row * GridSize + column]);

    /// <summary>The distinct terrain types used by the map, in ascending order.</summary>
    public IReadOnlyList<byte> GetUsedTerrainIds()
    {
        var used = new SortedSet<byte>();
        for (int index = 0; index < _present.Length; index++)
        {
            if (_present[index])
            {
                used.Add(_terrainIds[index]);
            }
        }

        return used.ToArray();
    }

    /// <summary>
    /// Builds a square terrain from plain arrays, for maps that are generated and not read from a
    /// scenario. Every grid point belongs to the map.
    /// </summary>
    /// <param name="tiles">Map side in tiles; the arrays hold (tiles + 1) squared values, row by row.</param>
    /// <param name="heights">Ground height at each grid point.</param>
    /// <param name="terrainIds">Terrain type at each grid point.</param>
    /// <param name="environmentName">Lighting environment name, or an empty string.</param>
    /// <exception cref="ArgumentException">An array has the wrong length.</exception>
    public static ScenarioTerrain Create(int tiles, float[] heights, byte[] terrainIds, string environmentName)
    {
        int gridSize = tiles + 1;
        int count = gridSize * gridSize;
        if (tiles < 1 || heights.Length != count || terrainIds.Length != count)
        {
            throw new ArgumentException("The arrays must hold (tiles + 1) squared values.");
        }

        var present = new bool[count];
        Array.Fill(present, true);
        var normals = new ushort[count];
        Array.Fill(normals, CemNormalTable.None);
        int width = tiles / 2;
        return new ScenarioTerrain(width, tiles - width, SupportedVersion, present, (float[])heights.Clone(), normals, (byte[])terrainIds.Clone(), environmentName)
        {
            PointCount = count,
        };
    }

    /// <summary>Decodes an unpacked terrain block.</summary>
    /// <exception cref="InvalidDataException">The block is damaged or has an unknown version.</exception>
    public static ScenarioTerrain Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException("Terrain block is too short.");
        }

        int width = BinaryPrimitives.ReadInt32LittleEndian(data);
        int height = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        int version = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
        {
            throw new InvalidDataException($"Terrain block has an invalid size of {width} x {height}.");
        }

        if (version != SupportedVersion)
        {
            throw new InvalidDataException($"Terrain block version {version} is not supported (expected {SupportedVersion}).");
        }

        int gridSize = width + height + 1;
        int cellCount = checked(gridSize * gridSize);
        int position = HeaderSize;

        // First grid: one flag byte per point, followed by a height record when the flag is set.
        // The second grid repeats every height, so this one is only stepped over.
        for (int index = 0; index < cellCount; index++)
        {
            position += ReadFlag(data, position) ? HeightRecordSize : 1;
        }

        if (position + 8 > data.Length
            || BinaryPrimitives.ReadInt32LittleEndian(data[position..]) != width
            || BinaryPrimitives.ReadInt32LittleEndian(data[(position + 4)..]) != height)
        {
            throw new InvalidDataException("Terrain block is damaged: the second grid was not found.");
        }

        position += 8;
        var present = new bool[cellCount];
        var heights = new float[cellCount];
        var normals = new ushort[cellCount];
        var terrainIds = new byte[cellCount];
        int pointCount = 0;

        for (int index = 0; index < cellCount; index++)
        {
            if (!ReadFlag(data, position))
            {
                normals[index] = CemNormalTable.None;
                position++;
                continue;
            }

            if (position + PointRecordSize > data.Length)
            {
                throw new InvalidDataException("Terrain block ended early.");
            }

            ReadOnlySpan<byte> record = data.Slice(position, PointRecordSize);
            present[index] = true;
            heights[index] = BinaryPrimitives.ReadSingleLittleEndian(record[1..]);
            normals[index] = BinaryPrimitives.ReadUInt16LittleEndian(record[9..]);
            terrainIds[index] = record[13];
            pointCount++;
            position += PointRecordSize;
        }

        return new ScenarioTerrain(width, height, version, present, heights, normals, terrainIds, ReadEnvironmentName(data[position..]))
        {
            PointCount = pointCount,
        };
    }

    private static bool ReadFlag(ReadOnlySpan<byte> data, int position)
    {
        if (position >= data.Length)
        {
            throw new InvalidDataException("Terrain block ended early.");
        }

        return data[position] != 0;
    }

    private static string ReadEnvironmentName(ReadOnlySpan<byte> tail)
    {
        // 24 bytes of values that are not understood yet, then a length-prefixed name.
        const int NameOffset = 24;
        if (tail.Length < NameOffset + 4)
        {
            return string.Empty;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(tail[NameOffset..]);
        if (length <= 0 || length > tail.Length - NameOffset - 4)
        {
            return string.Empty;
        }

        ReadOnlySpan<byte> name = tail.Slice(NameOffset + 4, length);
        int end = name.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? name[..end] : name);
    }
}
