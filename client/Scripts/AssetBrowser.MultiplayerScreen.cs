using System;
using Godot;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The Multiplayer screen between the main menu and a network lobby (<see cref="MultiplayerMenu"/>):
/// it lists the games hosted on the local network, hosts a game the network can see, joins by
/// address with the original's "Waiting for Host" window until the host answers, and opens a
/// Steam lobby for Play On Internet.
/// </summary>
public partial class AssetBrowser
{
    /// <summary>The original's window while a joiner waits for the host's answer: "Waiting for Host" and Cancel.</summary>
    private const string ConnectionForm = "MP Connection Form";
    private const string ConnectionCancel = "MPC Connection Cancel Button";

    private MultiplayerMenu? _mpMenu;
    private LanScanner? _lanScanner;
    private LanBeacon? _lanBeacon;
    private string _lanGameName = string.Empty;
    private int _lanPort = TcpTransport.DefaultPort;

    /// <summary>Where a joiner from the Multiplayer screen is connecting while it waits for the host; null otherwise.</summary>
    private string? _connectingTo;

    /// <summary>True once the host has sent its lobby: a lost connection after that is the host leaving, before it is no answer.</summary>
    private bool _netReached;

    /// <summary>The name the other players see: the one typed on the Multiplayer screen, else the Steam name (or the computer's user name).</summary>
    private static string PlayerNameHere => NameForCheck() ?? (GameSettings.PlayerName.Trim() is { Length: > 0 } typed ? typed : SteamService.PlayerName);

