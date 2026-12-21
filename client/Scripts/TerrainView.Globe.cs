using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Globe maps: the east edge of the map joins the west and the north joins the south. The map is
/// drawn once, arranged round the camera: the ground and water in pieces, instances and objects
/// each at the copy of their place nearest the camera, so the ground runs on without a seam
/// wherever the camera looks and nothing is drawn twice. The camera's focus is kept on the map.
/// </summary>
public partial class TerrainView
{
    /// <summary>Pieces per side that a map-sized mesh (the ground, the water) is cut into on a globe.</summary>
    private const int GlobePieces = 16;

    /// <summary>Frames between two passes that bring every instance of the instanced meshes round to the camera.</summary>
    private const int InstanceWrapFrames = 10;

    /// <summary>A map-sized mesh cut into pieces, each drawn once at the copy of its place nearest the camera.</summary>
    private sealed class GlobePieceSet
    {
        public required Mesh Source { get; init; }

        public required List<(MeshInstance3D Node, Vector3 Centre)> Pieces { get; init; }
    }

    private readonly Dictionary<MeshInstance3D, GlobePieceSet> _globePieces = new();

    /// <summary>Map-sized meshes the cutter could not cut, by the node showing them (the last mesh only).</summary>
    private readonly Dictionary<MeshInstance3D, Mesh> _wholeMeshes = new();
    private readonly HashSet<Node> _globePieceNodes = new();
    private readonly Dictionary<MultiMeshInstance3D, (MultiMesh Source, int Count, Vector3 Target, ulong Frame)> _wrappedInstances = new();

    /// <summary>
    /// True for a globe map that wraps round on both axes. Set before <see cref="ShowTerrain"/>;
    /// a scenario or a normal map leaves it false.
    /// </summary>
    public bool Globe { get; set; }

    /// <summary>Side of the globe in world units; 0 when the map does not wrap.</summary>
    private float GlobeSize => Globe && _terrain is not null ? (_terrain.GridSize - 1) * GridSpacing : 0f;

    /// <summary>A grid position brought back onto the map on a globe; unchanged otherwise.</summary>
    private Vector2 WrapTile(Vector2 tile)
    {
        float size = GlobeSize;
        return size <= 0f ? tile : new Vector2(Mathf.PosMod(tile.X, size), Mathf.PosMod(tile.Y, size));
    }

    /// <summary>The copy of <paramref name="value"/> on a globe that lies nearest <paramref name="reference"/>, along one axis.</summary>
    private float NearAlong(float value, float reference)
    {
        float size = GlobeSize;
        return size <= 0f ? value : value + (size * MathF.Round((reference - value) / size));
    }

    /// <summary>The copy of a grid position nearest another one, so a step between them goes the short way round.</summary>
    private Vector2 NearTile(Vector2 tile, Vector2 reference) =>
        new(NearAlong(tile.X, reference.X), NearAlong(tile.Y, reference.Y));

    /// <summary>
    /// How far a world point is moved to be drawn round the camera on a globe: the step that brings
    /// the middle of its square of the map (one of <see cref="GlobePieces"/> by <see cref="GlobePieces"/>)
    /// to the copy nearest the camera's focus. Ground, instances and single objects all use it, so
    /// whatever stands on a piece of ground is always drawn on that same copy of it.
    /// </summary>
    private Vector3 GlobeShiftAt(Vector3 world)
    {
        float size = GlobeSize;
        if (size <= 0f)
        {
            return Vector3.Zero;
        }

        float step = size / GlobePieces;
        float column = Math.Clamp(MathF.Floor(Mathf.PosMod(world.X, size) / step), 0f, GlobePieces - 1);
        float row = Math.Clamp(MathF.Floor(Mathf.PosMod(-world.Z, size) / step), 0f, GlobePieces - 1);
        float centreX = world.X - Mathf.PosMod(world.X, size) + ((column + 0.5f) * step);
        float centreZ = world.Z + Mathf.PosMod(-world.Z, size) - ((row + 0.5f) * step);
        return new Vector3(NearAlong(centreX, _target.X) - centreX, 0f, NearAlong(centreZ, _target.Z) - centreZ);
    }

