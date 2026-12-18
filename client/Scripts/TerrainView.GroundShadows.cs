using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The ground's shadows are cast by copies of it cut into square patches, drawn into the shadow
/// maps only. The ground itself is one mesh over the whole map, so as a shadow caster it was drawn
/// whole into each of the sun's four shadow maps every frame (on a Colossal map some four million
/// triangles); patches outside a shadow map's reach are left out.
/// </summary>
public partial class TerrainView
{
    /// <summary>Side of a ground shadow patch, in tiles.</summary>
    private const float GroundShadowPatchTiles = 64f;

    private Node3D? _groundShadows;
    private static StandardMaterial3D? _groundShadowLook;

    /// <summary>Shows a new ground mesh and cuts its shadow patches.</summary>
    private void SetGroundMesh(ArrayMesh? mesh)
    {
        _ground.Mesh = mesh;
        if (_groundShadows is not null && IsInstanceValid(_groundShadows))
        {
            _groundShadows.QueueFree();
        }

        _groundShadows = null;
        // The globe moves the ground about in its own pieces; it keeps the whole ground's shadow.
        if (mesh is null || Globe || mesh.GetSurfaceCount() == 0)
        {
            _ground.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
            return;
        }

        Godot.Collections.Array arrays = mesh.SurfaceGetArrays(0);
        Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil
            ? Array.Empty<int>()
            : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        int corners = indices.Length > 0 ? indices.Length : vertices.Length;
        Vector3 Corner(int i) => vertices[indices.Length > 0 ? indices[i] : i];

        var patches = new Dictionary<(int X, int Z), List<Vector3>>();
        for (int i = 0; i + 2 < corners; i += 3)
        {
            Vector3 a = Corner(i);
            Vector3 b = Corner(i + 1);
            Vector3 c = Corner(i + 2);
            Vector3 middle = (a + b + c) / 3f;
            (int, int) key = ((int)MathF.Floor(middle.X / GroundShadowPatchTiles), (int)MathF.Floor(middle.Z / GroundShadowPatchTiles));
            if (!patches.TryGetValue(key, out List<Vector3>? list))
            {
                list = new List<Vector3>();
                patches[key] = list;
            }

            list.Add(a);
            list.Add(b);
            list.Add(c);
        }

        _groundShadowLook ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        _groundShadows = new Node3D { Name = "GroundShadows" };
        foreach (List<Vector3> list in patches.Values)
        {
            var patchArrays = new Godot.Collections.Array();
            patchArrays.Resize((int)Mesh.ArrayType.Max);
            patchArrays[(int)Mesh.ArrayType.Vertex] = list.ToArray();
            var patchMesh = new ArrayMesh();
            patchMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, patchArrays);
            _groundShadows.AddChild(new MeshInstance3D
            {
                Mesh = patchMesh,
                MaterialOverride = _groundShadowLook,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
            });
        }

        _ground.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        _ground.AddChild(_groundShadows);
    }
}
