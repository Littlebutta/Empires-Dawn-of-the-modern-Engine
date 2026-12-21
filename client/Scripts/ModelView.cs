using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Models;

namespace OpenEDMW.Client;

/// <summary>
/// 3D preview of a game model with Forward+ lighting, sun shadows, an orbit camera and
/// per-vertex animation playback. Purely a visual tool: nothing here feeds the simulation.
/// </summary>
public partial class ModelView : VBoxContainer
{
    private const double PlaybackFramesPerSecond = 15.0;

    internal const string ModelShaderCode = @"
shader_type spatial;
render_mode cull_back;

uniform sampler2D albedo_texture : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
// HD relief: a normal map made from the (enlarged) texture itself; hd_relief is 0 in the original look.
uniform sampler2D normal_texture : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normal = false;
global uniform float hd_relief;
uniform vec3 team_color : source_color = vec3(0.1, 0.3, 0.9);
uniform bool has_texture = false;
// 0: plain texture, 1: texture alpha marks team-coloured areas, 2: tint the whole surface, 3: alpha cut-out, 4: tint and cut-out
uniform int mode = 0;
// Parts that move by themselves, as the game's program reads their names: an ""orbital"" part turns
// about its own upright axis (radians a second); a ""scroll"" part slides its texture along V
// (texture heights a second); a tank's ""tread"" slides it by a set amount (uv_scroll, per material
// copy, as the tank drives).
uniform float spin_speed = 0.0;
uniform float uv_scroll_speed = 0.0;
uniform float uv_scroll = 0.0;
// How far to move from this keyframe toward the next one (stored in CUSTOM0 and CUSTOM1).
instance uniform float frame_blend = 0.0;

void vertex() {
    UV.y += uv_scroll + fract(uv_scroll_speed * TIME);
    if (frame_blend > 0.0) {
        VERTEX = mix(VERTEX, CUSTOM0.xyz, frame_blend);
        NORMAL = normalize(mix(NORMAL, CUSTOM1.xyz, frame_blend));
    }
    if (spin_speed != 0.0) {
        float turn = mod(spin_speed * TIME, 6.28318530718);
        mat3 spin = mat3(vec3(cos(turn), 0.0, -sin(turn)), vec3(0.0, 1.0, 0.0), vec3(sin(turn), 0.0, cos(turn)));
        VERTEX = spin * VERTEX;
        NORMAL = spin * NORMAL;
    }
}

void fragment() {
    vec4 texel = has_texture ? texture(albedo_texture, UV) : vec4(0.72, 0.72, 0.72, 1.0);
    vec3 colour = texel.rgb;
    if (mode == 1) {
        colour = mix(team_color, texel.rgb, texel.a);
    } else if (mode == 2) {
        colour = has_texture ? texel.rgb * mix(vec3(1.0), team_color * 1.8, 0.85) : team_color;
    } else if (mode == 4) {
        colour = texel.rgb * mix(vec3(1.0), team_color * 1.8, 0.85);
        ALPHA = texel.a;
        ALPHA_SCISSOR_THRESHOLD = 0.5;
    } else if (mode == 3) {
        ALPHA = texel.a;
        ALPHA_SCISSOR_THRESHOLD = 0.5;
    }
    ALBEDO = colour;
    if (has_normal && hd_relief > 0.0) {
        NORMAL_MAP = texture(normal_texture, UV).rgb;
        NORMAL_MAP_DEPTH = hd_relief;
    }
    ROUGHNESS = 0.85;
    METALLIC = 0.0;
}
";

    private readonly List<ModelPart> _parts = new();
    private readonly Shader _shader = new() { Code = ModelShaderCode };

    private SubViewportContainer _container = null!;
    private SubViewport _viewport = null!;
    private Camera3D _camera = null!;
    private Node3D _modelRoot = null!;
    private MeshInstance3D _ground = null!;
    private HSlider _frameSlider = null!;
    private Label _frameLabel = null!;
    private CheckButton _playButton = null!;
    private SpinBox _lodBox = null!;
    private ColorPickerButton _teamColor = null!;
    private Label _infoLabel = null!;

    private CemModel? _model;
    private Func<string, Texture2D?>? _textureLoader;
    private string _fallbackTextureName = string.Empty;
    private int _frame;
    private int _lod;
    private double _frameTime;
    private float _yaw = 0.6f;
    private float _pitch = 0.45f;
    private float _distance = 4f;
    private Vector3 _target = Vector3.Zero;

