using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Finer models for the HD look. The game's models are low-poly (a soldier is a few hundred
/// triangles), so in HD every triangle is split into 4 (Smooth) or 9 (Smoother) and the new points
/// are pushed out onto a curved surface that follows the model's own normals (PN triangles, as
/// in Vlachos et al. 2001). Round shapes (heads, horses, barrels, domes, hulls) get round
/// silhouettes; hard edges (a wall corner, a roof ridge, where the model has split normals) stay
/// straight, so buildings keep their shape and no cracks open between pieces. The same split is
/// applied to the next animation keyframe that rides along with each mesh, so animations blend as
/// before. Nothing changes in the simulation, picking or sizes: only what is drawn.
/// </summary>
public static class HdModels
{
    private static readonly Dictionary<ulong, Entry> Entries = new();
    private static readonly ConcurrentQueue<(Entry Entry, int Level, MeshSurface[] Surfaces)> Finished = new();
    private static SemaphoreSlim Workers => HdTextures.Workers;
    private static int _level;
    private static int _tracked;

    /// <summary>Edge counts of the last refined frame, for checks.</summary>
    public static string LastStats { get; private set; } = string.Empty;

    /// <summary>The model detail now drawn: 0 original, 1 smooth, 2 smoother.</summary>
    public static int Level => _level;

    /// <summary>
    /// Keeps a world model mesh so F2 and the Video tab can switch its detail, and returns the
    /// surfaces it should show now: the original ones, or finer ones when HD wants them.
    /// </summary>
    public static MeshSurface[] Track(ArrayMesh mesh, MeshSurface[] original)
    {
        var entry = new Entry(mesh.GetInstanceId(), original);
        lock (Entries)
        {
            Entries[entry.Id] = entry;
            if (++_tracked % 1024 == 0)
            {
                Prune();
            }
        }

        int level = _level;
        if (level == 0)
        {
            return original;
        }

        if (level >= BackgroundFrom)
        {
            // The original shows for a moment while the fine mesh is made on another core.
            Queue(entry, level);
            return original;
        }

        entry.Level = level;
        return Refine(original, level);
    }

    /// <summary>Forgets every mesh (new game data was opened).</summary>
    public static void Clear()
    {
        lock (Entries)
        {
            Entries.Clear();
        }

        while (Finished.TryDequeue(out _))
        {
        }
    }

    /// <summary>Switches every tracked mesh to a detail level; finer meshes are made in the background.</summary>
    public static void Apply(int level)
    {
        level = Math.Clamp(level, 0, HdOptions.MaxModelDetail);
        if (level == _level)
        {
            return;
        }

        _level = level;
        Entry[] entries;
        lock (Entries)
        {
            Prune();
            entries = new Entry[Entries.Count];
            Entries.Values.CopyTo(entries, 0);
        }

        foreach (Entry entry in entries)
        {
            if (level == 0)
            {
                Finished.Enqueue((entry, 0, entry.Original));
                continue;
            }

            Queue(entry, level);
        }
    }

