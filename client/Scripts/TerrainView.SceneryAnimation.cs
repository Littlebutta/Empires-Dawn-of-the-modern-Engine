using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Scenery that moves on its own: the schools of fish in the sea play their swimming loop (the
/// tuna's unit file gives a 50-frame cycle), as in the original. All copies of a kind share the
/// frame, since they are drawn together; a paused match holds them still.
/// </summary>
public partial class TerrainView
{
    private readonly List<(PlacedGroup Group, double Time)> _animatedScenery = new();
    private int _animatedSceneryCount = -1;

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
            int frame = model.Walk.FirstFrame + (int)(time / cycle * frames) % frames;
            List<(ArrayMesh Mesh, Transform3D Local)> meshes = FrameMeshes(group, frame);
            for (int part = 0; part < group.Parts.Count && part < meshes.Count; part++)
            {
                if (group.Parts[part].Instances.Mesh != meshes[part].Mesh)
                {
                    group.Parts[part].Instances.Mesh = meshes[part].Mesh;
                }
            }
        }
    }

    /// <summary>Fish and other creatures placed as scenery that have a swimming loop of their own.</summary>
    private static bool IsSwimmingScenery(SceneryModel model) =>
        model.Name.Contains("Fish", StringComparison.OrdinalIgnoreCase) || model.Name.Contains("Whale", StringComparison.OrdinalIgnoreCase);
}
