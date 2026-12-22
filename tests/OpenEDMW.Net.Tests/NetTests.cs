using OpenEDMW.Sim;

namespace OpenEDMW.Net.Tests;

public class CodecTests
{
    [Fact]
    public void Commands_and_setups_survive_the_trip_bit_for_bit()
    {
        var command = new PlayerCommand(42, 3, CommandType.Build, new[] { 5, 9, 1000 }, new FixVector2(Fix64.FromRaw(-123456789), Fix64.FromRatio(7, 3)), 881);
        var writer = new PacketWriter();
        CommandCodec.Write(writer, command);
        var reader = new PacketReader(writer.Written);
        PlayerCommand back = CommandCodec.Read(ref reader);
        Assert.Equal(command.ExecuteTick, back.ExecuteTick);
        Assert.Equal(command.PlayerId, back.PlayerId);
        Assert.Equal(command.Type, back.Type);
        Assert.Equal(command.UnitIds, back.UnitIds);
        Assert.Equal(command.Target, back.Target);
        Assert.Equal(command.TargetUnitId, back.TargetUnitId);
        Assert.Equal(0, reader.Remaining);

        var setup = new MatchSetup { HostId = 77, Seed = 1234, MapType = 2, SizeIndex = 3, Tiles = 160 };
        setup.Seats[0] = new SeatInfo(SeatKind.Human, 77, "Hôst", 4, 7, 1);
        setup.Seats[5] = new SeatInfo(SeatKind.Computer, 0, "Computer", 2, 11, 2);
        setup.Options = new byte[] { 1, 2, 3 };
        setup.Rules = new MatchRules(6, 9, 500, GameVariant.Action, false, true, true, false, new[] { 1, 2 }, 10, MapBiome.Mixed);
        writer.Clear();
        setup.Write(writer);
        var setupReader = new PacketReader(writer.Written);
        MatchSetup copy = MatchSetup.Read(ref setupReader);
        Assert.Equal(setup.Seats, copy.Seats);
        Assert.Equal(setup.Options, copy.Options);
        Assert.Equal(setup.Rules with { Teams = null }, copy.Rules! with { Teams = null });
        Assert.Equal(new[] { 1, 2 }, copy.Rules!.Teams);
        Assert.Equal((77UL, 1234, 2, 3, 160), (copy.HostId, copy.Seed, copy.MapType, copy.SizeIndex, copy.Tiles));
        Assert.Equal(2, copy.PlayerOf(0) == 0 ? copy.Players.Count : -1);
        Assert.Equal(1, copy.PlayerOf(77));
    }

    [Fact]
    public void Damaged_messages_throw_instead_of_reading_rubbish()
    {
        var writer = new PacketWriter();
        CommandCodec.Write(writer, new PlayerCommand(1, 1, CommandType.Move, new[] { 1 }, FixVector2.Zero));
        byte[] cut = writer.ToArray()[..10];
        Assert.Throws<InvalidDataException>(() =>
        {
            var reader = new PacketReader(cut);
            CommandCodec.Read(ref reader);
        });
    }
}

public class LobbyTests
{
    [Fact]
    public void Joiners_take_open_seats_pick_colours_chat_and_start_together()
    {
        var hub = new LoopbackHub();
        var host = new MultiplayerSession(hub.CreateHost(1), "Host", "test", NewLobby(1));
        var alice = new MultiplayerSession(hub.Join(2, 1), "Alice", "test");
        var bob = new MultiplayerSession(hub.Join(3, 1), "Bob", "test");
        var heard = new List<string>();
        bob.ChatReceived += line => heard.Add($"{line.Speaker}: {line.Text}");
        Run(hub, host, alice, bob);

        Assert.True(alice.Seated);
        Assert.True(bob.Seated);
        Assert.Equal("Alice", host.Setup.Seats[1].Name);
        Assert.Equal("Bob", host.Setup.Seats[2].Name);
        Assert.Equal(SeatKind.Human, bob.Setup.Seats[1].Kind);

        // Alice asks for the host's colour: they swap.
        int hostColor = host.Setup.Seats[0].Color;
        int aliceColor = host.Setup.Seats[1].Color;
        alice.ChangeSeat(1, 3, hostColor, 1);
        alice.Say("hello");
        Run(hub, host, alice, bob);
        Assert.Equal(hostColor, bob.Setup.Seats[1].Color);
        Assert.Equal(aliceColor, bob.Setup.Seats[0].Color);
        Assert.Equal(3, bob.Setup.Seats[1].Nation);
        Assert.Contains("Alice: hello", heard);

        host.SetSeatKind(3, SeatKind.Computer, "Computer");
        MatchSetup? started = null;
        bob.MatchStarted += setup => started = setup;
        Assert.True(host.Start(99, 120));
        Run(hub, host, alice, bob);
        Assert.NotNull(started);
        Assert.Equal(4, started!.Players.Count);
        Assert.Equal(99, started.Seed);
        Assert.Equal(3, bob.Match!.LocalPlayer);
        Assert.Equal(1, host.Match!.LocalPlayer);
        Assert.Equal(SeatKind.Closed, started.Seats[4].Kind);
    }

