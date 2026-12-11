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

    private void MirrorGeometry(GeometryInstance3D original)
    {
        if (!_mirrors.TryGetValue(original, out GeometryInstance3D[]? copies))
        {
            copies = new GeometryInstance3D[MirrorOffsets.Length];
            for (int i = 0; i < copies.Length; i++)
            {
                GeometryInstance3D copy = original switch
                {
                    MultiMeshInstance3D instances => new MultiMeshInstance3D { Multimesh = instances.Multimesh },
                    MeshInstance3D mesh => new MeshInstance3D { Mesh = mesh.Mesh },
                    _ => new MeshInstance3D(),
                };
                copy.MaterialOverride = original.MaterialOverride;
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

            if (copy is MeshInstance3D copyMesh && original is MeshInstance3D originalMesh && copyMesh.Mesh != originalMesh.Mesh)
            {
                copyMesh.Mesh = originalMesh.Mesh;
            }

            if (copy.MaterialOverride != original.MaterialOverride)
            {
                copy.MaterialOverride = original.MaterialOverride;
            }
        }
    }

    private void FreeMirrors(GeometryInstance3D original)
    {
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
    }
}
