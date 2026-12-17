using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// What a destroyed building, a cut tree or a worked-out mine leaves on the ground, as the
/// original does: the object table names it at +820 ("Amb - Debris 1x" to "4x" for buildings,
/// "Q Amb - Stump 1" and "Palm Stump 1" for trees, the gold and stone rubble for mines). They
/// are looks only and stay for the rest of the match, unless a building goes up over them.
/// </summary>
public partial class TerrainView
{
    /// <summary>The most leftovers drawn at once; the oldest goes when another is laid.</summary>
    private const int MostLeftovers = 600;

    /// <summary>Finds the leftover an object type lays where it is destroyed or used up (0 for none); set by the browser.</summary>
    public Func<int, int>? LeftoverLookup { get; set; }

    private readonly List<(Node3D Node, Vector2 At)> _leftovers = new();
    private readonly Dictionary<int, List<(ArrayMesh Mesh, Transform3D Local)>?> _leftoverMeshes = new();

    /// <summary>Lays the leftover of a building, tree or mine of this type that is gone, where it stood.</summary>
    private void LayLeftover(int typeId, Vector2 at, float yaw)
    {
        int leftover = LeftoverLookup?.Invoke(typeId) ?? 0;
        if (_scenery is null || leftover <= 0 || InWater(at))
        {
            return;
        }

        List<(ArrayMesh Mesh, Transform3D Local)>? parts = LeftoverMeshes(leftover);
        SceneryModel? model = _resolveScenery?.Invoke(leftover);
        if (parts is null || model is null)
        {
            return;
        }

        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        var node = new Node3D
        {
            Position = ToWorld(at.X, at.Y, GroundHeight(at.X, at.Y)),
            Basis = new Basis(Vector3.Up, yaw) * Basis.FromScale(Vector3.One * scale),
        };
        foreach ((ArrayMesh mesh, Transform3D local) in parts)
        {
            node.AddChild(new MeshInstance3D { Mesh = mesh, Transform = local });
        }

        _scenery.AddChild(node);
        _runtimeNodes.Add(node);
        _leftovers.Add((node, at));
        if (_leftovers.Count > MostLeftovers)
        {
            RemoveLeftover(0);
        }
    }

    /// <summary>A building going up clears the leftovers on its ground.</summary>
    private void ClearLeftoversUnder(Vector2 at, float reach)
    {
        for (int i = _leftovers.Count - 1; i >= 0; i--)
        {
            if (_leftovers[i].At.DistanceTo(at) <= reach)
            {
                RemoveLeftover(i);
            }
        }
    }

    private void RemoveLeftover(int index)
    {
        Node3D node = _leftovers[index].Node;
        _leftovers.RemoveAt(index);
        _runtimeNodes.Remove(node);
        if (IsInstanceValid(node))
        {
            node.QueueFree();
        }
    }

    /// <summary>A new match starts with clean ground (the nodes themselves go with the other runtime nodes).</summary>
    private void ResetLeftovers() => _leftovers.Clear();

    private List<(ArrayMesh Mesh, Transform3D Local)>? LeftoverMeshes(int type)
    {
        if (_leftoverMeshes.TryGetValue(type, out List<(ArrayMesh Mesh, Transform3D Local)>? cached))
        {
            return cached;
        }

        List<(ArrayMesh Mesh, Transform3D Local)>? parts = null;
        if (_resolveScenery?.Invoke(type) is { } model && model.Model.Frames.Count > 0 && _textureLoader is not null)
        {
            parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            CollectParts(model.Model, 0, model.TextureName, LoaderFor(model, _textureLoader), null, Colors.White, parts);
            if (parts.Count == 0)
            {
                parts = null;
            }
        }

        _leftoverMeshes[type] = parts;
        return parts;
    }
}
