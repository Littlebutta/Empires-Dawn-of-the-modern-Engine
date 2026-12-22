using System.Diagnostics;
using OpenEDMW.Sim;

namespace OpenEDMW.Net;

/// <summary>Where a match stands with its host after the host left.</summary>
public enum HostChange
{
    /// <summary>The match has its host.</summary>
    None,

    /// <summary>This computer took over as host and waits for the others to come back.</summary>
    TakingOver,

    /// <summary>This computer is turning to the person who takes over.</summary>
    Following,
}

/// <summary>
/// Keeps the simulations of every computer in a match ticking in step. Time is cut into turns of
/// <see cref="TicksPerTurn"/> ticks. Nobody's command runs at once: the host gathers what
/// everyone ordered and seals it into a turn <see cref="InputDelay"/> turns ahead, then sends
/// that turn to every joiner. A computer may only start a turn whose commands it holds, so all
/// computers run the same commands on the same tick and their games stay identical. Joiners
/// tell the host the game's checksum as they start turns; the host compares them with its own
/// to notice at once when a game drifts. The host does not run more than
/// <see cref="MaxLeadTurns"/> ahead of the slowest joiner.
/// <para>
/// When the host leaves, the match goes on as in the original: the first person left in player
/// order takes over ("You are being promoted to host"), the others connect to them ("Attempting
/// to connect to the new host"), and everyone hands the new host the sealed turns they hold, so
/// a turn the old host sent to some but not all reaches everybody before any new turn is sealed.
/// The old host's player drops out of the match, and the new host runs the computer players.
/// </para>
/// </summary>
public sealed class LockstepSession
{
    /// <summary>Ticks in one turn (100 ms at 20 ticks per second).</summary>
    public const int TicksPerTurn = 2;

    /// <summary>Turns between giving an order and seeing it carried out, unless set otherwise.</summary>
    public const int DefaultInputDelay = 3;

    /// <summary>How many turns the host may run ahead of the slowest joiner before it waits.</summary>
    public const int MaxLeadTurns = 15;

    /// <summary>Checksums are compared every this many turns.</summary>
    public const int ChecksumTurns = 5;

    /// <summary>How many started turns every computer keeps, to hand to a new host.</summary>
    public const int HistoryTurns = 64;

    /// <summary>How long a new host waits for the others to come back before it goes on without them.</summary>
    public const double RejoinSeconds = 20;

    /// <summary>How many times each person may pause a network match: the original's limit of 4.</summary>
    public const int PausesPerPlayer = 4;

    private readonly INetTransport _transport;
    private readonly Dictionary<ulong, HashSet<int>> _rights;
    private readonly Dictionary<ulong, string> _names = new();
    private readonly Dictionary<int, List<PlayerCommand>> _bundles = new();
    private readonly Dictionary<int, List<PlayerCommand>> _history = new();
    private readonly List<PlayerCommand> _pending = new();
    private readonly Dictionary<ulong, int> _acked = new();
    private readonly Dictionary<int, ulong> _checksums = new();
    private readonly Dictionary<(ulong Peer, int Turn), ulong> _peerChecksums = new();
    private readonly PacketWriter _writer = new();
    private readonly int _firstTurn;
    private int _highestBundle = -1;
    private int _lastStarted;

    /// <summary>Every person's computer, player and name, in player order: who takes over if the host leaves.</summary>
    private readonly List<(ulong Peer, int Player, string Name)> _people = new();

    /// <summary>The computer players: the host gives their orders.</summary>
    private readonly List<int> _computerPlayers = new();

    /// <summary>Computers known to have left the match.</summary>
    private readonly HashSet<ulong> _departed = new();

    /// <summary>Where the host reached each person's computer (from <see cref="MessageType.Addresses"/>).</summary>
    private readonly Dictionary<ulong, string> _addresses = new();

    /// <summary>A new host: the computers it waits for, and those back with the highest turn they hold.</summary>
    private readonly HashSet<ulong> _expected = new();
    private readonly Dictionary<ulong, int> _rejoined = new();

