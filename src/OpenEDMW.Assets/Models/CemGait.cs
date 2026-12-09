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
}
