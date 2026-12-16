using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Scenarios;

namespace OpenEDMW.Client;

/// <summary>What the viewer needs to draw one kind of scenery object.</summary>
/// <param name="Model">The decoded model.</param>
/// <param name="Scale">Uniform scale from the object table.</param>
/// <param name="TextureName">Texture to use when a material does not name one.</param>
/// <param name="Name">Internal name of the object type.</param>
/// <param name="Speed">Walking speed from the object table; 0 for things that never move.</param>
/// <param name="Walk">Frames of the walk cycle, when the object has one.</param>
/// <param name="Idle">Frames shown while standing, when the object has them.</param>
public sealed record SceneryModel(
    CemModel Model,
    float Scale,
    string TextureName,
    string Name,
    float Speed = 0f,
    AnimationRange Walk = default,
    AnimationRange Idle = default,
    int HitPoints = 0,
    int Attack = 0,
    float AttackRange = 0f,
    float LineOfSight = 0f,
    AnimationRange AttackAnimation = default,
    AnimationRange Death = default,
    int FamilyId = 0,
    AnimationRange CarryWalk = default,
    AnimationRange Chop = default,
    AnimationRange Mine = default,
    AnimationRange Forage = default,
    AnimationRange Hammer = default)
{
    /// <summary>Seconds from one attack to the next, from the object table; 0 when the table gives none.</summary>
    public float ReloadSeconds { get; init; }

    /// <summary>The name of the model file (no folder or extension), such as "wall_06_connector"; empty when unknown.</summary>
    public string ModelFile { get; init; } = string.Empty;

    /// <summary>Object type of the shot it fires; 0 for none.</summary>
    public int ProjectileId { get; init; }

    /// <summary>Sounds of the unit's weapon from its unit definition (sword blows, bow and gun shots).</summary>
    public IReadOnlyList<string> AttackSounds { get; init; } = Array.Empty<string>();

    /// <summary>Sounds of the unit on the move (engine, hooves), from its unit file.</summary>
    public IReadOnlyList<string> MoveSounds { get; init; } = Array.Empty<string>();

    /// <summary>The citizen's farming animation (unit slot 6).</summary>
    public AnimationRange Farm { get; init; }

    /// <summary>dbobjects +412: the resource it holds (2 food, 3 wood, 4 stone, 5 gold, 6 iron); 1 on mine shafts and drop-offs that take everything.</summary>
    public int YieldKind { get; init; }

    /// <summary>dbobjects +416: how much it holds (gold mine 3600, tree 500, farm plot 90000), or the mine shaft's payment.</summary>
    public float YieldAmount { get; init; }

    /// <summary>dbobjects +428: how much a gatherer carries at once (30 for citizens); see <see cref="OpenEDMW.Assets.Database.GameObject.CarryCapacity"/>.</summary>
    public float CarryCapacity { get; init; }

    /// <summary>dbobjects +308..+336: milliseconds of work per unit (build, hunt, wood, gold, stone, farm, fish, forage).</summary>
    public IReadOnlyList<float> WorkMilliseconds { get; init; } = Array.Empty<float>();

    /// <summary>dbobjects +520/+524: half the width and depth of a building's ground, in tiles.</summary>
    public float FootprintX { get; init; }

    /// <inheritdoc cref="FootprintX"/>
    public float FootprintY { get; init; }

    /// <summary>dbobjects +644: room for people it gives (10 for town centres and houses).</summary>
    public int Housing { get; init; }

    /// <summary>True for aircraft, kites and balloons.</summary>
    public bool Flies { get; init; }

    /// <summary>Seconds an aircraft stays up; 0 when it needs no fuel.</summary>
    public int FuelSeconds { get; init; }

    /// <summary>The type the Change Mode action turns this one into; 0 when none.</summary>
    public int ModeChangeId { get; init; }

    /// <summary>Shots let go on one attack (dbobjects): bombs on a pass, soldiers a paratrooper plane carries.</summary>
    public int ShotsPerAttack { get; init; } = 1;

    /// <summary>The effects its unit file attaches to events (firing, hits, death, moving, burning).</summary>
    public IReadOnlyList<OpenEDMW.Assets.Units.UnitEffect> Effects { get; init; } = Array.Empty<OpenEDMW.Assets.Units.UnitEffect>();
}

/// <summary>
/// Renders the terrain of a scenario: heightmap mesh, blended ground textures, water and sun shadows.
/// This is a viewer; it holds no gameplay state.
/// </summary>
public partial class TerrainView : VBoxContainer
{
    /// <summary>Distance between neighbouring grid points in world units.</summary>
    public const float GridSpacing = 1f;

    private const int TextureSize = 512;

    /// <summary>Side of each ground picture in the HD look: the original pictures enlarged.</summary>
    private const int HdTextureSize = 1024;

