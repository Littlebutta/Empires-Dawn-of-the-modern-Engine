using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The player's settings from the game's "Game Settings" screen, kept in
/// <c>user://settings.cfg</c>: how the window is shown, volumes, ambience and map scrolling.
/// </summary>
public static class GameSettings
{
    private const string FilePath = "user://settings.cfg";

    /// <summary>How the game's window is shown.</summary>
    public enum WindowKind
    {
        /// <summary>An ordinary window; the mouse goes where it likes.</summary>
        Window = 0,

        /// <summary>An ordinary window that keeps the mouse inside it, so its edges scroll the map.</summary>
        WindowKeepMouse = 1,

        /// <summary>The whole screen, with the mouse kept on it.</summary>
        FullScreen = 2,
    }

    /// <summary>The names of the window choices, as the list shows them.</summary>
    public static readonly string[] WindowNames = { "Window", "Window, mouse kept inside", "Full screen" };

    /// <summary>How the window is shown.</summary>
    public static WindowKind Window { get; set; } = WindowKind.FullScreen;

    /// <summary>Waits for the screen's refresh.</summary>
    public static bool VSync { get; set; } = true;

    /// <summary>Music volume, 0 to 10.</summary>
    public static int MusicVolume { get; set; } = 8;

    /// <summary>Volume of sounds, 0 to 10.</summary>
    public static int SoundVolume { get; set; } = 8;

    /// <summary>Nature sounds on or off.</summary>
    public static bool Ambience { get; set; } = true;

    /// <summary>How fast the map scrolls when the mouse touches an edge of the window, 0 (off) to 10.</summary>
    public static int EdgeScrollSpeed { get; set; } = 5;

    /// <summary>How fast the arrow keys scroll the map, 1 to 10.</summary>
    public static int KeyScrollSpeed { get; set; } = 5;

    /// <summary>
    /// Minutes of play between autosaves, 0 (off) to 20: the original's "Autosave Frequency"
    /// slider (its row in dbuicontrols holds 0 to 20, 10 at first; the game keeps it in
    /// milliseconds as "AutoSave In Milliseconds").
    /// </summary>
    public static int AutosaveMinutes { get; set; } = 10;

    /// <summary>
    /// The behaviour the player's new soldiers start in, the Interface tab's "Default Unit
    /// Behavior": Aggressive, Stand Ground, Guard or Scout. Aggressive at first, as the original
    /// keeps it ("Unit Default Behavior" in the registry, 5 = Aggressive unless changed).
    /// </summary>
    public static OpenEDMW.Sim.UnitStance DefaultStance { get; set; } = OpenEDMW.Sim.UnitStance.Aggressive;

    /// <summary>
    /// The Interface tab's "Use Group Speed": a group told to move walks at the pace of its
    /// slowest, as a right-button drag always makes it. Off at first, as the original reads it
    /// ("Formation Movement" in the registry, 0 unless set).
    /// </summary>
    public static bool UseGroupSpeed { get; set; }

    /// <summary>
    /// The Interface tab's "Advanced Help": button tips add the long description in yellow (the
    /// tech's advanced help, dbtechtree +236, over the basic one, +232). On at first, as the
    /// original keeps it ("Use Advanced Help", 1 unless set).
    /// </summary>
    public static bool AdvancedHelp { get; set; } = true;

    /// <summary>
    /// The Video tab's "Show Red Blood": off leaves out the effects marked as blood (pools of
    /// blood, red splashes where soldiers are hit). On at first, as the original keeps it
    /// ("Show Blood" in the registry, 1 unless set).
    /// </summary>
    public static bool ShowBlood { get; set; } = true;

    /// <summary>
    /// The name typed on the Multiplayer screen ("Player Name"), which the other players see in
    /// network games; empty uses the Steam name, or the computer's user name without Steam. The
    /// original keeps it between sessions (written when the screen closes, Empires_DMW.exe 0x75b950).
    /// </summary>
    public static string PlayerName { get; set; } = string.Empty;

    /// <summary>The name typed for a hosted network game ("Host Network Game Name"), kept like <see cref="PlayerName"/>; empty for "Name's game".</summary>
    public static string HostGameName { get; set; } = string.Empty;

    /// <summary>The behaviours the Default Unit Behavior list offers, in its order.</summary>
    public static bool IsDefaultStanceChoice(int stance) =>
        (OpenEDMW.Sim.UnitStance)stance is OpenEDMW.Sim.UnitStance.Aggressive or OpenEDMW.Sim.UnitStance.StandGround
            or OpenEDMW.Sim.UnitStance.Guard or OpenEDMW.Sim.UnitStance.Scout;