    /// <summary>Players to drop out once the new host has everyone back: the old host's and anyone who never came back.</summary>
    private readonly List<int> _dropping = new();
    private readonly Stopwatch _changeClock = new();

    /// <summary>Turns everyone stops before, and whose pause it is: sealed into the turn like its orders.</summary>
    private readonly Dictionary<int, int> _pauseTurns = new();

    /// <summary>Host: how many pauses each player has used.</summary>
    private readonly Dictionary<int, int> _pausesUsed = new();

    /// <summary>Host: the player whose pause goes into the next sealed turn; 0 for none.</summary>
    private int _pauseNext;
    private ulong _oldHost;
    private ulong _newHost;
    private bool _rejoinSent;

    /// <summary>
    /// Starts a match session; every human seat's peer must already be connected on the host.
    /// A continued saved game (<see cref="MatchSetup.ResumeTick"/>) starts its turns where the
    /// saved game was left: each computer first runs the saved orders up to that tick alone.
    /// </summary>
    public LockstepSession(INetTransport transport, MatchSetup setup, int inputDelay = DefaultInputDelay)
    {
        _transport = transport;
        _rights = setup.CommandRights();
        InputDelay = Math.Max(1, inputDelay);
        LocalPlayer = setup.PlayerOf(transport.LocalId);
        ResumeTick = Math.Max(0, setup.ResumeTick);
        _firstTurn = (ResumeTick + TicksPerTurn - 1) / TicksPerTurn;
        _lastStarted = _firstTurn - 1;
        int player = 0;
        foreach (SeatInfo seat in setup.Seats)
        {
            if (seat.Plays)
            {
                player++;
                if (seat.Kind == SeatKind.Human)
                {
                    _people.Add((seat.PeerId, player, seat.Name));
                }
                else
                {
                    _computerPlayers.Add(player);
                }
            }

            if (seat.Kind == SeatKind.Human && seat.PeerId != setup.HostId)
            {
                _names[seat.PeerId] = seat.Name;
                if (transport.IsHost)
                {
                    _acked[seat.PeerId] = _firstTurn - 1;
                }
            }
        }

        if (transport.IsHost)
        {
            SendAddresses();
        }
    }

    /// <summary>
    /// The tick the session's turns start from: 0 for a new match, the saved tick for a continued
    /// saved game. Nobody's orders run on the first <see cref="InputDelay"/> turns from there.
    /// </summary>
    public int ResumeTick { get; }

    /// <summary>Raised when the games drifted apart: the turn, and the player whose game differs from the host's.</summary>
    public event Action<int, int>? DesyncDetected;

    /// <summary>Raised when a person's computer left the match: their player number.</summary>
    public event Action<int>? PlayerLeft;

    /// <summary>Raised on a joiner when the host can no longer be reached and nobody can take over; the match cannot go on.</summary>
    public event Action? HostLost;

    /// <summary>
    /// Raised when the host left and someone takes over: the old host's name, the new host's, and
    /// whether it is this computer. Raised again if the first choice cannot be reached.
    /// </summary>
    public event Action<string, string, bool>? HostChanging;

    /// <summary>Raised when the new host has everyone who came back and the match goes on: the new host's name.</summary>
    public event Action<string>? HostChanged;

    /// <summary>
    /// Raised for every order as it is handed to the world, just before the tick it runs on: the
    /// same orders in the same order on every computer, everyone's and the computer players'.
    /// Written down with the tick, they play the whole match again (a recorded game).
    /// </summary>
    public event Action<PlayerCommand>? OrderApplied;

    /// <summary>Turns between an order and its tick.</summary>
    public int InputDelay { get; }

    /// <summary>True on the host.</summary>
    public bool IsHost => _transport.IsHost;

    /// <summary>The player this computer's person commands; 0 for none.</summary>
    public int LocalPlayer { get; }

    /// <summary>True once any drift was noticed.</summary>
    public bool Desynced { get; private set; }

    /// <summary>True on a joiner once the host is gone and nobody could take over.</summary>
    public bool HostGone { get; private set; }