    [Fact]
    public void Match_chat_carries_who_it_is_for_and_the_speakers_player()
    {
        var hub = new LoopbackHub();
        var host = new MultiplayerSession(hub.CreateHost(1), "Host", "test", NewLobby(1));
        var alice = new MultiplayerSession(hub.Join(2, 1), "Alice", "test");
        var bob = new MultiplayerSession(hub.Join(3, 1), "Bob", "test");
        var lobbyLines = new List<ChatLine>();
        bob.ChatReceived += lobbyLines.Add;
        Run(hub, host, alice, bob);
        alice.Say("ready?", ChatTo.Allies);
        Run(hub, host, alice, bob);

        // In the lobby nobody has a player number yet: the line is plain.
        Assert.Contains(new ChatLine("Alice", "ready?", 0, ChatTo.Allies, 0), lobbyLines);

        Assert.True(host.Start(5, 120));
        Run(hub, host, alice, bob);
        var heard = new List<ChatLine>();
        bob.ChatReceived += heard.Add;
        alice.Say("to my team", ChatTo.Allies);
        alice.Say("psst", ChatTo.Custom, ChatLine.BitOf(3));
        host.Say("hello all");
        Run(hub, host, alice, bob);
        // The host's own line comes straight from it, the others through it: only the set matters.
        Assert.Equal(3, heard.Count);
        Assert.Contains(new ChatLine("Alice", "to my team", 2, ChatTo.Allies, 0), heard);
        Assert.Contains(new ChatLine("Alice", "psst", 2, ChatTo.Custom, 8u), heard);
        Assert.Contains(new ChatLine("Host", "hello all", 1, ChatTo.All, 0), heard);
    }

    [Fact]
    public void Chat_lines_reach_the_players_they_are_for()
    {
        var world = new SimWorld(new NavGrid(8, 8, Enumerable.Repeat(true, 64).ToArray()));
        world.SetTeam(1, 1);
        world.SetTeam(2, 1);

        // Player 3 counts player 4 an ally; 4 has not answered.
        world.Enqueue(new PlayerCommand(0, 3, CommandType.SetDiplomacy, Array.Empty<int>(), new FixVector2(Fix64.One, Fix64.Zero), 4));
        world.Step();

        string Reached(ChatLine line) => string.Concat(Enumerable.Range(1, 4).Select(player => line.Reaches(world, player) ? player.ToString() : "-"));
        Assert.Equal("1234", Reached(new ChatLine("A", "x", 1, ChatTo.All)));
        Assert.Equal("12--", Reached(new ChatLine("A", "x", 1, ChatTo.Allies)));
        Assert.Equal("1-34", Reached(new ChatLine("A", "x", 1, ChatTo.Enemies)));
        Assert.Equal("--34", Reached(new ChatLine("C", "x", 3, ChatTo.Allies)));
        Assert.Equal("---4", Reached(new ChatLine("D", "x", 4, ChatTo.Allies)));
        Assert.Equal("1234", Reached(new ChatLine("D", "x", 4, ChatTo.Enemies)));
        Assert.Equal("1--4", Reached(new ChatLine("A", "x", 1, ChatTo.Custom, ChatLine.BitsOf(new[] { 4 }))));
        Assert.Equal("1234", Reached(new ChatLine(string.Empty, "Bob left the game.")));
    }

    [Fact]
    public void Wrong_versions_and_full_games_are_turned_away()
    {
        var hub = new LoopbackHub();
        MatchSetup lobby = NewLobby(1);
        lobby.Seats[2] = lobby.Seats[2] with { Kind = SeatKind.Closed };
        var host = new MultiplayerSession(hub.CreateHost(1), "Host", "v2", lobby);
        var old = new MultiplayerSession(hub.Join(2, 1), "Old", "v1");
        Run(hub, host, old);
        Assert.False(old.Seated);
        Assert.Contains("same version", old.RefusedReason);

        var first = new MultiplayerSession(hub.Join(3, 1), "First", "v2");
        var late = new MultiplayerSession(hub.Join(4, 1), "Late", "v2");
        Run(hub, host, first, late);
        Assert.True(first.Seated);
        Assert.False(late.Seated);
        Assert.Contains("full", late.RefusedReason);

        hub.Drop(3);
        Run(hub, host, first, late);
        Assert.Equal(SeatKind.Open, host.Setup.Seats[1].Kind);
    }

