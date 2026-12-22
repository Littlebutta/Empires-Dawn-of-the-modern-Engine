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
    public const int ProtocolVersion = 2;

    private readonly INetTransport _transport;
    private readonly string _localName;
    private readonly string _build;
    private readonly PacketWriter _writer = new();
    private bool _helloSent;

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

    /// <summary>Raised on a joiner when the host left before the match began.</summary>
    public event Action? HostLeft;

    /// <summary>The transport underneath.</summary>
    public INetTransport Transport => _transport;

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
    }

    /// <summary>Host: sets what sits in a seat that no person holds (open, closed or computer).</summary>
    public void SetSeatKind(int seat, SeatKind kind, string name = "")
    {
        if (!IsHost || Match is not null || (uint)seat >= (uint)Setup.Seats.Count || kind == SeatKind.Human || Setup.Seats[seat].Kind == SeatKind.Human)
        {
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

    /// <summary>Host: sends a person away and opens their seat.</summary>
    public void Kick(int seat)
    {
        if (!IsHost || (uint)seat >= (uint)Setup.Seats.Count || Setup.Seats[seat].Kind != SeatKind.Human || Setup.Seats[seat].PeerId == _transport.LocalId)
        {
            return;
        }

        ulong peer = Setup.Seats[seat].PeerId;
        Refuse(peer, "The host removed you from the game.");
        _transport.Disconnect(peer);
        Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Open, PeerId = 0, Name = string.Empty };
        Broadcast();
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
        if (!IsHost || Match is not null)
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
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Start);
        _writer.WriteByte((byte)inputDelay);
        Setup.Write(_writer);
        foreach (ulong peer in Joiners())
        {
            _transport.Send(peer, _writer.Written);
        }

        BeginMatch(inputDelay);
        return true;
    }

    /// <inheritdoc/>
    public void Dispose() => _transport.Dispose();

    private void HandleLobby(in NetEvent netEvent)
    {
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
                if (seat >= 0 && Match is null)
                {
                    ApplySeatChange(seat, reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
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
            case MessageType.Chat:
                string speaker = reader.ReadString();
                string said = reader.ReadString();
                int player = reader.ReadByte();
                var heardTo = (ChatTo)reader.ReadByte();
                ChatReceived?.Invoke(new ChatLine(speaker, said, player, heardTo > ChatTo.Custom ? ChatTo.All : heardTo, reader.ReadVarUInt()));
                break;
            case MessageType.Start:
                int inputDelay = reader.ReadByte();
                Setup = MatchSetup.Read(ref reader);
                BeginMatch(inputDelay);
                break;
        }
    }

    private void AdmitJoiner(ulong peer, int protocol, string build, string name)
    {
        if (protocol != ProtocolVersion || build != _build)
        {
            Refuse(peer, $"The host runs OpenEDMW {_build}; you run {build}. Both players need the same version.");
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
        if ((uint)seat >= (uint)Setup.Seats.Count || Match is not null)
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
            int seat = Setup.SeatOf(peer);
            if (seat >= 0 && Match is null)
            {
                string name = Setup.Seats[seat].Name;
                Setup.Seats[seat] = Setup.Seats[seat] with { Kind = SeatKind.Open, PeerId = 0, Name = string.Empty };
                Broadcast();
                Notice($"{name} left the game.");
            }
        }
        else if (peer == _transport.HostId && Match is null)
        {
            HostLeft?.Invoke();
        }
    }

    private void BeginMatch(int inputDelay)
    {
        Match = new LockstepSession(_transport, Setup, inputDelay);
        MatchStarted?.Invoke(Setup);
    }

    private void SendHello()
    {
        _helloSent = true;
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