    /// <summary>Whether a new host is taking over just now.</summary>
    public HostChange Change { get; private set; }

    /// <summary>The name of the person taking over, while <see cref="Change"/> says so.</summary>
    public string NewHostName { get; private set; } = string.Empty;

    /// <summary>On a new host: sealed turns it had missed and got from the others when it took over.</summary>
    public int TurnsHandedOver { get; private set; }

    /// <summary>The player whose pause holds the match now, on this computer; 0 while it runs.</summary>
    public int PausedBy { get; private set; }

    /// <summary>True while the match is paused or about to stop for a pause.</summary>
    public bool Pausing => PausedBy != 0 || _pauseTurns.Count > 0 || _pauseNext != 0;

    /// <summary>Raised when the match stopped for a pause (the player who paused, true) and when it goes on again (false).</summary>
    public event Action<int, bool>? PauseChanged;

    /// <summary>Raised on the computer whose person asked for a pause after using up their <see cref="PausesPerPlayer"/>.</summary>
    public event Action? PauseRefused;

    /// <summary>
    /// The original's Pause button in a network match: this computer's person pauses the match
    /// for everyone, or unpauses it if it is paused. Anyone may unpause; each person may pause
    /// <see cref="PausesPerPlayer"/> times. Every computer stops before the same turn.
    /// </summary>
    public void RequestPause()
    {
        if (HostGone || LocalPlayer <= 0)
        {
            return;
        }

        if (IsHost)
        {
            DecidePause(LocalPlayer, _transport.LocalId);
            return;
        }

        if (_transport.HostId != 0 && Change == HostChange.None)
        {
            _writer.Clear();
            _writer.WriteByte((byte)MessageType.PauseRequest);
            _transport.Send(_transport.HostId, _writer.Written);
        }
    }

    /// <summary>Who the game is waiting for when <see cref="TryStep"/> last said no; null when it is not waiting.</summary>
    public string? WaitingFor { get; private set; }

    /// <summary>How many sealed turns this computer holds beyond the one the world is in.</summary>
    public int TurnsBuffered(SimWorld world) => Math.Max(0, _highestBundle - (world.Tick / TicksPerTurn));

    /// <summary>
    /// Hands over an order from this computer, for a player it may command; it runs a few turns
    /// later on every computer. The tick in the command is replaced. False when it may not.
    /// </summary>
    public bool Submit(PlayerCommand command)
    {
        // While a new host takes over, orders wait here and go to it.
        if (HostGone || !_rights.TryGetValue(_transport.LocalId, out HashSet<int>? mine) || !mine.Contains(command.PlayerId))
        {
            return false;
        }

        _pending.Add(command);
        return true;
    }

    /// <summary>Reads everything the transport has and sends this computer's orders on.</summary>
    public void Pump()
    {
        _transport.Poll();
        while (_transport.TryReceive(out NetEvent netEvent))
        {
            Handle(netEvent);
        }

        Flush();
    }

    /// <summary>
    /// Sends a joiner's orders to the host now rather than at the next <see cref="Pump"/>; a new
    /// host stops waiting for whoever has not come back in <see cref="RejoinSeconds"/>.
    /// </summary>
    public void Flush()
    {
        if (Change == HostChange.TakingOver && _changeClock.Elapsed.TotalSeconds > RejoinSeconds)
        {
            foreach (ulong peer in _expected)
            {
                Depart(peer);
            }

            _expected.Clear();
            FinishTakingOver();
        }

        // Orders go to a new host only after this computer's turns, which it must see first.
        if (IsHost || _pending.Count == 0 || HostGone || _transport.HostId == 0 || (Change == HostChange.Following && !_rejoinSent))
        {
            return;
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Commands);
        CommandCodec.WriteList(_writer, _pending);
        _transport.Send(_transport.HostId, _writer.Written);
        _pending.Clear();
    }

