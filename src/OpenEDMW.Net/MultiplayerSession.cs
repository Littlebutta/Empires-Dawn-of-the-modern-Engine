namespace OpenEDMW.Net;

/// <summary>
/// One multiplayer game from the lobby to the end of the match, on top of any transport. The
/// host owns the lobby: joiners say hello, get a free open seat, may change their own nation,
/// colour and team, and receive every change. When the host starts, everyone gets the final
/// setup and the match runs through a <see cref="LockstepSession"/>.
/// </summary>
public sealed class MultiplayerSession : IDisposable
{
    /// <summary>Changes whenever the messages change; host and joiners must match.</summary>
    public const int ProtocolVersion = 9;

    /// <summary>
    /// How often the host checks each joiner's connection in the lobby, in milliseconds. The
    /// original's check (NEMPlayerConnectionCheck) runs inside its network library, whose pace is
    /// not known; two seconds keeps the column fresh at almost no cost.
    /// </summary>
    public const int DefaultPingMilliseconds = 2000;

    private readonly INetTransport _transport;
    private readonly string _localName;
    private readonly string _build;
    private readonly PacketWriter _writer = new();
    private readonly string[] _reservedNames = Enumerable.Repeat(string.Empty, MatchSetup.SeatCount).ToArray();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Dictionary<ulong, int> _peerPings = new();
    private readonly Dictionary<ulong, Queue<int>> _recentPings = new();
    private readonly int[] _seatPings = Enumerable.Repeat(-1, MatchSetup.SeatCount).ToArray();
    private long _nextPing;
    private bool _helloSent;
    private long _hostHeardAt;
    private bool _hostSilent;

    /// <summary>Starts a session; on the host the given setup is the lobby (the host's own seat must be in it).</summary>
    public MultiplayerSession(INetTransport transport, string localName, string build, MatchSetup? hostSetup = null)
    {
        _transport = transport;
        _localName = localName;
        _build = build;
        Setup = hostSetup ?? new MatchSetup();
        if (transport.IsHost)
        {
            Setup.HostId = transport.LocalId;
        }
    }

    /// <summary>Raised when the lobby changed (on joiners: when the host's new lobby arrived).</summary>
    public event Action? SetupChanged;

    /// <summary>
    /// Raised for each chat line: who said it, what, and who it is for. Every computer gets every
    /// line, as in the original; the screen shows a line only to the players it is for
    /// (<see cref="ChatLine.Reaches"/>).
    /// </summary>
    public event Action<ChatLine>? ChatReceived;

    /// <summary>Raised when the match starts; <see cref="Match"/> is ready by then.</summary>
    public event Action<MatchSetup>? MatchStarted;

    /// <summary>Raised on a joiner the host turned away, with the reason.</summary>
    public event Action<string>? Refused;

    /// <summary>
    /// How long a joiner in the lobby waits for a word from the host before it takes the host for
    /// gone: 60 s. The host pings everyone every <see cref="DefaultPingMilliseconds"/>, so only a
    /// host whose program froze or whose line died without closing (a lost internet connection
    /// closes nothing) stays silent; the long wait leaves room for a saved game on a slow line,
    /// which comes whole in the start message.
    /// </summary>
    public const int DefaultHostSilenceMilliseconds = 60000;

    /// <summary>Raised on a joiner when the host left before the match began, or fell silent for <see cref="HostSilenceMilliseconds"/>.</summary>
    public event Action? HostLeft;

    /// <summary>How long a joiner waits for a word from the host in the lobby: <see cref="DefaultHostSilenceMilliseconds"/>.</summary>
    public int HostSilenceMilliseconds { get; set; } = DefaultHostSilenceMilliseconds;

    /// <summary>True on a joiner that gave up on a host that said nothing for <see cref="HostSilenceMilliseconds"/>.</summary>
    public bool HostWentSilent => _hostSilent;

    /// <summary>
    /// Raised on a joiner when the host saved the match: the name and the tick it was saved on,
    /// so that every computer keeps the same saved game, as in the original.
    /// </summary>
    public event Action<string, int>? SaveRequested;

