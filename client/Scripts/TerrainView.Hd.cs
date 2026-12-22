using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The HD look, switched with F2 or on the Video tab of the settings. Off, the map is drawn as
/// the original game draws it. On, Godot's modern lighting is used: ray-traced global
/// illumination (SDFGI) or screen-space bounced light, ambient occlusion, screen-space
/// reflections, sharper and softer shadows, bloom and volumetric fog with sun shafts. The water
/// gets rolling waves that ships ride, real refraction of the bed and reflections found by
/// marching rays through the depth buffer, and a mist rolls along the ground and swirls round
/// moving units and explosions, which also light up what is around them.
/// Everything here is drawing only: the simulation never hears of it, so it stays the same on
/// every computer whatever each player picks.
/// </summary>
public partial class TerrainView
{
    /// <summary>
    /// The waves, shared by the water and by everything that floats so that ships ride the very
    /// surface that is drawn. <c>hd_waves.x</c> is the wave height (0 when HD or waves are off).
    /// <c>water_depth</c> holds the depth of the water at each grid point, so the waves die down
    /// in the shallows.
    /// </summary>
    internal const string WaveShaderCode = @"
global uniform vec4 hd_waves;
global uniform sampler2D water_depth;
global uniform vec4 water_area;
// Depth of the water under a point, in map units (deep water when the map has no depth map).
float water_depth_at(vec3 world) {
    if (water_area.x < 0.5) {
        return 6.0;
    }
    vec2 uv = (vec2(world.x, -world.z) + 0.5) / water_area.yz;
    if (water_area.w > 0.5) {
        uv = fract(uv);
    }
    return textureLod(water_depth, uv, 0.0).r * 8.0;
}
// How much of the full wave a spot gets: none at the shore line, all of it a little way out.
float wave_fade(float depth) {
    return smoothstep(0.03, 0.7, depth);
}
// Four swells, each running its own way: height (x) and slope along x (y) and z (z).
vec3 wave_at(vec2 p, float t) {
    vec3 sum = vec3(0.0);
    vec2 dirs[4] = vec2[4](vec2(0.86, 0.5), vec2(-0.34, 0.94), vec2(0.97, -0.24), vec2(-0.7, -0.71));
    float lengths[4] = float[4](17.0, 11.0, 7.0, 4.3);
    float shares[4] = float[4](0.45, 0.3, 0.17, 0.08);
    for (int i = 0; i < 4; i++) {
        float k = 6.2831853 / lengths[i];
        float speed = sqrt(9.8 / k) * 0.45;
        float phase = (dot(dirs[i], p) - (speed * t)) * k + (float(i) * 1.7);
        sum.x += shares[i] * sin(phase);
        sum.yz += shares[i] * k * cos(phase) * dirs[i];
    }
    return sum * hd_waves.x;
}
";

