using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// A match played over the network. Every order goes through the <see cref="LockstepSession"/>,
/// which hands it to the simulation on the same tick on every computer; ticks only run when the
/// session holds their orders. Computer players are run by the host alone, and their orders
/// travel like a person's.
/// </summary>
public partial class TerrainView
{
    private Label? _netLabel;
    private double _waitingSeconds;
    private string? _netNote;
    private double _netNoteSeconds;

    /// <summary>The network match this view plays; null for a match on this computer only.</summary>
    public LockstepSession? Lockstep { get; private set; }

    /// <summary>Players run by people on other computers: the computer players leave them alone.</summary>
    public IReadOnlySet<int> RemotePlayers { get; private set; } = new HashSet<int>();

    /// <summary>
    /// True where computer players think: on the host of a network match, or always on one
    /// computer. Joiners only carry out the orders the host sends.
    /// </summary>
    private bool RunsComputers => !Replaying && (Lockstep is null || Lockstep.IsHost);

    /// <summary>Makes the next match a network match; null makes it a match on this computer.</summary>
    public void UseNetwork(LockstepSession? lockstep, IReadOnlySet<int>? remotePlayers)
    {
        if (Lockstep is not null)
        {
            Lockstep.DesyncDetected -= OnDesync;
            Lockstep.Drifted -= OnDrifted;
            Lockstep.PlayerLeft -= OnPlayerLeft;
            Lockstep.PlayerOutOfSync -= OnPlayerOutOfSync;
            Lockstep.HostLost -= OnHostLost;
            Lockstep.HostSilent -= OnHostSilent;
            Lockstep.HostChanging -= OnHostChanging;
            Lockstep.HostChanged -= OnHostChanged;
            Lockstep.PauseChanged -= OnNetworkPause;
            Lockstep.PauseRefused -= OnPauseRefused;
            Lockstep.OrderApplied -= RecordNetworkOrder;
        }

        Lockstep = lockstep;
        RemotePlayers = remotePlayers ?? new HashSet<int>();
        _netNote = null;
        _hostRemovedNote = null;
        _waitingSeconds = 0;
        if (lockstep is not null)
        {
            lockstep.DesyncDetected += OnDesync;
            lockstep.Drifted += OnDrifted;
            lockstep.PlayerLeft += OnPlayerLeft;
            lockstep.PlayerOutOfSync += OnPlayerOutOfSync;
            lockstep.HostLost += OnHostLost;
            lockstep.HostSilent += OnHostSilent;
            lockstep.HostChanging += OnHostChanging;
            lockstep.HostChanged += OnHostChanged;
            lockstep.PauseChanged += OnNetworkPause;
            lockstep.PauseRefused += OnPauseRefused;
            lockstep.OrderApplied += RecordNetworkOrder;
        }
    }

    /// <summary>
    /// A network match is recorded from the orders the session hands the world, on the tick it
    /// hands them over: every player's, the computer players' and a dropped player's resignation,
    /// so the recording plays back the whole match on any computer that made it. The match's own
    /// log takes them too, so that the host can save the match and everyone keeps a copy.
    /// </summary>
    private void RecordNetworkOrder(PlayerCommand command)
    {
        if (_world is null || (_recorder is null && _orderLog is null))
        {
            return;
        }

        string line = OrderLine(_world.Tick, command);
        _recorder?.WriteLine(line);
        _orderLog?.Add(line);
    }

    /// <summary>
    /// Gives an order: straight to the simulation in a match on this computer, through the
    /// network session in a network match (it then runs a few ticks later everywhere).
    /// </summary>
    private void Issue(PlayerCommand command)
    {
        if (Replaying)
        {
            // A recorded game plays its own orders only.
            return;
        }

        if (Spectating && command.PlayerId == SimWorld.NeutralPlayer)
        {
            // Someone watching a match of computers gives no orders.
            return;
        }

        if (Lockstep is not null)
        {
            // Recorded once the session hands it to the world (RecordNetworkOrder).
            Lockstep.Submit(command);
        }
        else
        {
            RecordOrder(command);
            _world?.Enqueue(command);
        }
    }

