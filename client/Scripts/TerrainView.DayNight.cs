using System;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The look of the day and night cycle. When the match has one, the simulation says what time
/// of day it is (<see cref="SimWorld.TimeOfDayTicks"/>); here the sun crosses the sky and sets,
/// a pale blue moon takes over, and the sky, haze and ambient light darken. Dusk and dawn each
/// take a tenth of the cycle, centred where the simulation's night begins and ends, so the land
/// is darkest while everyone's sight is cut. Only the look lives here; what anyone sees of the
/// map stays in the simulation's fog.
/// </summary>
public partial class TerrainView
{
    private static readonly Color DaySunColor = new(1f, 0.96f, 0.88f);
    private static readonly Color DuskSunColor = new(1f, 0.62f, 0.38f);
    private static readonly Color MoonColor = new(0.58f, 0.68f, 1f);
    private static readonly Color NightHorizonColor = new(0.10f, 0.13f, 0.24f);
    private static readonly Color NightSkyTint = new(0.16f, 0.2f, 0.36f);
    private static readonly Color DuskSkyTint = new(1f, 0.72f, 0.58f);

    private const float DaySunEnergy = 1.4f;
    private const float MoonEnergy = 0.5f;
    private const float DayAmbient = 0.8f;
    private const float NightAmbient = 0.3f;

    /// <summary>Fraction of a cycle each of dusk and dawn takes.</summary>
    private const float TwilightLength = 0.1f;

    private bool _nightLookOn;
    private StandardMaterial3D? _skyMaterial;

    /// <summary>
    /// How light it is at a point of the cycle (0 dawn, through day, to night and back): 1 by
    /// day, 0 by night, in between at dusk and dawn.
    /// </summary>
    internal static float Daylight(float cycle)
    {
        float nightStart = SimWorld.NightStartPercent / 100f;
        float half = TwilightLength / 2f;
        cycle -= MathF.Floor(cycle);
        if (cycle < nightStart - half && cycle >= half)
        {
            return 1f;
        }

        if (cycle >= nightStart - half && cycle < nightStart + half)
        {
            return 1f - Smooth((cycle - (nightStart - half)) / TwilightLength);
        }

        if (cycle >= nightStart + half && cycle < 1f - half)
        {
            return 0f;
        }

        // Dawn, which straddles the start of the cycle.
        float intoDawn = cycle >= 1f - half ? cycle - (1f - half) : cycle + half;
        return Smooth(intoDawn / TwilightLength);
    }

    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary>Lights the land for the time of day; puts the plain daylight back when there is no cycle.</summary>
    private void UpdateDayNight()
    {
        int cycleTicks = _world?.DayCycleTicks ?? 0;
        if (cycleTicks <= 0)
        {
            if (_nightLookOn)
            {
                _nightLookOn = false;
                ApplyLight(1f, 0f, DaySunColor, DaySunEnergy, -35f, -35f);
            }

            return;
        }

        _nightLookOn = true;
        // Between two ticks the time of day moves on smoothly with the drawing.
        float between = (float)Math.Clamp(_tickAccumulator / TickSeconds, 0.0, 1.0);
        float cycle = (_world!.TimeOfDayTicks + between) / cycleTicks;
        float daylight = Daylight(cycle);
        float nightStart = SimWorld.NightStartPercent / 100f;

        // The sun rises at the start of the cycle and sets at night start; the moon crosses the
        // sky through the night. Each is lowest at its own ends, so the swap happens near the
        // horizon while the light is dim. The direction they come from swings to one side by
        // day and back by night, ending where it began so dawn has no jump.
        float heading = -35f + (60f * MathF.Sin(2f * MathF.PI * cycle));
        float sunArc = Math.Clamp(cycle / nightStart, 0f, 1f);
        float moonArc = Math.Clamp((cycle - nightStart) / (1f - nightStart), 0f, 1f);
        float height = daylight >= 0.5f
            ? 10f + (55f * MathF.Sin(MathF.PI * sunArc))
            : 12f + (38f * MathF.Sin(MathF.PI * moonArc));

        // Low sun is warm; at night the light is the moon's.
        float twilight = 1f - (Math.Abs(daylight - 0.5f) * 2f);
        Color sunColor = DaySunColor.Lerp(DuskSunColor, Math.Clamp(twilight + (daylight > 0.5f ? (1f - MathF.Sin(MathF.PI * sunArc)) * 0.5f : 0f), 0f, 1f));
        Color color = MoonColor.Lerp(sunColor, daylight);
        float energy = Mathf.Lerp(MoonEnergy, DaySunEnergy, daylight);
        ApplyLight(daylight, twilight, color, energy, height, heading);
    }

    // How bright laid-over effect pictures (a building's stone base, rubble, dust) are at the
    // darkest of night; they are drawn without lighting, so they are shaded by hand.
    private const float NightPictureLevel = 0.32f;

    /// <summary>The shade of laid-over effect pictures for the time of day (white by day).</summary>
    private Color _pictureShade = Colors.White;

    private void ApplyLight(float daylight, float twilight, Color lightColor, float energy, float height, float heading)
    {
        Color shade = Colors.White.Lerp(MoonColor, (1f - daylight) * 0.5f) * Mathf.Lerp(NightPictureLevel, 1f, daylight);
        _pictureShade = new Color(shade.R, shade.G, shade.B, 1f);
        _sun.LightColor = lightColor;
        _sun.LightEnergy = energy;
        _sun.RotationDegrees = new Vector3(-height, heading, 0f);
        if (_environment is not null)
        {
            _environment.AmbientLightEnergy = Mathf.Lerp(NightAmbient, DayAmbient, daylight);
            _environment.FogLightColor = NightHorizonColor.Lerp(HorizonColor, daylight).Lerp(HorizonColor * DuskSkyTint, twilight * 0.5f);
        }

        if (_skyMaterial is not null)
        {
            Color tint = NightSkyTint.Lerp(Colors.White, daylight).Lerp(DuskSkyTint, twilight * 0.6f);
            _skyMaterial.AlbedoColor = tint;
        }
    }
}
