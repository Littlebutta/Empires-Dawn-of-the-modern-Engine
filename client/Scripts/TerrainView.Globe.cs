using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Globe maps: the east edge of the map joins the west and the north joins the south. The map is
/// drawn as one tile with copies of the ground, water and every instanced mesh beside it on all
/// eight sides, so the ground runs on without a seam however the camera looks. The camera's
/// focus is kept on the middle copy, and every single object node is moved each frame to the copy
/// nearest the camera, so a unit that walks over a join is seen walking on.
/// </summary>
public partial class TerrainView
{
    private static readonly (int X, int Z)[] MirrorOffsets =
    {
        (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1),
    };

    private readonly Dictionary<GeometryInstance3D, GeometryInstance3D[]> _mirrors = new();
    private readonly HashSet<Node> _mirrorNodes = new();
    private readonly Dictionary<ShaderMaterial, ShaderMaterial> _staticMaterials = new();
    private readonly Dictionary<Shader, Shader> _staticShaders = new();
    private readonly Dictionary<Mesh, Mesh> _staticMeshes = new();
    private readonly Dictionary<MultiMeshInstance3D, (MultiMesh Twin, MultiMesh Source, ulong Frame)> _mirrorInstances = new();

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
    /// Runs after everything has been placed for the frame: copies of the ground and instanced
    /// meshes follow their originals, and single objects move to the copy nearest the camera.
    /// </summary>
    private void SyncGlobe()
    {
        if (GlobeSize <= 0f)
        {
            if (_mirrors.Count > 0)
            {
                ClearMirrors();
            }

            return;
        }

        if (_beyond is not null)
        {
            _beyond.Visible = false;
        }

        var seen = new HashSet<GeometryInstance3D>();
        foreach (Node child in _viewport.GetChildren())
        {
            SyncGlobeNode(child, seen, 0);
        }

        // Copies of meshes that have gone away go too.
        List<GeometryInstance3D>? gone = null;
        foreach (GeometryInstance3D original in _mirrors.Keys)
        {
            if (!seen.Contains(original))
            {
                (gone ??= new List<GeometryInstance3D>()).Add(original);
            }
        }

        if (gone is not null)
        {
            foreach (GeometryInstance3D original in gone)
            {
                FreeMirrors(original);
            }
        }
    }

    private void SyncGlobeNode(Node node, HashSet<GeometryInstance3D> seen, int depth)
    {
        if (_mirrorNodes.Contains(node) || node == _camera || node == _sun || node == _beyond || node == _skyBox || node is not Node3D spatial)
        {
            return;
        }

        if (node == _ground || node == _water || node is MultiMeshInstance3D)
        {
            var geometry = (GeometryInstance3D)node;
            seen.Add(geometry);
            MirrorGeometry(geometry);
            return;
        }

        // Holders that stay at the origin with objects placed inside them in map coordinates.
        if (depth < 2 && spatial.GetType() == typeof(Node3D) && spatial.Transform == Transform3D.Identity && spatial.GetChildCount() > 0
            && (node == _scenery || node == _unitNodes || node == _shotRoot || node == _flashRoot))
        {
            foreach (Node child in node.GetChildren())
            {
                SyncGlobeNode(child, seen, depth + 1);
            }

            return;
        }

        spatial.Position = NearCamera(spatial.Position);
    }

    /// <summary>Copies a mesh round the map on all eight sides.</summary>
    private void MirrorGeometry(GeometryInstance3D original)
    {
        if (!_mirrors.TryGetValue(original, out GeometryInstance3D[]? copies))
        {
            copies = new GeometryInstance3D[MirrorOffsets.Length];
            for (int i = 0; i < copies.Length; i++)
            {
                GeometryInstance3D copy = original is MultiMeshInstance3D ? new MultiMeshInstance3D() : new MeshInstance3D();
                copy.CastShadow = original.CastShadow;
                copy.CustomAabb = original.CustomAabb;
                _mirrorNodes.Add(copy);
                original.GetParent().AddChild(copy);
                copies[i] = copy;
            }

            _mirrors[original] = copies;
        }

        float size = GlobeSize;
        bool visible = original.Visible;
        Transform3D transform = original.Transform;
        Material? material = StaticVariant(original.MaterialOverride
            ?? (original is MultiMeshInstance3D { Multimesh.Mesh: Mesh oneSurface } && oneSurface.GetSurfaceCount() == 1 ? oneSurface.SurfaceGetMaterial(0) : null));
        MultiMesh? instances = original is MultiMeshInstance3D multi ? MirrorInstancesOf(multi) : null;
        Mesh? mesh = original is MeshInstance3D single ? single.Mesh : null;
        for (int i = 0; i < copies.Length; i++)
        {
            GeometryInstance3D copy = copies[i];
            if (copy.Visible != visible)
            {
                copy.Visible = visible;
            }

            Transform3D wanted = transform with { Origin = transform.Origin + new Vector3(MirrorOffsets[i].X * size, 0f, MirrorOffsets[i].Z * size) };
            if (copy.Transform != wanted)
            {
                copy.Transform = wanted;
            }

            if (copy.MaterialOverride != material)
            {
                copy.MaterialOverride = material;
            }

            if (copy is MultiMeshInstance3D copyInstances && copyInstances.Multimesh != instances)
            {
                copyInstances.Multimesh = instances;
            }
            else if (copy is MeshInstance3D copyMesh && copyMesh.Mesh != mesh)
            {
                copyMesh.Mesh = mesh;
                for (int surface = 0; mesh is not null && surface < mesh.GetSurfaceCount(); surface++)
                {
                    copyMesh.SetSurfaceOverrideMaterial(surface, StaticVariant(mesh.SurfaceGetMaterial(surface)));
                }
            }
        }
    }