    /// <summary>Takes one event from the transport; false when it is not a match message.</summary>
    public bool Handle(in NetEvent netEvent)
    {
        if (netEvent.Kind == NetEventKind.Disconnected)
        {
            PeerGone(netEvent.Peer);
            return true;
        }

        if (netEvent.Kind == NetEventKind.Connected && Change == HostChange.Following && netEvent.Peer == _newHost && !_rejoinSent)
        {
            SendRejoin();
            return false;
        }

        if (netEvent.Kind != NetEventKind.Data || netEvent.Data.Length == 0)
        {
            return false;
        }

        var reader = new PacketReader(netEvent.Data);
        var type = (MessageType)reader.ReadByte();
        try
        {
            switch (type)
            {
                case MessageType.Commands when IsHost:
                    ReceiveCommands(netEvent.Peer, ref reader);
                    return true;
                case MessageType.TurnAck when IsHost:
                    ReceiveAck(netEvent.Peer, reader.ReadInt32(), reader.ReadBool(), reader.ReadUInt64());
                    return true;
                case MessageType.TurnBundle when !IsHost && netEvent.Peer == _transport.HostId:
                    ReceiveBundle(ref reader);
                    return true;
                case MessageType.Desync when !IsHost:
                    MarkDesync(reader.ReadInt32(), reader.ReadInt32());
                    return true;
                case MessageType.Addresses when !IsHost && netEvent.Peer == _transport.HostId:
                    ReadAddresses(ref reader);
                    return true;
                case MessageType.PeerGone when !IsHost && netEvent.Peer == _transport.HostId:
                    _departed.Add(reader.ReadUInt64());
                    return true;
                case MessageType.Rejoin when IsHost:
                    ReceiveRejoin(netEvent.Peer, ref reader);
                    return true;
                case MessageType.HostMoved when !IsHost && netEvent.Peer == _transport.HostId:
                    FinishFollowing();
                    return true;
                case MessageType.PauseRequest when IsHost:
                    if (_acked.ContainsKey(netEvent.Peer))
                    {
                        DecidePause(PlayerOfPeer(netEvent.Peer), netEvent.Peer);
                    }

                    return true;
                case MessageType.PauseRefused when !IsHost && netEvent.Peer == _transport.HostId:
                    PauseRefused?.Invoke();
                    return true;
                case MessageType.Resume when !IsHost && netEvent.Peer == _transport.HostId:
                    ClearPauses();
                    return true;
                default:
                    return type is MessageType.Commands or MessageType.TurnAck or MessageType.TurnBundle or MessageType.Desync
                        or MessageType.Addresses or MessageType.PeerGone or MessageType.Rejoin or MessageType.HostMoved
                        or MessageType.PauseRequest or MessageType.PauseRefused or MessageType.Resume;
            }
        }
        catch (InvalidDataException)
        {
            // A damaged message is dropped; the reliable transport makes this a sign of a bad peer.
            return true;
        }
    }

    /// <summary>
    /// Advances the world by one tick when this computer holds the commands for it; false while it
    /// has to wait (see <see cref="WaitingFor"/>).
    /// </summary>
    public bool TryStep(SimWorld world)
    {
        if (HostGone)
        {
            WaitingFor = "the host";
            return false;
        }

        if (world.Tick % TicksPerTurn == 0 && !StartTurn(world, world.Tick / TicksPerTurn))
        {
            return false;
        }

        WaitingFor = null;
        world.Step();
        return true;
    }

