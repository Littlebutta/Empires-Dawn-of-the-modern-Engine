using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Textures;

namespace OpenEDMW.Client;

/// <summary>Turns decoded game assets into Godot resources. Rendering side only; no gameplay state.</summary>
public static class GodotAssetConverter
{
    /// <summary>Creates a mip-mapped texture from a decoded image.</summary>
    public static ImageTexture ToTexture(DecodedImage source, bool mipmaps = true)
    {
        Image image = Image.CreateFromData(source.Width, source.Height, false, Image.Format.Rgba8, source.Rgba);
        if (mipmaps)
        {
            image.GenerateMipmaps();
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>Game space has Z up; Godot has Y up. This is a pure rotation, so handedness is kept.</summary>
    public static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Z, -v.Y);

    /// <summary>
    /// Converts a game transform into a Godot transform in Godot's axes. The file stores the
    /// matrix row by row for column vectors, so the translation is the fourth column.
    /// </summary>
    public static Transform3D ToGodot(System.Numerics.Matrix4x4 m)
    {
        Vector3 x = ToGodot(new System.Numerics.Vector3(m.M11, m.M21, m.M31));
        Vector3 y = ToGodot(new System.Numerics.Vector3(m.M12, m.M22, m.M32));
        Vector3 z = ToGodot(new System.Numerics.Vector3(m.M13, m.M23, m.M33));
        Vector3 origin = ToGodot(new System.Numerics.Vector3(m.M14, m.M24, m.M34));

        // Godot's Y axis is the game's Z axis, and Godot's Z axis is the game's -Y axis.
        return new Transform3D(new Basis(x, z, -y), origin);
    }

    /// <summary>
    /// Builds one mesh surface per material for a frame and level of detail.
    /// Returns the surface index to material index mapping (empty materials are skipped).
    /// </summary>
    public static List<int> BuildMesh(CemModel model, int frame, int lod, ArrayMesh mesh)
    {
        mesh.ClearSurfaces();
        var surfaceMaterials = new List<int>();
        if (model.Frames.Count == 0 || model.LodTriangles.Count == 0)
        {
            return surfaceMaterials;
        }

        frame = Math.Clamp(frame, 0, model.Frames.Count - 1);
        lod = Math.Clamp(lod, 0, model.LodTriangles.Count - 1);
        CemFrame frameData = model.Frames[frame];
        ushort[] triangles = model.LodTriangles[lod];

        for (int m = 0; m < model.Materials.Count; m++)
        {
            CemMaterial material = model.Materials[m];
            CemTriangleRange range = material.LodRanges[lod];
            if (range.Count == 0 || material.VertexCount == 0)
            {
                continue;
            }

            var positions = new Vector3[material.VertexCount];
            var normals = new Vector3[material.VertexCount];
            var uvs = new Vector2[material.VertexCount];
            for (int i = 0; i < material.VertexCount; i++)
            {
                int vertex = material.VertexOffset + i;
                positions[i] = ToGodot(model.Points[frameData.PointIndices[vertex]]);
                normals[i] = ToGodot(CemNormalTable.Decode(frameData.NormalIndices[vertex]));
                System.Numerics.Vector2 uv = model.TexCoords[vertex];
                uvs[i] = new Vector2(uv.X, uv.Y);
            }

            var indices = new int[range.Count * 3];
            bool valid = true;
            for (int t = 0; t < range.Count && valid; t++)
            {
                int source = (range.Offset + t) * 3;

                // The files wind triangles counter-clockwise; Godot treats clockwise as front-facing.
                indices[t * 3] = triangles[source];
                indices[(t * 3) + 1] = triangles[source + 2];
                indices[(t * 3) + 2] = triangles[source + 1];
                valid = triangles[source] < material.VertexCount
                    && triangles[source + 1] < material.VertexCount
                    && triangles[source + 2] < material.VertexCount;
            }

            if (!valid)
            {
                continue;
            }

            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = positions;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            arrays[(int)Mesh.ArrayType.TexUV] = uvs;
            arrays[(int)Mesh.ArrayType.Index] = indices;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            surfaceMaterials.Add(m);
        }

        return surfaceMaterials;
    }
}