    /// <summary>A world point brought onto the map's own copy and then round the camera with its piece of ground.</summary>
    private Vector3 PlaceRoundCamera(Vector3 world)
    {
        float size = GlobeSize;
        if (size <= 0f)
        {
            return world;
        }

        var home = new Vector3(Mathf.PosMod(world.X, size), world.Y, -Mathf.PosMod(-world.Z, size));
        return home + GlobeShiftAt(home);
    }

    /// <summary>The copy of a world point nearest the camera's focus.</summary>
    private Vector3 NearCamera(Vector3 world) =>
        new(NearAlong(world.X, _target.X), world.Y, NearAlong(world.Z, _target.Z));

    /// <summary>The shortest step between two grid positions, round the globe when that is shorter.</summary>
    private Vector2 TileStep(Vector2 from, Vector2 to) => NearTile(to, from) - from;

    /// <summary>Keeps the camera's focus on the middle copy of a globe; the copies make the jump invisible.</summary>
    private void WrapCameraTarget()
    {
        float size = GlobeSize;
        if (size <= 0f)
        {
            return;
        }

        _target.X = Mathf.PosMod(_target.X, size);
        _target.Z = -Mathf.PosMod(-_target.Z, size);
    }

    /// <summary>
    /// Runs after everything has been placed for the frame. The map is drawn once, arranged round the
    /// camera: the ground and the water are cut into pieces that each sit at the copy of their place
    /// nearest the camera, every instance of the instanced meshes (trees, buildings, rocks) moves the
    /// same way, and so does every single object. Past the far side of the map from the camera
    /// nothing is drawn twice, so the globe costs no more to draw than a flat map.
    /// </summary>
    private void SyncGlobe()
    {
        if (GlobeSize <= 0f)
        {
            if (_globePieces.Count > 0 || _wrappedInstances.Count > 0)
            {
                ClearGlobePieces();
            }

            return;
        }

        if (_beyond is not null)
        {
            _beyond.Visible = false;
        }

        var seen = new HashSet<Node>();
        foreach (Node child in _viewport.GetChildren())
        {
            SyncGlobeNode(child, seen, 0);
        }

        // Pieces of meshes that have gone away go too.
        List<MeshInstance3D>? gone = null;
        foreach (MeshInstance3D original in _globePieces.Keys)
        {
            if (!seen.Contains(original))
            {
                (gone ??= new List<MeshInstance3D>()).Add(original);
            }
        }

        if (gone is not null)
        {
            foreach (MeshInstance3D original in gone)
            {
                FreeGlobePieces(original);
            }
        }

        if (_wholeMeshes.Count > 0)
        {
            foreach (MeshInstance3D original in new List<MeshInstance3D>(_wholeMeshes.Keys))
            {
                if (!seen.Contains(original))
                {
                    _wholeMeshes.Remove(original);
                }
            }
        }

        List<MultiMeshInstance3D>? goneInstances = null;
        foreach (MultiMeshInstance3D instances in _wrappedInstances.Keys)
        {
            if (!seen.Contains(instances))
            {
                (goneInstances ??= new List<MultiMeshInstance3D>()).Add(instances);
            }
        }

        if (goneInstances is not null)
        {
            foreach (MultiMeshInstance3D instances in goneInstances)
            {
                _wrappedInstances.Remove(instances);
            }
        }
    }

    private void SyncGlobeNode(Node node, HashSet<Node> seen, int depth)
    {
        if (_globePieceNodes.Contains(node) || node == _camera || node == _sun || node == _beyond || node == _skyBox || node is not Node3D spatial)
        {
            return;
        }

        seen.Add(node);
        if (node is MultiMeshInstance3D instances)
        {
            WrapInstances(instances);
            return;
        }

        if (node is MeshInstance3D whole && (node == _ground || node == _water || IsMapSized(whole)))
        {
            ShowInPieces(whole);
            return;
        }

        // Holders that stay at the origin with objects placed inside them in map coordinates.
        if (depth < 2 && spatial.GetType() == typeof(Node3D) && spatial.Transform == Transform3D.Identity && spatial.GetChildCount() > 0
            && (node == _scenery || node == _unitNodes || node == _shotRoot || node == _flashRoot || node == _effectRoot))
        {
            foreach (Node child in node.GetChildren())
            {
                SyncGlobeNode(child, seen, depth + 1);
            }

            return;
        }

        spatial.Position = PlaceRoundCamera(spatial.Position);
    }

