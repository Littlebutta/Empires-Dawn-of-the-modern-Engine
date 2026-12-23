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

    /// <summary>
    /// The input delay for a match whose slowest person takes <paramref name="worstPingMilliseconds"/>
    /// to reach the host and back: 2 turns (200 ms) up to 100 ms, as on a home network or a near
    /// connection; the default 3 up to 300 ms; 4 beyond that; the default when it is not known
    /// (negative). The delay is the time from an order to its doing on every computer, and also how
    /// late a sealed turn may reach a joiner before its game has to wait: a joiner runs about half a
    /// ping behind the host, so the delay only has to cover how much the line's speed varies, which
    /// grows with the distance.
    /// </summary>
    public static int InputDelayFor(int worstPingMilliseconds) => worstPingMilliseconds switch
    {
        < 0 => DefaultInputDelay,
        <= 100 => 2,
        <= 300 => DefaultInputDelay,
        _ => 4,
    };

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

    /// <summary>How long the host waits on one person's computer in a match before it boots them for lag.</summary>
    public const int DefaultLagBootMilliseconds = 30000;

    /// <summary>The same before that computer has started the match: a big map can take a while to make.</summary>
    public const int DefaultStartLagBootMilliseconds = 180000;

    /// <summary>
    /// How long a joiner waits without a word from the host before it takes the host for gone and
    /// the next person takes over, as when a host quits. The host says it is still there every
    /// <see cref="DefaultHeartbeatMilliseconds"/> while no turn goes out (a pause, or a wait on
    /// someone's computer), so only a host whose program froze or whose line died stays silent.
    /// </summary>
    public const int DefaultHostSilenceMilliseconds = 30000;

    /// <summary>The same before the host's first turn has come: the host may still be making a big map.</summary>
    public const int DefaultStartHostSilenceMilliseconds = 300000;

    /// <summary>How often the host says it is still there while no turn goes out.</summary>
    public const int DefaultHeartbeatMilliseconds = 1000;

    /// <summary>The most part hashes a checksum may come with.</summary>
    private const int MostChecksumParts = 256;

    /// <summary>The most games a verdict may name.</summary>
    private const int MostDriftedGames = 64;

    private readonly INetTransport _transport;
    private readonly Dictionary<ulong, HashSet<int>> _rights;
    private readonly Dictionary<ulong, string> _names = new();
    private readonly Dictionary<int, List<PlayerCommand>> _bundles = new();
    private readonly Dictionary<int, List<PlayerCommand>> _history = new();
    private readonly List<PlayerCommand> _pending = new();
    private readonly Dictionary<ulong, int> _acked = new();

    /// <summary>
    /// This computer's game at each recent checked turn: its checksum, kept to compare if it
    /// takes over as host, and the hash of each part of the game and of each unit, to say where
    /// the games differ if they drift apart.
    /// </summary>
    private readonly Dictionary<int, CheckedGame> _checked = new();

    /// <summary>Host: the checksums of a checked turn so far, with their parts, by computer (its own too), until everyone's are in.</summary>
    private readonly Dictionary<int, Dictionary<ulong, (ulong Sum, ulong[] Parts)>> _verdicts = new();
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

    /// <summary>Host: since when (on <see cref="_lagClock"/>) the match has waited on each lagging computer.</summary>
    private readonly Dictionary<ulong, long> _waitingSince = new();
    private readonly Stopwatch _lagClock = Stopwatch.StartNew();

    /// <summary>Turns everyone stops before, and whose pause it is: sealed into the turn like its orders.</summary>
    private readonly Dictionary<int, int> _pauseTurns = new();

    /// <summary>Host: how many pauses each player has used.</summary>
    private readonly Dictionary<int, int> _pausesUsed = new();

    /// <summary>Host: the player whose pause goes into the next sealed turn; 0 for none.</summary>
    private int _pauseNext;
    private ulong _oldHost;
    private ulong _newHost;
    private bool _rejoinSent;

    /// <summary>Host: when (on <see cref="_lagClock"/>) it last sent everyone a turn or said it is still there.</summary>
    private long _lastSpoke;

    /// <summary>Host: the player whose computer the match waits on now; 0 for none.</summary>
    private int _waitingOnPlayer;

    /// <summary>Joiner: when (on <see cref="_lagClock"/>) it last heard anything from the host.</summary>
    private long _hostHeardAt;

    /// <summary>Joiner: whether a turn has come from the host yet (before that, the host may still be making the map).</summary>
    private bool _turnHeard;

    /// <summary>Joiner: the player the host last said the match waits on (0 for none), and when it said so.</summary>
    private int _hostWaitsOn;
    private long _hostWaitsOnAt;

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

    /// <summary>
    /// Raised when the games drifted apart and nobody can tell whose is wrong (two computers, or
    /// as many on each side): the turn, and a player whose game differs from the host's. The
    /// match goes on.
    /// </summary>
    public event Action<int, int>? DesyncDetected;

    /// <summary>
    /// Raised on every computer when the games drifted apart, before the computers out of step
    /// leave: which parts of the game differ, and this computer's own state at that turn, for
    /// the original's out-of-synch log.
    /// </summary>
    public event Action<DriftReport>? Drifted;

    /// <summary>Raised when a person's computer left the match: their player number.</summary>
    public event Action<int>? PlayerLeft;

    /// <summary>
    /// Raised when a person's computer was out of step with most of the others and was removed
    /// from the match (the original's "Player '%s' is out-of-synch and has been removed from the
    /// game.  Game will continue."): their player number.
    /// </summary>
    public event Action<int>? PlayerOutOfSync;

    /// <summary>
    /// Raised on a computer whose game was out of step with most of the others: it is out of the
    /// match ("You are out-of-synch with the game and have been dropped").
    /// </summary>
    public event Action? DroppedOutOfSync;

    /// <summary>
    /// Raised on a computer the host booted because the match waited on it too long: it is out
    /// of the match ("You have been booted due to internet lag.").
    /// </summary>
    public event Action? DroppedForLag;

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

    /// <summary>True on a computer removed from the match for being out of step with the others.</summary>
    public bool OutOfSync { get; private set; }

    /// <summary>True on a computer the host booted for making the match wait too long.</summary>
    public bool LaggedOut { get; private set; }

    /// <summary>
    /// How long the host waits on one person's computer before it boots them (the original's
    /// "You have been booted due to internet lag."): <see cref="DefaultLagBootMilliseconds"/>.
    /// </summary>
    public int LagBootMilliseconds { get; set; } = DefaultLagBootMilliseconds;

    /// <summary>The same for a computer that has not started the match yet: <see cref="DefaultStartLagBootMilliseconds"/>.</summary>
    public int StartLagBootMilliseconds { get; set; } = DefaultStartLagBootMilliseconds;

    /// <summary>How long a joiner waits for a word from the host before the next person takes over: <see cref="DefaultHostSilenceMilliseconds"/>.</summary>
    public int HostSilenceMilliseconds { get; set; } = DefaultHostSilenceMilliseconds;

    /// <summary>The same before the host's first turn has come: <see cref="DefaultStartHostSilenceMilliseconds"/>.</summary>
    public int StartHostSilenceMilliseconds { get; set; } = DefaultStartHostSilenceMilliseconds;

    /// <summary>How often the host says it is still there while no turn goes out: <see cref="DefaultHeartbeatMilliseconds"/>.</summary>
    public int HeartbeatMilliseconds { get; set; } = DefaultHeartbeatMilliseconds;

    /// <summary>Raised on a joiner that heard nothing from the host for <see cref="HostSilenceMilliseconds"/>: it drops the host, and the next person takes over.</summary>
    public event Action? HostSilent;

    /// <summary>True on a computer that is out of the match, for being out of step or for lag.</summary>
    private bool Out => OutOfSync || LaggedOut;

    /// <summary>True on a joiner whose host left for being out of step with the others (until the new host has taken over).</summary>
    public bool HostOutOfSync { get; private set; }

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
        if (HostGone || Out || LocalPlayer <= 0)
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
        if (HostGone || Out || !_rights.TryGetValue(_transport.LocalId, out HashSet<int>? mine) || !mine.Contains(command.PlayerId))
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
        KeepInTouch();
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
        if (IsHost || _pending.Count == 0 || HostGone || Out || _transport.HostId == 0 || (Change == HostChange.Following && !_rejoinSent))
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
        if (Out)
        {
            // Out of the match: nothing more of it matters here.
            return netEvent.Kind != NetEventKind.Connected;
        }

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

        if (!IsHost && netEvent.Peer == _transport.HostId)
        {
            _hostHeardAt = _lagClock.ElapsedMilliseconds;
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
                    ReceiveAck(netEvent.Peer, ref reader);
                    return true;
                case MessageType.TurnBundle when !IsHost && netEvent.Peer == _transport.HostId:
                    ReceiveBundle(ref reader);
                    return true;
                case MessageType.Desync when !IsHost:
                    ReceiveDesync(ref reader);
                    return true;
                case MessageType.Addresses when !IsHost && netEvent.Peer == _transport.HostId:
                    ReadAddresses(ref reader);
                    return true;
                case MessageType.PeerGone when !IsHost && netEvent.Peer == _transport.HostId:
                    ulong left = reader.ReadUInt64();
                    if (_departed.Add(left) && PlayerOfPeer(left) is > 0 and int leftPlayer)
                    {
                        // "Player '%s' has dropped out of the game!" on every computer, as in the original.
                        PlayerLeft?.Invoke(leftPlayer);
                    }

                    return true;
                case MessageType.OutOfSync when !IsHost && netEvent.Peer == _transport.HostId:
                    ReceiveOutOfSync(ref reader);
                    return true;
                case MessageType.LagBoot when !IsHost && netEvent.Peer == _transport.HostId:
                    LaggedOut = true;
                    DroppedForLag?.Invoke();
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
                case MessageType.HostWaiting when !IsHost && netEvent.Peer == _transport.HostId:
                    _hostWaitsOn = reader.ReadVarInt();
                    _hostWaitsOnAt = _lagClock.ElapsedMilliseconds;
                    return true;
                default:
                    return type is MessageType.Commands or MessageType.TurnAck or MessageType.TurnBundle or MessageType.Desync
                        or MessageType.Addresses or MessageType.PeerGone or MessageType.Rejoin or MessageType.HostMoved
                        or MessageType.PauseRequest or MessageType.PauseRefused or MessageType.Resume or MessageType.OutOfSync
                        or MessageType.LagBoot or MessageType.HostWaiting;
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
        if (Out)
        {
            WaitingFor = null;
            return false;
        }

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

            // Nobody is waited on while the match is paused.
            _waitingSince.Clear();
            _waitingOnPlayer = 0;
            return false;
        }

        // A new host seals nothing until everyone who comes back has handed over their turns.
        if (IsHost && Change == HostChange.None)
        {
            if (WaitForLaggards(turn))
            {
                return false;
            }

            Seal(turn + InputDelay);
        }

        if (!_bundles.Remove(turn, out List<PlayerCommand>? commands))
        {
            if (turn >= _firstTurn + InputDelay)
            {
                // The host waits on someone's computer, and says whose; or it has gone quiet.
                WaitingFor = HostWaitsOnName() ?? "the host";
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
        CheckedGame? game = check ? CheckGame(turn, world) : null;
        if (IsHost)
        {
            if (game is not null)
            {
                Collect(turn, _transport.LocalId, game.Sum, (ulong[])game.Parts.Clone());
            }
        }
        else
        {
            _writer.Clear();
            _writer.WriteByte((byte)MessageType.TurnAck);
            _writer.WriteInt32(turn);
            _writer.WriteBool(check);
            _writer.WriteUInt64(game?.Sum ?? 0);
            if (game is not null)
            {
                WriteParts(game.Parts);
            }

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

        _lastSpoke = _lagClock.ElapsedMilliseconds;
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
        _turnHeard = true;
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

    /// <summary>
    /// Every computer's own game at a checked turn: the checksum, with the hash of each part of
    /// the game and of each unit, kept for a while (the oldest is reused).
    /// </summary>
    private CheckedGame CheckGame(int turn, SimWorld world)
    {
        if (!_checked.Remove(turn - (ChecksumTurns * (MaxLeadTurns + 4)), out CheckedGame? game))
        {
            game = new CheckedGame();
        }

        if (game.Units.Length < world.UnitCount)
        {
            game.Units = new ulong[world.UnitCount + (world.UnitCount / 4) + 64];
        }

        game.UnitCount = world.UnitCount;
        game.Sum = world.ComputeChecksum(game.Parts, game.Units);
        _checked[turn] = game;
        return game;
    }

    private void ReceiveAck(ulong peer, ref PacketReader reader)
    {
        int turn = reader.ReadInt32();
        bool hasChecksum = reader.ReadBool();
        ulong checksum = reader.ReadUInt64();
        ulong[] parts = hasChecksum ? ReadParts(ref reader) : Array.Empty<ulong>();
        if (!_acked.TryGetValue(peer, out int acked))
        {
            return;
        }

        _acked[peer] = Math.Max(acked, turn);
        if (hasChecksum)
        {
            Collect(turn, peer, checksum, parts);
        }
    }

    /// <summary>Host: one computer's checksum of a checked turn, with its parts; judged once every computer still in the match has sent its own.</summary>
    private void Collect(int turn, ulong peer, ulong checksum, ulong[] parts)
    {
        if (Desynced || Out)
        {
            return;
        }

        if (!_verdicts.TryGetValue(turn, out Dictionary<ulong, (ulong Sum, ulong[] Parts)>? sums))
        {
            sums = new Dictionary<ulong, (ulong Sum, ulong[] Parts)>();
            _verdicts[turn] = sums;
        }

        sums[peer] = (checksum, parts);
        JudgeReadyTurns();
    }

    /// <summary>Host: judges, oldest first, every checked turn for which each computer still in the match has sent its checksum.</summary>
    private void JudgeReadyTurns()
    {
        while (!Desynced && !Out && _verdicts.Count > 0)
        {
            int turn = _verdicts.Keys.Min();
            Dictionary<ulong, (ulong Sum, ulong[] Parts)> sums = _verdicts[turn];
            if (!sums.ContainsKey(_transport.LocalId))
            {
                if (_checked.TryGetValue(turn, out CheckedGame? own))
                {
                    // A turn this computer started before it took over as host: it kept its checksum.
                    sums[_transport.LocalId] = (own.Sum, (ulong[])own.Parts.Clone());
                }
                else if (_lastStarted >= turn)
                {
                    // Too long ago to tell.
                    _verdicts.Remove(turn);
                    continue;
                }
                else
                {
                    return;
                }
            }

            // Each computer sends a checked turn's checksum with its word that it started that
            // turn; one that started it under the old host sent it there, and it will not come.
            if (_acked.Any(pair => pair.Value < turn && !sums.ContainsKey(pair.Key)))
            {
                return;
            }

            _verdicts.Remove(turn);
            foreach (ulong gone in sums.Keys.Where(peer => peer != _transport.LocalId && !_acked.ContainsKey(peer)).ToList())
            {
                sums.Remove(gone);
            }

            Judge(turn, sums);
        }
    }

    /// <summary>
    /// Host: the checksums every computer had at a turn. When most computers agree, those that
    /// differ are out of step and leave the match, this host too if it is one of them (the
    /// original: "Player '%s' is out-of-synch and has been removed from the game.  Game will
    /// continue.", or for its host "... Game will continue after host migration."). With two
    /// computers, or as many on each side, nobody can tell whose game is wrong: everyone is told
    /// and the match goes on.
    /// </summary>
    private void Judge(int turn, Dictionary<ulong, (ulong Sum, ulong[] Parts)> sums)
    {
        var counts = new Dictionary<ulong, int>();
        foreach ((ulong sum, _) in sums.Values)
        {
            counts[sum] = counts.GetValueOrDefault(sum) + 1;
        }

        if (counts.Count <= 1)
        {
            return;
        }

        ulong agreed = 0;
        int most = 0;
        foreach ((ulong sum, int count) in counts)
        {
            if (count > most)
            {
                most = count;
                agreed = sum;
            }
        }

        (ulong ours, ulong[] ourParts) = sums[_transport.LocalId];
        bool nobodyCanTell = most * 2 <= sums.Count;

        // What the others are compared with: the game most computers had, or this host's own
        // when nobody can tell.
        ulong standard = nobodyCanTell ? ours : agreed;
        ulong[] standardParts = ours == standard ? ourParts : sums.Values.First(entry => entry.Sum == standard).Parts;
        var differing = new List<DriftedGame>();
        foreach ((ulong peer, (ulong sum, ulong[] parts)) in sums)
        {
            if (sum != standard)
            {
                int player = peer == _transport.LocalId ? LocalPlayer : PlayerOfPeer(peer);
                differing.Add(new DriftedGame(player, sum, DriftReport.PartsThatDiffer(parts, standardParts)));
            }
        }

        differing.Sort((first, second) => first.Player.CompareTo(second.Player));
        if (nobodyCanTell)
        {
            ulong different = sums.First(pair => pair.Key != _transport.LocalId && pair.Value.Sum != ours).Key;
            int player = PlayerOfPeer(different);
            _writer.Clear();
            _writer.WriteByte((byte)MessageType.Desync);
            _writer.WriteInt32(turn);
            _writer.WriteInt32(player);
            WriteDrift(standard, standardParts, differing);
            foreach (ulong other in _acked.Keys)
            {
                _transport.Send(other, _writer.Written);
            }

            ReportDrift(turn, nobodyCanTell: true, standard, standardParts, differing);
            MarkDesync(turn, player);
            return;
        }

        var drifted = sums.Where(pair => pair.Value.Sum != agreed && pair.Key != _transport.LocalId).Select(pair => pair.Key).ToList();
        bool hostDrifted = ours != agreed;
        _writer.Clear();
        _writer.WriteByte((byte)MessageType.OutOfSync);
        _writer.WriteInt32(turn);
        _writer.WriteBool(hostDrifted);
        _writer.WriteVarInt(drifted.Count);
        foreach (ulong peer in drifted)
        {
            _writer.WriteUInt64(peer);
        }

        WriteDrift(agreed, standardParts, differing);
        foreach (ulong peer in _acked.Keys)
        {
            _transport.Send(peer, _writer.Written);
        }

        ReportDrift(turn, nobodyCanTell: false, agreed, standardParts, differing);
        if (hostDrifted)
        {
            // This computer is the one out of step: it leaves, and the others hand the match to
            // whoever is next in line, as when a host quits.
            OutOfSync = true;
            foreach (ulong peer in _acked.Keys.ToList())
            {
                _transport.Disconnect(peer);
            }

            _transport.StopListening();
            DroppedOutOfSync?.Invoke();
            return;
        }

        foreach (ulong peer in drifted)
        {
            RemovePeer(peer, outOfSync: true);
        }
    }

    /// <summary>The hash of each part of a game, after a checksum (<see cref="SimWorld.ChecksumPartNames"/>).</summary>
    private void WriteParts(IReadOnlyList<ulong> parts)
    {
        _writer.WriteVarInt(parts.Count);
        foreach (ulong part in parts)
        {
            _writer.WriteUInt64(part);
        }
    }

    private static ulong[] ReadParts(ref PacketReader reader)
    {
        int count = reader.ReadVarInt();
        if ((uint)count > MostChecksumParts)
        {
            throw new InvalidDataException("A checksum came with too many parts.");
        }

        var parts = new ulong[count];
        for (int part = 0; part < count; part++)
        {
            parts[part] = reader.ReadUInt64();
        }

        return parts;
    }

    /// <summary>Host's verdict: the agreed checksum with its parts, and the games that differ in which parts.</summary>
    private void WriteDrift(ulong agreed, ulong[] agreedParts, List<DriftedGame> differing)
    {
        _writer.WriteUInt64(agreed);
        WriteParts(agreedParts);
        _writer.WriteVarInt(differing.Count);
        foreach (DriftedGame game in differing)
        {
            _writer.WriteInt32(game.Player);
            _writer.WriteUInt64(game.Checksum);
            _writer.WriteVarInt(game.Parts.Count);
            foreach (int part in game.Parts)
            {
                _writer.WriteVarInt(part);
            }
        }
    }

    private static (ulong Agreed, ulong[] AgreedParts, List<DriftedGame> Differing) ReadDrift(ref PacketReader reader)
    {
        ulong agreed = reader.ReadUInt64();
        ulong[] agreedParts = ReadParts(ref reader);
        int count = reader.ReadVarInt();
        if ((uint)count > MostDriftedGames)
        {
            throw new InvalidDataException("A verdict named too many games.");
        }

        var differing = new List<DriftedGame>(count);
        for (int i = 0; i < count; i++)
        {
            int player = reader.ReadInt32();
            ulong sum = reader.ReadUInt64();
            int partCount = reader.ReadVarInt();
            if ((uint)partCount > MostChecksumParts)
            {
                throw new InvalidDataException("A verdict named too many parts.");
            }

            var parts = new int[partCount];
            for (int part = 0; part < partCount; part++)
            {
                parts[part] = reader.ReadVarInt();
            }

            differing.Add(new DriftedGame(player, sum, parts));
        }

        return (agreed, agreedParts, differing);
    }

    /// <summary>Tells this computer's side what the host found, with its own game at that turn.</summary>
    private void ReportDrift(int turn, bool nobodyCanTell, ulong agreed, ulong[] agreedParts, List<DriftedGame> differing)
    {
        if (Drifted is null)
        {
            return;
        }

        bool known = _checked.TryGetValue(turn, out CheckedGame? own);
        Drifted.Invoke(new DriftReport(
            turn,
            nobodyCanTell,
            known,
            own?.Sum ?? 0,
            own is null ? Array.Empty<ulong>() : (ulong[])own.Parts.Clone(),
            own is null ? Array.Empty<ulong>() : own.Units.AsSpan(0, own.UnitCount).ToArray(),
            agreed,
            agreedParts,
            differing));
    }

    /// <summary>A joiner hears the games drifted apart and nobody can tell whose is wrong.</summary>
    private void ReceiveDesync(ref PacketReader reader)
    {
        int turn = reader.ReadInt32();
        int player = reader.ReadInt32();
        (ulong agreed, ulong[] agreedParts, List<DriftedGame> differing) = ReadDrift(ref reader);
        if (!Desynced)
        {
            ReportDrift(turn, nobodyCanTell: true, agreed, agreedParts, differing);
        }

        MarkDesync(turn, player);
    }

    /// <summary>
    /// Host: whether the match waits on someone's computer that has fallen too far behind. One
    /// it has waited on too long is booted ("You have been booted due to internet lag."; the
    /// others hear "Player '%s' has dropped out of the game!") and the match goes on without it.
    /// </summary>
    private bool WaitForLaggards(int turn)
    {
        _waitingOnPlayer = 0;
        long now = _lagClock.ElapsedMilliseconds;
        ulong? waitingOn = null;
        List<ulong>? booting = null;
        foreach ((ulong peer, int acked) in _acked)
        {
            if (acked >= turn - MaxLeadTurns)
            {
                _waitingSince.Remove(peer);
                continue;
            }

            if (!_waitingSince.TryGetValue(peer, out long since))
            {
                since = now;
                _waitingSince[peer] = since;
            }

            int limit = acked < _firstTurn ? StartLagBootMilliseconds : LagBootMilliseconds;
            if (now - since >= limit)
            {
                (booting ??= new List<ulong>()).Add(peer);
            }
            else
            {
                waitingOn ??= peer;
            }
        }

        if (booting is not null)
        {
            foreach (ulong peer in booting)
            {
                _writer.Clear();
                _writer.WriteByte((byte)MessageType.LagBoot);
                _transport.Send(peer, _writer.Written);
                _waitingSince.Remove(peer);
                RemovePeer(peer, outOfSync: false);
            }
        }

        if (waitingOn is ulong slow)
        {
            WaitingFor = _names.TryGetValue(slow, out string? name) && name.Length > 0 ? name : "a player";
            _waitingOnPlayer = PlayerOfPeer(slow);
            return true;
        }

        return false;
    }

    /// <summary>A joiner hears who was out of step: itself (it is out), others (they leave), and whether the host leaves too.</summary>
    private void ReceiveOutOfSync(ref PacketReader reader)
    {
        int turn = reader.ReadInt32();
        bool hostDrifted = reader.ReadBool();
        int count = reader.ReadVarInt();
        if ((uint)count > MostDriftedGames)
        {
            throw new InvalidDataException("A verdict named too many games.");
        }

        var drifted = new List<ulong>(count);
        for (int i = 0; i < count; i++)
        {
            drifted.Add(reader.ReadUInt64());
        }

        (ulong agreed, ulong[] agreedParts, List<DriftedGame> differing) = ReadDrift(ref reader);
        ReportDrift(turn, nobodyCanTell: false, agreed, agreedParts, differing);

        if (drifted.Contains(_transport.LocalId))
        {
            OutOfSync = true;
            DroppedOutOfSync?.Invoke();
            return;
        }

        foreach (ulong peer in drifted)
        {
            if (_departed.Add(peer) && PlayerOfPeer(peer) is > 0 and int player)
            {
                if (hostDrifted)
                {
                    // The new host drops them out with the old host's player.
                    _dropping.Add(player);
                }

                PlayerOutOfSync?.Invoke(player);
            }
        }

        if (hostDrifted)
        {
            // The host leaves next; the one who takes over goes on without everyone out of step.
            HostOutOfSync = true;
        }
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

    /// <summary>
    /// Host: a person's computer is out of the match (it left, or was out of step): its player
    /// is defeated on every computer at the same tick, and the others are told.
    /// </summary>
    private void RemovePeer(ulong peer, bool outOfSync)
    {
        if (!_acked.Remove(peer))
        {
            return;
        }

        _transport.Disconnect(peer);
        _departed.Add(peer);
        int player = PlayerOfPeer(peer);
        if (player > 0)
        {
            // As the original does with a player who drops out: they are defeated, on every
            // computer at the same tick, through the next turn's orders.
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

        if (outOfSync)
        {
            PlayerOutOfSync?.Invoke(player);
        }
        else
        {
            PlayerLeft?.Invoke(player);
        }

        // Turns that waited for its checksum can be judged without it.
        JudgeReadyTurns();
    }

    private void PeerGone(ulong peer)
    {
        if (IsHost)
        {
            if (_acked.ContainsKey(peer))
            {
                RemovePeer(peer, outOfSync: false);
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

    /// <summary>
    /// Every frame: the host tells everyone it is still there when no turn went out for a while
    /// (paused, or waiting on someone's computer, and whose); a joiner that heard nothing from the
    /// host for too long takes it for gone: its program froze or its line died without closing,
    /// and the next person takes over as when a host quits.
    /// </summary>
    private void KeepInTouch()
    {
        if (Out || HostGone || Change != HostChange.None)
        {
            return;
        }

        long now = _lagClock.ElapsedMilliseconds;
        if (IsHost)
        {
            if (_acked.Count > 0 && now - _lastSpoke >= HeartbeatMilliseconds)
            {
                _writer.Clear();
                _writer.WriteByte((byte)MessageType.HostWaiting);
                _writer.WriteVarInt(_waitingOnPlayer);
                foreach (ulong peer in _acked.Keys)
                {
                    _transport.Send(peer, _writer.Written);
                }

                _lastSpoke = now;
            }

            return;
        }

        ulong host = _transport.HostId;
        if (host != 0 && now - _hostHeardAt >= (_turnHeard ? HostSilenceMilliseconds : StartHostSilenceMilliseconds))
        {
            HostSilent?.Invoke();
            _transport.Disconnect(host);
            PeerGone(host);
        }
    }

    /// <summary>A joiner: the name of the person whose computer the host said just now that the match waits on; null for none.</summary>
    private string? HostWaitsOnName()
    {
        if (_hostWaitsOn <= 0 || _hostWaitsOn == LocalPlayer || _lagClock.ElapsedMilliseconds - _hostWaitsOnAt > (2 * HeartbeatMilliseconds) + 500)
        {
            return null;
        }

        foreach ((ulong _, int player, string name) in _people)
        {
            if (player == _hostWaitsOn)
            {
                return name.Length > 0 ? name : "a player";
            }
        }

        return "a player";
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
        HostOutOfSync = false;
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
        HostOutOfSync = false;
        _hostHeardAt = _lagClock.ElapsedMilliseconds;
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

    /// <summary>This computer's own game at a checked turn.</summary>
    private sealed class CheckedGame
    {
        public ulong Sum;

        public ulong[] Parts { get; } = new ulong[SimWorld.ChecksumPartNames.Count];

        public ulong[] Units { get; set; } = Array.Empty<ulong>();

        public int UnitCount;
    }
}