    /// <summary>
    /// The HD water. It keeps the game's own pictures for its colour, foam and shore waves, and
    /// adds rolling waves, refraction of the bed that darkens with real depth, a sun glint, foam
    /// on the crests and reflections found by marching the reflected ray through the depth
    /// buffer (the sky picture fills in where the ray leaves the screen).
    /// </summary>
    private const string HdWaterShader = @"
shader_type spatial;
render_mode blend_mix, cull_back, depth_draw_opaque, specular_schlick_ggx;
uniform sampler2D waves : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D ripples : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D bump : repeat_enable, filter_linear_mipmap;
uniform sampler2D sky : source_color, repeat_enable, filter_linear_mipmap;
uniform sampler2D foam : source_color, repeat_enable, filter_linear_mipmap;
uniform sampler2D shore : source_color, repeat_enable, filter_linear_mipmap;
uniform sampler2DArray caustics : repeat_enable, filter_linear_mipmap;
uniform sampler2D screen : hint_screen_texture, filter_linear_mipmap, repeat_disable;
uniform sampler2D scene_depth : hint_depth_texture, filter_nearest, repeat_disable;
uniform bool has_waves = false;
uniform bool has_ripples = false;
uniform bool has_sky = false;
uniform bool has_foam = false;
uniform bool has_shore = false;
uniform bool has_caustics = false;
uniform bool reflections = true;
uniform float shore_depth = 0.4;
uniform vec3 sky_tint : source_color = vec3(1.0);
uniform vec3 deep_colour : source_color = vec3(0.04, 0.17, 0.27);
uniform vec3 shallow_colour : source_color = vec3(0.1, 0.36, 0.42);
" + WaveShaderCode + FogShaderCode + @"
varying vec3 place;
varying float depth;
varying vec3 swell;
void vertex() {
    place = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    depth = UV.x;
    swell = wave_at(place.xz, TIME) * wave_fade(depth);
    VERTEX.y += swell.x;
    place.y += swell.x;
    NORMAL = normalize(vec3(-swell.y, 1.0, -swell.z));
}

float linear_depth(vec2 uv, mat4 inv_projection) {
    float raw = textureLod(scene_depth, uv, 0.0).r;
    vec4 view = inv_projection * vec4((uv * 2.0) - 1.0, raw, 1.0);
    return -view.z / view.w;
}

void fragment() {
    vec2 uv = place.xz / 10.0;
    float h1 = texture(bump, (uv * 0.55) + vec2(TIME * 0.013, TIME * 0.007)).r;
    float h2 = texture(bump, (uv * 0.9) + vec2(-TIME * 0.009, TIME * 0.011)).r;
    vec2 bend = vec2(h1 - 0.5, h2 - 0.5);

    // The surface: the swell's own slope plus the fine ripples of the bump picture.
    vec3 normal_world = normalize(vec3(-swell.y + (bend.x * 0.35), 1.0, -swell.z + (bend.y * 0.35)));
    vec3 view_dir = normalize(CAMERA_POSITION_WORLD - place);
    float facing = clamp(dot(normal_world, view_dir), 0.0, 1.0);
    float fresnel = 0.02 + (0.98 * pow(1.0 - facing, 5.0));

    // What lies under the water, bent by the surface, and how much water the light crosses.
    float surface_depth = -(VIEW_MATRIX * vec4(place, 1.0)).z;
    vec2 bent_uv = clamp(SCREEN_UV + (normal_world.xz * 0.025), vec2(0.001), vec2(0.999));
    float under = linear_depth(bent_uv, INV_PROJECTION_MATRIX) - surface_depth;
    if (under < 0.0) {
        bent_uv = SCREEN_UV;
        under = linear_depth(SCREEN_UV, INV_PROJECTION_MATRIX) - surface_depth;
    }
    under = max(under, 0.0);
    vec3 bed = textureLod(screen, bent_uv, 0.0).rgb;

    // The water's own colour, from the game's picture where there is one.
    vec3 body = mix(shallow_colour, deep_colour, smoothstep(0.0, 0.8, depth));
    if (has_waves) {
        vec3 pic = texture(waves, uv + (bend * 0.03) + vec2(TIME * 0.011, TIME * 0.006)).rgb;
        body = mix(body, pic * vec3(0.55, 0.75, 0.85), 0.45);
    }
    if (has_ripples) {
        vec4 top = texture(ripples, (uv * 1.6) + (bend * 0.04) + vec2(-TIME * 0.017, TIME * 0.012));
        body = mix(body, top.rgb * 0.8, top.a * 0.25);
    }
    float shallow = 1.0 - smoothstep(0.0, shore_depth * 1.6, depth);
    if (has_caustics) {
        float frame = mod(floor(TIME * 14.0), 32.0);
        float light = texture(caustics, vec3((uv * 2.4) + (bend * 0.02), frame)).r;
        bed += vec3(0.9, 1.0, 0.95) * max(0.0, light - 0.28) * 0.35 * (1.0 - smoothstep(0.0, 2.0, under));
    }
    // Light is soaked up on its way through the water: the bed fades into the water's colour.
    vec3 absorb = exp(-vec3(1.5, 0.75, 0.55) * under * 3.2);
    vec3 through = absorb * 0.85;

    // The reflection: the reflected ray is marched through the depth buffer until it passes
    // behind something drawn; the sky picture stands in where it leaves the screen.
    vec3 ray = reflect(-view_dir, normal_world);
    vec3 above = vec3(0.55, 0.68, 0.8);
    if (has_sky) {
        vec2 sky_uv = (place.xz * 0.012) + (ray.xz * 0.35) + (bend * 0.08);
        above = texture(sky, sky_uv).rgb;
    }
    above *= sky_tint;
    vec3 reflected = above;
    if (reflections) {
        float step_length = max(0.25, surface_depth * 0.012);
        vec3 p = place;
        float hit = 0.0;
        vec2 hit_uv = vec2(0.0);
        for (int i = 0; i < 40; i++) {
            p += ray * step_length;
            step_length *= 1.08;
            vec4 clip = PROJECTION_MATRIX * (VIEW_MATRIX * vec4(p, 1.0));
            if (clip.w <= 0.0) {
                break;
            }
            vec2 ruv = ((clip.xy / clip.w) * 0.5) + 0.5;
            if (ruv.x < 0.0 || ruv.y < 0.0 || ruv.x > 1.0 || ruv.y > 1.0) {
                break;
            }
            float ray_depth = -(VIEW_MATRIX * vec4(p, 1.0)).z;
            float scene = linear_depth(ruv, INV_PROJECTION_MATRIX);
            float behind = ray_depth - scene;
            if (behind > 0.0 && behind < (step_length * 3.0) + 0.5) {
                // Halve back and forth a few times to find the crossing.
                vec3 lo = p - (ray * step_length);
                vec3 hi = p;
                for (int j = 0; j < 5; j++) {
                    vec3 mid = (lo + hi) * 0.5;
                    vec4 mclip = PROJECTION_MATRIX * (VIEW_MATRIX * vec4(mid, 1.0));
                    vec2 muv = ((mclip.xy / mclip.w) * 0.5) + 0.5;
                    if (-(VIEW_MATRIX * vec4(mid, 1.0)).z > linear_depth(muv, INV_PROJECTION_MATRIX)) {
                        hi = mid;
                        ruv = muv;
                    } else {
                        lo = mid;
                    }
                }
                vec2 edge = smoothstep(0.0, 0.08, ruv) * (1.0 - smoothstep(0.92, 1.0, ruv));
                hit = edge.x * edge.y * (1.0 - (float(i) / 40.0));
                hit_uv = ruv;
                break;
            }
        }
        if (hit > 0.0) {
            reflected = mix(above, textureLod(screen, hit_uv, 0.0).rgb, hit);
        }
    }

    // The water's own colour is lit by the sun (so shadows fall on it and night darkens it);
    // the bed seen through it and the reflection are already lit pictures of the scene.
    vec3 colour = body * (1.0 - through) * (1.0 - fresnel);
    vec3 glow = ((bed * through) * (1.0 - fresnel)) + (reflected * fresnel);

    // Foam: on the crests of the bigger waves, and the game's lace along the shore.
    // Only high seas break into white caps, in streaks broken up by the ripples.
    float crest = hd_waves.x > 0.3 ? smoothstep(0.7, 0.95, swell.x / hd_waves.x) * smoothstep(0.0, 0.15, bend.x + bend.y) : 0.0;
    float along = (place.x + place.z) * 0.11;
    float near = clamp(depth / shore_depth, 0.0, 1.0);
    if (has_foam) {
        float breathe = 0.5 + (0.5 * sin((TIME * 0.7) + (along * 0.6)));
        float band = (1.0 - smoothstep(0.0, 0.5 + (0.25 * breathe), near)) * smoothstep(0.0, 0.06, near);
        vec4 lace = texture(foam, vec2(along + (bend.x * 0.15), 0.35 + (near * 0.5) + (bend.y * 0.1)));
        vec4 cap = texture(foam, (place.xz * 0.55) + (bend * 0.3));
        float amount = max(lace.a * band * 0.85, smoothstep(0.4, 0.9, cap.a) * crest * 0.3);
        colour = mix(colour, lace.rgb, amount);
        glow *= 1.0 - amount;
    } else {
        colour = mix(colour, vec3(0.9), crest * 0.2);
        glow *= 1.0 - (crest * 0.2);
    }
    if (has_shore) {
        for (int i = 0; i < 2; i++) {
            float beat = fract((TIME * 0.11) + (float(i) * 0.5) + (sin(along * 0.35) * 0.08));
            float crest_line = 1.0 - beat;
            float v = (near - crest_line) / 0.55;
            if (v > 0.0 && v < 1.0 && near < 0.999) {
                vec4 wave = texture(shore, vec2((along * 0.5) + (float(i) * 0.37), v));
                float amount = wave.a * sin(beat * 3.14159) * 0.75 * (1.0 - smoothstep(0.75, 1.0, near));
                colour = mix(colour, wave.rgb, amount);
                glow *= 1.0 - amount;
            }
        }
    }

    // Where the water meets the land, it thins away into the bed instead of ending in a line.
    float edge_alpha = smoothstep(0.0, 0.12, under);

    vec2 fog = fog_state(place);
    float edge = edge_fade(place);
    ALBEDO = fog_albedo(colour, fog) * edge;
    EMISSION = (fog_albedo(glow, fog) + fog_haze(fog, place)) * edge;
    NORMAL = (VIEW_MATRIX * vec4(normal_world, 0.0)).xyz;
    ALPHA = mix(1.0, edge_alpha, fog.x);
    // The sun glints off the ripples in sparkles instead of one smooth spot.
    ROUGHNESS = 0.18;
    SPECULAR = 0.25 * fog.y * edge * smoothstep(0.5, 0.75, (h1 + h2) * 0.5 + (bend.x * 0.5));
    METALLIC = 0.0;
}
";