    /// <summary>True for a mesh that covers much of the map from the origin (tracks, roads, overlays drawn in map coordinates).</summary>
    private bool IsMapSized(MeshInstance3D node)
    {
        if (node.Mesh is not ArrayMesh mesh || node.Position != Vector3.Zero)
        {
            return false;
        }

        Aabb box = mesh.GetAabb();
        float half = GlobeSize * 0.5f;
        return box.Size.X > half || box.Size.Z > half;
    }

    /// <summary>
    /// Draws a map-sized mesh as pieces, each at the copy of its place nearest the camera; the
    /// original is hidden. A mesh that cannot be cut (indexed, or with arrays the cutter does not
    /// know) is moved whole instead.
    /// </summary>
    private void ShowInPieces(MeshInstance3D original)
    {
        if (original.Mesh is not ArrayMesh source)
        {
            if (_globePieces.ContainsKey(original))
            {
                FreeGlobePieces(original);
            }

            return;
        }

        if (_wholeMeshes.TryGetValue(original, out Mesh? whole) && whole == source)
        {
            // Already found uncuttable: moved whole again, without cutting it every frame.
            original.Position = NearCamera(original.Position);
            return;
        }

        if (!_globePieces.TryGetValue(original, out GlobePieceSet? set) || set.Source != source)
        {
            FreeGlobePieces(original);
            List<(ArrayMesh Mesh, Vector3 Centre)>? cut = CutMesh(source, GlobeSize, GlobePieces);
            if (cut is null)
            {
                GD.PushWarning($"Globe: {original.Name} could not be cut into pieces; it is moved whole");
                _wholeMeshes[original] = source;
                original.Position = NearCamera(original.Position);
                return;
            }

            _wholeMeshes.Remove(original);

            set = new GlobePieceSet { Source = source, Pieces = new List<(MeshInstance3D, Vector3)>() };
            foreach ((ArrayMesh mesh, Vector3 centre) in cut)
            {
                var piece = new MeshInstance3D { Mesh = mesh };
                _globePieceNodes.Add(piece);
                original.GetParent().AddChild(piece);
                set.Pieces.Add((piece, centre));
            }

            _globePieces[original] = set;
        }

        // The original stays in the tree (other code shows, hides and paints it) but draws nothing.
        bool visible = original.Visible;
        GeometryInstance3D.ShadowCastingSetting shadow = PieceShadow(original);
        original.Transparency = 1f;
        original.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        original.Layers = 0;
        foreach ((MeshInstance3D piece, Vector3 centre) in set.Pieces)
        {
            if (piece.Visible != visible)
            {
                piece.Visible = visible;
            }

            if (piece.MaterialOverride != original.MaterialOverride)
            {
                piece.MaterialOverride = original.MaterialOverride;
            }

            if (piece.CastShadow != shadow)
            {
                piece.CastShadow = shadow;
            }

            Vector3 wanted = GlobeShiftAt(centre);
            if (piece.Position != wanted)
            {
                piece.Position = wanted;
            }
        }
    }

    private readonly Dictionary<MeshInstance3D, GeometryInstance3D.ShadowCastingSetting> _pieceShadows = new();

    /// <summary>The original's own shadow setting, remembered before it was turned off.</summary>
    private GeometryInstance3D.ShadowCastingSetting PieceShadow(MeshInstance3D original)
    {
        if (!_pieceShadows.TryGetValue(original, out GeometryInstance3D.ShadowCastingSetting shadow))
        {
            shadow = original.CastShadow;
            _pieceShadows[original] = shadow;
        }

        return shadow;
    }