    [Fact]
    public void A_saved_game_keeps_each_persons_seat_and_needs_everyone_back()
    {
        var hub = new LoopbackHub();
        var host = new MultiplayerSession(hub.CreateHost(1), "Host", "t", NewLobby(1));
        var alice = new MultiplayerSession(hub.Join(2, 1), "Alice", "t");
        var bob = new MultiplayerSession(hub.Join(3, 1), "Bob", "t");
        Run(hub, host, alice, bob);
        Assert.True(alice.Seated && bob.Seated);

        // The saved game had the host as player 1, Bob as 2, a computer as 3 and Carol as 4.
        host.UseSavedGame("Evening game", "4 players", new[]
        {
            new SeatInfo(SeatKind.Human, 0, "Host", 1, 4, 0),
            new SeatInfo(SeatKind.Open, 0, "Bob", 2, 7, 0),
            new SeatInfo(SeatKind.Computer, 0, "Computer", 3, 9, 0),
            new SeatInfo(SeatKind.Open, 0, "Carol", 0, 12, 0),
        });
        Run(hub, host, alice, bob);
        Assert.Equal("Evening game", bob.Setup.SavedGameName);
        Assert.Equal("4 players", alice.Setup.SavedGameInfo);
        Assert.Equal(0, host.Setup.SeatOf(1));
        Assert.Equal(1, host.Setup.SeatOf(3)); // Bob sits where his name was kept
        Assert.Equal(3, host.Setup.SeatOf(2)); // Alice takes the seat left over
        Assert.Equal(4, host.Setup.Players.Count);
        Assert.Equal((4, 7, 12), (host.Setup.Seats[0].Color, host.Setup.Seats[1].Color, host.Setup.Seats[3].Color));
        Assert.Equal(SeatKind.Closed, host.Setup.Seats[4].Kind);

        // The seats are the saved game's: nobody changes them.
        alice.ChangeSeat(3, 2, 20, 3);
        host.SetSeatKind(2, SeatKind.Closed);
        Run(hub, host, alice, bob);
        Assert.Equal((0, 12, 0), (host.Setup.Seats[3].Nation, host.Setup.Seats[3].Color, host.Setup.Seats[3].Team));
        Assert.Equal(SeatKind.Computer, host.Setup.Seats[2].Kind);

        // A new match needs the saved game set aside first; one more person finds no seat.
        Assert.False(host.Start(5, 120));
        var dave = new MultiplayerSession(hub.Join(4, 1), "Dave", "t");
        Run(hub, host, alice, bob, dave);
        Assert.False(dave.Seated);
        Assert.Contains("too many players", dave.RefusedReason);

        // Alice leaves: her seat waits for Carol again, and the game cannot go on without her.
        hub.Drop(2);
        Run(hub, host, bob);
        Assert.Equal((SeatKind.Open, "Carol"), (host.Setup.Seats[3].Kind, host.Setup.Seats[3].Name));
        Assert.False(host.StartSaved(new byte[] { 1, 2, 3 }, 101, out string problem));
        Assert.Equal("This saved game requires 3 players, the lobby contains only 2.", problem);

        // Someone else may sit in for Carol, and moves over when she comes.
        var zed = new MultiplayerSession(hub.Join(6, 1), "Zed", "t");
        Run(hub, host, bob, zed);
        Assert.Equal(3, host.Setup.SeatOf(6));
        var carol = new MultiplayerSession(hub.Join(5, 1), "carol", "t");
        Run(hub, host, bob, carol, zed);
        Assert.Equal(3, host.Setup.SeatOf(5));
        Assert.Equal(-1, host.Setup.SeatOf(6));
        Assert.Contains("too many players", zed.RefusedReason);
        MatchSetup? started = null;
        carol.MatchStarted += setup => started = setup;
        Assert.True(host.StartSaved(new byte[] { 1, 2, 3 }, 101, out problem), problem);
        Run(hub, host, bob, carol);
        Assert.NotNull(started);
        Assert.Equal(101, started!.ResumeTick);
        Assert.Equal(new byte[] { 1, 2, 3 }, started.SavedGame);
        Assert.Equal(4, carol.Match!.LocalPlayer);
        Assert.Equal(2, bob.Match!.LocalPlayer);
        Assert.Equal(101, bob.Match.ResumeTick);
    }

    [Fact]
    public void Going_back_to_a_random_map_opens_the_kept_seats_to_anyone()
    {
        var hub = new LoopbackHub();
        var host = new MultiplayerSession(hub.CreateHost(1), "Host", "t", NewLobby(1));
        host.UseSavedGame("Save", string.Empty, new[]
        {
            new SeatInfo(SeatKind.Human, 0, "Host", 0, 0, 0),
            new SeatInfo(SeatKind.Open, 0, "Bob", 0, 1, 0),
        });
        Assert.True(host.Setup.IsSavedGame);
        host.ClearSavedGame();
        Assert.False(host.Setup.IsSavedGame);
        Assert.Equal((SeatKind.Open, string.Empty), (host.Setup.Seats[1].Kind, host.Setup.Seats[1].Name));
        var anyone = new MultiplayerSession(hub.Join(2, 1), "Anyone", "t");
        Run(hub, host, anyone);
        host.ChangeSeat(1, 3, 5, 2);
        Assert.Equal(1, host.Setup.SeatOf(2));
        Assert.Equal(3, host.Setup.Seats[1].Nation);
    }

    [Fact]
    public void The_host_measures_each_persons_ping_and_everyone_sees_the_column()
    {
        var hub = new LoopbackHub();
        var host = new MultiplayerSession(hub.CreateHost(1), "Host", "test", NewLobby(1)) { PingMilliseconds = 0 };
        var alice = new MultiplayerSession(hub.Join(2, 1), "Alice", "test");
        var bob = new MultiplayerSession(hub.Join(3, 1), "Bob", "test");
        int changes = 0;
        bob.PingsChanged += () => changes++;
        host.SetSeatKind(3, SeatKind.Computer, "Computer");
        Run(hub, host, alice, bob);

        // Every person's seat but the host's has a ping, on the host and on everyone else.
        int bobSeat = host.Setup.SeatOf(3);
        Assert.Equal(2, bobSeat);
        Assert.Equal(-1, host.PingOf(0));
        Assert.InRange(host.PingOf(1), 0, 1000);
        Assert.InRange(host.PingOf(bobSeat), 0, 1000);
        Assert.Equal(-1, host.PingOf(3));
        Assert.Equal(-1, bob.PingOf(0));
        Assert.InRange(bob.PingOf(1), 0, 1000);
        Assert.InRange(alice.PingOf(bobSeat), 0, 1000);
        Assert.True(changes > 0);

        // Alice leaves: her seat has no ping any more, anywhere.
        hub.Drop(2);
        Run(hub, host, bob);
        Assert.Equal(-1, host.PingOf(1));
        Assert.Equal(-1, bob.PingOf(1));
        Assert.InRange(bob.PingOf(bobSeat), 0, 1000);
    }

    internal static MatchSetup NewLobby(ulong hostId)
    {
        var setup = new MatchSetup();
        setup.Seats[0] = new SeatInfo(SeatKind.Human, hostId, "Host", 0, 0, 0);
        setup.Seats[1] = setup.Seats[1] with { Kind = SeatKind.Open };
        setup.Seats[2] = setup.Seats[2] with { Kind = SeatKind.Open };
        return setup;
    }

    internal static void Run(LoopbackHub hub, params MultiplayerSession[] sessions)
    {
        for (int i = 0; i < 10; i++)
        {
            hub.Pump();
            foreach (MultiplayerSession session in sessions)
            {
                session.Poll();
            }
        }
    }
}

public class LockstepTests
{
    [Fact]
    public void Three_computers_giving_orders_under_lag_keep_identical_games()
    {
        var hub = new LoopbackHub { Delay = 3 };
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 3);

