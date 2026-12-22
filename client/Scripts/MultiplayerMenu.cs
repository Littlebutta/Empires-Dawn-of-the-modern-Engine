using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Net;

namespace OpenEDMW.Client;

/// <summary>
/// The game's Multiplayer screen ("Multiplayer Menu Form"): the player's name and the games
/// found on the local network on the left; on the right the tabs Host Network Game, Join
/// Network Game and Join By IP Address, Play On Internet (a Steam lobby here, GameSpy in the
/// original), and the Join or Host button with Main Menu beside it.
/// <para>
/// As in Empires_DMW.exe: the screen opens on Join Network Game and looks for games at once
/// (EEUIEMSOpenMultiplayerScreen 0x75ba4c); each tab shows its group of controls (the group is
/// dbuicontrols +668: 1 for hosting, 2 for the address) and the button reads Host on the host
/// tab, Join on the others (tab events 0x75b5a2, 0x75b3e9, 0x75b6a8); Join By IP hides the
/// list; the button, Enter in the game name box and a double click on a game all do the same
/// work (0x75afc4), which joins nothing until a game is chosen and answers a bad address with
/// "The IP address is invalid."; Show my IP address tells this computer's address (0x75b8ee);
/// and the names typed are kept for next time (0x75b950).
/// </para>
/// </summary>
public sealed class MultiplayerMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Multiplayer Menu Form";

    /// <summary>The tabs, drawn as buttons with the open one held down.</summary>
    public const string HostTab = "MPS Host Network Game Tab";

    /// <inheritdoc cref="HostTab"/>
    public const string JoinTab = "MPS Join Network Game Tab";

    /// <inheritdoc cref="HostTab"/>
    public const string AddressTab = "MPS Join By IP Tab";

    /// <summary>"Play On Internet": a Steam lobby here, GameSpy in the original.</summary>
    public const string InternetButton = "MPS Play On GameSpy";

    /// <summary>The Join or Host button.</summary>
    public const string GoButton = "MPS Join/Host Button";

    /// <summary>Back to the main menu.</summary>
    public const string MainMenuButton = "MPS Main Menu Button";

    /// <summary>"Show my IP address...", on the host tab.</summary>
    public const string ShowAddressButton = "MPS Show IP Button";

    private const string NameBox = "MPS Player Name Edit Box";
    private const string GameNameBox = "MPS Host Network Game Name Edit Box";
    private const string AddressBox = "MPS Enter IP Edit Box";
    private const string GamesList = "MPS Avail. Games List Box";
    private const string GamesLabel = "MPS Avail. Games Label";
    private const string HelpBox = "MPS MultiPlayer OOS Warning Label";

    /// <summary>Strings: "Host", "Join", the warning under the list, "The IP address is invalid.".</summary>
    private const int HostText = 30226;
    private const int JoinText = 30227;
    private const int WarningText = 7201;
    private const int BadAddressText = 31898;

    private static readonly HashSet<string> Always = new(StringComparer.Ordinal)
    {
        "MPS Multiplayer Title Label", "MPS Player Name Label", NameBox, HostTab, JoinTab, AddressTab, InternetButton, GoButton, MainMenuButton, HelpBox,
    };

    private static readonly Dictionary<Page, string[]> Shown = new()
    {
        [Page.Host] = new[] { "MPS Host Network Game Name Label", GameNameBox, ShowAddressButton, GamesLabel, GamesList },
        [Page.Join] = new[] { GamesLabel, GamesList },
        [Page.Address] = new[] { "MPS Enter IP Label", AddressBox },
    };

    private readonly Func<int, string?> _text;
    private readonly string _defaultName;
    private string _name;
    private string _gameName;
    private string _address = string.Empty;
    private IReadOnlyList<LanGame> _games = Array.Empty<LanGame>();
    private string? _picked;
    private MenuListBox? _list;
    private string? _note;

    /// <summary>Starts on Join Network Game with the names kept from last time.</summary>
    /// <param name="text">The game's strings by number.</param>
    /// <param name="defaultName">The name to use when none was typed: the Steam name, or the computer's user name.</param>
    public MultiplayerMenu(Func<int, string?> text, string defaultName)
    {
        _text = text;
        _defaultName = defaultName.Trim().Length > 0 ? defaultName.Trim() : "Player";
        _name = GameSettings.PlayerName.Trim().Length > 0 ? GameSettings.PlayerName.Trim() : _defaultName;
        _gameName = GameSettings.HostGameName.Trim().Length > 0 ? GameSettings.HostGameName.Trim() : DefaultGameName(_name);
    }

    /// <summary>The tabs on the right.</summary>
    public enum Page
    {
        /// <summary>Host Network Game: the game's name and Show my IP address.</summary>
        Host,

        /// <summary>Join Network Game: the games found on the local network.</summary>
        Join,

        /// <summary>Join By IP Address: the host's address.</summary>
        Address,
    }

    /// <summary>The open tab.</summary>
    public Page Tab { get; private set; } = Page.Join;

    /// <summary>The name the other players see.</summary>
    public string PlayerName => _name.Trim().Length > 0 ? _name.Trim() : _defaultName;

    /// <summary>The name of the game to host, as the network's game lists show it.</summary>
    public string GameName => _gameName.Trim().Length > 0 ? _gameName.Trim() : DefaultGameName(PlayerName);

    /// <summary>What was typed in the Join By IP Address box.</summary>
    public string Address => _address.Trim();

    /// <summary>The game chosen in the list; null when none is.</summary>
    public LanGame? PickedGame
    {
        get
        {
            foreach (LanGame game in _games)
            {
                if (KeyOf(game) == _picked)
                {
                    return game;
                }
            }

            return null;
        }
    }

    /// <summary>The games in the list.</summary>
    public IReadOnlyList<LanGame> Games => _games;

    /// <summary>The words of the box under the list when the mouse is on no button: a note, or the original's warning.</summary>
    public string RestingNote => _note ?? _text(WarningText) ?? string.Empty;

    /// <summary>The words the original gives an address it cannot read.</summary>
    public string BadAddressNote => _text(BadAddressText) is { Length: > 0 } words ? words : "The IP address is invalid.";

    /// <summary>A note for the box under the list until the tab changes; null puts back the original's warning.</summary>
    public string? Note
    {
        get => _note;
        set => _note = value;
    }

    /// <summary>Enter in a box, or a double click on a game: the Join or Host button's work.</summary>
    public event Action? GoWanted;

    /// <summary>Escape, even while typing: the screen's Escape key is its Main Menu button (a hot key of the form in the original).</summary>
    public event Action? BackWanted;

    /// <summary>The name a hosted game gets when none is typed.</summary>
    public static string DefaultGameName(string playerName) => $"{playerName}'s game";

    /// <summary>A game's line in the list: its name, then who hosts it and how full it is.</summary>
    public static string Describe(LanGame game)
    {
        string people = game.People == 1 ? "1 player" : $"{game.People} players";
        string open = game.Open == 1 ? "1 open seat" : $"{game.Open} open seats";
        string line = $"{game.Name}  ({game.HostName}, {people}, {open}{(game.SavedGame ? ", saved game" : string.Empty)})";
        return game.Joinable ? line : line + " - another version";
    }

    /// <summary>
    /// Reads "address", "address:port" or "[address]:port" (a name or a number); false when it
    /// is none of them, which the original answers with "The IP address is invalid.".
    /// </summary>
    public static bool TryReadAddress(string text, out string host, out int port)
    {
        text = text.Trim();
        host = text;
        port = TcpTransport.DefaultPort;
        if (text.StartsWith('['))
        {
            int close = text.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }

            host = text[1..close];
            string rest = text[(close + 1)..];
            if (rest.Length > 0 && (!rest.StartsWith(':') || !int.TryParse(rest[1..], out port)))
            {
                return false;
            }
        }
        else if (text.IndexOf(':', StringComparison.Ordinal) is int colon and > 0 && text.IndexOf(':', colon + 1) < 0)
        {
            host = text[..colon];
            if (!int.TryParse(text[(colon + 1)..], out port))
            {
                return false;
            }
        }

        return port is > 0 and <= 65535 && host.Length > 0 && Uri.CheckHostName(host) != UriHostNameType.Unknown;
    }

    /// <summary>The games heard on the network: the list changes in place and keeps the chosen game while it is there.</summary>
    public void SetGames(IReadOnlyList<LanGame> games)
    {
        _games = games;
        if (_list is null || !GodotObject.IsInstanceValid(_list))
        {
            return;
        }

        _list.Clear();
        for (int i = 0; i < games.Count; i++)
        {
            _list.AddItem(Describe(games[i]));
            if (!games[i].Joinable)
            {
                _list.SetItemCustomFgColor(i, new Color(0.6f, 0.6f, 0.6f));
            }

            if (KeyOf(games[i]) == _picked)
            {
                _list.Select(i);
            }
        }
    }

    /// <summary>Keeps the names typed for next time, as the original does when the screen closes; a name left as it came is not kept, so it follows the Steam name.</summary>
    public void Keep()
    {
        GameSettings.PlayerName = PlayerName == _defaultName ? string.Empty : PlayerName;
        GameSettings.HostGameName = GameName == DefaultGameName(PlayerName) ? string.Empty : GameName;
        GameSettings.Save();
    }

    /// <summary>A tab was pressed; true when the form should be shown again.</summary>
    public bool Pressed(UiControl control)
    {
        Page? page = control.Name switch
        {
            HostTab => Page.Host,
            JoinTab => Page.Join,
            AddressTab => Page.Address,
            _ => null,
        };
        if (page is not Page chosen)
        {
            return false;
        }

        Tab = chosen;
        _note = null;
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        // Only the controls this screen uses: the MatchMaking.com and GameSpy ones stay out.
        int boxFont = -1;
        foreach (UiControl control in controls)
        {
            if (control.Name == NameBox)
            {
                boxFont = control.FontId;
            }
        }

        var arranged = new List<UiControl>(controls.Count);
        foreach (UiControl control in controls)
        {
            if (control.Name is HostTab or JoinTab or AddressTab)
            {
                arranged.Add(control with { Kind = UiControlKind.Button });
            }
            else if (control.Name == GamesList && boxFont >= 0)
            {
                // The games in the lettering of the name boxes: the list's own is the big buttons' one.
                arranged.Add(control with { FontId = boxFont });
            }
            else if (Always.Contains(control.Name) || Array.Exists(Shown[Page.Host], name => name == control.Name)
                || Array.Exists(Shown[Page.Address], name => name == control.Name))
            {
                arranged.Add(control);
            }
        }

        return arranged;
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control) => Always.Contains(control.Name) || Array.IndexOf(Shown[Tab], control.Name) >= 0;

    /// <inheritdoc/>
    public bool IsHeld(UiControl control) => control.Name == Tab switch
    {
        Page.Host => HostTab,
        Page.Join => JoinTab,
        _ => AddressTab,
    };

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => control.Name == GoButton
        ? (Tab == Page.Host ? _text(HostText) ?? "Host" : _text(JoinText) ?? "Join")
        : null;

    /// <inheritdoc/>
    public string? TooltipOf(UiControl control) => control.Name == InternetButton
        ? SteamService.IsRunning
            ? "Host a game on Steam: invite friends from its lobby, or they join from your name in their Steam friends list."
            : "Playing over the internet uses Steam: start Steam first. Without it, host a network game and give your friends your address."
        : null;

    /// <inheritdoc/>
    public Control? Custom(UiControl control, Font font)
    {
        switch (control.Name)
        {
            case NameBox:
                return Entry(font, _name, 32, text => _name = text, focus: false);
            case GameNameBox:
                return Entry(font, _gameName, 48, text => _gameName = text, focus: Tab == Page.Host);
            case AddressBox:
            {
                LineEdit entry = Entry(font, _address, 80, text => _address = text, focus: Tab == Page.Address);
                entry.PlaceholderText = "address or address:port";
                return entry;
            }

            case GamesList:
                return MakeList(font);
            default:
                return null;
        }
    }

    private LineEdit Entry(Font font, string text, int maxLength, Action<string> changed, bool focus)
    {
        LineEdit entry = MenuEntry.Make(font, text, maxLength);
        entry.TextChanged += text => changed(text);
        entry.TextSubmitted += _ => GoWanted?.Invoke();
        entry.GuiInput += inputEvent =>
        {
            if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
            {
                entry.AcceptEvent();
                BackWanted?.Invoke();
            }
        };
        if (focus)
        {
            // Where the original puts the keyboard when the tab opens (UIForm::SetTabStop).
            entry.CaretColumn = text.Length;
            entry.CallDeferred(LineEdit.MethodName.Edit);
        }

        return entry;
    }

    private MenuListBox MakeList(Font font)
    {
        var list = new MenuListBox();
        list.AddThemeFontOverride("font", font);
        list.ItemSelected += index => _picked = index >= 0 && index < _games.Count ? KeyOf(_games[(int)index]) : null;
        list.ItemActivated += index =>
        {
            if (index < 0 || index >= _games.Count)
            {
                return;
            }

            // A double click joins that game whichever tab is open.
            _picked = KeyOf(_games[(int)index]);
            Tab = Page.Join;
            GoWanted?.Invoke();
        };
        _list = list;
        SetGames(_games);
        if (Tab == Page.Join)
        {
            list.CallDeferred(Control.MethodName.GrabFocus);
        }

        return list;
    }

    private static string KeyOf(LanGame game) => $"{game.Endpoint}|{game.Name}";

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = -1;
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
}
