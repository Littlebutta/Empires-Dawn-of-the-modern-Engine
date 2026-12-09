using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenEDMW.Assets.Models;

/// <summary>A range of triangles inside one level of detail.</summary>
/// <param name="Offset">Index of the first triangle.</param>
/// <param name="Count">Number of triangles.</param>
public readonly record struct CemTriangleRange(int Offset, int Count);

/// <summary>A surface of a model: a run of vertices and, per level of detail, a run of triangles.</summary>
public sealed class CemMaterial
{
    internal CemMaterial(string name, int textureIndex, CemTriangleRange[] lodRanges, int vertexOffset, int vertexCount, string secondaryName)
    {
        Name = name;
        TextureIndex = textureIndex;
        LodRanges = lodRanges;
        VertexOffset = vertexOffset;
        VertexCount = vertexCount;
        SecondaryName = secondaryName;
    }

    /// <summary>Material name. Usually the texture name, or "player color" for team-coloured parts.</summary>
    public string Name { get; }

    /// <summary>Texture slot index.</summary>
    public int TextureIndex { get; }

    /// <summary>Triangles belonging to this material, one range per level of detail.</summary>
    public IReadOnlyList<CemTriangleRange> LodRanges { get; }

    /// <summary>First vertex of this material. Triangle indices are relative to it.</summary>
    public int VertexOffset { get; }

    /// <summary>Number of vertices owned by this material.</summary>
    public int VertexCount { get; }

    /// <summary>Second name stored with the material (empty in shipped files).</summary>
    public string SecondaryName { get; }