    /// <summary>Makes an entry's mesh at a level on a background core.</summary>
    private static void Queue(Entry entry, int level)
    {
        Task.Run(async () =>
        {
            await Workers.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_level == level)
                {
                    Finished.Enqueue((entry, level, Refine(entry.Original, level)));
                }
            }
            catch (Exception ex)
            {
                GD.PushWarning($"HD model could not be refined: {ex.Message}");
            }
            finally
            {
                Workers.Release();
            }
        });
    }

    /// <summary>Puts finished meshes in place, a few milliseconds' worth a frame; call from the main thread.</summary>
    public static void Poll()
    {
        if (Finished.IsEmpty)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalMilliseconds < 4.0 && Finished.TryDequeue(out (Entry Entry, int Level, MeshSurface[] Surfaces) done))
        {
            if (done.Level != _level || done.Entry.Level == done.Level)
            {
                continue;
            }

            lock (Entries)
            {
                if (!Entries.TryGetValue(done.Entry.Id, out Entry? current) || !ReferenceEquals(current, done.Entry))
                {
                    continue;
                }
            }

            if (GodotObject.InstanceFromId(done.Entry.Id) is not ArrayMesh mesh || mesh.GetSurfaceCount() != done.Surfaces.Length)
            {
                continue;
            }

            var materials = new Material?[done.Surfaces.Length];
            for (int s = 0; s < materials.Length; s++)
            {
                materials[s] = mesh.SurfaceGetMaterial(s);
            }

            mesh.ClearSurfaces();
            foreach (MeshSurface surface in done.Surfaces)
            {
                surface.AddTo(mesh);
            }

            for (int s = 0; s < materials.Length; s++)
            {
                mesh.SurfaceSetMaterial(s, materials[s]);
            }

            done.Entry.Level = done.Level;
            _placed++;
            foreach (MeshSurface surface in done.Surfaces)
            {
                _placedTriangles += surface.Indices.Length / 3;
            }
        }

        if (Finished.IsEmpty && _placed > 0)
        {
            GD.Print($"HD models: {_placed} meshes at detail {_level} put in place ({_placedTriangles:N0} triangles)");
            _placed = 0;
            _placedTriangles = 0;
        }
    }

    private static int _placed;
    private static long _placedTriangles;

    private static void Prune()
    {
        var dead = new List<ulong>();
        foreach (ulong id in Entries.Keys)
        {
            if (!GodotObject.IsInstanceIdValid(id))
            {
                dead.Add(id);
            }
        }

        foreach (ulong id in dead)
        {
            Entries.Remove(id);
        }
    }

    /// <summary>
    /// Splits every triangle of a model frame into level+1 squared pieces on curved PN patches.
    /// All surfaces are done together so that edges shared by two materials bend the same way.
    /// </summary>
    /// <summary>
    /// How many pieces each edge of a triangle is cut into at a detail level; the triangle becomes
    /// that number squared: 4, 9, 16, 64 and 144 triangles for each original one.
    /// </summary>
    public static int StepsOf(int level) => Math.Clamp(level, 1, HdOptions.MaxModelDetail) switch
    {
        1 => 2,
        2 => 3,
        3 => 4,
        4 => 8,
        _ => 12,
    };

    /// <summary>Levels this fine are made in the background, so loading a model never waits for them.</summary>
    private const int BackgroundFrom = 3;

    public static MeshSurface[] Refine(MeshSurface[] surfaces, int level)
    {
        int steps = StepsOf(level);
        var positions = new Vector3[surfaces.Length][];
        var normals = new Vector3[surfaces.Length][];
        for (int s = 0; s < surfaces.Length; s++)
        {
            positions[s] = surfaces[s].Positions;
            normals[s] = surfaces[s].Normals;
        }

        Layout[] layouts = new Layout[surfaces.Length];
        for (int s = 0; s < surfaces.Length; s++)
        {
            layouts[s] = new Layout(surfaces[s].Indices, surfaces[s].Positions.Length, steps);
        }

        (Vector3[][] newPositions, Vector3[][] newNormals) = Curve(positions, normals, surfaces, layouts, steps);
        Vector3[][]? nextPositions = null;
        Vector3[][]? nextNormals = null;
        if (surfaces.Length > 0 && surfaces[0].NextPositions is not null)
        {
            var np = new Vector3[surfaces.Length][];
            var nn = new Vector3[surfaces.Length][];
            for (int s = 0; s < surfaces.Length; s++)
            {
                np[s] = Unpack(surfaces[s].NextPositions!);
                nn[s] = Unpack(surfaces[s].NextNormals!);
            }

            (nextPositions, nextNormals) = Curve(np, nn, surfaces, layouts, steps);
        }

        var result = new MeshSurface[surfaces.Length];
        for (int s = 0; s < surfaces.Length; s++)
        {
            Layout layout = layouts[s];
            var uvs = new Vector2[layout.VertexCount];
            Vector2[] sourceUv = surfaces[s].Uvs;
            layout.Fill(sourceUv, uvs, (a, b, c, wa, wb, wc) => (a * wa) + (b * wb) + (c * wc));
            result[s] = new MeshSurface(
                newPositions[s],
                newNormals[s],
                uvs,
                layout.Indices,
                nextPositions is null ? null : Pack(nextPositions[s]),
                nextNormals is null ? null : Pack(nextNormals![s]));
        }

        return result;
    }

    /// <summary>Where the corners of each triangle and its shared edges' normals send the new points.</summary>
    private static (Vector3[][] Positions, Vector3[][] Normals) Curve(Vector3[][] positions, Vector3[][] normals, MeshSurface[] surfaces, Layout[] layouts, int steps)
    {
        // Decide once per edge, keyed by where its ends are (not by vertex number, which splits at
        // texture seams and between materials): the edge bends only when every triangle on it
        // agrees on the normals at both ends and those normals describe a gentle curve.
        var edges = new Dictionary<(Key, Key), EdgeState>();
        for (int s = 0; s < surfaces.Length; s++)
        {
            int[] indices = surfaces[s].Indices;
            Vector3[] p = positions[s];
            Vector3[] n = normals[s];
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = indices[t + e];
                    int b = indices[t + ((e + 1) % 3)];
                    Note(edges, p[a], n[a], p[b], n[b]);
                }
            }
        }

        int curvedEdges = 0;
        int disagree = 0;
        int sharp = 0;
        foreach (EdgeState state in edges.Values)
        {
            curvedEdges += state.Curved ? 1 : 0;
            disagree += state.Split ? 1 : 0;
            sharp += !state.Curved && !state.Split ? 1 : 0;
        }

        LastStats = $"{edges.Count} edges: {curvedEdges} curved, {disagree} hard (split normals), {sharp} kept straight (corner)";

        var outPositions = new Vector3[surfaces.Length][];
        var outNormals = new Vector3[surfaces.Length][];
        for (int s = 0; s < surfaces.Length; s++)
        {
            Vector3[] p = positions[s];
            Vector3[] n = normals[s];
            Layout layout = layouts[s];
            var newPositions = new Vector3[layout.VertexCount];
            var newNormals = new Vector3[layout.VertexCount];
            Array.Copy(p, newPositions, p.Length);
            Array.Copy(n, newNormals, n.Length);

            // Points along edges.
            foreach (((int A, int B) edge, int first) in layout.EdgeStarts)
            {
                (int a, int b) = edge;
                bool curved = Bends(edges, p[a], n[a], p[b], n[b]);
                for (int k = 1; k < steps; k++)
                {
                    float v = (float)k / steps;
                    float u = 1f - v;
                    newPositions[first + k - 1] = curved
                        ? EdgePoint(p[a], n[a], p[b], n[b], u, v)
                        : (p[a] * u) + (p[b] * v);
                    newNormals[first + k - 1] = ((n[a] * u) + (n[b] * v)).Normalized();
                }
            }

            // Points inside triangles (only with three or more steps).
            int[] source = surfaces[s].Indices;
            for (int t = 0; t < layout.InteriorStarts.Length; t++)
            {
                int first = layout.InteriorStarts[t];
                if (first < 0)
                {
                    continue;
                }

                int i0 = source[t * 3];
                int i1 = source[(t * 3) + 1];
                int i2 = source[(t * 3) + 2];
                var patch = new Patch(
                    p[i0], n[i0], p[i1], n[i1], p[i2], n[i2],
                    Bends(edges, p[i0], n[i0], p[i1], n[i1]),
                    Bends(edges, p[i1], n[i1], p[i2], n[i2]),
                    Bends(edges, p[i2], n[i2], p[i0], n[i0]));
                int next = first;
                for (int i = 1; i < steps; i++)
                {
                    for (int j = 1; i + j < steps; j++)
                    {
                        float w1 = (float)i / steps;
                        float w2 = (float)j / steps;
                        float w0 = 1f - w1 - w2;
                        newPositions[next] = patch.At(w0, w1, w2);
                        newNormals[next] = ((n[i0] * w0) + (n[i1] * w1) + (n[i2] * w2)).Normalized();
                        next++;
                    }
                }
            }

            outPositions[s] = newPositions;
            outNormals[s] = newNormals;
        }

        return (outPositions, outNormals);
    }

    private static void Note(Dictionary<(Key, Key), EdgeState> edges, Vector3 pa, Vector3 na, Vector3 pb, Vector3 nb)
    {
        Key ka = new(pa);
        Key kb = new(pb);
        if (ka.Equals(kb))
        {
            return;
        }

        bool swap = kb.CompareTo(ka) < 0;
        (Key, Key) key = swap ? (kb, ka) : (ka, kb);
        Vector3 first = swap ? nb : na;
        Vector3 second = swap ? na : nb;
        if (!edges.TryGetValue(key, out EdgeState state))
        {
            Vector3 direction = swap ? (pa - pb) : (pb - pa);
            bool gentle = direction.LengthSquared() > 1e-12f && Gentle(direction.Normalized(), first, second);
            edges[key] = new EdgeState(first, second, gentle, false);
        }
        else if (!state.Split && (state.First.Dot(first) < 0.999f || state.Second.Dot(second) < 0.999f))
        {
            edges[key] = state with { Curved = false, Split = true };
        }
    }

    /// <summary>
    /// A curve is only worth making where the normals lean gently: two very different normals or a
    /// normal that leans far along the edge mean a corner (a box's averaged corner normals), which
    /// PN triangles would blow up into a ball.
    /// </summary>
    private const float MinNormalDot = 0.3f;
    private const float MaxLean = 0.72f;

    /// <summary>How far the curve follows the normals (1 = full PN triangles); a little less keeps low-poly parts from puffing up.</summary>
    private const float Roundness = 0.8f;

    private static bool Gentle(Vector3 direction, Vector3 first, Vector3 second)
    {
        if (first.LengthSquared() < 0.5f || second.LengthSquared() < 0.5f)
        {
            return false;
        }

        return first.Dot(second) > MinNormalDot && Math.Abs(direction.Dot(first)) < MaxLean && Math.Abs(direction.Dot(second)) < MaxLean;
    }

    private static bool Bends(Dictionary<(Key, Key), EdgeState> edges, Vector3 pa, Vector3 na, Vector3 pb, Vector3 nb)
    {
        Key ka = new(pa);
        Key kb = new(pb);
        (Key, Key) key = kb.CompareTo(ka) < 0 ? (kb, ka) : (ka, kb);
        return edges.TryGetValue(key, out EdgeState state) && state.Curved;
    }

    /// <summary>A point on the cubic edge curve: weight u at a, v at b.</summary>
    private static Vector3 EdgePoint(Vector3 pa, Vector3 na, Vector3 pb, Vector3 nb, float u, float v)
    {
        Vector3 ab = ((2f * pa) + pb - (Roundness * (pb - pa).Dot(na) * na)) / 3f;
        Vector3 ba = ((2f * pb) + pa - (Roundness * (pa - pb).Dot(nb) * nb)) / 3f;
        return (pa * (u * u * u)) + (pb * (v * v * v)) + (ab * (3f * u * u * v)) + (ba * (3f * u * v * v));
    }

    private static Vector3[] Unpack(float[] values)
    {
        var result = new Vector3[values.Length / 3];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = new Vector3(values[i * 3], values[(i * 3) + 1], values[(i * 3) + 2]);
        }

        return result;
    }

    private static float[] Pack(Vector3[] values)
    {
        var result = new float[values.Length * 3];
        for (int i = 0; i < values.Length; i++)
        {
            result[i * 3] = values[i].X;
            result[(i * 3) + 1] = values[i].Y;
            result[(i * 3) + 2] = values[i].Z;
        }

        return result;
    }

    /// <summary>A PN triangle: the cubic Bezier patch through three corners with their normals.</summary>
    private readonly struct Patch
    {
        private readonly Vector3 _p0;
        private readonly Vector3 _p1;
        private readonly Vector3 _p2;
        private readonly Vector3 _b210;
        private readonly Vector3 _b120;
        private readonly Vector3 _b021;
        private readonly Vector3 _b012;
        private readonly Vector3 _b102;
        private readonly Vector3 _b201;
        private readonly Vector3 _b111;

        public Patch(Vector3 p0, Vector3 n0, Vector3 p1, Vector3 n1, Vector3 p2, Vector3 n2, bool bend01, bool bend12, bool bend20)
        {
            _p0 = p0;
            _p1 = p1;
            _p2 = p2;
            _b210 = Control(p0, n0, p1, bend01);
            _b120 = Control(p1, n1, p0, bend01);
            _b021 = Control(p1, n1, p2, bend12);
            _b012 = Control(p2, n2, p1, bend12);
            _b102 = Control(p2, n2, p0, bend20);
            _b201 = Control(p0, n0, p2, bend20);
            Vector3 e = (_b210 + _b120 + _b021 + _b012 + _b102 + _b201) / 6f;
            Vector3 v = (p0 + p1 + p2) / 3f;
            _b111 = e + ((e - v) / 2f);
        }

        public Vector3 At(float w0, float w1, float w2) =>
            (_p0 * (w0 * w0 * w0)) + (_p1 * (w1 * w1 * w1)) + (_p2 * (w2 * w2 * w2))
            + (_b210 * (3f * w0 * w0 * w1)) + (_b120 * (3f * w0 * w1 * w1))
            + (_b201 * (3f * w0 * w0 * w2)) + (_b021 * (3f * w1 * w1 * w2))
            + (_b102 * (3f * w0 * w2 * w2)) + (_b012 * (3f * w1 * w2 * w2))
            + (_b111 * (6f * w0 * w1 * w2));

        private static Vector3 Control(Vector3 from, Vector3 normal, Vector3 to, bool bend) =>
            bend ? ((2f * from) + to - (Roundness * (to - from).Dot(normal) * normal)) / 3f : ((2f * from) + to) / 3f;
    }

    /// <summary>
    /// How a surface's triangles are split: the old vertices keep their numbers, then come the
    /// points along each edge (shared by the triangles on it), then the points inside each triangle.
    /// The layout depends only on the triangle list, so every animation frame of a model splits alike.
    /// </summary>
    private sealed class Layout
    {
        private readonly int _steps;

        public Layout(int[] indices, int vertexCount, int steps)
        {
            _steps = steps;
            int next = vertexCount;
            var edgeStarts = new Dictionary<(int A, int B), int>();
            int triangles = indices.Length / 3;
            InteriorStarts = new int[triangles];
            int interior = (steps - 1) * (steps - 2) / 2;
            for (int t = 0; t < triangles; t++)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = indices[(t * 3) + e];
                    int b = indices[(t * 3) + ((e + 1) % 3)];
                    (int, int) key = a < b ? (a, b) : (b, a);
                    if (!edgeStarts.ContainsKey(key))
                    {
                        edgeStarts[key] = next;
                        next += steps - 1;
                    }
                }
            }

            for (int t = 0; t < triangles; t++)
            {
                InteriorStarts[t] = interior > 0 ? next : -1;
                next += interior;
            }

            VertexCount = next;
            EdgeStarts = edgeStarts;
            Source = indices;

            var result = new List<int>(triangles * steps * steps * 3);
            for (int t = 0; t < triangles; t++)
            {
                for (int i = 0; i < steps; i++)
                {
                    for (int j = 0; i + j < steps; j++)
                    {
                        result.Add(Point(t, i, j));
                        result.Add(Point(t, i + 1, j));
                        result.Add(Point(t, i, j + 1));
                        if (i + j < steps - 1)
                        {
                            result.Add(Point(t, i + 1, j));
                            result.Add(Point(t, i + 1, j + 1));
                            result.Add(Point(t, i, j + 1));
                        }
                    }
                }
            }

            Indices = result.ToArray();
        }

        public int VertexCount { get; }

        public Dictionary<(int A, int B), int> EdgeStarts { get; }

        public int[] InteriorStarts { get; }

        public int[] Indices { get; }

        private int[] Source { get; }

        /// <summary>Fills any per-vertex value (here the texture coordinates) by straight blending.</summary>
        public void Fill<T>(T[] source, T[] target, Func<T, T, T, float, float, float, T> blend)
        {
            Array.Copy(source, target, source.Length);
            T zero = default!;
            foreach (((int A, int B) edge, int first) in EdgeStarts)
            {
                for (int k = 1; k < _steps; k++)
                {
                    float v = (float)k / _steps;
                    target[first + k - 1] = blend(source[edge.A], source[edge.B], zero, 1f - v, v, 0f);
                }
            }

            for (int t = 0; t < InteriorStarts.Length; t++)
            {
                int next = InteriorStarts[t];
                if (next < 0)
                {
                    continue;
                }

                T a = source[Source[t * 3]];
                T b = source[Source[(t * 3) + 1]];
                T c = source[Source[(t * 3) + 2]];
                for (int i = 1; i < _steps; i++)
                {
                    for (int j = 1; i + j < _steps; j++)
                    {
                        float w1 = (float)i / _steps;
                        float w2 = (float)j / _steps;
                        target[next++] = blend(a, b, c, 1f - w1 - w2, w1, w2);
                    }
                }
            }
        }

        /// <summary>The vertex at grid point (i towards the second corner, j towards the third).</summary>
        private int Point(int t, int i, int j)
        {
            int n = _steps;
            int c0 = Source[t * 3];
            int c1 = Source[(t * 3) + 1];
            int c2 = Source[(t * 3) + 2];
            int k = n - i - j;
            if (i == 0 && j == 0)
            {
                return c0;
            }

            if (i == n)
            {
                return c1;
            }

            if (j == n)
            {
                return c2;
            }

            if (j == 0)
            {
                return OnEdge(c0, c1, i);
            }

            if (i == 0)
            {
                return OnEdge(c0, c2, j);
            }

            if (k == 0)
            {
                return OnEdge(c1, c2, j);
            }

            // Inside: rows i = 1.., columns j = 1.. with i + j < n, in the order Curve fills them.
            int index = 0;
            for (int row = 1; row < i; row++)
            {
                index += n - row - 1;
            }

            return InteriorStarts[t] + index + (j - 1);
        }

        /// <summary>The point <paramref name="step"/> steps from <paramref name="from"/> towards <paramref name="to"/>.</summary>
        private int OnEdge(int from, int to, int step)
        {
            if (from < to)
            {
                return EdgeStarts[(from, to)] + step - 1;
            }

            return EdgeStarts[(to, from)] + (_steps - step) - 1;
        }
    }

    /// <summary>A position rounded to a fine grid, so corners of different triangles meet as one.</summary>
    private readonly record struct Key(int X, int Y, int Z) : IComparable<Key>
    {
        public Key(Vector3 position)
            : this((int)MathF.Round(position.X * 2048f), (int)MathF.Round(position.Y * 2048f), (int)MathF.Round(position.Z * 2048f))
        {
        }

        public int CompareTo(Key other) => X != other.X ? X.CompareTo(other.X) : Y != other.Y ? Y.CompareTo(other.Y) : Z.CompareTo(other.Z);
    }

    private readonly record struct EdgeState(Vector3 First, Vector3 Second, bool Curved, bool Split);

    private sealed class Entry
    {
        public Entry(ulong id, MeshSurface[] original)
        {
            Id = id;
            Original = original;
        }

        public ulong Id { get; }

        public MeshSurface[] Original { get; }

        public int Level { get; set; }
    }
}

