using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The marks units leave on the ground as they move: footprints behind people, tread marks
/// behind vehicles. The pictures are the game's own; they fade away after a while.
/// </summary>
public partial class TerrainView
{
    private const int MaxTracks = 800;
    private const double TrackSeconds = 14.0;
    private const float StepLength = 0.22f;
    private const float TreadLength = 0.45f;

    private const string TrackShader = @"
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;
uniform sampler2D left_foot : source_color, filter_linear_mipmap;
uniform sampler2D right_foot : source_color, filter_linear_mipmap;
uniform sampler2D tire : source_color, filter_linear_mipmap;
uniform sampler2D tank : source_color, filter_linear_mipmap;
varying float kind;
varying float fade;
void vertex() {
    kind = INSTANCE_CUSTOM.r;
    fade = INSTANCE_CUSTOM.g;
}
void fragment() {
    vec4 texel = kind < 0.5 ? texture(left_foot, UV) : kind < 1.5 ? texture(right_foot, UV) : kind < 2.5 ? texture(tire, UV) : texture(tank, UV);
    ALBEDO = texel.rgb * 0.12;
    ALPHA = texel.a * fade;
}
";

    private MultiMesh? _tracks;
    private MultiMeshInstance3D? _trackNode;
    private readonly double[] _trackBorn = new double[MaxTracks];
    private int _trackNext;
    private int _trackCount;
    private double _trackClock;
    private readonly List<(Vector2 Last, bool Right, int Kind)> _trackState = new();

    /// <summary>Makes the pool of marks for a match; nothing is drawn when the install has no footprint pictures.</summary>
    private void StartTracks()
    {
        StopTracks();
        Texture2D? left = _textureLoader?.Invoke("sfx_xleftfootprint");
        Texture2D? right = _textureLoader?.Invoke("sfx_xrightfootprint");
        if (left is null || right is null)
        {
            return;
        }

        var material = new ShaderMaterial { Shader = new Shader { Code = TrackShader } };
        material.SetShaderParameter("left_foot", left);
        material.SetShaderParameter("right_foot", right);
        material.SetShaderParameter("tire", _textureLoader?.Invoke("sfx_xtiretread") ?? left);
        material.SetShaderParameter("tank", _textureLoader?.Invoke("sfx_xtanktread") ?? left);
        var quad = new PlaneMesh { Size = Vector2.One };
        quad.SurfaceSetMaterial(0, material);
        _tracks = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            Mesh = quad,
            InstanceCount = MaxTracks,
            VisibleInstanceCount = 0,
        };
        _trackNode = new MultiMeshInstance3D
        {
            Multimesh = _tracks,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            // The marks lie all over the map; one fixed box keeps them from being culled together.
            CustomAabb = new Aabb(new Vector3(-4096f, -64f, -4096f), new Vector3(8192f, 256f, 8192f)),
        };
        _viewport.AddChild(_trackNode);
        _trackNext = 0;
        _trackCount = 0;
        _trackClock = 0.0;
        _trackState.Clear();
    }

    private void StopTracks()
    {
        _trackNode?.QueueFree();
        _trackNode = null;
        _tracks = null;
        _trackState.Clear();
    }

    /// <summary>
    /// Which marks a unit leaves, from the name of its picture as the game's files have it:
    /// people on foot ("men_") leave footprints, guns and vehicles ("gun_") leave treads.
    /// </summary>
    private static int TrackKindOf(SceneryModel model)
    {
        string name = model.TextureName;
        if (name.StartsWith("men_", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (name.StartsWith("gun_", StringComparison.OrdinalIgnoreCase))
        {
            return name.Contains("tank", StringComparison.OrdinalIgnoreCase) || name.Contains("tiger", StringComparison.OrdinalIgnoreCase) ? 3 : 2;
        }

        return -1;
    }

    /// <summary>After a simulation tick: every unit that has gone a step further leaves a mark.</summary>
    private void LeaveTracks()
    {
        if (_tracks is null || _world is null)
        {
            return;
        }

        for (int id = _trackState.Count; id < _playUnits.Count; id++)
        {
            PlayUnit added = _playUnits[id];
            _trackState.Add((added.Current, false, added.Building ? -1 : TrackKindOf(added.Group.Model)));
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            (Vector2 last, bool right, int kind) = _trackState[id];
            PlayUnit unit = _playUnits[id];
            if (kind < 0 || unit.Dead || unit.Gone || unit.FogHidden)
            {
                continue;
            }

            Vector2 gone = TileStep(last, unit.Current);
            float length = gone.Length();
            float stride = kind < 2 ? StepLength : TreadLength;
            if (length < stride)
            {
                continue;
            }

            if (length > stride * 4f)
            {
                // Placed somewhere else rather than walked there.
                _trackState[id] = (unit.Current, right, kind);
                continue;
            }

            Vector2 ahead = gone / length;
            var forward = new Vector3(ahead.X, 0f, -ahead.Y);
            Vector3 side = forward.Cross(Vector3.Up);
            float ground = GroundHeight(unit.Current.X, unit.Current.Y);
            if (ground > 0.01f)
            {
                Vector3 spot = ToWorld(unit.Current.X, unit.Current.Y, ground + 0.06f);
                Vector3 size = kind < 2 ? new Vector3(0.2f, 1f, 0.3f) : new Vector3(0.5f, 1f, stride);
                if (kind < 2)
                {
                    spot += side * (right ? 0.05f : -0.05f);
                }

                // The picture's top edge (the toes) points the way the unit goes.
                Basis turned = Basis.LookingAt(forward, Vector3.Up).Scaled(size);
                int slot = _trackNext;
                _trackNext = (_trackNext + 1) % MaxTracks;
                _trackCount = Math.Min(MaxTracks, _trackCount + 1);
                _tracks.VisibleInstanceCount = _trackCount;
                _tracks.SetInstanceTransform(slot, new Transform3D(turned, spot));
                _tracks.SetInstanceCustomData(slot, new Color(kind < 2 ? (right ? 1f : 0f) : kind, 1f, 0f, 0f));
                _trackBorn[slot] = _trackClock;
            }

            _trackState[id] = (unit.Current, !right, kind);
        }
    }

    /// <summary>Every frame: the marks grow fainter with age.</summary>
    private void FadeTracks(double delta)
    {
        if (_tracks is null || Paused)
        {
            return;
        }

        _trackClock += delta * GameSpeeds[_gameSpeed].Rate;
        for (int slot = 0; slot < _trackCount; slot++)
        {
            float left = 1f - (float)((_trackClock - _trackBorn[slot]) / TrackSeconds);
            Color data = _tracks.GetInstanceCustomData(slot);
            float fade = Mathf.Clamp(left * 1.5f, 0f, 1f);
            if (!Mathf.IsEqualApprox(data.G, fade))
            {
                _tracks.SetInstanceCustomData(slot, new Color(data.R, fade, 0f, 0f));
            }
        }
    }
}