    /// <summary>True for surfaces the game tints with the owning player's colour.</summary>
    public bool IsPlayerColor => Name.StartsWith("player color", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One animation frame: which shared point and normal each vertex uses, plus attachment points.</summary>
public sealed class CemFrame
{
    internal CemFrame(
        float radius,
        ushort[] faceNormals,
        ushort[] pointIndices,
        ushort[] normalIndices,
        Vector3[] tagPoints,
        Matrix4x4 transform,
        Vector3 boundsMin,
        Vector3 boundsMax)
    {
        Radius = radius;
        FaceNormals = faceNormals;
        PointIndices = pointIndices;
        NormalIndices = normalIndices;
        TagPoints = tagPoints;
        Transform = transform;
        BoundsMin = boundsMin;
        BoundsMax = boundsMax;
    }

    /// <summary>Bounding sphere radius.</summary>
    public float Radius { get; }

    /// <summary>Normal table index for each triangle of the most detailed level.</summary>
    public IReadOnlyList<ushort> FaceNormals { get; }

    /// <summary>For each vertex, the index of its position in <see cref="CemModel.Points"/>.</summary>
    public IReadOnlyList<ushort> PointIndices { get; }

    /// <summary>For each vertex, its index into <see cref="CemNormalTable"/>.</summary>
    public IReadOnlyList<ushort> NormalIndices { get; }

    /// <summary>Position of each tag point (see <see cref="CemModel.TagPointNames"/>) in this frame.</summary>
    public IReadOnlyList<Vector3> TagPoints { get; }

    /// <summary>
    /// Transform that places this part in its parent in this frame. Laid out as stored:
    /// row by row for column vectors, so the translation is (M14, M24, M34).
    /// </summary>
    public Matrix4x4 Transform { get; }

    /// <summary>Lower corner of the bounding box.</summary>
    public Vector3 BoundsMin { get; }

    /// <summary>Upper corner of the bounding box.</summary>
    public Vector3 BoundsMax { get; }
}

/// <summary>
/// A <c>.cem</c> model in the version 5 "SSMF" layout used by Empires: Dawn of the Modern World.
/// Animation is per-vertex: each frame selects a position for every vertex from one shared
/// pool of points. The model's own coordinate system has Z pointing up.
/// </summary>
public sealed class CemModel
{
    /// <summary>Layout version this reader understands.</summary>
    public const int SupportedMajorVersion = 5;

    private const int CommonVertexSize = 68;
    private const int MaxCount = 1 << 22;

    private CemModel(
        string name,
        Vector3 center,
        Vector2[] texCoords,
        ushort[][] lodTriangles,
        CemMaterial[] materials,
        string[] tagPointNames,
        CemFrame[] frames,
        Vector3[] points,
        CemModel[] children)
    {
        Name = name;
        Center = center;
        TexCoords = texCoords;
        LodTriangles = lodTriangles;
        Materials = materials;
        TagPointNames = tagPointNames;
        Frames = frames;
        Points = points;
        Children = children;
    }

    /// <summary>Node name stored in the file.</summary>
    public string Name { get; }

    /// <summary>Centre of the model.</summary>
    public Vector3 Center { get; }

    /// <summary>Texture coordinate of each vertex.</summary>
    public IReadOnlyList<Vector2> TexCoords { get; }

    /// <summary>
    /// Triangle index lists, most detailed first. Each triangle is three indices that are
    /// relative to the <see cref="CemMaterial.VertexOffset"/> of the material that owns it.
    /// </summary>
    public IReadOnlyList<ushort[]> LodTriangles { get; }

    /// <summary>Surfaces of the model.</summary>
    public IReadOnlyList<CemMaterial> Materials { get; }

    /// <summary>Names of the attachment points (weapon mounts, impact points and so on).</summary>
    public IReadOnlyList<string> TagPointNames { get; }

    /// <summary>Animation frames. Static models have exactly one.</summary>
    public IReadOnlyList<CemFrame> Frames { get; }

    /// <summary>Pool of positions shared by every frame.</summary>
    public IReadOnlyList<Vector3> Points { get; }

    /// <summary>Sub-models stored after this one (turrets, rotors, wheels and similar parts).</summary>
    public IReadOnlyList<CemModel> Children { get; }

    /// <summary>Number of vertices.</summary>
    public int VertexCount => TexCoords.Count;

    /// <summary>Position of a vertex in a frame.</summary>
    public Vector3 GetPosition(int frame, int vertex) => Points[Frames[frame].PointIndices[vertex]];

    /// <summary>Unit normal of a vertex in a frame.</summary>
    public Vector3 GetNormal(int frame, int vertex) => CemNormalTable.Decode(Frames[frame].NormalIndices[vertex]);

    /// <summary>Parses a model file, including any sub-models that follow the first one.</summary>
    /// <exception cref="InvalidDataException">The data is not a version 5 model or is damaged.</exception>
    public static CemModel Read(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        try
        {
            return ReadModel(ref reader, depth: 0);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidDataException("Model data ends unexpectedly.", ex);
        }
    }

    private static CemModel ReadModel(ref Reader reader, int depth)
    {
        if (depth > 8)
        {
            throw new InvalidDataException("Model nesting is too deep.");
        }

        if (!reader.Bytes(4).SequenceEqual("SSMF"u8))
        {
            throw new InvalidDataException("Missing 'SSMF' model signature.");
        }

        int major = reader.UInt16();
        int minor = reader.UInt16();
        if (major != SupportedMajorVersion)
        {
            throw new InvalidDataException($"Unsupported model version {major}.{minor}.");
        }

        int triangleCount = reader.Count(MaxCount);
        int vertexCount = reader.Count(ushort.MaxValue + 1);
        int tagCount = reader.Count(4096);
        int materialCount = reader.Count(4096);
        int frameCount = reader.Count(MaxCount);
        int childCount = reader.Count(256);
        int lodCount = reader.Count(64);
        int pointCount = reader.Count(MaxCount);
        string name = reader.String();
        Vector3 center = reader.Vector3();

        int commonCount = reader.Count(ushort.MaxValue + 1);
        if (commonCount != vertexCount)
        {
            throw new InvalidDataException("Model vertex tables disagree in size.");
        }

        var texCoords = new Vector2[commonCount];
        for (int i = 0; i < commonCount; i++)
        {
            ReadOnlySpan<byte> vertex = reader.Bytes(CommonVertexSize);
            texCoords[i] = new Vector2(
                BinaryPrimitives.ReadSingleLittleEndian(vertex),
                BinaryPrimitives.ReadSingleLittleEndian(vertex[4..]));
        }

        var lodTriangles = new ushort[lodCount][];
        for (int lod = 0; lod < lodCount; lod++)
        {
            lodTriangles[lod] = reader.UInt16Array(checked(reader.Count(MaxCount) * 3));
        }

        var materials = new CemMaterial[materialCount];
        for (int m = 0; m < materialCount; m++)
        {
            string materialName = reader.String();
            int textureIndex = reader.Int32();
            var ranges = new CemTriangleRange[lodCount];
            for (int lod = 0; lod < lodCount; lod++)
            {
                int offset = reader.Count(MaxCount);
                int count = reader.Count(MaxCount);
                if (offset + count > lodTriangles[lod].Length / 3)
                {
                    throw new InvalidDataException($"Material '{materialName}' refers to triangles that do not exist.");
                }

                ranges[lod] = new CemTriangleRange(offset, count);
            }

            int vertexOffset = reader.Count(ushort.MaxValue + 1);
            int materialVertices = reader.Count(ushort.MaxValue + 1);
            if (vertexOffset + materialVertices > vertexCount)
            {
                throw new InvalidDataException($"Material '{materialName}' refers to vertices that do not exist.");
            }

            materials[m] = new CemMaterial(materialName, textureIndex, ranges, vertexOffset, materialVertices, reader.String());
        }

        var tagNames = new string[tagCount];
        for (int t = 0; t < tagCount; t++)
        {
            tagNames[t] = reader.String();
        }

        var frames = new CemFrame[frameCount];
        for (int f = 0; f < frameCount; f++)
        {
            float radius = reader.Single();
            ushort[] faceNormals = reader.UInt16Array(triangleCount);

            ushort[] pairs = reader.UInt16Array(vertexCount * 2);
            var pointIndices = new ushort[vertexCount];
            var normalIndices = new ushort[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                pointIndices[v] = pairs[v * 2];
                normalIndices[v] = pairs[(v * 2) + 1];
                if (pointIndices[v] >= pointCount)
                {
                    throw new InvalidDataException("Model vertex refers to a point that does not exist.");
                }
            }

            var tagPoints = new Vector3[tagCount];
            for (int t = 0; t < tagCount; t++)
            {
                tagPoints[t] = reader.Vector3();
            }

            Matrix4x4 transform = reader.Matrix();
            reader.Bytes(1);
            Vector3 boundsMin = reader.Vector3();
            Vector3 boundsMax = reader.Vector3();

            // Tangent-space index pairs for bump mapping; not needed to draw the model.
            reader.Bytes(vertexCount * 4);

            frames[f] = new CemFrame(radius, faceNormals, pointIndices, normalIndices, tagPoints, transform, boundsMin, boundsMax);
        }

        var points = new Vector3[pointCount];
        for (int p = 0; p < pointCount; p++)
        {
            points[p] = reader.Vector3();
        }

        // Shadow-volume edge list: 12 bytes per edge.
        reader.Bytes(checked(reader.Count(MaxCount) * 12));

        var children = new CemModel[childCount];
        for (int c = 0; c < childCount; c++)
        {
            children[c] = ReadModel(ref reader, depth + 1);
        }

        return new CemModel(name, center, texCoords, lodTriangles, materials, tagNames, frames, points, children);
    }

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _position;

        public Reader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _position = 0;
        }

        public ReadOnlySpan<byte> Bytes(int count)
        {
            ReadOnlySpan<byte> slice = _data.Slice(_position, count);
            _position += count;
            return slice;
        }

        public int UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));

        public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));

        public float Single() => BinaryPrimitives.ReadSingleLittleEndian(Bytes(4));

        public int Count(int max)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
            if (value > (uint)max)
            {
                throw new InvalidDataException($"Model count {value} is out of range.");
            }

            return (int)value;
        }

        public Vector3 Vector3() => new(Single(), Single(), Single());

        public Matrix4x4 Matrix()
        {
            Span<float> m = stackalloc float[16];
            for (int i = 0; i < 16; i++)
            {
                m[i] = Single();
            }

            return new Matrix4x4(
                m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        }

        public ushort[] UInt16Array(int count)
        {
            ReadOnlySpan<byte> bytes = Bytes(checked(count * 2));
            var values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i * 2)..]);
            }

            return values;
        }

        public string String()
        {
            ReadOnlySpan<byte> bytes = Bytes(Count(4096));
            int end = bytes.IndexOf((byte)0);
            return Encoding.Latin1.GetString(end >= 0 ? bytes[..end] : bytes);
        }
    }
}