    /// <summary>For automated checks with several copies on one computer: <c>--player-name=</c> names this copy's person.</summary>
    private static string? NameForCheck()
    {
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith("--player-name=", StringComparison.Ordinal) && argument.Length > 14)
            {
                return argument[14..];
            }
        }

        return null;
    }

    /// <summary>Opens the Multiplayer screen, leaving any network game; <paramref name="note"/> shows under the list.</summary>
    private void ShowMultiplayerScreen(string? note = null)
    {
        if (_originalMenu is null)
        {
            return;
        }

        LeaveMultiplayer();
        ShowMenuForLobby();
        if (_mpMenu is null)
        {
            _mpMenu = new MultiplayerMenu(id => _originalMenu?.TextOfString(id), SteamService.PlayerName);
            _mpMenu.GoWanted += () => Callable.From(MultiplayerGo).CallDeferred();
            _mpMenu.BackWanted += () => Callable.From(() =>
            {
                if (_originalMenu?.Form?.Name == MultiplayerMenu.FormName)
                {
                    CloseMultiplayerScreen();
                }
            }).CallDeferred();
        }

        _mpMenu.Note = note;
        _lanScanner ??= new LanScanner(NetworkBuild);
        _mpMenu.SetGames(_lanScanner.Games);
        _originalMenu.RestingNote = _mpMenu.RestingNote;
        if (!_originalMenu.ShowForm(MultiplayerMenu.FormName, _mpMenu))
        {
            // A game folder without the screen: host straight away, as before the screen was built.
            _mpMenu = null;
            HostMultiplayer();
        }
    }

    /// <summary>Leaves the Multiplayer screen for the main menu, keeping the names typed.</summary>
    private void CloseMultiplayerScreen()
    {
        _mpMenu?.Keep();
        _mpMenu = null;
        StopLookingForGames();
        if (_originalMenu is not null)
        {
            _originalMenu.RestingNote = string.Empty;
            _originalMenu.ShowForm("Main Menu Screen");
        }
    }

    private void StopLookingForGames()
    {
        _lanScanner?.Dispose();
        _lanScanner = null;
    }

    /// <summary>Puts a note under the list without building the screen again.</summary>
    private void SetMultiplayerNote(string? note)
    {
        if (_mpMenu is null || _originalMenu is null)
        {
            return;
        }

        _mpMenu.Note = note;
        _originalMenu.RestingNote = _mpMenu.RestingNote;
        _originalMenu.SetNote(string.Empty);
    }

    /// <summary>The Multiplayer screen's buttons and the Waiting for Host window's Cancel; true when the press was theirs.</summary>
    private bool OnMultiplayerScreenPressed(OpenEDMW.Assets.Ui.UiControl control)
    {
        if (_originalMenu is null)
        {
            return false;
        }

        if (control.Name == ConnectionCancel && _originalMenu.Form?.Name == ConnectionForm)
        {
            ShowMultiplayerScreen();
            return true;
        }

        if (_mpMenu is not { } menu || _originalMenu.Form?.Name != MultiplayerMenu.FormName)
        {
            return false;
        }

        switch (control.Name)
        {
            case MultiplayerMenu.MainMenuButton:
                CloseMultiplayerScreen();
                break;
            case MultiplayerMenu.GoButton:
                MultiplayerGo();
                break;
            case MultiplayerMenu.InternetButton:
                if (!SteamService.IsRunning)
                {
                    SetMultiplayerNote("Steam is not running. Start Steam to play over the internet, or host a network game and give your friends your address.");
                    break;
                }

                menu.Keep();
                StopLookingForGames();
                HostMultiplayer();
                break;
            case MultiplayerMenu.ShowAddressButton:
                SetMultiplayerNote(AddressNote());
                break;
            default:
                if (menu.Pressed(control))
                {
                    _originalMenu.RestingNote = menu.RestingNote;
                    _originalMenu.ShowForm(MultiplayerMenu.FormName, menu);
                }

                break;
        }

        return true;
    }

    /// <summary>The words of Show my IP address: this computer's addresses and the port others reach.</summary>
    private static string AddressNote()
    {
        var addresses = LanDiscovery.LocalAddresses();
        if (addresses.Count == 0)
        {
            return "This computer has no network address. Check that it is connected to a network.";
        }

        string list = string.Join(", ", addresses);
        return $"This computer's address: {list}. Others on your network type it under Join By IP Address. "
            + $"Over the internet, your router must pass port {TcpTransport.DefaultPort} to this computer, and friends type your internet address.";
    }

    /// <summary>The Join or Host button: hosts on the host tab, joins the chosen game, or joins the address typed.</summary>
    private void MultiplayerGo()
    {
        if (_mpMenu is not { } menu || _net is not null || _originalMenu?.Form?.Name != MultiplayerMenu.FormName)
        {
            return;
        }

        switch (menu.Tab)
        {
            case MultiplayerMenu.Page.Host:
                menu.Keep();
                StopLookingForGames();
                HostMultiplayer(true, TcpTransport.DefaultPort, menu.GameName);
                break;
            case MultiplayerMenu.Page.Join:
                if (menu.PickedGame is not LanGame game)
                {
                    SetMultiplayerNote(menu.Games.Count == 0
                        ? "No game was found on your network yet. Games hosted on it show in the list; you can also join by address."
                        : "Choose a game in the list, then press Join.");
                    break;
                }

                if (!game.Joinable)
                {
                    SetMultiplayerNote($"{game.Name} runs another version of OpenEDMW. Both computers need the same version to play together.");
                    break;
                }

                menu.Keep();
                JoinFromScreen(game.Endpoint);
                break;
            default:
                if (!MultiplayerMenu.TryReadAddress(menu.Address, out _, out _))
                {
                    SetMultiplayerNote(menu.BadAddressNote);
                    break;
                }

                menu.Keep();
                JoinFromScreen(menu.Address);
                break;
        }
    }

    /// <summary>Connects to a host and shows the original's Waiting for Host window over the screen until it answers.</summary>
    private void JoinFromScreen(string address)
    {
        StopLookingForGames();
        JoinDirect(address, fromScreen: true);
    }

    /// <summary>
    /// What a host tells the network about its lobby: its name, who hosts it and how many seats
    /// are taken and open; nothing once the match runs or for a Steam lobby.
    /// </summary>
    private LanGameInfo? DescribeLanGame()
    {
        if (_net is not { IsHost: true, Match: null } net || net.Transport is not TcpTransport)
        {
            return null;
        }

        int people = 0;
        int open = 0;
        foreach (SeatInfo seat in net.Setup.Seats)
        {
            people += seat.Kind == SeatKind.Human ? 1 : 0;
            open += seat.Kind == SeatKind.Open ? 1 : 0;
        }

        return new LanGameInfo(_lanPort, _lanGameName, PlayerNameHere, people, open, net.Setup.IsSavedGame);
    }

    /// <summary>Listens for the network's questions about a hosted game, so other computers list it.</summary>
    private void StartLanBeacon(int port, string gameName)
    {
        _lanBeacon?.Dispose();
        _lanPort = port;
        _lanGameName = gameName;
        _lanBeacon = new LanBeacon(NetworkBuild, DescribeLanGame);
        if (!_lanBeacon.Listening)
        {
            GD.Print($"Network games: port {LanDiscovery.DefaultPort} is taken, so this game is not listed on the network (joining by address still works).");
        }
    }

    /// <summary>The form on show, the Multiplayer screen's tab, names, list and note, and what has the keyboard (automated checks).</summary>
    private string MultiplayerScreenStateForCheck()
    {
        Control? focus = GetViewport().GuiGetFocusOwner();
        string keyboard = focus switch
        {
            null => "nothing",
            LineEdit line => $"a typing line holding '{line.Text}'{(line.IsEditing() ? " (typing)" : string.Empty)}",
            ItemList => "the games list",
            _ => focus.GetType().Name,
        };
        string form = _originalMenu?.Form?.Name ?? "none";
        if (_mpMenu is not { } menu)
        {
            return $"form '{form}', no Multiplayer screen, network game {(_net is null ? "none" : _net.IsHost ? "hosted" : "joined")}, keyboard on {keyboard}";
        }

        var games = new System.Collections.Generic.List<string>();
        foreach (LanGame game in menu.Games)
        {
            games.Add($"'{MultiplayerMenu.Describe(game)}' at {game.Endpoint}");
        }

        return $"form '{form}', tab {menu.Tab}, player '{menu.PlayerName}', game name '{menu.GameName}', address '{menu.Address}', "
            + $"{games.Count} games [{string.Join("; ", games)}], picked {(menu.PickedGame is LanGame picked ? $"'{picked.Name}'" : "none")}, "
            + $"note '{menu.RestingNote}', network game {(_net is null ? "none" : _net.IsHost ? "hosted" : "joined")}, keyboard on {keyboard}";
    }

    /// <summary>Hears the games on the network for the screen's list and answers questions about a hosted game; every frame.</summary>
    private void PollLanGames()
    {
        _lanBeacon?.Poll();
        if (_lanScanner is not null && _mpMenu is not null && _originalMenu?.Form?.Name == MultiplayerMenu.FormName
            && _lanScanner.Poll(Time.GetTicksMsec() / 1000.0))
        {
            _mpMenu.SetGames(_lanScanner.Games);
            if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--lan-games-log"))
            {
                foreach (LanGame game in _lanScanner.Games)
                {
                    GD.Print($"Network game heard: {MultiplayerMenu.Describe(game)} at {game.Endpoint}");
                }
            }
        }
    }
}
