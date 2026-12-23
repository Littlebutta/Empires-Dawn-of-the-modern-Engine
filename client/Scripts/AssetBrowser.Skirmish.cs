using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Assets.Vfs;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The main menu and the skirmish setup screen, and the code that turns a generated
/// <see cref="SkirmishMap"/> into terrain and objects made from the installed game's own files.
/// </summary>
public partial class AssetBrowser
{
    private const int TreeFamily = 34;
    private const int CitizenFamily = 36;
    private const int MaxTreeModels = 6;

    private static readonly (string Label, int Tiles)[] MapSizes =
    {
        ("Small (80 x 80)", 80),
        ("Medium (120 x 120)", 120),
        ("Large (160 x 160)", 160),
    };

    private SkirmishLobby? _lobby;
    private SettingsMenu? _menuSettings;

    /// <summary>The Customize Hotkeys screen while it is open over the main menu's settings.</summary>
    private HotkeyMenu? _menuHotkeys;
    private MapTypePicker? _mapPicker;
    private Control _leftPanel = null!;
    private Control _menu = null!;
    private Control _menuButtons = null!;
    private Control _setupPanel = null!;
    private Label _menuNote = null!;
    private OptionButton _sizeBox = null!;
    private OptionButton _opponentBox = null!;
    private OptionButton _typeBox = null!;
    private SpinBox _seedBox = null!;
    private Button _menuButton = null!;
    private OriginalMenu? _originalMenu;
    private AudioStreamPlayer? _themePlayer;
    private bool _musicQuiet;

    /// <summary>
    /// Puts the original game's own main menu over the plain one when the installed game has the
    /// menu tables; the plain menu stays underneath for the skirmish setup and as a fallback.
    /// </summary>
    private void BuildOriginalMenu(OpenEDMW.Assets.Install.GameInstall install, GameFileSystem fileSystem)
    {
        if (_originalMenu is not null)
        {
            _menu.RemoveChild(_originalMenu);
            _originalMenu.QueueFree();
            _originalMenu = null;
        }

        _themePlayer?.Stop();
        if (_themePlayer is not null)
        {
            _themePlayer.Stream = null;
        }

        _musicQuiet = (GetArgument("--screenshot=") is not null || GetArgument("--select=") is not null || GetArgument("--skirmish=") is not null)
            && !Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--music");
        OriginalMenu? menu = OriginalMenu.Create(fileSystem, install, LoadTextureByName);
        if (menu is null || !menu.ShowForm("Main Menu Screen"))
        {
            menu?.Free();
            return;
        }

        _originalMenu = menu;
        _menu.AddChild(menu);
        menu.ControlPressed += OnOriginalMenuPressed;
        menu.HostedChange += () =>
        {
            if (_replays is not null)
            {
                ShowReplays();
            }
            else if (_menuSaves is { } saves)
            {
                _originalMenu?.ShowForm(saves.FormName, saves);
            }
            else if (_postGame is { } summary && _originalMenu?.Form?.Name == PostGameStatistics.FormName)
            {
                // A player's box ticked or cleared, or the rows scrolled.
                _originalMenu?.ShowForm(PostGameStatistics.FormName, summary);
            }
            else if (_menuSettings is not null || _menuHotkeys is not null)
            {
                // Sliders, boxes and the key lists keep their own state; only the numbers beside
                // the sliders follow them.
                _originalMenu?.RefreshHostedTexts();
            }
            else
            {
                ShowLobby();
            }
        };
        BuildGameMenu(install, fileSystem);
        GD.Print($"Original menu: {menu.StringCount} strings, form '{menu.Form?.Name}'.");
    }