    /// <summary>
    /// Ground mist: a layer of fog over the whole map that drifts with the wind, thins with
    /// height and is stirred into eddies by the units moving through it and by explosions.
    /// </summary>
    private const string MistShader = @"
shader_type fog;
uniform float density = 0.35;
uniform float height = 1.3;
uniform vec3 tint : source_color = vec3(0.86, 0.88, 0.9);
// One stir per texel: x, z, turn, reach (an array uniform crashes Godot's fog shaders).
uniform sampler2D stirs : filter_nearest, repeat_disable;
uniform int stir_count = 0;

float hash(vec3 q) {
    vec3 p = fract((q * 0.3183099) + 0.1) * 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}
float noise(vec3 x) {
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - (2.0 * f));
    return mix(mix(mix(hash(i), hash(i + vec3(1.0, 0.0, 0.0)), f.x),
                   mix(hash(i + vec3(0.0, 1.0, 0.0)), hash(i + vec3(1.0, 1.0, 0.0)), f.x), f.y),
               mix(mix(hash(i + vec3(0.0, 0.0, 1.0)), hash(i + vec3(1.0, 0.0, 1.0)), f.x),
                   mix(hash(i + vec3(0.0, 1.0, 1.0)), hash(i + vec3(1.0, 1.0, 1.0)), f.x), f.y), f.z);
}

