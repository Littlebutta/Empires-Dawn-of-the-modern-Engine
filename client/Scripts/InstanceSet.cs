using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The copies of one mesh part of a placed group, by item number. A group made of many items
/// spread over the map (a kind of tree, a kind of rock) is split into square patches of ground,
/// one instanced mesh each, so the renderer leaves out the patches the camera and the sun's
/// shadow views do not reach: one instanced mesh for the whole map was drawn whole every frame
/// and in every shadow pass (Devin, 2026-12-18: a Colossal map with 20 computers loaded the GPU
/// with some 24 million triangles a frame). Small groups and groups that move keep one mesh.
/// Items added after the patches were laid go into one more instanced mesh of their own.
/// </summary>
internal sealed class InstanceSet
{
    /// <summary>Side of a patch, in tiles.</summary>
    public const float PatchTiles = 40f;

    /// <summary>Groups with fewer items than this are not split.</summary>
    public const int SplitFrom = 48;

    private readonly MultiMesh[] _patches;
    private readonly int[] _patchOf;
    private readonly int[] _slotOf;

    /// <summary>A point inside each patch where hidden copies are parked, so they do not stretch its box.</summary>
    private readonly Vector3[] _anchors;

    private readonly Node3D? _parent;
    private MultiMesh? _extra;
    private Mesh? _mesh;
    private int _count;

    /// <summary>One instanced mesh for every item, as before.</summary>
    public InstanceSet(MultiMesh single)
    {
        _patches = new[] { single };
        _patchOf = Array.Empty<int>();
        _slotOf = Array.Empty<int>();
        _anchors = Array.Empty<Vector3>();
        _mesh = single.Mesh;
        _count = single.InstanceCount;
    }

    private InstanceSet(Mesh mesh, MultiMesh[] patches, int[] patchOf, int[] slotOf, Vector3[] anchors, Node3D parent)
    {
        _patches = patches;
        _patchOf = patchOf;
        _slotOf = slotOf;
        _anchors = anchors;
        _parent = parent;
        _mesh = mesh;
        _count = patchOf.Length;
    }

    /// <summary>True when the items are split into patches of ground.</summary>
    public bool Split => _patchOf.Length > 0;

    /// <summary>How many patches (instanced meshes) draw the items.</summary>
    public int PatchCount => _patches.Length + (_extra is null ? 0 : 1);

    /// <summary>
    /// Lays out one mesh part over the items' places (in world space), split into patches of
    /// ground when there are enough of them; each patch's instanced mesh is added to
    /// <paramref name="parent"/>.
    /// </summary>
    public static InstanceSet Lay(Mesh mesh, IReadOnlyList<Transform3D> placements, Node3D parent, bool split)
    {
        if (!split || placements.Count < SplitFrom)
        {
            var single = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = mesh,
                InstanceCount = placements.Count,
            };
            for (int i = 0; i < placements.Count; i++)
            {
                single.SetInstanceTransform(i, placements[i]);
            }

            parent.AddChild(new MultiMeshInstance3D { Multimesh = single });
            return new InstanceSet(single);
        }

        var patchIndex = new Dictionary<(int X, int Z), int>();
        var counts = new List<int>();
        var anchors = new List<Vector3>();
        int[] patchOf = new int[placements.Count];
        int[] slotOf = new int[placements.Count];
        for (int i = 0; i < placements.Count; i++)
        {
            Vector3 at = placements[i].Origin;
            (int, int) key = ((int)MathF.Floor(at.X / PatchTiles), (int)MathF.Floor(at.Z / PatchTiles));
            if (!patchIndex.TryGetValue(key, out int patch))
            {
                patch = counts.Count;
                patchIndex[key] = patch;
                counts.Add(0);
                anchors.Add(at);
            }

            patchOf[i] = patch;
            slotOf[i] = counts[patch];
            counts[patch]++;
        }

        var patches = new MultiMesh[counts.Count];
        for (int p = 0; p < patches.Length; p++)
        {
            patches[p] = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = mesh,
                InstanceCount = counts[p],
            };
        }

        for (int i = 0; i < placements.Count; i++)
        {
            patches[patchOf[i]].SetInstanceTransform(slotOf[i], placements[i]);
        }

        foreach (MultiMesh patch in patches)
        {
            parent.AddChild(new MultiMeshInstance3D { Multimesh = patch });
        }

        return new InstanceSet(mesh, patches, patchOf, slotOf, anchors.ToArray(), parent);
    }

    /// <summary>The mesh drawn; setting it changes every patch (scenery animation frames).</summary>
    public Mesh? Mesh
    {
        get => _mesh;
        set
        {
            _mesh = value;
            foreach (MultiMesh patch in _patches)
            {
                patch.Mesh = value;
            }

            if (_extra is not null)
            {
                _extra.Mesh = value;
            }
        }
    }

    /// <summary>
    /// The number of items. Raising it past the items laid in patches gives the newcomers their
    /// own instanced mesh; like a <see cref="MultiMesh"/>'s, a new count loses the copies'
    /// places, and the caller sets them all again.
    /// </summary>
    public int InstanceCount
    {
        get => _count;
        set
        {
            _count = Math.Max(0, value);
            if (!Split)
            {
                _patches[0].InstanceCount = _count;
                return;
            }

            int extra = Math.Max(0, _count - _patchOf.Length);
            if (extra == 0 && _extra is null)
            {
                return;
            }

            if (_extra is null)
            {
                _extra = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = _mesh };
                _parent!.AddChild(new MultiMeshInstance3D { Multimesh = _extra });
            }

            _extra.InstanceCount = extra;
        }
    }

    public void SetInstanceTransform(int index, Transform3D placement)
    {
        if (!Split)
        {
            _patches[0].SetInstanceTransform(index, placement);
            return;
        }

        if (index >= _patchOf.Length)
        {
            _extra?.SetInstanceTransform(index - _patchOf.Length, placement);
            return;
        }

        int patch = _patchOf[index];
        if (IsHidden(placement))
        {
            // Hidden copies (shrunk to nothing far under the map) stay inside their patch, or its
            // box would reach down there and the patch would never be left out.
            placement = new Transform3D(placement.Basis, _anchors[patch]);
        }

        _patches[patch].SetInstanceTransform(_slotOf[index], placement);
    }

    public Transform3D GetInstanceTransform(int index)
    {
        if (!Split)
        {
            return _patches[0].GetInstanceTransform(index);
        }

        return index >= _patchOf.Length
            ? _extra!.GetInstanceTransform(index - _patchOf.Length)
            : _patches[_patchOf[index]].GetInstanceTransform(_slotOf[index]);
    }

    private static bool IsHidden(Transform3D placement) =>
        placement.Basis.X.LengthSquared() < 1e-12f && placement.Basis.Y.LengthSquared() < 1e-12f && placement.Basis.Z.LengthSquared() < 1e-12f;
}
