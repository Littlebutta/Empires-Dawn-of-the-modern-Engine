using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Assets.Units;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// The moving 3D picture behind the original menus, built from one of the game's scene files
/// (<c>Data\User Interface\3DUI_*.xml</c>) and the models and textures it names. The camera keeps
/// its vertical field of view, so a wider window simply shows more of the scene at the sides.
/// </summary>
public partial class MenuScene3D : SubViewportContainer
{
    /// <summary>The scene files are authored at a tiny scale; everything is enlarged to keep depth precision.</summary>
    private const float SceneScale = 100f;

    /// <summary>The icon animations hold about four keyframes per second.</summary>
    private const double SecondsPerKeyframe = 0.25;

    private const string ShaderHead = @"
shader_type spatial;
render_mode unshaded, cull_disabled;

uniform sampler2D albedo_texture : source_color, filter_linear_mipmap, repeat_enable;
uniform bool has_texture = false;
uniform vec3 ambient = vec3(1.0);
uniform vec3 light_direction = vec3(0.0, 1.0, 0.0);
uniform float light_strength = 0.0;
instance uniform float frame_blend = 0.0;
varying vec3 world_normal;

void vertex() {
    if (frame_blend > 0.0) {
        VERTEX = mix(VERTEX, CUSTOM0.xyz, frame_blend);
        NORMAL = normalize(mix(NORMAL, CUSTOM1.xyz, frame_blend));
    }
    world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
    vec4 texel = has_texture ? texture(albedo_texture, UV) : vec4(0.0, 0.0, 0.0, 1.0);
    vec3 light = ambient + vec3(light_strength * max(dot(normalize(world_normal), light_direction), 0.0));
    ALBEDO = texel.rgb * min(light, vec3(1.0));
";

    private readonly Shader _opaqueShader = new() { Code = ShaderHead + "}\n" };
    private readonly Shader _blendShader = new() { Code = ShaderHead + "    ALPHA = texel.a;\n}\n" };

    // The nation tokens in a corner are a stack of one-sided cards in the same place: the one that
    // faces the camera is the one on show, and a token leaves by turning its back. So these are
    // drawn one-sided, with cut-out edges and depth. (The model's front faces wind the other way
    // round from Godot's.)
    private readonly Shader _tokenShader = new()
    {
        Code = ShaderHead.Replace("cull_disabled", "cull_back", StringComparison.Ordinal)
            + "    ALPHA = texel.a;\n    ALPHA_SCISSOR_THRESHOLD = 0.5;\n    ALPHA_ANTIALIASING_EDGE = 0.3;\n}\n",
    };

    // The soft shadow ball over a token and the mask around its hole: blended, one-sided.
    private readonly Shader _shadeShader = new()
    {
        Code = ShaderHead.Replace("cull_disabled", "cull_back", StringComparison.Ordinal) + "    ALPHA = texel.a;\n}\n",
    };

    private readonly List<Part> _parts = new();
    private readonly Dictionary<Texture2D, bool> _transparency = new();

    /// <summary>
    /// True for the scenes that are a framed picture made for a 4:3 screen (the globe behind the
    /// main menus) rather than a landscape; on a wider window nothing belongs beside the frame.
    /// </summary>
    public bool Framed { get; private set; }

    private SubViewport _viewport = null!;
    private Node3D _root = null!;
    private double _time;

    /// <summary>
    /// Builds the scene called <paramref name="sceneName"/> (for example "3DUI_Main"), or returns
    /// null when its file or tag point model is missing from the installed game.
    /// </summary>
    public static MenuScene3D? Create(
        GameFileSystem fileSystem,
        string dataPath,
        string sceneName,
        Func<string, Texture2D?> loadTexture)
    {
        string path = Path.Combine(dataPath, "User Interface", sceneName + ".xml");
        if (!File.Exists(path))
        {
            return null;
        }

        Background3DScene scene;
        CemModel tags;
        try
        {
            scene = Background3DScene.Parse(File.ReadAllText(path, Encoding.Latin1));
            if (!fileSystem.TryGetFile($"models/{scene.TagPointModel}.cem", out GameFile? tagFile))
            {
                return null;
            }

            tags = CemModel.Read(fileSystem.ReadAllBytes(tagFile));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            GD.PushWarning($"Menu scene '{sceneName}' could not be read: {exception.Message}");
            return null;
        }

        var view = new MenuScene3D { Stretch = true, MouseFilter = MouseFilterEnum.Ignore };
        view.SetAnchorsPreset(LayoutPreset.FullRect);
        view.Framed = scene.TagPointModel.Equals("3DU_xMain_Tagpoints", StringComparison.OrdinalIgnoreCase);
        view.Build(scene, tags, fileSystem, loadTexture);
        return view;
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        _time += delta;
        foreach (Part part in _parts)
        {
            if (part.TurnsPerMinute != 0f)
            {
                // Model space has Z up, which is Godot's Y.
                float angle = (float)(_time * part.TurnsPerMinute / 60.0 * Math.Tau);
                part.Instance.Transform = part.Rest * new Transform3D(new Basis(Vector3.Up, angle), Vector3.Zero);
            }

            if (part.Animated && part.Model.Frames.Count > 1)
            {
                double position = _time / SecondsPerKeyframe % part.Model.Frames.Count;
                int frame = (int)position;
                if (frame != part.ShownFrame)
                {
                    part.ShownFrame = frame;
                    ShowFrame(part, frame, (frame + 1) % part.Model.Frames.Count);
                }

                part.Instance.SetInstanceShaderParameter("frame_blend", (float)(position - frame));
            }
        }
    }

    private void Build(Background3DScene scene, CemModel tags, GameFileSystem fileSystem, Func<string, Texture2D?> loadTexture)
    {
        _viewport = new SubViewport
        {
            OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
        };
        AddChild(_viewport);

        var clear = new Color(scene.ClearColor.Red / 255f, scene.ClearColor.Green / 255f, scene.ClearColor.Blue / 255f);
        _viewport.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = clear,
                AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
            },
        });

        _root = new Node3D { Scale = Vector3.One * SceneScale };
        _viewport.AddChild(_root);

        Vector3 eye = Tag(tags, scene.CameraPositionTag, new Vector3(0f, 0f, 1f)) * SceneScale;
        Vector3 target = Tag(tags, scene.CameraDirectionTag, Vector3.Zero) * SceneScale;
        var camera = new Camera3D
        {
            Fov = VerticalFieldOfView(scene.FieldOfView),
            KeepAspect = Camera3D.KeepAspectEnum.Height,
            Near = 0.05f,
            Far = 1000f,
            Current = true,
        };
        _viewport.AddChild(camera);
        camera.Position = eye;
        if (eye.DistanceSquaredTo(target) > 1e-8f)
        {
            Vector3 forward = (target - eye).Normalized();
            camera.LookAtFromPosition(eye, target, Mathf.Abs(forward.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up);
        }

        int order = 0;
        foreach (SceneModel sceneModel in scene.Models)
        {
            AddModel(sceneModel, tags, fileSystem, loadTexture, order++);
        }
    }

    /// <summary>
    /// The scene files give the field of view across a 4:3 screen (the 256 pixel tiles of the
    /// frame then land where the flat menus draw them); Godot wants it top to bottom.
    /// </summary>
    private static float VerticalFieldOfView(float horizontalDegrees)
    {
        float half = Mathf.DegToRad(Mathf.Clamp(horizontalDegrees, 1f, 170f)) / 2f;
        return Mathf.RadToDeg(2f * Mathf.Atan(Mathf.Tan(half) * 3f / 4f));
    }

    private void AddModel(SceneModel sceneModel, CemModel tags, GameFileSystem fileSystem, Func<string, Texture2D?> loadTexture, int order)
    {
        CemModel model;
        string unitTexture;
        try
        {
            if (!fileSystem.TryGetFile($"units/{sceneModel.UnitName}.udf", out GameFile? unitFile))
            {
                return;
            }

            UnitDefinition unit = UnitDefinition.Read(fileSystem.ReadAllBytes(unitFile));
            unitTexture = unit.TextureName;
            if (!fileSystem.TryGetFile($"models/{unit.ModelName}.cem", out GameFile? modelFile))
            {
                return;
            }

            model = CemModel.Read(fileSystem.ReadAllBytes(modelFile));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            GD.PushWarning($"Menu model '{sceneModel.UnitName}' could not be read: {exception.Message}");
            return;
        }

        float ambientLevel = sceneModel.AmbientIntensity >= 0f ? sceneModel.AmbientIntensity / 100f : 0f;
        var ambient = new Vector3(
            Mathf.Max(ambientLevel, sceneModel.Red / 255f),
            Mathf.Max(ambientLevel, sceneModel.Green / 255f),
            Mathf.Max(ambientLevel, sceneModel.Blue / 255f));
        Vector3 lightDirection = Vector3.Up;
        float lightStrength = 0f;
        if (sceneModel.Light is not null)
        {
            Vector3 from = Tag(tags, sceneModel.Light.PositionTag, Vector3.Up);
            Vector3 to = Tag(tags, sceneModel.Light.DirectionTag, Vector3.Zero);
            if (from.DistanceSquaredTo(to) > 1e-12f)
            {
                lightDirection = (from - to).Normalized();
                lightStrength = sceneModel.Light.Intensity / 100f;
            }
        }

        var holder = new Node3D
        {
            Name = "Model" + order.ToString(CultureInfo.InvariantCulture),
            Position = sceneModel.PositionTag.Length > 0 ? Tag(tags, sceneModel.PositionTag, Vector3.Zero) : Vector3.Zero,
            Scale = Vector3.One * sceneModel.Scale,
        };
        _root.AddChild(holder);
        AddParts(model, holder, sceneModel, unitTexture, loadTexture, ambient, lightDirection, lightStrength, order);
    }

    private void AddParts(
        CemModel model,
        Node3D holder,
        SceneModel sceneModel,
        string unitTexture,
        Func<string, Texture2D?> loadTexture,
        Vector3 ambient,
        Vector3 lightDirection,
        float lightStrength,
        int order)
    {
        if (model.Frames.Count > 0 && model.LodTriangles.Count > 0)
        {
            var instance = new MeshInstance3D { Mesh = new ArrayMesh() };
            holder.AddChild(instance);
            var part = new Part(model, instance)
            {
                Animated = sceneModel.Animation >= 0 && sceneModel.Loop,
                TurnsPerMinute = OrbitSpeed(model.Name),
                Rest = GodotAssetConverter.ToGodot(model.Frames[0].Transform),
            };
            instance.Transform = part.Rest;

            foreach (CemMaterial material in model.Materials)
            {
                Texture2D? texture = material.Name.Length > 0 ? loadTexture(material.Name) : null;
                texture ??= loadTexture(unitTexture);
                bool blend = texture is not null && HasTransparency(texture);
                var shaderMaterial = new ShaderMaterial
                {
                    // Animated pieces without light of their own are the soft shadow ball that swells
                    // over a turning token and the mask around the hole; both are blended on top.
                    Shader = !blend ? _opaqueShader : sceneModel.Animation >= 0 && ambient.LengthSquared() > 0f ? _tokenShader : sceneModel.Animation >= 0 ? _shadeShader : _blendShader,
                    RenderPriority = Math.Clamp(order - 64, -128, 127),
                };
                shaderMaterial.SetShaderParameter("has_texture", texture is not null);
                shaderMaterial.SetShaderParameter("ambient", ambient);
                shaderMaterial.SetShaderParameter("light_direction", lightDirection);
                shaderMaterial.SetShaderParameter("light_strength", lightStrength);
                if (texture is not null)
                {
                    shaderMaterial.SetShaderParameter("albedo_texture", texture);
                }

                part.Materials.Add(shaderMaterial);
            }

            ShowFrame(part, 0, part.Animated && model.Frames.Count > 1 ? 1 : -1);
            _parts.Add(part);
        }

        foreach (CemModel child in model.Children)
        {
            AddParts(child, holder, sceneModel, unitTexture, loadTexture, ambient, lightDirection, lightStrength, order);
        }
    }

    /// <summary>
    /// True when a texture really has see-through pixels. Every decoded texture carries an alpha
    /// channel, so the pixels are checked; solid textures must be drawn solid to hide what is behind them.
    /// </summary>
    private bool HasTransparency(Texture2D texture)
    {
        if (!_transparency.TryGetValue(texture, out bool transparent))
        {
            Image? image = texture.GetImage();
            transparent = image is not null && image.DetectAlpha() != Image.AlphaMode.None;
            _transparency[texture] = transparent;
        }

        return transparent;
    }

    private static void ShowFrame(Part part, int frame, int next)
    {
        var mesh = (ArrayMesh)part.Instance.Mesh;
        List<int> surfaces = GodotAssetConverter.BuildMesh(part.Model, frame, 0, mesh, next);
        for (int s = 0; s < surfaces.Count; s++)
        {
            mesh.SurfaceSetMaterial(s, part.Materials[surfaces[s]]);
        }
    }

    /// <summary>
    /// Globe parts are named like "orbital_ccw_.5_01": they turn about their own upright axis,
    /// counter-clockwise or clockwise, at the given speed. The unit of the speed is not known;
    /// it is taken as turns per minute, which gives a slow globe.
    /// </summary>
    private static float OrbitSpeed(string name)
    {
        string[] pieces = name.Split('_');
        if (pieces.Length < 3 || !pieces[0].Equals("orbital", StringComparison.OrdinalIgnoreCase))
        {
            return 0f;
        }

        if (!float.TryParse(pieces[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float speed))
        {
            return 0f;
        }

        return pieces[1].Equals("cw", StringComparison.OrdinalIgnoreCase) ? -speed : speed;
    }

    private static Vector3 Tag(CemModel tags, string name, Vector3 fallback)
    {
        if (tags.Frames.Count == 0)
        {
            return fallback;
        }

        for (int i = 0; i < tags.TagPointNames.Count && i < tags.Frames[0].TagPoints.Count; i++)
        {
            if (string.Equals(tags.TagPointNames[i].Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return GodotAssetConverter.ToGodot(tags.Frames[0].TagPoints[i]);
            }
        }

        return fallback;
    }

    private sealed class Part
    {
        public Part(CemModel model, MeshInstance3D instance)
        {
            Model = model;
            Instance = instance;
        }

        public CemModel Model { get; }

        public MeshInstance3D Instance { get; }

        public List<ShaderMaterial> Materials { get; } = new();

        public bool Animated { get; init; }

        public float TurnsPerMinute { get; init; }

        public Transform3D Rest { get; init; }

        public int ShownFrame { get; set; }
    }
}