    /// <summary>
    /// Cuts a triangle mesh without indices into <paramref name="pieces"/> by <paramref name="pieces"/>
    /// squares of the map by where each triangle lies; null when the mesh is of a kind it cannot cut.
    /// </summary>
    private static List<(ArrayMesh Mesh, Vector3 Centre)>? CutMesh(ArrayMesh source, float size, int pieces)
    {
        int surfaces = source.GetSurfaceCount();
        var parts = new Dictionary<int, (ArrayMesh Mesh, Vector3 Centre)>();
        float step = size / pieces;
        for (int surface = 0; surface < surfaces; surface++)
        {
            if (source.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles)
            {
                return null;
            }

            Godot.Collections.Array arrays = source.SurfaceGetArrays(surface);
            for (int kind = 0; kind < (int)Mesh.ArrayType.Max; kind++)
            {
                if (!IsEmptyArray(arrays[kind]) && kind is not ((int)Mesh.ArrayType.Vertex or (int)Mesh.ArrayType.Normal or (int)Mesh.ArrayType.Tangent
                    or (int)Mesh.ArrayType.TexUV or (int)Mesh.ArrayType.TexUV2 or (int)Mesh.ArrayType.Color))
                {
                    return null;
                }
            }

            Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Vector3[]? normals = IsEmptyArray(arrays[(int)Mesh.ArrayType.Normal]) ? null : arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            Vector2[]? uv = IsEmptyArray(arrays[(int)Mesh.ArrayType.TexUV]) ? null : arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            Vector2[]? uv2 = IsEmptyArray(arrays[(int)Mesh.ArrayType.TexUV2]) ? null : arrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
            float[]? tangents = IsEmptyArray(arrays[(int)Mesh.ArrayType.Tangent]) ? null : arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
            Color[]? colors = IsEmptyArray(arrays[(int)Mesh.ArrayType.Color]) ? null : arrays[(int)Mesh.ArrayType.Color].AsColorArray();

            var byPiece = new Dictionary<int, List<int>>();
            for (int first = 0; first + 2 < vertices.Length; first += 3)
            {
                Vector3 middle = (vertices[first] + vertices[first + 1] + vertices[first + 2]) / 3f;
                int column = Math.Clamp((int)MathF.Floor(Mathf.PosMod(middle.X, size) / step), 0, pieces - 1);
                int row = Math.Clamp((int)MathF.Floor(Mathf.PosMod(-middle.Z, size) / step), 0, pieces - 1);
                int key = (row * pieces) + column;
                if (!byPiece.TryGetValue(key, out List<int>? list))
                {
                    list = new List<int>();
                    byPiece[key] = list;
                }

                list.Add(first);
            }

            foreach ((int key, List<int> triangles) in byPiece)
            {
                int count = triangles.Count * 3;
                var pv = new Vector3[count];
                Vector3[]? pn = normals is null ? null : new Vector3[count];
                Vector2[]? pu = uv is null ? null : new Vector2[count];
                Vector2[]? pu2 = uv2 is null ? null : new Vector2[count];
                Color[]? pc = colors is null ? null : new Color[count];
                float[]? pt = tangents is null ? null : new float[count * 4];
                int at = 0;
                foreach (int first in triangles)
                {
                    for (int corner = 0; corner < 3; corner++, at++)
                    {
                        pv[at] = vertices[first + corner];
                        if (pn is not null) { pn[at] = normals![first + corner]; }
                        if (pu is not null) { pu[at] = uv![first + corner]; }
                        if (pu2 is not null) { pu2[at] = uv2![first + corner]; }
                        if (pc is not null) { pc[at] = colors![first + corner]; }
                        if (pt is not null) { Array.Copy(tangents!, (first + corner) * 4, pt, at * 4, 4); }
                    }
                }

                var piece = new Godot.Collections.Array();
                piece.Resize((int)Mesh.ArrayType.Max);
                piece[(int)Mesh.ArrayType.Vertex] = pv;
                if (pn is not null) { piece[(int)Mesh.ArrayType.Normal] = pn; }
                if (pu is not null) { piece[(int)Mesh.ArrayType.TexUV] = pu; }
                if (pu2 is not null) { piece[(int)Mesh.ArrayType.TexUV2] = pu2; }
                if (pc is not null) { piece[(int)Mesh.ArrayType.Color] = pc; }
                if (pt is not null) { piece[(int)Mesh.ArrayType.Tangent] = pt; }

                if (!parts.TryGetValue(key, out (ArrayMesh Mesh, Vector3 Centre) part))
                {
                    int column = key % pieces;
                    int row = key / pieces;
                    part = (new ArrayMesh(), new Vector3((column + 0.5f) * step, 0f, -(row + 0.5f) * step));
                    parts[key] = part;
                }

                part.Mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, piece);
                part.Mesh.SurfaceSetMaterial(part.Mesh.GetSurfaceCount() - 1, source.SurfaceGetMaterial(surface));
            }
        }

