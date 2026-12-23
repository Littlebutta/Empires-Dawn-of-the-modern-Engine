using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using OpenEDMW.Net;
using OpenEDMW.Sim;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Effects;
using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Models;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Assets.Textures;
using OpenEDMW.Assets.Units;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// Milestone 1 asset viewer: finds the local game installation, lists everything inside its
/// archives and previews textures, models, database tables, text and sounds. All data is read
/// from the user's own install at runtime; nothing is copied or cached to disk.
/// </summary>
public partial class AssetBrowser : Control
{
    private const string SettingsPath = "user://settings.cfg";
    private const int MaxTextPreviewBytes = 256 * 1024;
    private const int MaxTableRows = 5000;
    private const int MaxTableValueColumns = 24;

    private static readonly (string Label, string[] Extensions)[] Categories =
    {
        ("All files", Array.Empty<string>()),
        ("Maps (.scn)", new[] { ".scn" }),
        ("Models (.cem)", new[] { ".cem" }),
        ("Textures (.sst, .tga)", new[] { ".sst", ".tga" }),
        ("Database (.dat)", new[] { ".dat" }),
        ("Unit and effect definitions", new[] { ".udf", ".edf", ".sdf", ".env", ".tai" }),
        ("Sounds (.wav, .mp3)", new[] { ".wav", ".mp3" }),
        ("Shaders", new[] { ".vsh", ".psh" }),
    };

    private readonly List<GameFile> _allFiles = new();
    private readonly List<GameFile> _shownFiles = new();
    private readonly Dictionary<string, Texture2D?> _textureCache = new(StringComparer.OrdinalIgnoreCase);

    private GameFileSystem? _fileSystem;
    private GameInstall? _install;

    private Label _installLabel = null!;
    private CheckBox _campaignsBox = null!;
    private LineEdit _searchBox = null!;
    private OptionButton _categoryBox = null!;
    private ItemList _fileList = null!;
    private Label _countLabel = null!;
    private Label _fileLabel = null!;
    private TextureRect _textureView = null!;
    private Control _texturePanel = null!;
    private const int CitizenFamilyId = 36;

    private ModelView _modelView = null!;
    private TerrainView _terrainView = null!;
    private readonly Dictionary<int, SceneryModel?> _sceneryCache = new();
    private Dictionary<int, GameObject>? _objectsById;
    private IReadOnlyList<GraphicEntry>? _graphics;
    private TextEdit _textView = null!;
    private Tree _tableView = null!;
    private Control _audioPanel = null!;
    private AudioStreamPlayer _audioPlayer = null!;
    private MusicPlayer _music = null!;
    private GameSounds _sounds = null!;
    private Label _messageLabel = null!;
    private FileDialog _folderDialog = null!;