    private const string TerrainShaderCode = @"
shader_type spatial;
render_mode cull_back;

uniform sampler2DArray ground_textures : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
// HD relief of each ground picture, made from the picture itself (see HdTextures.ReliefOf).
uniform sampler2DArray ground_normals : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normals = false;
global uniform float hd_relief;
uniform float texture_scale = 0.125;
uniform float blend_sharpness = 3.0;
// Side of a globe map in blend-noise cells (0 for a map that does not wrap), so the blend noise joins up.
uniform float noise_period = 0.0;

varying vec3 layers;
varying vec3 ground_position;
varying vec3 fog_world;
" + FogShaderCode + @"
void vertex() {
    layers = vec3(UV.x, UV.y, UV2.x);
    ground_position = VERTEX;
    // The pictures are laid flat along x and z, so the relief's axes are those.
    TANGENT = normalize(vec3(1.0, 0.0, 0.0) - NORMAL * NORMAL.x);
    BINORMAL = normalize(cross(NORMAL, TANGENT));
    fog_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

float blend_hash(vec2 cell, float period) {
    if (period > 0.0) {
        cell = mod(cell, period);
    }
    return fract(sin(dot(cell, vec2(127.1, 311.7))) * 43758.5453);
}

float blend_noise(vec2 p, float period) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(blend_hash(i, period), blend_hash(i + vec2(1.0, 0.0), period), f.x),
               mix(blend_hash(i + vec2(0.0, 1.0), period), blend_hash(i + vec2(1.0, 1.0), period), f.x), f.y);
}