    /// <summary>
    /// The original plays its theme song on the title screen and the menus and the adaptive
    /// pieces during a match. The theme is read from the installed game each time it is needed.
    /// </summary>
    private void UpdateMenuMusic()
    {
        bool inMenu = _menu.Visible && _originalMenu is not null;
        _music.MatchMusic = !inMenu;
        if (inMenu == (_themePlayer?.Playing ?? false) || _musicQuiet)
        {
            return;
        }

        if (!inMenu)
        {
            _themePlayer?.Stop();
            return;
        }

        if (_themePlayer is null)
        {
            _themePlayer = new AudioStreamPlayer { Bus = GameSettings.MusicBus };
            AddChild(_themePlayer);
        }

        if (_themePlayer.Stream is null)
        {
            // dbuiforms names it "Empires Theme.mp3"; the archive stores it without the space.
            string music = (_originalMenu?.Form?.Music ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
            if (music.Length == 0 || music == "none")
            {
                music = "empirestheme.mp3";
            }

            foreach (string folder in new[] { "sounds/high/", "sounds/low/", "sounds/" })
            {
                if (_fileSystem is not null && _fileSystem.TryGetFile(folder + music, out GameFile? file))
                {
                    _themePlayer.Stream = new AudioStreamMP3 { Data = _fileSystem.ReadAllBytes(file), Loop = true };
                    break;
                }
            }

            if (_themePlayer.Stream is null)
            {
                _musicQuiet = true;
                return;
            }
        }

        _themePlayer.Play();
    }

    /// <summary>What the game's technology table says an object type costs to train, or null.</summary>
    private TrainCost? FindTrainCost(int typeId)
    {
        if (_fileSystem is null || !_fileSystem.TryGetFile("db/dbtechtree.dat", out GameFile? file))
        {
            return null;
        }

        try
        {
            foreach (TechEntry entry in TechTreeTable.Read(_fileSystem.ReadAllBytes(file)))
            {
                if (entry.Kind == TechKind.Object && entry.ObjectId == typeId)
                {
                    return new TrainCost(entry.Wood, entry.Stone, entry.Food, entry.Gold, entry.BuildTimeMilliseconds);
                }
            }
        }
        catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
        {
            GD.PushWarning($"The technology table could not be read: {exception.Message}");
        }

        return null;
    }

    /// <summary>Shows the game's own random map screen; the plain setup panel is the fallback.</summary>
    private void ShowLobby()
    {
        if (_originalMenu is null)
        {
            ShowSetup(true);
            return;
        }

        _lobby ??= new SkirmishLobby { Strings = id => _originalMenu?.TextOfString(id) };
        _originalMenu.RestingNote = _netLobby?.HelpText ?? string.Empty;
        _netLobby?.NoteTyping();
        if (!_originalMenu.ShowForm(SkirmishLobby.FormName, _netLobby is not null ? _netLobby : _lobby))
        {
            ShowSetup(true);
            return;
        }

        // The window with all map types opens over the lobby, as in the game.
        if (_mapPicker is not null)
        {
            if (_originalMenu.ShowFormOver(MapTypePicker.FormName, _mapPicker))
            {
                _originalMenu.SetNote(_mapPicker.Note);
            }
            else
            {
                _mapPicker = null;
            }
        }
        else
        {
            // A question the host has not answered yet stays over the lobby built again.
            AskBootAgain();
        }
    }

    private void OnOriginalMenuPressed(OpenEDMW.Assets.Ui.UiControl control)
    {
        _sounds.PlayTableSound(control.SoundId);
        if (_originalMenu is null)
        {
            return;
        }

        if (OnReplayScreenPressed(control))
        {
            return;
        }

        if (OnMultiplayerScreenPressed(control))
        {
            return;
        }

        if (OnNetSavePickerPressed(control))
        {
            return;
        }

        if (OnMenuLoadScreenPressed(control))
        {
            return;
        }

        if (OnPostGamePressed(control))
        {
            return;
        }

        if (_menuHotkeys is { } keys)
        {
            if (OnHotkeysPressed(keys, control, _originalMenu))
            {
                _menuHotkeys = null;
                if (_menuSettings is not null)
                {
                    _originalMenu.ShowForm(SettingsMenu.FormName, _menuSettings);
                }
                else
                {
                    _originalMenu.ShowForm("Main Menu Screen");
                }
            }

            return;
        }

        if (_menuSettings is { } settings)
        {
            switch (control.Name)
            {
                case SettingsMenu.HotkeysButton:
                    _menuHotkeys = OpenHotkeys(_originalMenu, overGame: false);
                    return;
                case SettingsMenu.OkButton:
                    settings.Accept();
                    _menuSettings = null;
                    _originalMenu.ShowForm("Main Menu Screen");
                    return;
                case SettingsMenu.CancelButton:
                    settings.Cancel();
                    _menuSettings = null;
                    _originalMenu.ShowForm("Main Menu Screen");
                    return;
                default:
                    if (settings.Pressed(control))
                    {
                        _originalMenu.ShowForm(SettingsMenu.FormName, settings);
                    }

                    return;
            }
        }

        switch (control.Name)
        {
            case "Game Settings Button":
                _menuSettings = new SettingsMenu(_originalMenu.TextOfString, number => _sounds.PlayTableSound(number));
                if (!_originalMenu.ShowForm(SettingsMenu.FormName, _menuSettings))
                {
                    _menuSettings = null;
                }

                break;
            case "SP Load Recorded Game Button":
                ShowReplays();
                break;
            case "SP Load Saved Game Button":
                ShowLoadScreenInMenu();
                break;
            case "Single Player Button":
                _originalMenu.ShowForm("Single Player Menu");
                break;
            case "SP Main Menu (back) Button":
                _originalMenu.ShowForm("Main Menu Screen");
                break;
            case "SP Play Random Map Button":
                LeaveMultiplayer();
                ShowLobby();
                break;
            case var multi when _netLobby is null && _originalMenu.Form?.Name == "Main Menu Screen" && multi.Contains("Multi", StringComparison.OrdinalIgnoreCase):
                ShowMultiplayerScreen();
                break;
            case NetworkLobby.InviteButton:
                OpenInviteWindow(control.FontId);
                break;
            case SkirmishLobby.VariantButton or SkirmishLobby.VariantPicture or SkirmishLobby.AddBotButton or SkirmishLobby.RemoveBotButton when _netLobby is not null:
                if (_netLobby.Pressed(control))
                {
                    ShowLobby();
                }

                break;
            case SkirmishLobby.AddBotButton or SkirmishLobby.RemoveBotButton when _netLobby is null && _lobby is not null:
                if (_lobby.Pressed(control))
                {
                    ShowLobby();
                }

                break;
            case SkirmishLobby.VariantButton or SkirmishLobby.VariantPicture when _netLobby is null && _lobby is not null:
                if (_lobby.Pressed(control))
                {
                    ShowLobby();
                }

                break;
            case SkirmishLobby.MapTypeButton:
            case SkirmishLobby.MapTypePicture:
                if (_netLobby is not null)
                {
                    // Only the host picks the map, or the saved game to continue.
                    if (_net?.IsHost == true && _net.Setup.IsSavedGame)
                    {
                        ShowNetSavePicker();
                    }
                    else if (_net?.IsHost == true)
                    {
                        _mapPicker = new MapTypePicker(_netLobby.MapType, id => _originalMenu?.TextOfString(id));
                        ShowLobby();
                    }
                }
                else if (_lobby is not null)
                {
                    _mapPicker = new MapTypePicker(_lobby.MapType, id => _originalMenu?.TextOfString(id));
                    ShowLobby();
                }

                break;
            case MapTypePicker.AcceptButton:
                if (_netLobby is not null && _mapPicker is not null)
                {
                    _net?.SetMap((int)_mapPicker.Selected, _net.Setup.SizeIndex);
                }
                else if (_lobby is not null && _mapPicker is not null)
                {
                    _lobby.MapType = _mapPicker.Selected;
                }

                _mapPicker = null;
                ShowLobby();
                break;
            case MapTypePicker.CancelButton:
                _mapPicker = null;
                ShowLobby();
                break;
            case var name when _mapPicker is not null && name.StartsWith("LRMS Random Map Button", StringComparison.Ordinal):
                if (_mapPicker.Pressed(control))
                {
                    ShowLobby();
                }

                break;
            case "M-SS Cancel Button":
                if (_netLobby is not null)
                {
                    // Back to the Multiplayer screen, where the network game was made.
                    ShowMultiplayerScreen();
                }
                else
                {
                    _originalMenu.ShowForm("Single Player Menu");
                }

                break;
            case "M-SS Start Game Button" when _netLobby is not null:
                StartNetworkGame();
                break;
            case "M-SS Start Game Button":
                if (_lobby is not null)
                {
                    _terrainView.ComputerDifficulty = _lobby.Difficulty;
                    _terrainView.Rules = _lobby.BuildRules(limit => (int)(GD.Randi() % (uint)limit));
                    _terrainView.StartSpeed = _lobby.StartSpeed;
                    _terrainView.Spectate = _lobby.Spectate;
                    _terrainView.RecordTo = _lobby.RecordGame ? TerrainView.NewRecordingPath() : null;
                    _replayOrders = null;
                    StartSkirmish(_lobby.Tiles, _lobby.Players, 1 + (int)(GD.Randi() % 999999), _lobby.MapType, _lobby.PlayerColors, _lobby.PlayerNations, globe: _lobby.Globe);
                }

                break;
            case "Game Tools Button":
                _menu.Visible = false;
                break;
            case "Exit Game Button":
                GetTree().Quit();
                break;
            default:
                _originalMenu.SetNote("This part of the game is not available in OpenEDMW yet.");
                break;
        }
    }

    /// <summary>Builds the menu that covers the window when the program starts.</summary>
    private void BuildMenu()
    {
        _menu = new ColorRect { Color = new Color(0.07f, 0.08f, 0.1f) };
        _menu.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_menu);

        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        _menu.AddChild(center);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0) };
        column.AddThemeConstantOverride("separation", 14);
        center.AddChild(column);

        var title = new Label { Text = "OpenEDMW", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 56);
        column.AddChild(title);
        column.AddChild(new Label
        {
            Text = "An open engine for Empires: Dawn of the Modern World",
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        _menuNote = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Modulate = new Color(1f, 0.8f, 0.4f),
        };
        column.AddChild(_menuNote);

        _menuButtons = new VBoxContainer();
        _menuButtons.AddThemeConstantOverride("separation", 10);
        column.AddChild(_menuButtons);
        AddMenuButton(_menuButtons, "Skirmish", () => ShowSetup(true));
        AddMenuButton(_menuButtons, "Asset viewer", () => _menu.Visible = false);
        AddMenuButton(_menuButtons, "Choose game folder", () => _folderDialog.PopupCenteredRatio(0.6f));
        AddMenuButton(_menuButtons, "Quit", () => GetTree().Quit());

        _setupPanel = new VBoxContainer { Visible = false };
        _setupPanel.AddThemeConstantOverride("separation", 10);
        column.AddChild(_setupPanel);
        var heading = new Label { Text = "Skirmish", HorizontalAlignment = HorizontalAlignment.Center };
        heading.AddThemeFontSizeOverride("font_size", 28);
        _setupPanel.AddChild(heading);

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 16);
        grid.AddThemeConstantOverride("v_separation", 8);
        _setupPanel.AddChild(grid);
        grid.AddChild(new Label { Text = "Map size" });
        _sizeBox = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach ((string label, _) in MapSizes)
        {
            _sizeBox.AddItem(label);
        }

        _sizeBox.Selected = 1;
        grid.AddChild(_sizeBox);
        grid.AddChild(new Label { Text = "Map type" });
        _typeBox = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (SkirmishMapType type in Enum.GetValues<SkirmishMapType>())
        {
            _typeBox.AddItem(type == SkirmishMapType.Islands ? "Islands (no ships yet)" : type.ToString());
        }

        _typeBox.Selected = (int)SkirmishMapType.Continental;
        grid.AddChild(_typeBox);
        grid.AddChild(new Label { Text = "Opponents" });
        _opponentBox = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        for (int opponents = 1; opponents < SkirmishMap.MaxPlayers; opponents++)
        {
            _opponentBox.AddItem(opponents.ToString(CultureInfo.InvariantCulture));
        }

        grid.AddChild(_opponentBox);
        grid.AddChild(new Label { Text = "Map number" });
        _seedBox = new SpinBox { MinValue = 1, MaxValue = 999999, Value = 1 + (GD.Randi() % 999999), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddChild(_seedBox);
        _setupPanel.AddChild(new Label
        {
            Text = "The same map number always gives the same map.",
            HorizontalAlignment = HorizontalAlignment.Center,
            Modulate = new Color(1f, 1f, 1f, 0.6f),
        });
        AddMenuButton(_setupPanel, "Start match", () =>
            StartSkirmish(MapSizes[Math.Max(0, _sizeBox.Selected)].Tiles, Math.Max(0, _opponentBox.Selected) + 2, (int)_seedBox.Value, (SkirmishMapType)Math.Max(0, _typeBox.Selected)));
        AddMenuButton(_setupPanel, "Back", () => ShowSetup(false));
    }

    private static void AddMenuButton(Control parent, string text, Action pressed)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 44) };
        button.Pressed += pressed;
        parent.AddChild(button);
    }

    private void ShowSetup(bool setup)
    {
        _menuButtons.Visible = !setup;
        _setupPanel.Visible = setup;
        if (_originalMenu is not null)
        {
            _originalMenu.Visible = !setup;
        }

        _menuNote.Text = _fileSystem is null
            ? "The game was not found. Choose the folder that contains Empires_DMW.exe first."
            : string.Empty;
    }

    /// <summary>Leaves a match or the viewer and shows the main menu again.</summary>
    private void ShowMenu()
    {
        _terrainView.ClearTerrain();
        ShowViewerChrome(true);
        _leftPanel.Visible = true;
        ShowMessage("Select a file on the left.");
        ShowSetup(false);
        _menu.Visible = true;
    }

    /// <summary>
    /// Generates a map and starts a match on it: the human is player 1, the other players are
    /// run by the computer. Returns false, with a note on the menu, when the game files are missing.
    /// </summary>
    private bool StartSkirmish(
        int tiles,
        int players,
        int seed,
        SkirmishMapType type = SkirmishMapType.Plains,
        IReadOnlyList<Color>? colors = null,
        IReadOnlyList<int>? nations = null,
        int localPlayer = 1,
        OpenEDMW.Net.LockstepSession? lockstep = null,
        IReadOnlySet<int>? remotePlayers = null,
        IReadOnlyList<string>? names = null,
        bool globe = false)
    {
        if (nations is not null)
        {
            // "Random" choices become nations here, from the seed, the same on every computer.
            nations = Nation.DrawRandom(nations, seed);
        }

        _lastSkirmish = (tiles, players, seed, type, colors, nations, globe);
        _hud?.ForgetQuestion();
        localPlayer = Math.Clamp(localPlayer, 1, Math.Max(1, players));
        CloseChatBox();
        _chat?.Clear();
        _chatChoicePending = true;
        _chatHistorySeen = 0;
        _terrainView.UseNetwork(lockstep, remotePlayers);
        _terrainView.NetworkBuildLabel = lockstep is null ? string.Empty : NetworkBuild;
        if (_fileSystem is not null)
        {
            // The nations are found through the object tables, so those come first.
            LoadSceneryTables();
        }

        Nation human = Nation.Medieval[nations is not null && nations.Count >= localPlayer ? Math.Clamp(nations[localPlayer - 1], 0, Nation.Medieval.Count - 1) : 0];
        if (!human.IsHerd && NationTypes(human).Citizen < 0)
        {
            // The install lacks this nation's models: the player starts as the first nation instead.
            human = Nation.Medieval[0];
        }

        ShowNation(human);
        if (_fileSystem is null || !_fileSystem.TryGetFile("db/dbterrain.dat", out GameFile? terrainTable))
        {
            ShowSetup(true);
            return false;
        }

        LoadSceneryTables();
        SkirmishMap map = SkirmishMap.Generate(seed, tiles, players, type, globe, _terrainView.Rules.Teams, _terrainView.Rules.Variant == GameVariant.Action, GetArgument("--winter") is not null ? MapBiome.Snow : _terrainView.Rules.Biome);
        var types = new List<TerrainType>(TerrainTable.Read(_fileSystem.ReadAllBytes(terrainTable)));
        byte grass = FindTerrain(types, "Grass Base", FindTerrain(types, "Base Grass", 0));
        byte cliff = grass;
        foreach (TerrainType terrainType in types)
        {
            // Cliff ground is what the play rules treat as impassable. All cliffs are the grey
            // grassland rock: the sandy "Cliff Rock" made mountains look like sand.
            if (terrainType.IsCliff && terrainType.Id is >= 0 and <= byte.MaxValue)
            {
                if (cliff == grass || terrainType.Name.StartsWith("Grasslands", StringComparison.OrdinalIgnoreCase) && !types[cliff].Name.StartsWith("Grasslands", StringComparison.OrdinalIgnoreCase))
                {
                    cliff = (byte)terrainType.Id;
                }
            }
        }


        byte[] groundIds = GroundTypeIds(types, grass);
        byte[] snowIds = SnowTypeIds(types, groundIds);
        byte sandShallows = FindTerrain(types, "Sand Shallows", FindTerrain(types, "Grass Shallows", groundIds[(int)MapGround.SandWet]));

        int side = map.PointsPerSide;
        var heights = new float[side * side];
        var ground = new byte[side * side];
        for (int row = 0; row < side; row++)
        {
            for (int column = 0; column < side; column++)
            {
                heights[(row * side) + column] = map.GetHeight(column, row) / (float)SkirmishMap.HeightScale;
                MapClimate climateHere = map.GetClimate(column, row);
                ground[(row * side) + column] = map.GetGround(column, row) switch
                {
                    // Painted ground is looks only, but cliffs must stay cliffs: the play rules read them.
                    _ when map.IsCliff(column, row) => cliff,
                    // Wadeable water (fords, the shelf along a shore) is the game's river bed of sand
                    // and stones in every climate (Devin: "a river bed with rocks"); its "Grass
                    // Shallows" is mostly blue weed and looked like the sea floor.
                    MapGround.Shallows => sandShallows,
                    MapGround painted when climateHere == MapClimate.Snow => snowIds[(int)painted],
                    MapGround painted => groundIds[(int)painted],
                };
            }
        }

        ScenarioTerrain terrain = ScenarioTerrain.Create(map.Tiles, heights, ground, "grasslands");

        // Pick the game objects that stand in for each kind of map object.
        List<int> trees = FindObjects(item => item.FamilyId == TreeFamily, MaxTreeModels);
        var treesOf = new Dictionary<MapClimate, List<int>>();
        foreach ((MapClimate climate, string[] kinds) in TreesByClimate)
        {
            List<int> found = FindObjects(item => item.FamilyId == TreeFamily && Array.Exists(kinds, kind => IsNumberedName(item.Name, kind)), 16);
            treesOf[climate] = found.Count > 0 ? found : trees;
        }

        // Winter woods: firs and pines keep their needles under a dusting of snow, the broadleaf
        // trees stand bare (the game's dead trees, frosted), about half and half.
        List<int> needled = FindObjects(item => item.FamilyId == TreeFamily && Array.Exists(SnowNeedleTrees, kind => IsNumberedName(item.Name, kind)), 16);
        List<int> bare = FindObjects(item => item.FamilyId == TreeFamily && IsNumberedName(item.Name, "Dead Tree"), 16);
        var snowTrees = new List<int>();
        for (int i = 0; i < Math.Max(needled.Count, bare.Count) * 2; i++)
        {
            List<int> from = i % 2 == 0 ? needled : bare;
            if (from.Count > 0)
            {
                snowTrees.Add(from[(i / 2) % from.Count] + (i % 2 == 0 ? DustedTypeOffset : FrostedTypeOffset));
            }
        }

        treesOf[MapClimate.Snow] = snowTrees.Count > 0 ? snowTrees : treesOf[MapClimate.Cold];

        var typeFor = new Dictionary<MapObjectKind, int>
        {
            [MapObjectKind.GoldMine] = FindObject("Res - Gold Mine"),
            [MapObjectKind.StoneMine] = FindObject("Res - Stone Mine"),
            [MapObjectKind.ForageBush] = FindObject("Res - Forage Bush"),
            [MapObjectKind.TownCenter] = FindObject("Town Center (English)", "Town Center"),
            [MapObjectKind.Citizen] = FindObject("Citizen (English)", "Citizen"),
            [MapObjectKind.Scout] = FindObject("Domestic Wolf"),
            [MapObjectKind.Fish] = FindObject("Res - Fish"),
        };

        var nationTypes = new Dictionary<int, (int Citizen, int TownCenter)>();
        var herdStarts = new List<(int Player, float X, float Y)>();
        var placed = new List<ScenarioObject>();
        var missing = new SortedSet<string>();
        for (int i = 0; i < map.Objects.Count; i++)
        {
            MapObject item = map.Objects[i];
            List<int> treeChoices = item.Kind == MapObjectKind.Tree
                ? treesOf[map.GetClimate(Math.Clamp((int)item.X.ToFloat(), 0, side - 1), Math.Clamp((int)item.Y.ToFloat(), 0, side - 1))]
                : trees;
            int typeId = item.Kind == MapObjectKind.Tree
                ? (treeChoices.Count > 0 ? treeChoices[item.Variant % treeChoices.Count] : -1)
                : typeFor[item.Kind];
            if (item.Kind is MapObjectKind.TownCenter or MapObjectKind.Citizen && item.Player >= 1)
            {
                // Each player starts with the town centre and citizens of their own nation.
                int pick = nations is not null && item.Player <= nations.Count ? Math.Clamp(nations[item.Player - 1], 0, Nation.Medieval.Count - 1) : 0;
                if (Nation.Medieval[pick].IsHerd)
                {
                    // A herd starts with an Ox and a few animals where the town centre would be.
                    if (item.Kind == MapObjectKind.TownCenter)
                    {
                        herdStarts.Add((item.Player, item.X.ToFloat(), item.Y.ToFloat()));
                    }

                    continue;
                }

                if (!nationTypes.TryGetValue(pick, out (int Citizen, int TownCenter) own))
                {
                    own = NationTypes(Nation.Medieval[pick]);
                    nationTypes[pick] = own;
                }

                if (own.Citizen >= 0)
                {
                    typeId = item.Kind == MapObjectKind.TownCenter ? own.TownCenter : own.Citizen;
                }
            }

            if (typeId < 0)
            {
                missing.Add(item.Kind.ToString());
                continue;
            }

            float x = item.X.ToFloat();
            float y = item.Y.ToFloat();
            bool isUnit = item.Kind is MapObjectKind.TownCenter or MapObjectKind.Citizen or MapObjectKind.Scout;
            float angle = item.Kind is MapObjectKind.Tree or MapObjectKind.Fish ? item.Variant * (Mathf.Tau / 1024f) : 0f;
            float z = GroundHeight(heights, side, x, y);
            if (item.Kind == MapObjectKind.Fish)
            {
                // The school swims just under the surface (height 0), where it still shows through
                // the water; only its topmost fish break it.
                z = FishSchoolHeight;
            }

            placed.Add(new ScenarioObject(typeId, i + 1, x, y, z, angle, isUnit, item.Player));
        }

        // Small scenery: flowers, rocks, bushes, cacti, kelp. Looks only; nothing walks into it.
        var decorTypes = new Dictionary<MapDecorKind, List<int>>();
        int decorId = map.Objects.Count + 100000;
        foreach (MapDecor placedDecor in map.Decor)
        {
            MapDecor decor = placedDecor;
            bool snowy = map.GetClimate(Math.Clamp(decor.X16 / 16, 0, side - 1), Math.Clamp(decor.Y16 / 16, 0, side - 1)) == MapClimate.Snow;
            if (snowy)
            {
                // Nothing flowers under snow and no starfish lie on a frozen shore: dry bushes
                // stand where the flowers would, and the rest wears snow.
                if (decor.Kind is MapDecorKind.Starfish or MapDecorKind.LilyPads)
                {
                    continue;
                }

                if (decor.Kind is MapDecorKind.Flower or MapDecorKind.WildFlower)
                {
                    decor = decor with { Kind = MapDecorKind.DryBush };
                }
            }

            if (!decorTypes.TryGetValue(decor.Kind, out List<int>? choices))
            {
                string name = DecorNames[(int)decor.Kind];
                choices = FindObjects(item => item.FamilyId == DecorFamily && IsNumberedName(item.Name, name), 12);
                decorTypes[decor.Kind] = choices;
            }

            if (choices.Count == 0)
            {
                continue;
            }

            float x = decor.X16 / 16f;
            float y = decor.Y16 / 16f;
            float angle = (((decor.X16 * 73856093) ^ (decor.Y16 * 19349663)) & 1023) * (Mathf.Tau / 1024f);
            int decorType = choices[decor.Variant % choices.Count] + (snowy && decor.Kind < MapDecorKind.Kelp ? FrostedTypeOffset : 0);
            placed.Add(new ScenarioObject(decorType, decorId++, x, y, GroundHeight(heights, side, x, y), angle, false, 0));
        }

        PlaceHerds(placed, herdStarts, heights, side, map.Objects.Count + 5000);

        // England starts with a food warehouse ("Imported Foodstuffs" in the game's manual).
        int warehouse = FindObject("Food Mining Camp (ENG)");
        int englandTownCenter = nationTypes.TryGetValue(0, out (int Citizen, int TownCenter) english) ? english.TownCenter : typeFor[MapObjectKind.TownCenter];
        if (warehouse >= 0)
        {
            int nextId = map.Objects.Count + 1;
            foreach (ScenarioObject townCenter in placed.ToArray())
            {
                if (townCenter.TypeId != englandTownCenter || townCenter.PlayerIndex < 1)
                {
                    continue;
                }

                // Behind the town centre, on the side away from the middle where the citizens stand.
                float towardX = townCenter.X < map.Tiles / 2f ? 1f : -1f;
                float towardY = townCenter.Y < map.Tiles / 2f ? 1f : -1f;
                float x = townCenter.X + towardX;
                float y = townCenter.Y - (towardY * 4f);
                if (x < 2f || y < 2f || x > map.Tiles - 2f || y > map.Tiles - 2f)
                {
                    continue;
                }

                placed.RemoveAll(other => !other.IsUnit && MathF.Abs(other.X - x) < 3f && MathF.Abs(other.Y - y) < 3f);
                placed.Add(new ScenarioObject(warehouse, nextId++, x, y, GroundHeight(heights, side, x, y), 0f, true, townCenter.PlayerIndex));
            }
        }

        // Each player's nation powers; Korea's Kinship adds citizens beside the town centre.
        var powers = new Dictionary<int, CivPowers>();
        var starting = new Dictionary<int, Nation>();
        int kinId = map.Objects.Count + 1000;
        for (int player = 1; player <= players; player++)
        {
            int pick = nations is not null && player <= nations.Count ? Math.Clamp(nations[player - 1], 0, Nation.Medieval.Count - 1) : 0;
            Nation nation = Nation.Medieval[pick];
            powers[player] = nation.Powers;
            starting[player] = nation;
            int citizen = nationTypes.TryGetValue(pick, out (int Citizen, int TownCenter) own) ? own.Citizen : -1;
            int firstCitizen = placed.FindIndex(item => item.PlayerIndex == player && item.TypeId == citizen);
            for (int extra = 0; extra < nation.ExtraCitizens && citizen >= 0 && firstCitizen >= 0; extra++)
            {
                ScenarioObject beside = placed[firstCitizen];
                float x = beside.X + 0.8f + (extra * 0.8f);
                float y = beside.Y + 0.6f;
                placed.Add(new ScenarioObject(citizen, kinId++, x, y, GroundHeight(heights, side, x, y), 0f, true, player));
            }
        }

        _terrainView.PlayerPowers = powers;
        _terrainView.PlayerNations = starting;
        bool watchingRecording = lockstep is null && _replayOrders is not null && _resumeAt <= 0;
        // A match the person only watches has no "you": the first seat is a computer like the rest.
        bool watchingOnly = lockstep is null && _terrainView.Spectate;
        // A saved game, on this computer or over the network, runs its orders up to where it was saved.
        bool resuming = _resumeAt > 0 && _replayOrders is not null;
        var playerList = new List<ScenarioPlayer>();
        for (int player = 0; player <= players; player++)
        {
            // Player 0 is the world; the human is player 1 and the rest are computers.
            string name = player == 0 ? "World"
                : names is not null && player <= names.Count ? (player == localPlayer && !watchingRecording ? $"{names[player - 1]} (you)" : names[player - 1])
                : player == localPlayer && !watchingOnly ? "You" : $"Computer {player}";
            Color color = player == 0
                ? new Color(0.75f, 0.75f, 0.75f)
                : colors is not null && player <= colors.Count
                    ? colors[player - 1]
                    : SkirmishLobby.Palette[(player - 1) % SkirmishLobby.Palette.Count];
            playerList.Add(new ScenarioPlayer(name, color.R, color.G, color.B, 0));
        }

        _menu.Visible = false;
        _leftPanel.Visible = false;
        ShowViewerChrome(false);
        _fileLabel.Text = $"Skirmish, map number {seed}, {map.Tiles} x {map.Tiles} tiles{(map.Wraps ? " (globe)" : string.Empty)}, {players} players";
        ShowOnly(_terrainView);
        _terrainView.Globe = map.Wraps;
        _terrainView.ShowTerrain(terrain, types, LoadImageByName);
        _terrainView.TrainCostLookup = FindTrainCost;
        _terrainView.ObjectIdLookup = name => FindObject(name);
        _terrainView.ExactObjectLookup = FindExactObject;
        _terrainView.DecodeAheadLookup = DecodeAhead;
        _terrainView.PropLookup = ResolveProp;
        _terrainView.EffectLookup = ResolveEffect;
        _terrainView.EffectFileLookup = ReadEffectFile;
        _terrainView.ShowObjects(new ScenarioObjectSet(playerList, placed), ResolveScenery, LoadTextureByName);
        (int startX, int startY) = map.Starts[Math.Min(localPlayer, map.Starts.Count) - 1];
        _terrainView.PlayRecording(lockstep is null || resuming ? _replayOrders : null, lockstep is null || resuming ? _resumeAt : 0, _replayEnd);
        if (_terrainView.RecordTo is not null && _replayOrders is null)
        {
            _terrainView.RecordTo = TerrainView.NewRecordingPath();
            _terrainView.BeginRecording(RecordingSettings(tiles, players, seed, type, colors, nations, globe, localPlayer, names));
        }
        else
        {
            _terrainView.EndRecording();
        }

        // Every match keeps its orders so it can be saved (a network match by its host, every
        // computer keeping the same copy); a loaded saved game keeps the orders it was saved
        // with, and plays on from where it was saved. The saved game says who were people.
        var humans = new HashSet<int>(remotePlayers ?? new HashSet<int>()) { localPlayer };
        if (resuming)
        {
            _terrainView.BeginOrderLog(RecordingSettings(tiles, players, seed, type, colors, nations, globe, localPlayer, names, humans), _replayOrders);
            _replayOrders = null;
            _resumeAt = 0;
        }
        else if (_replayOrders is null)
        {
            _terrainView.BeginOrderLog(RecordingSettings(tiles, players, seed, type, colors, nations, globe, localPlayer, names, humans), null);
        }
        else
        {
            _resumeAt = 0;
            _terrainView.EndOrderLog();
        }

        _terrainView.DefaultStance = _stanceForCheck ?? GameSettings.DefaultStance;
        string summary = _terrainView.StartSkirmish(localPlayer, new Vector2(startX, startY));
        if (missing.Count > 0)
        {
            summary += $" Not found in the game files: {string.Join(", ", missing)}.";
        }

        GD.Print(summary);
        return true;
    }

    /// <summary>The game's terrain type for each painted ground, in <see cref="MapGround"/> order.</summary>
    private static readonly string[] GroundNames =
    {
        "Grass Base", "Grass Base 2", "Grass Dying", "Grass Patch", "Grass Flowers", "Grass Tall 1", "Grass Fern", "Grass Rocks", "Grass Bush", "Grass Logs",
        "Grass Dirt", "Grass Sand", "Grass Undergrowth", "Grass Beach", "Grass Beach 2",
        "Sand Base", "Sand Ripple", "Sand Cracked", "Sand Gravel", "Sand Rocky", "Sand Grassy", "Sand Bones", "Sand Cactus", "Sand Cactus Balls",
        "Sand Cactus Clumps", "Sand Wild Flowers", "Sand Tall Grass", "Sand Dust", "Sand Wet",
        "Grass Shallows", "Coral Transition", "Water Brain Coral", "Water Sea Fans", "Water Seaweed", "Water Kelp", "Water Deep", "Cliff Rock",
    };

    /// <summary>The scenery objects ("Q Amb - ...") for each kind of small decoration, in <see cref="MapDecorKind"/> order.</summary>
    private static readonly string[] DecorNames =
    {
        "Flower", "Wild Flower", "Fern", "Bush", "Dry Bush", "Log", "Stump", "Rock", "Granite", "Tall Grass", "Green Grass", "Desert Grass",
        "Beach Grass", "Beach Driftwood", "Starfish", "Cactus", "Cactus Ball", "Cactus Clump", "Spike Bush", "Desert Bones", "Tumbleweed",
        "Kelp", "Seaweed", "Brain Coral", "Sea Fan", "Lilly Pads",
    };

    /// <summary>The trees that grow in each climate, by the game's tree names.</summary>
    private static readonly (MapClimate Climate, string[] Kinds)[] TreesByClimate =
    {
        (MapClimate.Cold, new[] { "Spruce", "Balsam Fir", "Pinyon Pine", "White Birch", "Dead Tree" }),
        (MapClimate.Temperate, new[] { "Maple", "Elm", "White Oak", "White Birch", "Autumn Maple", "Balsam Fir" }),
        (MapClimate.Dry, new[] { "Acacia", "Juniper", "Pinyon Pine" }),
        (MapClimate.Desert, new[] { "Palm", "PalmTwo", "Double Palm", "Coconut Palm" }),
    };

    /// <summary>The trees that keep their needles in the snow.</summary>
    /// <summary>Height of a school of fish's middle over the water's surface.</summary>
    private const float FishSchoolHeight = 0.15f;

    private static readonly string[] SnowNeedleTrees = { "Spruce", "Balsam Fir", "Pinyon Pine" };

    /// <summary>
    /// Adds a snow-covered twin of every land ground type to the terrain types (the game has no
    /// snow ground: the twin's picture is made from the ground's own, see <see cref="SnowArt"/>)
    /// and returns the twin's id for each painted ground. Water and cliffs keep their own type.
    /// </summary>
    private static byte[] SnowTypeIds(List<TerrainType> types, byte[] groundIds)
    {
        var ids = new byte[groundIds.Length];
        var twinOf = new Dictionary<byte, byte>();
        for (int i = 0; i < groundIds.Length; i++)
        {
            byte plain = groundIds[i];
            var painted = (MapGround)i;
            ids[i] = plain;
            if (painted >= MapGround.Shallows || plain >= types.Count || types[plain].TextureName.Length == 0 || types[plain].IsCliff)
            {
                continue;
            }

            if (!twinOf.TryGetValue(plain, out byte twin))
            {
                if (types.Count > byte.MaxValue)
                {
                    continue;
                }

                twin = (byte)types.Count;
                TerrainType source = types[plain];
                types.Add(source with { Id = twin, Name = "Snow " + source.Name, TextureName = SnowArt.GroundPrefix + source.TextureName });
                twinOf[plain] = twin;
            }

            ids[i] = twin;
        }

        return ids;
    }

    /// <summary>The family of the game's small scenery objects ("Q Amb - ...").</summary>
    private const int DecorFamily = 35;

    /// <summary>
    /// True when an object's name, after any "Prefix - ", is <paramref name="kind"/> or <paramref name="kind"/>
    /// followed by a number ("Maple 3" is a Maple, "Autumn Maple 1" is not).
    /// </summary>
    private static bool IsNumberedName(string name, string kind)
    {
        int dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
        string rest = (dash >= 0 ? name[(dash + 3)..] : name).Trim();
        // Trees are named "Res - Tree [Maple 3]": the kind is what stands in the brackets.
        int open = rest.IndexOf('[');
        int close = rest.LastIndexOf(']');
        if (open >= 0 && close > open)
        {
            rest = rest[(open + 1)..close].Trim();
        }

        if (!rest.StartsWith(kind, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string tail = rest[kind.Length..].Trim();
        foreach (char letter in tail)
        {
            if (!char.IsDigit(letter))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The terrain id for each painted ground; missing names fall back to the nearest kind that exists.</summary>
    private static byte[] GroundTypeIds(IReadOnlyList<TerrainType> types, byte grass)
    {
        var ids = new byte[GroundNames.Length];
        byte sand = FindTerrain(types, "Sand Base", grass);
        byte water = FindTerrain(types, "Water Deep", sand);
        for (int i = 0; i < GroundNames.Length; i++)
        {
            byte fallback = GroundNames[i].StartsWith("Sand", StringComparison.Ordinal) ? sand
                : GroundNames[i].StartsWith("Water", StringComparison.Ordinal) || GroundNames[i].StartsWith("Coral", StringComparison.Ordinal) ? water
                : grass;
            ids[i] = FindTerrain(types, GroundNames[i], fallback);
        }

        return ids;
    }

    private static byte FindTerrain(IReadOnlyList<TerrainType> types, string name, byte fallback)
    {
        foreach (TerrainType type in types)
        {
            if (type.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && type.Id is >= 0 and <= byte.MaxValue)
            {
                return (byte)type.Id;
            }
        }

        return fallback;
    }

    /// <summary>
    /// The id of the first object whose name ends with one of the texts and whose model can be
    /// loaded, trying the texts in order; -1 when there is none.
    /// </summary>
    private int FindObject(params string[] nameEndings)
    {
        foreach (string ending in nameEndings)
        {
            List<int> found = FindObjects(
                item => item.Name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains(ending + " ", StringComparison.OrdinalIgnoreCase),
                1);
            if (found.Count > 0)
            {
                return found[0];
            }
        }

        return -1;
    }

    /// <summary>The ids, in ascending order, of up to <paramref name="limit"/> matching objects whose models load.</summary>
    private List<int> FindObjects(Func<GameObject, bool> matches, int limit)
    {
        var ids = new List<int>();
        if (_objectsById is null)
        {
            return ids;
        }

        var candidates = new List<int>();
        foreach ((int id, GameObject item) in _objectsById)
        {
            if (matches(item))
            {
                candidates.Add(id);
            }
        }

        candidates.Sort();
        foreach (int id in candidates)
        {
            if (ids.Count >= limit)
            {
                break;
            }

            if (ResolveScenery(id) is not null)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private static float GroundHeight(float[] heights, int side, float x, float y)
    {
        int column = Math.Clamp((int)MathF.Floor(x), 0, side - 2);
        int row = Math.Clamp((int)MathF.Floor(y), 0, side - 2);
        float fx = Math.Clamp(x - column, 0f, 1f);
        float fy = Math.Clamp(y - row, 0f, 1f);
        float top = Mathf.Lerp(heights[(row * side) + column], heights[(row * side) + column + 1], fx);
        float bottom = Mathf.Lerp(heights[((row + 1) * side) + column], heights[((row + 1) * side) + column + 1], fx);
        return Mathf.Lerp(top, bottom, fy);
    }
}
