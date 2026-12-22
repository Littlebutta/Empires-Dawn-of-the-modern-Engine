using OpenEDMW.Sim;

namespace OpenEDMW.Net;

/// <summary>
/// Keeps the simulations of every computer in a match ticking in step. Time is cut into turns of
/// <see cref="TicksPerTurn"/> ticks. Nobody's command runs at once: the host gathers what
/// everyone ordered and seals it into a turn <see cref="InputDelay"/> turns ahead, then sends
/// that turn to every joiner. A computer may only start a turn whose commands it holds, so all
/// computers run the same commands on the same tick and their games stay identical. Joiners
/// tell the host the game's checksum as they start turns; the host compares them with its own
/// to notice at once when a game drifts. The host does not run more than
/// <see cref="MaxLeadTurns"/> ahead of the slowest joiner.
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

    private readonly INetTransport _transport;
    private readonly Dictionary<ulong, HashSet<int>> _rights;
    private readonly Dictionary<ulong, string> _names = new();
    private readonly Dictionary<int, List<PlayerCommand>> _bundles = new();
    private readonly List<PlayerCommand> _pending = new();
    private readonly Dictionary<ulong, int> _acked = new();
    private readonly Dictionary<int, ulong> _checksums = new();
    private readonly Dictionary<(ulong Peer, int Turn), ulong> _peerChecksums = new();
    private readonly PacketWriter _writer = new();
    private readonly int _firstTurn;
    private int _highestBundle = -1;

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
        foreach (SeatInfo seat in setup.Seats)
        {
            if (seat.Kind == SeatKind.Human && seat.PeerId != setup.HostId)
            {
                _names[seat.PeerId] = seat.Name;
                if (transport.IsHost)
                {
                    _acked[seat.PeerId] = _firstTurn - 1;
                }
            }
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

    /// <summary>Raised on a joiner when the host can no longer be reached; the match cannot go on.</summary>
    public event Action? HostLost;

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

    /// <summary>True on a joiner once the host is gone.</summary>
    public bool HostGone { get; private set; }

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

    /// <summary>Sends a joiner's orders to the host now rather than at the next <see cref="Pump"/>.</summary>
    public void Flush()
    {
        if (IsHost || _pending.Count == 0 || HostGone)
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
                default:
                    return type is MessageType.Commands or MessageType.TurnAck or MessageType.TurnBundle or MessageType.Desync;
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
        if (IsHost)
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

        foreach (PlayerCommand command in commands)
        {
            world.Enqueue(command);
            OrderApplied?.Invoke(command);
        }

        bool check = turn % ChecksumTurns == 0;
        ulong checksum = check ? world.ComputeChecksum() : 0;
        if (IsHost)
        {
            if (check)
            {
                _checksums[turn] = checksum;
                _checksums.Remove(turn - (ChecksumTurns * (MaxLeadTurns + 4)));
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
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.TurnBundle);
        _writer.WriteInt32(turn);
        CommandCodec.WriteList(_writer, commands);
        foreach (ulong peer in _acked.Keys)
        {
            _transport.Send(peer, _writer.Written);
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
        List<PlayerCommand> commands = CommandCodec.ReadList(ref reader);
        int tick = turn * TicksPerTurn;
        foreach (PlayerCommand command in commands)
        {
            if (command.ExecuteTick != tick)
            {
                throw new InvalidDataException("A sealed turn holds a command for another tick.");
            }
        }

        _bundles[turn] = commands;
        _highestBundle = Math.Max(_highestBundle, turn);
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
                int player = PlayerOfPeer(peer);
                if (player > 0)
                {
                    // As the original does with a player who drops out: they are defeated, on
                    // every computer at the same tick, through the next turn's orders.
                    _pending.Add(new PlayerCommand(0, player, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero));
                }

                PlayerLeft?.Invoke(player);
            }
        }
        else if (peer == _transport.HostId && !HostGone)
        {
            HostGone = true;
            HostLost?.Invoke();
        }
    }

    private int PlayerOfPeer(ulong peer)
    {
        if (_rights.TryGetValue(peer, out HashSet<int>? players))
        {
            foreach (int player in players)
            {
                return player;
            }
        }

        return 0;
    }
}