        var orders = new Random(5);
        for (int frame = 0; frame < 600; frame++)
        {
            hub.Pump();
            for (int i = 0; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                LockstepSession match = sessions[i].Match!;
                if (orders.Next(8) == 0)
                {
                    int player = match.LocalPlayer;
                    var target = FixVector2.FromInts(orders.Next(1, 23), orders.Next(1, 23));
                    match.Submit(new PlayerCommand(0, player, orders.Next(3) == 0 ? CommandType.Attack : CommandType.Move, UnitsOf(worlds[i], player), target, orders.Next(0, 9)));
                }

                match.TryStep(worlds[i]);
            }
        }

        // Let everyone reach the same tick.
        int goal = worlds.Min(world => world.Tick);
        Assert.True(goal > 300, $"only reached tick {goal}");
        foreach (SimWorld world in worlds)
        {
            Assert.True(world.Tick >= goal);
        }

        Assert.All(sessions, session => Assert.False(session.Match!.Desynced));

        // Every world passed through the same states: compare at the lowest tick reached.
        ulong[] sums = new ulong[3];
        for (int i = 0; i < 3; i++)
        {
            sums[i] = ChecksumAt(sessions, worlds, i, goal, hub);
        }

        Assert.Equal(sums[0], sums[1]);
        Assert.Equal(sums[0], sums[2]);
        Assert.NotEqual(World().ComputeChecksum(), sums[0]);
    }

    [Fact]
    public void Every_computer_can_record_the_whole_match_and_play_it_again_alone()
    {
        var hub = new LoopbackHub { Delay = 2 };
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 3);
        var recordings = new List<(int At, PlayerCommand Command)>[3];
        for (int i = 0; i < 3; i++)
        {
            var recording = new List<(int At, PlayerCommand Command)>();
            SimWorld world = worlds[i];
            sessions[i].Match!.OrderApplied += command => recording.Add((world.Tick, command));
            recordings[i] = recording;
        }

        var orders = new Random(9);
        for (int frame = 0; frame < 400; frame++)
        {
            hub.Pump();
            for (int i = 0; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                LockstepSession match = sessions[i].Match!;
                if (orders.Next(6) == 0)
                {
                    int player = match.LocalPlayer;
                    var target = FixVector2.FromInts(orders.Next(1, 23), orders.Next(1, 23));
                    match.Submit(new PlayerCommand(0, player, orders.Next(3) == 0 ? CommandType.Attack : CommandType.Move, UnitsOf(worlds[i], player), target, orders.Next(0, 9)));
                }

                match.TryStep(worlds[i]);
            }
        }

        // Each computer wrote down everyone's orders, not only its own.
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(new[] { 1, 2, 3 }, recordings[i].Select(order => order.Command.PlayerId).Distinct().Order());
        }

        // Played back alone, without the network, each recording is the same match tick for tick.
        for (int i = 0; i < 3; i++)
        {
            SimWorld replay = World();
            int next = 0;
            while (replay.Tick < worlds[i].Tick)
            {
                while (next < recordings[i].Count && recordings[i][next].At <= replay.Tick)
                {
                    replay.Enqueue(recordings[i][next].Command);
                    next++;
                }

                replay.Step();
            }

            Assert.Equal(worlds[i].ComputeChecksum(), replay.ComputeChecksum());
        }

        Assert.NotEqual(World().ComputeChecksum(), worlds[0].ComputeChecksum());
    }

    [Fact]
    public void A_saved_match_goes_on_together_from_the_tick_it_was_saved_on()
    {
        // A match is played for a while; the host writes down every order with its tick, as a saved game does.
        var hub = new LoopbackHub { Delay = 2 };
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 2);
        var log = new List<(int At, PlayerCommand Command)>();
        var checksums = new Dictionary<int, ulong>();
        SimWorld played = worlds[0];
        sessions[0].Match!.OrderApplied += command => log.Add((played.Tick, command));
        var orders = new Random(4);
        for (int frame = 0; frame < 300; frame++)
        {
            hub.Pump();
            for (int i = 0; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                GiveRandomOrder(orders, sessions[i].Match!, worlds[i]);
                if (sessions[i].Match!.TryStep(worlds[i]) && i == 0)
                {
                    checksums[played.Tick] = played.ComputeChecksum();
                }
            }
        }

        // Saved on an odd tick, in the middle of a turn: the orders given before it, and the tick.
        int saved = played.Tick % 2 == 1 ? played.Tick : played.Tick - 1;
        Assert.True(saved > 100);
        List<(int At, PlayerCommand Command)> savedOrders = log.Where(order => order.At < saved).ToList();
        Assert.Contains(savedOrders, order => order.Command.PlayerId == 2);

        // Later the same people continue it: the lobby keeps the joiner's seat, the start carries the tick.
        var again = new LoopbackHub { Delay = 2 };
        var host = new MultiplayerSession(again.CreateHost(1), "Host", "t", LobbyTests.NewLobby(1));
        var joiner = new MultiplayerSession(again.Join(2, 1), "Player 2", "t");
        host.UseSavedGame("Saved", string.Empty, new[]
        {
            new SeatInfo(SeatKind.Human, 0, "Host", 0, 0, 0),
            new SeatInfo(SeatKind.Open, 0, "Player 2", 0, 1, 0),
            new SeatInfo(SeatKind.Computer, 0, "Computer", 0, 2, 0),
        });
        LobbyTests.Run(again, host, joiner);
        Assert.True(host.StartSaved(new byte[] { 9 }, saved, out string problem), problem);
        LobbyTests.Run(again, host, joiner);
        var resumed = new[] { host, joiner };
        var continued = new[] { World(), World() };

        // Every computer runs the saved orders alone up to the saved tick: the match as it was.
        foreach (SimWorld world in continued)
        {
            int next = 0;
            while (world.Tick < saved)
            {
                while (next < savedOrders.Count && savedOrders[next].At <= world.Tick)
                {
                    world.Enqueue(savedOrders[next].Command);
                    next++;
                }

                world.Step();
            }

            Assert.Equal(checksums[saved], world.ComputeChecksum());
        }

        // From there the turns go on together: new orders run on both, and the games stay the same.
        int joinerOrders = 0;
        joiner.Match!.OrderApplied += command => joinerOrders += command.PlayerId == 2 ? 1 : 0;
        for (int frame = 0; frame < 300; frame++)
        {
            again.Pump();
            for (int i = 0; i < resumed.Length; i++)
            {
                resumed[i].Poll();
                GiveRandomOrder(orders, resumed[i].Match!, continued[i]);
                resumed[i].Match!.TryStep(continued[i]);
            }
        }

        Assert.True(continued[0].Tick > saved + 150, $"the host reached tick {continued[0].Tick} from {saved}");
        Assert.True(joinerOrders > 0);
        int common = Math.Min(continued[0].Tick, continued[1].Tick) + 20;
        Assert.Equal(ChecksumAt(resumed, continued, 0, common, again), ChecksumAt(resumed, continued, 1, common, again));
        Assert.False(host.Match!.Desynced);
    }

    private static void GiveRandomOrder(Random orders, LockstepSession match, SimWorld world)
    {
        if (orders.Next(5) == 0)
        {
            int player = match.LocalPlayer;
            var target = FixVector2.FromInts(orders.Next(1, 23), orders.Next(1, 23));
            match.Submit(new PlayerCommand(0, player, CommandType.Move, UnitsOf(world, player), target));
        }
    }

    [Fact]
    public void A_joiner_cannot_give_orders_for_someone_else()
    {
        var hub = new LoopbackHub();
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 2);
        Assert.False(sessions[1].Match!.Submit(new PlayerCommand(0, 1, CommandType.Move, UnitsOf(worlds[1], 1), FixVector2.FromInts(5, 5))));
        Assert.True(sessions[1].Match!.Submit(new PlayerCommand(0, 2, CommandType.Move, UnitsOf(worlds[1], 2), FixVector2.FromInts(5, 5))));
        Assert.True(sessions[0].Match!.Submit(new PlayerCommand(0, 3, CommandType.Move, UnitsOf(worlds[0], 3), FixVector2.FromInts(9, 9))), "the host commands the computer player");
    }

    [Fact]
    public void A_drifted_game_is_noticed_by_everyone()
    {
        var hub = new LoopbackHub { Delay = 2 };
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 3);
        worlds[2].AddToStockpile(2, ResourceKind.Gold, 1);
        var seen = new List<(int Turn, int Player)>();
        sessions[1].Match!.DesyncDetected += (turn, player) => seen.Add((turn, player));
        Play(hub, sessions, worlds, 200);
        Assert.True(sessions[0].Match!.Desynced);
        Assert.Single(seen);
        Assert.Equal(3, seen[0].Player);
    }

    [Fact]
    public void The_host_waits_for_a_frozen_joiner_and_goes_on_when_it_leaves()
    {
        var hub = new LoopbackHub();
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 2);
        int left = 0;
        sessions[0].Match!.PlayerLeft += player => left = player;

        // Only the host plays: it may not run far ahead.
        for (int frame = 0; frame < 400; frame++)
        {
            hub.Pump();
            sessions[0].Poll();
            sessions[0].Match!.TryStep(worlds[0]);
        }

        int frozenAt = worlds[0].Tick;
        Assert.InRange(frozenAt, 1, (LockstepSession.MaxLeadTurns + 1) * LockstepSession.TicksPerTurn);
        Assert.Equal("Player 2", sessions[0].Match!.WaitingFor);

        hub.Drop(2);
        Play(hub, sessions[..1], worlds[..1], 100);
        Assert.Equal(2, left);
        Assert.True(worlds[0].Tick > frozenAt + 50);

        // As in the original, a player who drops out is defeated: the host has them resign.
        Assert.True(worlds[0].HasResigned(2));
        Assert.True(worlds[0].IsDefeated(2));
        Assert.False(worlds[0].IsDefeated(1));
    }

    [Fact]
    public void A_lone_joiner_takes_over_when_the_host_is_gone_and_runs_the_computer_player()
    {
        var hub = new LoopbackHub();
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 2);
        bool lost = false;
        string changing = string.Empty;
        string changed = string.Empty;
        LockstepSession joiner = sessions[1].Match!;
        joiner.HostLost += () => lost = true;
        joiner.HostChanging += (old, next, here) => changing = $"{old} -> {next} {here}";
        joiner.HostChanged += next => changed = next;
        Play(hub, sessions, worlds, 50);
        Assert.False(joiner.Submit(new PlayerCommand(0, 3, CommandType.Move, Array.Empty<int>(), FixVector2.FromInts(5, 5))));
        hub.Drop(1);
        int tick = worlds[1].Tick;
        Play(hub, sessions[1..], worlds[1..], 100);

        // As in the original: the only person left is promoted to host and plays on.
        Assert.False(lost);
        Assert.Equal("Host -> Player 2 True", changing);
        Assert.Equal("Player 2", changed);
        Assert.True(joiner.IsHost);
        Assert.Equal(HostChange.None, joiner.Change);
        Assert.True(worlds[1].Tick > tick + 50, $"stuck at {worlds[1].Tick}");
        Assert.True(worlds[1].HasResigned(1), "the old host's player drops out");
        Assert.True(joiner.Submit(new PlayerCommand(0, 3, CommandType.Move, Array.Empty<int>(), FixVector2.FromInts(5, 5))), "the new host gives the computer player's orders");
    }

    [Fact]
    public void When_the_host_dies_the_next_person_takes_over_and_nobody_misses_a_turn()
    {
        var hub = new LoopbackHub { Delay = 3 };
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 3);
        var orders = new Random(9);
        void Frame(int from)
        {
            hub.Pump();
            for (int i = from; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                LockstepSession match = sessions[i].Match!;
                if (orders.Next(6) == 0)
                {
                    int player = match.LocalPlayer;
                    match.Submit(new PlayerCommand(0, player, CommandType.Move, UnitsOf(worlds[i], player), FixVector2.FromInts(orders.Next(1, 23), orders.Next(1, 23))));
                }

                match.TryStep(worlds[i]);
            }
        }

        for (int frame = 0; frame < 200; frame++)
        {
            Frame(0);
        }

        // The host dies with turns on their way: player 3's computer gets them, player 2's not.
        var notes = new List<string>();
        sessions[1].Match!.HostChanging += (old, next, here) => notes.Add($"2: {old} gone, {next} takes over, here {here}");
        sessions[2].Match!.HostChanging += (old, next, here) => notes.Add($"3: {old} gone, {next} takes over, here {here}");
        hub.Crash(1, 2);
        int dropped = worlds[1].Tick;
        for (int frame = 0; frame < 400; frame++)
        {
            Frame(1);
        }

        Assert.Contains("2: Host gone, Player 2 takes over, here True", notes);
        Assert.Contains("3: Host gone, Player 2 takes over, here False", notes);
        Assert.True(sessions[1].Match!.IsHost);
        Assert.False(sessions[2].Match!.IsHost);
        Assert.True(sessions[1].Match!.TurnsHandedOver > 0, "the new host had missed turns the other had");
        Assert.All(sessions[1..], session => Assert.Equal(HostChange.None, session.Match!.Change));
        Assert.All(sessions[1..], session => Assert.False(session.Match!.Desynced));
        Assert.True(worlds[1].Tick > dropped + 200, $"stuck at {worlds[1].Tick}");

        // The one behind catches up with the other; then both must hold the same game.
        int goal = Math.Max(worlds[1].Tick, worlds[2].Tick);
        MultiplayerSession[] left = sessions[1..];
        SimWorld[] leftWorlds = worlds[1..];
        Assert.Equal(ChecksumAt(left, leftWorlds, 0, goal, hub), ChecksumAt(left, leftWorlds, 1, goal, hub));
        Assert.True(worlds[1].HasResigned(1));
        Assert.True(worlds[2].HasResigned(1));
        Assert.False(worlds[2].HasResigned(3));
        Assert.True(sessions[1].Match!.Submit(new PlayerCommand(0, 4, CommandType.Move, Array.Empty<int>(), FixVector2.FromInts(5, 5))), "the new host runs the computer player");
    }

    [Fact]
    public void Anyone_pauses_a_network_match_four_times_and_anyone_unpauses_it()
    {
        var hub = new LoopbackHub { Delay = 2 };
        (MultiplayerSession[] sessions, SimWorld[] worlds) = StartMatch(hub, 2);
        LockstepSession host = sessions[0].Match!;
        LockstepSession joiner = sessions[1].Match!;
        int refused = 0;
        joiner.PauseRefused += () => refused++;
        Play(hub, sessions, worlds, 60);

        // The joiner pauses: both computers stop before the same turn and stay there.
        joiner.RequestPause();
        Play(hub, sessions, worlds, 60);
        Assert.Equal(2, host.PausedBy);
        Assert.Equal(2, joiner.PausedBy);
        int stopped = worlds[0].Tick;
        Assert.Equal(stopped, worlds[1].Tick);
        Play(hub, sessions, worlds, 60);
        Assert.Equal(stopped, worlds[0].Tick);
        Assert.Equal(stopped, worlds[1].Tick);

        // Anyone may unpause: the host does.
        host.RequestPause();
        Play(hub, sessions, worlds, 60);
        Assert.Equal(0, host.PausedBy);
        Assert.Equal(0, joiner.PausedBy);
        Assert.True(worlds[1].Tick > stopped + 20);

        // Three more pauses for the joiner; the fifth is refused, as in the original.
        for (int pause = 2; pause <= LockstepSession.PausesPerPlayer; pause++)
        {
            joiner.RequestPause();
            Play(hub, sessions, worlds, 40);
            Assert.Equal(2, joiner.PausedBy);
            joiner.RequestPause();
            Play(hub, sessions, worlds, 40);
            Assert.Equal(0, joiner.PausedBy);
        }

        joiner.RequestPause();
        Play(hub, sessions, worlds, 40);
        Assert.Equal(1, refused);
        Assert.False(joiner.Pausing);
        Assert.False(host.Pausing);

        // The host still has its own.
        host.RequestPause();
        Play(hub, sessions, worlds, 40);
        Assert.Equal(1, joiner.PausedBy);
        Assert.Equal(worlds[0].Tick, worlds[1].Tick);
        Assert.Equal(worlds[0].ComputeChecksum(), worlds[1].ComputeChecksum());
    }

    [Fact]
    public void Direct_connections_find_the_new_host_on_the_old_hosts_port()
    {
        TcpTransport hostTransport = TcpTransport.Host(0);
        using TcpTransport secondTransport = TcpTransport.Join("127.0.0.1", hostTransport.Port);
        using TcpTransport thirdTransport = TcpTransport.Join("127.0.0.1", hostTransport.Port);
        MatchSetup lobby = LobbyTests.NewLobby(hostTransport.LocalId);
        var host = new MultiplayerSession(hostTransport, "Host", "t", lobby);
        var second = new MultiplayerSession(secondTransport, "Second", "t");
        var third = new MultiplayerSession(thirdTransport, "Third", "t");
        Wait(() => second.Seated && third.Seated, host, second, third);
        Assert.True(host.Start(5, 64));
        Wait(() => second.Match is not null && third.Match is not null, host, second, third);

        MultiplayerSession[] sessions = { host, second, third };
        SimWorld[] worlds = { World(), World(), World() };
        Steps(sessions, worlds, 100);
        host.Dispose();

        // The two left carry on: the first in player order hosts on the port the old host used.
        MultiplayerSession[] left = { second, third };
        SimWorld[] leftWorlds = worlds[1..];
        int secondPlayer = second.Match!.LocalPlayer;
        second.Match!.Submit(new PlayerCommand(0, secondPlayer, CommandType.Move, UnitsOf(leftWorlds[0], secondPlayer), FixVector2.FromInts(20, 20)));
        Steps(left, leftWorlds, 300);
        Assert.Equal(secondPlayer == 2, second.IsHost);
        Assert.Equal(300, leftWorlds[0].Tick);
        Assert.Equal(300, leftWorlds[1].Tick);
        Assert.Equal(leftWorlds[0].ComputeChecksum(), leftWorlds[1].ComputeChecksum());
        Assert.True(leftWorlds[0].HasResigned(1));
    }

    [Fact]
    public void A_person_the_host_boots_hears_why_even_over_a_direct_connection()
    {
        using TcpTransport hostTransport = TcpTransport.Host(0);
        using TcpTransport joinerTransport = TcpTransport.Join("127.0.0.1", hostTransport.Port);
        var host = new MultiplayerSession(hostTransport, "Host", "t", LobbyTests.NewLobby(hostTransport.LocalId));
        var joiner = new MultiplayerSession(joinerTransport, "Ben", "t");
        var heard = new List<string>();
        host.ChatReceived += line => heard.Add(line.Text);
        bool hostLeft = false;
        joiner.HostLeft += () => hostLeft = true;
        Wait(() => joiner.Seated, host, joiner);

        // The refusal goes out before the line closes, so the person learns why.
        int seat = host.Setup.SeatOf(joinerTransport.LocalId);
        host.Kick(seat, "The server has removed you from the game.");
        Wait(() => joiner.RefusedReason is not null, host, joiner);
        Assert.Equal("The server has removed you from the game.", joiner.RefusedReason);
        Assert.Equal(SeatKind.Open, host.Setup.Seats[seat].Kind);
        Assert.Contains("Ben was removed from the game.", heard);

        // The line closing afterwards is no news: the joiner is not told the host left.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 4000)
        {
            host.Poll();
            joiner.Poll();
            Thread.Sleep(5);
        }

        Assert.False(hostLeft);
    }

    /// <summary>Runs direct-connection sessions until every world reaches a tick (10 s at most).</summary>
    private static void Steps(MultiplayerSession[] sessions, SimWorld[] worlds, int tick)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (worlds.Any(world => world.Tick < tick) && clock.ElapsedMilliseconds < 10000)
        {
            for (int i = 0; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                if (worlds[i].Tick < tick)
                {
                    sessions[i].Match!.TryStep(worlds[i]);
                }
            }

            Thread.Sleep(1);
        }
    }

    [Fact]
    public void Direct_connections_carry_a_lobby_and_a_match()
    {
        using TcpTransport hostTransport = TcpTransport.Host(0);
        using TcpTransport joinTransport = TcpTransport.Join("127.0.0.1", hostTransport.Port);
        MatchSetup lobby = LobbyTests.NewLobby(hostTransport.LocalId);
        var host = new MultiplayerSession(hostTransport, "Host", "t", lobby);
        var joiner = new MultiplayerSession(joinTransport, "Joiner", "t");
        Wait(() => joiner.Seated, host, joiner);
        host.SetSeatKind(2, SeatKind.Computer, "Computer");
        Assert.True(host.Start(5, 64));
        Wait(() => joiner.Match is not null, host, joiner);

        SimWorld[] worlds = { World(), World() };
        MultiplayerSession[] sessions = { host, joiner };
        joiner.Match!.Submit(new PlayerCommand(0, 2, CommandType.Move, UnitsOf(worlds[1], 2), FixVector2.FromInts(20, 20)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while ((worlds[0].Tick < 200 || worlds[1].Tick < 200) && clock.ElapsedMilliseconds < 10000)
        {
            for (int i = 0; i < 2; i++)
            {
                sessions[i].Poll();
                if (worlds[i].Tick < 200)
                {
                    sessions[i].Match!.TryStep(worlds[i]);
                }
            }

            Thread.Sleep(1);
        }

        Assert.Equal(200, worlds[0].Tick);
        Assert.Equal(200, worlds[1].Tick);
        Assert.Equal(worlds[0].ComputeChecksum(), worlds[1].ComputeChecksum());
        Assert.False(host.Match!.Desynced);
    }

    private static void Wait(Func<bool> done, params MultiplayerSession[] sessions)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < 5000)
        {
            foreach (MultiplayerSession session in sessions)
            {
                session.Poll();
            }

            Thread.Sleep(2);
        }

        Assert.True(done());
    }

    private static ulong ChecksumAt(MultiplayerSession[] sessions, SimWorld[] worlds, int index, int tick, LoopbackHub hub)
    {
        // The worlds are stepped on together to the same tick before comparing.
        int guard = 0;
        while (worlds.Any(world => world.Tick < tick) && guard++ < 1000)
        {
            hub.Pump();
            for (int i = 0; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                if (worlds[i].Tick < tick)
                {
                    sessions[i].Match!.TryStep(worlds[i]);
                }
            }
        }

        Assert.Equal(tick, worlds[index].Tick);
        return worlds[index].ComputeChecksum();
    }

    private static void Play(LoopbackHub hub, MultiplayerSession[] sessions, SimWorld[] worlds, int frames)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            hub.Pump();
            for (int i = 0; i < sessions.Length; i++)
            {
                sessions[i].Poll();
                sessions[i].Match?.TryStep(worlds[i]);
            }
        }
    }

    private static (MultiplayerSession[] Sessions, SimWorld[] Worlds) StartMatch(LoopbackHub hub, int people)
    {
        MatchSetup lobby = LobbyTests.NewLobby(1);
        lobby.Seats[2] = lobby.Seats[2] with { Kind = people > 2 ? SeatKind.Open : SeatKind.Computer, Name = people > 2 ? string.Empty : "Computer" };
        lobby.Seats[3] = lobby.Seats[3] with { Kind = people > 2 ? SeatKind.Computer : SeatKind.Closed, Name = "Computer" };
        var sessions = new MultiplayerSession[people];
        sessions[0] = new MultiplayerSession(hub.CreateHost(1), "Host", "t", lobby);
        for (int i = 1; i < people; i++)
        {
            sessions[i] = new MultiplayerSession(hub.Join((ulong)i + 1, 1), $"Player {i + 1}", "t");
        }

        LobbyTests.Run(hub, sessions);
        Assert.True(sessions[0].Start(1, 24, 2));
        LobbyTests.Run(hub, sessions);
        Assert.All(sessions, session => Assert.NotNull(session.Match));
        return (sessions, Enumerable.Range(0, people).Select(_ => World()).ToArray());
    }

    private static int[] UnitsOf(SimWorld world, int player)
    {
        var units = new List<int>();
        for (int id = 0; world.IsAlive(id) || id < 9; id++)
        {
            if (world.IsAlive(id) && world.GetOwner(id) == player)
            {
                units.Add(id);
            }
        }

        return units.ToArray();
    }

    private static SimWorld World()
    {
        var cells = new bool[24 * 24];
        Array.Fill(cells, true);
        var world = new SimWorld(new NavGrid(24, 24, cells));
        var stats = new UnitStats(50, 4, Fix64.FromRatio(3, 2), Fix64.FromInt(6), 20);
        for (int player = 1; player <= 3; player++)
        {
            for (int i = 0; i < 3; i++)
            {
                world.SpawnUnit(player, 100 + player, NavGrid.CellCenter((player * 6) + i, 4 + (player * 4)), Fix64.FromInt(2), stats);
            }
        }

        return world;
    }
}

