using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Assets.Vfs;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own in-game menu ("In-game Options form"), opened with Escape during a match.
/// The match stands still while it is open, as in the original's single player games.
/// </summary>
public partial class AssetBrowser
{
    private OriginalMenu? _gameMenu;
    private GameMenu? _gameMenuHost;
    /// <summary>True while the player here has paused the match with the menu's Pause button; the match shows "GAME PAUSED".</summary>
    private bool PausedHere
    {
        get => _terrainView.PausedByPlayer;
        set => _terrainView.PausedByPlayer = value;
    }
    private (int Tiles, int Players, int Seed, SkirmishMapType Type, IReadOnlyList<Color>? Colors, IReadOnlyList<int>? Nations, bool Globe)? _lastSkirmish;

    /// <summary>Escape opens the in-game menu during a match and closes it again.</summary>
    public override void _UnhandledKeyInput(InputEvent inputEvent)
    {
        // Escape leaves the Multiplayer screen for the main menu, as its Main Menu button does.
        if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } && _mpMenu is not null && _menu.Visible
            && _originalMenu?.Form?.Name == MultiplayerMenu.FormName)
        {
            CloseMultiplayerScreen();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (inputEvent is InputEventKey { Pressed: true, Echo: false } other && other.Keycode != Key.Escape)
        {
            if (_gameMenu is not null && !_gameMenu.Visible && !_menu.Visible && _terrainView.MatchRunning && UseMatchKey(other))
            {
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        if (inputEvent is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } || _gameMenu is null)
        {
            return;
        }

        if (_gameMenu.Visible)
        {
            CloseGameMenu();
            GetViewport().SetInputAsHandled();
        }
        else if (!_menu.Visible && _terrainView.MatchRunning)
        {
            if (_terrainView.CancelPlacing())
            {
                // Escape first gives up placing a building.
                GetViewport().SetInputAsHandled();
                return;
            }

            OpenGameMenu();
            GetViewport().SetInputAsHandled();
        }
    }

    private void BuildGameMenu(OpenEDMW.Assets.Install.GameInstall install, GameFileSystem fileSystem)
    {
        if (_gameMenu is not null)
        {
            RemoveChild(_gameMenu);
            _gameMenu.QueueFree();
            _gameMenu = null;
        }

        OriginalMenu? menu = OriginalMenu.Create(fileSystem, install, LoadTextureByName);
        if (menu is null)
        {
            return;
        }

        menu.Visible = false;
        menu.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(menu);
        menu.ControlPressed += OnGameMenuPressed;
        menu.ClickedOutside += CloseGameMenu;
        menu.HostedChange += () =>
        {
            if (_settings is not null)
            {
                // The numbers beside the settings sliders follow them.
                _gameMenu?.RefreshHostedTexts();
                return;
            }

            // A saved game picked from the list: show its name or its details.
            if (_gameSaves is { } saves)
            {
                _gameMenu?.ShowFormOverGame(saves.FormName, saves);
                return;
            }

            // The alliance window's player list scrolled (wheel or scroll bar): show the rows again.
            if (_diplomacy is { } diplomacy && _gameMenu?.ShowFormOverGame(DiplomacyMenu.FormName, diplomacy) == true)
            {
                _gameMenu.FadeWhenMouseAway = true;
            }
        };
        _gameMenu = menu;
        BuildHud(menu);
        BuildChatBox(install, fileSystem);
    }

    private void OpenGameMenu()
    {
        _confirming = null;
        if (_gameMenu is null)
        {
            return;
        }

        bool paused = _net?.Match is { } match ? match.Pausing : PausedHere;
        _gameMenuHost = new GameMenu(paused, _lastSkirmish?.Type, _lastSkirmish?.Tiles ?? 0, _originalMenu?.TextOfString(30666) is { Length: > 0 } unpause ? unpause : "Unpause Game");
        if (!_gameMenu.ShowFormOverGame(GameMenu.FormName, _gameMenuHost))
        {
            return;
        }

        _gameMenu.Visible = true;

        // A network match goes on behind the menu; its Pause button stops everyone (see PauseNetworkMatch).
        _terrainView.Paused = _net?.Match is null || PausedHere;
    }

    private DiplomacyMenu? _diplomacy;

    /// <summary>Opens the game's "Alliance and Tribute" window over the match.</summary>
    /// <summary>
    /// The original's fixed keys of a match that open windows or keep the game (registered at
    /// Empires_DMW.exe 0x763xxx): F9 Quick Save, Shift+F9 loads the last quick save, F10 the
    /// options menu, F11 the clock, Page Up the chat log. True when the key was one of them.
    /// </summary>
    private bool UseMatchKey(InputEventKey key)
    {
        if (key.AltPressed)
        {
            return false;
        }

        switch (key.Keycode)
        {
            case Key.F9 when key.CtrlPressed && !key.ShiftPressed:
                LoadLastSave(GameSettings.LastAutoSave, "Autosave load");
                return true;
            case Key.F9 when !key.CtrlPressed:
                if (key.ShiftPressed)
                {
                    LoadLastSave(GameSettings.LastQuickSave, "Quick load");
                }
                else
                {
                    QuickSave();
                }

                return true;
            case Key.F10 when !key.CtrlPressed && !key.ShiftPressed:
                OpenGameMenu();
                return true;
            case Key.F11 when !key.CtrlPressed && !key.ShiftPressed:
                GameHud.ClockShown = !GameHud.ClockShown;
                _hud?.QueueRedraw();
                return true;
            case Key.Pageup when !key.CtrlPressed && !key.ShiftPressed:
                OpenChatLog();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// F9: the match is saved at once as "Quick Save" with the date and time, in the original's
    /// form ("Quick Save 2026.12.22 - 06h.30m.15s"; 0x759ad1 with string 30680). The file is
    /// kept as the last quick save, also for later sessions (the original's "Last Quick Save").
    /// </summary>
    private void QuickSave()
    {
        string? path = _terrainView.SaveGame(StampedSaveName(QuickSaveText, "Quick Save"), out string problem);
        if (path is not null)
        {
            GameSettings.LastQuickSave = path;
            GameSettings.Save();
        }
        else
        {
            _terrainView.ShowSavedNote(problem);
        }

        GD.Print(path is not null ? $"Quick save: {path}" : $"Quick save: {problem}");
    }

    /// <summary>
    /// Shift+F9 and Ctrl+F9: the last quick save or autosave is loaded, if it is still there.
    /// The original allows it in single player only (string 30664).
    /// </summary>
    private void LoadLastSave(string path, string what)
    {
        if (_net?.Match is not null)
        {
            _terrainView.ShowSavedNote(_gameMenu?.TextOfString(SinglePlayerLoadText) is { Length: > 0 } text ? text : "Quick load is for single player games only.");
            return;
        }

        if (path.Length == 0 || !System.IO.File.Exists(path))
        {
            GD.Print($"{what}: no saved game");
            return;
        }

        GD.Print($"{what}: {path}");
        LoadSavedGame(path);
    }

    /// <summary>A save name of a word from the game's strings and the date and time, as the original writes it ("%s %4d.%02d.%02d - %02dh.%02dm.%02ds").</summary>
    private string StampedSaveName(int stringId, string fallback)
    {
        string title = _gameMenu?.TextOfString(stringId) is { Length: > 0 } text ? text : fallback;
        return $"{title} {DateTime.Now.ToString("yyyy.MM.dd - HH'h'.mm'm'.ss's'", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>"Quick Save" in the game's strings.</summary>
    private const int QuickSaveText = 30680;

    /// <summary>"AutoSave" in the game's strings, the first word of every autosave's name.</summary>
    private const int AutoSaveText = 30679;

    /// <summary>"Quick load is for single player games only."</summary>
    private const int SinglePlayerLoadText = 30664;

    /// <summary>True for automated checks (a match or file named on the command line), which never autosave unless asked.</summary>
    private bool _automated;

    /// <summary>Seconds of unpaused play since the last autosave, or since the match began.</summary>
    private double _autosaveSeconds;

    /// <summary>The match the autosave clock counts for; a new match starts it again.</summary>
    private object? _autosaveMatch;

    /// <summary>Seconds between autosaves given by <c>--autosave-seconds=N</c> for checks; automated runs otherwise never autosave.</summary>
    private double? _autosaveSecondsForCheck;

    /// <summary>The Default Unit Behavior an automated check starts matches with (--default-stance=N), over the saved setting.</summary>
    private OpenEDMW.Sim.UnitStance? _stanceForCheck;

    /// <summary>
    /// The original's autosave (main loop 0x5b1fb2): while a match is played and not paused, the
    /// time adds up, and past the chosen minutes the match is saved as "AutoSave" with the date
    /// and time (0x5b0aa4). Before it is written, the oldest "AutoSave" files go until one fewer
    /// than "Autosaves to Keep" are left (0x5a9abf), so the new one makes the number. Matches
    /// that cannot be saved (network matches, recorded games) are not autosaved.
    /// </summary>
    private void StepAutosave(double delta)
    {
        object? match = _terrainView.CurrentMatch;
        if (!ReferenceEquals(match, _autosaveMatch))
        {
            _autosaveMatch = match;
            _autosaveSeconds = 0;
        }

        double every = _autosaveSecondsForCheck ?? (_automated ? 0 : GameSettings.AutosaveMinutes * 60.0);
        if (match is null || every <= 0 || !_terrainView.CanSave || _terrainView.Paused || _terrainView.CatchingUp || _terrainView.MatchEndedHere)
        {
            return;
        }

        _autosaveSeconds += delta;
        if (_autosaveSeconds < every)
        {
            return;
        }

        _autosaveSeconds = 0;
        Autosave();
    }

    /// <summary>Writes an autosave now, after clearing out the oldest ones.</summary>
    private void Autosave()
    {
        string title = _gameMenu?.TextOfString(AutoSaveText) is { Length: > 0 } text ? text : "AutoSave";
        int removed = RemoveOldAutosaves(title, GameSettings.AutosavesToKeep - 1);
        string? path = _terrainView.SaveGame(StampedSaveName(AutoSaveText, "AutoSave"), out string problem);
        if (path is not null)
        {
            GameSettings.LastAutoSave = path;
            GameSettings.Save();
        }

        GD.Print(path is not null ? $"Autosave: {path} (older ones removed: {removed})" : $"Autosave: {problem}");
    }

    /// <summary>Deletes the oldest autosaves (files named "AutoSave ...") until at most <paramref name="keep"/> are left; returns how many went.</summary>
    private static int RemoveOldAutosaves(string title, int keep)
    {
        var files = new List<System.IO.FileInfo>();
        try
        {
            foreach (string file in System.IO.Directory.GetFiles(TerrainView.SaveFolder(), title + " *" + TerrainView.SaveExtension))
            {
                files.Add(new System.IO.FileInfo(file));
            }
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
        int removed = 0;
        for (int i = 0; i < files.Count - Math.Max(0, keep); i++)
        {
            try
            {
                files[i].Delete();
                removed++;
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                GD.PrintErr($"Autosave: could not remove {files[i].Name}: {error.Message}");
            }
        }

        return removed;
    }

    /// <summary>The chat log while it is open over the match.</summary>
    private ChatLogMenu? _chatLog;

    /// <summary>Page Up: the chat log window over the match (paused in single player, as the other windows).</summary>
    private void OpenChatLog()
    {
        if (_gameMenu is null || _gameMenu.Visible || !_terrainView.MatchRunning || _chat is null)
        {
            return;
        }

        var log = new ChatLogMenu(_chat.History);
        if (_gameMenu.ShowFormOverGame(ChatLogMenu.FormName, log))
        {
            _chatLog = log;
            _gameMenu.Visible = true;
            _terrainView.Paused = _net?.Match is null || PausedHere;
            GD.Print($"Chat log: {log.LineCount} lines");
        }
    }

    /// <summary>The Civilization Transition window while it is open over the match.</summary>
    private NationChoiceMenu? _nationForm;

    /// <summary>The game's nation table, read once.</summary>
    private IReadOnlyList<CivilizationRow>? _civilizations;

    private IReadOnlyList<CivilizationRow> Civilizations()
    {
        if (_civilizations is not null)
        {
            return _civilizations;
        }

        _civilizations = Array.Empty<CivilizationRow>();
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbphoenixcivtable.dat", out GameFile? file))
        {
            try
            {
                _civilizations = CivilizationTable.Read(_fileSystem.ReadAllBytes(file));
            }
            catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
            {
                GD.PushWarning($"The nation table could not be read: {exception.Message}");
            }
        }

        return _civilizations;
    }

    /// <summary>A nation's row of the nation table, or null.</summary>
    private CivilizationRow? CivilizationOf(Nation? nation) =>
        nation is not null && nation.MusicIndex >= 0 && nation.MusicIndex < Civilizations().Count ? Civilizations()[nation.MusicIndex] : null;

    /// <summary>
    /// The town centre's advance to World War I: the original's Civilization Transition window
    /// over the match (paused in single player, as the other windows). The choices are shown in
    /// the technology table's order, as the original lists the epoch's advances.
    /// </summary>
    private bool OpenNationChoiceForm(int building, IReadOnlyList<NationChoice> offered)
    {
        if (_gameMenu is null || _gameMenu.TextOfString(30146) is not { Length: > 0 })
        {
            return false;
        }

        if (_gameMenu.Visible || !_terrainView.MatchRunning || offered.Count == 0)
        {
            return true;
        }

        var order = new Dictionary<int, int>();
        IReadOnlyList<TechEntry> entries = TechEntries();
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            order[entries[index].Id] = index;
        }

        var choices = new List<NationChoice>(offered);
        choices.Sort((a, b) => order.GetValueOrDefault(a.Research.Id, int.MaxValue).CompareTo(order.GetValueOrDefault(b.Research.Id, int.MaxValue)));
        var names = choices.ConvertAll(choice =>
            CivilizationOf(choice.Research.Becomes) is { NameStringId: > 0 } row && _gameMenu.TextOfString(row.NameStringId) is { Length: > 0 } name
                ? name
                : choice.Research.Becomes?.Name ?? choice.Research.Name);
        int transition = CivilizationOf(_terrainView.HumanNation)?.TransitionTextStringId ?? 0;
        var form = new NationChoiceMenu(
            building,
            EpochName(choices[0].Research.FromEpoch + 1),
            transition > 0 ? _gameMenu.TextOfString(transition) : string.Empty,
            choices,
            names);
        if (!_gameMenu.ShowFormOverGame(NationChoiceMenu.FormName, form))
        {
            return false;
        }

        _nationForm = form;
        _gameMenu.ClosesOnClickOutside = true;
        _gameMenu.Visible = true;
        _terrainView.Paused = _net?.Match is null || PausedHere;
        GD.Print($"Nation choice window: '{form.Title}', {form.Text.Length} letters of text, choices {string.Join(", ", form.Names)}");
        return true;
    }

    /// <summary>Automated check of the Civilization Transition window: a click outside or inside it, or a press of one of its controls.</summary>
    private void PressNationChoiceForCheck(string press)
    {
        if (press is "outside" or "inside")
        {
            // Where the form's 4:3 area lies in the window, as OriginalMenu lays it out.
            Vector2 size = GetViewport().GetVisibleRect().Size;
            float height = Mathf.Min(size.Y, size.X * 3f / 4f);
            var area = new Rect2((size.X - (height * 4f / 3f)) / 2f, (size.Y - height) / 2f, height * 4f / 3f, height);
            Vector2 at = press == "outside" ? new Vector2(8f, 8f) : area.Position + (new Vector2(0.27f, 0.70f) * area.Size);
            GetViewport().PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at });
            GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = at, GlobalPosition = at });
            GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at });
        }
        else
        {
            _gameMenu?.PressForCheck(press);
        }

        GetTree().CreateTimer(1.0).Timeout += () =>
            GD.Print($"Nation choice check: {press}: window {(_nationForm is null ? "closed" : "open")}; {_terrainView.NationChoiceCheck()}");
    }

    private void OpenDiplomacy()
    {
        if (_gameMenu is null || _gameMenu.Visible || !_terrainView.MatchRunning || _terrainView.DiplomacyHost() is not { } host)
        {
            return;
        }

        _diplomacy = host;
        host.CustomChat.UnionWith(_customChat);
        if (_gameMenu.ShowFormOverGame(DiplomacyMenu.FormName, host))
        {
            // See-through while the mouse is away from it, so the match shows behind the long player list.
            _gameMenu.FadeWhenMouseAway = true;
            _gameMenu.Visible = true;
            _terrainView.Paused = _net?.Match is null || PausedHere;
        }
        else
        {
            _diplomacy = null;
        }
    }

    private SettingsMenu? _settings;

    /// <summary>The Customize Hotkeys screen while it is open over the in-game settings.</summary>
    private HotkeyMenu? _gameHotkeys;

    private void CloseGameMenu()
    {
        _gameSaves = null;
        _diplomacy = null;
        _settings?.Cancel();
        _settings = null;
        _gameHotkeys = null;
        _chatLog = null;
        _nationForm = null;
        if (_gameMenu is not null)
        {
            _gameMenu.Visible = false;
        }

        _terrainView.Paused = PausedHere;
    }

    private void OnGameMenuPressed(UiControl control)
    {
        _sounds.PlayTableSound(control.SoundId);
        if (OnGameSaveScreenPressed(control))
        {
            return;
        }

        if (_chatLog is not null)
        {
            if (control.Name == ChatLogMenu.CloseButton)
            {
                CloseGameMenu();
            }

            return;
        }

        if (_nationForm is { } nations)
        {
            // A nation's button sends its advance and closes the window (Empires_DMW.exe 0x758a45).
            if (nations.ChoiceOf(control) is { } picked)
            {
                CloseGameMenu();
                _terrainView.ChooseNation(nations.Building, picked);
            }

            return;
        }

        if (_gameHotkeys is { } keys && _gameMenu is not null)
        {
            if (OnHotkeysPressed(keys, control, _gameMenu))
            {
                _gameHotkeys = null;
                if (_settings is not null)
                {
                    _gameMenu.ShowFormOverGame(SettingsMenu.FormName, _settings);
                }
                else
                {
                    OpenGameMenu();
                }
            }

            return;
        }

        if (_settings is { } settings && _gameMenu is not null)
        {
            switch (control.Name)
            {
                case SettingsMenu.HotkeysButton:
                    _gameHotkeys = OpenHotkeys(_gameMenu, overGame: true);
                    break;
                case SettingsMenu.OkButton:
                    settings.Accept();
                    _settings = null;
                    OpenGameMenu();
                    break;
                case SettingsMenu.CancelButton:
                    settings.Cancel();
                    _settings = null;
                    OpenGameMenu();
                    break;
                default:
                    if (settings.Pressed(control))
                    {
                        _gameMenu.ShowFormOverGame(SettingsMenu.FormName, settings);
                    }

                    break;
            }

            return;
        }

        if (_diplomacy is { } diplomacy)
        {
            switch (control.Name)
            {
                case DiplomacyMenu.OkButton:
                    _terrainView.IssueAll(diplomacy.Orders(_terrainView.NextTick));
                    _customChat.Clear();
                    _customChat.UnionWith(diplomacy.CustomChat);
                    CloseGameMenu();
                    break;
                case DiplomacyMenu.CancelButton:
                    CloseGameMenu();
                    break;
                default:
                    if (diplomacy.Pressed(control))
                    {
                        if (_gameMenu?.ShowFormOverGame(DiplomacyMenu.FormName, diplomacy) == true)
                        {
                            _gameMenu.FadeWhenMouseAway = true;
                        }
                    }

                    break;
            }

            return;
        }

        switch (control.Name)
        {
            case "IGO Game Settings Button" when _gameMenu is not null:
                _settings = new SettingsMenu(_gameMenu.TextOfString, number => _sounds.PlayTableSound(number));
                if (!_gameMenu.ShowFormOverGame(SettingsMenu.FormName, _settings))
                {
                    _settings = null;
                }

                break;
            case "IGO Return to Game Button":
                CloseGameMenu();
                break;
            case "IGO Save Game Button":
                ShowSaveScreen();
                break;
            case "IGO Play Saved Game Button":
                ShowLoadScreenInGame();
                break;
            case "IGO Pause-unpause Button" when _net?.Match is not null:
                // As in the original: anyone pauses (four times each) or unpauses, for everyone.
                if (_terrainView.PauseNetworkMatch())
                {
                    CloseGameMenu();
                }
                else
                {
                    _gameMenu?.SetNote(_originalMenu?.TextOfString(10071) is { Length: > 0 } limit ? limit : "You can't pause the game, you are over the pause limit");
                }

                break;
            case "IGO Restart Game Button" when _net?.Match is not null:
                _gameMenu?.SetNote("A network game cannot be restarted; leave it and host a new one.");
                break;
            case "IGO Pause-unpause Button":
                PausedHere = !PausedHere;
                CloseGameMenu();
                break;
            case "IGO Restart Game Button" when _confirming != control.Name:
                _confirming = control.Name;
                _gameMenu?.SetNote("Restart this game? Everything in it so far is lost. Press Restart Game again to restart.");
                break;
            case "IGO Resign Button" when _terrainView.MatchEndedHere:
                _gameMenu?.SetNote("This game is already over for you. Quit to see its statistics.");
                break;
            case "IGO Resign Button" when _confirming != control.Name:
                _confirming = control.Name;
                _gameMenu?.SetNote("Give up this game? You are defeated and can watch the rest. Press Resign again to resign.");
                break;
            case "IGO Quit this Game Button" when _confirming != control.Name && !_terrainView.MatchEndedHere:
                _confirming = control.Name;
                _gameMenu?.SetNote("Leave this game for its statistics? Press the button again to leave.");
                break;
            case "IGO Restart Game Button":
                _confirming = null;
                PausedHere = false;
                CloseGameMenu();
                if (_lastSkirmish is { } last)
                {
                    StartSkirmish(last.Tiles, last.Players, last.Seed, last.Type, last.Colors, last.Nations, globe: last.Globe);
                }

                break;
            case "IGO Resign Button":
                // As in the original, resigning defeats the player on every computer and the match
                // goes on: the defeat picture shows, and Quit then leads to the statistics.
                _confirming = null;
                PausedHere = false;
                CloseGameMenu();
                _terrainView.Resign();
                break;
            case "IGO Quit this Game Button":
                _confirming = null;
                // The Post Game Statistics come next, as in the original, and "Exit Summary" leads
                // on to the main menu.
                PausedHere = false;
                CloseGameMenu();
                LeaveForPostGame();
                break;
            default:
                _gameMenu?.SetNote("This part of the game is not available in OpenEDMW yet.");
                break;
        }
    }

    /// <summary>The in-game menu button pressed once and waiting for a second press to confirm, if any.</summary>
    private string? _confirming;

    /// <summary>The Post Game Statistics screen on show, if it is.</summary>
    private PostGameStatistics? _postGame;

    /// <summary>
    /// Leaves the match for the Post Game Statistics screen, its figures taken before the match
    /// goes; the main menu when there is no match to show.
    /// </summary>
    private void LeaveForPostGame()
    {
        _hud?.ForgetQuestion();
        PostGameStatistics? summary = _terrainView.PostGameHost(LoadTextureByName);
        LeaveMultiplayer();
        ShowMenu();
        if (summary is not null && _originalMenu?.ShowForm(PostGameStatistics.FormName, summary) == true)
        {
            _postGame = summary;
            return;
        }

        _postGame = null;
        _originalMenu?.ShowForm("Main Menu Screen");
    }

    /// <summary>A button of the Post Game Statistics screen was pressed; false when the screen is not on show.</summary>
    private bool OnPostGamePressed(OpenEDMW.Assets.Ui.UiControl control)
    {
        if (_postGame is not { } summary || _originalMenu is null)
        {
            return false;
        }

        if (_originalMenu.Form?.Name != PostGameStatistics.FormName)
        {
            // Another screen took its place without "Exit Summary".
            _postGame = null;
            return false;
        }

        if (control.Name == PostGameStatistics.ExitButton)
        {
            _postGame = null;
            _originalMenu.ShowForm("Main Menu Screen");
        }
        else if (summary.Pressed(control))
        {
            _originalMenu.ShowForm(PostGameStatistics.FormName, summary);
        }

        return true;
    }

    private GameHud? _hud;
    private Control _margin = null!;
    private Control _topBar = null!;
    private IReadOnlyList<TechEntry>? _techEntries;
    private IReadOnlyDictionary<int, GameButton>? _gameButtons;

    /// <summary>Puts the original in-game bar over the map view; it shows itself during matches.</summary>
    private void BuildHud(OriginalMenu menu)
    {
        _techEntries = null;
        _abilityInfos = null;
        _calamityRows = null;
        _techByKey = null;
        _techById = null;
        _globalHotkeys = null;
        _hotkeys = null;
        _powerEntries = null;
        _gameButtons = null;
        if (_hud is not null)
        {
            _hud.GetParent()?.RemoveChild(_hud);
            _hud.QueueFree();
            _hud = null;
        }

        GameHud? hud = menu.CreateHud();
        if (hud is null)
        {
            return;
        }

        hud.Source = _terrainView;
        hud.NationName = "England";
        hud.MenuPressed += () =>
        {
            if (_gameMenu is not null && !_gameMenu.Visible && _terrainView.MatchRunning)
            {
                OpenGameMenu();
            }
        };
        hud.DiplomacyPressed += OpenDiplomacy;
        hud.KeyText = name => _terrainView.KeyText(name);
        _terrainView.AttachHud(hud);
        _terrainView.ButtonLookup = FindButton;
        _terrainView.ActionButtonLookup = FindActionButton;
        _terrainView.SiteUnitLookup = FindSiteUnit;
        _terrainView.ProductionLookup = FindProductions;
        _terrainView.ResearchLookup = FindResearches;
        _terrainView.AbilityLookup = FindAbilities;
        _terrainView.CalamityLookup = FindCalamity;
        _terrainView.AnnouncedPowerLookup = FindAnnouncedPower;
        _terrainView.PowerEntryLookup = FindPowerEntry;
        _terrainView.TechKeyLookup = FindTechKey;
        _terrainView.ActionKeyLookup = FindActionKey;
        _terrainView.GlobalHotkeys = GlobalHotkeys();
        _terrainView.Hotkeys = Hotkeys();
        _terrainView.DiplomacyRequested -= OpenDiplomacy;
        _terrainView.DiplomacyRequested += OpenDiplomacy;
        _terrainView.NationChoiceForm = OpenNationChoiceForm;
        _terrainView.WindowOpen = () => _gameMenu?.Visible == true;
        _terrainView.AftermathLookup = FindAftermath;
        _terrainView.LeftoverLookup = FindLeftover;
        _terrainView.EpochChanged -= OnEpochChanged;
        _terrainView.EpochChanged += OnEpochChanged;
        _terrainView.NationChanged -= OnNationChanged;
        _terrainView.NationChanged += OnNationChanged;
        _terrainView.PlaybackComplete -= OnPlaybackComplete;
        _terrainView.PlaybackComplete += OnPlaybackComplete;
        _terrainView.PlaybackRestartPressed -= OnPlaybackRestartPressed;
        _terrainView.PlaybackRestartPressed += OnPlaybackRestartPressed;
        hud.EpochName = EpochName;
        hud.GameText = id => _originalMenu?.TextOfString(id);
        _hud = hud;
    }

    /// <summary>
    /// During a match the window belongs to the game: the viewer's own bars and margins go, and
    /// come back with the main menu.
    /// </summary>
    private void ShowViewerChrome(bool show)
    {
        bool keep = show || _hud is null;
        _topBar.Visible = keep;
        _fileLabel.Visible = keep;
        foreach (string side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
        {
            _margin.AddThemeConstantOverride(side, keep ? 8 : 0);
        }
    }

    /// <summary>Every entry of the game's technology table, read once.</summary>
    private IReadOnlyList<TechEntry> TechEntries()
    {
        if (_techEntries is not null)
        {
            return _techEntries;
        }

        _techEntries = Array.Empty<TechEntry>();
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbtechtree.dat", out GameFile? file))
        {
            try
            {
                _techEntries = TechTreeTable.Read(_fileSystem.ReadAllBytes(file));
            }
            catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
            {
                GD.PushWarning($"The technology table could not be read: {exception.Message}");
            }
        }

        return _techEntries;
    }

    /// <summary>The game's button table, read once.</summary>
    private IReadOnlyDictionary<int, GameButton> GameButtons()
    {
        if (_gameButtons is not null)
        {
            return _gameButtons;
        }

        _gameButtons = new Dictionary<int, GameButton>();
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbbuttons.dat", out GameFile? file))
        {
            try
            {
                _gameButtons = ButtonTable.Read(_fileSystem.ReadAllBytes(file));
            }
            catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
            {
                GD.PushWarning($"The button table could not be read: {exception.Message}");
            }
        }

        return _gameButtons;
    }

    /// <summary>
    /// What an object type can make at the human nation's first epoch: every object entry of the
    /// technology table that names it as its maker, with the picture and place of its button.
    /// </summary>
    private const string PlaceholderPicture = "zut_smileyface";

    /// <summary>
    /// The object types of a nation's citizen and of the town centre that trains it, from the
    /// technology table; (-1, -1) when the table does not hold the nation or its models are missing.
    /// </summary>
    private (int Citizen, int TownCenter) NationTypes(Nation nation)
    {
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind == TechKind.Object && entry.Name == nation.CitizenEntry && entry.ObjectId > 0 && entry.BuiltByObjectIds.Count > 0
                && ResolveScenery(entry.ObjectId) is not null && ResolveScenery(entry.BuiltByObjectIds[0]) is not null)
            {
                return (entry.ObjectId, entry.BuiltByObjectIds[0]);
            }
        }

        return (-1, -1);
    }

    private Nation _humanNation = Nation.Medieval[0];

    /// <summary>The music follows the human player into the new epoch.</summary>
    private void OnEpochChanged(int epoch)
    {
        _music.SetNation(_humanNation.MusicIndex, epoch);
        GD.Print($"Epoch: the human player is now in epoch {epoch} ({EpochName(epoch)}).");
    }

    /// <summary>The human player has become another nation: its bar art and music take over.</summary>
    private void OnNationChanged(Nation nation)
    {
        ShowNation(nation);
        GD.Print($"Nation: the human player is now {nation.Name}.");
    }

    /// <summary>The human player's nation decides the art of the in-game bar and the music.</summary>
    private void ShowNation(Nation nation)
    {
        _humanNation = nation;
        _terrainView.HumanNation = nation;
        if (_hud is not null)
        {
            _hud.NationCode = nation.HudCode;
            _hud.NationAge = nation.HudAge;
            _hud.NationName = nation.Name;
        }

        _music.SetNation(nation.MusicIndex, OpenEDMW.Assets.Sounds.MusicTable.FirstEpoch);
    }

    private IReadOnlyList<Production> FindProductions(int makerTypeId)
    {
        var found = new List<Production>();
        var seen = new HashSet<int>();
        var shown = new HashSet<(int Button, int Epoch)>();
        foreach (TechEntry entry in TechEntries())
        {
            // Epoch 0 marks units a building makes in every epoch, such as the Korean town
            // centre's Falcon; buildings filed that way are editor or scenario pieces.
            bool everyEpoch = entry.Epoch == 0 && entry.LastEpoch >= TerrainView.FirstEpoch && !entry.Name.StartsWith("b ", StringComparison.Ordinal);
            // Walls and wonders have their own kinds of entry; they are built by citizens like other buildings.
            if (entry.Kind is not (TechKind.Object or TechKind.Wall or TechKind.Wonder) || entry.ObjectId <= 0 || (entry.Epoch < TerrainView.FirstEpoch && !everyEpoch) || !seen.Add(entry.ObjectId)
                || entry.Name.StartsWith("ZZZ", StringComparison.Ordinal) || entry.Name.StartsWith("XX", StringComparison.Ordinal))
            {
                continue;
            }

            bool makes = false;
            foreach (int maker in entry.BuiltByObjectIds)
            {
                makes |= maker == makerTypeId;
            }

            if (!makes)
            {
                seen.Remove(entry.ObjectId);
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? row) ? row : null;
            if (button is null || button.TextureName.StartsWith(PlaceholderPicture, StringComparison.OrdinalIgnoreCase)
                || !shown.Add((entry.ButtonIndex, entry.Epoch)))
            {
                // Entries the game never shows have no button, or the table's stand-in picture
                // (the four farm plots), or share one button with an entry already listed.
                continue;
            }

            string name = _gameMenu?.TextOfString(entry.NameStringId) ?? string.Empty;
            found.Add(new Production(
                entry.ObjectId,
                name.Length > 0 ? name : PlainName(entry.Name),
                button?.TextureName,
                button?.Slot ?? 0,
                new TrainCost(entry.Wood, entry.Stone, entry.Food, entry.Gold, entry.BuildTimeMilliseconds),
                entry.Epoch,
                entry.LastEpoch >= entry.Epoch ? entry.LastEpoch : int.MaxValue)
            {
                Help = HelpOf(entry),
                IsWall = entry.Kind == TechKind.Wall,
                RequiredTypeId = RequiredBuildingOf(entry),
                Key = entry.HotkeyKey,
                TechId = entry.Id,
            });
        }

        return found;
    }

    /// <summary>
    /// The building an entry waits for: its prerequisite key (+148) when that names an object
    /// entry, as a Tank Factory's names its nation's Barracks. 0 when it waits for none, or for
    /// an upgrade or a nation power (those are handled as unlocks).
    /// </summary>
    private int RequiredBuildingOf(TechEntry entry)
    {
        if (entry.PrerequisiteKey <= 0)
        {
            return 0;
        }

        _techByKey ??= TechEntries().GroupBy(item => item.Key).ToDictionary(group => group.Key, group => group.ToList());
        if (!_techByKey.TryGetValue(entry.PrerequisiteKey, out List<TechEntry>? needed))
        {
            return 0;
        }

        foreach (TechEntry item in needed)
        {
            if (item.Kind == TechKind.Object && item.ObjectId > 0 && item.ObjectId != entry.ObjectId
                && item.Name.StartsWith("b ", StringComparison.Ordinal))
            {
                return item.ObjectId;
            }
        }

        return 0;
    }

    /// <summary>
    /// The advances to the next epoch that a building type can research. Out of the last
    /// medieval epoch there is one per modern nation: the player picks who they become.
    /// </summary>
    private IReadOnlyList<Research> FindResearches(int makerTypeId)
    {
        var found = new List<Research>();
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind != TechKind.Epoch || entry.Epoch < TerrainView.FirstEpoch || !entry.BuiltByObjectIds.Contains(makerTypeId))
            {
                continue;
            }

            var makers = new List<int>(entry.BuiltByObjectIds);
            var choices = new List<Research>();
            GameButton? shared = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? sharedRow) ? sharedRow : null;
            string sharedName = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } sharedText ? sharedText : $"Advance to {EpochName(entry.Epoch + 1)}";
            foreach (Nation nation in Nation.Modern)
            {
                foreach (TechEntry choice in TechEntries())
                {
                    if (choice.Kind != TechKind.Epoch || choice.Epoch != entry.Epoch || !choice.Name.EndsWith($"Up - {nation.AdvanceName}", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    (int citizen, int townCenter) = NationTypes(nation);
                    if (citizen < 0)
                    {
                        break;
                    }

                    GameButton? picture = choice.ButtonIndex > 0 && GameButtons().TryGetValue(choice.ButtonIndex, out GameButton? found1) ? found1 : null;
                    choices.Add(new Research(
                        choice.Id,
                        _gameMenu?.TextOfString(choice.NameStringId) is { Length: > 0 } title ? title : $"Advance to {EpochName(entry.Epoch + 1)} as {nation.Name}",
                        picture is null || picture.TextureName.StartsWith(PlaceholderPicture, StringComparison.Ordinal) ? null : picture.TextureName,
                        picture?.Slot ?? 0,
                        new TrainCost(choice.Wood, choice.Stone, choice.Food, choice.Gold, choice.BuildTimeMilliseconds),
                        entry.Epoch,
                        makers)
                    {
                        Becomes = nation,
                        Help = HelpOf(choice),
                        ChoiceIcon = shared is null || shared.TextureName.StartsWith(PlaceholderPicture, StringComparison.Ordinal) ? null : shared.TextureName,
                        ChoiceName = sharedName,
                        Conversions = FindConversions(nation),
                        NewTownCenter = townCenter,
                    });
                    break;
                }
            }

            if (choices.Count > 0)
            {
                found.AddRange(choices);
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? row) ? row : null;
            button = NationAdvanceButton(entry, makerTypeId) ?? button;
            string next = EpochName(entry.Epoch + 1);
            found.Add(new Research(
                entry.Id,
                _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : next.Length > 0 ? $"Advance to {next}" : "Advance to the next epoch",
                button is null || button.TextureName.StartsWith(PlaceholderPicture, StringComparison.Ordinal) ? null : button.TextureName,
                button?.Slot ?? 0,
                new TrainCost(entry.Wood, entry.Stone, entry.Food, entry.Gold, entry.BuildTimeMilliseconds),
                entry.Epoch,
                makers)
            {
                Help = HelpOf(entry),
            });
        }

        found.AddRange(FindTechnologies(makerTypeId));
        return found;
    }

    /// <summary>
    /// The nation's own picture for an age advance button, as the original shows it: each
    /// nation's "Specific Effects" event in <c>db/dbevents.dat</c> ("Q China Specific Effects"
    /// and so on) runs <c>db/dbeffects.dat</c> rows of kind 1 that swap the button of an advance
    /// (by its tech key) for another <c>db/dbbuttons.dat</c> row. They give the four medieval
    /// nations their own gunpowder picture on the advance out of the Middle Ages (key 6212,
    /// "Q Civ China UP - Ren", rows 2383 to 2386) and their own crown on the next one (key 7144,
    /// "Q Civ China UP - Imp.", rows 2387 to 2390), and the five modern nations their "WW II"
    /// picture on the advance out of World War I (key 9236, "Q Civ UK Up - WW2", rows 2378 to
    /// 2382). The advance into World War I keeps its shared "WW I" picture. The tech entries
    /// themselves name the plain epoch pictures, which the original never shows. Null when the
    /// advance has no picture of its own for the maker's nation.
    /// </summary>
    private GameButton? NationAdvanceButton(TechEntry entry, int makerTypeId)
    {
        // The tech table files each advance under the epoch it is bought in.
        const int MiddleAgesEpoch = 5;
        const int GunpowderEpoch = 6;
        const int WorldWarOneEpoch = 8;
        string? wanted = null;
        foreach (Nation nation in Nation.Medieval)
        {
            if (!nation.IsHerd && NationTypes(nation).TownCenter == makerTypeId)
            {
                wanted = entry.Epoch switch
                {
                    MiddleAgesEpoch => $"Q Civ {nation.Name} UP - Ren",
                    GunpowderEpoch => $"Q Civ {nation.Name} UP - Imp.",
                    _ => null,
                };
                break;
            }
        }

        if (wanted is null && entry.Epoch == WorldWarOneEpoch)
        {
            foreach (Nation nation in Nation.Modern)
            {
                if (NationTypes(nation).TownCenter == makerTypeId)
                {
                    string civ = nation.AdvanceName switch
                    {
                        "France" => "French",
                        "Germany" => "German",
                        "Russia" => "Russian",
                        _ => nation.AdvanceName,
                    };
                    wanted = $"Q Civ {civ} Up - WW2";
                    break;
                }
            }
        }

        if (wanted is null)
        {
            return null;
        }

        foreach (GameButton candidate in GameButtons().Values)
        {
            if (candidate.Name == wanted && !candidate.TextureName.StartsWith(PlaceholderPicture, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex GatherTechName = new(
        @"^Tech-(?<what>Wood|Gold|Stone|Iron|Farm|Fishing|Food Camp|Hunting&Forage)( Gather Rate)? \+(?<percent>\d+)%",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex InnovationName = new(
        @"^IMP-(\+50% (?<what>Attack|Hit Points|Range|Speed|Flight Time|Area Effect)|50% (?<what>Cost Reduction))",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex ProjectName = new(
        @"^1Shot-(?<what>[A-Za-z ]+?)\s*(-|$)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The technologies of the University and the Town Centre that make a class of units better,
    /// by the start of their internal names. What each does is the game's own help text, and whom
    /// it is for is the unit group the game's table names for it (the number after each amount is
    /// a row of <c>db/dbunitset.dat</c>). THE AMOUNTS ARE MY ESTIMATES: no table and no text of
    /// the game holds them (they are in the game's program). Prices and training times give the
    /// percent that is left.
    /// </summary>
    private static readonly (string Prefix, ResearchBoost[] Gives)[] BoostTechnologies =
    {
        // Russian "Steamroller": "All Russian Conscripts are trained almost instantly." Group "Q Conscription Tech".
        ("Tech-Conscription", new[] { new ResearchBoost(BoostKind.TrainTime, 10, 361) }),

        // USO: "All units regenerate their Power faster."
        ("Tech-Power Generation", new[] { new ResearchBoost(BoostKind.PowerRecharge, 50) }),

        // Antiseptics: "Increases the rate at which your units self-heal."
        ("Tech-Improved Medical Training", new[] { new ResearchBoost(BoostKind.SelfHeal, 100) }),

        // Lorraine Iron: "Decreases the cost of your land vehicles and aircraft." Group "Q Assembly Line Tech".
        ("Tech-Assembly Line", new[] { new ResearchBoost(BoostKind.Price, 80, 362) }),

        // TNT: "Increases the Blast Radius of all area-effect weapons (except V-1 and V-2)."
        ("Tech-Destructive Forces", new[] { new ResearchBoost(BoostKind.BlastRadius, 25) }),

        // Motorized Transportation: "Increases movement Speed of all land units." Group "Q All Land Units (All Civs)".
        ("Tech-Rapid Deployment", new[] { new ResearchBoost(BoostKind.Speed, 15, 293) }),

        // RAF: "Increases the firepower of all aircraft." Group "Q All Flying Units".
        ("Tech-Aviation Design", new[] { new ResearchBoost(BoostKind.Attack, 20, 7) }),

        // Secret Police: "Increases line of sight of all your units and Buildings."
        ("Tech-Reconnaissance", new[] { new ResearchBoost(BoostKind.Sight, 25) }),

        // Physical Education: "Increases the Hit Points, Speed, and Attack strength of all citizens." Group "Q Citizens (All Civs)".
        ("Tech-Civilian Training", new[]
        {
            new ResearchBoost(BoostKind.HitPoints, 20, 204), new ResearchBoost(BoostKind.Speed, 20, 204), new ResearchBoost(BoostKind.Attack, 20, 204),
        }),

        // Antibiotics: "Increases the Hit Points of all human units." Group "Q Advanced Training Tech".
        ("Tech-Advanced Training", new[] { new ResearchBoost(BoostKind.HitPoints, 20, 330) }),

        // Hydrometallurgy and Gold Standard: "Improves the gold mining rate of your Mining Camps." Group "Q Mining Camps".
        ("Tech-Mining Camp", new[] { new ResearchBoost(BoostKind.CampGold, 25, 384) }),

        // Call of Duty: "Decreases the cost of using Militia to turn Peasants into Infantry."
        ("Tech-Reduce Militia Cost (FRA)", new[] { new ResearchBoost(BoostKind.MilitiaPrice, 67) }),

        // Enlistment: "Sharply decreases the cost of using Militia to turn Citizens into Infantry."
        ("Tech-Reduce Militia Cost (FRE)", new[] { new ResearchBoost(BoostKind.MilitiaPrice, 34) }),
    };

    /// <summary>How much stronger Architecture (Guild Craftsmen) makes buildings, in percent. My guess; the manual gives no number.</summary>
    private const int ArchitecturePercent = 25;

    /// <summary>
    /// The game's internal names of the University's classified projects (the shown names, such
    /// as "Mother of Lightning", come from the language file) and what each does. "The Force" is
    /// Korea's Buddhism: enemies' resistance to the monks' conversion drops to nothing for a while.
    /// </summary>
    private static readonly Dictionary<string, ProjectKind> ProjectKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Pay Raise"] = ProjectKind.HealAll,
        ["Diplomatic Ties"] = ProjectKind.Mercenaries,
        ["Draft"] = ProjectKind.FinishQueues,
        ["Inflation"] = ProjectKind.Embargo,
        ["Nightfall"] = ProjectKind.NightOperations,
        ["Mercantilism"] = ProjectKind.BlackMarket,
        ["Mine Collapse"] = ProjectKind.CollapseMine,
        ["Propaganda"] = ProjectKind.Rebellion,
        ["Blight"] = ProjectKind.SlashAndBurn,
        ["Lightning Bolt"] = ProjectKind.Lightning,
        ["Battle Cry"] = ProjectKind.KiHap,
        ["Battlecry"] = ProjectKind.KiHap,
        ["Free Mine"] = ProjectKind.Prospecting,
        ["Arson"] = ProjectKind.Arson,
        ["Steal Technology"] = ProjectKind.Plunder,
        ["Deep Mining"] = ProjectKind.SpecializedTools,
        ["Rage of Fury"] = ProjectKind.Rage,
        ["Thunderstorm"] = ProjectKind.Typhoon,
        ["Hurricane"] = ProjectKind.ChannelStorm,
        ["Battlefield Confusion"] = ProjectKind.Fireworks,
        ["Panic"] = ProjectKind.WarDrums,
        ["Infiltration"] = ProjectKind.Infiltration,
        ["Unit Espionage"] = ProjectKind.UnitEspionage,
        ["Building Espionage"] = ProjectKind.BuildingEspionage,
        ["Resupply"] = ProjectKind.Resupply,
        ["Fanatacism"] = ProjectKind.Heroism,
        ["Ecology"] = ProjectKind.NewForest,
        ["The Force"] = ProjectKind.Buddhism,
    };

    /// <summary>
    /// Projects whose effect lasts as long as their ability table row says (+140). Collapse Mine
    /// (a powder keg there), War Drums and Slash and Burn are left out: what their rows hold
    /// does not match what the simulation does for them yet.
    /// </summary>
    private static readonly HashSet<ProjectKind> TableTimedProjects = new()
    {
        ProjectKind.Embargo, ProjectKind.NightOperations, ProjectKind.KiHap, ProjectKind.Fireworks, ProjectKind.Rage,
        ProjectKind.Typhoon, ProjectKind.ChannelStorm, ProjectKind.UnitEspionage, ProjectKind.BuildingEspionage,
        ProjectKind.Heroism, ProjectKind.Buddhism,
    };

    /// <summary>Of those, the ones aimed at a place that reach as far as the row says (+172); the rows of the others hold 0.</summary>
    private static readonly HashSet<ProjectKind> TableReachedProjects = new() { ProjectKind.KiHap, ProjectKind.Fireworks, ProjectKind.Typhoon, ProjectKind.ChannelStorm };

    /// <summary>
    /// The economy technologies ("Tech-Gold Gather Rate +20% - Mid - ENG") and armoury
    /// innovations ("IMP-+50% Attack - Mid - CHI") a building type offers. Their effect is read
    /// from the entry's name; entries whose effect is not modelled yet are left out.
    /// </summary>
    private List<Research> FindTechnologies(int makerTypeId)
    {
        var found = new List<Research>();
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Epoch < TerrainView.FirstEpoch || !entry.BuiltByObjectIds.Contains(makerTypeId)
                || entry.Name.Contains("Disabled", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ResearchEffect? effect = null;
            System.Text.RegularExpressions.Match gather = GatherTechName.Match(entry.Name);
            System.Text.RegularExpressions.Match innovation = InnovationName.Match(entry.Name);
            if (entry.Kind == TechKind.Other && gather.Success)
            {
                int percent = int.Parse(gather.Groups["percent"].Value, System.Globalization.CultureInfo.InvariantCulture);
                effect = gather.Groups["what"].Value switch
                {
                    "Food Camp" => new ResearchEffect(ResearchEffectKind.IncomeRate, 0, percent),
                    "Wood" => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Wood, percent),
                    "Gold" => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Gold, percent),
                    "Stone" => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Stone, percent),
                    "Iron" => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Iron, percent),
                    "Farm" => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Farm, percent),
                    "Fishing" => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Fish, percent),
                    _ => new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Forage, percent),
                };
            }
            else if (entry.Kind == TechKind.Project && innovation.Success)
            {
                InnovationKind kind = innovation.Groups["what"].Value switch
                {
                    "Attack" => InnovationKind.Attack,
                    "Hit Points" => InnovationKind.HitPoints,
                    "Range" => InnovationKind.Range,
                    "Speed" => InnovationKind.Speed,
                    "Flight Time" => InnovationKind.FlightTime,
                    "Area Effect" => InnovationKind.BlastRadius,
                    _ => InnovationKind.CostReduction,
                };
                effect = new ResearchEffect(ResearchEffectKind.Innovation, (int)kind, 50);
            }

            else if (entry.Kind == TechKind.Project && ProjectName.Match(entry.Name) is { Success: true } project
                && ProjectKinds.TryGetValue(project.Groups["what"].Value.Trim(), out ProjectKind projectKind))
            {
                // The third value is the uses one purchase gives. How long the effect lasts and
                // how far it reaches come from the project's row of the ability table, for the
                // effects whose meaning there is clear (storms, Ki Hap, Fireworks, the timed ones).
                effect = new ResearchEffect(ResearchEffectKind.Project, (int)projectKind, Math.Clamp(entry.UsesPerPurchase, 1, 9));
                if (entry.CalamityId > 0 && CalamityRows().TryGetValue(entry.CalamityId, out Calamity? ability) && TableTimedProjects.Contains(projectKind))
                {
                    effect = effect with
                    {
                        Ticks = Math.Max(0, (int)Math.Min(int.MaxValue / 2, (long)ability.DurationMilliseconds * SimWorld.TicksPerSecond / 1000)),
                        Radius = TableReachedProjects.Contains(projectKind) && ability.Radius > 0f ? Fix64.FromFloatData(ability.Radius) : Fix64.Zero,
                    };
                }
            }
            else if (entry.Name.StartsWith("IMP-Ballistics", StringComparison.Ordinal))
            {
                effect = new ResearchEffect(ResearchEffectKind.Ballistics, 0, 0);
            }
            else if (entry.Name.StartsWith("Tech-Architecture", StringComparison.Ordinal))
            {
                effect = new ResearchEffect(ResearchEffectKind.BuildingStrength, 0, ArchitecturePercent);
            }
            else if (entry.Name.StartsWith("Tech-Happiness (Pop Cap)", StringComparison.Ordinal))
            {
                // Communal Living: the help text gives the number.
                effect = new ResearchEffect(ResearchEffectKind.PopulationRoom, 0, 50);
            }
            else if (entry.Name.StartsWith("Tech-War Footing", StringComparison.Ordinal))
            {
                // "All Buildings cost half as much to construct (except Towers and Walls)."
                effect = new ResearchEffect(ResearchEffectKind.BuildingPrice, 0, 50);
            }
            else if (entry.Name.StartsWith("Tech-Free Enterprise", StringComparison.Ordinal))
            {
                effect = new ResearchEffect(ResearchEffectKind.HalfPriceResearch, 0, 0);
            }

            IReadOnlyList<ResearchBoost>? boosts = null;
            if (effect is null && entry.Kind == TechKind.Other)
            {
                foreach ((string prefix, ResearchBoost[] gives) in BoostTechnologies)
                {
                    if (entry.Name.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        boosts = gives;
                        effect = new ResearchEffect(ResearchEffectKind.Boosts, 0, 0);
                        break;
                    }
                }
            }

            Dictionary<int, int>? conversions = null;
            List<int>? unlocks = null;
            if (effect is null && entry.Kind == TechKind.Upgrade && entry.Name.StartsWith("UP-", StringComparison.Ordinal))
            {
                (conversions, unlocks) = UpgradeParts(entry);
                if (conversions.Count > 0)
                {
                    effect = new ResearchEffect(ResearchEffectKind.Upgrade, 0, 0);
                }
            }

            if (effect is null)
            {
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? row) ? row : null;
            string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : TechDisplayName(entry.Name);
            found.Add(new Research(
                entry.Id,
                name,
                button is null || button.TextureName.StartsWith(PlaceholderPicture, StringComparison.Ordinal) ? null : button.TextureName,
                button?.Slot ?? 0,
                new TrainCost(entry.Wood, entry.Stone, entry.Food, entry.Gold, entry.BuildTimeMilliseconds),
                entry.Epoch,
                new List<int>(entry.BuiltByObjectIds))
            {
                Effect = effect,
                Help = HelpOf(entry),
                Conversions = conversions,
                Unlocks = unlocks,
                Boosts = boosts,
            });
        }

        return found;
    }

    /// <summary>
    /// What an upgrade entry does: its own old and new object types (+284, +308), those of the
    /// upgrades it sets off (towers and gates with a wall upgrade, found in its list of keys), and
    /// the object entries in that list, which can be made only once the upgrade is done.
    /// </summary>
    private (Dictionary<int, int> Conversions, List<int> Unlocks) UpgradeParts(TechEntry entry)
    {
        _techByKey ??= TechEntries().GroupBy(item => item.Key).ToDictionary(group => group.Key, group => group.ToList());
        var conversions = new Dictionary<int, int>();
        var unlocks = new List<int>();
        // Up to six old types turn into the new one ("Fleet Upgrade 3" takes two kinds of ship).
        if (entry.UpgradeTo > 0)
        {
            foreach (int source in entry.UpgradeSources)
            {
                conversions[source] = entry.UpgradeTo;
            }
        }

        foreach (int key in entry.ExtraValues)
        {
            if (!_techByKey.TryGetValue(key, out List<TechEntry>? linked))
            {
                continue;
            }

            foreach (TechEntry part in linked)
            {
                if (part.Kind == TechKind.Upgrade && part.UpgradeFrom > 0 && part.UpgradeTo > 0)
                {
                    foreach (int source in part.UpgradeSources)
                    {
                        conversions[source] = part.UpgradeTo;
                    }
                }
                else if (part.Kind is TechKind.Object or TechKind.Wall && part.ObjectId > 0)
                {
                    unlocks.Add(part.ObjectId);
                }
            }
        }

        return (conversions, unlocks);
    }

    private Dictionary<int, List<TechEntry>>? _techByKey;

    /// <summary>"Tech-Gold Gather Rate +20% - Mid - ENG" becomes "Gold Gather Rate +20%".</summary>
    private static string TechDisplayName(string name)
    {
        int dash = name.IndexOf('-', StringComparison.Ordinal);
        string rest = dash >= 0 ? name[(dash + 1)..] : name;
        int tail = rest.IndexOf(" - ", StringComparison.Ordinal);
        return (tail > 0 ? rest[..tail] : rest).Trim();
    }

    /// <summary>
    /// What a nation's citizen and the things it builds are for: "citizen", "town center",
    /// "barracks", "tower" and so on, taken from the names in the technology table without
    /// the nation and the epoch.
    /// </summary>
    private List<(string Role, int TypeId)> NationRoles(Nation nation)
    {
        var roles = new List<(string Role, int TypeId)>();
        int citizen = -1;
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind == TechKind.Object && entry.Name == nation.CitizenEntry && entry.ObjectId > 0)
            {
                citizen = entry.ObjectId;
                break;
            }
        }

        if (citizen < 0)
        {
            return roles;
        }

        roles.Add(("citizen", citizen));
        foreach (TechEntry entry in TechEntries())
        {
            if ((entry.Kind != TechKind.Object && entry.Kind != TechKind.Wall) || entry.ObjectId <= 0 || entry.Epoch < TerrainView.FirstEpoch
                || !entry.Name.Contains('(') || entry.Name.StartsWith("ZZZ", StringComparison.Ordinal) || entry.Name.StartsWith("XX", StringComparison.Ordinal)
                || !entry.BuiltByObjectIds.Contains(citizen))
            {
                continue;
            }

            string role = entry.Name[..entry.Name.IndexOf('(')];
            int dash = role.IndexOf(" - ", StringComparison.Ordinal);
            role = (dash >= 0 ? role[..dash] : role).Trim();
            while (role.StartsWith("Q ", StringComparison.Ordinal) || role.StartsWith("b ", StringComparison.Ordinal))
            {
                role = role[2..].TrimStart();
            }

            roles.Add((role.ToLowerInvariant(), entry.ObjectId));
        }

        return roles;
    }

    /// <summary>
    /// What the citizens and buildings of the medieval nations become when their player turns
    /// into a modern nation: the new nation's thing of the same purpose. That buildings change
    /// with the nation is how I remember the original; units other than citizens stay.
    /// </summary>
    private IReadOnlyDictionary<int, int> FindConversions(Nation to)
    {
        var target = new Dictionary<string, int>();
        foreach ((string role, int typeId) in NationRoles(to))
        {
            target.TryAdd(role, typeId);
        }

        var conversions = new Dictionary<int, int>();
        foreach (Nation from in Nation.Medieval)
        {
            foreach ((string role, int typeId) in NationRoles(from))
            {
                if (target.TryGetValue(role, out int becomes) && becomes != typeId && ResolveScenery(becomes) is not null)
                {
                    conversions.TryAdd(typeId, becomes);
                }
            }
        }

        // The table's own list for the new nation ("UP-UK Civ ..." upgrades): soldiers with guns,
        // ships, siege weapons and healers of the old nations and what each becomes.
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind != TechKind.Upgrade || entry.UpgradeTo <= 0 || !IsNationUpgrade(entry, to) || ResolveScenery(entry.UpgradeTo) is null)
            {
                continue;
            }

            foreach (int source in entry.UpgradeSources)
            {
                if (source != entry.UpgradeTo)
                {
                    conversions.TryAdd(source, entry.UpgradeTo);
                }
            }
        }

        return conversions;
    }

    /// <summary>
    /// True for an upgrade that comes free with becoming a modern nation: the table files them
    /// in the first World War epoch with no price and no building to research them, named
    /// after the nation ("UP-UK Civ Barracks Upgrade", "UP-Tommy Upgrade (UK)",
    /// "UP-Bouvet Upgrade (FRE)-Part of Fleet UP").
    /// </summary>
    private static bool IsNationUpgrade(TechEntry entry, Nation nation)
    {
        string name = entry.Name;
        if (entry.BuiltByObjectIds.Count > 0 || entry.Wood + entry.Stone + entry.Food + entry.Gold > 0
            || name.Contains("disable", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CivPow", StringComparison.Ordinal))
        {
            return false;
        }

        string[] codes = nation.AdvanceName switch
        {
            "UK" => new[] { "UK" },
            "USA" => new[] { "USA", "US" },
            "France" => new[] { "FRE" },
            "Germany" => new[] { "GER" },
            "Russia" => new[] { "RUS" },
            _ => Array.Empty<string>(),
        };
        foreach (string code in codes)
        {
            if (name.StartsWith($"UP-{code} Civ ", StringComparison.OrdinalIgnoreCase)
                || (entry.Epoch == NationUpgradeEpoch && name.Contains($"({code})", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The technology table's number for the first World War epoch, where the free upgrades of a new nation are filed.</summary>
    private const int NationUpgradeEpoch = 8;

    /// <summary>
    /// The name of an epoch from the game's files: the technology table has one entry per epoch
    /// ("Epoch Middle") that carries the number of its name in the language files.
    /// </summary>
    private string EpochName(int epoch)
    {
        // The five ages of the game have their names in a row in the language files.
        if (epoch >= TerrainView.FirstEpoch && epoch < TerrainView.FirstEpoch + 5
            && _gameMenu?.TextOfString(30150 + epoch - TerrainView.FirstEpoch) is { Length: > 0 } age)
        {
            return age;
        }

        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind == TechKind.Epoch && entry.Epoch == epoch && entry.BuiltByObjectIds.Count == 2
                && entry.Name.StartsWith("Epoch ", StringComparison.Ordinal))
            {
                string name = _gameMenu?.TextOfString(entry.NameStringId) ?? string.Empty;
                return name.Length > 0 ? name : entry.Name["Epoch ".Length..];
            }
        }

        return string.Empty;
    }

    /// <summary>A table name without its sorting letters and nation: "Q b  Barracks (English)" becomes "Barracks".</summary>
    private static string PlainName(string name)
    {
        string text = name.Trim();
        while (text.Length > 2 && (text.StartsWith("Q ", StringComparison.Ordinal) || text.StartsWith("b ", StringComparison.Ordinal)))
        {
            text = text[2..].TrimStart();
        }

        int bracket = text.IndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 ? text[..bracket] : text;
    }

    /// <summary>The picture and the place on the bar of the button that makes an object type.</summary>
    /// <summary>The button of a technology entry found by its name, such as "ACTION - Replant Farms".</summary>
    /// <summary>The help text of a technology entry's button, from the language file; empty when none.</summary>
    private string HelpOf(TechEntry entry) =>
        entry.HelpStringId > 0 && _gameMenu?.TextOfString(entry.HelpStringId) is { Length: > 0 } text ? text : string.Empty;

    /// <summary>
    /// The key of a technology entry's button by the entry's number (a DirectInput code), for the
    /// nation of the player here as their keys have it; 0 for none.
    /// </summary>
    private int FindTechKey(int techId)
    {
        _techById ??= TechEntries().GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.First());
        return _techById.TryGetValue(techId, out TechEntry? entry) ? KeyOf(entry) : 0;
    }

    /// <summary>The key of a technology entry's button found by the entry's name, as <see cref="FindActionButton"/> finds its picture; 0 for none.</summary>
    private int FindActionKey(string name)
    {
        bool loose = name.StartsWith('~');
        string wanted = loose ? name[1..] : name;
        foreach (TechEntry entry in TechEntries())
        {
            if ((loose ? entry.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) : entry.Name == wanted) && entry.HotkeyKey > 0
                && KeyOf(entry) is > 0 and var key)
            {
                return key;
            }
        }

        return 0;
    }

    /// <summary>
    /// The key of an entry's button for the player here: the key their profile gives the command
    /// the entry stands for in their nation (none when their nation has no such command, as the
    /// original's 0x7778fd finds none), or the table's own key without the tables for a profile.
    /// </summary>
    private int KeyOf(TechEntry entry)
    {
        if (Hotkeys() is not { } keys)
        {
            return entry.HotkeyKey;
        }

        return keys.TryGetKey(_terrainView.HumanCivilization, entry, out HotkeyBinding key) ? key.Key : 0;
    }

    /// <summary>The DirectInput code of F2, which switches the graphics here and so is not anyone's key.</summary>
    private const int GraphicsKey = 60;

    private HotkeyProfile? _hotkeys;

    /// <summary>
    /// The player's keys: the tables' keys with the changes kept in the settings (the Customize
    /// Hotkeys screen); null without the technology table.
    /// </summary>
    private HotkeyProfile? Hotkeys()
    {
        if (_hotkeys is not null)
        {
            return _hotkeys;
        }

        IReadOnlyList<TechEntry> techs = TechEntries();
        if (techs.Count == 0)
        {
            return null;
        }

        _hotkeys = HotkeyProfile.Build(techs, GlobalHotkeys(), new[] { new HotkeyBinding(GraphicsKey) });
        foreach ((int nation, int group, string name, int value) in GameSettings.CustomKeys)
        {
            _hotkeys.Restore(nation, group, name, value);
        }

        return _hotkeys;
    }

    /// <summary>Opens the Customize Hotkeys screen on a menu; null when the tables are missing.</summary>
    private HotkeyMenu? OpenHotkeys(OriginalMenu menu, bool overGame)
    {
        if (Hotkeys() is not { } keys)
        {
            menu.SetNote("The game's key tables could not be read.");
            return null;
        }

        var screen = new HotkeyMenu(keys, menu, id => menu.TextOfString(id), id => _sounds.PlayTableSound(id));
        if (overGame && HotkeyMenu.HasTab(_terrainView.HumanCivilization))
        {
            // In a match the screen opens on the player's own nation.
            screen.ShowNation(_terrainView.HumanCivilization);
        }

        bool shown = overGame ? menu.ShowFormOverGame(HotkeyMenu.FormName, screen) : menu.ShowForm(HotkeyMenu.FormName, screen);
        return shown ? screen : null;
    }

    /// <summary>
    /// A button of the Customize Hotkeys screen: Apply Changes keeps the keys, OK keeps them and
    /// closes, Cancel closes, a tab shows its nation. True when the screen closes.
    /// </summary>
    private bool OnHotkeysPressed(HotkeyMenu keys, UiControl control, OriginalMenu menu)
    {
        if (menu.Asking)
        {
            return false;
        }

        switch (control.Name)
        {
            case HotkeyMenu.OkButton:
                UseHotkeys(keys.Edited);
                return true;
            case HotkeyMenu.ApplyButton:
                UseHotkeys(keys.Edited);
                return false;
            case HotkeyMenu.CancelButton:
                return true;
            default:
                if (keys.Pressed(control))
                {
                    if (menu == _gameMenu)
                    {
                        menu.ShowFormOverGame(HotkeyMenu.FormName, keys);
                    }
                    else
                    {
                        menu.ShowForm(HotkeyMenu.FormName, keys);
                    }
                }

                return false;
        }
    }

    /// <summary>Puts edited keys in place for the menus and the match, and keeps them in the settings.</summary>
    private void UseHotkeys(HotkeyProfile edited)
    {
        _hotkeys = edited.Copy();
        _terrainView.Hotkeys = _hotkeys;
        GameSettings.CustomKeys = _hotkeys.Changes();
        GameSettings.Save();
        GD.Print($"Hot keys: {GameSettings.CustomKeys.Count} changed from the tables' keys.");
    }

    private IReadOnlyList<UiHotkey>? _globalHotkeys;

    /// <summary>The keys that work everywhere in a match, from <c>db/dbuihotkey.dat</c>; empty when the table cannot be read.</summary>
    private IReadOnlyList<UiHotkey> GlobalHotkeys()
    {
        if (_globalHotkeys is not null)
        {
            return _globalHotkeys;
        }

        _globalHotkeys = Array.Empty<UiHotkey>();
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbuihotkey.dat", out GameFile? file))
        {
            try
            {
                _globalHotkeys = HotkeyTable.Read(_fileSystem.ReadAllBytes(file));
            }
            catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
            {
                GD.PushWarning($"The hot key table could not be read: {exception.Message}");
            }
        }

        return _globalHotkeys;
    }

    private (string? Icon, int Slot) FindActionButton(string name)
    {
        // A name that starts with "~" is looked for anywhere in the entry names (the nation powers,
        // whose exact entry names are not known), case aside.
        bool loose = name.StartsWith('~');
        string wanted = loose ? name[1..] : name;
        foreach (TechEntry entry in TechEntries())
        {
            bool match = loose ? entry.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) : entry.Name == wanted;
            if (match && entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? button))
            {
                if (loose && _loggedLooseButtons.Add(name))
                {
                    GD.Print($"Power button \"{wanted}\": entry \"{entry.Name}\", picture {button.TextureName}");
                }

                return (button.TextureName, button.Slot);
            }
        }

        return (null, 0);
    }

    private readonly HashSet<string> _loggedLooseButtons = new();

    /// <summary>
    /// The unit a construction site of China's Siege Craft turns into ("b  CS - Fork Cart Build
    /// (CHI)" becomes "Gun Siege06 - Fork Cart (China)"): the table lists the site as the maker of
    /// its weapon. -1 when the object is no such site.
    /// </summary>
    private int FindSiteUnit(int siteObjectId)
    {
        TechEntry? site = null;
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.ObjectId == siteObjectId && entry.Name.Contains("CS -", StringComparison.OrdinalIgnoreCase))
            {
                site = entry;
                break;
            }
        }

        if (site is null)
        {
            return -1;
        }

        int found = -1;
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind == TechKind.Object && entry.ObjectId > 0 && entry.ObjectId != siteObjectId && entry.BuiltByObjectIds.Contains(siteObjectId))
            {
                found = entry.ObjectId;
                GD.Print($"Siege Craft site \"{site.Name.Trim()}\" ({siteObjectId}) becomes \"{entry.Name.Trim()}\" ({found})");
                break;
            }
        }

        return found;
    }

    private (string? Icon, int Slot) FindButton(int typeId)
    {
        foreach (TechEntry entry in TechEntries())
        {
            if (entry.Kind == TechKind.Object && entry.ObjectId == typeId && entry.ButtonIndex > 0
                && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? button))
            {
                return (button.TextureName, button.Slot);
            }
        }

        return (null, 0);
    }
}

