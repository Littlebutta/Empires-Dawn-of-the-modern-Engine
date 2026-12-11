using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Models;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// An airport levels the ground under it when it is placed, so its airstrip lies flat on the
/// ground instead of cutting into a slope; the ground around it slopes back to the land.
/// </summary>
public partial class TerrainView
{
    /// <summary>How far past the building's edge the ground eases back to its old height, in tiles.</summary>
    private const float LevelEase = 2f;

    /// <summary>Building types that level the ground under them (airports).</summary>
    private readonly HashSet<int> _levelledTypes = new();

    /// <summary>Texture layer of each terrain id, kept from loading so the ground can be rebuilt.</summary>
    private Dictionary<byte, int>? _layerOfId;

    /// <summary>
    /// Flattens the ground under the whole model of a building (an airport's hangar and its long
    /// strip) to the average height there, eases it back to the land around, and rebuilds the
    /// ground mesh.
    /// </summary>
    private void LevelGroundUnder(Vector2 centre, CemModel model, float scale)
    {
        if (_terrain is null || _layerOfId is null)
        {
            return;
        }

        var low = new Vector2(float.MaxValue, float.MaxValue);
        var high = new Vector2(float.MinValue, float.MinValue);
        ModelBounds(model, System.Numerics.Vector3.Zero, ref low, ref high);
        if (low.X > high.X)
        {
            return;
        }

        // Model X runs along columns and model Y along rows (see ToGodot and ToWorld).
        float left = centre.X + (low.X * scale);
        float right = centre.X + (high.X * scale);
        float top = centre.Y + (low.Y * scale);
        float bottom = centre.Y + (high.Y * scale);
        var middle = new Vector2((left + right) / 2f, (top + bottom) / 2f);
        float halfX = (right - left) / 2f;
        float halfY = (bottom - top) / 2f;
        centre = middle;
        int fromX = (int)MathF.Floor(centre.X - halfX - LevelEase);
        int toX = (int)MathF.Ceiling(centre.X + halfX + LevelEase);
        int fromY = (int)MathF.Floor(centre.Y - halfY - LevelEase);
        int toY = (int)MathF.Ceiling(centre.Y + halfY + LevelEase);

        float sum = 0f;
        int count = 0;
        for (int row = fromY; row <= toY; row++)
        {
            for (int column = fromX; column <= toX; column++)
            {
                if (_terrain.HasPoint(column, row) && MathF.Abs(column - centre.X) <= halfX && MathF.Abs(row - centre.Y) <= halfY)
                {
                    sum += _terrain.GetHeight(column, row);
                    count++;
                }
            }
        }

        if (count == 0)
        {
            return;
        }

        float level = Math.Max(sum / count, 0.05f);
        for (int row = fromY; row <= toY; row++)
        {
            for (int column = fromX; column <= toX; column++)
            {
                if (!_terrain.HasPoint(column, row))
                {
                    continue;
                }

                // Distance outside the building's rectangle: 0 inside, easing to the old ground by LevelEase.
                float outX = Math.Max(0f, MathF.Abs(column - centre.X) - halfX);
                float outY = Math.Max(0f, MathF.Abs(row - centre.Y) - halfY);
                float outside = MathF.Sqrt((outX * outX) + (outY * outY));
                float keep = Math.Clamp(outside / LevelEase, 0f, 1f);
                keep = keep * keep * (3f - (2f * keep));
                float old = _terrain.GetHeight(column, row);
                _terrain.SetHeight(column, row, Mathf.Lerp(level, old, keep));
            }
        }

        GD.Print($"Levelled ground for a building at {centre} to {level:0.00} over {count} points ({right - left:0.0} by {bottom - top:0.0} tiles)");
        _ground.Mesh = BuildMesh(_terrain, _layerOfId, out _, out _);
    }

    /// <summary>How far to move a model, in tiles, so the middle of its outline sits on its position.</summary>
    private static Vector2 ModelCentreOffset(SceneryModel model)
    {
        if (model.Model.Frames.Count == 0)
        {
            return Vector2.Zero;
        }

        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        System.Numerics.Vector3 min = model.Model.Frames[0].BoundsMin;
        System.Numerics.Vector3 max = model.Model.Frames[0].BoundsMax;

        // Model X runs along columns and model Y along rows.
        return new Vector2(-(min.X + max.X) / 2f * scale, -(min.Y + max.Y) / 2f * scale);
    }

    /// <summary>True when the hangar sits at the low-row end of an airport model and the strip runs toward higher rows.</summary>
    private const bool HangarAtLowEnd = true;

    /// <summary>
    /// Tells the simulation where an airport's runway lies: along the long side of the model, from
    /// just off the hangar to near the strip's far end, in tiles from the building's centre.
    /// </summary>
    private static void DefineRunway(SimWorld world, int typeId, SceneryModel model)
    {
        if (model.Model.Frames.Count == 0)
        {
            world.DefineAirbase(typeId);
            return;
        }

        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        System.Numerics.Vector3 min = model.Model.Frames[0].BoundsMin * scale;
        System.Numerics.Vector3 max = model.Model.Frames[0].BoundsMax * scale;
        float lengthX = max.X - min.X;
        float lengthY = max.Y - min.Y;
        bool alongRows = lengthY >= lengthX;
        float half = (alongRows ? lengthY : lengthX) / 2f;
        if (half < 1.5f)
        {
            world.DefineAirbase(typeId);
            return;
        }

        // The building stands at the model's middle (see ModelCentreOffset).
        float sign = HangarAtLowEnd ? 1f : -1f;
        float from = -sign * Math.Max(0.5f, half - 1.5f);
        float to = sign * Math.Max(1f, half - 0.5f);
        FixVector2 Point(float along) => alongRows
            ? new FixVector2(Fix64.Zero, Fix64.FromFloatData(along))
            : new FixVector2(Fix64.FromFloatData(along), Fix64.Zero);
        world.DefineAirbase(typeId, Point(from), Point(to));
    }

    /// <summary>The ground plan of a model and its parts (first frame), in model units.</summary>
    private static void ModelBounds(CemModel model, System.Numerics.Vector3 offset, ref Vector2 low, ref Vector2 high)
    {
        if (model.Frames.Count == 0)
        {
            return;
        }

        System.Numerics.Matrix4x4 place = model.Frames[0].Transform;
        var at = offset + new System.Numerics.Vector3(place.M14, place.M24, place.M34);
        foreach (System.Numerics.Vector3 point in model.Points)
        {
            low = new Vector2(Math.Min(low.X, at.X + point.X), Math.Min(low.Y, at.Y + point.Y));
            high = new Vector2(Math.Max(high.X, at.X + point.X), Math.Max(high.Y, at.Y + point.Y));
        }

        foreach (CemModel child in model.Children)
        {
            ModelBounds(child, at, ref low, ref high);
        }
    }
}
