using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Parts of a model that move by themselves, read from the part's name the way the game's
/// program reads it (its RTSOrbital and RTSTread classes):
/// "orbital_cw_350_01" turns about its own upright axis at 350 degrees a second (clockwise;
/// "orbital_ccw_" the other way): propellers, windmill sails, clock hands, mine wheels, radar;
/// "scroll_0.4" slides its texture along V by 0.4 of the texture a second: fountains, conveyor
/// belts, the rice paddies' water, rain;
/// "tread_0.90" slides its texture the same way, but only as the unit drives: the tracks of a
/// tank roll with the ground covered.
/// Turning and flowing parts move in the object shader by the clock, so buildings and scenery
/// drawn many at a time move with no work per frame; a tread's slide is a per-unit amount, so a
/// tank's tread parts draw with one of <see cref="TreadPhases"/> shared copies of their materials.
/// </summary>
public partial class TerrainView
{
    /// <summary>Steps a tread's texture slide is shown in, over one texture height (a Sherman at full speed slides about 0.7 of it a second).</summary>
    private const int TreadPhases = 64;

    /// <summary>
    /// How fast an "orbital" part spins, in radians a second, signed by its direction, as the
    /// game's program reads the name: "orbital_cw_" (a negative turn) or "orbital_ccw_", then the
    /// speed in degrees a second, up to the name's last underscore ("orbital_cw_350_01": 350
    /// degrees a second, clockwise). A name with no number there, or with another start
    /// ("orbital_{cw}_360_1", a battleship's), does not spin.
    /// </summary>
    internal static float OrbitalSpin(string name)
    {
        const string Clockwise = "orbital_cw_";
        const string Counter = "orbital_ccw_";
        bool counter;
        int start;
        if (name.StartsWith(Clockwise, StringComparison.OrdinalIgnoreCase))
        {
            counter = false;
            start = Clockwise.Length;
        }
        else if (name.StartsWith(Counter, StringComparison.OrdinalIgnoreCase))
        {
            counter = true;
            start = Counter.Length;
        }
        else
        {
            return 0f;
        }

        int last = name.LastIndexOf('_');
        if (last - start <= 0)
        {
            return 0f;
        }

        float degrees = MathF.Abs(LeadingNumber(name.AsSpan(start, last - start)));
        return (counter ? 1f : -1f) * degrees * (MathF.PI / 180f);
    }

    /// <summary>How fast a "scroll_" part's texture slides, in texture heights a second (the number after the name's last underscore); 0 for other parts.</summary>
    internal static float ScrollSpeed(string name) => SlideNumber(name, "scroll_");

    /// <summary>How far a "tread_" part's texture slides for each model unit the unit drives (the number after the name's last underscore); 0 for other parts.</summary>
    internal static float TreadSpeed(string name) => SlideNumber(name, "tread_");

    private static float SlideNumber(string name, string start)
    {
        if (!name.StartsWith(start, StringComparison.OrdinalIgnoreCase))
        {
            return 0f;
        }

        int last = name.LastIndexOf('_');
        return last >= 0 && last + 1 < name.Length ? LeadingNumber(name.AsSpan(last + 1)) : 0f;
    }

    /// <summary>The number a text starts with, as C's "%f" reads it (".35", "0.35 ", "02"); 0 when it starts with none.</summary>
    internal static float LeadingNumber(ReadOnlySpan<char> text)
    {
        text = text.TrimStart();
        for (int end = text.Length; end > 0; end--)
        {
            ReadOnlySpan<char> head = text[..end];
            if (char.IsAsciiDigit(head[^1]) || head[^1] == '.')
            {
                if (float.TryParse(head, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value))
                {
                    return value;
                }
            }
        }

        return 0f;
    }

    private readonly Dictionary<(ulong Material, float Spin, float Scroll), ShaderMaterial> _partMotionMaterials = new();

    /// <summary>
    /// The material a part's surface draws with: for a part that turns or flows by itself, a
    /// shared copy of the plain material that does; the plain material for every other part.
    /// </summary>
    private ShaderMaterial PartMotionMaterial(ShaderMaterial material, float spin, float scroll)
    {
        if (spin == 0f && scroll == 0f)
        {
            return material;
        }

        var key = (material.GetInstanceId(), spin, scroll);
        if (!_partMotionMaterials.TryGetValue(key, out ShaderMaterial? moving))
        {
            moving = (ShaderMaterial)material.Duplicate();
            moving.SetShaderParameter("spin_speed", spin);
            moving.SetShaderParameter("uv_scroll_speed", scroll);
            _partMotionMaterials[key] = moving;
        }

        return moving;
    }

    private readonly Dictionary<(ulong Material, int Phase), ShaderMaterial> _treadVariants = new();

    /// <summary>A copy of a material with its texture slid <paramref name="phase"/> steps of <see cref="TreadPhases"/> along V; the material itself for step 0.</summary>
    private Material TreadVariant(Material material, int phase)
    {
        if (phase <= 0 || material is not ShaderMaterial shader || shader.Shader != _objectShader)
        {
            return material;
        }

        var key = (material.GetInstanceId(), phase);
        if (!_treadVariants.TryGetValue(key, out ShaderMaterial? variant))
        {
            variant = (ShaderMaterial)shader.Duplicate();
            variant.SetShaderParameter("uv_scroll", (float)phase / TreadPhases);
            _treadVariants[key] = variant;
        }

        return variant;
    }