    /// <summary>Most autosaves kept, 1 to 100 ("Autosaves to Keep", 10 at first); the oldest file goes first.</summary>
    public static int AutosavesToKeep { get; set; } = 10;

    /// <summary>
    /// The file of the last quick save (F9), which Shift+F9 loads, kept between sessions as the
    /// original keeps "Last Quick Save" in the registry.
    /// </summary>
    public static string LastQuickSave { get; set; } = string.Empty;

    /// <summary>The file of the last autosave, which Ctrl+F9 loads ("Last Auto Save").</summary>
    public static string LastAutoSave { get; set; } = string.Empty;

    /// <summary>
    /// The player's changes to the keys from the Customize Hotkeys screen, as the hot key profile
    /// keeps them (<see cref="OpenEDMW.Assets.Ui.HotkeyProfile.Changes"/>): nation, set, command
    /// and value. Empty keeps the tables' keys.
    /// </summary>
    public static IReadOnlyList<(int Nation, int Group, string Name, int Value)> CustomKeys { get; set; } = Array.Empty<(int, int, string, int)>();

    /// <summary>Raised after the settings were put in place, so music and sounds can follow.</summary>
    public static event Action? Changed;

    /// <summary>Raised when the graphics settings change (F2 or the Video tab), so the map view can follow.</summary>
    public static event Action? GraphicsChanged;

    /// <summary>HD graphics on (F2 switches); off is the original game's look.</summary>
    public static bool Hd { get; set; }

    /// <summary>The finer HD choices from the Video tab; they only count while <see cref="Hd"/> is on.</summary>
    public static HdOptions HdChoices { get; set; } = HdOptions.Default;

    /// <summary>Switches between the original look and HD, keeps the choice and lets the view know.</summary>
    public static void ToggleHd(bool keep = true)
    {
        Hd = !Hd;
        if (keep)
        {
            Save();
        }

        GraphicsChanged?.Invoke();
    }

    /// <summary>Reads the saved settings, if any.</summary>
    public static void Load()
    {
        var file = new ConfigFile();
        if (file.Load(FilePath) != Error.Ok)
        {
            return;
        }

        Window = (WindowKind)Math.Clamp((int)file.GetValue("video", "window", (int)Window), 0, 2);
        VSync = (bool)file.GetValue("video", "vsync", VSync);
        MusicVolume = Math.Clamp((int)file.GetValue("audio", "music", MusicVolume), 0, 10);
        SoundVolume = Math.Clamp((int)file.GetValue("audio", "sounds", SoundVolume), 0, 10);
        Ambience = (bool)file.GetValue("audio", "ambience", Ambience);
        EdgeScrollSpeed = Math.Clamp((int)file.GetValue("interface", "edge_scroll", EdgeScrollSpeed), 0, 10);
        KeyScrollSpeed = Math.Clamp((int)file.GetValue("interface", "key_scroll", KeyScrollSpeed), 1, 10);
        Hd = (bool)file.GetValue("video", "hd", Hd);
        HdChoices = HdOptions.Read(file, HdChoices);
        CustomKeys = ReadKeys(file.GetValue("hotkeys", "custom", Array.Empty<string>()).AsStringArray());
        AutosaveMinutes = Math.Clamp((int)file.GetValue("saves", "autosave_minutes", AutosaveMinutes), 0, MostAutosaveMinutes);
        AutosavesToKeep = Math.Clamp((int)file.GetValue("saves", "autosaves_kept", AutosavesToKeep), 1, MostAutosavesKept);
        LastQuickSave = (string)file.GetValue("saves", "last_quick_save", LastQuickSave);
        LastAutoSave = (string)file.GetValue("saves", "last_autosave", LastAutoSave);
        int stance = (int)file.GetValue("interface", "default_unit_behavior", (int)DefaultStance);
        // As the original reads it: anything not in the list is Aggressive.
        DefaultStance = IsDefaultStanceChoice(stance) ? (OpenEDMW.Sim.UnitStance)stance : OpenEDMW.Sim.UnitStance.Aggressive;
        UseGroupSpeed = (bool)file.GetValue("interface", "use_group_speed", UseGroupSpeed);
        AdvancedHelp = (bool)file.GetValue("interface", "advanced_help", AdvancedHelp);
        ShowBlood = (bool)file.GetValue("video", "show_blood", ShowBlood);
        PlayerName = (string)file.GetValue("multiplayer", "player_name", PlayerName);
        HostGameName = (string)file.GetValue("multiplayer", "game_name", HostGameName);
    }

    /// <summary>The ends of the two autosave sliders (dbuicontrols +864).</summary>
    public const int MostAutosaveMinutes = 20;

    /// <inheritdoc cref="MostAutosaveMinutes"/>
    public const int MostAutosavesKept = 100;

