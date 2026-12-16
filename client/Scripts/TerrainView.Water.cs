using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The water surface, drawn with the game's own pictures the way its "advanced water" setting
/// does: a rippling surface that mirrors the sky, foam along the shore, waves that roll in and
/// the bed showing through where it is shallow. The original builds this from two moving
/// texture layers, a bump picture that bends a sky picture, shore strips and 32 frames of light
/// play; sizes and speeds here are set by eye against that description.
/// </summary>
public partial class TerrainView
{
    private const int CausticFrames = 32;

    private const string WaterShader = @"
shader_type spatial;
render_mode blend_mix, cull_back, specular_disabled;
uniform sampler2D waves : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D ripples : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D bump : repeat_enable, filter_linear_mipmap;
uniform sampler2D sky : source_color, repeat_enable, filter_linear_mipmap;
uniform sampler2D foam : source_color, repeat_enable, filter_linear_mipmap;
uniform sampler2D shore : source_color, repeat_enable, filter_linear_mipmap;
uniform sampler2DArray caustics : repeat_enable, filter_linear_mipmap;
uniform bool has_ripples = false;
uniform bool has_sky = false;
uniform bool has_foam = false;
uniform bool has_shore = false;
uniform bool has_caustics = false;
uniform float shore_depth = 0.4;
" + FogShaderCode + @"
varying vec3 place;
varying float depth;
void vertex() {
    place = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    depth = UV.x;
}
void fragment() {
    vec2 uv = place.xz / 10.0;

    // Two layers of the bump picture drift across each other and bend everything below.
    float h1 = texture(bump, (uv * 0.55) + vec2(TIME * 0.013, TIME * 0.007)).r;
    float h2 = texture(bump, (uv * 0.9) + vec2(-TIME * 0.009, TIME * 0.011)).r;
    vec2 bend = vec2(h1 - 0.5, h2 - 0.5);

    vec3 colour = texture(waves, uv + (bend * 0.03) + vec2(TIME * 0.011, TIME * 0.006)).rgb;
    if (has_ripples) {
        vec4 top = texture(ripples, (uv * 1.6) + (bend * 0.04) + vec2(-TIME * 0.017, TIME * 0.012));
        colour = mix(colour, top.rgb, top.a * 0.45);
    }

    vec3 view = normalize(CAMERA_POSITION_WORLD - place);
    float glance = 1.0 - clamp(view.y, 0.0, 1.0);
    if (has_sky) {
        // The sky picture, looked up along the mirrored line of sight and bent by the ripples.
        vec3 normal = normalize(vec3(bend.x * 0.5, 1.0, bend.y * 0.5));
        vec3 mirrored = reflect(-view, normal);
        vec2 sky_uv = (place.xz * 0.012) + (mirrored.xz * 0.35) + (bend * 0.08);
        vec3 above = texture(sky, sky_uv).rgb;
        colour = mix(colour, above, 0.1 + (0.3 * glance * glance));
    }

    float shallow = 1.0 - smoothstep(0.0, shore_depth * 1.6, depth);
    if (has_caustics) {
        // Light playing on the bed, where the water is shallow enough to see it.
        float frame = mod(floor(TIME * 14.0), 32.0);
        float light = texture(caustics, vec3((uv * 2.4) + (bend * 0.02), frame)).r;
        colour += vec3(0.9, 1.0, 0.95) * max(0.0, light - 0.28) * 0.3 * shallow;
    }

    // Deeper water is darker and bluer.
    colour *= mix(vec3(0.5, 0.64, 0.8), vec3(0.8, 0.88, 0.92), shallow);
    float alpha = mix(0.93, 0.5, shallow);
    float along = (place.x + place.z) * 0.11;
    float near = clamp(depth / shore_depth, 0.0, 1.0);
    if (has_foam) {
        // A lace of foam that hugs the shore line and breathes in and out.
        float breathe = 0.5 + (0.5 * sin((TIME * 0.7) + (along * 0.6)));
        float band = (1.0 - smoothstep(0.0, 0.5 + (0.25 * breathe), near)) * smoothstep(0.0, 0.06, near);
        vec4 lace = texture(foam, vec2(along + (bend.x * 0.15), 0.35 + (near * 0.5) + (bend.y * 0.1)));
        float amount = lace.a * band * 0.85;
        colour = mix(colour, lace.rgb, amount);
        alpha = max(alpha, amount);
    }

    if (has_shore) {
        // Waves that roll in: two crests, half a beat apart, travel from deeper water to the
        // shore and fade as they arrive.
        for (int i = 0; i < 2; i++) {
            float beat = fract((TIME * 0.11) + (float(i) * 0.5) + (sin(along * 0.35) * 0.08));
            float crest = 1.0 - beat;
            float v = (near - crest) / 0.55;
            if (v > 0.0 && v < 1.0 && near < 0.999) {
                vec4 wave = texture(shore, vec2((along * 0.5) + (float(i) * 0.37), v));
                float amount = wave.a * sin(beat * 3.14159) * 0.75 * (1.0 - smoothstep(0.75, 1.0, near));
                colour = mix(colour, wave.rgb, amount);
                alpha = max(alpha, amount);
            }
        }
    }

    vec2 fog = fog_state(place);
    float edge = edge_fade(place);
    ALBEDO = fog_albedo(colour, fog) * edge;
    EMISSION = fog_haze(fog, place) * edge;
    ALPHA = mix(1.0, alpha, fog.x);
    // Nothing glints off the dark beyond the edge.
    SPECULAR = 0.5 * edge;
    ROUGHNESS = 0.25;
    METALLIC = 0.0;
}
";