/// <summary>What the in-game menu shows for the match being played.</summary>
public sealed class GameMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "In-game Options form";

    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        // Small buttons for message history and the scenario briefing; neither exists in a skirmish here.
        "IGO Prev. Messages Button", "IGO Game Briefing Button",
        // Settings OpenEDMW's matches do not have yet.
        "IGO Wonder Victory? text label", "IGO Wonder Victory? heading label",
        "IGO Difficulty Level text label", "IGO Difficulty Level heading label",
        "IGO Game Variant text label", "IGO Game Variant heading label",
    };

    private readonly bool _paused;
    private readonly SkirmishMapType? _mapType;
    private readonly int _tiles;
    private readonly string _unpause;

    /// <summary>
    /// Creates the host for a match on a map of a type and size; a null type hides the map
    /// summary. While the match is paused the Pause button reads <paramref name="unpause"/>.
    /// </summary>
    public GameMenu(bool paused, SkirmishMapType? mapType, int tiles, string unpause = "Unpause Game")
    {
        _paused = paused;
        _mapType = mapType;
        _tiles = tiles;
        _unpause = unpause;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public bool Shows(UiControl control) =>
        !Hidden.Contains(control.Name)
        && (_mapType is not null || !control.Name.StartsWith("IGO Map ", StringComparison.Ordinal));

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => control.Name switch
    {
        // "Unpause Game" (string 30666) while the match is paused.
        "IGO Pause-unpause Button" when _paused => _unpause,
        "IGO Map Type text label" when _mapType is { } type => MapTypePicker.TitleOf(type),
        "IGO Map Size text label" => $"{_tiles} x {_tiles}",
        _ => null,
    };

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return control.Name == "IGO Map Type Bitmap" && _mapType is { } type ? MapTypePicker.TextureOf(type) : null;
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
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public bool Scrolled(int steps) => false;

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total)
    {
        area = default;
        position = 0;
        visible = 0;
        total = 0;
        return false;
    }
}
