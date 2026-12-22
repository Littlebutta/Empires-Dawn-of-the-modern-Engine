using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// The game's "Game Settings Screen" with its Video, Audio and Interface tabs, showing the
/// settings OpenEDMW has: the window (full screen keeps the mouse in, so the edges scroll the
/// map), vertical sync, music and sound volume, nature sounds, the scrolling speeds, the
/// button to the Customize Hotkeys screen, the behaviour new soldiers start in, and the
/// autosave choices (how often, how many kept).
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

    /// <summary>The Interface tab's button that opens the Customize Hotkeys screen (<see cref="HotkeyMenu"/>).</summary>
    public const string HotkeysButton = "GS Customize Hotkeys Button";

    private const string VideoTab = "GS Video Tab";
    private const string AudioTab = "GS Audio Tab";
    private const string InterfaceTab = "GS Interface Tab";
    private const string WindowList = "GS Screen Res List Box";
    private const string VSyncBox = "GS Vsync Checkbox";
    private const string BloodBox = "GS Show Blood CheckBox";
    private const string MusicSlider = "GS Music Volume Slider";
    private const string SoundSlider = "GS Sound Volume Slider";
    private const string AmbientBox = "GS Ambient Sounds CheckBox";
    private const string TestSoundButton = "GS Sound Volume Test Button";

    /// <summary>
    /// The sounds the Test Sound Volume button picks from at random (dbsounds numbers: a large
    /// explosion, the ribauldequin's volley, near thunder and a rock blast), as the original's
    /// EEUIEGSETestSoundVolume (Empires_DMW.exe 0x67dbbb) does.
    /// </summary>
    private static readonly int[] TestSounds = { 1180, 600, 1126, 1178 };
    private const string EdgeSlider = "GS Side Scroll Speed Slider";
    private const string KeySlider = "GS Grab Scroll Speed Slider";
    private const string ScreenLabel = "GS Screen Res Label";
    private const string AutosaveSlider = "GS Autosave Freq. Slider";
    private const string AutosaveNumber = "GS Autosave Freq. Number Label";
    private const string KeepSlider = "GS Autosaves to Keep Slider";
    private const string KeepNumber = "GS Autosaves to Keep Number Label";
    private const string StanceCombo = "GS Default Unit Stance Combo Box";
    private const string AdvancedHelpBox = "GS Advance Help CheckBox";
    private const string GroupSpeedBox = "GS Use Group Speed CheckBox";

    /// <summary>The Default Unit Behavior list's lines (Aggressive, Stand Ground, Guard, Scout), in the order of <see cref="OpenEDMW.Sim.UnitStance"/>.</summary>
    private static readonly (int Text, string English)[] StanceNames =
    {
        (31297, "Aggressive"), (31298, "Stand Ground"), (31299, "Guard"), (31300, "Scout"),
    };

    /// <summary>"%d (min)", the minutes beside the autosave slider.</summary>
    private const int MinutesText = 6997;

    /// <summary>The rows of graphics choices on the Video tab: the HD switch (also F2) and the finer HD choices.</summary>
    private static readonly string[] GraphicsRows =
    {
        "Graphics (F2)", "Lighting", "Shadows", "Reflections", "Water", "Mist and smoke", "Ambient occlusion", "Bloom", "Explosion lights", "Texture upscale", "Model detail", "Surface relief",
    };

    private static string RowTitle(int row) => $"GS HD Title {row}";

    private static string RowCombo(int row) => $"GS HD Combo {row}";

    private static readonly Dictionary<string, string[]> Shown = new(StringComparer.Ordinal)
    {
        [VideoTab] = VideoControls(),
        [AudioTab] = new[]
        {
            "GS Audio SettingsTitle", "GS Music Volume Label", MusicSlider, "GS Music Vol Min Label", "GS Music Vol Max Label",
            "GS Sound Volume Label", SoundSlider, "GS Sound Vol Min Label", "GS Sound Vol Max Label", AmbientBox, TestSoundButton,
        },
        [InterfaceTab] = new[]
        {
            "GS Interface SettingsTitle", "GS Mouse Settings Title", "GS Side Scroll Speed Label", EdgeSlider, "GS Slow Speed Label", "GS Fast Speed Label",
            "GS Grab Scroll Speed Label", KeySlider, "GS Slow Speed Label 2", "GS Fast Speed Label 2", HotkeysButton,
            "GS Gameplay Settings Title", "GS Default Unit Stance Label", StanceCombo, AdvancedHelpBox, GroupSpeedBox,
            "GS Autosave Settings Title", "GS Autosave Freq. Label", AutosaveSlider, AutosaveNumber,
            "GS Autosaves to Keep Label", KeepSlider, KeepNumber,
        },
    };

    private static readonly HashSet<string> Always = new(StringComparer.Ordinal)
    {
        VideoTab, AudioTab, InterfaceTab, OkButton, CancelButton, DefaultsButton, "GS Help Roll Over Text Display",
    };

    private static string[] VideoControls()
    {
        var names = new List<string> { "GS Video Settings Title", ScreenLabel, WindowList, VSyncBox, BloodBox };
        for (int row = 0; row < GraphicsRows.Length; row++)
        {
            names.Add(RowTitle(row));
            names.Add(RowCombo(row));
        }

        return names.ToArray();
    }

    private string _tab = VideoTab;
    private bool _hd = GameSettings.Hd;
    private HdOptions _hdChoices = GameSettings.HdChoices;
    private GameSettings.WindowKind _window = GameSettings.Window;
    private bool _vsync = GameSettings.VSync;
    private bool _blood = GameSettings.ShowBlood;
    private int _music = GameSettings.MusicVolume;
    private int _sound = GameSettings.SoundVolume;
    private bool _ambience = GameSettings.Ambience;
    private int _edge = GameSettings.EdgeScrollSpeed;
    private int _keys = GameSettings.KeyScrollSpeed;
    private int _autosaveMinutes = GameSettings.AutosaveMinutes;
    private int _autosavesKept = GameSettings.AutosavesToKeep;
    private OpenEDMW.Sim.UnitStance _stance = GameSettings.DefaultStance;
    private bool _advancedHelp = GameSettings.AdvancedHelp;
    private bool _groupSpeed = GameSettings.UseGroupSpeed;
    private readonly Func<int, string>? _text;
    private readonly Func<int, bool>? _playSound;

    /// <summary>Starts the screen from the settings in use.</summary>
    /// <param name="text">The game's strings by number, for the minutes beside the autosave slider.</param>
    /// <param name="playSound">Plays a sound by its number in the game's sound table, for the Test Sound Volume button.</param>
    public SettingsMenu(Func<int, string>? text = null, Func<int, bool>? playSound = null)
    {
        _text = text;
        _playSound = playSound;
    }

    /// <summary>The sound the Test Sound Volume button played last (its number in the sound table), for the checks; -1 before.</summary>
    public int LastTestSound { get; private set; } = -1;

    /// <summary>The screen was closed without OK: the volumes the sliders tried go back to the kept ones.</summary>
    public void Cancel() => GameSettings.ApplyVolumes();

    /// <summary>A tab or the defaults button was pressed; true when the form should be shown again.</summary>
    public bool Pressed(UiControl control)
    {
        if (Shown.ContainsKey(control.Name))
        {
            _tab = control.Name;
            return true;
        }

        if (control.Name == TestSoundButton)
        {
            // Played at the volume the slider shows now: the sliders already set it while dragged.
            LastTestSound = TestSounds[Random.Shared.Next(TestSounds.Length)];
            _playSound?.Invoke(LastTestSound);
            return false;
        }

        if (control.Name == DefaultsButton)
        {
            _window = GameSettings.WindowKind.FullScreen;
            _vsync = true;
            _blood = true;
            _music = 8;
            _sound = 8;
            _ambience = true;
            _edge = 5;
            _keys = 5;
            _hd = false;
            _hdChoices = HdOptions.Default;
            _autosaveMinutes = 10;
            _autosavesKept = 10;
            _stance = OpenEDMW.Sim.UnitStance.Aggressive;
            _advancedHelp = true;
            _groupSpeed = false;
            GameSettings.PreviewVolumes(_music, _sound, _ambience);
            return true;
        }

        return false;
    }

    /// <summary>Keeps the choices, saves them and puts them in place.</summary>
    public void Accept()
    {
        GameSettings.Window = _window;
        GameSettings.VSync = _vsync;
        GameSettings.ShowBlood = _blood;
        GameSettings.MusicVolume = _music;
        GameSettings.SoundVolume = _sound;
        GameSettings.Ambience = _ambience;
        GameSettings.EdgeScrollSpeed = _edge;
        GameSettings.KeyScrollSpeed = _keys;
        GameSettings.Hd = _hd;
        GameSettings.HdChoices = _hdChoices;
        GameSettings.AutosaveMinutes = _autosaveMinutes;
        GameSettings.AutosavesToKeep = _autosavesKept;
        GameSettings.DefaultStance = _stance;
        GameSettings.AdvancedHelp = _advancedHelp;
        GameSettings.UseGroupSpeed = _groupSpeed;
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
            else if (control.Name == BloodBox)
            {
                // The original keeps it in the right half, where the HD rows are: under Vertical Sync instead.
                UiRect list = FindRect(controls, WindowList);
                placed = control with { Rect = new UiRect(list.Left, list.Top + 0.175f, list.Right, list.Top + 0.22f) };
            }

            arranged.Add(placed);
            if (control.Name == ScreenLabel)
            {
                arranged.AddRange(GraphicsCopies(control));
            }
        }

        return arranged;
    }

    /// <summary>
    /// The graphics rows, copies of the screen resolution caption: a title on the left and a
    /// drop-down on the right of each, in the empty right half of the Video tab.
    /// </summary>
    private static IEnumerable<UiControl> GraphicsCopies(UiControl caption)
    {
        const float top = 0.2f;
        const float pitch = 0.048f;
        const float height = 0.04f;
        for (int row = 0; row < GraphicsRows.Length; row++)
        {
            float y = top + (row * pitch) + (row > 0 ? 0.02f : 0f);
            yield return caption with
            {
                Name = RowTitle(row),
                Id = caption.Id + 910000 + row,
                Rect = new UiRect(0.5f, y, 0.71f, y + height),
                TextId = 0,
                TooltipId = 0,
            };
            yield return caption with
            {
                Name = RowCombo(row),
                Id = caption.Id + 920000 + row,
                Rect = new UiRect(0.72f, y, 0.94f, y + height),
                TextId = 0,
                TooltipId = 0,
            };
        }
    }

    private static int RowOf(UiControl control, bool combo)
    {
        string prefix = combo ? "GS HD Combo " : "GS HD Title ";
        return control.Name.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(control.Name.AsSpan(prefix.Length), out int row) ? row : -1;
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
    public bool KeepsTestControl(UiControl control) => control.Name == TestSoundButton;

    /// <inheritdoc/>
    public bool IsHeld(UiControl control) => control.Name == _tab;

    /// <inheritdoc/>
    public bool Shows(UiControl control) => Always.Contains(control.Name) || Array.IndexOf(Shown[_tab], control.Name) >= 0;

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => control.Name switch
    {
        AutosaveNumber => MinutesLabel(_autosaveMinutes),
        KeepNumber => _autosavesKept.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => RowOf(control, false) is >= 0 and var row ? GraphicsRows[row] : null,
    };

    /// <summary>The autosave minutes as the game words them ("10 (min)").</summary>
    private string MinutesLabel(int minutes)
    {
        string format = _text?.Invoke(MinutesText) is { Length: > 0 } text ? text : "%d (min)";
        return format.Replace("%d", minutes.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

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
        steps = control.Name switch
        {
            AutosaveSlider => GameSettings.MostAutosaveMinutes,
            KeepSlider => GameSettings.MostAutosavesKept - 1,
            _ => 10,
        };
        return control.Name switch
        {
            AutosaveSlider => _autosaveMinutes,
            // The table's slider starts at 1 (at least the newest autosave is kept): its left end is 1.
            KeepSlider => _autosavesKept - 1,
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
                GameSettings.PreviewVolumes(_music, _sound, _ambience);
                break;
            case SoundSlider:
                _sound = value;
                GameSettings.PreviewVolumes(_music, _sound, _ambience);
                break;
            case EdgeSlider:
                _edge = value;
                break;
            case KeySlider:
                _keys = Math.Max(1, value);
                break;
            case AutosaveSlider:
                _autosaveMinutes = Math.Clamp(value, 0, GameSettings.MostAutosaveMinutes);
                break;
            case KeepSlider:
                _autosavesKept = Math.Clamp(value + 1, 1, GameSettings.MostAutosavesKept);
                break;
        }
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => control.Name switch
    {
        VSyncBox => _vsync,
        BloodBox => _blood,
        AmbientBox => _ambience,
        AdvancedHelpBox => _advancedHelp,
        GroupSpeedBox => _groupSpeed,
        _ => null,
    };

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        if (control.Name == VSyncBox)
        {
            _vsync = ticked;
        }
        else if (control.Name == BloodBox)
        {
            _blood = ticked;
        }
        else if (control.Name == AmbientBox)
        {
            _ambience = ticked;
            GameSettings.PreviewVolumes(_music, _sound, _ambience);
        }
        else if (control.Name == AdvancedHelpBox)
        {
            _advancedHelp = ticked;
        }
        else if (control.Name == GroupSpeedBox)
        {
            _groupSpeed = ticked;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        if (control.Name == StanceCombo)
        {
            selected = Math.Clamp((int)_stance, 0, StanceNames.Length - 1);
            return Array.ConvertAll(StanceNames, line => _text?.Invoke(line.Text) is { Length: > 0 } text ? text : line.English);
        }

        int row = RowOf(control, true);
        (string[]? names, selected) = row switch
        {
            0 => (new[] { "Original", "HD" }, _hd ? 1 : 0),
            1 => (HdOptions.LightingNames, _hdChoices.Lighting),
            2 => (HdOptions.ShadowNames, _hdChoices.Shadows),
            3 => (HdOptions.OnOffNames, _hdChoices.Reflections ? 1 : 0),
            4 => (HdOptions.WaveNames, _hdChoices.Waves),
            5 => (HdOptions.FogNames, _hdChoices.Fog),
            6 => (HdOptions.OnOffNames, _hdChoices.AmbientOcclusion ? 1 : 0),
            7 => (HdOptions.OnOffNames, _hdChoices.Bloom ? 1 : 0),
            8 => (HdOptions.OnOffNames, _hdChoices.ExplosionLights ? 1 : 0),
            9 => (HdOptions.UpscalerNames, _hdChoices.Upscaler),
            10 => (HdOptions.ModelDetailNames, _hdChoices.ModelDetail),
            11 => (HdOptions.ReliefNames, _hdChoices.Relief),
            _ => ((string[]?)null, 0),
        };
        return names;
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
        if (control.Name == StanceCombo && GameSettings.IsDefaultStanceChoice(index))
        {
            _stance = (OpenEDMW.Sim.UnitStance)index;
            return;
        }

        switch (RowOf(control, true))
        {
            case 0:
                _hd = index == 1;
                break;
            case 1:
                _hdChoices = _hdChoices with { Lighting = index };
                break;
            case 2:
                _hdChoices = _hdChoices with { Shadows = index };
                break;
            case 3:
                _hdChoices = _hdChoices with { Reflections = index == 1 };
                break;
            case 4:
                _hdChoices = _hdChoices with { Waves = index };
                break;
            case 5:
                _hdChoices = _hdChoices with { Fog = index };
                break;
            case 6:
                _hdChoices = _hdChoices with { AmbientOcclusion = index == 1 };
                break;
            case 7:
                _hdChoices = _hdChoices with { Bloom = index == 1 };
                break;
            case 8:
                _hdChoices = _hdChoices with { ExplosionLights = index == 1 };
                break;
            case 9:
                _hdChoices = _hdChoices with { Upscaler = index };
                break;
            case 10:
                _hdChoices = _hdChoices with { ModelDetail = index };
                break;
            case 11:
                _hdChoices = _hdChoices with { Relief = index };
                break;
        }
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
