using System;
using System.Collections.Generic;
using Godot;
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
    private bool _pausedByPlayer;
    private (int Tiles, int Players, int Seed, SkirmishMapType Type, IReadOnlyList<Color>? Colors)? _lastSkirmish;

    /// <summary>Escape opens the in-game menu during a match and closes it again.</summary>
    public override void _UnhandledKeyInput(InputEvent inputEvent)
    {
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
        _gameMenu = menu;
    }

    private void OpenGameMenu()
    {
        if (_gameMenu is null)
        {
            return;
        }

        _gameMenuHost = new GameMenu(_pausedByPlayer, _lastSkirmish?.Type, _lastSkirmish?.Tiles ?? 0);
        if (!_gameMenu.ShowFormOverGame(GameMenu.FormName, _gameMenuHost))
        {
            return;
        }

        _gameMenu.Visible = true;
        _terrainView.Paused = true;
    }

    private void CloseGameMenu()
    {
        if (_gameMenu is not null)
        {
            _gameMenu.Visible = false;
        }

        _terrainView.Paused = _pausedByPlayer;
    }

    private void OnGameMenuPressed(UiControl control)
    {
        switch (control.Name)
        {
            case "IGO Return to Game Button":
                CloseGameMenu();
                break;
            case "IGO Pause-unpause Button":
                _pausedByPlayer = !_pausedByPlayer;
                CloseGameMenu();
                break;
            case "IGO Restart Game Button":
                _pausedByPlayer = false;
                CloseGameMenu();
                if (_lastSkirmish is { } last)
                {
                    StartSkirmish(last.Tiles, last.Players, last.Seed, last.Type, last.Colors);
                }

                break;
            case "IGO Quit this Game Button":
            case "IGO Resign Button":
                // Resigning ends the match as a loss; until there is a score screen both lead to the main menu.
                _pausedByPlayer = false;
                CloseGameMenu();
                ShowMenu();
                _originalMenu?.ShowForm("Main Menu Screen");
                break;
            default:
                _gameMenu?.SetNote("This part of the game is not available in OpenEDMW yet.");
                break;
        }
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

    /// <summary>Creates the host for a match on a map of a type and size; a null type hides the map summary.</summary>
    public GameMenu(bool paused, SkirmishMapType? mapType, int tiles)
    {
        _paused = paused;
        _mapType = mapType;
        _tiles = tiles;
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
        "IGO Pause-unpause Button" when _paused => "Resume Game",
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
}