void fog() {
    vec3 p = WORLD_POSITION;
    float clear = 0.0;
    // Each stir turns the mist round itself, most at its middle, and thins it there a little.
    for (int i = 0; i < stir_count; i++) {
        vec4 stir = texelFetch(stirs, ivec2(i, 0), 0);
        vec2 d = p.xz - stir.xy;
        float r2 = dot(d, d);
        float reach = stir.w;
        float pull = exp(-r2 / (reach * reach));
        float turn = stir.z * pull;
        float c = cos(turn);
        float s = sin(turn);
        p.xz = stir.xy + vec2((c * d.x) - (s * d.y), (s * d.x) + (c * d.y));
        clear = max(clear, pull * min(1.0, abs(stir.z)) * 0.6);
    }
    vec3 wind = vec3(TIME * 0.35, 0.0, TIME * 0.12);
    float n = (noise((p + wind) * 0.18) * 0.65) + (noise((p * 0.47) - (wind * 1.7)) * 0.35);
    float layer = exp(-max(WORLD_POSITION.y, 0.0) / height);
    DENSITY = density * smoothstep(0.35, 0.8, n) * layer * (1.0 - clear);
    ALBEDO = tint;
}
";

    /// <summary>The smoke of an explosion: a rolling ball that rises, spreads and thins away, hot at first.</summary>
    private const string SmokeShader = @"
shader_type fog;
uniform float age = 0.0;
uniform float life = 5.0;
uniform float heat = 1.0;

float hash(vec3 q) {
    vec3 p = fract((q * 0.3183099) + 0.1) * 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}
float noise(vec3 x) {
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - (2.0 * f));
    return mix(mix(mix(hash(i), hash(i + vec3(1.0, 0.0, 0.0)), f.x),
                   mix(hash(i + vec3(0.0, 1.0, 0.0)), hash(i + vec3(1.0, 1.0, 0.0)), f.x), f.y),
               mix(mix(hash(i + vec3(0.0, 0.0, 1.0)), hash(i + vec3(1.0, 0.0, 1.0)), f.x),
                   mix(hash(i + vec3(0.0, 1.0, 1.0)), hash(i + vec3(1.0, 1.0, 1.0)), f.x), f.y), f.z);
}

