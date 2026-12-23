using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The finer choices of the HD graphics, set on the Video tab of the settings. Each one only
/// changes how the map is drawn; nothing here reaches the simulation, so players with different
/// choices (or one in HD and one in the original look) play the same match.
/// </summary>
/// <param name="Lighting">0 plain sun and sky, 1 light that bounces off nearby surfaces (screen space), 2 ray-traced global illumination (SDFGI).</param>
/// <param name="Shadows">0 normal, 1 high (sharper, softer edges), 2 ultra.</param>
/// <param name="Reflections">True mirrors the land, units and sky in the water and shiny surfaces (ray-marched).</param>
/// <param name="Waves">0 flat water, 1 waves, 2 high seas.</param>
/// <param name="Fog">0 off, 1 light mist, 2 thick mist; mist rolls along the ground and swirls round units and explosions.</param>
/// <param name="AmbientOcclusion">True darkens creases and the ground under buildings and units.</param>
/// <param name="Bloom">True lets bright light (fire, explosions, the sun on water) glow.</param>
/// <param name="ExplosionLights">True makes explosions and gunfire light up what is around them.</param>
/// <param name="Upscaler">0 sharpened enlarging only, 1 AI upscaling (Real-ESRGAN on the graphics card, cached on disk), 2 AI at up to 2048 pixels a side (more graphics memory).</param>
/// <param name="ModelDetail">0 the original models, 1 smooth (rounded silhouettes), 2 smoother (finer still, more triangles), 3 smoothest, 4 ultra, 5 extreme: more rounds of rounding off curved edges (flat faces never gain triangles).</param>
/// <param name="Relief">0 flat, 1 relief (normal maps made from the textures catch the light), 2 strong relief.</param>
public sealed record HdOptions(
    int Lighting,
    int Shadows,
    bool Reflections,
    int Waves,
    int Fog,
    bool AmbientOcclusion,
    bool Bloom,
    bool ExplosionLights,
    int Upscaler = 1,
    int ModelDetail = 1,
    int Relief = 1)
{
    /// <summary>What a new player gets: everything on, global illumination by ray tracing.</summary>
    public static HdOptions Default => new(2, 1, true, 1, 1, true, true, true);

    /// <summary>The names the Video tab shows for each choice.</summary>
    public static readonly string[] LightingNames = { "Sun and sky", "Bounced light", "Ray-traced GI" };

    /// <inheritdoc cref="LightingNames"/>
    public static readonly string[] ShadowNames = { "Normal", "High", "Ultra" };

    /// <inheritdoc cref="LightingNames"/>
    public static readonly string[] WaveNames = { "Flat", "Waves", "High seas" };

    /// <inheritdoc cref="LightingNames"/>
    public static readonly string[] FogNames = { "Off", "Light mist", "Thick mist" };

    /// <inheritdoc cref="LightingNames"/>
    public static readonly string[] OnOffNames = { "Off", "On" };

    /// <inheritdoc cref="LightingNames"/>
    public static readonly string[] UpscalerNames = { "Sharpened", "AI (Real-ESRGAN)", "AI Ultra (2048, 8 GB+ card)" };

    /// <inheritdoc cref="LightingNames"/>
    /// <summary>The finest model detail choice.</summary>
    public const int MaxModelDetail = 5;

    public static readonly string[] ModelDetailNames = { "Original", "Smooth", "Smoother", "Smoothest", "Ultra", "Extreme" };

    /// <inheritdoc cref="LightingNames"/>
    public static readonly string[] ReliefNames = { "Flat", "Relief", "Strong relief" };

    /// <summary>How deep the relief is drawn for a choice of <see cref="Relief"/>.</summary>
    public static float ReliefDepth(int relief) => relief switch
    {
        1 => 0.75f,
        2 => 1.5f,
        _ => 0f,
    };

    /// <summary>Reads the choices kept in the settings file.</summary>
    public static HdOptions Read(ConfigFile file, HdOptions fallback) => new(
        Math.Clamp((int)file.GetValue("hd", "lighting", fallback.Lighting), 0, 2),
        Math.Clamp((int)file.GetValue("hd", "shadows", fallback.Shadows), 0, 2),
        (bool)file.GetValue("hd", "reflections", fallback.Reflections),
        Math.Clamp((int)file.GetValue("hd", "waves", fallback.Waves), 0, 2),
        Math.Clamp((int)file.GetValue("hd", "fog", fallback.Fog), 0, 2),
        (bool)file.GetValue("hd", "ambient_occlusion", fallback.AmbientOcclusion),
        (bool)file.GetValue("hd", "bloom", fallback.Bloom),
        (bool)file.GetValue("hd", "explosion_lights", fallback.ExplosionLights),
        Math.Clamp((int)file.GetValue("hd", "upscaler", fallback.Upscaler), 0, 2),
        Math.Clamp((int)file.GetValue("hd", "model_detail", fallback.ModelDetail), 0, MaxModelDetail),
        Math.Clamp((int)file.GetValue("hd", "relief", fallback.Relief), 0, 2));

    /// <summary>Keeps the choices in the settings file.</summary>
    public void Write(ConfigFile file)
    {
        file.SetValue("hd", "lighting", Lighting);
        file.SetValue("hd", "shadows", Shadows);
        file.SetValue("hd", "reflections", Reflections);
        file.SetValue("hd", "waves", Waves);
        file.SetValue("hd", "fog", Fog);
        file.SetValue("hd", "ambient_occlusion", AmbientOcclusion);
        file.SetValue("hd", "bloom", Bloom);
        file.SetValue("hd", "explosion_lights", ExplosionLights);
        file.SetValue("hd", "upscaler", Upscaler);
        file.SetValue("hd", "model_detail", ModelDetail);
        file.SetValue("hd", "relief", Relief);
    }

    /// <summary>How tall the waves are, in map units, for a choice of <see cref="Waves"/>.</summary>
    public static float WaveHeight(int waves) => waves switch
    {
        1 => 0.22f,
        2 => 0.5f,
        _ => 0f,
    };
}