    /// <summary>
    /// The instances the copies of a multimesh draw: the original itself when its materials need no
    /// per-instance values, otherwise a twin with plain materials whose placements follow the original's.
    /// </summary>
    private MultiMesh? MirrorInstancesOf(MultiMeshInstance3D original)
    {
        MultiMesh? source = original.Multimesh;
        if (source?.Mesh is not Mesh mesh || original.MaterialOverride is not null || mesh.GetSurfaceCount() == 1 || !UsesInstanceValues(mesh))
        {
            return source;
        }

        if (!_mirrorInstances.TryGetValue(original, out (MultiMesh Twin, MultiMesh Source, ulong Frame) twin) || twin.Source != source || twin.Twin.Mesh != StaticMeshOf(mesh))
        {
            twin = (new MultiMesh
            {
                TransformFormat = source.TransformFormat,
                UseColors = source.UseColors,
                UseCustomData = source.UseCustomData,
                Mesh = StaticMeshOf(mesh),
            }, source, 0);
        }

        ulong frame = Engine.GetProcessFrames();
        if (twin.Twin.InstanceCount != source.InstanceCount || frame >= twin.Frame + 15)
        {
            // Placements change rarely (a tree felled, a mine used up), so they are copied a few times a second.
            twin.Twin.InstanceCount = source.InstanceCount;
            if (source.InstanceCount > 0)
            {
                twin.Twin.Buffer = source.Buffer;
            }

            twin.Frame = frame;
        }

        if (twin.Twin.VisibleInstanceCount != source.VisibleInstanceCount)
        {
            twin.Twin.VisibleInstanceCount = source.VisibleInstanceCount;
        }

        _mirrorInstances[original] = twin;
        return twin.Twin;
    }

    private static bool UsesInstanceValues(Mesh mesh)
    {
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh.SurfaceGetMaterial(surface) is ShaderMaterial { Shader: not null } shaded && shaded.Shader.Code.Contains("instance uniform", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A copy of a mesh drawn with plain materials (see <see cref="StaticVariant"/>).</summary>
    private Mesh StaticMeshOf(Mesh mesh)
    {
        if (!_staticMeshes.TryGetValue(mesh, out Mesh? plain))
        {
            plain = (Mesh)mesh.Duplicate();
            if (plain is ArrayMesh arrays)
            {
                for (int surface = 0; surface < arrays.GetSurfaceCount(); surface++)
                {
                    arrays.SurfaceSetMaterial(surface, StaticVariant(mesh.SurfaceGetMaterial(surface)));
                }
            }

            _staticMeshes[mesh] = plain;
        }

        return plain;
    }

    /// <summary>
    /// A material with the model shader's per-instance values made plain uniforms. The renderer has room
    /// for only a couple of hundred instances with per-instance values, and copies never blend animation frames.
    /// </summary>
    private Material? StaticVariant(Material? material)
    {
        if (material is not ShaderMaterial shaded || shaded.Shader is null || !shaded.Shader.Code.Contains("instance uniform", StringComparison.Ordinal))
        {
            return material;
        }

        if (!_staticMaterials.TryGetValue(shaded, out ShaderMaterial? plain))
        {
            if (!_staticShaders.TryGetValue(shaded.Shader, out Shader? shader))
            {
                shader = new Shader { Code = shaded.Shader.Code.Replace("instance uniform", "uniform", StringComparison.Ordinal) };
                _staticShaders[shaded.Shader] = shader;
            }

            plain = (ShaderMaterial)shaded.Duplicate();
            plain.Shader = shader;
            _staticMaterials[shaded] = plain;
        }

        return plain;
    }

    private void FreeMirrors(GeometryInstance3D original)
    {
        if (original is MultiMeshInstance3D instances)
        {
            _mirrorInstances.Remove(instances);
        }

        if (_mirrors.Remove(original, out GeometryInstance3D[]? copies))
        {
            foreach (GeometryInstance3D copy in copies)
            {
                _mirrorNodes.Remove(copy);
                if (IsInstanceValid(copy))
                {
                    copy.QueueFree();
                }
            }
        }
    }

    private void ClearMirrors()
    {
        foreach (GeometryInstance3D original in new List<GeometryInstance3D>(_mirrors.Keys))
        {
            FreeMirrors(original);
        }

        _mirrorInstances.Clear();
        _staticMeshes.Clear();
        _staticMaterials.Clear();
        _staticShaders.Clear();
    }
}