    /// <summary>The viewport that renders the model, for screenshots.</summary>
    public SubViewport Viewport => _viewport;

    public override void _Ready()
    {
        _container = new SubViewportContainer
        {
            Stretch = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Stop,
        };
        _container.GuiInput += OnViewportInput;
        AddChild(_container);

        _viewport = new SubViewport
        {
            OwnWorld3D = true,
            Msaa3D = Godot.Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            HandleInputLocally = false,
        };
        _container.AddChild(_viewport);

        BuildScene();
        BuildControls();
        UpdateCamera();
    }

    public override void _Process(double delta)
    {
        // Preview playback only; the simulation never runs from a frame callback.
        if (_model is null || !_playButton.ButtonPressed || _model.Frames.Count < 2)
        {
            return;
        }

        _frameTime += delta;
        double step = 1.0 / PlaybackFramesPerSecond;
        if (_frameTime < step)
        {
            return;
        }

        int advance = (int)(_frameTime / step);
        _frameTime -= advance * step;
        _frameSlider.Value = (_frame + advance) % _model.Frames.Count;
    }

    /// <summary>
    /// Shows a model. <paramref name="textureLoader"/> resolves a texture by name (no folder or
    /// extension) and returns null when the game data has no such texture.
    /// </summary>
    public void ShowModel(CemModel model, string fallbackTextureName, Func<string, Texture2D?> textureLoader)
    {
        ClearModel();
        _model = model;
        _textureLoader = textureLoader;
        _fallbackTextureName = fallbackTextureName;
        _frame = 0;
        _lod = 0;
        _frameTime = 0;

        AddParts(model, _modelRoot, inheritedTexture: null);

        _frameSlider.MaxValue = Math.Max(0, model.Frames.Count - 1);
        _frameSlider.SetValueNoSignal(0);
        _frameSlider.Editable = model.Frames.Count > 1;
        _playButton.Disabled = model.Frames.Count < 2;
        _playButton.SetPressedNoSignal(model.Frames.Count > 1);
        _lodBox.MaxValue = Math.Max(0, model.LodTriangles.Count - 1);
        _lodBox.SetValueNoSignal(0);

        Rebuild();
        FrameCamera();
    }

    /// <summary>Removes the current model.</summary>
    /// <summary>The HD model detail the viewer draws with (0 original, 1 smooth, 2 smoother); set by <c>--model-detail=</c>.</summary>
    public static int Detail { get; set; }

    /// <summary>Stops playback and shows one frame; used by automated checks.</summary>
    public void ShowFrame(int frame)
    {
        _playButton.SetPressedNoSignal(false);
        _frameSlider.Value = Math.Clamp(frame, 0, (int)_frameSlider.MaxValue);
    }

    public void ClearModel()
    {
        foreach (ModelPart part in _parts)
        {
            part.Instance.QueueFree();
        }

        _parts.Clear();
        _model = null;
    }

    private void BuildScene()
    {
        var sky = new Sky
        {
            SkyMaterial = new ProceduralSkyMaterial
            {
                SkyTopColor = new Color(0.25f, 0.42f, 0.72f),
                SkyHorizonColor = new Color(0.68f, 0.76f, 0.86f),
                GroundBottomColor = new Color(0.22f, 0.24f, 0.26f),
                GroundHorizonColor = new Color(0.68f, 0.76f, 0.86f),
            },
        };

        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.9f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
            SsaoEnabled = true,
            GlowEnabled = true,
            GlowIntensity = 0.3f,
        };
        _viewport.AddChild(new WorldEnvironment { Environment = environment });

        var sun = new DirectionalLight3D
        {
            ShadowEnabled = true,
            LightEnergy = 1.4f,
            LightColor = new Color(1f, 0.96f, 0.88f),
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowMaxDistance = 60f,
            RotationDegrees = new Vector3(-48f, -35f, 0f),
        };
        _viewport.AddChild(sun);

