using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>Command line switches for checking the graphics without touching the saved settings.</summary>
public partial class AssetBrowser
{
    /// <summary>
    /// <c>--hd</c> turns the HD look on and <c>--original</c> off for this run;
    /// <c>--hd=L,S,R,W,F,A,B,X</c> also sets the finer choices (lighting, shadows, reflections,
    /// waves, fog, ambient occlusion, bloom, explosion lights; numbers as on the Video tab).
    /// </summary>
    private static void ApplyGraphicsArguments()
    {
        string[] arguments = OS.GetCmdlineUserArgs();
        if (Array.Exists(arguments, argument => argument == "--original"))
        {
            GameSettings.Hd = false;
        }

        if (Array.Exists(arguments, argument => argument == "--hd"))
        {
            GameSettings.Hd = true;
        }

        if (GetArgument("--hd=")?.Split(',') is { Length: 8 } parts)
        {
            int Part(int index) => int.TryParse(parts[index], out int value) ? value : 0;
            GameSettings.Hd = true;
            GameSettings.HdChoices = new HdOptions(
                Math.Clamp(Part(0), 0, 2), Math.Clamp(Part(1), 0, 2), Part(2) != 0, Math.Clamp(Part(3), 0, 2),
                Math.Clamp(Part(4), 0, 2), Part(5) != 0, Part(6) != 0, Part(7) != 0);
        }
    }
}