    /// <summary>
    /// The menu's Resign: this computer's player gives up. They are defeated on the next tick on
    /// every computer, and the match goes on for the others; this player can watch, then leave.
    /// </summary>
    public void Resign()
    {
        if (_world is not null && _humanPlayer > SimWorld.NeutralPlayer && !_world.IsDefeated(_humanPlayer) && !_world.IsOver)
        {
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero));
        }
    }

    /// <summary>
    /// Uses a cheat for this computer's player, on the next tick: a switch goes on or off, the rest
    /// happen once. <paramref name="number"/> is the number typed after the words; the destroy
    /// cheat also takes the units picked out here, which it may spare.
    /// </summary>
    public void UseCheat(CheatCode code, int number = 0)
    {
        if (_world is not null && _humanPlayer > 0)
        {
            int[] picked = code == CheatCode.DestroyPlayer ? _selected.ToArray() : Array.Empty<int>();
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Cheat, picked, new FixVector2(Fix64.FromInt(number), Fix64.Zero), (int)code));
        }
    }

    /// <summary>The tick of the running match; 0 without one.</summary>
    public int MatchTick => _world?.Tick ?? 0;

    /// <summary>One line on this player's cheats and stockpiles, for automated checks.</summary>
    public string CheatSummary()
    {
        if (_world is null || _humanPlayer <= 0)
        {
            return "no match";
        }

        return $"player {_humanPlayer} gooch {(_world.HasCheat(_humanPlayer, CheatCode.Gooch) ? "on" : "off")}, kung fu {(_world.HasCheat(_humanPlayer, CheatCode.KungFu) ? "on" : "off")}, see all {(_world.HasCheat(_humanPlayer, CheatCode.SeeAll) ? "on" : "off")}, defeated {_world.IsDefeated(_humanPlayer)}, over {_world.IsOver}, wood {_world.GetStockpile(_humanPlayer, ResourceKind.Wood)}, food {_world.GetStockpile(_humanPlayer, ResourceKind.Food)}, gold {_world.GetStockpile(_humanPlayer, ResourceKind.Gold)}, stone {_world.GetStockpile(_humanPlayer, ResourceKind.Stone)}.";
    }

    /// <summary>Runs one tick when the network allows it; false while waiting for another computer.</summary>
    private bool StepWorld()
    {
        if (_world is null)
        {
            return false;
        }

        if (Lockstep is null || CatchingUp)
        {
            // A match on this computer; or a saved network game running its saved orders alone
            // up to where it was saved, before the turns go on together.
            FeedRecordedOrders();
            _world.Step();
        }
        else if (!Lockstep.TryStep(_world))
        {
            return false;
        }

        if (PrintChecksums && _world.Tick % 500 == 0)
        {
            GD.Print($"Checksum at tick {_world.Tick}: {_world.ComputeChecksum():X16}");
        }

        WriteDriftLogWhenReached();
        return true;
    }

    /// <summary>
    /// How fast this computer's clock runs. A joiner in step with the host has about as many of
    /// the host's sealed turns ahead of it as orders wait (one fewer just before the next turn
    /// comes). Far behind, it runs much faster to catch up; a turn or two behind, it runs
    /// <see cref="NetworkDrift"/> faster until it is back in step.
    /// <para>
    /// Each turn more adds 100 ms before the joiner sees its own orders carried out. Before, a
    /// joiner that had once fallen behind (a freeze, a slower load) caught up only to two turns
    /// more and stayed there for the rest of the match: two copies with a one-second freeze on the
    /// joiner stayed 3-4 turns ahead to the end instead of 1-2; now back to 1-2 in 9 seconds.
    /// </para>
    /// </summary>
    private double NetworkRate()
    {
        if (Lockstep is null || _world is null)
        {
            return GameSpeeds[_gameSpeed].Rate;
        }

        if (Lockstep.IsHost)
        {
            return GameSpeeds[_gameSpeed].Rate;
        }

        int behind = Lockstep.TurnsBuffered(_world) - Lockstep.InputDelay;
        double rate = GameSpeeds[_gameSpeed].Rate;
        return behind switch
        {
            > 2 => rate * (1.0 + Math.Min(3.0, behind * 0.25)),
            > 0 => rate * (1.0 + NetworkDrift),
            _ => rate,
        };
    }

    /// <summary>How much faster a joiner runs to get back in step: too little to see.</summary>
    private const double NetworkDrift = 0.05;

    // How a network match kept pace since the last --profile line.
    private int _profileStalls;
    private int _profileSpedUp;
    private int _profileFewestAhead = int.MaxValue;
    private int _profileMostAhead;

    /// <summary>Notes for --profile how this frame kept pace with the network match.</summary>
    private void ProfileNetwork(bool stalled)
    {
        if (!Profiling || Lockstep is null || _world is null)
        {
            return;
        }

        int ahead = Lockstep.TurnsBuffered(_world);
        _profileFewestAhead = Math.Min(_profileFewestAhead, ahead);
        _profileMostAhead = Math.Max(_profileMostAhead, ahead);
        _profileStalls += stalled ? 1 : 0;
        _profileSpedUp += NetworkRate() > GameSpeeds[_gameSpeed].Rate ? 1 : 0;
    }

    /// <summary>
    /// The --profile part of a network match: frames that waited for the next turn's orders
    /// (nothing moved in them), the fewest and most sealed turns this computer had ahead, and
    /// frames that ran faster to get back in step. Empty outside network matches.
    /// </summary>
    private string NetworkProfileText(int frames)
    {
        if (Lockstep is null)
        {
            return string.Empty;
        }

        string text = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $" | network: waited in {_profileStalls} of {frames} frames, {(_profileFewestAhead == int.MaxValue ? 0 : _profileFewestAhead)}-{_profileMostAhead} turns ahead, sped up in {_profileSpedUp}, orders wait {Lockstep.InputDelay} turns");
        _profileStalls = 0;
        _profileSpedUp = 0;
        _profileFewestAhead = int.MaxValue;
        _profileMostAhead = 0;
        return text;
    }

    /// <summary>Shows who the match waits for, and what went wrong on the network.</summary>
    private void UpdateNetworkLabel(double delta, bool stalled)
    {
        // Loading a saved game, a save made.
        string? local = SavedGameNote(delta);
        if (Lockstep is null)
        {
            // A match on this computer shows only its own notes.
            if (local is not null)
            {
                ShowTopNote(local);
            }
            else if (_netLabel is not null)
            {
                _netLabel.Visible = false;
            }

            return;
        }

        _waitingSeconds = stalled ? _waitingSeconds + delta : 0;
        _netNoteSeconds = Math.Max(0, _netNoteSeconds - delta);
        string? text = null;
        if (Lockstep.OutOfSync || Lockstep.LaggedOut)
        {
            // This computer was dropped: the question over the match says so, and nothing else shows.
            text = null;
        }
        else if (Lockstep.HostGone)
        {
            // Nobody could take over (string 10088).
            text = GameText(10088, "The host of this game has gone away!  (Chat is no longer available)");
        }
        else if (Lockstep.Change != HostChange.None && _hostChangeNote is not null)
        {
            text = _hostChangeNote;
        }
        else if (Lockstep.PausedBy > 0)
        {
            // "GAME PAUSED" is on the match's own line; this says whose pause it is.
            text = Lockstep.PausedBy == _humanPlayer ? "You paused the game." : $"{NameOfPlayer(Lockstep.PausedBy)} paused the game.";
        }
        else if (CatchingUp)
        {
            text = local;
        }
        else if (_waitingSeconds > 0.75 && Lockstep.WaitingFor is not null)
        {
            // A host that has gone quiet: the original's "The host is not responding - please wait..." (30621).
            text = !Lockstep.IsHost && _waitingSeconds > 3 && Lockstep.WaitingFor == "the host"
                ? GameText(30621, "The host is not responding - please wait...")
                : $"Waiting for {Lockstep.WaitingFor}...";
        }
        else if (_netNote is not null && _netNoteSeconds > 0)
        {
            text = _netNote;
        }
        else
        {
            text = local;
        }

        if (text is null)
        {
            if (_netLabel is not null)
            {
                _netLabel.Visible = false;
            }

            return;
        }

        ShowTopNote(text);
    }

    /// <summary>Shows a line of gold text at the top of the map view.</summary>
    private void ShowTopNote(string text)
    {
        if (_netLabel is null)
        {
            _netLabel = new Label
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,

                // The original's network messages are long ("... has been removed from the game.  Game will continue."): they wrap.
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            _netLabel.SetAnchorsPreset(Control.LayoutPreset.TopWide);
            _netLabel.OffsetTop = 48;
            _netLabel.OffsetLeft = 24;
            _netLabel.OffsetRight = -24;
            _netLabel.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.35f));
            _netLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
            _netLabel.AddThemeConstantOverride("outline_size", 6);
            _netLabel.AddThemeFontSizeOverride("font_size", 22);

            // Over the map: a child of the view itself would be stacked under the map like a row.
            _container.AddChild(_netLabel);
        }

        _netLabel.Visible = true;
        _netLabel.Text = text;
    }

    /// <summary>For automated checks (<c>--checksums</c>): prints the game state's checksum every 500 ticks, to compare a recording with its replay.</summary>
    public bool PrintChecksums { get; set; }

    /// <summary>For automated checks: the tick on which this computer's person orders all their units to the middle of the map; 0 for never.</summary>
    public int CheckOrderTick { get; set; }

    /// <summary>
    /// For automated checks (<c>--net-drift-at=TICK</c>): on this tick this computer's game gives
    /// its own person one gold that no other computer gives, so that it drifts from the others'.
    /// 0 for never.
    /// </summary>
    public int CheckDriftTick { get; set; }

    /// <summary>
    /// For automated checks (<c>--net-stall-at=TICK,SECONDS</c>): on this tick this computer's
    /// program stops for a while, as a frozen or badly lagging computer would. 0 for never.
    /// </summary>
    public int CheckStallTick { get; set; }

    /// <summary>How long the stall of <see cref="CheckStallTick"/> lasts, in seconds.</summary>
    public double CheckStallSeconds { get; set; }

    /// <summary>
    /// After each tick of a network match: prints the checksum every 200 ticks so the logs of
    /// two computers can be compared, and gives the automated check's order.
    /// </summary>
    private void NetworkTickDone()
    {
        if (Lockstep is null || _world is null)
        {
            return;
        }

        if (_world.Tick % 200 == 0)
        {
            GD.Print($"Net check: tick {_world.Tick} checksum {_world.ComputeChecksum():X16}");
        }

        if (CheckStallTick > 0 && _world.Tick == CheckStallTick)
        {
            GD.Print($"Net check: this computer stops for {CheckStallSeconds:0.#} s at tick {_world.Tick}.");
            System.Threading.Thread.Sleep(TimeSpan.FromSeconds(CheckStallSeconds));
        }

        if (CheckDriftTick > 0 && _world.Tick == CheckDriftTick && _humanPlayer > 0)
        {
            _world.AddToStockpile(_humanPlayer, ResourceKind.Gold, 1);
            GD.Print($"Net check: this computer's game drifts on purpose at tick {_world.Tick}.");
        }

        if (CheckOrderTick > 0 && _world.Tick == CheckOrderTick && _humanPlayer > 0)
        {
            var units = new List<int>();
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_playUnits[id].Building)
                {
                    units.Add(id);
                }
            }

            int middle = _world.Grid.Width / 2;
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Move, units.ToArray(), FixVector2.FromInts(middle, middle)));
            GD.Print($"Net check: player {_humanPlayer} sends {units.Count} units to the middle.");
        }
    }

    private void OnDesync(int turn, int player)
    {
        // The match goes on; the original's "The game is out-of-synch.  Log has been written."
        // was shown and the log written as the drift was heard of (OnDrifted).
        GD.PushWarning($"Network match: desync at turn {turn}, player {player}; nobody can tell whose game is wrong.");
    }

    private void OnPlayerLeft(int player)
    {
        // "Player '%s' has dropped out of the game!" (string 30612); the host has them resign.
        _netNote = GameText(30612, "Player '%s' has dropped out of the game!").Replace("%s", NameOfPlayer(player), StringComparison.Ordinal);
        _netNoteSeconds = 8;
        GD.Print($"Network match: player {player} left.");
    }

    private void OnPlayerOutOfSync(int player)
    {
        // The original: "Player '%s' is out-of-synch and has been removed from the game.  Game will continue." (31708).
        _netNote = GameText(31708, "Player '%s' is out-of-synch and has been removed from the game.  Game will continue.")
            .Replace("%s", NameOfPlayer(player), StringComparison.Ordinal);
        _netNoteSeconds = 10;
        GD.Print($"Network match: player {player} was out of step with the others and was removed; tick {_world?.Tick ?? 0}.");
    }

    private void OnHostLost()
    {
        GD.Print("Network match: the host left and nobody could take over.");
    }

    private void OnHostSilent()
    {
        GD.Print($"Network match: nothing from the host for {Lockstep?.HostSilenceMilliseconds / 1000} s at tick {_world?.Tick}; it is taken for gone.");
    }

    /// <summary>What the original says while a new host takes over (two lines, as in its message box).</summary>
    private string? _hostChangeNote;

    /// <summary>Why the old host left when the others removed it for being out of step, shown until the new host has taken over and a while after.</summary>
    private string? _hostRemovedNote;

    private void OnHostChanging(string oldHost, string newHost, bool here)
    {
        // "The host '%s' is gone!" (30608), or "Host '%s' is out-of-synch and has been removed from
        // the game.  Game will continue after host migration." (31709) when the others dropped it,
        // then "You are being promoted to host.  Waiting for connections..." (30610) or
        // "Attempting to connect to the new host '%s'..." (30611).
        string gone = (Lockstep?.HostOutOfSync == true
            ? GameText(31709, "Host '%s' is out-of-synch and has been removed from the game.  Game will continue after host migration.")
            : GameText(30608, "The host '%s' is gone!")).Replace("%s", oldHost, StringComparison.Ordinal);
        _hostRemovedNote = Lockstep?.HostOutOfSync == true ? gone : null;
        string next = here
            ? GameText(30610, "You are being promoted to host.  Waiting for connections...")
            : GameText(30611, "Attempting to connect to the new host '%s'...").Replace("%s", newHost, StringComparison.Ordinal);
        _hostChangeNote = gone + "\n" + next;
        string how = Lockstep?.HostOutOfSync == true ? "was out of step with the others and was removed" : "left";
        GD.Print($"Network match: the host {oldHost} {how}; {newHost} takes over{(here ? " (this computer)" : string.Empty)}; frame {Engine.GetProcessFrames()}.");
    }

    /// <summary>
    /// The original's Pause button in a network match: anyone may unpause; each person may pause
    /// four times (<see cref="LockstepSession.PausesPerPlayer"/>); people out of the match may not.
    /// False, with the original's note, when this computer's person may not pause.
    /// </summary>
    public bool PauseNetworkMatch()
    {
        if (Lockstep is null || _world is null)
        {
            return false;
        }

        if (!Lockstep.Pausing && (_humanPlayer <= SimWorld.NeutralPlayer || _world.IsDefeated(_humanPlayer)))
        {
            OnPauseRefused();
            return false;
        }

        Lockstep.RequestPause();
        return true;
    }

    private void OnNetworkPause(int player, bool paused)
    {
        GD.Print($"Network match: {(paused ? "paused" : "unpaused")} by player {player} at tick {_world?.Tick ?? 0}.");
    }

    private void OnPauseRefused()
    {
        // "You can't pause the game, you are over the pause limit" (string 10071)
        _netNote = GameText(10071, "You can't pause the game, you are over the pause limit");
        _netNoteSeconds = 6;
        GD.Print("Network match: pause refused.");
    }

    private void OnHostChanged(string newHost)
    {
        // "New host established.  Continuing the game in progress..." (30634), under why the old
        // host was removed when it was out of step (the hand-over itself takes only a moment).
        _hostChangeNote = null;
        _netNote = GameText(30634, "New host established.  Continuing the game in progress...");
        if (_hostRemovedNote is not null)
        {
            _netNote = _hostRemovedNote + "\n" + _netNote;
            _hostRemovedNote = null;
        }

        _netNoteSeconds = 8;
        GD.Print($"Network match: {newHost} is the host now; tick {_world?.Tick ?? 0}, frame {Engine.GetProcessFrames()}.");
    }
}