    /// <summary>The step of its slide a tread part shows, for the ground its unit has covered.</summary>
    private static int TreadPhase(double roll, float speed)
    {
        double slide = roll * speed;
        slide -= Math.Floor(slide);
        return Math.Clamp((int)(slide * TreadPhases), 0, TreadPhases - 1);
    }

    /// <summary>
    /// Rolls a tank's treads on by the ground it covered this frame. The game's program slides a
    /// tread by its named speed times the unit's speed over its model's scale (so in model units),
    /// and not at all below a twentieth of its full speed.
    /// </summary>
    private static void RollTreads(PlayUnit unit, float covered, double delta)
    {
        if (unit.Group.TreadSpeeds is null || delta <= 0)
        {
            return;
        }

        float pace = covered / (float)TickSeconds;
        if (pace < 0.05f * WalkSpeed(unit.Group.Model) || pace <= 0f)
        {
            return;
        }

        unit.TreadRoll += covered * (delta / TickSeconds) / Math.Max(0.01f, unit.Group.Scale);
    }

    /// <summary>Below this share of its top speed (or of its fastest turn) a vehicle's wheels stand still (0x7f6c38 in the game's program).</summary>
    private const float WheelRollFloor = 0.1f;

    /// <summary>
    /// A wheel's radius in model units, measured the way the game's program does it (RTSWheel,
    /// 0x72299a): its first frame's box, carried through its own and its parents' placements into
    /// the model's root, and half of that box's length along the model's forward axis (Y). The
    /// Panzer IV's road wheels come to 0.133, a Korean field cannon's 0.25 to 0.27.
    /// </summary>
    private static float WheelRadius(OpenEDMW.Assets.Models.CemModel model, System.Numerics.Matrix4x4 chain)
    {
        if (model.Frames.Count == 0)
        {
            return 0f;
        }

        System.Numerics.Vector3 low = model.Frames[0].BoundsMin;
        System.Numerics.Vector3 high = model.Frames[0].BoundsMax;
        float least = float.MaxValue;
        float most = float.MinValue;
        for (int corner = 0; corner < 8; corner++)
        {
            var point = new System.Numerics.Vector3(
                (corner & 1) != 0 ? high.X : low.X,
                (corner & 2) != 0 ? high.Y : low.Y,
                (corner & 4) != 0 ? high.Z : low.Z);
            float along = System.Numerics.Vector3.Transform(point, chain).Y;
            least = MathF.Min(least, along);
            most = MathF.Max(most, along);
        }

        return 0.5f * (most - least);
    }

    /// <summary>
    /// Rolls a vehicle's wheels on, as the game's program does (0x6bfbda): by the ground covered,
    /// or, while it swings round on the spot, as if it drove at its top speed times the share of
    /// its fastest turn it is turning at; not at all below a tenth of both. Each wheel then turns
    /// by that roll over its own radius (see <see cref="WheelTurn"/>).
    /// </summary>
    private void RollWheels(PlayUnit unit, float covered, float turned, double delta)
    {
        if (unit.Group.WheelRadii is null || delta <= 0)
        {
            return;
        }

        SceneryModel model = unit.Group.Model;
        float top = WalkSpeed(model);
        if (top <= 0f)
        {
            return;
        }

        double ground = covered * (delta / TickSeconds);
        float pace = (float)(ground / delta) / top;
        float fastestTurn = model.TurnRate * (Rules.Variant == GameVariant.Action ? SimWorld.ActionTurnFactor : 1);
        float swing = fastestTurn > 0.05f ? MathF.Min(1f, MathF.Abs(turned) / (float)delta / fastestTurn) : 0f;
        if (MathF.Max(pace, swing) < WheelRollFloor)
        {
            return;
        }

        unit.WheelRoll += Math.Max(ground, top * swing * delta) / Math.Max(0.01f, unit.Group.Scale);
    }

    /// <summary>How far one wheel part of a unit has turned, in radians: its roll over its radius.</summary>
    private static float WheelTurn(PlayUnit unit, int part)
    {
        float[]? radii = unit.Group.WheelRadii;
        if (radii is null || part >= radii.Length || radii[part] < 1e-4f)
        {
            return 0f;
        }

        return (float)Math.IEEERemainder(unit.WheelRoll / radii[part], Math.Tau);
    }

    /// <summary>Shows each tread part of a unit at the step of its slide, when that changed.</summary>
    private void ShowTreads(PlayUnit unit)
    {
        float[]? speeds = unit.Group.TreadSpeeds;
        if (speeds is null)
        {
            return;
        }

        int count = Math.Min(Math.Min(unit.NodeInstances.Count, unit.ShownParts.Count), speeds.Length);
        if (unit.TreadPhases is null || unit.TreadPhases.Length < speeds.Length)
        {
            unit.TreadPhases = new int[speeds.Length];
            Array.Fill(unit.TreadPhases, -1);
        }

        for (int i = 0; i < count; i++)
        {
            if (speeds[i] == 0f)
            {
                continue;
            }

            int phase = TreadPhase(unit.TreadRoll, speeds[i]);
            if (unit.TreadPhases[i] == phase)
            {
                continue;
            }

            unit.TreadPhases[i] = phase;
            Rid[] row = DrawOf(unit.ShownParts[i].Mesh).TreadRow(this, unit.ShownStep, unit.ShownSteps > 0 ? unit.ShownSteps : BlendSteps, phase);
            for (int surface = 0; surface < row.Length; surface++)
            {
                RenderingServer.InstanceSetSurfaceOverrideMaterial(unit.NodeInstances[i], surface, row[surface]);
            }
        }
    }
}