    private bool StartTurn(SimWorld world, int turn)
    {
        if (_pauseTurns.TryGetValue(turn, out int pauser))
        {
            // Paused: every computer stops here, before this turn's orders, until someone unpauses.
            if (PausedBy != pauser)
            {
                PausedBy = pauser;
                PauseChanged?.Invoke(pauser, true);
            }

            return false;
        }

        // A new host seals nothing until everyone who comes back has handed over their turns.
        if (IsHost && Change == HostChange.None)
        {
            foreach ((ulong peer, int acked) in _acked)
            {
                if (acked < turn - MaxLeadTurns)
                {
                    WaitingFor = _names.TryGetValue(peer, out string? name) && name.Length > 0 ? name : "a player";
                    return false;
                }
            }

            Seal(turn + InputDelay);
        }

        if (!_bundles.Remove(turn, out List<PlayerCommand>? commands))
        {
            if (turn >= _firstTurn + InputDelay)
            {
                WaitingFor = "the host";
                return false;
            }

            commands = new List<PlayerCommand>();
        }

        _lastStarted = turn;
        _history[turn] = commands;
        _history.Remove(turn - HistoryTurns);
        foreach (PlayerCommand command in commands)
        {
            world.Enqueue(command);
            OrderApplied?.Invoke(command);
        }

        bool check = turn % ChecksumTurns == 0;
        ulong checksum = check ? world.ComputeChecksum() : 0;
        if (check)
        {
            // Every computer keeps its own, for comparing if it takes over as host.
            _checksums[turn] = checksum;
            _checksums.Remove(turn - (ChecksumTurns * (MaxLeadTurns + 4)));
        }

        if (IsHost)
        {
            if (check)
            {
                foreach (ulong peer in _acked.Keys)
                {
                    if (_peerChecksums.Remove((peer, turn), out ulong theirs))
                    {
                        Compare(peer, turn, theirs);
                    }
                }
            }
        }
        else
        {
            _writer.Clear();
            _writer.WriteByte((byte)MessageType.TurnAck);
            _writer.WriteInt32(turn);
            _writer.WriteBool(check);
            _writer.WriteUInt64(checksum);
            _transport.Send(_transport.HostId, _writer.Written);
        }

        return true;
    }

    private void Seal(int turn)
    {
        if (_bundles.ContainsKey(turn))
        {
            return;
        }

        int tick = turn * TicksPerTurn;
        var commands = new List<PlayerCommand>(_pending.Count);
        foreach (PlayerCommand command in _pending)
        {
            commands.Add(command with { ExecuteTick = tick });
        }

        _pending.Clear();
        _bundles[turn] = commands;
        _highestBundle = Math.Max(_highestBundle, turn);
        if (_pauseNext != 0)
        {
            _pauseTurns[turn] = _pauseNext;
            _pauseNext = 0;
        }

        WriteTurn(turn, commands);
        foreach (ulong peer in _acked.Keys)
        {
            _transport.Send(peer, _writer.Written);
        }
    }