/// <summary>One material's triangles of a model frame, as plain arrays (and the next keyframe when it blends).</summary>
public sealed record MeshSurface(Vector3[] Positions, Vector3[] Normals, Vector2[] Uvs, int[] Indices, float[]? NextPositions, float[]? NextNormals)
{
    /// <summary>Adds this surface to a mesh, with the next keyframe in the two custom streams when there is one.</summary>
    public void AddTo(ArrayMesh mesh)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = Positions;
        arrays[(int)Mesh.ArrayType.Normal] = Normals;
        arrays[(int)Mesh.ArrayType.Tangent] = Tangents();
        arrays[(int)Mesh.ArrayType.TexUV] = Uvs;
        arrays[(int)Mesh.ArrayType.Index] = Indices;
        if (NextPositions is null)
        {
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return;
        }

        arrays[(int)Mesh.ArrayType.Custom0] = NextPositions;
        arrays[(int)Mesh.ArrayType.Custom1] = NextNormals!;
        var flags = (Mesh.ArrayFormat)(((long)Mesh.ArrayCustomFormat.RgbFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift)
            | ((long)Mesh.ArrayCustomFormat.RgbFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift));
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, flags);
    }

    /// <summary>
    /// Tangents along the texture's u axis (w is the handedness), so the HD relief made from the
    /// texture tilts the light the right way.
    /// </summary>
    private float[] Tangents()
    {
        int count = Positions.Length;
        var tangent = new Vector3[count];
        var bitangent = new Vector3[count];
        for (int t = 0; t + 2 < Indices.Length; t += 3)
        {
            int a = Indices[t];
            int b = Indices[t + 1];
            int c = Indices[t + 2];
            Vector3 e1 = Positions[b] - Positions[a];
            Vector3 e2 = Positions[c] - Positions[a];
            Vector2 d1 = Uvs[b] - Uvs[a];
            Vector2 d2 = Uvs[c] - Uvs[a];
            float det = (d1.X * d2.Y) - (d2.X * d1.Y);
            if (Math.Abs(det) < 1e-12f)
            {
                continue;
            }

            float r = 1f / det;
            Vector3 u = ((e1 * d2.Y) - (e2 * d1.Y)) * r;
            Vector3 v = ((e2 * d1.X) - (e1 * d2.X)) * r;
            tangent[a] += u;
            tangent[b] += u;
            tangent[c] += u;
            bitangent[a] += v;
            bitangent[b] += v;
            bitangent[c] += v;
        }

        var result = new float[count * 4];
        for (int i = 0; i < count; i++)
        {
            Vector3 n = Normals[i];
            Vector3 t = tangent[i] - (n * n.Dot(tangent[i]));
            if (t.LengthSquared() < 1e-12f)
            {
                // No usable texture direction: any direction across the normal will do.
                t = Math.Abs(n.X) < 0.9f ? new Vector3(1f, 0f, 0f).Cross(n) : new Vector3(0f, 1f, 0f).Cross(n);
            }

            t = t.Normalized();
            float w = n.Cross(t).Dot(bitangent[i]) < 0f ? -1f : 1f;
            result[i * 4] = t.X;
            result[(i * 4) + 1] = t.Y;
            result[(i * 4) + 2] = t.Z;
            result[(i * 4) + 3] = w;
        }

        return result;
    }
}
