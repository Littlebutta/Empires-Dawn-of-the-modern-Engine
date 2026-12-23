using System;
using System.Collections.Generic;
using System.Net.Sockets;
using Godot;
using OpenEDMW.Assets.Vfs;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Multiplayer from the main menu: hosting a game (a friends-only Steam lobby, or a direct
/// connection when Steam is not there), joining from a Steam invite or by address, the shared
/// lobby screen, and starting the match on every computer from the host's setup.
/// </summary>
public partial class AssetBrowser
{
    /// <summary>Host and joiners must run the same network build.</summary>
    private string? _networkBuild;

    /// <summary>
    /// What the lobby compares before letting someone in (<see cref="BuildStamp"/>): this
    /// program's version, a print of its code and a print of the game files a match is played
    /// from, so that nobody joins a game their computer would drift apart from.
    /// </summary>
    private string NetworkBuild => _networkBuild ??= MakeNetworkBuild();

    private string MakeNetworkBuild()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        System.Reflection.Assembly client = typeof(AssetBrowser).Assembly;
        string version = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(client)?.InformationalVersion is { Length: > 0 } informational
            ? informational.Split('+')[0]
            : client.GetName().Version?.ToString(3) ?? "0.0.0";
        using var code = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (System.Reflection.Assembly part in new[] { client, typeof(SimWorld).Assembly, typeof(LockstepSession).Assembly, typeof(GameFileSystem).Assembly })
        {
            code.AppendData(part.ManifestModule.ModuleVersionId.ToByteArray());
        }

        string codePrint = Convert.ToHexString(code.GetHashAndReset(), 0, 4).ToLowerInvariant();
        // Automated checks: --net-files=PRINT stands for another copy of the original game.
        string dataPrint = GetArgument("--net-files=") is { Length: > 0 } pretended ? pretended
            : _fileSystem is null ? "none" : GameDataPrint.Compute(_fileSystem);
        var stamp = new BuildStamp(version, codePrint, dataPrint);
        GD.Print($"Network build: OpenEDMW {stamp.Label}, game files {dataPrint} ({clock.ElapsedMilliseconds} ms).");
        return stamp.ToString();
    }

    private MultiplayerSession? _net;
    private NetworkLobby? _netLobby;
    private bool _netLobbyDirty;
    private bool _netOverSteam;
    private bool _inviteCheckDone;

    /// <summary>
    /// Starts Steam (unless <c>--no-steam</c>), listens for invites, and acts on
    /// <c>+connect_lobby</c>, <c>--host-steam</c>, <c>--host-direct[=port]</c> and <c>--join=address[:port]</c>.
    /// </summary>
    private void StartNetworking()
    {
        BuildChat();
        _terrainView.GameSaved += OnGameSavedHere;
        var arguments = new List<string>(OS.GetCmdlineArgs());
        arguments.AddRange(OS.GetCmdlineUserArgs());
        if (!arguments.Contains("--no-steam"))
        {
            // Godot does not search its build folder for native libraries, so the client says where steam_api64.dll is.
            var folders = new List<string>
            {
                ProjectSettings.GlobalizePath("res://.godot/mono/temp/bin/Debug"),
                ProjectSettings.GlobalizePath("res://.godot/mono/temp/bin/Release"),
                System.IO.Path.GetDirectoryName(OS.GetExecutablePath()) ?? ".",
            };
            if (SteamService.TryStart(SteamAppId(), folders))
            {
                GD.Print($"Steam: signed in as {SteamService.PlayerName}.");
                SteamService.JoinRequested += lobby => JoinSteamLobby(lobby);
            }
            else
            {
                GD.Print($"Steam: not available. {SteamService.Error}");
            }
        }

        ulong invited = SteamService.LobbyFromArguments(arguments);
        if (invited != 0)
        {
            JoinSteamLobby(invited);
        }
        else if (GetArgument("--join=") is string address)
        {
            JoinDirect(address);
        }
        else if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--host-steam"))
        {
            HostMultiplayer();
        }
        else if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument.StartsWith("--host-direct", StringComparison.Ordinal)))
        {
            _ = int.TryParse(GetArgument("--host-direct="), out int port);
            HostMultiplayer(true, port > 0 ? port : TcpTransport.DefaultPort);
        }
    }

    /// <summary>
    /// The Steam app id: <c>steam_appid.txt</c> beside the program or the game project, else
    /// Valve's test app until OpenEDMW has its own.
    /// </summary>
    private static uint SteamAppId()
    {
        foreach (string path in new[] { System.IO.Path.Combine(System.IO.Path.GetDirectoryName(OS.GetExecutablePath()) ?? ".", "steam_appid.txt"), ProjectSettings.GlobalizePath("res://steam_appid.txt") })
        {
            try
            {
                if (System.IO.File.Exists(path) && uint.TryParse(System.IO.File.ReadAllText(path).Trim(), out uint id) && id > 0)
                {
                    return id;
                }
            }
            catch (System.IO.IOException)
            {
            }
        }

        return SteamService.DevelopmentAppId;
    }

    private bool _leaveCheckDone;
    private bool _pauseCheckDone;
    private int _pausedFrames;

    /// <summary>Lets Steam and the session do their work; called every frame.</summary>
    private void PollNetwork()
    {
        SteamService.RunCallbacks();
        _net?.Poll();
        PollLanGames();
        UpdateChat();

        // Automated check: --invite-window opens the window once a Steam lobby is up.
        if (!_inviteCheckDone && _net?.Transport is SteamTransport && Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--invite-window"))
        {
            _inviteCheckDone = true;
            OpenInviteWindow(_originalMenu?.FontIdOf(NetworkLobby.InviteButton) ?? 0);
            GD.Print($"Invite check: {SteamService.OnlineFriends().Count} friends online.");
        }

        // Automated check: the host starts once enough people sit in the lobby.
        if (_net is { IsHost: true, Match: null } && int.TryParse(GetArgument("--net-autostart="), out int people))
        {
            int seated = 0;
            foreach (SeatInfo seat in _net.Setup.Seats)
            {
                seated += seat.Kind == SeatKind.Human ? 1 : 0;
            }

            // Once everyone's ping is known too, so the host can pick the input delay from it.
            if (seated >= people && _net.WorstRecentPing >= 0)
            {
                StartNetworkGame();
            }
        }

        // Automated check of the host hand-over: --leave-at=TICK quits the match through the menu there.
        if (_net?.Match is not null && !_leaveCheckDone && int.TryParse(GetArgument("--leave-at="), out int leaveTick) && _terrainView.MatchTick >= leaveTick)
        {
            _leaveCheckDone = true;
            GD.Print($"Leave check: quitting the match at tick {_terrainView.MatchTick}.");
            LeaveForPostGame();
        }

        // Automated checks of the network pause: --net-pause-at=TICK presses Pause there, and
        // --net-unpause-after=FRAMES presses it again once the match has stood paused that long.
        if (_net?.Match is { } paused)
        {
            if (!_pauseCheckDone && int.TryParse(GetArgument("--net-pause-at="), out int pauseTick) && _terrainView.MatchTick >= pauseTick)
            {
                _pauseCheckDone = true;
                GD.Print($"Pause check: pressing Pause at tick {_terrainView.MatchTick}: {_terrainView.PauseNetworkMatch()}.");
            }

            _pausedFrames = paused.PausedBy > 0 ? _pausedFrames + 1 : 0;
            if (int.TryParse(GetArgument("--net-unpause-after="), out int unpauseAfter) && _pausedFrames == unpauseAfter)
            {
                GD.Print($"Pause check: pressing Unpause after {unpauseAfter} paused frames: {_terrainView.PauseNetworkMatch()}.");
            }
        }

        StepNetworkSaveChecks();
        if (_netLobby is { PingsChanged: true } && _net?.Match is null)
        {
            // New pings go into the column in place; the rest of the form stays as it is.
            _netLobby.PingsChanged = false;
            if (!_netLobbyDirty && _menu.Visible)
            {
                _originalMenu?.RefreshHostedTexts();
            }

            if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--lobby-ping-log"))
            {
                GD.Print($"Lobby pings: {_netLobby.PingsForCheck()}");
            }
        }

        if (_netLobbyDirty && _netLobby is not null && _net?.Match is null && _menu.Visible && _netSavePicker is null)
        {
            _netLobbyDirty = false;
            ShowLobby();
        }
    }

    /// <summary>
    /// Opens a game for others to join and shows its lobby with the host in seat 1: a Steam lobby,
    /// or a direct game (<paramref name="direct"/>, or without Steam) that computers on the local
    /// network see as <paramref name="gameName"/>.
    /// </summary>
    private async void HostMultiplayer(bool direct = false, int port = TcpTransport.DefaultPort, string? gameName = null)
    {
        LeaveMultiplayer();
        INetTransport transport;
        bool steam = !direct && SteamService.IsRunning;
        string status;
        if (steam)
        {
            _originalMenu?.SetNote("Making a Steam lobby...");
            Steamworks.Data.Lobby? lobby = await SteamService.HostLobbyAsync(MatchSetup.SeatCount);
            if (lobby is not Steamworks.Data.Lobby made)
            {
                _originalMenu?.SetNote("Steam could not make a lobby. Try again in a moment.");
                return;
            }

            transport = new SteamTransport(made);
            status = "Hosting on Steam. Press Invite Friends; friends can also join from your name in their friends list.";
        }
        else
        {
            try
            {
                transport = OverCheckLine(TcpTransport.Host(port));
            }
            catch (SocketException exception)
            {
                _originalMenu?.SetNote($"Could not open port {port}: {exception.Message}");
                return;
            }

            gameName ??= GameSettings.HostGameName.Trim() is { Length: > 0 } kept ? kept : MultiplayerMenu.DefaultGameName(PlayerNameHere);
            StartLanBeacon(port, gameName);
            status = $"Hosting \"{gameName}\" on port {port}. Computers on your network find it under Join Network Game; others join by your address.";
        }

        var setup = new MatchSetup();
        setup.Seats[0] = new SeatInfo(SeatKind.Human, transport.LocalId, PlayerNameHere, 0, 0, 0);

        // Automated checks: --net-open=N opens N seats for people (one unless given), and
        // --net-computers=N seats N computer players after them.
        _ = int.TryParse(GetArgument("--net-open="), out int open);
        open = Math.Clamp(open <= 0 ? 1 : open, 1, setup.Seats.Count - 1);
        for (int seat = 1; seat <= open; seat++)
        {
            setup.Seats[seat] = setup.Seats[seat] with { Kind = SeatKind.Open };
        }

        _ = int.TryParse(GetArgument("--net-computers="), out int computers);
        for (int seat = 1 + open; seat < Math.Min(setup.Seats.Count, 1 + open + computers); seat++)
        {
            setup.Seats[seat] = setup.Seats[seat] with { Kind = SeatKind.Computer, Name = "Computer" };
        }

        OpenSession(new MultiplayerSession(transport, PlayerNameHere, NetworkBuild, setup), steam, status);
    }

    /// <summary>Joins the Steam lobby a friend invited this player to.</summary>
    private async void JoinSteamLobby(ulong lobbyId)
    {
        if (_net?.Match is not null)
        {
            return;
        }

        LeaveMultiplayer();
        ShowMenuForLobby();
        _originalMenu?.SetNote("Joining the Steam lobby...");
        Steamworks.Data.Lobby? lobby = await SteamService.JoinLobbyAsync(lobbyId);
        if (lobby is not Steamworks.Data.Lobby entered)
        {
            _originalMenu?.SetNote("The Steam lobby could not be joined. It may be full or closed.");
            return;
        }

        var transport = new SteamTransport(entered);
        OpenSession(new MultiplayerSession(transport, PlayerNameHere, NetworkBuild), true, $"Joined {entered.Owner.Name}'s game. Waiting for the host to start.");
    }

    /// <summary>
    /// Joins a direct game by address, "host", "host:port" or "[host]:port"; from the Multiplayer
    /// screen (<paramref name="fromScreen"/>) the Waiting for Host window shows until the host answers.
    /// </summary>
    private void JoinDirect(string address, bool fromScreen = false)
    {
        LeaveMultiplayer();
        ShowMenuForLobby();
        if (!MultiplayerMenu.TryReadAddress(address, out string host, out int port))
        {
            host = address.Trim();
            port = TcpTransport.DefaultPort;
        }

        _connectingTo = fromScreen ? address.Trim() : null;
        OpenSession(new MultiplayerSession(OverCheckLine(TcpTransport.Join(host, port)), PlayerNameHere, NetworkBuild), false, $"Connected to {host}:{port}. Waiting for the host to start.");
    }

    /// <summary>
    /// For checks of network matches between copies on one computer: <c>--net-lag=MS[,EXTRA]</c>
    /// holds back what arrives by MS milliseconds plus up to EXTRA more at random, never out of
    /// order, as over an internet line (with the same on both copies a ping takes twice that).
    /// Without the option the transport is used as it is.
    /// </summary>
    private static INetTransport OverCheckLine(INetTransport transport)
    {
        if (GetArgument("--net-lag=") is not { } lag)
        {
            return transport;
        }

        string[] parts = lag.Split(',');
        int wait = int.TryParse(parts[0], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int ms) ? ms : 0;
        int extra = parts.Length > 1 && int.TryParse(parts[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int more) ? more : 0;
        GD.Print($"Check line: what arrives waits {wait} ms plus up to {extra} ms more.");
        return new DelayedTransport(transport, wait, extra, seed: System.Environment.ProcessId);
    }

    private void OpenSession(MultiplayerSession session, bool steam, string status)
    {
        _net = session;
        _netOverSteam = steam;
        _netLobby = new NetworkLobby(session, steam, id => _originalMenu?.TextOfString(id)) { Status = status };
        _netReached = session.IsHost;
        session.SetupChanged += () =>
        {
            // The host's first lobby: the Waiting for Host window gives way to the lobby.
            _netReached = true;
            _connectingTo = null;
            _netLobbyDirty = true;
        };
        session.ChatReceived += OnNetworkChat;
        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--lobby-chat-log"))
        {
            session.ChatReceived += line => GD.Print($"Lobby chat line: '{line.Speaker}' said '{line.Text}'{(session.Match is null ? string.Empty : " (in the match)")}");
        }
        session.MatchStarted += StartNetworkMatch;
        session.SaveRequested += OnHostSavedGame;
        _netLobby.SavedGameWanted += () => Callable.From(ShowNetSavePicker).CallDeferred();
        _netLobby.BootWanted += AskBoot;
        session.Refused += reason => ShowMultiplayerScreen(reason);
        session.HostLeft += () =>
        {
            // A connection lost before the host's lobby came is no game at that address.
            string? address = _connectingTo;
            ShowMultiplayerScreen(session.HostWentSilent && _netReached
                ? "The host stopped answering for a minute (its game may have frozen or lost its connection), so you have left its game."
                : _netReached
                ? "The host closed the game."
                : $"No game answered at {address ?? "that address"}. Check the address, and that the host is waiting in its lobby.");
        };
        if (_connectingTo is not null && _originalMenu is not null)
        {
            _originalMenu.ShowFormOver(ConnectionForm, null);
        }
        else
        {
            ShowLobby();
        }
    }

    /// <summary>
    /// Host: the seat it chose to boot a person from, the person, and what the seat becomes, while
    /// "Boot this Player?" waits for an answer; null otherwise.
    /// </summary>
    private (int Seat, ulong Peer, SeatKind Kind)? _bootAsked;

    /// <summary>The host picked Open, Computer or Closed for a person's seat: ask first, as the original does.</summary>
    private void AskBoot(int seat, SeatKind kind)
    {
        if (_net is null || (uint)seat >= (uint)_net.Setup.Seats.Count)
        {
            return;
        }

        // The lobby is built again after a pick, which takes a question away; it asks once built.
        _bootAsked = (seat, _net.Setup.Seats[seat].PeerId, kind);
    }

    /// <summary>
    /// Puts "Boot this Player?" (string 10006) with Yes and No over the lobby while the host has
    /// not answered; it goes when the person left meanwhile. Yes sends them away with the
    /// original's "The server has removed you from the game." (10007).
    /// </summary>
    private void AskBootAgain()
    {
        if (_bootAsked is not { } boot || _originalMenu is null)
        {
            return;
        }

        if (_net is not { IsHost: true, Match: null } net || (uint)boot.Seat >= (uint)net.Setup.Seats.Count
            || net.Setup.Seats[boot.Seat] is not { Kind: SeatKind.Human } held || held.PeerId != boot.Peer)
        {
            _bootAsked = null;
            return;
        }

        if (Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--lobby-chat-log"))
        {
            GD.Print($"Boot check: asking to boot {held.Name} from seat {boot.Seat + 1}, the seat to become {boot.Kind}.");
        }

        _originalMenu.Ask(
            MenuText(10006, "Boot this Player?"),
            (MenuText(30288, "Yes"), () =>
            {
                _bootAsked = null;
                _netLobby?.Boot(boot.Seat, boot.Peer, boot.Kind, MenuText(10007, "The server has removed you from the game."));
            }),
            (MenuText(30289, "No"), () => _bootAsked = null));
    }

    /// <summary>A string of the game's language files, or the English words when the game has none.</summary>
    private string MenuText(int id, string english) => _originalMenu?.TextOfString(id) is { Length: > 0 } text ? text : english;

    /// <summary>The main menu, without throwing away a match that is not running anyway.</summary>
    private void ShowMenuForLobby()
    {
        if (!_menu.Visible)
        {
            ShowMenu();
        }
    }

    /// <summary>
    /// The Invite Friends window: the online Steam friends, a click sends Steam's invite to this
    /// lobby. It works without the Steam overlay, which only appears when Steam started the game.
    /// </summary>
    private void OpenInviteWindow(int fontId)
    {
        if (_originalMenu is null || _net?.Transport is not SteamTransport steam)
        {
            _originalMenu?.SetNote("Invites need Steam: start Steam, then host again.");
            return;
        }

        var friends = new List<FriendEntry>();
        foreach ((ulong id, string name, bool inGame) in SteamService.OnlineFriends())
        {
            friends.Add(new FriendEntry(id, name, inGame ? "in OpenEDMW" : string.Empty));
        }

        _originalMenu.ShowFriendsWindow(
            friends,
            "Click a friend to invite them. They should have OpenEDMW running to join straight away.",
            fontId,
            friend =>
            {
                bool sent = SteamService.InviteToLobby(steam.Lobby, friend.Id);
                GD.Print($"Steam invite to {friend.Name}: {(sent ? "sent" : "refused")}.");
                return sent ? "invited" : "invite failed";
            });
    }

    /// <summary>Host: starts the match from the lobby on every computer.</summary>
    private void StartNetworkGame()
    {
        if (_net is null || _netLobby is null || !_net.IsHost)
        {
            return;
        }

        if (_net.Setup.IsSavedGame)
        {
            StartNetworkSave();
            return;
        }

        MatchRules rules = _netLobby.BuildRules(limit => (int)(GD.Randi() % (uint)limit));
        if (!_net.Start(1 + (int)(GD.Randi() % 999999), _netLobby.Tiles, _net.SuggestedInputDelay, rules))
        {
            _originalMenu?.SetNote("A match needs at least two players: open a seat for a friend or add a computer player.");
        }
    }

    /// <summary>Every computer builds the same map from the host's setup and plays its own seat.</summary>
    /// <summary>
    /// This computer's game drifted from the others' and they dropped it: the original's message
    /// box "You are out-of-synch with the game and have been dropped.  Game will exit when you
    /// click OK." (31710), and OK ends the match here.
    /// </summary>
    private void OnDroppedOutOfSync()
    {
        GD.Print($"Network match: this computer was out of step with the others and was dropped; frame {Engine.GetProcessFrames()}.");
        if (_hud is null)
        {
            Callable.From(LeaveForPostGame).CallDeferred();
            return;
        }

        _hud.Ask(
            MenuText(31710, "You are out-of-synch with the game and have been dropped.  Game will exit when you click OK."),
            (MenuText(30228, "OK"), () => Callable.From(LeaveForPostGame).CallDeferred()));
    }

    /// <summary>
    /// The host booted this computer because the match waited on it too long: the original's
    /// message box "You have been booted due to internet lag.  Game will exit after you click
    /// OK." (31711), and OK ends the match here.
    /// </summary>
    private void OnDroppedForLag()
    {
        GD.Print($"Network match: the host booted this computer for lag; frame {Engine.GetProcessFrames()}.");
        if (_hud is null)
        {
            Callable.From(LeaveForPostGame).CallDeferred();
            return;
        }

        _hud.Ask(
            MenuText(31711, "You have been booted due to internet lag.  Game will exit after you click OK."),
            (MenuText(30228, "OK"), () => Callable.From(LeaveForPostGame).CallDeferred()));
    }

    private void StartNetworkMatch(MatchSetup setup)
    {
        if (_net?.Match is not LockstepSession match)
        {
            return;
        }

        if (_netOverSteam && _net.Transport is SteamTransport steam)
        {
            SteamService.CloseLobby(steam.Lobby);
        }

        _terrainView.CheckOrderTick = int.TryParse(GetArgument("--net-order="), out int checkTick) ? checkTick : 0;
        _terrainView.CheckDriftTick = int.TryParse(GetArgument("--net-drift-at="), out int driftTick) ? driftTick : 0;
        string[] stall = (GetArgument("--net-stall-at=") ?? string.Empty).Split(',');
        _terrainView.CheckStallTick = stall.Length == 2 && int.TryParse(stall[0], out int stallTick) ? stallTick : 0;
        _terrainView.CheckStallSeconds = stall.Length == 2 && double.TryParse(stall[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double stallSeconds) ? stallSeconds : 0;
        match.DroppedOutOfSync -= OnDroppedOutOfSync;
        match.DroppedOutOfSync += OnDroppedOutOfSync;
        match.DroppedForLag -= OnDroppedForLag;
        match.DroppedForLag += OnDroppedForLag;
        if (int.TryParse(GetArgument("--net-lag-boot-ms="), out int lagBoot))
        {
            // Automated checks: how long the host waits on a person's computer before it boots them.
            match.LagBootMilliseconds = lagBoot;
        }

        if (int.TryParse(GetArgument("--net-host-silence-ms="), out int hostSilence))
        {
            // Automated checks: how long a joiner waits for a word from the host before the next person takes over.
            match.HostSilenceMilliseconds = hostSilence;
        }

        if (setup.SavedGame.Length > 0)
        {
            // A saved game continued: its own map and players, from where it was saved.
            StartNetworkSaveHere(setup, match);
            return;
        }

        IReadOnlyList<SeatInfo> players = setup.Players;
        var colors = new List<Color>();
        var nations = new List<int>();
        var names = new List<string>();
        var remote = new HashSet<int>();
        for (int i = 0; i < players.Count; i++)
        {
            SeatInfo seat = players[i];
            colors.Add(SkirmishLobby.Palette[Math.Clamp(seat.Color, 0, SkirmishLobby.Palette.Count - 1)]);
            nations.Add(Nation.ClampChoice(seat.Nation));
            names.Add(seat.Kind == SeatKind.Computer ? $"Computer {i + 1}" : seat.Name);
            if (seat.Kind == SeatKind.Human && i + 1 != match.LocalPlayer)
            {
                remote.Add(i + 1);
            }
        }

        _mapPicker = null;
        GD.Print($"Network match: seed {setup.Seed}, {setup.Tiles} tiles, {players.Count} players, this computer plays {match.LocalPlayer}{(match.IsHost ? " and hosts" : string.Empty)}, orders wait {match.InputDelay} turns{(match.IsHost ? $" (slowest recent ping {_net!.WorstRecentPing} ms)" : string.Empty)}.");
        // The host's lobby options and teams, the same on every computer; the computers' skill only matters where they think.
        SkirmishLobby options = _netLobby?.Options ?? new SkirmishLobby();
        _terrainView.Rules = setup.Rules ?? new MatchRules();
        _terrainView.StartSpeed = options.StartSpeed;
        _terrainView.ComputerDifficulty = options.Difficulty;
        // The host's "Record Game" records the match on every computer in it, each with every
        // player's orders (--net-record does it in automated checks).
        _terrainView.RecordTo = options.RecordGame || Array.Exists(OS.GetCmdlineUserArgs(), argument => argument == "--net-record") ? TerrainView.NewRecordingPath() : null;
        _replayOrders = null;
        StartSkirmish(setup.Tiles, players.Count, setup.Seed, (SkirmishMapType)setup.MapType, colors, nations, match.LocalPlayer, match, remote, names, options.Globe);
    }

    /// <summary>Leaves the network game, if any: the connection closes and the next match is local.</summary>
    private void LeaveMultiplayer()
    {
        _originalMenu?.CloseFriendsWindow();
        _lanBeacon?.Dispose();
        _lanBeacon = null;
        _connectingTo = null;
        _netReached = false;
        _net?.Dispose();
        _net = null;
        _netLobby = null;
        _netLobbyDirty = false;
        _netSavePicker = null;
        _netSavedPath = null;
        _terrainView.UseNetwork(null, null);
        if (_originalMenu is not null)
        {
            _originalMenu.RestingNote = string.Empty;
        }
    }
}