void fragment() {
    vec2 uv = ground_position.xz * texture_scale;
    // Multisampling can evaluate edge pixels slightly outside the triangle, so clamp first.
    // Two sizes of noise fray the borders between ground kinds, so they wander instead of following the grid.
    vec2 np = ground_position.xz * 2.0;
    vec3 fray = vec3(blend_noise(np, noise_period), blend_noise(np + vec2(37.0, 11.0), noise_period), blend_noise(np + vec2(73.0, 59.0), noise_period))
              + 0.5 * vec3(blend_noise(np * 2.0 + vec2(5.0), noise_period * 2.0), blend_noise(np * 2.0 + vec2(91.0, 3.0), noise_period * 2.0), blend_noise(np * 2.0 + vec2(17.0, 29.0), noise_period * 2.0));
    vec3 weights = pow(clamp(COLOR.rgb + (fray - 0.75) * 0.7, vec3(0.0), vec3(1.0)), vec3(blend_sharpness));
    weights /= max(weights.r + weights.g + weights.b, 0.0001);
    vec3 color = texture(ground_textures, vec3(uv, floor(layers.x + 0.5))).rgb * weights.r
               + texture(ground_textures, vec3(uv, floor(layers.y + 0.5))).rgb * weights.g
               + texture(ground_textures, vec3(uv, floor(layers.z + 0.5))).rgb * weights.b;
    if (has_normals && hd_relief > 0.0) {
        vec3 bumps = texture(ground_normals, vec3(uv, floor(layers.x + 0.5))).rgb * weights.r
                   + texture(ground_normals, vec3(uv, floor(layers.y + 0.5))).rgb * weights.g
                   + texture(ground_normals, vec3(uv, floor(layers.z + 0.5))).rgb * weights.b;
        NORMAL_MAP = bumps;
        NORMAL_MAP_DEPTH = hd_relief;
    }
    vec2 fog = fog_state(fog_world);
    float edge = edge_fade(fog_world);
    ALBEDO = fog_albedo(color, fog) * edge;
    EMISSION = fog_haze(fog, fog_world) * edge;
    ROUGHNESS = 1.0;
    SPECULAR = 0.1;
}
";

    private readonly Shader _shader = FoggedShader(TerrainShaderCode);
    private readonly Shader _objectShader = FoggedShader(FoggedModelShader());

    private MapViewContainer _container = null!;
    private SubViewport _viewport = null!;
    private Camera3D _camera = null!;
    private DirectionalLight3D _sun = null!;
    private MeshInstance3D _ground = null!;
    /// <summary>Dark ground beyond the map's edge, as in the original, fading into the haze far away.</summary>
    private MeshInstance3D? _beyond;
    private MeshInstance3D _water = null!;
    private Node3D _scenery = null!;
    private CheckBox _sceneryBox = null!;
    private CheckBox _waterBox = null!;
    private HSlider _sunSlider = null!;
    private Label _infoLabel = null!;
    private Control _controlBar = null!;

    private float _yaw = 0.6f;
    private float _pitch = 0.75f;
    private float _distance = 100f;
    private Vector3 _target = Vector3.Zero;
    private ScenarioObjectSet _objects = ScenarioObjectSet.Empty;
    private ScenarioTerrain? _terrain;
    private IReadOnlyList<TerrainType> _terrainTypes = Array.Empty<TerrainType>();
    private Func<string, Texture2D?>? _textureLoader;

    /// <summary>The viewport that renders the terrain, for screenshots.</summary>
    public SubViewport Viewport => _viewport;

    public override void _Ready()
    {
        _container = new MapViewContainer
        {
            Stretch = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Stop,
        };
        _container.GuiInput += OnViewportInput;
        _container.TipAt = at => MapTip(_container.Position + at);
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
        SetUpHd();
        UpdateCamera();
    }

    /// <summary>
    /// Shows a terrain. <paramref name="imageLoader"/> resolves a ground texture by name (no folder
    /// or extension) and returns null when the game data has no such texture.
    /// </summary>
    public void ShowTerrain(ScenarioTerrain terrain, IReadOnlyList<TerrainType> types, Func<string, Image?> imageLoader)
    {
        StopPlay();
        _terrain = terrain;
        _terrainTypes = types;
        IReadOnlyList<byte> usedIds = terrain.GetUsedTerrainIds();
        var layerOfId = new Dictionary<byte, int>();
        var images = new Godot.Collections.Array<Image>();
        var layerOfTexture = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var layerTextures = new List<string>();
        int missing = 0;

        foreach (byte id in usedIds)
        {
            TerrainType? type = id < types.Count ? types[id] : null;
            string textureName = type?.TextureName ?? string.Empty;
            string key = textureName.Length > 0 ? textureName : $"#{id}";
            if (!layerOfTexture.TryGetValue(key, out int layer))
            {
                Image? image = textureName.Length > 0 ? imageLoader(textureName) : null;
                bool found = image is not null;
                if (image is null)
                {
                    missing++;
                    image = Image.CreateEmpty(TextureSize, TextureSize, false, Image.Format.Rgba8);
                    image.Fill(FallbackColor(type?.Name ?? string.Empty));
                }

                layer = images.Count;
                images.Add(image);
                layerOfTexture[key] = layer;
                names.Add(textureName.Length > 0 ? textureName : $"type {id}");
                layerTextures.Add(found ? textureName : string.Empty);
            }

            layerOfId[id] = layer;
        }

        _groundLayers = images;
        _groundLayerNames = layerTextures;
        _groundLayersHd = null;
        var material = new ShaderMaterial { Shader = _shader };
        _pendingGroundMaterial = material;
        material.SetShaderParameter("ground_textures", MakeGroundTextures(GameSettings.Hd));
        _pendingGroundMaterial = null;
        material.SetShaderParameter("noise_period", Globe ? (terrain.GridSize - 1) * 2f : 0f);
        _layerOfId = layerOfId;
        _ground.Mesh = BuildMesh(terrain, layerOfId, out Aabb bounds, out bool hasWater);
        _ground.MaterialOverride = material;

        Vector3 center = bounds.GetCenter();
        float span = Math.Max(bounds.Size.X, bounds.Size.Z);
        if (_beyond is null)
        {
            _beyond = new MeshInstance3D
            {
                Mesh = new PlaneMesh { Size = new Vector2(1f, 1f) },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = Colors.Black,
                },
            };
            _viewport.AddChild(_beyond);
        }

        // Just under the lowest ground, so the map's own edge stands on it.
        _beyond.Position = new Vector3(center.X, bounds.Position.Y - 0.05f, center.Z);
        _beyond.Scale = new Vector3(Math.Max(4000f, span * 40f), 1f, Math.Max(4000f, span * 40f));
        _water.Mesh = hasWater ? BuildWaterMesh(terrain) : null;
        if (hasWater)
        {
            ShowGameWater(imageLoader);
            PrepareHdWater();
        }

        PrepareHdTerrain(terrain);

        _waterBox.Disabled = !hasWater;
        _water.Visible = hasWater && _waterBox.ButtonPressed;

        _sun.DirectionalShadowMaxDistance = Math.Max(120f, span * 1.6f);
        _target = new Vector3(center.X, 0f, center.Z);
        _distance = Math.Max(20f, span * 1.55f);
        _yaw = 0.6f;
        _pitch = 0.75f;
        UpdateCamera();

        string environment = terrain.EnvironmentName.Length > 0 ? $"environment \"{terrain.EnvironmentName}\"" : "no environment";
        string missingText = missing > 0 ? $"   {missing} texture(s) not found, shown as flat colour." : string.Empty;
        _infoLabel.Text =
            $"{terrain.Width} x {terrain.Height} tiles, {terrain.PointCount:N0} grid points, " +
            $"heights {bounds.Position.Y:0.##} to {bounds.End.Y:0.##}, {environment}.   " +
            $"Ground: {string.Join(", ", names)}.{missingText}";
    }

    /// <summary>
    /// Places the scenario's objects on the terrain. <paramref name="resolve"/> returns the model for
    /// an object type or null when it has none. One instanced mesh is built per type and player.
    /// </summary>
    public void ShowObjects(ScenarioObjectSet set, Func<int, SceneryModel?> resolve, Func<string, Texture2D?> textureLoader)
    {
        ClearScenery();
        _objects = set;
        _resolveScenery = resolve;
        _textureLoader = textureLoader;
        var groups = new Dictionary<(int TypeId, int Player), List<ScenarioObject>>();
        foreach (ScenarioObject item in set.Objects)
        {
            // Scenery never shows a team colour, so all of it shares one group per type.
            (int, int) key = (item.TypeId, item.IsUnit ? item.PlayerIndex : -1);
            if (!groups.TryGetValue(key, out List<ScenarioObject>? list))
            {
                list = new List<ScenarioObject>();
                groups[key] = list;
            }

            list.Add(item);
        }

        int scenery = 0;
        int units = 0;
        int helpers = 0;
        foreach (((int typeId, int playerIndex), List<ScenarioObject> items) in groups)
        {
            SceneryModel? model = resolve(typeId);
            if (model is null)
            {
                continue;
            }

            if (IsEditorHelper(model.Name))
            {
                helpers += items.Count;
                continue;
            }

            Color teamColor = playerIndex >= 0 && playerIndex < set.Players.Count
                ? new Color(set.Players[playerIndex].Red, set.Players[playerIndex].Green, set.Players[playerIndex].Blue)
                : new Color(0.75f, 0.75f, 0.75f);
            var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            CollectParts(model.Model, 0, model.TextureName, textureLoader, null, teamColor, parts);
            if (parts.Count == 0)
            {
                continue;
            }

            float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
            var groupParts = new List<(MultiMesh Instances, Transform3D Local)>();
            foreach ((ArrayMesh mesh, Transform3D local) in parts)
            {
                var multiMesh = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    Mesh = mesh,
                    InstanceCount = items.Count,
                };

                for (int i = 0; i < items.Count; i++)
                {
                    ScenarioObject item = items[i];
                    Basis basis = new Basis(Vector3.Up, item.Angle).Scaled(new Vector3(scale, scale, scale));

                    // Scenario files store the seabed height for ships; they float at the water level (0).
                    float height = item.IsUnit ? Math.Max(item.Z, 0f) : item.Z;
                    var placement = new Transform3D(basis, ToWorld(item.X, item.Y, height));
                    multiMesh.SetInstanceTransform(i, placement * local);
                }

                _scenery.AddChild(new MultiMeshInstance3D { Multimesh = multiMesh });
                groupParts.Add((multiMesh, local));
            }

            _placedGroups.Add(new PlacedGroup(model, items, groupParts, scale, teamColor));

            if (items[0].IsUnit)
            {
                units += items.Count;
            }
            else
            {
                scenery += items.Count;
            }
        }

        _scenery.Visible = _sceneryBox.ButtonPressed;
        if (set.Objects.Count == 0)
        {
            _infoLabel.Text += "   No objects found.";
            return;
        }

        var playerNames = new List<string>();
        for (int i = 0; i < set.Players.Count; i++)
        {
            int owned = 0;
            foreach (ScenarioObject item in set.Objects)
            {
                if (item.PlayerIndex == i && item.IsUnit)
                {
                    owned++;
                }
            }

            if (owned > 0)
            {
                playerNames.Add($"{set.Players[i].Name} ({owned})");
            }
        }

        _infoLabel.Text +=
            $"   Objects: {scenery:N0} scenery and {units:N0} units and buildings shown of {set.Objects.Count:N0} found " +
            $"({helpers:N0} editor helpers hidden).   Players: {string.Join(", ", playerNames)}.";
    }

    /// <summary>Cameras, markers and other invisible editor objects that the game never draws.</summary>
    private static bool IsEditorHelper(string name)
    {
        string lower = name.ToLowerInvariant();
        return lower.Contains("camera") || lower.Contains("marker") || lower.Contains("impassable")
            || lower.Contains("flare") || lower.Contains("invisible") || lower.StartsWith("zzz x", StringComparison.Ordinal);
    }

    private void ClearScenery()
    {
        StopPlay();
        _placedGroups.Clear();
        _objectMaterials.Clear();
        _blendVariants.Clear();
        foreach (Node child in _scenery.GetChildren())
        {
            _scenery.RemoveChild(child);
            child.QueueFree();
        }

        // The holders of shots, flashes and effects went with the scenery: their pools of nodes are
        // gone too. Kept, the next match drew into freed nodes and every frame stopped short with
        // an error (Devin: a new world showed the old one, globe pieces and units out of step).
        ClearEffects();
        _effectRoot = null;
        _effectSprites.Clear();
        _effectModels.Clear();
        _flashRoot = null;
        _flashes.Clear();
        _shotRoot = null;
        _shotNodes.Clear();
    }

    private void CollectParts(
        CemModel model,
        int frame,
        string fallbackTextureName,
        Func<string, Texture2D?> textureLoader,
        Texture2D? inherited,
        Color teamColor,
        List<(ArrayMesh Mesh, Transform3D Local)> parts,
        int nextFrame = -1,
        List<string>? partNames = null,
        bool? floating = null)
    {
        floating ??= IsFloatingModel(model.Name, fallbackTextureName);
        Texture2D? shared = null;
        foreach (CemMaterial material in model.Materials)
        {
            if (!material.IsPlayerColor && material.Name.Length > 0)
            {
                shared = textureLoader(material.Name);
                if (shared is not null)
                {
                    break;
                }
            }
        }

        shared ??= inherited ?? textureLoader(fallbackTextureName);

        // "player color alpha" surfaces show the player's colour where the texture is see-through;
        // plain "player color" surfaces are pale cloth and paint that takes the colour as a tint.
        bool hasColorByAlpha = false;
        foreach (CemMaterial material in model.Materials)
        {
            hasColorByAlpha |= material.IsPlayerColor && material.Name.Contains("alpha", StringComparison.OrdinalIgnoreCase);
        }

        if (model.Frames.Count > 0 && model.LodTriangles.Count > 0)
        {
            // Parts can have fewer frames than the body; they hold their last one.
            int partFrame = Math.Clamp(frame, 0, model.Frames.Count - 1);
            var mesh = new ArrayMesh();
            int partNext = nextFrame < 0 ? -1 : Math.Clamp(nextFrame, 0, model.Frames.Count - 1);
            List<int> surfaces = GodotAssetConverter.BuildMesh(model, partFrame, 0, mesh, partNext, true);
            for (int s = 0; s < surfaces.Count; s++)
            {
                CemMaterial material = model.Materials[surfaces[s]];
                Texture2D? texture = !material.IsPlayerColor && material.Name.Length > 0
                    ? textureLoader(material.Name) ?? shared
                    : shared;
                bool textureHasAlpha = texture is not null && texture.HasAlpha();
                bool byAlpha = material.IsPlayerColor && material.Name.Contains("alpha", StringComparison.OrdinalIgnoreCase);
                int mode = material.IsPlayerColor
                    ? (byAlpha && textureHasAlpha ? 1 : textureHasAlpha ? 4 : 2)
                    : textureHasAlpha ? (hasColorByAlpha ? 1 : 3) : 0;

                mesh.SurfaceSetMaterial(s, ObjectMaterial(texture, mode, teamColor, floating == true));
            }

            if (surfaces.Count > 0)
            {
                parts.Add((mesh, GodotAssetConverter.ToGodot(model.Frames[partFrame].Transform)));
                partNames?.Add(model.Name);
            }
        }

        foreach (CemModel child in model.Children)
        {
            CollectParts(child, frame, fallbackTextureName, textureLoader, shared, teamColor, parts, nextFrame, partNames, floating);
        }
    }

    private readonly Dictionary<(ulong Texture, int Mode, Color Team, bool Floats), ShaderMaterial> _objectMaterials = new();

    /// <summary>
    /// One shared material for each texture, colour mode, team colour and floating: every frame
    /// of every model with the same look draws with it, so the map holds few materials.
    /// </summary>
    private ShaderMaterial ObjectMaterial(Texture2D? texture, int mode, Color teamColor, bool floats)
    {
        var key = (texture?.GetInstanceId() ?? 0UL, mode, teamColor, floats);
        if (_objectMaterials.TryGetValue(key, out ShaderMaterial? shared))
        {
            return shared;
        }

        var material = new ShaderMaterial { Shader = _objectShader };
        material.SetShaderParameter("has_texture", texture is not null);
        material.SetShaderParameter("mode", mode);
        material.SetShaderParameter("team_color", teamColor);
        if (floats)
        {
            material.SetShaderParameter("floats", true);
        }

        if (texture is not null)
        {
            material.SetShaderParameter("albedo_texture", texture);
            if (HdTextures.NormalOf(texture) is { } normal)
            {
                material.SetShaderParameter("normal_texture", normal);
                material.SetShaderParameter("has_normal", true);
            }
        }

        _objectMaterials[key] = material;
        return material;
    }

    private readonly Dictionary<(ulong Material, int Step), ShaderMaterial> _blendVariants = new();

    /// <summary>Steps between two keyframes; the HD look uses more for the smoothest motion.</summary>
    private int BlendSteps => HdActive ? 48 : 16;

    /// <summary>
    /// A copy of a model material that shows the pose a share of the way from one keyframe to
    /// the next (step out of <see cref="BlendSteps"/>); the material itself for step 0.
    /// </summary>
    private Material BlendVariant(Material material, int step, int steps)
    {
        if (step <= 0 || material is not ShaderMaterial shader || shader.Shader != _objectShader)
        {
            return material;
        }

        var key = (material.GetInstanceId(), (step * 4096) / steps);
        if (!_blendVariants.TryGetValue(key, out ShaderMaterial? variant))
        {
            variant = (ShaderMaterial)shader.Duplicate();
            variant.SetShaderParameter("frame_blend", (float)step / steps);
            _blendVariants[key] = variant;
        }

        return variant;
    }

    /// <summary>Releases the current terrain.</summary>
    public void ClearTerrain()
    {
        _terrain = null;
        _ground.Mesh = null;
        _groundLayers = null;
        _groundLayersHd = null;
        _water.Visible = false;
        ClearScenery();
        _infoLabel.Text = string.Empty;
    }

    /// <summary>The ground pictures as read, one per layer, kept so F2 can rebuild the ground at the other size.</summary>
    private Godot.Collections.Array<Image>? _groundLayers;

    /// <summary>The texture name of each ground layer (empty for a plain fallback colour), for the AI upscaler's cache.</summary>
    private List<string> _groundLayerNames = new();

    /// <summary>True when the ground now shows the enlarged HD pictures; null before the first build.</summary>
    private bool? _groundLayersHd;

    /// <summary>The ground material while it is first being made (before it is put on the ground).</summary>
    private ShaderMaterial? _pendingGroundMaterial;

    /// <summary>Which upscaler the packed HD ground used, so a change of choice or new AI layers pack it again.</summary>
    private bool _groundLayersAi;

    /// <summary>Packs the ground pictures into one array texture: as the original has them, or enlarged for HD.</summary>
    private Texture2DArray MakeGroundTextures(bool hd)
    {
        var prepared = new Godot.Collections.Array<Image>();
        int side = hd ? HdTextureSize : TextureSize;
        Godot.Collections.Array<Image> layers = _groundLayers ?? new Godot.Collections.Array<Image>();
        for (int layer = 0; layer < layers.Count; layer++)
        {
            Image image = layers[layer];
            string name = layer < _groundLayerNames.Count ? _groundLayerNames[layer] : string.Empty;
            prepared.Add(PrepareLayer(hd ? HdTextures.EnlargeNow(image, side, name) : (Image)image.Duplicate(), side));
        }

        _groundLayersHd = hd;
        _groundLayersAi = HdTextures.UseAi;
        var textures = new Texture2DArray();
        textures.CreateFromImages(prepared);
        ShaderMaterial? groundMaterial = _pendingGroundMaterial ?? _ground.MaterialOverride as ShaderMaterial;
        if (groundMaterial is not null)
        {
            if (hd)
            {
                var normals = new Godot.Collections.Array<Image>();
                foreach (Image layer in prepared)
                {
                    normals.Add(HdTextures.ReliefOf(layer, true));
                }

                var normalArray = new Texture2DArray();
                normalArray.CreateFromImages(normals);
                groundMaterial.SetShaderParameter("ground_normals", normalArray);
            }

            groundMaterial.SetShaderParameter("has_normals", hd);
        }

        return textures;
    }

    /// <summary>After F2: puts the ground pictures of the other look in place.</summary>
    private void RebuildGroundTextures(bool force = false)
    {
        bool same = _groundLayersHd == GameSettings.Hd && (!GameSettings.Hd || _groundLayersAi == HdTextures.UseAi);
        if (_groundLayers is null || (same && !force) || _ground.MaterialOverride is not ShaderMaterial material)
        {
            return;
        }

        material.SetShaderParameter("ground_textures", MakeGroundTextures(GameSettings.Hd));
    }

    private static Image PrepareLayer(Image image, int side)
    {
        if (image.GetFormat() != Image.Format.Rgba8)
        {
            image.Convert(Image.Format.Rgba8);
        }

        if (image.GetWidth() != side || image.GetHeight() != side)
        {
            image.Resize(side, side, Image.Interpolation.Lanczos);
        }

        image.GenerateMipmaps();
        return image;
    }

    private static Color FallbackColor(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("water") || lower.Contains("coral"))
        {
            return new Color(0.16f, 0.34f, 0.42f);
        }

        if (lower.Contains("cliff") || lower.Contains("xsp"))
        {
            return new Color(0.45f, 0.42f, 0.38f);
        }

        if (lower.Contains("sand"))
        {
            return new Color(0.72f, 0.64f, 0.45f);
        }

        return new Color(0.33f, 0.47f, 0.22f);
    }

    private static ArrayMesh BuildMesh(ScenarioTerrain terrain, Dictionary<byte, int> layerOfId, out Aabb bounds, out bool hasWater)
    {
        int size = terrain.GridSize;
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var layers = new List<Vector2>();
        var extraLayers = new List<Vector2>();
        var weights = new List<Color>();
        bool any = false;
        bounds = default;
        hasWater = false;

        // Corner order: 0 = (c, r), 1 = (c + 1, r), 2 = (c + 1, r + 1), 3 = (c, r + 1).
        Span<int> columns = stackalloc int[4];
        Span<int> rows = stackalloc int[4];
        Span<int> order = stackalloc int[6] { 0, 3, 2, 0, 2, 1 };

        for (int row = 0; row < size - 1; row++)
        {
            for (int column = 0; column < size - 1; column++)
            {
                if (!terrain.HasPoint(column, row) || !terrain.HasPoint(column + 1, row)
                    || !terrain.HasPoint(column + 1, row + 1) || !terrain.HasPoint(column, row + 1))
                {
                    continue;
                }

                columns[0] = column; rows[0] = row;
                columns[1] = column + 1; rows[1] = row;
                columns[2] = column + 1; rows[2] = row + 1;
                columns[3] = column; rows[3] = row + 1;

                for (int triangle = 0; triangle < 2; triangle++)
                {
                    int a = order[triangle * 3];
                    int b = order[(triangle * 3) + 1];
                    int c = order[(triangle * 3) + 2];
                    var triangleLayers = new Vector3(
                        layerOfId[terrain.GetTerrainId(columns[a], rows[a])],
                        layerOfId[terrain.GetTerrainId(columns[b], rows[b])],
                        layerOfId[terrain.GetTerrainId(columns[c], rows[c])]);

                    for (int corner = 0; corner < 3; corner++)
                    {
                        int index = order[(triangle * 3) + corner];
                        int pointColumn = columns[index];
                        int pointRow = rows[index];
                        float height = terrain.GetHeight(pointColumn, pointRow);
                        Vector3 position = ToWorld(pointColumn, pointRow, height);

                        vertices.Add(position);
                        normals.Add(SlopeNormal(terrain, pointColumn, pointRow));
                        layers.Add(new Vector2(triangleLayers.X, triangleLayers.Y));
                        extraLayers.Add(new Vector2(triangleLayers.Z, 0f));
                        weights.Add(new Color(corner == 0 ? 1f : 0f, corner == 1 ? 1f : 0f, corner == 2 ? 1f : 0f));

                        bounds = any ? bounds.Expand(position) : new Aabb(position, Vector3.Zero);
                        any = true;
                        hasWater |= height < 0f;
                    }
                }
            }
        }

        var mesh = new ArrayMesh();
        if (!any)
        {
            return mesh;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = layers.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV2] = extraLayers.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = weights.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>A flat sheet at sea level that covers only the map cells that dip below it.</summary>
    private static ArrayMesh BuildWaterMesh(ScenarioTerrain terrain)
    {
        int size = terrain.GridSize;
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var depths = new List<Vector2>();

        for (int row = 0; row < size - 1; row++)
        {
            for (int column = 0; column < size - 1; column++)
            {
                if (!terrain.HasPoint(column, row) || !terrain.HasPoint(column + 1, row)
                    || !terrain.HasPoint(column + 1, row + 1) || !terrain.HasPoint(column, row + 1))
                {
                    continue;
                }

                float lowest = Math.Min(
                    Math.Min(terrain.GetHeight(column, row), terrain.GetHeight(column + 1, row)),
                    Math.Min(terrain.GetHeight(column + 1, row + 1), terrain.GetHeight(column, row + 1)));
                if (lowest >= 0f)
                {
                    continue;
                }

                Vector3 a = ToWorld(column, row, 0f);
                Vector3 b = ToWorld(column + 1, row, 0f);
                Vector3 c = ToWorld(column + 1, row + 1, 0f);
                Vector3 d = ToWorld(column, row + 1, 0f);
                vertices.AddRange(new[] { a, d, c, a, c, b });

                // How deep the water is at each corner goes along, for the shore foam and for
                // how much of the bed shows through.
                float da = Math.Max(0f, -terrain.GetHeight(column, row));
                float db = Math.Max(0f, -terrain.GetHeight(column + 1, row));
                float dc = Math.Max(0f, -terrain.GetHeight(column + 1, row + 1));
                float dd = Math.Max(0f, -terrain.GetHeight(column, row + 1));
                depths.AddRange(new[] { new Vector2(da, 0f), new Vector2(dd, 0f), new Vector2(dc, 0f), new Vector2(da, 0f), new Vector2(dc, 0f), new Vector2(db, 0f) });
                for (int i = 0; i < 6; i++)
                {
                    normals.Add(Vector3.Up);
                }
            }
        }

        var mesh = new ArrayMesh();
        if (vertices.Count == 0)
        {
            return mesh;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = depths.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>
    /// Grid position to world space. Game space has Z up and rows along +Y; like the model
    /// conversion this is a pure rotation, so rows run along -Z.
    /// </summary>
    public static Vector3 ToWorld(float column, float row, float height) =>
        new(column * GridSpacing, height, -row * GridSpacing);

    private static Vector3 SlopeNormal(ScenarioTerrain terrain, int column, int row)
    {
        float here = terrain.GetHeight(column, row);
        float left = terrain.HasPoint(column - 1, row) ? terrain.GetHeight(column - 1, row) : here;
        float right = terrain.HasPoint(column + 1, row) ? terrain.GetHeight(column + 1, row) : here;
        float up = terrain.HasPoint(column, row - 1) ? terrain.GetHeight(column, row - 1) : here;
        float down = terrain.HasPoint(column, row + 1) ? terrain.GetHeight(column, row + 1) : here;
        return new Vector3(left - right, 2f * GridSpacing, down - up).Normalized();
    }

    private void BuildScene()
    {
        var sky = new Sky
        {
            SkyMaterial = new ProceduralSkyMaterial
            {
                SkyTopColor = new Color(0.25f, 0.42f, 0.72f),
                SkyHorizonColor = new Color(0.68f, 0.76f, 0.86f),
                GroundBottomColor = new Color(0.12f, 0.14f, 0.16f),
                GroundHorizonColor = new Color(0.68f, 0.76f, 0.86f),
            },
        };

        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.8f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
        };
        SetUpFog(environment);
        _viewport.AddChild(new WorldEnvironment { Environment = environment });

        _sun = new DirectionalLight3D
        {
            ShadowEnabled = true,
            LightEnergy = 1.4f,
            LightColor = new Color(1f, 0.96f, 0.88f),
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowMaxDistance = 300f,
            ShadowBias = 0.08f,
            ShadowNormalBias = 2.5f,
            RotationDegrees = new Vector3(-35f, -35f, 0f),
        };
        _viewport.AddChild(_sun);

        _ground = new MeshInstance3D();
        _viewport.AddChild(_ground);

        _water = new MeshInstance3D
        {
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(0.10f, 0.30f, 0.42f, 0.72f),
                Roughness = 0.08f,
                Metallic = 0.2f,
            },
        };
        _viewport.AddChild(_water);

        _scenery = new Node3D();
        _viewport.AddChild(_scenery);

        _camera = new Camera3D { Fov = 25f, Near = 0.2f, Far = 6000f, Current = true };
        _viewport.AddChild(_camera);
    }

    private void BuildControls()
    {
        var bar = new HBoxContainer();
        _controlBar = bar;
        AddChild(bar);

        _waterBox = new CheckBox { Text = "Water", ButtonPressed = true };
        _waterBox.Toggled += pressed => _water.Visible = pressed && !_waterBox.Disabled;
        bar.AddChild(_waterBox);

        _sceneryBox = new CheckBox { Text = "Objects", ButtonPressed = true };
        _sceneryBox.Toggled += pressed => _scenery.Visible = pressed;
        bar.AddChild(_sceneryBox);

        bar.AddChild(new Label { Text = "   Sun height" });
        _sunSlider = new HSlider { MinValue = 8, MaxValue = 85, Value = 35, CustomMinimumSize = new Vector2(220f, 0f) };
        _sunSlider.ValueChanged += value => _sun.RotationDegrees = new Vector3(-(float)value, -35f, 0f);
        bar.AddChild(_sunSlider);

        _playBox = new CheckBox { Text = "Play test" };
        _playBox.Toggled += pressed =>
        {
            if (pressed)
            {
                StartPlay();
            }
            else
            {
                StopPlay();
            }
        };
        bar.AddChild(_playBox);

        // Clipped so a long line can never push the window's layout wider than the screen.
        _helpLabel = new Label { Text = ViewHelp, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        bar.AddChild(_helpLabel);

        _infoLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_infoLabel);
    }

    /// <summary>Moves the camera to look at one grid position from the given distance.</summary>
    public void FocusOn(float column, float row, float distance, float? yaw = null, float? pitch = null)
    {
        _target = ToWorld(column, row, 0f);
        _distance = distance;
        _yaw = yaw ?? _yaw;
        _pitch = pitch ?? _pitch;
        UpdateCamera();
    }

    /// <summary>
    /// Moves the camera to the middle unit of one player (by its position in the player list).
    /// Returns false when that player has no units on the map.
    /// </summary>
    public bool FocusOnPlayer(int playerIndex, float distance)
    {
        var units = new List<ScenarioObject>();
        foreach (ScenarioObject item in _objects.Objects)
        {
            if (item.IsUnit && item.PlayerIndex == playerIndex)
            {
                units.Add(item);
            }
        }

        if (units.Count == 0)
        {
            return false;
        }

        units.Sort((a, b) => (a.X + a.Y).CompareTo(b.X + b.Y));
        ScenarioObject middle = units[units.Count / 2];
        FocusOn(middle.X, middle.Y, distance);
        return true;
    }

    /// <summary>Lowest height the camera may have over a spot: a little above the ground or the water there.</summary>
    private float CameraFloor(Vector3 position)
    {
        const float Clearance = 0.6f;
        float column = position.X / GridSpacing;
        float row = -position.Z / GridSpacing;
        return Math.Max(GroundHeight(column, row), 0f) + Clearance;
    }

    private void UpdateCamera()
    {
        WrapCameraTarget();
        _pitch = Math.Clamp(_pitch, 0.08f, 1.5f);
        _distance = Math.Clamp(_distance, 2f, 3000f);
        var offset = new Vector3(
            Mathf.Sin(_yaw) * Mathf.Cos(_pitch),
            Mathf.Sin(_pitch),
            Mathf.Cos(_yaw) * Mathf.Cos(_pitch)) * _distance;
        Vector3 position = _target + offset;
        // The camera stays above the ground: where the land rises under it, it is lifted over it.
        float floor = CameraFloor(position);
        if (position.Y < floor)
        {
            position.Y = floor;
        }

        _camera.Position = position;
        _camera.LookAt(_target, Vector3.Up);
        UpdateSky();
    }

    private void OnViewportInput(InputEvent inputEvent)
    {
        if (_world is not null)
        {
            OnPlayInput(inputEvent);
            return;
        }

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
                // Pan along the ground so the view does not sink into the terrain.
                Basis basis = _camera.GlobalTransform.Basis;
                Vector3 right = new Vector3(basis.X.X, 0f, basis.X.Z).Normalized();
                Vector3 forward = new Vector3(-basis.Z.X, 0f, -basis.Z.Z).Normalized();
                float scale = _distance * 0.0015f;
                _target += (-right * motion.Relative.X * scale) + (forward * motion.Relative.Y * scale);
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
}