        _ground = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(400f, 400f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.46f, 0.38f), Roughness = 1f },
        };
        _viewport.AddChild(_ground);

        _modelRoot = new Node3D();
        _viewport.AddChild(_modelRoot);

        _camera = new Camera3D { Fov = 40f, Near = 0.02f, Far = 2000f, Current = true };
        _viewport.AddChild(_camera);
    }

    private void BuildControls()
    {
        var row = new HBoxContainer();
        AddChild(row);

        _playButton = new CheckButton { Text = "Play" };
        row.AddChild(_playButton);

        row.AddChild(new Label { Text = "Frame" });
        _frameSlider = new HSlider { Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(160, 0) };
        _frameSlider.ValueChanged += value =>
        {
            _frame = (int)value;
            Rebuild();
        };
        row.AddChild(_frameSlider);
        _frameLabel = new Label { CustomMinimumSize = new Vector2(70, 0) };
        row.AddChild(_frameLabel);

        row.AddChild(new Label { Text = "Detail level" });
        _lodBox = new SpinBox { MinValue = 0, Step = 1 };
        _lodBox.ValueChanged += value =>
        {
            _lod = (int)value;
            Rebuild();
        };
        row.AddChild(_lodBox);

        row.AddChild(new Label { Text = "Team colour" });
        _teamColor = new ColorPickerButton { Color = new Color(0.1f, 0.3f, 0.9f), CustomMinimumSize = new Vector2(48, 0), EditAlpha = false };
        _teamColor.ColorChanged += _ => ApplyTeamColor();
        row.AddChild(_teamColor);

        var groundToggle = new CheckButton { Text = "Ground", ButtonPressed = true };
        groundToggle.Toggled += pressed => _ground.Visible = pressed;
        row.AddChild(groundToggle);

        _infoLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_infoLabel);
    }

    private void AddParts(CemModel model, Node3D parent, Texture2D? inheritedTexture)
    {
        var instance = new MeshInstance3D { Mesh = new ArrayMesh(), Name = SafeName(model.Name) };
        parent.AddChild(instance);

        var part = new ModelPart(model, instance);
        bool hasPlayerColor = false;
        foreach (CemMaterial material in model.Materials)
        {
            hasPlayerColor |= material.IsPlayerColor;
        }

        // The first material that names a real texture supplies the texture for the whole part;
        // team-coloured surfaces reuse it.
        Texture2D? shared = null;
        foreach (CemMaterial material in model.Materials)
        {
            if (!material.IsPlayerColor && material.Name.Length > 0)
            {
                shared = _textureLoader?.Invoke(material.Name);
                if (shared is not null)
                {
                    break;
                }
            }
        }

        shared ??= inheritedTexture ?? _textureLoader?.Invoke(_fallbackTextureName);

        foreach (CemMaterial material in model.Materials)
        {
            Texture2D? texture = shared;
            if (!material.IsPlayerColor && material.Name.Length > 0)
            {
                texture = _textureLoader?.Invoke(material.Name) ?? shared;
            }

            bool textureHasAlpha = texture is not null && texture.HasAlpha();
            int mode = material.IsPlayerColor
                ? (textureHasAlpha ? 1 : 2)
                : textureHasAlpha ? (hasPlayerColor ? 1 : 3) : 0;

            var shaderMaterial = new ShaderMaterial { Shader = _shader };
            shaderMaterial.SetShaderParameter("has_texture", texture is not null);
            shaderMaterial.SetShaderParameter("mode", mode);
            shaderMaterial.SetShaderParameter("team_color", _teamColor.Color);
            if (texture is not null)
            {
                shaderMaterial.SetShaderParameter("albedo_texture", texture);
            }

            part.Materials.Add(shaderMaterial);
        }

        _parts.Add(part);

        foreach (CemModel child in model.Children)
        {
            AddParts(child, parent, shared);
        }
    }

    private void Rebuild()
    {
        if (_model is null)
        {
            return;
        }

        int triangles = 0;
        int vertices = 0;
        foreach (ModelPart part in _parts)
        {
            CemModel model = part.Model;
            if (model.Frames.Count == 0)
            {
                continue;
            }

            // Sub-models may have their own frame counts; wrap so every part keeps moving.
            int frame = _frame % model.Frames.Count;
            int lod = Math.Min(_lod, model.LodTriangles.Count - 1);
            var mesh = (ArrayMesh)part.Instance.Mesh;
            List<int> surfaces = GodotAssetConverter.BuildMesh(model, frame, lod, mesh, refine: Detail);
            for (int s = 0; s < surfaces.Count; s++)
            {
                mesh.SurfaceSetMaterial(s, part.Materials[surfaces[s]]);
                triangles += model.Materials[surfaces[s]].LodRanges[lod].Count;
            }

            part.Instance.Transform = GodotAssetConverter.ToGodot(model.Frames[frame].Transform);
            vertices += model.VertexCount;
        }

        _frameLabel.Text = $"{_frame + 1} / {_model.Frames.Count}";
        if (Detail > 0)
        {
            GD.Print($"HD model detail {Detail}: {HdModels.LastStats}");
        }

        var materialNames = new List<string>();
        foreach (CemMaterial material in _model.Materials)
        {
            materialNames.Add(material.Name.Length == 0 ? "(unnamed)" : material.Name);
        }

        _infoLabel.Text =
            $"{vertices} vertices, {triangles} triangles at this detail level, {_model.Frames.Count} frames, " +
            $"{_parts.Count - 1} sub-models, {_model.TagPointNames.Count} tag points. Materials: {string.Join(", ", materialNames)}.  " +
            "Drag to orbit, right-drag to pan, wheel to zoom.";
    }

    private void ApplyTeamColor()
    {
        foreach (ModelPart part in _parts)
        {
            foreach (ShaderMaterial material in part.Materials)
            {
                material.SetShaderParameter("team_color", _teamColor.Color);
            }
        }
    }

    private void FrameCamera()
    {
        if (_model is null || _model.Frames.Count == 0)
        {
            return;
        }

        CemFrame frame = _model.Frames[0];
        Vector3 min = GodotAssetConverter.ToGodot(frame.BoundsMin);
        Vector3 max = GodotAssetConverter.ToGodot(frame.BoundsMax);
        var bounds = new Aabb(min, Vector3.Zero).Expand(max);
        float radius = Math.Max(frame.Radius, bounds.Size.Length() * 0.5f);
        if (!float.IsFinite(radius) || radius < 0.01f)
        {
            radius = 1f;
        }

        _target = bounds.GetCenter();
        _distance = radius * 3.2f;
        _yaw = 0.6f;
        _pitch = 0.45f;
        _ground.Position = new Vector3(0f, Math.Min(0f, bounds.Position.Y) - 0.001f, 0f);
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        _pitch = Math.Clamp(_pitch, -1.45f, 1.45f);
        _distance = Math.Clamp(_distance, 0.05f, 1500f);
        var offset = new Vector3(
            Mathf.Sin(_yaw) * Mathf.Cos(_pitch),
            Mathf.Sin(_pitch),
            Mathf.Cos(_yaw) * Mathf.Cos(_pitch)) * _distance;
        _camera.Position = _target + offset;
        _camera.LookAt(_target, Vector3.Up);
    }

    private void OnViewportInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventMouseMotion motion)
        {
            if ((motion.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _yaw -= motion.Relative.X * 0.01f;
                _pitch += motion.Relative.Y * 0.01f;
                UpdateCamera();
            }
            else if ((motion.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0)
            {
                Basis basis = _camera.GlobalTransform.Basis;
                float scale = _distance * 0.0015f;
                _target += (-basis.X * motion.Relative.X * scale) + (basis.Y * motion.Relative.Y * scale);
                UpdateCamera();
            }
        }
        else if (inputEvent is InputEventMouseButton { Pressed: true } button)
        {
            if (button.ButtonIndex == MouseButton.WheelUp)
            {
                _distance *= 0.88f;
                UpdateCamera();
            }
            else if (button.ButtonIndex == MouseButton.WheelDown)
            {
                _distance *= 1.14f;
                UpdateCamera();
            }
        }
    }

    private static string SafeName(string name)
    {
        string cleaned = name.Replace('.', '_').Replace(':', '_').Replace('/', '_').Replace('@', '_').Replace('%', '_').Trim();
        return cleaned.Length == 0 ? "Part" : cleaned;
    }

    private sealed class ModelPart
    {
        public ModelPart(CemModel model, MeshInstance3D instance)
        {
            Model = model;
            Instance = instance;
        }

        public CemModel Model { get; }

        public MeshInstance3D Instance { get; }

        public List<ShaderMaterial> Materials { get; } = new();
    }
}
