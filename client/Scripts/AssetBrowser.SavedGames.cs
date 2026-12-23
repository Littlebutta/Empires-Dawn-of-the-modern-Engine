using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Saved games on the game's own screens: "Save Game" in the in-game menu writes the match to
/// the saved games folder; "Load Saved Game" in the single player menu, and "Play Saved Game" in
/// the in-game menu, list them and load one.
/// </summary>
public partial class AssetBrowser
{
    /// <summary>The save or load screen on show over the match, if any.</summary>
    private SavedGameList? _gameSaves;

    /// <summary>The load screen on show in the main menu, if any.</summary>
    private SavedGameList? _menuSaves;

    /// <summary>The tick the next match starts playing from, when it is a loaded saved game.</summary>
    private int _resumeAt;

    private int _saveTestStage;
    private int _saveTestTick;
    private ulong _saveTestChecksum;

    /// <summary>
    /// Automated check (<c>--play-save=ticks</c>): at that tick the match is saved and loaded
    /// again, and once the loaded game has caught up its checksum must equal the one saved.
    /// </summary>
    private void StepSaveTest()
    {
        if (_saveTestStage == 0)
        {
            _saveTestStage = int.TryParse(GetArgument("--play-save="), NumberStyles.Integer, CultureInfo.InvariantCulture, out _saveTestTick) && _saveTestTick > 0 ? 1 : -1;
        }

        if (_saveTestStage == 1 && _terrainView.MatchRunning && _terrainView.MatchTick >= _saveTestTick && !_terrainView.CatchingUp)
        {
            _saveTestTick = _terrainView.MatchTick;
            _saveTestChecksum = _terrainView.MatchChecksum;
            string? path = _terrainView.SaveGame("Save test", out string problem);
            GD.Print($"Save test: saved at tick {_saveTestTick}, checksum {_saveTestChecksum:X16}, file {path ?? problem}");
            _saveTestStage = path is not null && LoadSavedGame(path) ? 2 : -1;
        }
        else if (_saveTestStage == 2 && _terrainView.MatchRunning && !_terrainView.CatchingUp && _terrainView.MatchTick >= _saveTestTick)
        {
            ulong loaded = _terrainView.MatchChecksum;
            GD.Print($"Save test: loaded game reached tick {_terrainView.MatchTick}, checksum {loaded:X16}: {(loaded == _saveTestChecksum && _terrainView.MatchTick == _saveTestTick ? "the same match" : "DIFFERENT")}; can save again {_terrainView.CanSave}");
            _saveTestStage = -1;
        }
    }

    /// <summary>Opens the game's save screen over the match.</summary>
    private void ShowSaveScreen()
    {
        if (_gameMenu is null)
        {
            return;
        }

        if (!_terrainView.CanSave)
        {
            _gameMenu.SetNote(_net?.Match is not null && !_net.IsHost
                ? HostOnlySaveText()
                : "This game cannot be saved (a recorded game, or a game still loading).");
            return;
        }

        _gameSaves = SavedGameList.ForSaving(DefaultSaveName());
        if (!_gameMenu.ShowFormOverGame(SavedGameList.SaveFormName, _gameSaves))
        {
            _gameSaves = null;
            _gameMenu.SetNote("The game's save screen was not found.");
        }
    }

    /// <summary>Opens the game's load screen over the match.</summary>
    private void ShowLoadScreenInGame()
    {
        if (_gameMenu is null)
        {
            return;
        }

        if (_net?.Match is not null)
        {
            _gameMenu.SetNote("Leave the network game before loading a saved game.");
            return;
        }

        _gameSaves = SavedGameList.ForLoading(inGame: true);
        _gameSaves.DoubleClicked += path => LoadSavedGame(path);
        if (!_gameMenu.ShowFormOverGame(SavedGameList.LoadFormName, _gameSaves))
        {
            _gameSaves = null;
            _gameMenu.SetNote("The game's load screen was not found.");
        }
    }

    /// <summary>Opens the single player load screen in the main menu.</summary>
    private void ShowLoadScreenInMenu()
    {
        if (_originalMenu is null)
        {
            return;
        }

        _menuSaves ??= SavedGameList.ForLoading(inGame: false);
        _menuSaves.DoubleClicked -= LoadSavedGameFromMenu;
        _menuSaves.DoubleClicked += LoadSavedGameFromMenu;
        if (!_originalMenu.ShowForm(SavedGameList.MenuLoadFormName, _menuSaves))
        {
            _menuSaves = null;
            _originalMenu.SetNote("The game's load screen was not found.");
        }
    }

    private void LoadSavedGameFromMenu(string path) => LoadSavedGame(path);

