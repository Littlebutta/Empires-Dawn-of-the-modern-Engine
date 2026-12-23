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

    /// <summary>
    /// Forgets the meshes that were freed. A mesh of a match that was left is freed only when the
    /// memory collector clears its C# side, and the look for freed meshes came only every 1024 new
    /// ones, so each match in a row left a few hundred entries with their model data behind. The
    /// clean-up on a match's first frame runs full collections first, then forgets the last match's.
    /// </summary>
    public static void ForgetFreed()
    {
        lock (Entries)
        {
            Prune();
        }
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
    /// How far (as a share of the model's size) a curved edge may stray from the true curve before
    /// it is cut, at each detail level. Cutting stops by itself once every edge is within this, so a
    /// flat face (no stray at all) never gains triangles and a gentle curve needs fewer than a tight one.
    /// </summary>
    public static float ToleranceOf(int level) => Math.Clamp(level, 1, HdOptions.MaxModelDetail) switch
    {
        1 => 0.004f,
        2 => 0.003f,
        3 => 0.0015f,
        4 => 0.0008f,
        _ => 0.0004f,
    };

    /// <summary>The most rounds of cutting, whatever the tolerance.</summary>
    private const int MostRounds = 6;

    /// <summary>Levels this fine are made in the background, so loading a model never waits for them.</summary>
    private const int BackgroundFrom = 3;

    /// <summary>
    /// Smooths a model frame where it is meant to be curved. Rounds of edge cutting: an edge is cut
    /// at its middle only where both triangles on it agree on smooth normals that still bend
    /// (a hard edge or a flat face is left exactly as it is), and the new point is placed on the
    /// cubic curve those normals describe, so silhouettes round off. A triangle with one, two or
    /// three cut edges becomes two, three or four. All surfaces are done together so that edges
    /// shared by two materials or a texture seam are cut the same way, and the cuts are chosen once
    /// and used for the next keyframe too, so animation blending still lines up.
    /// </summary>
    public static MeshSurface[] Refine(MeshSurface[] surfaces, int level)
    {
        int rounds = MostRounds;
        var work = new Work[surfaces.Length];
        Vector3 low = new(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 high = -low;
        int before = 0;
        for (int s = 0; s < surfaces.Length; s++)
        {
            work[s] = new Work(surfaces[s]);
            before += surfaces[s].Indices.Length / 3;
            foreach (Vector3 point in surfaces[s].Positions)
            {
                low = low.Min(point);
                high = high.Max(point);
            }
        }

        float tolerance = surfaces.Length == 0 ? 0f : (high - low).Length() * ToleranceOf(level);
        int softened = Soften(work);
        int cutTotal = 0;
        for (int round = 0; round < rounds; round++)
        {
            Dictionary<(Key, Key), EdgeState> edges = Survey(work);

            // A triangle with two cut edges gets its third cut too (four even pieces, not three
            // thin ones that shade in streaks). Decided by where edges are, so the triangle on the
            // other side of that edge, maybe in another surface, is cut the same way.
            var forced = new HashSet<(Key, Key)>();
            for (int pass = 0; pass < 12; pass++)
            {
                int added = 0;
                foreach (Work surface in work)
                {
                    added += surface.Close(edges, tolerance, forced);
                }

                if (added == 0)
                {
                    break;
                }
            }

            int cut = 0;
            foreach (Work surface in work)
            {
                cut += surface.Split(edges, tolerance, forced);
            }

            cutTotal += cut;
            if (cut == 0)
            {
                break;
            }
        }

        var result = new MeshSurface[surfaces.Length];
        int after = 0;
        for (int s = 0; s < surfaces.Length; s++)
        {
            result[s] = work[s].ToSurface();
            after += result[s].Indices.Length / 3;
        }

        LastStats = $"{before} triangles became {after} ({softened} faceted corners smoothed, {cutTotal} edges rounded off; flat faces and hard edges kept)";
        return result;
    }

    /// <summary>Faces meeting at less than this angle (cosine; about 50 degrees) are one smooth surface in HD.</summary>
    private const float SoftenDot = 0.64f;

    /// <summary>
    /// Many low-poly parts (arms, legs, barrels, hulls) were drawn faceted: each face has its own
    /// normal, so their edges are hard and would never be rounded. Where faces meet at a gentle
    /// angle, the normals of the corners at one spot are averaged, so the part becomes one smooth
    /// surface that the rounding then curves. Real corners (a box, a roof ridge) stay hard. The
    /// groups are chosen on this keyframe and the next keyframe's normals are averaged the same way.
    /// </summary>
    private static int Soften(Work[] work)
    {
        var spots = new Dictionary<Key, List<(int Surface, int Vertex)>>();
        for (int s = 0; s < work.Length; s++)
        {
            for (int v = 0; v < work[s].P.Count; v++)
            {
                var key = new Key(work[s].P[v]);
                if (!spots.TryGetValue(key, out List<(int, int)>? list))
                {
                    list = new List<(int, int)>();
                    spots[key] = list;
                }

                list.Add((s, v));
            }
        }

        int changed = 0;
        var newNormals = new List<(int Surface, int Vertex, Vector3 Normal, Vector3? Next)>();
        foreach (List<(int Surface, int Vertex)> spot in spots.Values)
        {
            if (spot.Count < 2)
            {
                continue;
            }

            foreach ((int s, int v) in spot)
            {
                Vector3 own = work[s].N[v];
                Vector3 sum = Vector3.Zero;
                Vector3 nextSum = Vector3.Zero;
                bool differs = false;
                var seen = new HashSet<Vector3>();
                foreach ((int os, int ov) in spot)
                {
                    Vector3 other = work[os].N[ov];
                    if (own.Dot(other) < SoftenDot)
                    {
                        continue;
                    }

                    differs |= own.Dot(other) < 0.999f;

                    // Each distinct normal counts once (texture seams repeat the same corner).
                    if (seen.Add(other))
                    {
                        sum += other;
                        if (work[os].NextN is { } next)
                        {
                            nextSum += next[ov];
                        }
                    }
                }

                if (differs && sum.LengthSquared() > 1e-12f)
                {
                    newNormals.Add((s, v, sum.Normalized(), work[s].NextN is null || nextSum.LengthSquared() < 1e-12f ? null : nextSum.Normalized()));
                }
            }
        }

        foreach ((int s, int v, Vector3 normal, Vector3? next) in newNormals)
        {
            work[s].N[v] = normal;
            if (next is { } n && work[s].NextN is { } list)
            {
                list[v] = n;
            }

            changed++;
        }

        return changed;
    }

    /// <summary>Looks at every edge of every surface: is it a smooth curve both sides agree on, or a hard edge?</summary>
    private static Dictionary<(Key, Key), EdgeState> Survey(Work[] work)
    {
        var edges = new Dictionary<(Key, Key), EdgeState>();

        // The width of the part around each edge: the shortest side of the triangles on it.
        var widths = new Dictionary<(Key, Key), (float Width, Vector3 First, Vector3 Second)>();
        foreach (Work surface in work)
        {
            List<int> indices = surface.Indices;
            for (int t = 0; t + 2 < indices.Count; t += 3)
            {
                float width = float.MaxValue;
                for (int e = 0; e < 3; e++)
                {
                    width = Math.Min(width, (surface.P[indices[t + e]] - surface.P[indices[t + ((e + 1) % 3)]]).Length());
                }

                for (int e = 0; e < 3; e++)
                {
                    int a = indices[t + e];
                    int b = indices[t + ((e + 1) % 3)];
                    Note(edges, surface.P[a], surface.N[a], surface.P[b], surface.N[b]);
                    Key ka = new(surface.P[a]);
                    Key kb = new(surface.P[b]);
                    bool swap = kb.CompareTo(ka) < 0;
                    (Key, Key) key = swap ? (kb, ka) : (ka, kb);
                    if (!widths.TryGetValue(key, out var known) || width < known.Width)
                    {
                        widths[key] = (width, swap ? surface.P[b] : surface.P[a], swap ? surface.P[a] : surface.P[b]);
                    }
                }
            }
        }

        // Thin parts (rope, rigging, cloth strips, flags, spokes) keep their shape: an edge is not
        // bent when its curve would stray from it by more than a share of the part's own width,
        // which on a thin strip would swell or twist it. Round parts are unaffected, as their
        // curves stray only a little from edges about as long as the part is wide.
        foreach (((Key, Key) key, (float width, Vector3 first, Vector3 second)) in widths)
        {
            if (edges.TryGetValue(key, out EdgeState state) && state.Curved)
            {
                float stray = (EdgePoint(first, state.First, second, state.Second, 0.5f, 0.5f) - ((first + second) * 0.5f)).Length();
                if (stray > width * ThinShare)
                {
                    edges[key] = state with { Curved = false };
                }
            }
        }

        return edges;
    }

    /// <summary>The most an edge's curve may stray, as a share of the width of the part around it.</summary>
    private const float ThinShare = 0.2f;

    /// <summary>One surface being refined: growing vertex lists and its triangles.</summary>
    private sealed class Work
    {
        public Work(MeshSurface surface)
        {
            P = new List<Vector3>(surface.Positions);
            N = new List<Vector3>(surface.Normals);
            Uv = new List<Vector2>(surface.Uvs);
            Indices = new List<int>(surface.Indices);
            if (surface.NextPositions is not null && surface.NextNormals is not null)
            {
                NextP = new List<Vector3>(Unpack(surface.NextPositions));
                NextN = new List<Vector3>(Unpack(surface.NextNormals));
            }
        }

        public List<Vector3> P { get; }

        public List<Vector3> N { get; }

        public List<Vector2> Uv { get; }

        public List<int> Indices { get; private set; }

        public List<Vector3>? NextP { get; }

        public List<Vector3>? NextN { get; }

        /// <summary>True when the edge from a to b is curved and its middle strays from the curve by more than the tolerance.</summary>
        private bool Wants(Dictionary<(Key, Key), EdgeState> edges, float tolerance, int a, int b) =>
            Bends(edges, P[a], N[a], P[b], N[b])
            && (EdgePoint(P[a], N[a], P[b], N[b], 0.5f, 0.5f) - ((P[a] + P[b]) * 0.5f)).Length() > tolerance;

        private (Key, Key) PlaceOf(int a, int b)
        {
            Key ka = new(P[a]);
            Key kb = new(P[b]);
            return kb.CompareTo(ka) < 0 ? (kb, ka) : (ka, kb);
        }

        /// <summary>Marks the third edge of triangles that would have two cut edges; returns how many were added.</summary>
        public int Close(Dictionary<(Key, Key), EdgeState> edges, float tolerance, HashSet<(Key, Key)> forced)
        {
            int added = 0;
            for (int t = 0; t + 2 < Indices.Count; t += 3)
            {
                int count = 0;
                int missing = -1;
                for (int e = 0; e < 3; e++)
                {
                    int a = Indices[t + e];
                    int b = Indices[t + ((e + 1) % 3)];
                    if (Wants(edges, tolerance, a, b) || forced.Contains(PlaceOf(a, b)))
                    {
                        count++;
                    }
                    else
                    {
                        missing = e;
                    }
                }

                if (count == 2 && forced.Add(PlaceOf(Indices[t + missing], Indices[t + ((missing + 1) % 3)])))
                {
                    added++;
                }
            }

            return added;
        }

        /// <summary>Cuts this surface's bending edges once; returns how many edges were cut.</summary>
        public int Split(Dictionary<(Key, Key), EdgeState> edges, float tolerance, HashSet<(Key, Key)> forced)
        {
            var middles = new Dictionary<(int, int), int>();
            var cuts = new Dictionary<(int, int), bool>();
            bool Cuts(int a, int b)
            {
                (int, int) key = a < b ? (a, b) : (b, a);
                if (!cuts.TryGetValue(key, out bool cut))
                {
                    cut = Wants(edges, tolerance, a, b) || forced.Contains(PlaceOf(a, b));
                    cuts[key] = cut;
                }

                return cut;
            }

            int Middle(int a, int b)
            {
                (int, int) key = a < b ? (a, b) : (b, a);
                if (middles.TryGetValue(key, out int made))
                {
                    return made;
                }

                // A curve bends to its normals; a hard or straight edge (cut only to keep the pieces
                // even) is cut on its straight line, so both sides of it still meet.
                bool curved = Bends(edges, P[a], N[a], P[b], N[b]);
                made = P.Count;
                P.Add(curved ? EdgePoint(P[a], N[a], P[b], N[b], 0.5f, 0.5f) : (P[a] + P[b]) * 0.5f);
                N.Add(curved ? MiddleNormal(P[a], N[a], P[b], N[b]) : (N[a] + N[b]).Normalized());
                Uv.Add((Uv[a] + Uv[b]) * 0.5f);
                if (NextP is not null && NextN is not null)
                {
                    NextP.Add(curved ? EdgePoint(NextP[a], NextN[a], NextP[b], NextN[b], 0.5f, 0.5f) : (NextP[a] + NextP[b]) * 0.5f);
                    NextN.Add(curved ? MiddleNormal(NextP[a], NextN[a], NextP[b], NextN[b]) : (NextN[a] + NextN[b]).Normalized());
                }

                middles[key] = made;
                return made;
            }

            var result = new List<int>(Indices.Count * 2);
            for (int t = 0; t + 2 < Indices.Count; t += 3)
            {
                int[] c = { Indices[t], Indices[t + 1], Indices[t + 2] };
                bool[] cut = { Cuts(c[0], c[1]), Cuts(c[1], c[2]), Cuts(c[2], c[0]) };
                int count = (cut[0] ? 1 : 0) + (cut[1] ? 1 : 0) + (cut[2] ? 1 : 0);
                switch (count)
                {
                    case 0:
                        result.AddRange(c);
                        break;
                    case 1:
                    {
                        int k = cut[0] ? 0 : cut[1] ? 1 : 2;
                        int a = c[k], b = c[(k + 1) % 3], d = c[(k + 2) % 3];
                        int m = Middle(a, b);
                        result.AddRange(new[] { a, m, d, m, b, d });
                        break;
                    }

                    case 2:
                    {
                        int k = !cut[0] ? 0 : !cut[1] ? 1 : 2;
                        int a = c[k], b = c[(k + 1) % 3], d = c[(k + 2) % 3];
                        int mbd = Middle(b, d);
                        int mda = Middle(d, a);
                        result.AddRange(new[] { a, b, mbd, a, mbd, mda, mda, mbd, d });
                        break;
                    }

                    default:
                    {
                        int m01 = Middle(c[0], c[1]);
                        int m12 = Middle(c[1], c[2]);
                        int m20 = Middle(c[2], c[0]);
                        result.AddRange(new[] { c[0], m01, m20, m01, c[1], m12, m20, m12, c[2], m01, m12, m20 });
                        break;
                    }
                }
            }

            Indices = result;
            return middles.Count;
        }

        public MeshSurface ToSurface() => new(
            P.ToArray(),
            N.ToArray(),
            Uv.ToArray(),
            Indices.ToArray(),
            NextP is null ? null : Pack(NextP.ToArray()),
            NextN is null ? null : Pack(NextN.ToArray()));
    }

    /// <summary>
    /// The normal halfway along a curved edge: the average, turned back by the edge's own bend
    /// (the quadratic normal of PN triangles), so lighting stays smooth across the new points.
    /// </summary>
    private static Vector3 MiddleNormal(Vector3 pa, Vector3 na, Vector3 pb, Vector3 nb)
    {
        Vector3 d = pb - pa;
        float length = d.LengthSquared();
        Vector3 turned = na + nb;
        if (length > 1e-12f)
        {
            turned -= 2f * d.Dot(na + nb) / length * d;
        }

        Vector3 sum = turned.LengthSquared() < 1e-12f ? na + nb : (0.5f * (na + nb)) + turned.Normalized();
        return sum.LengthSquared() < 1e-12f ? na : sum.Normalized();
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