public class BandwidthTests
{
    [Fact]
    public void A_huge_selection_costs_about_a_byte_a_unit_and_comes_back_whole()
    {
        int[] units = Enumerable.Range(5000, 200_000).ToArray();
        units[10] = 3;
        var command = new PlayerCommand(8, 2, CommandType.Move, units, FixVector2.FromInts(40, 50));
        var writer = new PacketWriter();
        CommandCodec.WriteList(writer, new[] { command, command });
        Assert.InRange(writer.Length, 400_000, 420_000);

        var reader = new PacketReader(writer.Written);
        List<PlayerCommand> back = CommandCodec.ReadList(ref reader);
        Assert.Equal(2, back.Count);
        Assert.Equal(units, back[1].UnitIds);
    }

    [Fact]
    public void Direct_connections_carry_messages_of_many_megabytes()
    {
        using TcpTransport host = TcpTransport.Host(0);
        using TcpTransport joiner = TcpTransport.Join("127.0.0.1", host.Port);
        var big = new byte[6 * 1024 * 1024];
        new Random(3).NextBytes(big);
        byte[]? got = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool sent = false;
        while (got is null && clock.ElapsedMilliseconds < 10000)
        {
            while (host.TryReceive(out NetEvent hostEvent))
            {
                if (hostEvent.Kind == NetEventKind.Connected && !sent)
                {
                    host.Send(hostEvent.Peer, big);
                    sent = true;
                }
            }

            while (joiner.TryReceive(out NetEvent joinEvent))
            {
                if (joinEvent.Kind == NetEventKind.Data)
                {
                    got = joinEvent.Data;
                }
            }

            Thread.Sleep(2);
        }

        Assert.Equal(big, got);
    }
}

