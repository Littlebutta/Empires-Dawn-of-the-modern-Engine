using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The rain of a land storm (China's Monsoon, the thunderstorms): one sheet of the game's own
/// droplet picture ("sfx_xRain_Dropplets", the one its high rain effect lets fall) that falls
/// evenly over the whole area the storm covers. It was a dozen copies of the game's rain effect
/// set on two rings, each a column of drops, which read as small clusters of storms rather than
/// one (Devin, 2026-12-23).
/// </summary>
public partial class TerrainView
{
    /// <summary>The game's picture of falling drops.</summary>
    private const string StormDropPicture = "sfx_xRain_Dropplets";

    /// <summary>How high above the ground the rain starts, in tiles (the game's high rain starts four tiles up).</summary>
    private const float StormRainHeight = 4.5f;

    /// <summary>How fast the drops fall, in tiles a second.</summary>
    private const float StormRainSpeed = 6f;

    /// <summary>Pictures of drops in the air at once for each tile under the storm.</summary>
    private const float StormDropsPerTile = 0.9f;

    /// <summary>
    /// How big each picture of drops is drawn, in tiles. The game draws it three quarters of a
    /// tile, a column of them under each rain emitter; spread thin over a whole storm, its fine
    /// streaks (about 25 on a 128-pixel picture) are drawn larger so they can be seen.
    /// </summary>
    private const float StormDropSize = 2.2f;

    /// <summary>Seconds the rain takes to stop falling once a storm is over (the last drops reach the ground).</summary>
    private const float StormRainStop = 1.5f;

    /// <summary>The rain of each land storm, and when it stopped (NaN while it rains).</summary>
    private readonly Dictionary<(Vector2 Centre, int Until), (CpuParticles3D Node, float Stopped)> _stormSheets = new();

    private StandardMaterial3D? _stormDropMaterial;

    /// <summary>Lets rain fall over the whole of a land storm, evenly, from a few tiles up.</summary>
    private void StartStormRain((Vector2 Centre, int Until) key, Vector3 middle, float reach)
    {
        if (_stormSheets.ContainsKey(key) || StormDropMaterial() is not { } material)
        {
            return;
        }

        float radius = reach * GridSpacing;
        float height = StormRainHeight * GridSpacing;
        float fall = height / (StormRainSpeed * GridSpacing);
        int drops = Math.Clamp((int)(Mathf.Pi * reach * reach * StormDropsPerTile), 40, 2000);
        var fade = new Gradient();
        fade.SetColor(0, new Color(0.85f, 0.87f, 0.95f, 0f));
        fade.SetColor(1, new Color(0.6f, 0.63f, 0.75f, 0f));
        fade.AddPoint(0.15f, new Color(0.85f, 0.87f, 0.95f, 1f));
        fade.AddPoint(0.85f, new Color(0.7f, 0.72f, 0.82f, 1f));
        EnsureEffectRoot();
        var rain = new CpuParticles3D
        {
            Name = "StormRain",
            Position = middle + new Vector3(0f, height, 0f),
            Amount = drops,
            Lifetime = fall,
            LocalCoords = false,
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Ring,
            EmissionRingAxis = Vector3.Up,
            EmissionRingRadius = radius,
            EmissionRingInnerRadius = 0f,
            EmissionRingHeight = 0.6f * GridSpacing,
            Direction = Vector3.Down,
            Spread = 3f,
            Gravity = Vector3.Zero,
            InitialVelocityMin = StormRainSpeed * GridSpacing * 0.9f,
            InitialVelocityMax = StormRainSpeed * GridSpacing * 1.1f,
            ScaleAmountMin = 0.8f,
            ScaleAmountMax = 1.2f,
            ColorRamp = fade,
            Mesh = new QuadMesh { Size = new Vector2(StormDropSize, StormDropSize) * GridSpacing, Material = material },
            VisibilityAabb = new Aabb(new Vector3(-radius, -height - GridSpacing, -radius), new Vector3(2f * radius, height + (2f * GridSpacing), 2f * radius)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _effectRoot!.AddChild(rain);
        _stormSheets[key] = (rain, float.NaN);
    }

    /// <summary>The picture of drops (white streaks in its alpha), laid over what is behind it, facing the camera upright.</summary>
    private StandardMaterial3D? StormDropMaterial()
    {
        if (_stormDropMaterial is not null)
        {
            return _stormDropMaterial;
        }

        if (_textureLoader?.Invoke(StormDropPicture) is not { } picture)
        {
            return null;
        }

        _stormDropMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Mix,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.FixedY,
            BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true,
            AlbedoTexture = picture,
            TextureRepeat = false,
        };
        return _stormDropMaterial;
    }

    /// <summary>Stops a storm's rain; the drops in the air still fall, then it is gone.</summary>
    private void StopStormRain((Vector2 Centre, int Until) key)
    {
        if (_stormSheets.TryGetValue(key, out (CpuParticles3D Node, float Stopped) sheet) && float.IsNaN(sheet.Stopped))
        {
            sheet.Node.Emitting = false;
            _stormSheets[key] = (sheet.Node, _effectClock);
        }
    }

    /// <summary>
    /// Keeps the rain in step with the match: it waits while the match is paused, is hidden where
    /// the person has not explored, and is taken away once its last drops have fallen.
    /// </summary>
    private void StepStormRain()
    {
        if (_stormSheets.Count == 0)
        {
            return;
        }

        List<(Vector2, int)>? gone = null;
        foreach (((Vector2 Centre, int Until) key, (CpuParticles3D node, float stopped)) in _stormSheets)
        {
            if (!float.IsNaN(stopped) && _effectClock - stopped > StormRainStop)
            {
                (gone ??= new List<(Vector2, int)>()).Add(key);
                continue;
            }

            node.SpeedScale = Paused ? 0.0 : 1.0;
            node.Visible = _humanPlayer < 0 || _world is null || _world.IsTileExplored(_humanPlayer, (int)key.Centre.X, (int)key.Centre.Y);
        }

        if (gone is not null)
        {
            foreach ((Vector2, int) key in gone)
            {
                _stormSheets[key].Node.QueueFree();
                _stormSheets.Remove(key);
            }
        }
    }

    /// <summary>Takes away every storm's rain (a new match).</summary>
    private void ClearStormRain()
    {
        foreach ((CpuParticles3D node, _) in _stormSheets.Values)
        {
            node.QueueFree();
        }

        _stormSheets.Clear();
    }
}