    /// <summary>A sealed turn as it travels: its number, its orders and whose pause stops the match before it (0 for none).</summary>
    private void WriteTurn(int turn, List<PlayerCommand> commands)
    {
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.TurnBundle);
        _writer.WriteInt32(turn);
        CommandCodec.WriteList(_writer, commands);
        _writer.WriteVarInt(_pauseTurns.TryGetValue(turn, out int pauser) ? pauser : 0);
    }

    /// <summary>Host: a person pressed Pause; it pauses the match, or unpauses it when it is paused.</summary>
    private void DecidePause(int player, ulong peer)
    {
        if (player <= 0)
        {
            return;
        }

        if (Pausing)
        {
            // Anyone may unpause, as in the original.
            _pauseNext = 0;
            _writer.Clear();
            _writer.WriteByte((byte)MessageType.Resume);
            foreach (ulong other in _acked.Keys)
            {
                _transport.Send(other, _writer.Written);
            }

            ClearPauses();
            return;
        }

        _pausesUsed.TryGetValue(player, out int used);
        if (used >= PausesPerPlayer)
        {
            if (peer == _transport.LocalId)
            {
                PauseRefused?.Invoke();
            }
            else
            {
                _writer.Clear();
                _writer.WriteByte((byte)MessageType.PauseRefused);
                _transport.Send(peer, _writer.Written);
            }

            return;
        }

        _pausesUsed[player] = used + 1;
        _pauseNext = player;
    }

    private void ClearPauses()
    {
        _pauseTurns.Clear();
        if (PausedBy != 0)
        {
            int pauser = PausedBy;
            PausedBy = 0;
            PauseChanged?.Invoke(pauser, false);
        }
    }

    private void ReceiveCommands(ulong peer, ref PacketReader reader)
    {
        if (!_acked.ContainsKey(peer) || !_rights.TryGetValue(peer, out HashSet<int>? allowed))
        {
            return;
        }

        foreach (PlayerCommand command in CommandCodec.ReadList(ref reader))
        {
            // A computer may only order its own player about.
            if (allowed.Contains(command.PlayerId))
            {
                _pending.Add(command);
            }
        }
    }

    private void ReceiveBundle(ref PacketReader reader)
    {
        int turn = reader.ReadInt32();
        List<PlayerCommand> commands = ReadTurn(turn, ref reader);
        int pauser = reader.ReadVarInt();
        if (turn > _lastStarted)
        {
            _bundles[turn] = commands;
            _highestBundle = Math.Max(_highestBundle, turn);
            if (pauser > 0)
            {
                _pauseTurns[turn] = pauser;
            }
        }
    }

    private static List<PlayerCommand> ReadTurn(int turn, ref PacketReader reader)
    {
        List<PlayerCommand> commands = CommandCodec.ReadList(ref reader);
        int tick = turn * TicksPerTurn;
        foreach (PlayerCommand command in commands)
        {
            if (command.ExecuteTick != tick)
            {
                throw new InvalidDataException("A sealed turn holds a command for another tick.");
            }
        }

        return commands;
    }

    private void ReceiveAck(ulong peer, int turn, bool hasChecksum, ulong checksum)
    {
        if (!_acked.TryGetValue(peer, out int acked))
        {
            return;
        }

        _acked[peer] = Math.Max(acked, turn);
        if (!hasChecksum)
        {
            return;
        }

        if (_checksums.TryGetValue(turn, out _))
        {
            Compare(peer, turn, checksum);
        }
        else
        {
            _peerChecksums[(peer, turn)] = checksum;
        }
    }

    private void Compare(ulong peer, int turn, ulong theirs)
    {
        if (!_checksums.TryGetValue(turn, out ulong ours) || ours == theirs || Desynced)
        {
            return;
        }

        int player = PlayerOfPeer(peer);
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Desync);
        _writer.WriteInt32(turn);
        _writer.WriteInt32(player);
        foreach (ulong other in _acked.Keys)
        {
            _transport.Send(other, _writer.Written);
        }

        MarkDesync(turn, player);
    }

    private void MarkDesync(int turn, int player)
    {
        if (Desynced)
        {
            return;
        }

        Desynced = true;
        DesyncDetected?.Invoke(turn, player);
    }

    private void PeerGone(ulong peer)
    {
        if (IsHost)
        {
            if (_acked.Remove(peer))
            {
                _transport.Disconnect(peer);
                _departed.Add(peer);
                int player = PlayerOfPeer(peer);
                if (player > 0)
                {
                    // As the original does with a player who drops out: they are defeated, on
                    // every computer at the same tick, through the next turn's orders.
                    _pending.Add(Resignation(player));
                }

                // The others must not wait for it if this host leaves too.
                _writer.Clear();
                _writer.WriteByte((byte)MessageType.PeerGone);
                _writer.WriteUInt64(peer);
                foreach (ulong other in _acked.Keys)
                {
                    _transport.Send(other, _writer.Written);
                }

                PlayerLeft?.Invoke(player);
            }
            else if (Change == HostChange.TakingOver && _expected.Remove(peer))
            {
                Depart(peer);
                if (_expected.Count == 0)
                {
                    FinishTakingOver();
                }
            }
        }
        else if (HostGone)
        {
            return;
        }
        else if (Change == HostChange.Following && peer == _newHost)
        {
            if (_rejoinSent)
            {
                // Turned away (or gone) after this computer handed over its turns: another host
                // could not be sure of having the same ones.
                GiveUp();
                return;
            }

            // Nobody answered there: the next person in line takes over.
            _departed.Add(peer);
            ChooseNewHost();
        }
        else if (peer == _transport.HostId && Change == HostChange.None)
        {
            _oldHost = peer;
            _departed.Add(peer);
            MoveComputerPlayers(peer);
            ChooseNewHost();
        }
        else
        {
            // Steam tells everyone when anybody leaves the lobby.
            _departed.Add(peer);
        }
    }

    private int PlayerOfPeer(ulong peer)
    {
        foreach ((ulong Peer, int Player, string Name) person in _people)
        {
            if (person.Peer == peer)
            {
                return person.Player;
            }
        }

        return 0;
    }

    private static PlayerCommand Resignation(int player) => new(0, player, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero);

    private string NameOf(ulong peer)
    {
        foreach ((ulong Peer, int Player, string Name) person in _people)
        {
            if (person.Peer == peer)
            {
                return person.Name.Length > 0 ? person.Name : $"Player {person.Player}";
            }
        }

        return "the host";
    }

    /// <summary>Host, as the match starts: where it reaches each person, for finding a new host.</summary>
    private void SendAddresses()
    {
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Addresses);
        _writer.WriteVarInt(_acked.Count);
        foreach (ulong peer in _acked.Keys)
        {
            _writer.WriteUInt64(peer);
            _writer.WriteString(_transport.AddressOf(peer) ?? string.Empty);
        }

        foreach (ulong peer in _acked.Keys)
        {
            _transport.Send(peer, _writer.Written);
        }
    }

    private void ReadAddresses(ref PacketReader reader)
    {
        int count = reader.ReadVarInt();
        for (int i = 0; i < count; i++)
        {
            ulong peer = reader.ReadUInt64();
            string address = reader.ReadString();
            if (address.Length > 0)
            {
                _addresses[peer] = address;
            }
        }
    }

    /// <summary>The old host's computer players are the new host's to run, whoever that is.</summary>
    private void MoveComputerPlayers(ulong oldHost)
    {
        _rights.Remove(oldHost);
        foreach ((ulong Peer, int Player, string Name) person in _people)
        {
            if (person.Peer == oldHost)
            {
                _dropping.Add(person.Player);
            }
        }
    }

    /// <summary>
    /// The original's rule: the first person in player order whose computer is still in the
    /// match takes over. Everyone left works out the same person.
    /// </summary>
    private void ChooseNewHost()
    {
        ulong next = 0;
        foreach ((ulong Peer, int Player, string Name) person in _people)
        {
            if (!_departed.Contains(person.Peer))
            {
                next = person.Peer;
                break;
            }
        }

        _newHost = next;
        _rejoinSent = false;
        NewHostName = NameOf(next);
        string oldName = NameOf(_oldHost);
        if (next == _transport.LocalId)
        {
            TakeOver(oldName);
        }
        else if (next != 0 && _transport.FollowHost(next, _addresses.TryGetValue(next, out string? address) ? address : null))
        {
            Change = HostChange.Following;
            HostChanging?.Invoke(oldName, NewHostName, false);
        }
        else if (next != 0)
        {
            // Cannot be reached at all (no address): the next one in line.
            _departed.Add(next);
            ChooseNewHost();
        }
        else
        {
            GiveUp();
        }
    }

    private void TakeOver(string oldName)
    {
        if (!_transport.BecomeHost())
        {
            GiveUp();
            return;
        }

        Change = HostChange.TakingOver;
        if (!_rights.TryGetValue(_transport.LocalId, out HashSet<int>? mine))
        {
            mine = new HashSet<int>();
            _rights[_transport.LocalId] = mine;
        }

        mine.UnionWith(_computerPlayers);
        _expected.Clear();
        _rejoined.Clear();
        foreach ((ulong Peer, int Player, string Name) person in _people)
        {
            if (person.Peer != _transport.LocalId && !_departed.Contains(person.Peer))
            {
                _expected.Add(person.Peer);
            }
        }

        _changeClock.Restart();
        HostChanging?.Invoke(oldName, NewHostName, true);
        if (_expected.Count == 0)
        {
            FinishTakingOver();
        }
    }

    /// <summary>Someone the new host waited for left or never came: they drop out of the match.</summary>
    private void Depart(ulong peer)
    {
        _departed.Add(peer);
        int player = PlayerOfPeer(peer);
        if (player > 0)
        {
            _dropping.Add(player);
            PlayerLeft?.Invoke(player);
        }
    }

    /// <summary>A computer coming back to this new host, with the turns it holds.</summary>
    private void ReceiveRejoin(ulong peer, ref PacketReader reader)
    {
        if (Change != HostChange.TakingOver || !_expected.Contains(peer))
        {
            // Too late: the match went on without it, perhaps with other turns than it holds.
            _transport.Disconnect(peer);
            return;
        }

        int started = reader.ReadInt32();
        int count = reader.ReadVarInt();
        int highest = started;
        for (int i = 0; i < count; i++)
        {
            int turn = reader.ReadInt32();
            List<PlayerCommand> commands = ReadTurn(turn, ref reader);
            int pauser = reader.ReadVarInt();
            highest = Math.Max(highest, turn);
            if (pauser > 0 && turn > _lastStarted)
            {
                // A pause the old host sealed: it stays until someone unpauses.
                _pauseTurns[turn] = pauser;
            }

            if (turn > _lastStarted && !_bundles.ContainsKey(turn))
            {
                // A turn the old host sent there but not here: the same for everyone.
                _bundles[turn] = commands;
                _highestBundle = Math.Max(_highestBundle, turn);
                TurnsHandedOver++;
            }
        }

        _expected.Remove(peer);
        _rejoined[peer] = highest;
        _acked[peer] = started;
        if (_expected.Count == 0)
        {
            FinishTakingOver();
        }
    }

    /// <summary>
    /// The new host has every turn anyone holds: each computer gets those it lacks, the turns up
    /// to this host's own input delay are sealed, the old host and whoever did not come back
    /// drop out, and the match goes on.
    /// </summary>
    private void FinishTakingOver()
    {
        foreach ((ulong peer, int theirs) in _rejoined)
        {
            for (int turn = theirs + 1; turn <= _highestBundle; turn++)
            {
                if (_bundles.TryGetValue(turn, out List<PlayerCommand>? commands) || _history.TryGetValue(turn, out commands))
                {
                    WriteTurn(turn, commands);
                    _transport.Send(peer, _writer.Written);
                }
            }
        }

        foreach (int player in _dropping)
        {
            _pending.Add(Resignation(player));
        }

        _dropping.Clear();
        _rejoined.Clear();
        Change = HostChange.None;
        for (int turn = Math.Max(_highestBundle, _lastStarted) + 1; turn <= _lastStarted + InputDelay; turn++)
        {
            Seal(turn);
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.HostMoved);
        foreach (ulong peer in _acked.Keys)
        {
            _transport.Send(peer, _writer.Written);
        }

        HostChanged?.Invoke(NewHostName);
    }

    /// <summary>A joiner reached the new host: it hands over the last turn it started and every turn it holds.</summary>
    private void SendRejoin()
    {
        var turns = new SortedDictionary<int, List<PlayerCommand>>(_history);
        foreach ((int turn, List<PlayerCommand> commands) in _bundles)
        {
            turns[turn] = commands;
        }

        _writer.Clear();
        _writer.WriteByte((byte)MessageType.Rejoin);
        _writer.WriteInt32(_lastStarted);
        _writer.WriteVarInt(turns.Count);
        foreach ((int turn, List<PlayerCommand> commands) in turns)
        {
            _writer.WriteInt32(turn);
            CommandCodec.WriteList(_writer, commands);
            _writer.WriteVarInt(_pauseTurns.TryGetValue(turn, out int pauser) ? pauser : 0);
        }

        _transport.Send(_newHost, _writer.Written);
        _rejoinSent = true;
    }

    private void FinishFollowing()
    {
        if (Change != HostChange.Following)
        {
            return;
        }

        // The new host drops the old host's player out; a later hand-over must not do it again.
        Change = HostChange.None;
        _dropping.Clear();
        HostChanged?.Invoke(NewHostName);
    }

    /// <summary>Nobody can take over: the match cannot go on here.</summary>
    private void GiveUp()
    {
        Change = HostChange.None;
        HostGone = true;
        HostLost?.Invoke();
    }
}