    /// <summary>Raised when a seat's ping changed (on joiners: when the host's new pings arrived).</summary>
    public event Action? PingsChanged;

    /// <summary>The transport underneath.</summary>
    public INetTransport Transport => _transport;

    /// <summary>Host: milliseconds between connection checks in the lobby (tests use 0: every poll).</summary>
    public int PingMilliseconds { get; set; } = DefaultPingMilliseconds;

    /// <summary>
    /// How long a message takes to the host and back for the person in a seat, in milliseconds;
    /// -1 for the host's own seat, a seat that holds no person, or one not measured yet.
    /// </summary>
    public int PingOf(int seat) => (uint)seat < (uint)_seatPings.Length ? _seatPings[seat] : -1;

    /// <summary>How many of each person's latest pings <see cref="WorstRecentPing"/> looks at: about ten seconds of them.</summary>
    public const int RecentPings = 5;

    /// <summary>
    /// Host: the slowest of the latest <see cref="RecentPings"/> pings of every person in the lobby, in
    /// milliseconds; 0 with nobody else in it; -1 while someone's ping is not measured yet.
    /// </summary>
    public int WorstRecentPing
    {
        get
        {
            int worst = 0;
            foreach (SeatInfo seat in Setup.Seats)
            {
                if (seat.Kind != SeatKind.Human || seat.PeerId == _transport.LocalId)
                {
                    continue;
                }

                if (!_recentPings.TryGetValue(seat.PeerId, out Queue<int>? pings) || pings.Count == 0)
                {
                    return -1;
                }

                foreach (int ping in pings)
                {
                    worst = Math.Max(worst, ping);
                }
            }

            return worst;
        }
    }

    /// <summary>Host: the input delay that suits the people in the lobby (<see cref="LockstepSession.InputDelayFor"/>).</summary>
    public int SuggestedInputDelay => LockstepSession.InputDelayFor(WorstRecentPing);

    /// <summary>True on the host.</summary>
    public bool IsHost => _transport.IsHost;

    /// <summary>The lobby: on the host the real one, on joiners the latest copy from the host.</summary>
    public MatchSetup Setup { get; private set; }

    /// <summary>True on a joiner once the host gave it a seat; always true on the host.</summary>
    public bool Seated => IsHost || Setup.SeatOf(_transport.LocalId) >= 0;

    /// <summary>The running match; null in the lobby.</summary>
    public LockstepSession? Match { get; private set; }

    /// <summary>Why the host turned this joiner away; null when it did not.</summary>
    public string? RefusedReason { get; private set; }

    /// <summary>Reads everything the transport has: lobby messages here, match messages in <see cref="Match"/>.</summary>
    public void Poll()
    {
        _transport.Poll();
        if (!IsHost && !_helloSent && _transport.HostId != 0)
        {
            SendHello();
        }

        while (_transport.TryReceive(out NetEvent netEvent))
        {
            if (Match is not null && Match.Handle(netEvent))
            {
                continue;
            }

            try
            {
                HandleLobby(netEvent);
            }
            catch (InvalidDataException)
            {
                // Damaged lobby messages are dropped.
            }
        }

        Match?.Flush();
        if (IsHost && Match is null)
        {
            CheckConnections();
        }
        else if (Match is null)
        {
            CheckHostHeard();
        }
    }

    /// <summary>Host: sets what sits in a seat that no person holds (open, closed or computer).</summary>
    public void SetSeatKind(int seat, SeatKind kind, string name = "")
    {
        if (!IsHost || Match is not null || (uint)seat >= (uint)Setup.Seats.Count || kind == SeatKind.Human || Setup.Seats[seat].Kind == SeatKind.Human || Setup.IsSavedGame)
        {
            // A saved game's seats are the saved game's own.
            return;
        }

        Setup.Seats[seat] = Setup.Seats[seat] with { Kind = kind, PeerId = 0, Name = kind == SeatKind.Computer ? name : string.Empty };
        Broadcast();
    }