    private Material? _plainWater;

    /// <summary>
    /// Gives the water the game's own look. An install without the pictures keeps the plain
    /// blue sheet, and each missing picture only switches its own part off.
    /// </summary>
    private void ShowGameWater(Func<string, Image?> imageLoader)
    {
        _plainWater ??= _water.MaterialOverride;
        Image? waves = imageLoader("water2");
        if (waves is null)
        {
            _water.MaterialOverride = _plainWater;
            return;
        }

        static Image Plain(Image image)
        {
            if (image.IsCompressed())
            {
                image.Decompress();
            }

            return image;
        }

        static ImageTexture Prepared(Image image)
        {
            Plain(image).GenerateMipmaps();
            return ImageTexture.CreateFromImage(image);
        }

        var material = new ShaderMaterial { Shader = FoggedShader(WaterShader) };
        material.SetShaderParameter("waves", Prepared(waves));
        void Use(string picture, string parameter, string flag)
        {
            if (imageLoader(picture) is { } image)
            {
                material.SetShaderParameter(parameter, Prepared(image));
                material.SetShaderParameter(flag, true);
            }
        }

        Use("water1", "ripples", "has_ripples");
        Use("advancedwaterfoam", "foam", "has_foam");
        Use("advancedshorewave", "shore", "has_shore");
        if (imageLoader("advancedwaterembm") is { } bump)
        {
            material.SetShaderParameter("bump", Prepared(bump));
            Use("advancedwaterenvmap day", "sky", "has_sky");
        }

        var frames = new Godot.Collections.Array<Image>();
        for (int i = 0; i < CausticFrames; i++)
        {
            if (imageLoader($"caust{i:00}") is not { } frame)
            {
                break;
            }

            Plain(frame);
            if (frames.Count > 0 && (frame.GetSize() != frames[0].GetSize() || frame.GetFormat() != frames[0].GetFormat()))
            {
                frame.Convert(frames[0].GetFormat());
                frame.Resize(frames[0].GetWidth(), frames[0].GetHeight());
            }

            frames.Add(frame);
        }

        if (frames.Count == CausticFrames)
        {
            var array = new Texture2DArray();
            if (array.CreateFromImages(frames) == Error.Ok)
            {
                material.SetShaderParameter("caustics", array);
                material.SetShaderParameter("has_caustics", true);
            }
        }

        _water.MaterialOverride = material;
    }
}