void fog() {
    float t = clamp(age / life, 0.0, 1.0);
    // Turn the smoke about its upright axis as it rises, so it rolls.
    vec3 q = UVW - vec3(0.5);
    float turn = (age * 0.9) + (q.y * 2.0);
    q.xz = mat2(vec2(cos(turn), sin(turn)), vec2(-sin(turn), cos(turn))) * q.xz;
    float n = (noise((q * 5.0) + vec3(0.0, -age * 0.8, 0.0)) * 0.6) + (noise((q * 11.0) + vec3(age * 0.5)) * 0.4);
    float ball = clamp(-SDF * 4.0, 0.0, 1.0);
    DENSITY = ball * smoothstep(0.3, 0.75, n) * 3.0 * (1.0 - t) * (1.0 - t);
    float hot = heat * (1.0 - smoothstep(0.0, 0.08, t));
    ALBEDO = mix(vec3(0.32, 0.3, 0.28), vec3(0.2), t);
    EMISSION = vec3(1.8, 0.75, 0.2) * hot * ball;
}
";

    private const int MaxSmoke = 12;
    private const int MaxHdLights = 10;
    private const int MaxStirs = 32;

    private sealed class Smoke
    {
        public required FogVolume Node { get; init; }

        public required ShaderMaterial Material { get; init; }

        public float Age { get; set; }

        public float Life { get; set; }

        public float Size { get; set; }
    }

    private sealed class HdLight
    {
        public required OmniLight3D Node { get; init; }

        public float Age { get; set; }

        public float Life { get; set; }

        public float Energy { get; set; }
    }

    private readonly List<Smoke> _smoke = new();
    private readonly List<HdLight> _hdLights = new();
    private readonly List<(Vector3 At, float Age, float Size)> _blasts = new();
    private readonly Vector4[] _stirs = new Vector4[MaxStirs];
    private ShaderMaterial? _hdWater;
    private Material? _originalWater;
    private FogVolume? _mist;
    private ShaderMaterial? _mistMaterial;
    private Shader? _smokeShader;
    private Label? _graphicsNotice;
    private float _noticeLeft;
    private bool _hdOn;
    private bool _hdGlobalsReady;
    private ImageTexture? _waterDepthTexture;
    private Image? _stirImage;
    private ImageTexture? _stirTexture;

    /// <summary>Fog volumes (mist, smoke) exist only in the Forward+ renderer; the compatibility one would complain.</summary>
    private static bool SupportsVolumes => RenderingServer.GetCurrentRenderingMethod() == "forward_plus";

    /// <summary>True while the HD look is on.</summary>
    public bool HdActive => _hdOn;

    /// <summary>Makes the waves' shared shader values exist before any shader that reads them is built.</summary>
    private void EnsureHdGlobals()
    {
        if (_hdGlobalsReady)
        {
            return;
        }

        _hdGlobalsReady = true;
        Image blank = Image.CreateEmpty(1, 1, false, Image.Format.R8);
        blank.Fill(Colors.Black);
        _waterDepthTexture = ImageTexture.CreateFromImage(blank);
        RenderingServer.GlobalShaderParameterSet("water_depth", _waterDepthTexture);
        RenderingServer.GlobalShaderParameterSet("water_area", new Vector4(0f, 1f, 1f, 0f));
        RenderingServer.GlobalShaderParameterSet("hd_waves", Vector4.Zero);
    }

    /// <summary>Hooks the view up to the graphics settings; called once the scene is built.</summary>
    private void SetUpHd()
    {
        EnsureHdGlobals();
        GameSettings.GraphicsChanged += OnGraphicsChanged;
        HdTextures.GroundReady += OnGroundReady;
        TreeExiting += () =>
        {
            GameSettings.GraphicsChanged -= OnGraphicsChanged;
            HdTextures.GroundReady -= OnGroundReady;
        };
        _graphicsNotice = new Label
        {
            Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            OffsetLeft = -300f,
            OffsetRight = 300f,
            OffsetTop = 90f,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _graphicsNotice.AddThemeFontSizeOverride("font_size", 22);
        _graphicsNotice.AddThemeColorOverride("font_color", new Color(0.93f, 0.79f, 0.03f));
        _graphicsNotice.AddThemeColorOverride("font_shadow_color", Colors.Black);
        _graphicsNotice.AddThemeConstantOverride("shadow_offset_x", 2);
        _graphicsNotice.AddThemeConstantOverride("shadow_offset_y", 2);

        // Over the map: a child of the view itself would be stacked under the map like a row.
        _container.AddChild(_graphicsNotice);
        ApplyGraphics();
    }

    /// <summary>AI copies of ground layers came in: pack the HD ground again with them.</summary>
    private void OnGroundReady()
    {
        if (IsInstanceValid(this) && GameSettings.Hd)
        {
            RebuildGroundTextures(true);
        }
    }

    private void OnGraphicsChanged()
    {
        if (IsInstanceValid(this))
        {
            ApplyGraphics();
        }
    }

    /// <summary>F2 switches between the original look and HD, in a match or in the scenario viewer.</summary>
    private bool HandleGraphicsKey(InputEventKey key)
    {
        if (key.Keycode != Key.F2 || !IsVisibleInTree())
        {
            return false;
        }

        GameSettings.ToggleHd();
        if (_graphicsNotice is not null)
        {
            _graphicsNotice.Text = GameSettings.Hd ? "HD graphics (F2 for the original look)" : "Original graphics (F2 for HD)";
            _graphicsNotice.Visible = true;
            _noticeLeft = 2.5f;
        }

        return true;
    }

    private RenderingServer.ShadowQuality? _shadowFilter;
    private int _shadowAtlas;

    /// <summary>Puts the original look or the HD look, with the player's finer choices, in place.</summary>
    private void ApplyGraphics()
    {
        bool hd = GameSettings.Hd;
        HdOptions choices = GameSettings.HdChoices;
        _hdOn = hd;
        EnsureHdGlobals();
        HdTextures.Apply(hd, choices.Upscaler >= 1, choices.Upscaler == 2);
        HdModels.Apply(hd ? choices.ModelDetail : 0);
        RenderingServer.GlobalShaderParameterSet("hd_relief", hd ? HdOptions.ReliefDepth(choices.Relief) : 0f);
        RebuildGroundTextures();

        if (_environment is { } environment)
        {
            environment.SsaoEnabled = hd && choices.AmbientOcclusion;
            environment.SsaoRadius = 1.2f;
            environment.SsaoIntensity = 1.6f;
            environment.SsaoDetail = 0.6f;
            environment.SsaoLightAffect = 0.15f;

            environment.SsilEnabled = hd && choices.Lighting == 1;
            environment.SsilRadius = 4f;
            environment.SsilIntensity = 1.2f;

            environment.SdfgiEnabled = hd && choices.Lighting == 2;
            environment.SdfgiUseOcclusion = true;
            environment.SdfgiCascades = 4;
            environment.SdfgiMinCellSize = 0.4f;
            environment.SdfgiYScale = Godot.Environment.SdfgiyScale.Scale50Percent;
            environment.SdfgiEnergy = 0.9f;
            environment.SdfgiBounceFeedback = 0.4f;
            environment.SdfgiReadSkyLight = true;

            environment.SsrEnabled = hd && choices.Reflections;
            environment.SsrMaxSteps = 64;
            environment.SsrFadeIn = 0.15f;
            environment.SsrFadeOut = 2f;
            environment.SsrDepthTolerance = 0.4f;

            environment.GlowEnabled = hd && choices.Bloom;
            environment.GlowIntensity = 0.55f;
            environment.GlowStrength = 1f;
            environment.GlowBloom = 0.04f;
            environment.GlowHdrThreshold = 1.1f;
            environment.GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Softlight;

            environment.VolumetricFogEnabled = hd && choices.Fog > 0;
            environment.VolumetricFogDensity = 0.0004f;
            environment.VolumetricFogAlbedo = new Color(0.9f, 0.92f, 0.95f);
            environment.VolumetricFogAnisotropy = 0.6f;
            environment.VolumetricFogGIInject = 0.6f;
            environment.VolumetricFogSkyAffect = 0f;
            environment.VolumetricFogDetailSpread = 2f;
            environment.VolumetricFogTemporalReprojectionEnabled = true;
            environment.VolumetricFogTemporalReprojectionAmount = 0.85f;

            environment.AdjustmentEnabled = hd;
            environment.AdjustmentSaturation = 1.08f;
            environment.AdjustmentContrast = 1.04f;
        }

        // Sharper shadows with a soft edge that widens away from what casts them.
        _sun.LightAngularDistance = hd ? (choices.Shadows == 0 ? 0.5f : 0.9f) : 0f;
        _sun.ShadowBlur = hd ? 1.2f : 1f;
        _sun.LightVolumetricFogEnergy = 1.4f;
        int atlas = hd ? choices.Shadows switch { 2 => 8192, 1 => 8192, _ => 4096 } : 4096;
        if (_shadowAtlas != atlas)
        {
            _shadowAtlas = atlas;
            RenderingServer.DirectionalShadowAtlasSetSize(atlas, true);
        }

        // The shadow filter is the same in both looks: changing it makes the graphics card build
        // every material's shader again, which froze the game for a moment on each F2.
        RenderingServer.ShadowQuality filter = choices.Shadows switch { 2 => RenderingServer.ShadowQuality.SoftUltra, 1 => RenderingServer.ShadowQuality.SoftHigh, _ => RenderingServer.ShadowQuality.SoftMedium };
        if (_shadowFilter != filter)
        {
            _shadowFilter = filter;
            RenderingServer.DirectionalSoftShadowFilterSetQuality(filter);
            RenderingServer.PositionalSoftShadowFilterSetQuality(RenderingServer.ShadowQuality.SoftHigh);
        }

        float waves = hd ? HdOptions.WaveHeight(choices.Waves) : 0f;
        RenderingServer.GlobalShaderParameterSet("hd_waves", new Vector4(waves, 0f, 0f, 0f));
        ApplyWaterLook();

        if (_mist is not null)
        {
            _mist.Visible = hd && choices.Fog > 0;
            _mistMaterial?.SetShaderParameter("density", choices.Fog >= 2 ? 0.3f : 0.07f);
        }

        if (!hd || !choices.ExplosionLights)
        {
            foreach (HdLight light in _hdLights)
            {
                light.Node.QueueFree();
            }

            _hdLights.Clear();
        }

        if (!hd)
        {
            foreach (Smoke smoke in _smoke)
            {
                smoke.Node.QueueFree();
            }

            _smoke.Clear();
        }
    }

    /// <summary>Gives the water the HD material or the original one.</summary>
    private void ApplyWaterLook()
    {
        if (_water is null)
        {
            return;
        }

        if (_hdOn && _hdWater is not null)
        {
            if (_water.MaterialOverride != _hdWater)
            {
                _originalWater = _water.MaterialOverride;
                _water.MaterialOverride = _hdWater;
            }

            _hdWater.SetShaderParameter("reflections", GameSettings.HdChoices.Reflections);
        }
        else if (_water.MaterialOverride == _hdWater && _originalWater is not null)
        {
            _water.MaterialOverride = _originalWater;
        }
    }

    /// <summary>
    /// Builds the HD twin of the game's water material: the same pictures, the HD shader. Called
    /// after <see cref="ShowGameWater"/> made the original one.
    /// </summary>
    private void PrepareHdWater()
    {
        EnsureHdGlobals();
        _originalWater = _water.MaterialOverride;
        _hdWater = new ShaderMaterial { Shader = FoggedShader(HdWaterShader) };
        if (_originalWater is ShaderMaterial game)
        {
            foreach (string name in new[] { "waves", "ripples", "bump", "sky", "foam", "shore", "caustics" })
            {
                if (game.GetShaderParameter(name).Obj is Texture texture)
                {
                    _hdWater.SetShaderParameter(name, texture);
                }
            }

            foreach (string flag in new[] { "has_ripples", "has_sky", "has_foam", "has_shore", "has_caustics" })
            {
                _hdWater.SetShaderParameter(flag, game.GetShaderParameter(flag).AsBool());
            }

            _hdWater.SetShaderParameter("has_waves", game.GetShaderParameter("waves").Obj is Texture);
        }

        ApplyWaterLook();
    }

    /// <summary>
    /// Fills the depth map the waves read (how deep the water is at each grid point) and sizes
    /// the ground mist to the map.
    /// </summary>
    private void PrepareHdTerrain(ScenarioTerrain terrain)
    {
        EnsureHdGlobals();
        int size = terrain.GridSize;
        var bytes = new byte[size * size];
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                float height = terrain.HasPoint(column, row) ? terrain.GetHeight(column, row) : 0f;
                bytes[(row * size) + column] = (byte)Math.Clamp((int)MathF.Round(-height / 8f * 255f), 0, 255);
            }
        }

        Image image = Image.CreateFromData(size, size, false, Image.Format.R8, bytes);
        _waterDepthTexture = ImageTexture.CreateFromImage(image);
        RenderingServer.GlobalShaderParameterSet("water_depth", _waterDepthTexture);
        RenderingServer.GlobalShaderParameterSet("water_area", new Vector4(1f, size, size, Globe ? 1f : 0f));

        if (_mist is null && SupportsVolumes)
        {
            _mistMaterial = new ShaderMaterial { Shader = new Shader { Code = MistShader } };
            _mist = new FogVolume { Shape = RenderingServer.FogVolumeShape.Box, Material = _mistMaterial };
            _viewport.AddChild(_mist);
        }

        float span = (size - 1) * GridSpacing;
        if (_mist is null)
        {
            ApplyGraphics();
            return;
        }

        _mist.Size = new Vector3(span * 1.1f, 8f, span * 1.1f);
        _mist.Position = new Vector3(span * 0.5f, 2.5f, -span * 0.5f);
        ApplyGraphics();
    }

    /// <summary>Each frame: smoke, explosion light, the mist's stirs, the sky in the water and the notice.</summary>
    private void UpdateHd(float delta)
    {
        string progress = HdTextures.Progress;
        if (progress.Length > 0 && _graphicsNotice is not null)
        {
            // While the AI works, a quiet line says so; it fades out once the last texture is in.
            _graphicsNotice.Text = progress;
            _graphicsNotice.Visible = true;
            _noticeLeft = Math.Max(_noticeLeft, 1.5f);
        }

        if (_noticeLeft > 0f && _graphicsNotice is not null)
        {
            _noticeLeft -= delta;
            _graphicsNotice.Visible = _noticeLeft > 0f;
            _graphicsNotice.Modulate = new Color(1f, 1f, 1f, Math.Clamp(_noticeLeft, 0f, 1f));
        }

        if (!_hdOn)
        {
            return;
        }

        if (_environment is not null)
        {
            _environment.VolumetricFogLength = Math.Clamp(_distance * 2.2f, 64f, 1200f);
        }

        if (_hdWater is not null)
        {
            _hdWater.SetShaderParameter("sky_tint", _skyMaterial?.AlbedoColor ?? Colors.White);
        }

        for (int i = _smoke.Count - 1; i >= 0; i--)
        {
            Smoke smoke = _smoke[i];
            smoke.Age += delta;
            if (smoke.Age >= smoke.Life)
            {
                smoke.Node.QueueFree();
                _smoke.RemoveAt(i);
                continue;
            }

            float t = smoke.Age / smoke.Life;
            float grow = 0.6f + (1.6f * MathF.Sqrt(t));
            smoke.Node.Size = new Vector3(2.4f, 2.0f, 2.4f) * smoke.Size * grow;
            smoke.Node.Position += new Vector3(0.15f, 0.7f * (1f - t), 0.05f) * smoke.Size * delta;
            smoke.Material.SetShaderParameter("age", smoke.Age);
        }

        for (int i = _hdLights.Count - 1; i >= 0; i--)
        {
            HdLight light = _hdLights[i];
            light.Age += delta;
            if (light.Age >= light.Life)
            {
                light.Node.QueueFree();
                _hdLights.RemoveAt(i);
                continue;
            }

            float fade = 1f - (light.Age / light.Life);
            light.Node.LightEnergy = light.Energy * fade * fade;
        }

        for (int i = _blasts.Count - 1; i >= 0; i--)
        {
            (Vector3 at, float age, float size) = _blasts[i];
            age += delta;
            if (age > 6f)
            {
                _blasts.RemoveAt(i);
            }
            else
            {
                _blasts[i] = (at, age, size);
            }
        }

        UpdateMistStirs();
    }

    /// <summary>
    /// Sends the mist the places that stir it: recent explosions, then the moving units nearest
    /// the spot the camera looks at.
    /// </summary>
    private void UpdateMistStirs()
    {
        if (_mistMaterial is null || _mist is null || !_mist.Visible)
        {
            return;
        }

        int count = 0;
        foreach ((Vector3 at, float age, float size) in _blasts)
        {
            if (count >= MaxStirs)
            {
                break;
            }

            // A blast throws the mist round hard at first, settling as the smoke clears.
            float strength = 2.6f * MathF.Exp(-age * 0.6f);
            _stirs[count++] = new Vector4(at.X, at.Z, strength, (2.5f + (age * 1.5f)) * size);
        }

        if (_world is not null)
        {
            var near = new List<(float Distance, Vector4 Stir)>();
            foreach (PlayUnit unit in _playUnits)
            {
                Vector2 step = unit.Current - unit.Previous;
                float moved = step.Length();
                if (moved < 0.001f)
                {
                    continue;
                }

                Vector3 world = ToWorld(unit.Current.X, unit.Current.Y, 0f);
                float distance = new Vector2(world.X - _target.X, world.Z - _target.Z).LengthSquared();
                // Units turn the mist the way they move across it; faster ones stir it harder.
                float side = ((step.X * 0.7f) + (step.Y * 0.3f)) >= 0f ? 1f : -1f;
                near.Add((distance, new Vector4(world.X, world.Z, side * Math.Clamp(moved * 6f, 0.4f, 1.4f), 1.6f * Math.Max(1f, unit.Group.Scale))));
            }

            near.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            foreach ((float _, Vector4 stir) in near)
            {
                if (count >= MaxStirs)
                {
                    break;
                }

                _stirs[count++] = stir;
            }
        }

        var bytes = new byte[MaxStirs * 16];
        for (int i = 0; i < count; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 16), _stirs[i].X);
            BitConverter.TryWriteBytes(bytes.AsSpan((i * 16) + 4), _stirs[i].Y);
            BitConverter.TryWriteBytes(bytes.AsSpan((i * 16) + 8), _stirs[i].Z);
            BitConverter.TryWriteBytes(bytes.AsSpan((i * 16) + 12), _stirs[i].W);
        }

        if (_stirImage is null || _stirTexture is null)
        {
            _stirImage = Image.CreateFromData(MaxStirs, 1, false, Image.Format.Rgbaf, bytes);
            _stirTexture = ImageTexture.CreateFromImage(_stirImage);
            _mistMaterial.SetShaderParameter("stirs", _stirTexture);
        }
        else
        {
            _stirImage.SetData(MaxStirs, 1, false, Image.Format.Rgbaf, bytes);
            _stirTexture.Update(_stirImage);
        }

        _mistMaterial.SetShaderParameter("stir_count", count);
    }

    /// <summary>The HD part of an explosion: a light that flashes over what is near, rolling smoke and a stir in the mist.</summary>
    private void HdExplosion(Vector3 at, float size)
    {
        if (!_hdOn)
        {
            return;
        }

        HdOptions choices = GameSettings.HdChoices;
        if (choices.ExplosionLights)
        {
            AddHdLight(at + new Vector3(0f, 0.6f * size, 0f), new Color(1f, 0.62f, 0.28f), 5f * size, 8f * size, 0.6f);
        }

        if (choices.Fog > 0 && SupportsVolumes)
        {
            _blasts.Add((at, 0f, size));
            if (_blasts.Count > MaxStirs / 2)
            {
                _blasts.RemoveAt(0);
            }

            // The blast only stirs the mist. A smoke volume of its own showed the fog's coarse
            // cells as squares inside the fireball and hung about too long (Devin); the
            // billboard smoke of the burst is enough.
        }
    }

    /// <summary>A short-lived light that lights up the units and ground around a flash.</summary>
    private void AddHdLight(Vector3 at, Color color, float energy, float range, float life)
    {
        if (!_hdOn || !GameSettings.HdChoices.ExplosionLights)
        {
            return;
        }

        if (_hdLights.Count >= MaxHdLights)
        {
            _hdLights[0].Node.QueueFree();
            _hdLights.RemoveAt(0);
        }

        var node = new OmniLight3D
        {
            Position = at,
            LightColor = color,
            LightEnergy = energy,
            OmniRange = range,
            OmniAttenuation = 1.4f,
            ShadowEnabled = false,
            LightVolumetricFogEnergy = 2f,
        };
        _viewport.AddChild(node);
        _hdLights.Add(new HdLight { Node = node, Life = life, Energy = energy });
    }

    /// <summary>Things that sit on the water ride the waves: ships, boats and the sea animals.</summary>
    internal static bool IsFloatingModel(string modelName, string textureName)
    {
        static bool Floats(string name) =>
            name.StartsWith("nav_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("nab_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("dolphin", StringComparison.OrdinalIgnoreCase)
            || name.Contains("tuna", StringComparison.OrdinalIgnoreCase)
            || name.Contains("fishing", StringComparison.OrdinalIgnoreCase);

        return Floats(modelName) || Floats(textureName);
    }

    /// <summary>An explosion at a grid spot, for checks (<c>--hd-blast</c>).</summary>
    public void TestExplosion(float column, float row, float size) =>
        ShowExplosion(ToWorld(column, row, GroundHeight(column, row)), size);

    /// <summary>
    /// Automated check of the waves (<c>--hd-ships</c>): puts a few of player 1's ships on the
    /// deep water nearest player 1's first building and points the camera at them.
    /// </summary>
    public string RunShipTest(int count, float distance)
    {
        if (_world is null || _resolveScenery is null || ObjectIdLookup is null || _terrain is null)
        {
            return "Ship test: no match is running";
        }

        Vector2 home = Vector2.Zero;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == 1)
            {
                home = _playUnits[id].Current;
                break;
            }
        }

        // The nearest spot with deep water all round it.
        int size = _terrain.GridSize;
        Vector2 best = Vector2.Zero;
        float bestDistance = float.MaxValue;
        for (int row = 3; row < size - 3; row++)
        {
            for (int column = 3; column < size - 3; column++)
            {
                if (PointHeight(column, row) > -0.6f || PointHeight(column + 3, row) > -0.4f || PointHeight(column - 3, row) > -0.4f
                    || PointHeight(column, row + 3) > -0.4f || PointHeight(column, row - 3) > -0.4f)
                {
                    continue;
                }

                float d = new Vector2(column - home.X, row - home.Y).LengthSquared();
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = new Vector2(column, row);
                }
            }
        }

        if (bestDistance == float.MaxValue)
        {
            float lowest = 0f;
            for (int row = 0; row < size; row++)
            {
                for (int column = 0; column < size; column++)
                {
                    lowest = Math.Min(lowest, PointHeight(column, row));
                }
            }

            return $"Ship test: the map has no deep water (lowest point {lowest:0.00})";
        }

        string[] names = { "s09 - Dreadnought (UK)", "s06 - Battleship (English)", "s06 - Fishing Boat (English)", "s08 - Victory (English)" };
        int placed = 0;
        for (int i = 0; i < count; i++)
        {
            int type = ObjectIdLookup(names[i % names.Length]);
            if (type <= 0 || _resolveScenery(type) is not { } model)
            {
                continue;
            }

            var at = new FixVector2(Fix64.FromFloatData(best.X + ((i % 2) * 5f) - 2.5f), Fix64.FromFloatData(best.Y + ((i / 2) * 5f) - 2.5f));
            _world.SpawnUnit(1, type, at, Fix64.Zero, StatsFor(model));
            placed++;
        }

        AddTrainedUnits();
        FocusOn(best.X, best.Y, distance);
        return $"Ship test: {placed} ships at {best.X},{best.Y} (water {PointHeight((int)best.X, (int)best.Y):0.0} deep)";
    }
}