    /// <summary>Host: puts a person into a seat by hand (the host itself when the lobby is made).</summary>
    public void SeatPerson(int seat, ulong peer, string name)
    {
        if (!IsHost || (uint)seat >= (uint)Setup.Seats.Count)
        {
            return;
        }

        Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Human, PeerId = peer, Name = name };
        Broadcast();
    }

    /// <summary>Host: changes any seat's nation, colour and team. Joiners: asks the host to change their own.</summary>
    public void ChangeSeat(int seat, int nation, int color, int team)
    {
        if (IsHost)
        {
            ApplySeatChange(seat, nation, color, team);
            return;
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.SeatRequest);
        _writer.WriteByte((byte)nation);
        _writer.WriteByte((byte)color);
        _writer.WriteByte((byte)team);
        _transport.Send(_transport.HostId, _writer.Written);
    }

    /// <summary>Host: changes the map type and size.</summary>
    public void SetMap(int mapType, int sizeIndex)
    {
        if (!IsHost || Match is not null)
        {
            return;
        }

        Setup.MapType = mapType;
        Setup.SizeIndex = sizeIndex;
        Broadcast();
    }

    /// <summary>Host: changes the lobby's game options (stored by the client, passed on as they are).</summary>
    public void SetOptions(byte[] options)
    {
        if (!IsHost || Match is not null)
        {
            return;
        }

        Setup.Options = options;
        Broadcast();
    }

    /// <summary>
    /// Host: sends a person away and opens their seat; <paramref name="reason"/> is what their
    /// screen says (the original: "The server has removed you from the game.").
    /// </summary>
    public void Kick(int seat, string? reason = null)
    {
        if (!IsHost || (uint)seat >= (uint)Setup.Seats.Count || Setup.Seats[seat].Kind != SeatKind.Human || Setup.Seats[seat].PeerId == _transport.LocalId)
        {
            return;
        }

        ulong peer = Setup.Seats[seat].PeerId;
        string name = Setup.Seats[seat].Name;
        Refuse(peer, string.IsNullOrWhiteSpace(reason) ? "The host removed you from the game." : reason);
        _transport.Disconnect(peer);
        _peerPings.Remove(peer);
        _recentPings.Remove(peer);
        Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Open, PeerId = 0, Name = ReservedName(seat) };
        Broadcast();
        Notice($"{name} was removed from the game.");
    }

    /// <summary>
    /// Sends a chat line: to everyone, or in a match to the speaker's allies, enemies or chosen
    /// players (<paramref name="customPlayers"/>, one bit per player number, for <see cref="ChatTo.Custom"/>).
    /// </summary>
    public void Say(string text, ChatTo to = ChatTo.All, uint customPlayers = 0)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (IsHost)
        {
            var line = new ChatLine(_localName, Cut(text), Match is null ? 0 : Setup.PlayerOf(_transport.LocalId), to, customPlayers);
            SendChat(line);
            ChatReceived?.Invoke(line);
        }
        else
        {
            _writer.Clear();
            _writer.WriteByte((byte)MessageType.Chat);
            _writer.WriteString(_localName);
            _writer.WriteString(Cut(text));
            _writer.WriteByte((byte)to);
            _writer.WriteVarUInt(customPlayers);
            _transport.Send(_transport.HostId, _writer.Written);
        }
    }

    /// <summary>
    /// Host: starts the match on the given map; open seats are closed first. False when fewer
    /// than two players would play.
    /// </summary>
    public bool Start(int seed, int tiles, int inputDelay = LockstepSession.DefaultInputDelay, OpenEDMW.Sim.MatchRules? rules = null)
    {
        if (!IsHost || Match is not null || Setup.IsSavedGame)
        {
            return false;
        }

        for (int seat = 0; seat < Setup.Seats.Count; seat++)
        {
            if (Setup.Seats[seat].Kind == SeatKind.Open)
            {
                Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Closed };
            }
        }

        if (Setup.Players.Count < 2)
        {
            Broadcast();
            return false;
        }

        Setup.Seed = seed;
        Setup.Tiles = tiles;
        Setup.Rules = rules;
        Setup.ResumeTick = 0;
        Setup.SavedGame = Array.Empty<byte>();
        SendStart(inputDelay);
        return true;
    }

    /// <summary>
    /// Host: sets the lobby up to continue a saved game, as the original's "Saved Game" game
    /// type does. <paramref name="players"/> are the saved game's players in player order: the
    /// host's own player as a person in the host's seat, computer players as computers, and
    /// every other person's player as an open seat carrying that person's name. They take the
    /// first seats; the rest close. People already in the lobby move into the seats kept for
    /// their names, else into any seat left for a person; anyone left over is turned away.
    /// </summary>
    public void UseSavedGame(string name, string info, IReadOnlyList<SeatInfo> players)
    {
        if (!IsHost || Match is not null || name.Length == 0)
        {
            return;
        }

        List<(ulong Peer, string Name, int Seat)> waiting = PeopleWaiting();
        Setup.SavedGameName = name;
        Setup.SavedGameInfo = info;
        for (int seat = 0; seat < Setup.Seats.Count; seat++)
        {
            SeatInfo given = seat < players.Count ? players[seat] : new SeatInfo(SeatKind.Closed, 0, string.Empty, 0, seat % 30, 0);
            if (given.Kind == SeatKind.Human)
            {
                given = given with { PeerId = _transport.LocalId, Name = _localName };
            }

            Setup.Seats[seat] = given;
            _reservedNames[seat] = given.Kind == SeatKind.Open ? given.Name : string.Empty;
        }

        // Nobody has a seat in the new layout yet.
        for (int i = 0; i < waiting.Count; i++)
        {
            waiting[i] = (waiting[i].Peer, waiting[i].Name, -1);
        }

        SeatSavedGamePeople(waiting);
        Broadcast();
    }

    /// <summary>Host: back to a new match on a random map; the seats stay as they are, the kept ones open to anyone.</summary>
    public void ClearSavedGame()
    {
        if (!IsHost || Match is not null || !Setup.IsSavedGame)
        {
            return;
        }

        Setup.SavedGameName = string.Empty;
        Setup.SavedGameInfo = string.Empty;
        for (int seat = 0; seat < Setup.Seats.Count; seat++)
        {
            _reservedNames[seat] = string.Empty;
            if (Setup.Seats[seat].Kind == SeatKind.Open)
            {
                Setup.Seats[seat] = Setup.Seats[seat] with { Name = string.Empty };
            }
        }

        Broadcast();
    }

    /// <summary>
    /// Host: starts the saved game chosen with <see cref="UseSavedGame"/>, from the tick it was
    /// saved on; <paramref name="savedGame"/> goes to every computer. False, with the reason,
    /// while a person the saved game needs is missing: as in the original, every player must be
    /// there to continue a saved multiplayer game.
    /// </summary>
    public bool StartSaved(byte[] savedGame, int resumeTick, out string problem, int inputDelay = LockstepSession.DefaultInputDelay)
    {
        problem = string.Empty;
        if (!IsHost || Match is not null || !Setup.IsSavedGame)
        {
            problem = "Choose a saved game first.";
            return false;
        }

        int needed = 0;
        int present = 0;
        foreach (SeatInfo seat in Setup.Seats)
        {
            needed += seat.Kind is SeatKind.Human or SeatKind.Open ? 1 : 0;
            present += seat.Kind == SeatKind.Human ? 1 : 0;
        }

        if (present < needed)
        {
            // "This saved game requires %d players, the lobby contains only %d" (string 10038)
            problem = $"This saved game requires {needed} players, the lobby contains only {present}.";
            return false;
        }

        Setup.ResumeTick = Math.Max(0, resumeTick);
        Setup.SavedGame = savedGame;
        SendStart(inputDelay);
        return true;
    }

    /// <summary>Host, in a match: tells everyone the game was saved under a name at a tick, so they save it too.</summary>
    public void SendSavedGame(string name, int tick)
    {
        if (!IsHost || Match is null)
        {
            return;
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.SavedGame);
        _writer.WriteString(Cut(name));
        _writer.WriteVarInt(tick);
        foreach (ulong peer in Joiners())
        {
            _transport.Send(peer, _writer.Written);
        }
    }

    private void SendStart(int inputDelay)
    {
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Start);
        _writer.WriteByte((byte)inputDelay);
        Setup.Write(_writer);
        _writer.WriteVarInt(Setup.ResumeTick);
        _writer.WriteBytes(Setup.SavedGame);
        foreach (ulong peer in Joiners())
        {
            _transport.Send(peer, _writer.Written);
        }

        BeginMatch(inputDelay);
    }

    /// <summary>The people in the lobby other than the host, with their seats.</summary>
    private List<(ulong Peer, string Name, int Seat)> PeopleWaiting()
    {
        var people = new List<(ulong Peer, string Name, int Seat)>();
        for (int seat = 0; seat < Setup.Seats.Count; seat++)
        {
            SeatInfo info = Setup.Seats[seat];
            if (info.Kind == SeatKind.Human && info.PeerId != _transport.LocalId)
            {
                people.Add((info.PeerId, info.Name, seat));
            }
        }

        return people;
    }

    /// <summary>
    /// Seats the people of a saved game's lobby: everyone whose name the saved game keeps a seat
    /// for sits there; the others keep the seat they had if it is still free, else take the
    /// first seat left for a person. Whoever finds none is turned away.
    /// </summary>
    private void SeatSavedGamePeople(List<(ulong Peer, string Name, int Seat)> people)
    {
        for (int seat = 0; seat < Setup.Seats.Count; seat++)
        {
            if (_reservedNames[seat].Length > 0)
            {
                Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Open, PeerId = 0, Name = _reservedNames[seat] };
            }
        }

        var placed = new int[people.Count];
        Array.Fill(placed, -1);
        for (int i = 0; i < people.Count; i++)
        {
            for (int seat = 0; seat < Setup.Seats.Count && placed[i] < 0; seat++)
            {
                if (Setup.Seats[seat].Kind == SeatKind.Open && string.Equals(_reservedNames[seat], people[i].Name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    placed[i] = seat;
                    Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Human, PeerId = people[i].Peer, Name = people[i].Name };
                }
            }
        }

        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < people.Count; i++)
            {
                if (placed[i] >= 0)
                {
                    continue;
                }

                int seat = pass == 0
                    ? (people[i].Seat >= 0 && Setup.Seats[people[i].Seat].Kind == SeatKind.Open ? people[i].Seat : -1)
                    : Setup.Seats.FindIndex(each => each.Kind == SeatKind.Open);
                if (seat >= 0)
                {
                    placed[i] = seat;
                    Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Human, PeerId = people[i].Peer, Name = people[i].Name };
                }
                else if (pass == 1)
                {
                    // "There are too many players in the lobby to play this saved game." (string 10034)
                    Refuse(people[i].Peer, "There are too many players in the lobby to play this saved game.");
                    _transport.Disconnect(people[i].Peer);
                }
            }
        }
    }

    /// <summary>The name a saved game keeps a seat under; empty outside saved games.</summary>
    private string ReservedName(int seat) => Setup.IsSavedGame && (uint)seat < (uint)_reservedNames.Length ? _reservedNames[seat] : string.Empty;

    /// <inheritdoc/>
    public void Dispose() => _transport.Dispose();

    private void HandleLobby(in NetEvent netEvent)
    {
        if (!IsHost && netEvent.Peer == _transport.HostId)
        {
            _hostHeardAt = _clock.ElapsedMilliseconds;
        }

        switch (netEvent.Kind)
        {
            case NetEventKind.Connected:
                if (!IsHost && netEvent.Peer == _transport.HostId && !_helloSent)
                {
                    SendHello();
                }

                return;
            case NetEventKind.Disconnected:
                LobbyPeerGone(netEvent.Peer);
                return;
        }

        if (netEvent.Data.Length == 0)
        {
            return;
        }

        var reader = new PacketReader(netEvent.Data);
        var type = (MessageType)reader.ReadByte();
        if (IsHost)
        {
            HostReceive(netEvent.Peer, type, ref reader);
        }
        else if (netEvent.Peer == _transport.HostId)
        {
            JoinerReceive(type, ref reader);
        }
    }

    private void HostReceive(ulong peer, MessageType type, ref PacketReader reader)
    {
        switch (type)
        {
            case MessageType.Hello:
                int protocol = reader.ReadInt32();
                string build = reader.ReadString();
                string name = reader.ReadString();
                AdmitJoiner(peer, protocol, build, name);
                break;
            case MessageType.SeatRequest:
                int seat = Setup.SeatOf(peer);
                if (seat >= 0 && Match is null && !Setup.IsSavedGame)
                {
                    ApplySeatChange(seat, reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                }

                break;
            case MessageType.Pong:
                uint taken = (uint)_clock.ElapsedMilliseconds - reader.ReadVarUInt();
                if (taken < 60_000 && Setup.SeatOf(peer) >= 0)
                {
                    _peerPings[peer] = (int)taken;
                    if (!_recentPings.TryGetValue(peer, out Queue<int>? recent))
                    {
                        recent = new Queue<int>(RecentPings + 1);
                        _recentPings[peer] = recent;
                    }

                    recent.Enqueue((int)taken);
                    while (recent.Count > RecentPings)
                    {
                        recent.Dequeue();
                    }

                    SeatPings();
                }

                break;
            case MessageType.Chat:
                int from = Setup.SeatOf(peer);
                reader.ReadString();
                string text = reader.ReadString();
                var to = (ChatTo)reader.ReadByte();
                uint customPlayers = reader.ReadVarUInt();
                if (from >= 0)
                {
                    // The name and the player come from the seat, so nobody can speak for someone else.
                    var line = new ChatLine(Setup.Seats[from].Name, Cut(text), Match is null ? 0 : Setup.PlayerOf(peer), to > ChatTo.Custom ? ChatTo.All : to, customPlayers);
                    SendChat(line);
                    ChatReceived?.Invoke(line);
                }

                break;
        }
    }

    private void JoinerReceive(MessageType type, ref PacketReader reader)
    {
        switch (type)
        {
            case MessageType.Refused:
                RefusedReason = reader.ReadString();
                Refused?.Invoke(RefusedReason);
                break;
            case MessageType.LobbyState:
                Setup = MatchSetup.Read(ref reader);
                SetupChanged?.Invoke();
                break;
            case MessageType.Ping:
                // Straight back to the host, as the original answers its connection check.
                uint clock = reader.ReadVarUInt();
                _writer.Clear();
                _writer.WriteByte((byte)MessageType.Pong);
                _writer.WriteVarUInt(clock);
                _transport.Send(_transport.HostId, _writer.Written);
                break;
            case MessageType.Pings:
                int count = Math.Min((int)reader.ReadByte(), _seatPings.Length);
                bool changed = false;
                for (int seat = 0; seat < count; seat++)
                {
                    int ping = (int)Math.Min(reader.ReadVarUInt(), 60_001u) - 1;
                    changed |= _seatPings[seat] != ping;
                    _seatPings[seat] = ping;
                }

                if (changed)
                {
                    PingsChanged?.Invoke();
                }

                break;
            case MessageType.Chat:
                string speaker = reader.ReadString();
                string said = reader.ReadString();
                int player = reader.ReadByte();
                var heardTo = (ChatTo)reader.ReadByte();
                ChatReceived?.Invoke(new ChatLine(speaker, said, player, heardTo > ChatTo.Custom ? ChatTo.All : heardTo, reader.ReadVarUInt()));
                break;
            case MessageType.Start:
                int inputDelay = reader.ReadByte();
                MatchSetup started = MatchSetup.Read(ref reader);
                started.ResumeTick = Math.Max(0, reader.ReadVarInt());
                started.SavedGame = reader.ReadBytes();
                Setup = started;
                BeginMatch(inputDelay);
                break;
            case MessageType.SavedGame when Match is not null:
                string saveName = reader.ReadString();
                int savedTick = reader.ReadVarInt();
                SaveRequested?.Invoke(saveName, savedTick);
                break;
        }
    }

    private void AdmitJoiner(ulong peer, int protocol, string build, string name)
    {
        string? mismatch = BuildStamp.Mismatch(_build, build);
        if (protocol != ProtocolVersion || mismatch is not null)
        {
            Refuse(peer, mismatch ?? "The host runs another version of OpenEDMW. Everyone needs the same version: update OpenEDMW with its launcher.");
            return;
        }

        if (Match is not null)
        {
            Refuse(peer, "The match has already started.");
            return;
        }

        if (Setup.SeatOf(peer) >= 0)
        {
            Broadcast();
            return;
        }

        if (Setup.IsSavedGame)
        {
            // A saved game keeps each person's seat under their name, and someone sitting in it
            // for them moves over; anyone may take a seat left over (the original turns away a
            // name the saved game lacks, string 10090).
            string person = string.IsNullOrWhiteSpace(name) ? "Player" : name.Trim();
            List<(ulong Peer, string Name, int Seat)> people = PeopleWaiting();
            people.Add((peer, person, -1));
            SeatSavedGamePeople(people);
            Broadcast();
            if (Setup.SeatOf(peer) >= 0)
            {
                Notice($"{person} joined the game.");
            }

            return;
        }

        int seat = Setup.Seats.FindIndex(each => each.Kind == SeatKind.Open);
        if (seat < 0)
        {
            Refuse(peer, "The game is full: the host has no open seat.");
            return;
        }

        string shown = string.IsNullOrWhiteSpace(name) ? $"Player {seat + 1}" : name.Trim();
        Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Human, PeerId = peer, Name = shown };
        TakeFreeColor(seat);
        Broadcast();
        Notice($"{shown} joined the game.");
    }

    private void ApplySeatChange(int seat, int nation, int color, int team)
    {
        if ((uint)seat >= (uint)Setup.Seats.Count || Match is not null || Setup.IsSavedGame)
        {
            return;
        }

        SeatInfo current = Setup.Seats[seat];
        if (color != current.Color && color is >= 0 and < 30)
        {
            // Two players never share a colour: whoever had it gets this seat's old one.
            for (int other = 0; other < Setup.Seats.Count; other++)
            {
                if (other != seat && Setup.Seats[other].Plays && Setup.Seats[other].Color == color)
                {
                    Setup.Seats[other] = Setup.Seats[other] with { Color = current.Color };
                }
            }
        }

        Setup.Seats[seat] = current with
        {
            Nation = Math.Max(0, nation),
            Color = color is >= 0 and < 30 ? color : current.Color,
            Team = Math.Clamp(team, 0, 11),
        };
        Broadcast();
    }

    private void TakeFreeColor(int seat)
    {
        var used = new HashSet<int>();
        for (int other = 0; other < Setup.Seats.Count; other++)
        {
            if (other != seat && Setup.Seats[other].Plays)
            {
                used.Add(Setup.Seats[other].Color);
            }
        }

        int color = Setup.Seats[seat].Color;
        for (int step = 0; step < 30 && used.Contains(color); step++)
        {
            color = (color + 1) % 30;
        }

        Setup.Seats[seat] = Setup.Seats[seat] with { Color = color };
    }

    private void LobbyPeerGone(ulong peer)
    {
        if (IsHost)
        {
            _peerPings.Remove(peer);
            _recentPings.Remove(peer);
            int seat = Setup.SeatOf(peer);
            if (seat >= 0 && Match is null)
            {
                string name = Setup.Seats[seat].Name;
                Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Open, PeerId = 0, Name = ReservedName(seat) };
                Broadcast();
                Notice($"{name} left the game.");
            }
        }
        else if (peer == _transport.HostId && Match is null && RefusedReason is null)
        {
            // A joiner the host turned away already knows why; the line closing after it says nothing new.
            HostLeft?.Invoke();
        }
    }

    private void BeginMatch(int inputDelay)
    {
        Match = new LockstepSession(_transport, Setup, inputDelay);
        MatchStarted?.Invoke(Setup);
    }

    /// <summary>
    /// Joiner, in the lobby: a host that has said nothing for <see cref="HostSilenceMilliseconds"/>
    /// since the hello went out is taken for gone, as if its line had closed, so the person is not
    /// left in a lobby that never starts.
    /// </summary>
    private void CheckHostHeard()
    {
        if (!_helloSent || _hostSilent || RefusedReason is not null)
        {
            return;
        }

        if (_clock.ElapsedMilliseconds - _hostHeardAt < HostSilenceMilliseconds)
        {
            return;
        }

        _hostSilent = true;
        ulong host = _transport.HostId;
        if (host != 0)
        {
            _transport.Disconnect(host);
        }

        HostLeft?.Invoke();
    }

    private void SendHello()
    {
        _helloSent = true;
        _hostHeardAt = _clock.ElapsedMilliseconds;
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Hello);
        _writer.WriteInt32(ProtocolVersion);
        _writer.WriteString(_build);
        _writer.WriteString(_localName);
        _transport.Send(_transport.HostId, _writer.Written);
    }

    private void Refuse(ulong peer, string reason)
    {
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Refused);
        _writer.WriteString(reason);
        _transport.Send(peer, _writer.Written);
    }

    /// <summary>Host: a line of its own (someone joined or left) for everyone.</summary>
    private void Notice(string text)
    {
        var line = new ChatLine(string.Empty, text);
        SendChat(line);
        ChatReceived?.Invoke(line);
    }

    private static string Cut(string text) => text.Length > 500 ? text[..500] : text;

    private void SendChat(ChatLine line)
    {
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Chat);
        _writer.WriteString(line.Speaker);
        _writer.WriteString(Cut(line.Text));
        _writer.WriteByte((byte)Math.Clamp(line.Player, 0, byte.MaxValue));
        _writer.WriteByte((byte)line.To);
        _writer.WriteVarUInt(line.CustomPlayers);
        foreach (ulong peer in Joiners())
        {
            _transport.Send(peer, _writer.Written);
        }
    }

    /// <summary>
    /// Host, in the lobby: every <see cref="PingMilliseconds"/> tells everyone the pings measured
    /// so far and sends each joiner the clock to send back.
    /// </summary>
    private void CheckConnections()
    {
        long now = _clock.ElapsedMilliseconds;
        if (now < _nextPing)
        {
            return;
        }

        _nextPing = now + PingMilliseconds;
        List<ulong> joiners = Joiners();
        if (joiners.Count == 0)
        {
            return;
        }

        SeatPings();
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Pings);
        _writer.WriteByte((byte)_seatPings.Length);
        foreach (int ping in _seatPings)
        {
            _writer.WriteVarUInt((uint)(ping + 1));
        }

        foreach (ulong peer in joiners)
        {
            _transport.Send(peer, _writer.Written);
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Ping);
        _writer.WriteVarUInt((uint)now);
        foreach (ulong peer in joiners)
        {
            _transport.Send(peer, _writer.Written);
        }
    }

    /// <summary>Host: each seat's ping from the pings of the people in them; raises <see cref="PingsChanged"/> when one changed.</summary>
    private void SeatPings()
    {
        bool changed = false;
        for (int seat = 0; seat < _seatPings.Length; seat++)
        {
            int ping = -1;
            if (seat < Setup.Seats.Count && Setup.Seats[seat] is { Kind: SeatKind.Human } held && held.PeerId != _transport.LocalId
                && _peerPings.TryGetValue(held.PeerId, out int measured))
            {
                ping = measured;
            }

            changed |= _seatPings[seat] != ping;
            _seatPings[seat] = ping;
        }

        if (changed)
        {
            PingsChanged?.Invoke();
        }
    }

    private void Broadcast()
    {
        SetupChanged?.Invoke();
        if (!IsHost)
        {
            return;
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.LobbyState);
        Setup.Write(_writer);
        foreach (ulong peer in Joiners())
        {
            _transport.Send(peer, _writer.Written);
        }
    }

    private List<ulong> Joiners()
    {
        var peers = new List<ulong>();
        foreach (SeatInfo seat in Setup.Seats)
        {
            if (seat.Kind == SeatKind.Human && seat.PeerId != _transport.LocalId && seat.PeerId != 0)
            {
                peers.Add(seat.PeerId);
            }
        }

        return peers;
    }
}