    /// <summary>The kept key changes, one "nation|set|value|command" line each; lines that do not read are left out.</summary>
    private static IReadOnlyList<(int Nation, int Group, string Name, int Value)> ReadKeys(string[] lines)
    {
        var keys = new List<(int, int, string, int)>(lines.Length);
        foreach (string line in lines)
        {
            string[] parts = line.Split('|', 4);
            if (parts.Length == 4 && int.TryParse(parts[0], out int nation) && int.TryParse(parts[1], out int group) && int.TryParse(parts[2], out int value)
                && parts[3].Length > 0)
            {
                keys.Add((nation, group, parts[3], value));
            }
        }

        return keys;
    }

    /// <summary>Writes the settings.</summary>
    public static void Save()
    {
        // The same file keeps the game folder the player picked ([game] path): read it first so
        // that writing the settings does not lose it.
        var file = new ConfigFile();
        file.Load(FilePath);
        file.SetValue("video", "window", (int)Window);
        file.SetValue("video", "vsync", VSync);
        file.SetValue("audio", "music", MusicVolume);
        file.SetValue("audio", "sounds", SoundVolume);
        file.SetValue("audio", "ambience", Ambience);
        file.SetValue("interface", "edge_scroll", EdgeScrollSpeed);
        file.SetValue("interface", "key_scroll", KeyScrollSpeed);
        file.SetValue("interface", "default_unit_behavior", (int)DefaultStance);
        file.SetValue("interface", "use_group_speed", UseGroupSpeed);
        file.SetValue("interface", "advanced_help", AdvancedHelp);
        file.SetValue("video", "hd", Hd);
        file.SetValue("video", "show_blood", ShowBlood);
        file.SetValue("multiplayer", "player_name", PlayerName);
        file.SetValue("multiplayer", "game_name", HostGameName);
        HdChoices.Write(file);
        var keys = new string[CustomKeys.Count];
        for (int i = 0; i < keys.Length; i++)
        {
            (int nation, int group, string name, int value) = CustomKeys[i];
            keys[i] = $"{nation}|{group}|{value}|{name}";
        }

        file.SetValue("hotkeys", "custom", keys);
        file.SetValue("saves", "autosave_minutes", AutosaveMinutes);
        file.SetValue("saves", "autosaves_kept", AutosavesToKeep);
        file.SetValue("saves", "last_quick_save", LastQuickSave);
        file.SetValue("saves", "last_autosave", LastAutoSave);
        file.Save(FilePath);
    }

    /// <summary>Puts every setting in place: the window, the mouse and the audio buses.</summary>
    /// <param name="window">False leaves the window and mouse alone (automated checks).</param>
    public static void Apply(bool window = true)
    {
        if (window)
        {
            DisplayServer.WindowSetMode(Window == WindowKind.FullScreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
            DisplayServer.WindowSetVsyncMode(VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
            Input.MouseMode = Window == WindowKind.Window ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Confined;
        }

        ApplyVolumes();
        Changed?.Invoke();
        GraphicsChanged?.Invoke();
    }

    /// <summary>
    /// Sets the music and sound volumes for the moment without keeping them: the settings screen's
    /// sliders change them as they are dragged, as the original's do (its slider events set the
    /// sound manager's master volume at once, and its Cancel puts the kept volumes back).
    /// </summary>
    public static void PreviewVolumes(int music, int sound, bool ambience)
    {
        SetBus(MusicBus, music);
        SetBus(SoundBus, sound);
        SetBus(AmbientBus, ambience ? sound : 0);
    }

    /// <summary>Puts the kept volumes in place (after a preview, or when the settings are applied).</summary>
    public static void ApplyVolumes() => PreviewVolumes(MusicVolume, SoundVolume, Ambience);

    /// <summary>The audio bus of the music.</summary>
    public const string MusicBus = "Music";

    /// <summary>The audio bus of sounds.</summary>
    public const string SoundBus = "Sounds";

    /// <summary>The audio bus of the nature sounds.</summary>
    public const string AmbientBus = "Ambience";

    /// <summary>Music volume as a factor, 0 to 1.</summary>
    public static float MusicFactor => MusicVolume / 10f;

    private static void SetBus(string name, int volume)
    {
        int bus = AudioServer.GetBusIndex(name);
        if (bus < 0)
        {
            bus = AudioServer.BusCount;
            AudioServer.AddBus(bus);
            AudioServer.SetBusName(bus, name);
            AudioServer.SetBusSend(bus, "Master");
        }

        AudioServer.SetBusMute(bus, volume <= 0);
        AudioServer.SetBusVolumeDb(bus, volume <= 0 ? -80f : Mathf.LinearToDb(volume / 10f));
    }
}