    /// <summary>A name for a new save: the map and the time of day.</summary>
    private string DefaultSaveName()
    {
        string map = _lastSkirmish is { } last ? MapTypePicker.TitleOf(last.Type) : "Game";
        return $"{map} {DateTime.Now.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture)}";
    }

    /// <summary>The buttons of the save and load screens over the match; true when the press was one of them.</summary>
    private bool OnGameSaveScreenPressed(UiControl control)
    {
        if (_gameSaves is not { } saves || _gameMenu is null)
        {
            return false;
        }

        switch (control.Name)
        {
            case SavedGameList.SaveButton:
                if (_terrainView.SaveGame(saves.Name, out string problem) is null)
                {
                    _gameMenu.SetNote(problem);
                }
                else
                {
                    _gameSaves = null;
                    CloseGameMenu();
                }

                return true;
            case SavedGameList.SaveDeleteButton:
            case SavedGameList.LoadDeleteButton:
                DeleteSave(saves);
                _gameMenu.ShowFormOverGame(saves.FormName, saves);
                return true;
            case SavedGameList.SaveCancelButton:
            case SavedGameList.LoadCancelButton:
                _gameSaves = null;
                OpenGameMenu();
                return true;
            case SavedGameList.LoadButton:
                if (saves.SelectedPath is { } path)
                {
                    LoadSavedGame(path);
                }
                else
                {
                    _gameMenu.SetNote("Choose a saved game first.");
                }

                return true;
            case SavedGameList.LoadInfoButton:
                return true;
            default:
                return false;
        }
    }

    /// <summary>The buttons of the single player load screen; true when the press was one of them.</summary>
    private bool OnMenuLoadScreenPressed(UiControl control)
    {
        if (_menuSaves is not { } saves || _originalMenu is null)
        {
            return false;
        }

        switch (control.Name)
        {
            case SavedGameList.MenuLoadButton:
                if (saves.SelectedPath is { } path)
                {
                    LoadSavedGame(path);
                }
                else
                {
                    _originalMenu.SetNote("Choose a saved game first.");
                }

                return true;
            case SavedGameList.MenuDeleteButton:
                DeleteSave(saves);
                _originalMenu.ShowForm(saves.FormName, saves);
                return true;
            case SavedGameList.MenuCancelButton:
                _menuSaves = null;
                _originalMenu.ShowForm("Single Player Menu");
                return true;
            case SavedGameList.MenuInfoButton:
                return true;
            default:
                return false;
        }
    }

    private static void DeleteSave(SavedGameList saves)
    {
        if (saves.SelectedPath is not { } doomed)
        {
            return;
        }

        try
        {
            File.Delete(doomed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"Saved games: cannot delete {doomed}: {error.Message}");
        }

        saves.Reload();
    }

    /// <summary>Starts the match of a saved game and runs it up to where it was saved.</summary>
    private bool LoadSavedGame(string path)
    {
        if (!RecordingList.TryRead(path, out Dictionary<string, string> settings, out _)
            || !settings.TryGetValue(TerrainView.SavedTickKey, out string? tickText)
            || !int.TryParse(tickText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int savedTick))
        {
            (_gameMenu?.Visible == true ? _gameMenu : _originalMenu)?.SetNote("That saved game cannot be read.");
            return false;
        }

        _gameSaves = null;
        _menuSaves = null;
        PausedHere = false;
        if (_gameMenu is not null)
        {
            CloseGameMenu();
        }

        _resumeAt = Math.Max(1, savedTick);
        bool started = PlayRecordedGame(path);
        if (!started)
        {
            _resumeAt = 0;
            _replayOrders = null;
        }

        return started;
    }
}

/// <summary>
/// The list of saved games on the game's save and load screens (in the match and in the single
/// player menu). The save screen also has the name to save under.
/// </summary>
public sealed class SavedGameList : IMenuFormHost
{
    /// <summary>Designer names of the forms in dbuiforms.</summary>
    public const string SaveFormName = "In Game Scenario & Save Game Screen";

    /// <inheritdoc cref="SaveFormName"/>
    public const string LoadFormName = "In Game Scenario & Load Game Screen";

    /// <inheritdoc cref="SaveFormName"/>
    public const string MenuLoadFormName = "Single Player Load Game Screen";

    /// <summary>The forms' buttons.</summary>
    public const string SaveButton = "Save Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string SaveDeleteButton = "Save's Delete Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string SaveCancelButton = "Save's Cancel Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string LoadButton = "Load Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string LoadDeleteButton = "Load's Delete Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string LoadCancelButton = "Load's Cancel Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string LoadInfoButton = "Load File Info Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string MenuLoadButton = "SP_Load Load Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string MenuDeleteButton = "SP_Load Delete Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string MenuCancelButton = "SP_Load Cancel Button";

