using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// The game's "Game Settings Screen" with its Video, Audio and Interface tabs, showing the
/// settings OpenEDMW has: the window (full screen keeps the mouse in, so the edges scroll the
/// map), vertical sync, music and sound volume, nature sounds, and the scrolling speeds.
/// </summary>
public sealed class SettingsMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Game Settings Screen";

    /// <summary>The form's buttons.</summary>
    public const string OkButton = "GS OK Button";

    /// <inheritdoc cref="OkButton"/>
    public const string CancelButton = "GS Cancel Button";

    /// <inheritdoc cref="OkButton"/>
    public const string DefaultsButton = "GS Restore Defaults Button";

    private const string VideoTab = "GS Video Tab";
    private const string AudioTab = "GS Audio Tab";
    private const string InterfaceTab = "GS Interface Tab";
    private const string WindowList = "GS Screen Res List Box";
    private const string VSyncBox = "GS Vsync Checkbox";
    private const string MusicSlider = "GS Music Volume Slider";
    private const string SoundSlider = "GS Sound Volume Slider";
    private const string AmbientBox = "GS Ambient Sounds CheckBox";
    private const string EdgeSlider = "GS Side Scroll Speed Slider";
    private const string KeySlider = "GS Grab Scroll Speed Slider";

    private static readonly Dictionary<string, string[]> Shown = new(StringComparer.Ordinal)
    {
        [VideoTab] = new[] { "GS Video Settings Title", "GS Screen Res Label", WindowList, VSyncBox },
        [AudioTab] = new[]
        {
            "GS Audio SettingsTitle", "GS Music Volume Label", MusicSlider, "GS Music Vol Min Label", "GS Music Vol Max Label",
            "GS Sound Volume Label", SoundSlider, "GS Sound Vol Min Label", "GS Sound Vol Max Label", AmbientBox,
        },
        [InterfaceTab] = new[]
        {
            "GS Interface SettingsTitle", "GS Side Scroll Speed Label", EdgeSlider, "GS Slow Speed Label", "GS Fast Speed Label",
            "GS Grab Scroll Speed Label", KeySlider, "GS Slow Speed Label 2", "GS Fast Speed Label 2",
        },
    };

    private static readonly HashSet<string> Always = new(StringComparer.Ordinal)
    {
        VideoTab, AudioTab, InterfaceTab, OkButton, CancelButton, DefaultsButton, "GS Help Roll Over Text Display",
    };

    private string _tab = VideoTab;
    private GameSettings.WindowKind _window = GameSettings.Window;
    private bool _vsync = GameSettings.VSync;
    private int _music = GameSettings.MusicVolume;
    private int _sound = GameSettings.SoundVolume;
    private bool _ambience = GameSettings.Ambience;
    private int _edge = GameSettings.EdgeScrollSpeed;
    private int _keys = GameSettings.KeyScrollSpeed;

    /// <summary>A tab or the defaults button was pressed; true when the form should be shown again.</summary>
    public bool Pressed(UiControl control)
    {
        if (Shown.ContainsKey(control.Name))
        {
            _tab = control.Name;
            return true;
        }

        if (control.Name == DefaultsButton)
        {
            _window = GameSettings.WindowKind.FullScreen;
            _vsync = true;
            _music = 8;
            _sound = 8;
            _ambience = true;
            _edge = 5;
            _keys = 5;
            return true;
        }

        return false;
    }

    /// <summary>Keeps the choices, saves them and puts them in place.</summary>
    public void Accept()
    {
        GameSettings.Window = _window;
        GameSettings.VSync = _vsync;
        GameSettings.MusicVolume = _music;
        GameSettings.SoundVolume = _sound;
        GameSettings.Ambience = _ambience;
        GameSettings.EdgeScrollSpeed = _edge;
        GameSettings.KeyScrollSpeed = _keys;
        GameSettings.Save();
        GameSettings.Apply();
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        // The tabs are drawn as buttons in the OK button's lettering; the title names the open one.
        int buttonFont = -1;
        foreach (UiControl control in controls)
        {
            if (control.Name == OkButton)
            {
                buttonFont = control.FontId;
            }
        }

        var arranged = new List<UiControl>(controls.Count);
        foreach (UiControl control in controls)
        {
            UiControl placed = control;
            if (Shown.ContainsKey(control.Name))
            {
                placed = control with { Kind = UiControlKind.Button, FontId = buttonFont >= 0 ? buttonFont : control.FontId };
            }
            else if (control.Name == WindowList)
            {
                // Three lines are enough; the check box goes under them.
                placed = control with { Rect = control.Rect with { Bottom = control.Rect.Top + 0.1f } };
            }
            else if (control.Name == VSyncBox)
            {
                UiRect list = FindRect(controls, WindowList);
                placed = control with { Rect = new UiRect(list.Left, list.Top + 0.12f, list.Right, list.Top + 0.165f) };
            }

            arranged.Add(placed);
        }

        return arranged;
    }

    private static UiRect FindRect(IReadOnlyList<UiControl> controls, string name)
    {
        foreach (UiControl control in controls)
        {
            if (control.Name == name)
            {
                return control.Rect;
            }
        }

        return default;
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control) => Always.Contains(control.Name) || Array.IndexOf(Shown[_tab], control.Name) >= 0;

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => null;

    /// <inheritdoc/>
    public IReadOnlyList<string>? ItemsOf(UiControl control, out int selected)
    {
        selected = (int)_window;
        return control.Name == WindowList ? GameSettings.WindowNames : null;
    }

    /// <inheritdoc/>
    public void Picked(UiControl control, int index, bool twice)
    {
        if (control.Name == WindowList)
        {
            _window = (GameSettings.WindowKind)Math.Clamp(index, 0, GameSettings.WindowNames.Length - 1);
        }
    }

    /// <inheritdoc/>
    public int? SliderOf(UiControl control, out int steps)
    {
        steps = 10;
        return control.Name switch
        {
            MusicSlider => _music,
            SoundSlider => _sound,
            EdgeSlider => _edge,
            KeySlider => _keys,
            _ => null,
        };
    }

    /// <inheritdoc/>
    public void Slid(UiControl control, int value)
    {
        switch (control.Name)
        {
            case MusicSlider:
                _music = value;
                break;
            case SoundSlider:
                _sound = value;
                break;
            case EdgeSlider:
                _edge = value;
                break;
            case KeySlider:
                _keys = Math.Max(1, value);
                break;
        }
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => control.Name switch
    {
        VSyncBox => _vsync,
        AmbientBox => _ambience,
        _ => null,
    };

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        if (control.Name == VSyncBox)
        {
            _vsync = ticked;
        }
        else if (control.Name == AmbientBox)
        {
            _ambience = ticked;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        return null;
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control) => null;

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return null;
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps) => false;

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total)
    {
        area = default;
        position = visible = total = 0;
        return false;
    }
}
