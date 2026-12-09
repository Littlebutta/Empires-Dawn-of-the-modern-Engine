using System.Numerics;
using OpenEDMW.Assets.Database;

namespace OpenEDMW.Assets.Models;

/// <summary>Measures how far a model's walk cycle carries it, so that legs and ground speed can agree.</summary>
public static class CemGait
{
    /// <summary>
    /// The distance one loop of a walk cycle covers, in model units (multiply by the model scale).
    /// Feet that stay on the ground from one frame to the next slide backwards in the model; the
    /// sum of those slides over the loop is the stride. Returns 0 when it cannot be measured, for
    /// example for wheels, ships or a range the model does not have.
    /// </summary>
    public static float MeasureStride(CemModel model, AnimationRange walk)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!walk.IsValid || walk.LastFrame >= model.Frames.Count || walk.FrameCount < 2)
        {
            return 0f;
        }

        float lowest = float.MaxValue;
        float highest = float.MinValue;
        for (int frame = walk.FirstFrame; frame <= walk.LastFrame; frame++)
        {
            for (int vertex = 0; vertex < model.VertexCount; vertex++)
            {
                float z = model.GetPosition(frame, vertex).Z;
                lowest = MathF.Min(lowest, z);
                highest = MathF.Max(highest, z);
            }
        }

        float contact = lowest + ((highest - lowest) * 0.04f);
        float stride = 0f;
        var slides = new List<float>();
        for (int frame = walk.FirstFrame; frame <= walk.LastFrame; frame++)
        {
            int next = frame == walk.LastFrame ? walk.FirstFrame : frame + 1;
            slides.Clear();
            for (int vertex = 0; vertex < model.VertexCount; vertex++)
            {
                Vector3 from = model.GetPosition(frame, vertex);
                Vector3 to = model.GetPosition(next, vertex);
                if (from.Z < contact && to.Z < contact)
                {
                    // Models face +Y, so a planted foot moves toward -Y.
                    slides.Add(from.Y - to.Y);
                }
            }

            if (slides.Count > 0)
            {
                slides.Sort();
                stride += MathF.Max(0f, slides[slides.Count * 3 / 4]);
            }
        }

        return stride;
    }

    /// <summary>
    /// Radius, in model units, of the ground a model stands on: the horizontal distance from the
    /// model's origin that holds nine tenths of the points in the lowest fifth of its first frame.
    /// Outliers such as a tool tip or the bounds markers in a corner are left out that way.
    /// Returns 0 for a model without frames or points.
    /// </summary>
    public static float MeasureFootprint(CemModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Frames.Count == 0 || model.VertexCount == 0)
        {
            return 0f;
        }

        float lowest = float.MaxValue;
        float highest = float.MinValue;
        for (int vertex = 0; vertex < model.VertexCount; vertex++)
        {
            float z = model.GetPosition(0, vertex).Z;
            lowest = MathF.Min(lowest, z);
            highest = MathF.Max(highest, z);
        }

        float limit = lowest + ((highest - lowest) * 0.2f);
        var distances = new List<float>();
        for (int vertex = 0; vertex < model.VertexCount; vertex++)
        {
            Vector3 point = model.GetPosition(0, vertex);
            if (point.Z <= limit)
            {
                distances.Add(MathF.Sqrt((point.X * point.X) + (point.Y * point.Y)));
            }
        }

        if (distances.Count == 0)
        {
            return 0f;
        }

        distances.Sort();
        return distances[Math.Min(distances.Count - 1, (int)(distances.Count * 0.9f))];
    }
}