    /// <inheritdoc cref="SaveButton"/>
    public const string MenuInfoButton = "SP_Load Info Button";

    private readonly string _listBox;
    private readonly string? _infoBox;
    private readonly string? _nameBox;
    private readonly List<string> _paths = new();
    private int _selected = -1;

    private SavedGameList(string formName, string listBox, string? infoBox, string? nameBox, string name)
    {
        FormName = formName;
        _listBox = listBox;
        _infoBox = infoBox;
        _nameBox = nameBox;
        Name = name;
        Reload();
        if (nameBox is not null)
        {
            // Saving starts with a new name; picking a save from the list writes over it.
            _selected = -1;
        }
    }

    /// <summary>The save screen over the match, with a name to save under.</summary>
    public static SavedGameList ForSaving(string name) =>
        new(SaveFormName, "Save File List Box", null, "Save As Game Edit Box", name);

    /// <summary>A load screen: over the match, or in the single player menu.</summary>
    public static SavedGameList ForLoading(bool inGame) => inGame
        ? new(LoadFormName, "Load File List Box", "Load's Info Multiline Textlabel", null, string.Empty)
        : new(MenuLoadFormName, "SP_Load File List Box", "SP_Load Info Multiline TextLabel", null, string.Empty);

    /// <summary>The form this list is shown on.</summary>
    public string FormName { get; }

    /// <summary>The name to save under.</summary>
    public string Name { get; private set; }

    /// <summary>The chosen saved game's file; null when none is chosen.</summary>
    public string? SelectedPath => _selected >= 0 && _selected < _paths.Count ? _paths[_selected] : null;

    /// <summary>A saved game was double-clicked: load it.</summary>
    public event Action<string>? DoubleClicked;

    /// <summary>Reads the folder again, newest first.</summary>
    public void Reload()
    {
        _paths.Clear();
        var files = new List<FileInfo>();
        foreach (string file in Directory.GetFiles(TerrainView.SaveFolder(), "*" + TerrainView.SaveExtension))
        {
            files.Add(new FileInfo(file));
        }

        files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        foreach (FileInfo file in files)
        {
            _paths.Add(file.FullName);
        }

        _selected = _nameBox is null && _paths.Count > 0 ? 0 : -1;
    }

    /// <summary>A few lines about a saved game for the info box (and the network lobby's).</summary>
    public static string Describe(string path)
    {
        if (!RecordingList.TryRead(path, out Dictionary<string, string> settings, out _))
        {
            return "This saved game cannot be read.";
        }

        string Get(string key) => settings.TryGetValue(key, out string? value) ? value : "?";
        int tick = int.TryParse(Get(TerrainView.SavedTickKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int saved) ? saved : 0;
        TimeSpan played = TimeSpan.FromSeconds(tick / (double)SimWorld.TicksPerSecond);
        int type = int.TryParse(Get("type"), out int parsed) ? parsed : 0;
        return $"Saved {Get("date")}\n{Get("players")} players, {Get("tiles")} x {Get("tiles")} tiles\n"
            + $"{MapTypePicker.TitleOf((SkirmishMapType)type)}\n{played:h\\:mm\\:ss} played";
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public bool Shows(UiControl control) => true;

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        if (control.Name == _nameBox)
        {
            return Name;
        }

        if (control.Name == _infoBox)
        {
            return SelectedPath is { } path ? Describe(path) : (_paths.Count == 0 ? "There are no saved games yet. Save one from the in-game menu." : string.Empty);
        }

        return null;
    }

    /// <inheritdoc/>
    public void Edited(UiControl control, string text)
    {
        if (control.Name == _nameBox)
        {
            Name = text;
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
    public bool? CheckedOf(UiControl control) => null;

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control) => null;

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

    /// <inheritdoc/>
    public IReadOnlyList<string>? ItemsOf(UiControl control, out int selected)
    {
        selected = _selected;
        return control.Name == _listBox ? _paths.ConvertAll(path => Path.GetFileNameWithoutExtension(path)) : null;
    }

    /// <inheritdoc/>
    public void Picked(UiControl control, int index, bool twice)
    {
        if (control.Name != _listBox || index < 0 || index >= _paths.Count)
        {
            return;
        }

        _selected = index;
        if (_nameBox is not null)
        {
            // Saving over an old game: its name goes in the box.
            Name = Path.GetFileNameWithoutExtension(_paths[index]);
        }
        else if (twice)
        {
            DoubleClicked?.Invoke(_paths[index]);
        }
    }
}