public class LanDiscoveryTests
{
    /// <summary>A scanner asking this computer finds a host's beacon, with the game's description, and loses it when the match starts.</summary>
    [Fact]
    public void A_scanner_finds_a_game_on_this_computer_and_forgets_it_when_it_stops_answering()
    {
        // A free UDP port for this test, so a real game on the machine does not answer.
        int port;
        using (var probe = new System.Net.Sockets.UdpClient(0))
        {
            port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }

        bool inLobby = true;
        using var beacon = new LanBeacon("build-a", () => inLobby ? new LanGameInfo(27999, "Friday game", "Hôst", 2, 3, false) : null, port);
        Assert.True(beacon.Listening);
        using var scanner = new LanScanner("build-a", port, new[] { System.Net.IPAddress.Loopback });
        using var stranger = new LanScanner("build-b", port, new[] { System.Net.IPAddress.Loopback });

        double now = 0;
        for (int step = 0; step < 50 && (scanner.Games.Count == 0 || stranger.Games.Count == 0); step++)
        {
            scanner.Poll(now);
            stranger.Poll(now);
            Thread.Sleep(20);
            beacon.Poll();
            Thread.Sleep(20);
            now += 0.1;
        }

        LanGame game = Assert.Single(scanner.Games);
        Assert.Equal(("Friday game", "Hôst", 2, 3, false, 27999, true), (game.Name, game.HostName, game.People, game.Open, game.SavedGame, game.Port, game.Joinable));
        Assert.Equal($"127.0.0.1:27999", game.Endpoint);
        Assert.False(Assert.Single(stranger.Games).Joinable);

        // Once the match runs the beacon stays quiet, and the game drops off the list.
        inLobby = false;
        for (int step = 0; step < 100 && scanner.Games.Count > 0; step++)
        {
            beacon.Poll();
            scanner.Poll(now);
            now += 0.25;
        }

        Assert.Empty(scanner.Games);
    }
}
