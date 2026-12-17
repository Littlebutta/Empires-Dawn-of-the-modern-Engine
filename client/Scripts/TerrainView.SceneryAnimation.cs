using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Scenery that moves on its own: the schools of fish in the sea play their swimming loop (the
/// tuna's unit file gives a 50-frame cycle), as in the original. All copies of a kind share the
/// frame, since they are drawn together, and glide between keyframes; a paused match holds them still.
/// </summary>
public partial class TerrainView
{
    private readonly List<(PlacedGroup Group, double Time)> _animatedScenery = new();
    private int _animatedSceneryCount = -1;

    /// <summary>Each swimming mesh's own material, kept while a blended copy is shown in its place.</summary>
    private readonly Dictionary<(ulong Mesh, int Surface), Material?> _sceneryMaterials = new();

    private void StepSceneryAnimations(double delta)
    {
        if (_placedGroups.Count != _animatedSceneryCount)
        {
            // The objects were placed anew: find the scenery that swims.
            _animatedSceneryCount = _placedGroups.Count;
            _animatedScenery.Clear();
            foreach (PlacedGroup group in _placedGroups)
            {
                if (group.Items.Count > 0 && !group.Items[0].IsUnit && IsSwimmingScenery(group.Model) && IsUsable(group.Model.Walk, group.Model))
                {
                    _animatedScenery.Add((group, 0.0));
                }
            }
        }

        for (int i = 0; i < _animatedScenery.Count; i++)
        {
            (PlacedGroup group, double time) = _animatedScenery[i];
            time += delta;
            SceneryModel model = group.Model;
            int frames = Math.Max(1, model.Walk.FrameCount);
            double cycle = frames * Math.Max(1, model.Walk.MillisecondsPerFrame) / 1000.0;
            time %= cycle;
            _animatedScenery[i] = (group, time);
            // The pose between two keyframes, as for units, so the school glides instead of
            // jumping from frame to frame.
            double position = time / cycle * frames;
            int step = (int)position % frames;
            int frame = model.Walk.FirstFrame + step;
            int next = model.Walk.FirstFrame + ((step + 1) % frames);
            int blendStep = Math.Clamp((int)Math.Round((position - (int)position) * BlendSteps), 0, BlendSteps);
            List<(ArrayMesh Mesh, Transform3D Local)> meshes = FrameMeshes(group, frame, next == frame ? -1 : next);
            for (int part = 0; part < group.Parts.Count && part < meshes.Count; part++)
            {
                ArrayMesh mesh = meshes[part].Mesh;
                if (group.Parts[part].Instances.Mesh != mesh)
                {
                    group.Parts[part].Instances.Mesh = mesh;
                }

                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                {
                    var key = (mesh.GetInstanceId(), surface);
                    if (!_sceneryMaterials.TryGetValue(key, out Material? plain))
                    {
                        plain = mesh.SurfaceGetMaterial(surface);
                        _sceneryMaterials[key] = plain;
                    }

                    if (plain is not null)
                    {
                        Material shown = blendStep == 0 ? plain : BlendVariant(plain, blendStep, BlendSteps);
                        if (mesh.SurfaceGetMaterial(surface) != shown)
                        {
                            mesh.SurfaceSetMaterial(surface, shown);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Fish and other creatures placed as scenery that have a swimming loop of their own.</summary>
    private static bool IsSwimmingScenery(SceneryModel model) =>
        model.Name.Contains("Fish", StringComparison.OrdinalIgnoreCase) || model.Name.Contains("Whale", StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns the camera to the first map object whose name holds the text. False when there is none.</summary>
    public bool FocusOnObject(string name, float distance)
    {
        foreach (PlacedGroup group in _placedGroups)
        {
            if (group.Items.Count > 0 && group.Model.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                FocusOn(group.Items[0].X, group.Items[0].Y, distance, null, null);
                return true;
            }
        }

        return false;
    }
}