        return new List<(ArrayMesh, Vector3)>(parts.Values);
    }

    /// <summary>True for a mesh array slot that holds nothing (no array, or an empty one).</summary>
    private static bool IsEmptyArray(Variant value) => value.VariantType switch
    {
        Variant.Type.Nil => true,
        Variant.Type.PackedInt32Array => value.AsInt32Array().Length == 0,
        Variant.Type.PackedFloat32Array => value.AsFloat32Array().Length == 0,
        Variant.Type.PackedVector2Array => value.AsVector2Array().Length == 0,
        Variant.Type.PackedVector3Array => value.AsVector3Array().Length == 0,
        Variant.Type.PackedColorArray => value.AsColorArray().Length == 0,
        Variant.Type.PackedByteArray => value.AsByteArray().Length == 0,
        _ => false,
    };

    /// <summary>
    /// Moves every instance of an instanced mesh to the copy of its place nearest the camera. Doing
    /// it again is harmless (the nearest copy of a moved instance is where it already is), so the
    /// game's own updates to the placements are simply brought round on the next pass.
    /// </summary>
    /// <summary>
    /// Which way every piece of the map is shifted for a camera focus: the pieces' shifts change only
    /// when the focus crosses a half-piece line, so two foci with the same key draw the map alike.
    /// </summary>
    private (int, int) PieceShiftKey(Vector3 target)
    {
        float step = GlobeSize / GlobePieces;
        return step <= 0f ? (0, 0) : ((int)MathF.Floor((target.X / step) - 0.5f), (int)MathF.Floor((target.Z / step) - 0.5f));
    }

    private void WrapInstances(MultiMeshInstance3D node)
    {
        MultiMesh? instances = node.Multimesh;
        if (instances is null || instances.InstanceCount == 0 || instances.TransformFormat != MultiMesh.TransformFormatEnum.Transform3D)
        {
            return;
        }

        ulong frame = Engine.GetProcessFrames();
        if (_wrappedInstances.TryGetValue(node, out (MultiMesh Source, int Count, Vector3 Target, ulong Frame) last)
            && last.Source == instances && last.Count == instances.InstanceCount && frame < last.Frame + InstanceWrapFrames
            && PieceShiftKey(last.Target) == PieceShiftKey(_target))
        {
            return;
        }

        float[] buffer = instances.Buffer;
        int stride = 12 + (instances.UseColors ? 4 : 0) + (instances.UseCustomData ? 4 : 0);
        Vector3 offset = node.Position;
        bool changed = false;
        for (int at = 0; at + 11 < buffer.Length; at += stride)
        {
            // Transform3D rows: x at +3, z at +11 (the placement's origin, in the node's frame).
            float x = buffer[at + 3];
            float z = buffer[at + 11];
            Vector3 placed = PlaceRoundCamera(new Vector3(x + offset.X, 0f, z + offset.Z));
            float nearX = placed.X - offset.X;
            float nearZ = placed.Z - offset.Z;
            if (nearX != x || nearZ != z)
            {
                buffer[at + 3] = nearX;
                buffer[at + 11] = nearZ;
                changed = true;
            }
        }

        if (changed)
        {
            instances.Buffer = buffer;
        }

        _wrappedInstances[node] = (instances, instances.InstanceCount, _target, frame);
    }

    private void FreeGlobePieces(MeshInstance3D original)
    {
        if (_globePieces.Remove(original, out GlobePieceSet? set))
        {
            foreach ((MeshInstance3D piece, _) in set.Pieces)
            {
                _globePieceNodes.Remove(piece);
                if (IsInstanceValid(piece))
                {
                    piece.QueueFree();
                }
            }
        }

        if (IsInstanceValid(original))
        {
            original.Transparency = 0f;
            original.Layers = 1;
            if (_pieceShadows.Remove(original, out GeometryInstance3D.ShadowCastingSetting shadow))
            {
                original.CastShadow = shadow;
            }
        }
    }

    private void ClearGlobePieces()
    {
        _wholeMeshes.Clear();
        foreach (MeshInstance3D original in new List<MeshInstance3D>(_globePieces.Keys))
        {
            FreeGlobePieces(original);
        }

        _wrappedInstances.Clear();
    }
}
