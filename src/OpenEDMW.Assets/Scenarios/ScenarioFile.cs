using System.Buffers.Binary;
using OpenEDMW.Assets.Archives;

namespace OpenEDMW.Assets.Scenarios;

/// <summary>One data block of a scenario file, already unpacked.</summary>
/// <param name="Type">Block type. 4 is the terrain; the other types are not decoded yet.</param>
/// <param name="Data">The unpacked block contents.</param>
public sealed record ScenarioChunk(int Type, byte[] Data);

/// <summary>
/// A scenario (<c>.scn</c>) file: a text header followed by typed blocks.
/// <para>
/// Each block starts with four little-endian integers (2, 22, type, stored size) and
/// its payload. Large payloads are <c>PK01</c> packed like archive entries.
/// </para>
/// </summary>
public sealed class ScenarioFile
{
    /// <summary>Block type that holds the terrain grid.</summary>
    public const int TerrainChunkType = 4;

    private const int ChunkHeaderSize = 16;
    private const uint ChunkMarkerA = 2;
    private const uint ChunkMarkerB = 22;

    private ScenarioFile(IReadOnlyList<ScenarioChunk> chunks)
    {
        Chunks = chunks;
    }

    /// <summary>All blocks in file order.</summary>
    public IReadOnlyList<ScenarioChunk> Chunks { get; }

    /// <summary>Reads a scenario from memory.</summary>
    /// <exception cref="InvalidDataException">No block could be found or a block is damaged.</exception>
    public static ScenarioFile Read(ReadOnlySpan<byte> data)
    {
        int position = FindFirstChunk(data);
        if (position < 0)
        {
            throw new InvalidDataException("Not a scenario file: no data blocks found.");
        }

        var chunks = new List<ScenarioChunk>();
        while (IsChunkHeader(data, position, out int type, out int storedSize))
        {
            ReadOnlySpan<byte> payload = data.Slice(position + ChunkHeaderSize, storedSize);
            chunks.Add(new ScenarioChunk(type, Unpack(payload)));
            position += ChunkHeaderSize + storedSize;
        }

        return new ScenarioFile(chunks);
    }

    /// <summary>Returns the first block of a type, or null.</summary>
    public ScenarioChunk? FindChunk(int type)
    {
        foreach (ScenarioChunk chunk in Chunks)
        {
            if (chunk.Type == type)
            {
                return chunk;
            }
        }

        return null;
    }

    /// <summary>Decodes the terrain block.</summary>
    /// <exception cref="InvalidDataException">The scenario has no terrain block or it is damaged.</exception>
    public ScenarioTerrain ReadTerrain()
    {
        ScenarioChunk chunk = FindChunk(TerrainChunkType)
            ?? throw new InvalidDataException("The scenario has no terrain block.");
        return ScenarioTerrain.Read(chunk.Data);
    }

    /// <summary>Finds the scenery objects placed on the map; empty when the scenario has no player block.</summary>
    public IReadOnlyList<ScenarioObject> ReadObjects(int gridSize, int maxTypeId = ushort.MaxValue)
    {
        ScenarioChunk? chunk = FindChunk(ScenarioObjects.PlayersChunkType);
        return chunk is null ? Array.Empty<ScenarioObject>() : ScenarioObjects.Read(chunk.Data, gridSize, maxTypeId);
    }

    private static int FindFirstChunk(ReadOnlySpan<byte> data)
    {
        // The header before the first block is free-form text of varying length, so the
        // start is found by looking for a block header that is followed by another one.
        for (int position = 0; position + ChunkHeaderSize <= data.Length; position++)
        {
            if (data[position] != ChunkMarkerA || !IsChunkHeader(data, position, out _, out int storedSize))
            {
                continue;
            }

            int next = position + ChunkHeaderSize + storedSize;
            if (next == data.Length || IsChunkHeader(data, next, out _, out _))
            {
                return position;
            }
        }

        return -1;
    }

    private static bool IsChunkHeader(ReadOnlySpan<byte> data, int position, out int type, out int storedSize)
    {
        type = 0;
        storedSize = 0;
        if (position < 0 || position + ChunkHeaderSize > data.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> header = data.Slice(position, ChunkHeaderSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != ChunkMarkerA
            || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != ChunkMarkerB)
        {
            return false;
        }

        type = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        storedSize = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        return type is >= 0 and < 256
            && storedSize >= 0
            && storedSize <= data.Length - position - ChunkHeaderSize;
    }

    private static byte[] Unpack(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 12 || !payload[..4].SequenceEqual("PK01"u8))
        {
            return payload.ToArray();
        }

        uint unpackedSize = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        if (unpackedSize > int.MaxValue)
        {
            throw new InvalidDataException("Scenario block is too large.");
        }

        var output = new byte[unpackedSize];
        int written = PkwareExplode.Decompress(payload[12..], output);
        if (written != output.Length)
        {
            throw new InvalidDataException("Scenario block ended early.");
        }

        return output;
    }
}