    public override void _Ready()
    {
        if (GetArgument("--no-warm-up") is null)
        {
            CodeWarmUp.Start();
        }

        BuildInterface();
        BuildMenu();
        GameSettings.Load();
        ApplyGraphicsArguments();
        GameSettings.Changed += () => _music?.SetVolume(GameSettings.MusicFactor);

        // Automated checks keep their window as it is asked for on the command line.
        GameSettings.Apply(window: GetArgument("--screenshot=") is null && GetArgument("--frames=") is null);

        string? saved = LoadSavedPath();
        string? requested = GetArgument("--game=") ?? saved;
        if (!TryMount(requested))
        {
            ShowMessage(
                "Empires: Dawn of the Modern World was not found on this computer.\n" +
                "Press \"Choose game folder\" and pick the folder that contains Empires_DMW.exe.");
        }

        ShowSetup(false);

        // Automated checks go straight to what they test; "--menu" keeps the menu up for them.
        bool automated = GetArgument("--select=") is not null || GetArgument("--screenshot=") is not null || GetArgument("--skirmish=") is not null;
        _automated = automated;
        if (double.TryParse(GetArgument("--autosave-seconds="), NumberStyles.Float, CultureInfo.InvariantCulture, out double autosaveSeconds))
        {
            _autosaveSecondsForCheck = autosaveSeconds;
        }

        if (int.TryParse(GetArgument("--default-stance="), NumberStyles.Integer, CultureInfo.InvariantCulture, out int stanceForCheck)
            && GameSettings.IsDefaultStanceChoice(stanceForCheck))
        {
            // Automated checks: the Default Unit Behavior to start matches with (0 Aggressive, 1 Stand Ground, 2 Guard, 3 Scout).
            _stanceForCheck = (OpenEDMW.Sim.UnitStance)stanceForCheck;
        }

        if (GetArgument("--group-speed=") is { } groupSpeed)
        {
            // Automated checks: "Use Group Speed" for this run only (saved only if the settings screen's OK is pressed).
            GameSettings.UseGroupSpeed = groupSpeed == "1";
        }

        if (GetArgument("--show-blood=") is { } showBlood)
        {
            // Automated checks: "Show Red Blood" for this run only (saved only if the settings screen's OK is pressed).
            GameSettings.ShowBlood = showBlood == "1";
        }

        _menu.Visible = !automated || GetArgument("--menu-form=") is not null || Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--menu");
        if (!automated || Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--startup-logo"))
        {
            // The game's logo on black in place of Godot's, while the menu gets ready underneath.
            // In HD with the AI upscaler it stays up until every texture has its AI copy.
            if (_fileSystem is not null)
            {
                HdPrebuild.Start(_fileSystem);
            }

            StartupLogo.Show(this, LoadTextureByName);
        }
        string? form = GetArgument("--menu-form=");
        if (form is not null && _originalMenu is not null)
        {
            if (form == SkirmishLobby.FormName)
            {
                ShowLobby();
                if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--map-picker") && _lobby is not null)
                {
                    _mapPicker = new MapTypePicker(_lobby.MapType, id => _originalMenu?.TextOfString(id));
                    ShowLobby();
                }

                if (int.TryParse(GetArgument("--lobby-scroll="), out int scroll) && _lobby is not null && _lobby.Scrolled(scroll))
                {
                    ShowLobby();
                }
            }
            else if (form == SettingsMenu.FormName)
            {
                _menuSettings = new SettingsMenu(_originalMenu.TextOfString, number => _sounds.PlayTableSound(number));
                _originalMenu.ShowForm(form, _menuSettings);
            }
            else if (form == RecordingList.FormName)
            {
                ShowReplays();
            }
            else if (form == HotkeyMenu.FormName)
            {
                _menuHotkeys = OpenHotkeys(_originalMenu, overGame: false);
                if (_menuHotkeys is not null && GetArgument("--hotkey-script=") is { } script)
                {
                    RunHotkeyScript(_menuHotkeys, script);
                }
            }
            else
            {
                _originalMenu.ShowForm(form);
            }
        }

        RunAutomationIfRequested();
        StartNetworking();
    }

    /// <summary>One line of the renderer's counts for the last frame, for performance checks.</summary>
    private static string RenderStats(int frame)
    {
        ulong objects = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalObjectsInFrame);
        ulong triangles = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalPrimitivesInFrame);
        ulong draws = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame);
        ulong video = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed);
        double fps = Engine.GetFramesPerSecond();
        double process = Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0;
        return $"Render frame {frame}: {objects:N0} objects, {triangles:N0} triangles, {draws:N0} draw calls, " +
            $"{video / (1024 * 1024):N0} MB video, {fps:0} fps, process {process:0.0} ms";
    }

    public override void _Process(double delta)
    {
        // Presentation only: the music follows how much fighting the match shows.
        _music.Action = _terrainView.BattleIntensity();
        UpdateMenuMusic();
        PollNetwork();
        StepSaveTest();
        StepAutosave(delta);
        HdTextures.Poll();
        HdModels.Poll();
        if (_fileSystem is not null)
        {
            HdPrebuild.Step(_fileSystem);
        }
    }

    public override void _ExitTree()
    {
        // A match being recorded when the program closes still gets the line that ends its recording.
        _terrainView?.EndRecording();
        HdTextures.StopWorkers();
        LeaveMultiplayer();
        SteamService.Stop();
        _music.Shutdown();
        _fileSystem?.Dispose();
        _fileSystem = null;
    }

    /// <summary>The nations named by <c>--nations=1,0,2</c> for automated matches (places in the nation list, player 1 first), or null.</summary>
    private IReadOnlyList<int>? TestNations()
    {
        string? text = GetArgument("--nations=");
        if (text is null)
        {
            return null;
        }

        var nations = new List<int>();
        foreach (string part in text.Split(','))
        {
            nations.Add(int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int nation) ? nation : 0);
        }

        return nations;
    }

    private void BuildInterface()
    {
        var background = new ColorRect { Color = new Color(0.13f, 0.14f, 0.16f) };
        background.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(background);

        var margin = new MarginContainer();
        _margin = margin;
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
        {
            margin.AddThemeConstantOverride(side, 8);
        }

        AddChild(margin);

        var root = new VBoxContainer();
        margin.AddChild(root);

        var topBar = new HBoxContainer();
        _topBar = topBar;
        root.AddChild(topBar);
        _menuButton = new Button { Text = "Main menu" };
        _menuButton.Pressed += ShowMenu;
        topBar.AddChild(_menuButton);
        topBar.AddChild(new Label { Text = "OpenEDMW" });
        topBar.AddChild(new VSeparator());
        _installLabel = new Label
        {
            Text = "No game folder",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
        };
        topBar.AddChild(_installLabel);
        _campaignsBox = new CheckBox { Text = "Include campaign archives", ButtonPressed = true };
        _campaignsBox.Toggled += _ => TryMount(_install?.RootPath);
        topBar.AddChild(_campaignsBox);
        var chooseButton = new Button { Text = "Choose game folder" };
        chooseButton.Pressed += () => _folderDialog.PopupCenteredRatio(0.6f);
        topBar.AddChild(chooseButton);

        var split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SplitOffsets = new[] { 430 } };
        root.AddChild(split);

        var left = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        _leftPanel = left;
        split.AddChild(left);
        _searchBox = new LineEdit { PlaceholderText = "Filter by name, for example infantry", ClearButtonEnabled = true };
        _searchBox.TextChanged += _ => RefreshFileList();
        left.AddChild(_searchBox);
        _categoryBox = new OptionButton();
        foreach ((string label, _) in Categories)
        {
            _categoryBox.AddItem(label);
        }

        _categoryBox.ItemSelected += _ => RefreshFileList();
        left.AddChild(_categoryBox);
        _fileList = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        _fileList.ItemSelected += index => ShowFile(_shownFiles[(int)index]);
        left.AddChild(_fileList);
        _countLabel = new Label();
        left.AddChild(_countLabel);

        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        split.AddChild(right);
        _fileLabel = new Label { Text = "Select a file on the left.", ClipText = true };
        right.AddChild(_fileLabel);

        var previewArea = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddChild(previewArea);

        _messageLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        previewArea.AddChild(_messageLabel);

        _texturePanel = new PanelContainer();
        _texturePanel.AddChild(new ColorRect { Color = new Color(0.32f, 0.32f, 0.36f) });
        _textureView = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.Nearest,
        };
        _texturePanel.AddChild(_textureView);
        previewArea.AddChild(_texturePanel);

        _modelView = new ModelView();
        previewArea.AddChild(_modelView);

        _terrainView = new TerrainView
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        previewArea.AddChild(_terrainView);

        _textView = new TextEdit { Editable = false };
        _textView.AddThemeFontOverride("font", new SystemFont { FontNames = new[] { "Consolas", "DejaVu Sans Mono", "monospace" } });
        previewArea.AddChild(_textView);

        _tableView = new Tree { HideRoot = true, ColumnTitlesVisible = true, SelectMode = Tree.SelectModeEnum.Row };
        previewArea.AddChild(_tableView);

        _audioPanel = new CenterContainer();
        var audioButtons = new HBoxContainer();
        var playButton = new Button { Text = "Play" };
        playButton.Pressed += () => _audioPlayer.Play();
        var stopButton = new Button { Text = "Stop" };
        stopButton.Pressed += () => _audioPlayer.Stop();
        audioButtons.AddChild(playButton);
        audioButtons.AddChild(stopButton);
        _audioPanel.AddChild(audioButtons);
        previewArea.AddChild(_audioPanel);

        _audioPlayer = new AudioStreamPlayer();
        AddChild(_audioPlayer);
        _music = new MusicPlayer();
        AddChild(_music);
        _sounds = new GameSounds();
        AddChild(_sounds);

        _folderDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenDir,
            Access = FileDialog.AccessEnum.Filesystem,
            Title = "Choose the Empires: Dawn of the Modern World folder",
        };
        _folderDialog.DirSelected += path =>
        {
            if (!TryMount(path))
            {
                InstallLocator.TryValidate(path, InstallSource.Explicit, out _, out string? reason);
                ShowMessage($"That folder is not a usable game installation.\n{reason}");
            }
        };
        AddChild(_folderDialog);

        ShowOnly(_messageLabel);
    }

    private bool TryMount(string? explicitPath)
    {
        GameInstall? install = InstallLocator.Locate(explicitPath);
        if (install is null)
        {
            return false;
        }

        GameFileSystem fileSystem;
        try
        {
            fileSystem = GameFileSystem.Mount(install, _campaignsBox.ButtonPressed);
        }
        catch (IOException ex)
        {
            ShowMessage($"The game archives could not be opened.\n{ex.Message}");
            return false;
        }

        _audioPlayer.Stop();
        _modelView.ClearModel();
        _terrainView.ClearTerrain();
        _sceneryCache.Clear();
        _objectsById = null;
        _graphics = null;
        _textureCache.Clear();
        ForgetDecodedAhead();
        HdTextures.Clear();
        HdModels.Clear();
        _fileSystem?.Dispose();
        _fileSystem = fileSystem;
        _install = install;

        // Automated checks run silent unless they ask for music.
        bool quiet = (GetArgument("--screenshot=") is not null || GetArgument("--select=") is not null || GetArgument("--skirmish=") is not null)
            && !Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--music");
        _sounds.Mount(fileSystem);
        _sounds.Enabled = !quiet;
        _terrainView.Sounds = _sounds;
        _terrainView.ModelLookup = LoadModelByName;
        if (!quiet)
        {
            _music.Start(install, fileSystem);
            if (_music.Status.Length > 0)
            {
                GD.Print(_music.Status);
            }
        }

        BuildOriginalMenu(install, fileSystem);

        _allFiles.Clear();
        _allFiles.AddRange(fileSystem.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase));

        _installLabel.Text =
            $"{install.RootPath}   version {install.Version ?? "unknown"}   " +
            $"{fileSystem.Archives.Count} archives, {_allFiles.Count} files";
        SavePath(install.RootPath);
        RefreshFileList();
        ShowMessage("Select a file on the left to preview it.");
        return true;
    }

    private void RefreshFileList()
    {
        string filter = _searchBox.Text.Trim();
        string[] extensions = Categories[Math.Max(0, _categoryBox.Selected)].Extensions;

        _shownFiles.Clear();
        _fileList.Clear();
        foreach (GameFile file in _allFiles)
        {
            if (extensions.Length > 0 && !extensions.Contains(Path.GetExtension(file.Path), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (filter.Length > 0 && !file.Path.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _shownFiles.Add(file);
            _fileList.AddItem(file.Path);
        }

        _countLabel.Text = $"{_shownFiles.Count} of {_allFiles.Count} files";
    }

    private void ShowFile(GameFile file)
    {
        if (_fileSystem is null)
        {
            return;
        }

        _audioPlayer.Stop();
        string extension = Path.GetExtension(file.Path).ToLowerInvariant();

        try
        {
            byte[] data = _fileSystem.ReadAllBytes(file);
            string sizeText = data.Length == file.Length
                ? $"{data.Length:N0} bytes"
                : $"{data.Length:N0} bytes ({file.Length:N0} packed)";
            _fileLabel.Text = $"{file.Path}   {sizeText}   from {file.Source}";

            switch (extension)
            {
                case ".sst":
                    SstTexture texture = SstTexture.Read(data);
                    ShowTexture(texture.Image);
                    _fileLabel.Text +=
                        $"   {texture.Image.Width} x {texture.Image.Height}, {texture.Payload.ToString().ToUpperInvariant()}, " +
                        $"{texture.MipCount} mip levels{(texture.Image.HasAlpha ? ", alpha" : string.Empty)}";
                    break;
                case ".tga":
                    DecodedImage image = TgaDecoder.Decode(data);
                    ShowTexture(image);
                    _fileLabel.Text += $"   {image.Width} x {image.Height}";
                    break;
                case ".cem":
                    ShowModel(file, data);
                    break;
                case ".scn":
                    ShowTerrain(data);
                    break;
                case ".dat" when file.Path.StartsWith("db/", StringComparison.OrdinalIgnoreCase):
                    ShowTable(file, data);
                    break;
                case ".mp3":
                    _audioPlayer.Stream = new AudioStreamMP3 { Data = data };
                    ShowOnly(_audioPanel);
                    _audioPlayer.Play();
                    break;
                case ".wav":
                    _audioPlayer.Stream = AudioStreamWav.LoadFromBuffer(data);
                    ShowOnly(_audioPanel);
                    _audioPlayer.Play();
                    break;
                default:
                    ShowText(data);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            ShowMessage($"This file could not be shown.\n{ex.Message}");
        }
    }

    private void ShowTexture(DecodedImage image)
    {
        _textureView.Texture = GodotAssetConverter.ToTexture(image, mipmaps: false);
        ShowOnly(_texturePanel);
    }

    private void ShowModel(GameFile file, byte[] data)
    {
        CemModel model = CemModel.Read(data);

        // Detail variants (_low, _med) share the texture of the full model.
        string baseName = Path.GetFileNameWithoutExtension(file.Path);
        foreach (string suffix in new[] { "_low", "_med" })
        {
            if (baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                baseName = baseName[..^suffix.Length];
            }
        }

        ShowOnly(_modelView);
        _modelView.ShowModel(model, baseName + "t", LoadTextureByName);
    }

    private void ShowTerrain(byte[] data)
    {
        ScenarioFile scenario = ScenarioFile.Read(data);
        ScenarioTerrain terrain = scenario.ReadTerrain();
        IReadOnlyList<TerrainType> types = Array.Empty<TerrainType>();
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbterrain.dat", out GameFile? table))
        {
            types = TerrainTable.Read(_fileSystem.ReadAllBytes(table));
        }

        ShowOnly(_terrainView);
        _terrainView.Globe = false;
        _terrainView.ShowTerrain(terrain, types, LoadImageByName);

        LoadSceneryTables();
        int maxTypeId = 0;
        foreach (int id in _objectsById!.Keys)
        {
            maxTypeId = Math.Max(maxTypeId, id);
        }

        ScenarioObjectSet placed = scenario.ReadObjects(terrain.GridSize, maxTypeId);
        _terrainView.ShowObjects(placed, ResolveScenery, LoadTextureByName);
    }

    private void LoadSceneryTables()
    {
        if (_objectsById is not null)
        {
            return;
        }

        _objectsById = new Dictionary<int, GameObject>();
        if (_fileSystem is null)
        {
            _graphics = Array.Empty<GraphicEntry>();
            return;
        }

        _graphics = Array.Empty<GraphicEntry>();
        try
        {
            if (_fileSystem.TryGetFile("db/dbobjects.dat", out GameFile? objectsFile))
            {
                foreach (GameObject item in GameObjectTable.Read(_fileSystem.ReadAllBytes(objectsFile)))
                {
                    _objectsById[item.Id] = item;
                }
            }

            if (_fileSystem.TryGetFile("db/dbgraphics.dat", out GameFile? graphicsFile))
            {
                _graphics = GraphicsTable.Read(_fileSystem.ReadAllBytes(graphicsFile));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Object tables could not be read: {ex.Message}");
        }

        int[,]? damage = null;
        try
        {
            if (_fileSystem.TryGetFile("db/dbfamily.dat", out GameFile? familyFile))
            {
                damage = FamilyTable.ReadDamagePercent(_fileSystem.ReadAllBytes(familyFile));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Family damage table could not be read: {ex.Message}");
        }

        int[,]? toHit = null;
        try
        {
            if (_fileSystem.TryGetFile("db/dbweapontohit.dat", out GameFile? toHitFile))
            {
                toHit = WeaponToHitTable.Read(_fileSystem.ReadAllBytes(toHitFile));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Weapon to-hit table could not be read: {ex.Message}");
        }

        _terrainView.SetCombatTables(damage, WeaponFor, toHit);

        IReadOnlyDictionary<int, AreaEffect>? areaEffects = null;
        UnitSetTable? unitSets = null;
        IReadOnlyDictionary<int, SpecialUnit>? specialUnits = null;
        try
        {
            if (_fileSystem.TryGetFile("db/dbareaeffect.dat", out GameFile? areaFile))
            {
                areaEffects = AreaEffectTable.Read(_fileSystem.ReadAllBytes(areaFile));
            }

            if (_fileSystem.TryGetFile("db/dbunitset.dat", out GameFile? setFile))
            {
                unitSets = UnitSetTable.Read(_fileSystem.ReadAllBytes(setFile));
            }

            if (_fileSystem.TryGetFile("db/dbspecialunittable.dat", out GameFile? specialFile))
            {
                specialUnits = SpecialUnitTable.Read(_fileSystem.ReadAllBytes(specialFile));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Effect tables could not be read: {ex.Message}");
        }

        _terrainView.SetEffectTables(areaEffects, unitSets, specialUnits);
    }

    /// <summary>
    /// How an object type fights and is hurt, from the object table: its family (row of the family
    /// damage table), its weapon class (column), the blast of its shots, and for bombers the bombs
    /// dropped on each pass.
    /// </summary>
    private OpenEDMW.Sim.WeaponInfo? WeaponFor(int typeId)
    {
        if (_objectsById is null || !_objectsById.TryGetValue(typeId, out GameObject? item))
        {
            return null;
        }

        // Aircraft whose shot falls on what is below them: every bomber, the B-29 and the Zeppelin.
        bool bomber = item.Flies && item.Attack > 0 && item.ProjectileId > 0 && item.AttackRange <= 2f;
        // The table's own share at the rim of a blast: 0 on most guns (the harm falls away to nothing), 1 on the V-2.
        float edge = Math.Clamp(item.BlastEdgeShare, 0f, 1f);
        // The blast is the shooter's (+144); a shot with a blast of its own (the Molotov cocktail) keeps it when the shooter names none.
        float blast = item.BlastRadius > 0f ? item.BlastRadius
            : item.ProjectileId > 0 && _objectsById.TryGetValue(item.ProjectileId, out GameObject? shot) ? shot.BlastRadius : 0f;
        return new OpenEDMW.Sim.WeaponInfo(
            item.FamilyId,
            item.Attack > 0 ? item.WeaponClass : -1,
            OpenEDMW.Sim.Fix64.FromFloatData(item.Attack > 0 ? blast : 0f),
            (int)Math.Round(edge * 100f),
            bomber ? Math.Max(1, item.ShotsPerAttack) : 1,
            bomber,
            // The manual: the B-17 Flying Fortress is "able to make multiple bombing runs on the same flight".
            bomber && item.Name.Contains("B-17", StringComparison.Ordinal),
            OpenEDMW.Sim.Fix64.FromFloatData(item.MinimumRange),
            bomber ? Math.Max(0, item.BombsPerPass) : 0);
    }

    private int _behaviourActionKey = -1;

    /// <summary>
    /// True when one of the object's action buttons is "ACTION - Set Unit Behavior", which the
    /// original checks (Empires_DMW.exe 0x6feb29: an action whose entry is of kind 29) before new
    /// units take their player's default behaviour.
    /// </summary>
    private bool HasBehaviourButton(GameObject item)
    {
        if (_behaviourActionKey < 0)
        {
            _behaviourActionKey = TechEntries().FirstOrDefault(entry => entry.Name.Trim() == "ACTION - Set Unit Behavior")?.Key ?? 0;
        }

        return _behaviourActionKey > 0 && item.ActionKeys.Contains(_behaviourActionKey);
    }

    /// <summary>Follows object type, graphic entry and unit definition to the model.</summary>
    /// <summary>
    /// Added to an object type's id for its winter looks: the same object with frosted pictures
    /// (plants white, wood and stone dusted), or with snow on its needles only (firs).
    /// </summary>
    internal const int FrostedTypeOffset = 1_000_000;

    /// <inheritdoc cref="FrostedTypeOffset"/>
    internal const int DustedTypeOffset = 2_000_000;

    private SceneryModel? ResolveScenery(int typeId)
    {
        if (_sceneryCache.TryGetValue(typeId, out SceneryModel? cached))
        {
            return cached;
        }

        if (typeId >= FrostedTypeOffset)
        {
            SceneryModel? plain = ResolveScenery(typeId % FrostedTypeOffset);
            if (plain is null)
            {
                return null;
            }

            SceneryModel wintry = plain with { TexturePrefix = SnowArt.PrefixOf(typeId >= DustedTypeOffset ? SnowLook.Dusted : SnowLook.Frosted) };
            _sceneryCache[typeId] = wintry;
            return wintry;
        }

        if (_objectsById is null || _graphics is null)
        {
            // The tables are not read yet; an answer now must not be remembered as "missing".
            return null;
        }

        SceneryModel? result = null;
        try
        {
            if (_fileSystem is not null
                && _objectsById is not null
                && _graphics is not null
                && _objectsById.TryGetValue(typeId, out GameObject? item)
                && item.GraphicId >= 0
                && item.GraphicId < _graphics.Count)
            {
                GraphicEntry graphic = _graphics[item.GraphicId];
                string modelPath = string.Empty;
                string textureName = string.Empty;
                AnimationRange walk = graphic.Walk;
                AnimationRange idle = graphic.Idle;
                AnimationRange attack = default;
                AnimationRange death = default;
                AnimationRange carryWalk = default;
                AnimationRange chop = default;
                AnimationRange mine = default;
                AnimationRange forage = default;
                AnimationRange hammer = default;
                AnimationRange farm = default;
                AnimationRange swim = default;
                IReadOnlyList<string> attackSounds = Array.Empty<string>();
                int blowFrame = -1;
                IReadOnlyList<string> moveSounds = Array.Empty<string>();
                IReadOnlyList<string> madeSounds = Array.Empty<string>();
                IReadOnlyList<UnitEffect> effects = Array.Empty<UnitEffect>();
                if (graphic.UnitFileName.Length > 0
                    && _fileSystem.TryGetFile($"units/{graphic.UnitFileName}.udf", out GameFile? unitFile))
                {
                    UnitDefinition unit = UnitDefinition.Read(_fileSystem.ReadAllBytes(unitFile));
                    modelPath = $"models/{unit.ModelName}.cem";
                    textureName = unit.TextureName;

                    // The unit definition holds the animations the game uses; the graphics table only has old leftovers.
                    walk = unit.Walk.IsValid ? unit.Walk : walk;
                    idle = unit.Idle.IsValid ? unit.Idle : idle;
                    attack = unit.Attack;
                    death = unit.Death;
                    attackSounds = unit.AttackSounds.ToArray();
                    blowFrame = unit.AttackBlowFrame;
                    moveSounds = unit.MoveSounds.ToArray();
                    madeSounds = unit.MadeSounds.ToArray();
                    if (madeSounds.Count == 0 && KindMadeSound(graphic.UnitFileName) is { } kindSound)
                    {
                        madeSounds = new[] { kindSound };
                    }

                    effects = unit.Effects;
                    if (item.FamilyId == CitizenFamilyId)
                    {
                        carryWalk = unit.CarryWalk;
                        chop = unit.Chop;
                        mine = unit.Mine;
                        forage = unit.Forage;
                        hammer = unit.Build;
                        farm = unit.Farm;
                    }
                    else if (item.SpecialUnitRow > 0)
                    {
                        // Slot 6 is the citizen's farming; the SAS Operative has its swimming stroke there.
                        swim = unit.Farm;
                    }
                }
                else if (graphic.ModelPath.Length > 0)
                {
                    modelPath = graphic.ModelPath + ".cem";
                }

                if (modelPath.Length > 0 && _fileSystem.TryGetFile(modelPath, out GameFile? modelFile))
                {
                    CemModel model = CemModel.Read(_fileSystem.ReadAllBytes(modelFile));
                    result = new SceneryModel(model, item.ModelScale, textureName, item.Name, HerdSpeed(item), walk, idle,
                        item.HitPoints, item.Attack, item.AttackRange, item.LineOfSight, attack, death, item.FamilyId, carryWalk, chop, mine, forage, hammer)
                    {
                        AttackSounds = attackSounds,
                        AttackBlowFrame = blowFrame,
                        MoveSounds = moveSounds,
                        MadeSounds = madeSounds,
                        Effects = effects,
                        ReloadSeconds = item.ReloadSeconds,
                        ProjectileId = item.ProjectileId,
                        Farm = farm,
                        Swim = swim,
                        YieldKind = item.YieldKind,
                        YieldAmount = item.YieldAmount,
                        CarryCapacity = item.CarryCapacity,
                        WorkMilliseconds = item.WorkMilliseconds,
                        FootprintX = item.FootprintX,
                        FootprintY = item.FootprintY,
                        Housing = item.Housing,
                        KeepsOwnerIn = item.KeepsOwnerIn,
                        PopulationCost = item.PopulationCost,
                        Capacity = item.Capacity,
                        HealRate = item.HealRate,
                        ConvertPower = item.ConvertPower,
                        DefaultBehaviour = item.DefaultBehaviour,
                        SetsBehaviour = HasBehaviourButton(item),
                        Magazine = item.ShotsPerAttack,
                        RefillSeconds = item.RefillSeconds,
                        DamageType = item.DamageType,
                        Armour = item.Armour,
                        Flies = item.Flies,
                        FuelSeconds = item.FuelSeconds,
                        ShotsPerAttack = Math.Max(1, item.ShotsPerAttack),
                        ModeChangeId = item.ModeChangeId,
                        AreaEffects = item.AreaEffects,
                        SpecialUnitRow = item.SpecialUnitRow,
                        LifeStealShare = item.LifeStealShare,
                        FinishingShare = item.FinishingShare,
                        SurvivorId = item.SurvivorId,
                        ExplosionId = item.ExplosionId,
                        CrossesWater = item.MovesOnLand && item.MovesOnWater,
                        CrossesCliffs = item.CrossesCliffs,
                        ExplosionDamage = item.ExplosionId > 0 && _objectsById.TryGetValue(item.ExplosionId, out GameObject? bomb) ? bomb.Attack : 0,
                        ExplosionBlast = item.ExplosionId > 0 && _objectsById.TryGetValue(item.ExplosionId, out GameObject? burst) ? burst.BlastRadius : 0f,
                        ExplosionEdgeShare = item.ExplosionId > 0 && _objectsById.TryGetValue(item.ExplosionId, out GameObject? rim) ? rim.BlastEdgeShare : 0f,
                        ExplosionWeaponClass = item.ExplosionId > 0 && _objectsById.TryGetValue(item.ExplosionId, out GameObject? charge) && charge.Attack > 0 ? charge.WeaponClass : -1,
                        PowerMax = item.PowerMax,
                        PowerRecharge = item.PowerRecharge,
                        Acceleration = item.Acceleration,
                        ObjectKind = item.ObjectKind,
                        TurnRate = item.TurnRate,
                        GunTraverse = item.GunTraverse,
                        ModelFile = System.IO.Path.GetFileNameWithoutExtension(modelPath),
                    };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Object type {typeId} could not be loaded: {ex.Message}");
        }

        _sceneryCache[typeId] = result;
        return result;
    }

    /// <summary>
    /// The sound heard when a unit whose file names no "made" sound of its own has been trained:
    /// the install's own sound for its kind, told by the unit file's name (ships "nav_", aircraft
    /// "air_", riders "cav_", foot soldiers "men_" and guns "gun_"). The original stays silent for
    /// these (140 of the 360 trainable units, mostly ships and aircraft); here each gets the sound
    /// of its kind, so that every unit is heard when it is ready. Null for buildings and the rest.
    /// </summary>
    private static string? KindMadeSound(string unitFileName)
    {
        string name = unitFileName.ToLowerInvariant();
        if (name.Contains("dog"))
        {
            return "obj-create dog";
        }

        return name.Length < 4 ? null : name[..4] switch
        {
            "nav_" => "obj-create ship",
            "air_" => "obj-create aircraft",
            "cav_" => "obj-create cavalry",
            "men_" => "obj-create generic",
            "gun_" => name.Contains("tank") ? "obj-create tank" : "obj-create siege",
            _ => null,
        };
    }

    /// <summary>Loads a model by the name of its unit file, for things that are not placed objects (the rally flag).</summary>
    private SceneryModel? ResolveProp(string unitFileName, float scale)
    {
        if (_fileSystem is null || !_fileSystem.TryGetFile($"units/{unitFileName}.udf", out GameFile? unitFile))
        {
            return null;
        }

        try
        {
            UnitDefinition unit = UnitDefinition.Read(_fileSystem.ReadAllBytes(unitFile));
            if (!_fileSystem.TryGetFile($"models/{unit.ModelName}.cem", out GameFile? modelFile))
            {
                return null;
            }

            AnimationRange wave = default;
            if (_graphics is not null)
            {
                foreach (GraphicEntry graphic in _graphics)
                {
                    if (string.Equals(graphic.UnitFileName, unitFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        wave = graphic.Walk;
                        break;
                    }
                }
            }

            CemModel model = CemModel.Read(_fileSystem.ReadAllBytes(modelFile));
            return new SceneryModel(model, scale, unit.TextureName, unitFileName, 0f, wave);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Unit file {unitFileName} could not be loaded: {ex.Message}");
            return null;
        }
    }

    /// <summary>One of the game's effect files by name (no folder or extension); null when the install has none.</summary>
    private EffectDefinition? ReadEffectFile(string effectName)
    {
        if (_fileSystem is null || !_fileSystem.TryGetFile($"effects/{effectName}.edf", out GameFile? effectFile))
        {
            return null;
        }

        try
        {
            return EffectDefinition.Read(_fileSystem.ReadAllBytes(effectFile));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Effect {effectName} could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>The model parts of one of the game's effects, each with its turn; null when the install has no such effect.</summary>
    private IReadOnlyList<(SceneryModel Model, float Turn)>? ResolveEffect(string effectName)
    {
        if (_fileSystem is null || !_fileSystem.TryGetFile($"effects/{effectName}.edf", out GameFile? effectFile))
        {
            return null;
        }

        var parts = new List<(SceneryModel Model, float Turn)>();
        try
        {
            EffectDefinition effect = EffectDefinition.Read(_fileSystem.ReadAllBytes(effectFile));
            var models = new Dictionary<string, CemModel>(StringComparer.OrdinalIgnoreCase);
            foreach (EffectPart part in effect.Parts)
            {
                if (part.ModelName.Length == 0)
                {
                    continue;
                }

                if (!models.TryGetValue(part.ModelName, out CemModel? model))
                {
                    if (!_fileSystem.TryGetFile($"models/{part.ModelName}.cem", out GameFile? modelFile))
                    {
                        continue;
                    }

                    model = CemModel.Read(_fileSystem.ReadAllBytes(modelFile));
                    models[part.ModelName] = model;
                }

                parts.Add((new SceneryModel(model, 1f, part.TextureName, part.ModelName, 0f, default), part.Turn));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Effect {effectName} could not be loaded: {ex.Message}");
            return null;
        }

        return parts;
    }

    /// <summary>A model of the game by name, or null when the install has none or it cannot be read.</summary>
    private CemModel? LoadModelByName(string name)
    {
        if (_fileSystem is null || !_fileSystem.TryGetFile($"models/{name}.cem", out GameFile? file))
        {
            return null;
        }

        try
        {
            return CemModel.Read(_fileSystem.ReadAllBytes(file));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Model {name} could not be loaded: {ex.Message}");
            return null;
        }
    }

    private Image? LoadImageByName(string name)
    {
        if (SnowArt.TryParse(name, out string snowSource, out SnowLook snowLook))
        {
            // A winter picture: made here from the install's own picture of that name.
            return LoadImageByName(snowSource) is { } plain ? SnowArt.Make(plain, snowLook, snowSource) : null;
        }

        if (_fileSystem is null || !_fileSystem.TryGetFile($"textures/{name}.sst", out GameFile? file))
        {
            return null;
        }

        try
        {
            DecodedImage image = SstTexture.Read(_fileSystem.ReadAllBytes(file)).Image;
            return Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Rgba);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            GD.PushWarning($"Texture '{file.Path}' could not be decoded: {ex.Message}");
            return null;
        }
    }

    private Texture2D? LoadTextureByName(string name)
    {
        if (_fileSystem is null || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (_textureCache.TryGetValue(name, out Texture2D? cached))
        {
            return cached;
        }

        // Unpacked ahead on the worker when the match saw it coming; else here and now.
        Image? original = _decodedAhead.TryRemove(name, out Image? ready) ? ready : DecodeTexture(_fileSystem, name);
        Texture2D? result = null;
        if (original is not null)
        {
            ImageTexture texture = ImageTexture.CreateFromImage(original);
            // World textures get an enlarged copy for the HD look (made on this computer from the install).
            HdTextures.Track(name, texture, original);
            result = texture;
        }

        _textureCache[name] = result;
        return result;
    }

    /// <summary>
    /// A texture's picture with its mipmaps, read and unpacked from the install; null when the
    /// install has none of that name. Touches nothing but its arguments, so the decode-ahead
    /// worker can call it too.
    /// </summary>
    private static Image? DecodeTexture(GameFileSystem fileSystem, string name)
    {
        bool winter = SnowArt.TryParse(name, out string source, out SnowLook look);
        foreach (string candidate in new[] { $"textures/{source}.sst", $"textures/{source}.tga", $"models/{source}.tga" })
        {
            if (!fileSystem.TryGetFile(candidate, out GameFile? file))
            {
                continue;
            }

            try
            {
                byte[] data = fileSystem.ReadAllBytes(file);
                DecodedImage image = candidate.EndsWith(".sst", StringComparison.Ordinal)
                    ? SstTexture.Read(data).Image
                    : TgaDecoder.Decode(data);
                Image original = Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rgba8, image.Rgba);
                if (winter)
                {
                    // The winter look of the picture, made on this computer; the HD look enlarges it like any other.
                    original = SnowArt.Make(original, look, source);
                }

                original.GenerateMipmaps();
                return original;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                GD.PushWarning($"Texture '{candidate}' could not be decoded: {ex.Message}");
            }
        }

        return null;
    }

    // Decode-ahead: pictures a match will soon want (what its players can make now) are read and
    // unpacked on a worker thread, so the first building or soldier of a kind does not stop a
    // frame for it (10-15 ms each, for the archive's unpacking and the picture's decoding).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Image?> _decodedAhead = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _aheadQueue = new();
    private readonly HashSet<string> _aheadAsked = new(StringComparer.OrdinalIgnoreCase);
    private int _aheadRunning;
    private int _aheadGeneration;

    /// <summary>Queues pictures to be unpacked on the worker thread (each name once), and starts it when idle.</summary>
    private void DecodeAhead(IEnumerable<string> names)
    {
        if (_fileSystem is null)
        {
            return;
        }

        foreach (string name in names)
        {
            if (!string.IsNullOrWhiteSpace(name) && !_textureCache.ContainsKey(name) && _aheadAsked.Add(name))
            {
                _aheadQueue.Enqueue(name);
            }
        }

        if (!_aheadQueue.IsEmpty && System.Threading.Interlocked.CompareExchange(ref _aheadRunning, 1, 0) == 0)
        {
            GameFileSystem fileSystem = _fileSystem;
            int generation = _aheadGeneration;
            System.Threading.Tasks.Task.Run(() => DecodeQueued(fileSystem, generation));
        }
    }

    /// <summary>The worker: unpacks queued pictures until the queue is empty.</summary>
    private void DecodeQueued(GameFileSystem fileSystem, int generation)
    {
        while (true)
        {
            while (_aheadQueue.TryDequeue(out string? name))
            {
                try
                {
                    Image? image = DecodeTexture(fileSystem, name);
                    if (System.Threading.Volatile.Read(ref _aheadGeneration) == generation)
                    {
                        // (Not one from an install that has been closed since.)
                        _decodedAhead[name] = image;
                    }
                }
                catch (Exception ex)
                {
                    // The install was closed under it, or a picture is broken: the main thread
                    // will try again itself when it needs it.
                    GD.PushWarning($"Texture '{name}' could not be unpacked ahead: {ex.Message}");
                }
            }

            System.Threading.Interlocked.Exchange(ref _aheadRunning, 0);
            if (_aheadQueue.IsEmpty || System.Threading.Interlocked.CompareExchange(ref _aheadRunning, 1, 0) != 0)
            {
                return;
            }
        }
    }

    /// <summary>Forgets pictures unpacked ahead and the names asked for (a new install, or the end of a match).</summary>
    private void ForgetDecodedAhead()
    {
        System.Threading.Interlocked.Increment(ref _aheadGeneration);
        _aheadQueue.Clear();
        _aheadAsked.Clear();
        _decodedAhead.Clear();
    }

    private void ShowObjects(byte[] data)
    {
        IReadOnlyList<GameObject> objects = GameObjectTable.Read(data);
        var families = new Dictionary<int, string>();
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbfamily.dat", out GameFile? familyFile))
        {
            DbTable familyTable = DbTable.Read("dbfamily", _fileSystem.ReadAllBytes(familyFile));
            if (familyTable.HasFixedRecords)
            {
                foreach (DbRecord record in familyTable.Records)
                {
                    families[record.Index] = record.Name;
                }
            }
        }

        string[] titles = { "Id", "Name", "Family", "Hit points", "Attack", "Range", "Sight", "Speed", "Model scale" };
        _tableView.Clear();
        _tableView.Columns = titles.Length;
        for (int c = 0; c < titles.Length; c++)
        {
            _tableView.SetColumnTitle(c, titles[c]);
            _tableView.SetColumnExpand(c, c == 1);
            _tableView.SetColumnCustomMinimumWidth(c, c == 1 ? 320 : c == 2 ? 180 : 90);
        }

        TreeItem root = _tableView.CreateItem();
        foreach (GameObject item in objects)
        {
            TreeItem row = _tableView.CreateItem(root);
            row.SetText(0, item.Id.ToString());
            row.SetText(1, item.Name);
            row.SetText(2, families.TryGetValue(item.FamilyId, out string? family) ? family : item.FamilyId.ToString());
            row.SetText(3, item.HitPoints.ToString());
            row.SetText(4, item.Attack.ToString());
            row.SetText(5, item.AttackRange.ToString("0.##"));
            row.SetText(6, item.LineOfSight.ToString("0.##"));
            row.SetText(7, item.Speed.ToString("0.###"));
            row.SetText(8, item.ModelScale.ToString("0.##"));
        }

        _fileLabel.Text += $"   {objects.Count} units, buildings and objects (mapped fields only)";
        ShowOnly(_tableView);
    }

    private void ShowTechTree(byte[] data)
    {
        IReadOnlyList<TechEntry> entries = TechTreeTable.Read(data);
        LoadSceneryTables();
        var epochNames = new Dictionary<int, string>();
        foreach (TechEntry entry in entries)
        {
            if (entry.IsEpoch && !epochNames.ContainsKey(entry.EpochIndex))
            {
                epochNames[entry.EpochIndex] = entry.Name;
            }
        }

        string[] titles = { "Id", "Name", "Kind", "Epoch", "Wood", "Stone", "Food", "Gold", "Seconds", "Built by" };
        _tableView.Clear();
        _tableView.Columns = titles.Length;
        for (int c = 0; c < titles.Length; c++)
        {
            _tableView.SetColumnTitle(c, titles[c]);
            _tableView.SetColumnExpand(c, c == 1 || c == 9);
            _tableView.SetColumnCustomMinimumWidth(c, c == 1 || c == 9 ? 280 : c == 2 || c == 3 ? 150 : 70);
        }

        TreeItem root = _tableView.CreateItem();
        foreach (TechEntry entry in entries)
        {
            var builders = new List<string>();
            foreach (int objectId in entry.BuiltByObjectIds)
            {
                builders.Add(_objectsById is not null && _objectsById.TryGetValue(objectId, out GameObject? builder)
                    ? builder.Name
                    : objectId.ToString());
            }

            TreeItem row = _tableView.CreateItem(root);
            row.SetText(0, entry.Id.ToString());
            row.SetText(1, entry.Name);
            row.SetText(2, Enum.IsDefined(entry.Kind) ? entry.Kind.ToString() : ((int)entry.Kind).ToString());
            row.SetText(3, epochNames.TryGetValue(entry.EpochIndex, out string? epoch) ? epoch : entry.EpochIndex.ToString());
            row.SetText(4, entry.Wood.ToString());
            row.SetText(5, entry.Stone.ToString());
            row.SetText(6, entry.Food.ToString());
            row.SetText(7, entry.Gold.ToString());
            row.SetText(8, (entry.BuildTimeMilliseconds / 1000f).ToString("0.#"));
            row.SetText(9, string.Join(", ", builders));
        }

        _fileLabel.Text += $"   {entries.Count} tech tree entries in {epochNames.Count} epochs (mapped fields only)";
        ShowOnly(_tableView);
    }

    private void ShowTable(GameFile file, byte[] data)
    {
        if (Path.GetFileNameWithoutExtension(file.Path).Equals("dbtechtree", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                ShowTechTree(data);
                return;
            }
            catch (InvalidDataException ex)
            {
                GD.PushWarning($"Tech tree could not be read as typed data: {ex.Message}");
            }
        }

        if (Path.GetFileNameWithoutExtension(file.Path).Equals("dbobjects", StringComparison.OrdinalIgnoreCase)
            && data.Length >= 4 && (data.Length - 4) % GameObjectTable.RecordSize == 0)
        {
            ShowObjects(data);
            return;
        }

        DbTable table = DbTable.Read(Path.GetFileNameWithoutExtension(file.Path), data);
        if (!table.HasFixedRecords)
        {
            _fileLabel.Text += $"   {table.RecordCount} records of varying size (shown as raw bytes)";
            ShowText(data);
            return;
        }

        // Records start with a 100-byte name when they are large enough to hold one.
        int valueStart = table.RecordSize > DbTable.NameFieldSize ? DbTable.NameFieldSize : 0;
        int valueCount = Math.Min(MaxTableValueColumns, (table.RecordSize - valueStart) / 4);

        _tableView.Clear();
        _tableView.Columns = 2 + valueCount;
        _tableView.SetColumnTitle(0, "#");
        _tableView.SetColumnTitle(1, "Name");
        _tableView.SetColumnExpand(0, false);
        _tableView.SetColumnCustomMinimumWidth(0, 60);
        _tableView.SetColumnCustomMinimumWidth(1, 260);
        for (int c = 0; c < valueCount; c++)
        {
            _tableView.SetColumnTitle(2 + c, $"+{valueStart + (c * 4)}");
            _tableView.SetColumnCustomMinimumWidth(2 + c, 90);
        }

        TreeItem root = _tableView.CreateItem();
        int shown = 0;
        foreach (DbRecord record in table.Records)
        {
            if (shown >= MaxTableRows)
            {
                break;
            }

            string name = valueStart > 0 ? record.Name : string.Empty;
            TreeItem row = _tableView.CreateItem(root);
            row.SetText(0, record.Index.ToString());
            row.SetText(1, name);
            for (int c = 0; c < valueCount; c++)
            {
                row.SetText(2 + c, FormatValue(record, valueStart + (c * 4)));
            }

            shown++;
        }

        _fileLabel.Text +=
            $"   {table.RecordCount} records of {table.RecordSize} bytes. Columns are raw 4-byte values by offset; " +
            "field meanings are not mapped yet.";
        ShowOnly(_tableView);
    }

    private static string FormatValue(DbRecord record, int offset)
    {
        int integer = record.GetInt32(offset);
        if (integer is > -100000 and < 100000)
        {
            return integer.ToString();
        }

        float single = record.GetSingle(offset);
        float magnitude = Math.Abs(single);
        return float.IsFinite(single) && magnitude is > 0.0001f and < 1000000f
            ? single.ToString("0.####")
            : $"0x{integer:X8}";
    }

    private void ShowText(byte[] data)
    {
        int length = Math.Min(data.Length, MaxTextPreviewBytes);
        int printable = 0;
        for (int i = 0; i < length; i++)
        {
            byte value = data[i];
            if (value is 9 or 10 or 13 || (value >= 32 && value < 127))
            {
                printable++;
            }
        }

        bool looksLikeText = length > 0 && printable >= length * 0.92;
        var builder = new StringBuilder();
        if (looksLikeText)
        {
            builder.Append(Encoding.Latin1.GetString(data, 0, length));
        }
        else
        {
            int dumpLength = Math.Min(length, 16 * 1024);
            for (int offset = 0; offset < dumpLength; offset += 16)
            {
                builder.Append(offset.ToString("X6")).Append("  ");
                int rowLength = Math.Min(16, dumpLength - offset);
                for (int i = 0; i < 16; i++)
                {
                    builder.Append(i < rowLength ? data[offset + i].ToString("X2") : "  ").Append(' ');
                }

                builder.Append(' ');
                for (int i = 0; i < rowLength; i++)
                {
                    byte value = data[offset + i];
                    builder.Append(value >= 32 && value < 127 ? (char)value : '.');
                }

                builder.Append('\n');
            }

            length = dumpLength;
        }

        if (length < data.Length)
        {
            builder.Append($"\n... first {length:N0} of {data.Length:N0} bytes shown ...");
        }

        _textView.Text = builder.ToString();
        ShowOnly(_textView);
    }

    private void ShowMessage(string text)
    {
        _messageLabel.Text = text;
        ShowOnly(_messageLabel);
    }

    private void ShowOnly(Control visible)
    {
        foreach (Control control in new Control[] { _messageLabel, _texturePanel, _modelView, _terrainView, _textView, _tableView, _audioPanel })
        {
            control.Visible = control == visible;
        }
    }

    private static string? LoadSavedPath()
    {
        var config = new ConfigFile();
        return config.Load(SettingsPath) == Error.Ok ? config.GetValue("game", "path", string.Empty).AsString() : null;
    }

    private static void SavePath(string path)
    {
        var config = new ConfigFile();
        config.Load(SettingsPath);
        config.SetValue("game", "path", path);
        config.Save(SettingsPath);
    }

    /// <summary>
    /// For the checks: presses keys as the player does, such as "Ctrl+Shift+B" (the modifiers held,
    /// then the key by Godot's name), sending the press and the release through the window's input.
    /// </summary>
    private static void PressKeysForCheck(string keys)
    {
        if (keys.StartsWith("Click:", StringComparison.Ordinal) && keys["Click:".Length..].Split(',') is [string clickX, string clickY]
            && float.TryParse(clickX, NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
            && float.TryParse(clickY, NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
        {
            // A left click at a place of the window, in pixels.
            var at = new Vector2(x, y);
            Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });
            foreach (bool down in new[] { true, false })
            {
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down, Position = at, GlobalPosition = at });
            }

            return;
        }

        if (keys.StartsWith("Text:", StringComparison.Ordinal))
        {
            // Words typed letter by letter, as a keyboard sends them to the box being typed in.
            foreach (char letter in keys["Text:".Length..])
            {
                foreach (bool down in new[] { true, false })
                {
                    Input.ParseInputEvent(new InputEventKey { Unicode = letter, Pressed = down });
                }
            }

            return;
        }

        string[] parts = keys.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return;
        }

        Key key = OS.FindKeycodeFromString(parts[^1]);
        if (key == Key.None && parts[^1] == ",")
        {
            key = Key.Comma;
        }

        bool Has(string name) => Array.Exists(parts, part => part.Equals(name, StringComparison.OrdinalIgnoreCase));
        bool control = Has("Ctrl");
        bool shift = Has("Shift");
        bool alt = Has("Alt");
        var held = new List<Key>();
        held.AddRange(control ? new[] { Key.Ctrl } : Array.Empty<Key>());
        held.AddRange(shift ? new[] { Key.Shift } : Array.Empty<Key>());
        held.AddRange(alt ? new[] { Key.Alt } : Array.Empty<Key>());

        // The keys held go down first and come up last, so the game sees them held as the key is pressed.
        foreach (Key modifier in held)
        {
            Input.ParseInputEvent(new InputEventKey { Keycode = modifier, PhysicalKeycode = modifier, Pressed = true });
        }

        foreach (bool pressed in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventKey
            {
                Keycode = key,
                PhysicalKeycode = key,
                Pressed = pressed,
                CtrlPressed = control,
                ShiftPressed = shift,
                AltPressed = alt,
            });
        }

        // The keys held are let go a frame later, after the press has been handled.
        Callable.From(() =>
        {
            foreach (Key modifier in held)
            {
                Input.ParseInputEvent(new InputEventKey { Keycode = modifier, PhysicalKeycode = modifier, Pressed = false });
            }
        }).CallDeferred();
    }

    /// <summary>For the settings checks: the sound bus's level now and the Test Sound Volume button's last sound, while the settings screen is or was open.</summary>
    private static string VolumeForCheck(SettingsMenu? settings)
    {
        if (settings is null)
        {
            return string.Empty;
        }

        int bus = AudioServer.GetBusIndex(GameSettings.SoundBus);
        string level = bus < 0 ? "no sound bus" : AudioServer.IsBusMute(bus) ? "sounds muted" : $"sounds at {Mathf.DbToLinear(AudioServer.GetBusVolumeDb(bus)) * 10f:0.#} of 10";
        return $" ({level}{(settings.LastTestSound >= 0 ? $", test sound {settings.LastTestSound}" : string.Empty)})";
    }

    private static string? GetArgument(string prefix)
    {
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return argument[prefix.Length..];
            }
        }

        return null;
    }

    /// <summary>
    /// Automated check used for testing: <c>-- --select=&lt;virtual path&gt; --screenshot=&lt;png path&gt;</c>
    /// opens one file (<c>--focus=column,row,distance[,yaw,pitch]</c> or <c>--focus-player=index,distance</c> places the map camera;
    /// <c>--play-test=player,column,row</c> starts the play test and orders that player's units to a tile;
    /// <c>--skirmish=tiles,players,map number</c> starts a skirmish match and <c>--menu</c> shows the main menu;
    /// <c>--play-gather</c> sends every citizen to the nearest resource;
    /// <c>--play-follow=name text,distance</c> keeps the camera on one of its units), saves a picture of the window and quits.
    /// </summary>
    /// <summary>
    /// Automated checks: <c>--rules=start:8,end:8,pop:200,variant:1,deathmatch,reveal,lock,wonders,record,teams:1;1;2,biome:mixed</c>
    /// sets the lobby's match settings for a <c>--skirmish</c> match.
    /// </summary>
    private void ApplyRulesArgument()
    {
        string? text = GetArgument("--rules=");
        if (text is null)
        {
            return;
        }

        var rules = new OpenEDMW.Sim.MatchRules();
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = part.Split(':');
            int Value() => pair.Length > 1 && int.TryParse(pair[1], out int number) ? number : 0;
            rules = pair[0] switch
            {
                "start" => rules with { StartEpoch = Value() },
                "end" => rules with { EndEpoch = Value() },
                "pop" => rules with { PopulationLimit = Value() },
                "variant" => rules with { Variant = (OpenEDMW.Sim.GameVariant)Value() },
                "deathmatch" => rules with { Deathmatch = true },
                "reveal" => rules with { RevealMap = true },
                "lock" => rules with { LockTeams = true },
                "wonders" => rules with { WondersForVictory = true },
                "day" => rules with { DayCycleMinutes = Value() },
                "biome" when pair.Length > 1 && Enum.TryParse(pair[1], ignoreCase: true, out MapBiome biome) => rules with { Biome = biome },
                "teams" when pair.Length > 1 => rules with { Teams = Array.ConvertAll(pair[1].Split(';'), team => int.TryParse(team, out int number) ? number : 0) },
                _ => rules,
            };
            if (pair[0] == "record")
            {
                _terrainView.RecordTo = TerrainView.NewRecordingPath();
            }
        }

        _terrainView.Rules = rules;
    }

    /// <summary>
    /// Drives the Customize Hotkeys screen for an automated check, one step after another, and
    /// prints the set on show after each: "tab:10" (a nation), "group:5", "pick:Longbowman",
    /// "key:Shift+F4" (a key press), "answer:0" (the question's first answer), "reset", "apply",
    /// "ok" (keeps the keys and closes) and "cancel".
    /// </summary>
    private void RunHotkeyScript(HotkeyMenu screen, string script)
    {
        if (_originalMenu is null)
        {
            return;
        }

        foreach (string step in script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = step.IndexOf(':');
            string verb = colon < 0 ? step : step[..colon];
            string value = colon < 0 ? string.Empty : step[(colon + 1)..];
            switch (verb)
            {
                case "tab" when int.TryParse(value, out int nation):
                    screen.ShowNation(nation);
                    _originalMenu.ShowForm(HotkeyMenu.FormName, screen);
                    break;
                case "group" when int.TryParse(value, out int group):
                    screen.PickGroup(group);
                    break;
                case "pick":
                    if (!screen.PickCommand(value))
                    {
                        GD.Print($"Hotkey check: no command '{value}' in the set on show");
                    }

                    break;
                case "key":
                    screen.KeyPressed(KeyEventFor(value));
                    break;
                case "answer" when int.TryParse(value, out int answer):
                    _originalMenu.AnswerQuestion(answer);
                    break;
                case "reset":
                    screen.AskReset();
                    break;
                case "apply":
                    UseHotkeys(screen.Edited);
                    break;
                case "ok":
                    UseHotkeys(screen.Edited);
                    _menuHotkeys = null;
                    _originalMenu.ShowForm("Main Menu Screen");
                    break;
                case "cancel":
                    _menuHotkeys = null;
                    _originalMenu.ShowForm("Main Menu Screen");
                    break;
                default:
                    GD.Print($"Hotkey check: step '{step}' not understood");
                    continue;
            }

            string question = _originalMenu.QuestionText is { } asked ? $" | asks: {asked.Replace('\n', ' ')}" : string.Empty;
            GD.Print($"Hotkey check: {step} -> {screen.Describe()}{question}");
        }
    }

    /// <summary>A key press such as "Shift+F4" or "S", as the keyboard sends it.</summary>
    private static InputEventKey KeyEventFor(string text)
    {
        var key = new InputEventKey { Pressed = true };
        foreach (string part in text.Split('+'))
        {
            switch (part.ToLowerInvariant())
            {
                case "shift":
                    key.ShiftPressed = true;
                    break;
                case "ctrl":
                    key.CtrlPressed = true;
                    break;
                case "alt":
                    key.AltPressed = true;
                    break;
                default:
                    Key code = part == "," ? Key.Comma : OS.FindKeycodeFromString(part);
                    key.Keycode = code;
                    key.PhysicalKeycode = code;
                    break;
            }
        }

        return key;
    }

    private async void RunAutomationIfRequested()
    {
        string? select = GetArgument("--select=");
        string? screenshot = GetArgument("--screenshot=");
        if (int.TryParse(GetArgument("--model-detail="), out int modelDetail))
        {
            ModelView.Detail = Math.Clamp(modelDetail, 0, HdOptions.MaxModelDetail);
            if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--wireframe"))
            {
                RenderingServer.SetDebugGenerateWireframes(true);
                GetViewport().DebugDraw = Viewport.DebugDrawEnum.Wireframe;
            }
        }

        ApplyRulesArgument();
        _terrainView.PrintChecksums = Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--checksums");
        _terrainView.DriftLogTick = int.TryParse(GetArgument("--drift-log-at="), out int driftLogTick) ? Math.Max(0, driftLogTick) : 0;
        string? replay = GetArgument("--replay=");
        if (replay is not null)
        {
            if (replay.Length == 0)
            {
                var list = new RecordingList(_ => null);
                replay = list.SelectedPath ?? string.Empty;
            }

            GD.Print(PlayRecordedGame(replay) ? $"Replay check: playing {replay}" : $"Replay check: cannot play '{replay}'");
        }

        _sounds.LogPlays = Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--sound-log");
        _terrainView.EconomyReportEvery = int.TryParse(GetArgument("--economy-report="), out int economyEvery) ? economyEvery : 0;
        _terrainView.Profiling = Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--profile");
        _terrainView.Spectate = Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--spectate");
        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--action"))
        {
            _terrainView.Rules = _terrainView.Rules with { Variant = GameVariant.Action };
        }

        string[] skirmish = (GetArgument("--skirmish=") ?? string.Empty).Split(',');
        SkirmishMapType skirmishType = SkirmishMapType.Plains;
        bool skirmishRequested = skirmish.Length is 3 or 4
            && int.TryParse(skirmish[0], out int skirmishTiles)
            && int.TryParse(skirmish[1], out int skirmishPlayers)
            && int.TryParse(skirmish[2], out int skirmishSeed)
            && (skirmish.Length == 3 || Enum.TryParse(skirmish[3], ignoreCase: true, out skirmishType))
            && StartSkirmish(
                (GetArgument("--globe") is not null) ? SkirmishMap.GlobeSide(skirmishTiles) : skirmishTiles,
                skirmishPlayers,
                skirmishSeed,
                skirmishType,
                null,
                TestNations(),
                globe: (GetArgument("--globe") is not null));
        if (skirmishRequested && GetArgument("--second-skirmish=") is { } second)
        {
            // Check of leaving a match and starting another: tiles,players,seed,type,seconds[,globe][,xN].
            // With xN it leaves and starts again N times, each after the same seconds (memory kept
            // from match to match shows in --profile's memory figures at the start of each).
            string[] next = second.Split(',');
            if (next.Length >= 5 && int.TryParse(next[0], out int nextTiles) && int.TryParse(next[1], out int nextPlayers)
                && int.TryParse(next[2], out int nextSeed) && Enum.TryParse(next[3], ignoreCase: true, out SkirmishMapType nextType)
                && double.TryParse(next[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double after))
            {
                bool nextGlobe = Array.IndexOf(next, "globe", 5) >= 0;
                int times = 1;
                foreach (string extra in next[5..])
                {
                    if (extra.StartsWith('x') && int.TryParse(extra[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                    {
                        times = Math.Max(1, count);
                    }
                }

                int started = 0;
                void StartAgainLater()
                {
                    GetTree().CreateTimer(after).Timeout += () =>
                    {
                        LeaveMultiplayer();
                        ShowMenu();
                        _originalMenu?.ShowForm("Main Menu Screen");
                        started++;
                        GD.Print($"Second skirmish{(times > 1 ? $" ({started} of {times})" : string.Empty)}: {StartSkirmish(nextGlobe ? SkirmishMap.GlobeSide(nextTiles) : nextTiles, nextPlayers, nextSeed, nextType, null, TestNations(), globe: nextGlobe)}");
                        if (started < times)
                        {
                            StartAgainLater();
                        }
                    };
                }

                StartAgainLater();
            }
        }

        if (select is null && screenshot is null && !skirmishRequested)
        {
            return;
        }

        if (select is not null && _fileSystem is not null && _fileSystem.TryGetFile(select, out GameFile? file))
        {
            ShowFile(file);
        }
        else if (select is not null)
        {
            GD.PrintErr($"File not found: {select}");
        }

        string[] focus = (GetArgument("--focus=") ?? string.Empty).Split(',');
        if (focus.Length >= 3
            && float.TryParse(focus[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float focusColumn)
            && float.TryParse(focus[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float focusRow)
            && float.TryParse(focus[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float focusDistance))
        {
            float? focusYaw = focus.Length > 3 && float.TryParse(focus[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float yawValue) ? yawValue : null;
            float? focusPitch = focus.Length > 4 && float.TryParse(focus[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float pitchValue) ? pitchValue : null;
            _terrainView.FocusOn(focusColumn, focusRow, focusDistance, focusYaw, focusPitch);
        }

        // Check option: --focus-object=name text,distance looks at the first map object of that name.
        string[] focusObject = (GetArgument("--focus-object=") ?? string.Empty).Split(',');
        if (focusObject.Length == 2 && float.TryParse(focusObject[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float objectDistance)
            && !_terrainView.FocusOnObject(focusObject[0], objectDistance))
        {
            GD.PushWarning($"--focus-object: nothing named '{focusObject[0]}' is on the map");
        }

        string[] focusPlayer = (GetArgument("--focus-player=") ?? string.Empty).Split(',');
        if (focusPlayer.Length == 2
            && int.TryParse(focusPlayer[0], out int focusIndex)
            && float.TryParse(focusPlayer[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float playerDistance)
            && !_terrainView.FocusOnPlayer(focusIndex, playerDistance))
        {
            GD.PrintErr($"Player {focusIndex} has no units on this map");
        }

        // --arrows=column,row,share: the move marker at a tile, held at a share of its play time.
        string[] arrows = (GetArgument("--arrows=") ?? string.Empty).Split(',');
        if (arrows.Length == 3
            && float.TryParse(arrows[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float arrowColumn)
            && float.TryParse(arrows[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float arrowRow)
            && double.TryParse(arrows[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double arrowShare))
        {
            _terrainView.HeldArrowShare = arrowShare;
            _terrainView.ShowMoveArrowsForCheck(arrowColumn, arrowRow);
        }

        string[] playTest = (GetArgument("--play-test=") ?? string.Empty).Split(',');
        if (playTest.Length == 3
            && int.TryParse(playTest[0], out int playPlayer)
            && float.TryParse(playTest[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float playColumn)
            && float.TryParse(playTest[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float playRow))
        {
            GD.Print(_terrainView.RunPlayTest(playPlayer, playColumn, playRow));
        }

        string[] ships = (GetArgument("--hd-ships=") ?? string.Empty).Split(',');
        if (ships.Length >= 2 && int.TryParse(ships[0], out int shipCount)
            && float.TryParse(ships[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float shipView))
        {
            GD.Print(_terrainView.RunShipTest(shipCount, shipView));
        }

        // "--play-train=N" trains N at the first town centre; "--play-train=N,Barracks" at the first finished Barracks.
        string[] trainTest = (GetArgument("--play-train=") ?? string.Empty).Split(',', 2);
        if (int.TryParse(trainTest[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int trainCount))
        {
            GD.Print(_terrainView.RunTrainTest(1, trainCount, trainTest.Length > 1 ? trainTest[1] : null));
        }

        string[] fight = (GetArgument("--play-fight=") ?? string.Empty).Split(',');
        if (fight.Length >= 3 && int.TryParse(fight[0], out int fightFirst) && int.TryParse(fight[1], out int fightSecond) && int.TryParse(fight[2], out int fightCount))
        {
            GD.Print(_terrainView.RunFightTest(fightFirst, fightSecond, fightCount, fight.Length > 3 ? fight[3] : string.Empty));
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--game-menu"))
        {
            OpenGameMenu();
            foreach (string press in (GetArgument("--game-menu-press=") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                // Buttons of the in-game windows by name, one after another; "Name=N" moves a slider.
                if (press.Split('=') is [string sliderName, string sliderValue] && int.TryParse(sliderValue, out int value))
                {
                    bool slid = _gameMenu?.SlideForCheck(sliderName, value) == true;
                    GD.Print($"Game menu check: {sliderName} {(slid ? $"moved to {value}" : "not on show")}{VolumeForCheck(_settings)}");
                    continue;
                }

                SettingsMenu? settingsBefore = _settings;
                bool pressed = _gameMenu?.PressForCheck(press) == true;
                GD.Print($"Game menu check: {press} {(pressed ? "pressed" : "not on show")}, now {_gameMenu?.Form?.Name ?? "no window"}{(_gameMenu?.Visible == true ? string.Empty : " (closed)")}{VolumeForCheck(settingsBefore)}");
            }
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--diplomacy"))
        {
            OpenDiplomacy();
        }

        if (GetArgument("--mouse-at=")?.Split(',') is [string mouseX, string mouseY]
            && float.TryParse(mouseX, System.Globalization.CultureInfo.InvariantCulture, out float warpX)
            && float.TryParse(mouseY, System.Globalization.CultureInfo.InvariantCulture, out float warpY))
        {
            // For checks of what follows the mouse.
            Input.WarpMouse(new Vector2(warpX, warpY));
        }

        if (double.TryParse(GetArgument("--play-rate="), System.Globalization.CultureInfo.InvariantCulture, out double rate) && rate > 0)
        {
            _terrainView.CheckRate = rate;
        }

        if (GetArgument("--rate-at=")?.Split(',') is [string laterTick, string laterRate]
            && int.TryParse(laterTick, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rateTick)
            && double.TryParse(laterRate, NumberStyles.Float, CultureInfo.InvariantCulture, out double later) && later > 0)
        {
            // tick,rate: the play rate changes to rate at that tick (late-match checks at normal speed).
            _terrainView.LaterRateTick = rateTick;
            _terrainView.LaterCheckRate = later;
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--nation-choice"))
        {
            GD.Print(_terrainView.RunNationChoiceTest());
            if (GetArgument("--nation-choice-press=") is { Length: > 0 } nationPress)
            {
                // Once the window is laid out: a click "outside" or "inside" it, or a press of its control of that name.
                GetTree().CreateTimer(0.5).Timeout += () => PressNationChoiceForCheck(nationPress);
            }
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--no-fog"))
        {
            _terrainView.ShowFog = false;
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--fog-test"))
        {
            GetTree().CreateTimer(1.5).Timeout += () => GD.Print(_terrainView.RunFogTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--plot-preview"))
        {
            // The camera needs a moment before the ground can be picked under the view.
            GetTree().CreateTimer(1.5).Timeout += () => GD.Print(_terrainView.RunPlotPreviewTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-build") || GetArgument("--play-build=") is not null)
        {
            GD.Print(_terrainView.RunBuildTest(1, GetArgument("--play-build=")));
        }

        bool wallTest = Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-wall");
        if (wallTest)
        {
            GD.Print(_terrainView.RunWallTest(1, float.TryParse(GetArgument("--wall-view="), NumberStyles.Float, CultureInfo.InvariantCulture, out float wallView) ? wallView : 22f, GetArgument("--wall-focus=")));
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-research"))
        {
            string[] start = (GetArgument("--play-epoch=") ?? string.Empty).Split(',');
            GD.Print(_terrainView.RunResearchTest(1, int.TryParse(start[0], out int epoch) ? epoch : 0, start.Length > 1 ? start[1] : null));
        }

        string[] moveBuilding = (GetArgument("--play-move-building=") ?? string.Empty).Split(',');
        if (moveBuilding.Length is 2 or 3
            && float.TryParse(moveBuilding[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float moveX)
            && float.TryParse(moveBuilding[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float moveY))
        {
            GD.Print(_terrainView.RunMoveBuildingTest(moveX, moveY, moveBuilding.Length == 3 ? moveBuilding[2] : null));
        }

        if (GetArgument("--play-missile=") is { } missilePlayer)
        {
            GD.Print(_terrainView.RunMissileTest(int.TryParse(missilePlayer, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rocketPlayer) ? rocketPlayer : 0));
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--gooch"))
        {
            OnChatCommand("gooch");
        }

        if (GetArgument("--herd-press=") is { } herdPress)
        {
            // name[,seconds]: presses a bar button of the selected unit after that long (default 5 s).
            string[] press = herdPress.Split(',');
            double wait = press.Length > 1 && double.TryParse(press[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : 5.0;
            GetTree().CreateTimer(wait).Timeout += () => GD.Print(_terrainView.PressHudButtonNamed(press[0]));
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-air"))
        {
            GD.Print(_terrainView.RunAirTest());
            GetTree().CreateTimer(GetArgument("--air-report=") is { } report && double.TryParse(report, NumberStyles.Float, CultureInfo.InvariantCulture, out double after) ? after : 30.0)
                .Timeout += () => GD.Print(_terrainView.AirTestSummary());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-fishing"))
        {
            GD.Print(_terrainView.RunFishingTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-garrison"))
        {
            GD.Print(_terrainView.RunGarrisonTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-pillbox"))
        {
            GD.Print(_terrainView.RunPillboxTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-tribute"))
        {
            GD.Print(_terrainView.RunTributeTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-formation"))
        {
            GD.Print(_terrainView.RunFormationTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-swim"))
        {
            GD.Print(_terrainView.RunSwimTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-enigma") || GetArgument("--play-enigma=") is not null)
        {
            GD.Print(_terrainView.RunEnigmaTest(GetArgument("--play-enigma=") == "economy"));
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-trap"))
        {
            // The camera needs a moment before the ground can be picked under the view.
            GetTree().CreateTimer(1.5).Timeout += () => GD.Print(_terrainView.RunTrapTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-prospect"))
        {
            GetTree().CreateTimer(1.5).Timeout += () => GD.Print(_terrainView.RunProspectGhostTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-carrier"))
        {
            GD.Print(_terrainView.RunCarrierTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-leftovers"))
        {
            GD.Print(_terrainView.RunLeftoverTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-climb"))
        {
            GD.Print(_terrainView.RunClimbTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-abilities"))
        {
            GD.Print(_terrainView.RunAbilityTest());
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-naval"))
        {
            GD.Print(_terrainView.RunNavalTest(int.TryParse(GetArgument("--play-epoch="), out int navalEpoch) ? navalEpoch : 0));
            GetTree().CreateTimer(GetArgument("--naval-report=") is { } report && double.TryParse(report, NumberStyles.Float, CultureInfo.InvariantCulture, out double after) ? after : 60.0)
                .Timeout += () => GD.Print(_terrainView.NavalTestSummary());
        }

        if (GetArgument("--play-tech=") is { Length: > 0 } techBuilding)
        {
            GD.Print(_terrainView.RunTechTest(techBuilding, int.TryParse(GetArgument("--play-epoch="), out int techEpoch) ? techEpoch : 0));
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-rally"))
        {
            GD.Print(_terrainView.RunRallyTest(1));
        }

        bool gatherTest = Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--play-gather");
        if (gatherTest)
        {
            GD.Print(_terrainView.RunGatherTest());
        }

        string[] follow = (GetArgument("--play-follow=") ?? string.Empty).Split(',');
        if (follow.Length == 2 && float.TryParse(follow[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float followDistance))
        {
            GD.Print(_terrainView.FollowUnit(follow[0], followDistance));
        }

        if (int.TryParse(GetArgument("--model-frame="), out int modelFrame))
        {
            _modelView.ShowFrame(modelFrame);
        }

        string? frameText = GetArgument("--frames=");
        int frames = int.TryParse(frameText, out int parsed) ? parsed : 20;
        string[] blast = (GetArgument("--hd-blast=") ?? string.Empty).Split(',');
        string[] effectTest = (GetArgument("--play-effect=") ?? string.Empty).Split(',');
        int burstEvery = int.TryParse(GetArgument("--burst-every="), out int every) ? every : 0;
        // "--render-stats=N" prints what the renderer drew every N frames (objects, triangles, draw calls).
        int statsEvery = int.TryParse(GetArgument("--render-stats="), out int statsGap) ? statsGap : 0;
        // "--hd-toggle-at=frame[,frame...]" presses F2 at those frames and reports the longest frame after each.
        var toggleAt = new HashSet<int>();
        foreach (string part in (GetArgument("--hd-toggle-at=") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, out int at))
            {
                toggleAt.Add(at);
            }
        }

        // "--post-game=frame[,page[,graph]]" leaves the match for the Post Game Statistics at that
        // frame, on a page (1 Summary ... 7 Miscellaneous) and a timeline graph (0 the population);
        // "--post-game=frame,cycle" then shows each page in turn, ten frames apart (5 frames after
        // each tenth, for "--burst-every=10" pictures), then the timeline's next graphs.
        string[] postGame = (GetArgument("--post-game=") ?? string.Empty).Split(',');
        int postGameAt = postGame.Length >= 1 && int.TryParse(postGame[0], out int leaveAt) ? leaveAt : -1;
        bool postGameCycle = postGame.Length > 1 && postGame[1] == "cycle";

        // "--pause-at=frame" pauses the match there as the menu's Pause button does ("GAME PAUSED");
        // "--resign-at=frame" resigns there as the menu's Resign button does.
        int pauseAt = int.TryParse(GetArgument("--pause-at="), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pausing) ? pausing : -1;
        int resignAt = int.TryParse(GetArgument("--resign-at="), NumberStyles.Integer, CultureInfo.InvariantCulture, out int resigning) ? resigning : -1;

        // "--playback-press=name[:value]@frame;..." uses a playback control at a frame, as a click
        // on it does (toggle, restart, pause, slow, play, fast, fog, loop, player:N), or answers
        // the question on show (answer:0 for the first answer).
        var playbackPresses = new List<(int Frame, string Name, int Value)>();
        foreach (string part in (GetArgument("--playback-press=") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] at = part.Split('@');
            string[] named = at[0].Split(':');
            if (at.Length == 2 && int.TryParse(at[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pressFrame))
            {
                playbackPresses.Add((pressFrame, named[0], named.Length > 1 && int.TryParse(named[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0));
            }
        }

        // "--key-press=Ctrl+B@20;H@40;Shift+Tab@60;..." presses keys over the match at those frames,
        // as the player does (Godot's key names: B, Tab, Comma, Home, Space, F3...), and prints what
        // they did.
        var keyPresses = new List<(int Frame, string Keys)>();
        foreach (string part in (GetArgument("--key-press=") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int split = part.LastIndexOf('@');
            if (split > 0 && int.TryParse(part[(split + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int keyFrame))
            {
                keyPresses.Add((keyFrame, part[..split]));
            }
        }

        var frameWatch = new System.Diagnostics.Stopwatch();
        double longest = 0;
        double usual = 0;
        int toggledAt = -1;
        for (int i = 0; i < frames; i++)
        {
            if (toggledAt >= 0)
            {
                longest = Math.Max(longest, frameWatch.Elapsed.TotalMilliseconds);
                if (i == toggledAt + 45 || i == frames - 1)
                {
                    GD.Print($"HD switch at frame {toggledAt} to {(GameSettings.Hd ? "HD" : "original")}: longest frame {longest:0} ms (usual {usual:0} ms)");
                    toggledAt = -1;
                }
            }
            else if (frameWatch.IsRunning)
            {
                usual = (usual * 0.8) + (frameWatch.Elapsed.TotalMilliseconds * 0.2);
            }

            frameWatch.Restart();
            if (toggleAt.Contains(i))
            {
                GameSettings.ToggleHd(keep: false);
                toggledAt = i;
                longest = 0;
            }

            if (blast.Length >= 3 && i == Math.Max(0, frames - (blast.Length > 3 && int.TryParse(blast[3], out int before) ? before : 15))
                && float.TryParse(blast[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float blastColumn)
                && float.TryParse(blast[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float blastRow)
                && float.TryParse(blast[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float blastSize))
            {
                _terrainView.TestExplosion(blastColumn, blastRow, blastSize);
            }

            if (effectTest.Length >= 4 && i == Math.Max(0, frames - (effectTest.Length > 4 && int.TryParse(effectTest[4], out int effectBefore) ? effectBefore : 15))
                && float.TryParse(effectTest[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float effectColumn)
                && float.TryParse(effectTest[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float effectRow)
                && float.TryParse(effectTest[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float effectScale))
            {
                float effectDistance = effectTest.Length > 5 && float.TryParse(effectTest[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float d) ? d : 30f;
                GD.Print(_terrainView.TestEffect(effectTest[0], effectColumn, effectRow, effectScale, effectDistance));
            }

            if (i == pauseAt)
            {
                PausedHere = true;
                _terrainView.Paused = true;
            }

            if (i == resignAt)
            {
                _terrainView.Resign();
            }

            foreach ((int keyFrame, string keys) in keyPresses)
            {
                if (keyFrame == i)
                {
                    if (keys.StartsWith("Radio:", StringComparison.Ordinal))
                    {
                        // A click on one of the chat box's radio buttons, by its control's name.
                        _chatMenu?.SlideForCheck(keys["Radio:".Length..], 1);
                    }
                    else if (keys.StartsWith("Menu:", StringComparison.Ordinal) && keys["Menu:".Length..].Split('=') is [string boxName, string boxValue]
                        && int.TryParse(boxValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ticked))
                    {
                        // A box, slider or drop-down of the in-game window on show or, in the menus, of the form on show, set as a click does.
                        if (_gameMenu?.Visible == true)
                        {
                            _gameMenu.SlideForCheck(boxName, ticked);
                        }
                        else if (_menu.Visible)
                        {
                            _originalMenu?.SlideForCheck(boxName, ticked);
                        }
                    }
                    else if (keys.StartsWith("Answer:", StringComparison.Ordinal) && int.TryParse(keys["Answer:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int answer))
                    {
                        // An answer of the question over the menus or over the match, by its place in the row (0 first).
                        if (_originalMenu?.Asking != true && _hud?.Asking == true)
                        {
                            string overMatch = _hud.QuestionText?.Replace('\n', ' ') ?? "no question";
                            GD.Print($"Answer check: frame {i}, '{overMatch}', answer {answer}: {_hud.Answer(answer)}");
                            continue;
                        }

                        string asked = _originalMenu?.QuestionText?.Replace('\n', ' ') ?? "no question";
                        GD.Print($"Answer check: frame {i}, '{asked}', answer {answer}: {_originalMenu?.AnswerQuestion(answer) == true}");
                        continue;
                    }
                    else if (keys.StartsWith("Press:", StringComparison.Ordinal))
                    {
                        // A button of the in-game window on show or, in the menus, of the form on show, by its control's name.
                        string pressed = keys["Press:".Length..];
                        if (_gameMenu?.Visible == true)
                        {
                            _gameMenu.PressForCheck(pressed);
                        }
                        else if (_menu.Visible)
                        {
                            _originalMenu?.PressForCheck(pressed);
                        }
                    }
                    else if (keys == "MultiplayerScreen")
                    {
                        // What the Multiplayer screen shows and where the keyboard is.
                        GD.Print($"Multiplayer screen check: frame {i}, {MultiplayerScreenStateForCheck()}");
                        continue;
                    }
                    else if (keys == "LobbyChat")
                    {
                        // What the network lobby's chat box and typing line hold.
                        GD.Print($"Lobby chat check: frame {i}, {_netLobby?.ChatStateForCheck() ?? "no network lobby"}");
                        continue;
                    }
                    else
                    {
                        PressKeysForCheck(keys);
                    }

                    GD.Print($"Key check: frame {i}, tick {_terrainView.MatchTick}, {keys}: {_terrainView.KeyCheckState()}{(_gameMenu?.Visible == true ? ", a window is open" : string.Empty)}");
                }
            }

            foreach ((int pressFrame, string name, int value) in playbackPresses)
            {
                if (pressFrame != i)
                {
                    continue;
                }

                if (name == "answer")
                {
                    GD.Print($"Playback check: frame {i}, answer {value}: {(_hud?.Answer(value) == true ? "given" : "no question")}");
                }
                else if (Enum.TryParse(name, ignoreCase: true, out PlaybackControl control))
                {
                    _terrainView.HudPlaybackPress(control, value);
                    PlaybackSettings set = _terrainView.Playback;
                    GD.Print($"Playback check: frame {i}, tick {_terrainView.MatchTick}, {control}{(value != 0 ? $" {value}" : string.Empty)}: speed {set.Speed}, paused {set.Paused}, fog {set.ShowFog}, loop {set.Loop}, panel {set.ControlsShown}, watching {_terrainView.HudPlayback?.Watched}");
                }
            }

            if (i == postGameAt)
            {
                LeaveForPostGame();
                if (_postGame is { } summary && _originalMenu is not null)
                {
                    if (!postGameCycle && postGame.Length > 1 && int.TryParse(postGame[1], out int page))
                    {
                        summary.ShowPage((PostGameStatistics.Page)page);
                    }

                    int graphs = postGame.Length > 2 && int.TryParse(postGame[2], out int graph) ? graph : 0;
                    for (int g = 0; g < graphs; g++)
                    {
                        summary.Pressed(new OpenEDMW.Assets.Ui.UiControl(0, 0, PostGameStatistics.NextGraphButton, 25, 1, default, 0, 0, 0, default, 0, default, 0, -1, -1));
                    }

                    _originalMenu.ShowForm(PostGameStatistics.FormName, summary);
                    GD.Print($"Post game: page {summary.CurrentPage}, graph {summary.Graph}");
                }
            }
            else if (postGameCycle && i > postGameAt && (i - postGameAt) % 10 == 5 && _postGame is { } cycled && _originalMenu is not null)
            {
                int step = (i - postGameAt) / 10;
                if (step < 7)
                {
                    cycled.ShowPage((PostGameStatistics.Page)(step + 1));
                }
                else
                {
                    cycled.ShowPage(PostGameStatistics.Page.Timeline);
                    cycled.Pressed(new OpenEDMW.Assets.Ui.UiControl(0, 0, PostGameStatistics.NextGraphButton, 25, 1, default, 0, 0, 0, default, 0, default, 0, -1, -1));
                }

                _originalMenu.ShowForm(PostGameStatistics.FormName, cycled);
                GD.Print($"Post game frame {i}: page {cycled.CurrentPage}, graph {cycled.Graph}");
            }

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (statsEvery > 0 && i > 0 && i % statsEvery == 0)
            {
                GD.Print(RenderStats(i));
            }

            if (screenshot is not null && postGameCycle && i > postGameAt && (i - postGameAt) % 10 == 9)
            {
                // A picture of each page the post-game cycle showed.
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                GetViewport().GetTexture().GetImage().SavePng(screenshot.Replace(".png", $"_page{(i - postGameAt) / 10}.png", StringComparison.OrdinalIgnoreCase));
            }

            if (screenshot is not null && burstEvery > 0 && i > 0 && i % burstEvery == 0)
            {
                // A row of pictures while the check runs (shots in flight, blasts as they grow and fade).
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                string burstPath = screenshot.Replace(".png", $"_{i:0000}.png", StringComparison.OrdinalIgnoreCase);
                GetViewport().GetTexture().GetImage().SavePng(burstPath);
            }
        }

        if (gatherTest || playTest.Length == 3 || skirmishRequested)
        {
            GD.Print(_terrainView.PlaySummary());
            for (int player = 1; player <= SkirmishMap.MaxPlayers; player++)
            {
                string summary = _terrainView.BuildSummary(player);
                if (player == 1 || !summary.Contains(": 0 finished, 0 under", StringComparison.Ordinal))
                {
                    GD.Print(summary);
                }
            }
        }

        if (wallTest)
        {
            GD.Print(_terrainView.WallSummary());
        }

        if (effectTest.Length >= 4 || skirmishRequested)
        {
            GD.Print(_terrainView.EffectReport());
            GD.Print(_terrainView.AlarmSummary());
            GD.Print(_terrainView.FortifySummary());
        }

        if (GetArgument("--tip-at=")?.Split(',') is [string tipX, string tipY]
            && float.TryParse(tipX, System.Globalization.CultureInfo.InvariantCulture, out float atX)
            && float.TryParse(tipY, System.Globalization.CultureInfo.InvariantCulture, out float atY))
        {
            GD.Print($"Tip at {atX},{atY}: '{_terrainView.TipAt(new Vector2(atX, atY))}'");
        }

        if (screenshot is not null)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            Error result = GetViewport().GetTexture().GetImage().SavePng(screenshot);
            GD.Print(result == Error.Ok ? $"Saved {screenshot}" : $"Could not save {screenshot}: {result}");
        }

        GetTree().Quit();
    }
}
