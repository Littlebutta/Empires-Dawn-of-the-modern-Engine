using OpenEDMW.Sim;

namespace OpenEDMW.Sim.Tests;

public class SimTests
{
    [Fact]
    public void Fix64_arithmetic_is_exact()
    {
        Fix64 three = Fix64.FromInt(3);
        Fix64 half = Fix64.FromRatio(1, 2);

        Assert.Equal(Fix64.FromRatio(7, 2), three + half);
        Assert.Equal(Fix64.FromRatio(3, 2), three * half);
        Assert.Equal(Fix64.FromInt(6), three / half);
        Assert.Equal(Fix64.FromInt(-2), -Fix64.FromInt(2));
        Assert.Equal(3, Fix64.FromRatio(7, 2).FloorToInt());
        Assert.Equal(-4, Fix64.FromRatio(-7, 2).FloorToInt());
        Assert.Equal(Fix64.FromInt(5), Fix64.Sqrt(Fix64.FromInt(25)));
        Assert.Equal(Fix64.FromRatio(3, 2), Fix64.Sqrt(Fix64.FromRatio(9, 4)));
        Assert.Equal(Fix64.Zero, Fix64.Sqrt(Fix64.FromInt(-1)));
        Assert.Equal(Fix64.FromRatio(717, 1024), Fix64.FromFloatData(0.7f));
        Assert.Equal(Fix64.FromInt(5), FixVector2.FromInts(3, 4).Length);
        Assert.Throws<DivideByZeroException>(() => three / Fix64.Zero);
    }

    [Fact]
    public void Fix64_square_root_matches_the_bit_by_bit_root_everywhere()
    {
        // The root is found from a double and then put right; it must give exactly what the
        // old bit-by-bit loop gave for every input, or saved games and network matches drift.
        var random = new Random(1234);
        var raws = new List<long> { 1, 2, 3, 4, 5, long.MaxValue, long.MaxValue - 1, 1L << 32, (1L << 32) - 1, (1L << 32) + 1 };
        for (int shift = 0; shift < 63; shift++)
        {
            raws.Add(1L << shift);
            raws.Add((1L << shift) + 1);
            raws.Add(Math.Max(1L, (1L << shift) - 1));
        }

        for (long whole = 1; whole < 3000; whole += 7)
        {
            // Exact squares of whole and fixed-point numbers, and their neighbours.
            long raw = Fix64.FromInt((int)whole).Raw;
            long square = (Fix64.FromRaw(raw) * Fix64.FromRaw(raw)).Raw;
            raws.Add(square);
            raws.Add(square - 1);
            raws.Add(square + 1);
            long small = whole * whole;
            raws.Add(small);
            raws.Add(small - 1);
            raws.Add(small + 1);
        }

        for (int i = 0; i < 200_000; i++)
        {
            long raw = random.NextInt64(1, long.MaxValue);
            raws.Add(raw >> random.Next(0, 62));
        }

        foreach (long raw in raws)
        {
            Fix64 value = Fix64.FromRaw(raw);
            Assert.Equal(SqrtBitByBit(value), Fix64.Sqrt(value));
        }
    }

    /// <summary>The square root as the simulation first worked it out, one bit at a time.</summary>
    private static Fix64 SqrtBitByBit(Fix64 value)
    {
        if (value.Raw <= 0)
        {
            return Fix64.Zero;
        }

        UInt128 number = (UInt128)(ulong)value.Raw << 32;
        UInt128 result = 0;
        UInt128 bit = (UInt128)1 << 94;
        while (bit > number)
        {
            bit >>= 2;
        }

        while (bit != 0)
        {
            if (number >= result + bit)
            {
                number -= result + bit;
                result = (result >> 1) + bit;
            }
            else
            {
                result >>= 1;
            }

            bit >>= 2;
        }

        return Fix64.FromRaw((long)(ulong)result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NavGrid_regions_are_the_pieces_the_plain_flood_fill_finds(bool wraps)
    {
        // The same cells must share a region number as the plain flood fill puts together, also
        // after buildings close cells and moving ones open them again. (The numbers themselves
        // may differ: they are only ever compared with each other.)
        var random = new Random(wraps ? 7 : 3);
        foreach ((int width, int height) in new[] { (1, 1), (1, 9), (9, 1), (2, 2), (17, 13), (64, 48) })
        {
            var cells = new bool[width * height];
            for (int i = 0; i < cells.Length; i++)
            {
                cells[i] = random.Next(100) < 58;
            }

            var grid = new NavGrid(width, height, cells, wraps: wraps);
            for (int round = 0; round < 12; round++)
            {
                AssertRegions(grid);
                var change = new List<(int X, int Y)>();
                for (int n = random.Next(1, 8); n > 0; n--)
                {
                    change.Add((random.Next(-1, width + 1), random.Next(-1, height + 1)));
                }

                if (round % 3 == 2)
                {
                    grid.OpenCells(change);
                }
                else
                {
                    grid.BlockCells(change);
                }
            }
        }

        static void AssertRegions(NavGrid grid)
        {
            var expected = new int[grid.Width * grid.Height];
            Array.Fill(expected, -1);
            int next = 0;
            for (int seed = 0; seed < expected.Length; seed++)
            {
                if (!grid.IsWalkable(seed % grid.Width, seed / grid.Width) || expected[seed] >= 0)
                {
                    continue;
                }

                expected[seed] = next;
                var stack = new Stack<int>();
                stack.Push(seed);
                while (stack.Count > 0)
                {
                    int cell = stack.Pop();
                    int x = cell % grid.Width;
                    int y = cell / grid.Width;
                    foreach ((int dx, int dy) in new[] { (1, 0), (0, 1), (-1, 0), (0, -1) })
                    {
                        int nx = grid.WrapX(x + dx);
                        int ny = grid.WrapY(y + dy);
                        if (grid.IsWalkable(nx, ny) && expected[(ny * grid.Width) + nx] < 0)
                        {
                            expected[(ny * grid.Width) + nx] = next;
                            stack.Push((ny * grid.Width) + nx);
                        }
                    }
                }

                next++;
            }

            var forward = new Dictionary<int, int>();
            var backward = new Dictionary<int, int>();
            for (int cell = 0; cell < expected.Length; cell++)
            {
                int region = grid.GetRegion(cell % grid.Width, cell / grid.Width);
                Assert.Equal(expected[cell] < 0, region < 0);
                if (region >= 0)
                {
                    Assert.Equal(expected[cell], forward.TryAdd(region, expected[cell]) ? expected[cell] : forward[region]);
                    Assert.Equal(region, backward.TryAdd(expected[cell], region) ? region : backward[expected[cell]]);
                }
            }
        }
    }

    [Fact]
    public void NavGrid_paths_go_around_walls_without_cutting_corners()
    {
        NavGrid grid = Grid(
            ".....",
            ".###.",
            ".....");

        List<(int X, int Y)>? path = grid.FindPath(0, 2, 4, 2);
        Assert.NotNull(path);
        Assert.Equal((4, 2), path![^1]);
        Assert.All(path, cell => Assert.True(grid.IsWalkable(cell.X, cell.Y)));

        // Straight along the bottom row is the shortest way.
        Assert.Equal(4, path.Count);

        NavGrid corner = Grid(
            ".#",
            "..");
        Assert.Equal(new List<(int, int)> { (0, 1), (1, 1) }, corner.FindPath(0, 0, 1, 1));

        NavGrid split = Grid(
            ".#.",
            ".#.");
        Assert.Null(split.FindPath(0, 0, 2, 0));
        Assert.Empty(split.FindPath(0, 0, 0, 0)!);
        Assert.True(split.TryFindNearestWalkable(1, 0, 2, out int x, out int y));
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void Units_walk_to_the_target_at_their_speed_and_stop()
    {
        var world = new SimWorld(Grid("..........", "..........", ".........."));
        int unit = world.SpawnUnit(1, 100, NavGrid.CellCenter(0, 1), Fix64.FromInt(2));
        var target = new FixVector2(Fix64.FromRatio(17, 2), Fix64.FromRatio(3, 2));

        Assert.True(world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { unit }, target)));
        world.Step();
        Assert.True(world.IsMoving(unit));

        // 2 tiles per second is a tenth of a tile per tick; a unit setting off covers a tenth of that
        // (it reaches full speed in ten even steps).
        Assert.InRange(world.GetPosition(unit).X.Raw, Fix64.FromRatio(51, 100).Raw - 8, Fix64.FromRatio(51, 100).Raw + 8);

        for (int i = 0; i < 100; i++)
        {
            world.Step();
        }

        Assert.False(world.IsMoving(unit));
        Assert.Equal(target, world.GetPosition(unit));
        Assert.False(world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { unit }, target)));
    }

    [Fact]
    public void Commands_only_move_the_players_own_units_and_groups_spread_out()
    {
        var world = new SimWorld(Grid("......", "......", "......", "......"));
        int mine = world.SpawnUnit(1, 100, NavGrid.CellCenter(0, 0), Fix64.FromInt(4));
        int alsoMine = world.SpawnUnit(1, 100, NavGrid.CellCenter(0, 1), Fix64.FromInt(4));
        int theirs = world.SpawnUnit(2, 100, NavGrid.CellCenter(0, 2), Fix64.FromInt(4));
        int building = world.SpawnUnit(1, 200, NavGrid.CellCenter(0, 3), Fix64.Zero);

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { mine, alsoMine, theirs, building }, NavGrid.CellCenter(4, 2)));
        for (int i = 0; i < 60; i++)
        {
            world.Step();
        }

        Assert.Equal(NavGrid.CellCenter(4, 2), world.GetPosition(mine));
        Assert.NotEqual(world.GetPosition(mine), world.GetPosition(alsoMine));
        Assert.Equal(NavGrid.CellCenter(0, 2), world.GetPosition(theirs));
        Assert.Equal(NavGrid.CellCenter(0, 3), world.GetPosition(building));
    }

    [Fact]
    public void Two_worlds_given_the_same_commands_stay_identical()
    {
        ulong Run(bool reverseQueueOrder)
        {
            var world = new SimWorld(Grid("........", "...##...", "...##...", "........"));
            int a = world.SpawnUnit(1, 100, NavGrid.CellCenter(0, 0), Fix64.FromFloatData(0.7f));
            int b = world.SpawnUnit(2, 101, NavGrid.CellCenter(7, 3), Fix64.FromFloatData(1.3f));
            var first = new PlayerCommand(5, 1, CommandType.Move, new[] { a }, NavGrid.CellCenter(7, 2));
            var second = new PlayerCommand(5, 2, CommandType.Move, new[] { b }, NavGrid.CellCenter(0, 1));
            if (reverseQueueOrder)
            {
                world.Enqueue(second);
                world.Enqueue(first);
            }
            else
            {
                world.Enqueue(first);
                world.Enqueue(second);
            }

            world.Enqueue(new PlayerCommand(40, 2, CommandType.Stop, new[] { b }, FixVector2.Zero));
            for (int i = 0; i < 200; i++)
            {
                world.Step();
            }

            return world.ComputeChecksum();
        }

        ulong reference = Run(false);
        Assert.Equal(reference, Run(false));
        Assert.Equal(reference, Run(true));

        var other = new SimWorld(Grid("........"));
        Assert.NotEqual(reference, other.ComputeChecksum());
    }

    [Fact]
    public void SlopesSlowUnitsDown()
    {
        Assert.Equal(1000, NavGrid.SpeedForSlope(Fix64.One, Fix64.One, Fix64.One, Fix64.One));
        Assert.Equal(500, NavGrid.SpeedForSlope(Fix64.Zero, Fix64.One, Fix64.Zero, Fix64.One));
        Assert.Equal(NavGrid.SlowestSpeed, NavGrid.SpeedForSlope(Fix64.Zero, Fix64.FromInt(9), Fix64.Zero, Fix64.FromInt(9)));

        var walkable = new bool[20];
        Array.Fill(walkable, true);
        var steep = new int[20];
        Array.Fill(steep, 500);
        var flat = new SimWorld(new NavGrid(20, 1, walkable));
        var hill = new SimWorld(new NavGrid(20, 1, walkable, steep));
        foreach (SimWorld world in new[] { flat, hill })
        {
            int unit = world.SpawnUnit(0, 1, NavGrid.CellCenter(0, 0), Fix64.FromInt(2));
            world.Enqueue(new PlayerCommand(0, 0, CommandType.Move, new[] { unit }, NavGrid.CellCenter(19, 0)));
            for (int tick = 0; tick < 40; tick++)
            {
                world.Step();
            }
        }

        Fix64 start = NavGrid.CellCenter(0, 0).X;
        Fix64 tolerance = Fix64.FromRatio(1, 1000);
        // Forty ticks at full pace would be 4 tiles; picking up pace over the first ten costs 0.45 of them.
        Assert.True(Fix64.Abs(flat.GetPosition(0).X - start - Fix64.FromRatio(355, 100)) < tolerance);
        Assert.True(Fix64.Abs(hill.GetPosition(0).X - start - Fix64.FromRatio(1775, 1000)) < tolerance);
    }

    [Fact]
    public void PathsGoAroundSteepGround()
    {
        var walkable = new bool[9];
        Array.Fill(walkable, true);
        var speed = new int[9];
        Array.Fill(speed, 1000);
        speed[4] = 250;
        var grid = new NavGrid(3, 3, walkable, speed);
        List<(int X, int Y)>? path = grid.FindPath(0, 1, 2, 1);
        Assert.NotNull(path);
        Assert.DoesNotContain((1, 1), path!);
    }

    [Fact]
    public void Units_fight_enemies_they_see_until_one_side_is_dead()
    {
        var walkable = new bool[400];
        Array.Fill(walkable, true);
        var strong = new UnitStats(100, 10, Fix64.Zero, Fix64.FromInt(8), 10);
        var weak = new UnitStats(30, 5, Fix64.Zero, Fix64.FromInt(8), 10);

        ulong Run(out SimWorld world)
        {
            world = new SimWorld(new NavGrid(20, 20, walkable));
            world.SpawnUnit(1, 1, NavGrid.CellCenter(2, 2), Fix64.FromInt(2), strong);
            world.SpawnUnit(2, 1, NavGrid.CellCenter(7, 2), Fix64.FromInt(2), weak);
            world.SpawnUnit(SimWorld.NeutralPlayer, 2, NavGrid.CellCenter(3, 3), Fix64.FromInt(2), weak);
            for (int tick = 0; tick < 200; tick++)
            {
                world.Step();
            }

            return world.ComputeChecksum();
        }

        ulong first = Run(out SimWorld a);
        ulong second = Run(out _);
        Assert.Equal(first, second);
        Assert.True(a.IsAlive(0));
        Assert.False(a.IsAlive(1));
        Assert.Equal(0, a.GetHitPoints(1));
        Assert.InRange(a.GetHitPoints(0), 80, 95);
        Assert.True(a.IsAlive(2));
        Assert.Equal(30, a.GetHitPoints(2));
        Assert.Equal(-1, a.GetTarget(0));
    }

    [Fact]
    public void Attack_orders_chase_a_target_out_of_sight()
    {
        var walkable = new bool[30];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(30, 1, walkable));
        var fighter = new UnitStats(50, 25, Fix64.Zero, Fix64.FromInt(3), 5);
        var dummy = new UnitStats(50, 0, Fix64.Zero, Fix64.Zero, 5);
        int attacker = world.SpawnUnit(1, 1, NavGrid.CellCenter(0, 0), Fix64.FromInt(4), fighter);
        int victim = world.SpawnUnit(2, 1, NavGrid.CellCenter(25, 0), Fix64.Zero, dummy);
        for (int tick = 0; tick < 20; tick++)
        {
            world.Step();
        }

        Assert.Equal(50, world.GetHitPoints(victim));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { attacker }, FixVector2.Zero, victim));
        for (int tick = 0; tick < 200; tick++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(victim));
        Assert.True(world.GetPosition(attacker).X > Fix64.FromInt(20));
    }

    [Fact]
    public void Gatherers_carry_loads_home_and_move_on_when_a_node_runs_out()
    {
        var walkable = new bool[20 * 5];
        Array.Fill(walkable, true);
        walkable[(2 * 20) + 15] = false;
        walkable[(2 * 20) + 17] = false;
        var world = new SimWorld(new NavGrid(20, 5, walkable));
        int worker = world.SpawnUnit(1, 1, NavGrid.CellCenter(5, 2), Fix64.FromInt(4));
        int soldier = world.SpawnUnit(1, 2, NavGrid.CellCenter(5, 3), Fix64.FromInt(4));
        world.MakeGatherer(worker, 10, 2);
        Fix64 reach = Fix64.FromRatio(8, 5);
        int tree = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(15, 2), reach, 15);
        int secondTree = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(17, 2), reach, 7);
        int mine = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(16, 4), reach, 100);
        world.AddDropSite(1, NavGrid.CellCenter(2, 2), Fix64.FromInt(2));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Gather, new[] { worker, soldier }, FixVector2.Zero, tree));
        for (int tick = 0; tick < 2000; tick++)
        {
            world.Step();
        }

        Assert.Equal(22, world.GetStockpile(1, ResourceKind.Wood));
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(0, world.GetNodeAmount(tree));
        Assert.Equal(0, world.GetNodeAmount(secondTree));
        Assert.Equal(100, world.GetNodeAmount(mine));
        Assert.False(world.IsGathering(worker));
        Assert.False(world.IsGathering(soldier));

        // The soldier never went anywhere; the worker walking past may have nudged it aside.
        FixVector2 stood = world.GetPosition(soldier) - NavGrid.CellCenter(5, 3);
        Assert.True(stood.Length < Fix64.FromRatio(1, 2));
    }

    [Fact]
    public void Units_walk_as_close_as_they_can_to_a_target_they_cannot_reach()
    {
        NavGrid grid = Grid(
            "....#....",
            "....#....",
            "....#....");
        Assert.NotEqual(grid.GetRegion(0, 0), grid.GetRegion(8, 0));
        Assert.Equal(-1, grid.GetRegion(4, 1));

        var world = new SimWorld(grid);
        int a = world.SpawnUnit(1, 1, NavGrid.CellCenter(0, 1), Fix64.FromInt(4));
        int b = world.SpawnUnit(1, 1, NavGrid.CellCenter(0, 2), Fix64.FromInt(4));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { a, b }, NavGrid.CellCenter(7, 1)));
        for (int tick = 0; tick < 100; tick++)
        {
            world.Step();
        }

        Assert.Equal(3, world.GetPosition(a).X.FloorToInt());
        Assert.InRange(world.GetPosition(b).X.FloorToInt(), 2, 3);
        Assert.NotEqual(world.GetPosition(a), world.GetPosition(b));
    }

    [Fact]
    public void Action_maps_start_everyone_with_twenty_citizens_and_a_scout()
    {
        SkirmishMap builder = SkirmishMap.Generate(42, 96, 3);
        SkirmishMap action = SkirmishMap.Generate(42, 96, 3, actionStart: true);
        for (int player = 1; player <= 3; player++)
        {
            Assert.Equal(SkirmishMap.CitizensPerPlayer, builder.Objects.Count(o => o.Kind == MapObjectKind.Citizen && o.Player == player));
            Assert.Equal(0, builder.Objects.Count(o => o.Kind == MapObjectKind.Scout && o.Player == player));
            Assert.Equal(SkirmishMap.ActionCitizensPerPlayer, action.Objects.Count(o => o.Kind == MapObjectKind.Citizen && o.Player == player));
            Assert.Equal(1, action.Objects.Count(o => o.Kind == MapObjectKind.Scout && o.Player == player));
        }
    }

    [Theory]
    [InlineData(80, 2)]
    [InlineData(128, 4)]
    [InlineData(160, 6)]
    [InlineData(240, 8)]
    public void Every_player_gets_gold_mines_in_rings_round_its_own_town(int tiles, int players)
    {
        // As the game's Plains scripts lay them: a ring of gold 12 to 15 tiles out, and more
        // further out, each nearer its own town than any other.
        for (int seed = 1; seed <= 6; seed++)
        {
            SkirmishMap map = SkirmishMap.Generate(seed, tiles, players);
            int[] own = new int[players];
            foreach (MapObject mine in map.Objects.Where(o => o.Kind == MapObjectKind.GoldMine))
            {
                int x = mine.X.FloorToInt();
                int y = mine.Y.FloorToInt();
                int nearest = 0;
                long best = long.MaxValue;
                for (int player = 0; player < players; player++)
                {
                    long dx = x - map.Starts[player].X;
                    long dy = y - map.Starts[player].Y;
                    if ((dx * dx) + (dy * dy) < best)
                    {
                        best = (dx * dx) + (dy * dy);
                        nearest = player;
                    }
                }

                if (best <= 16 * 16)
                {
                    own[nearest]++;
                }
            }

            // The town's own mine at 7 to 9 tiles and the first ring at 12 to 15/16.
            Assert.All(own, count => Assert.True(count >= 2, $"seed {seed}: {string.Join(",", own)} near mines"));
        }
    }

    [Fact]
    public void Skirmish_maps_are_repeatable_and_give_every_player_a_fair_start()
    {
        SkirmishMap map = SkirmishMap.Generate(42, 96, 3);
        SkirmishMap again = SkirmishMap.Generate(42, 96, 3);
        SkirmishMap other = SkirmishMap.Generate(43, 96, 3);

        Assert.Equal(97, map.PointsPerSide);
        Assert.Equal(3, map.Starts.Count);
        Assert.Equal(map.Objects, again.Objects);
        Assert.NotEqual(map.Objects, other.Objects);
        for (int row = 0; row < map.PointsPerSide; row++)
        {
            for (int column = 0; column < map.PointsPerSide; column++)
            {
                Assert.Equal(map.GetHeight(column, row), again.GetHeight(column, row));
                Assert.InRange(map.GetHeight(column, row), 1, 4 * SkirmishMap.HeightScale);
            }
        }

        for (int player = 1; player <= 3; player++)
        {
            Assert.Equal(1, map.Objects.Count(o => o.Kind == MapObjectKind.TownCenter && o.Player == player));
            Assert.Equal(SkirmishMap.CitizensPerPlayer, map.Objects.Count(o => o.Kind == MapObjectKind.Citizen && o.Player == player));

            // The ground under a town centre is level.
            (int x, int y) = map.Starts[player - 1];
            Assert.Equal(map.GetHeight(x, y), map.GetHeight(x + 5, y - 5));
        }

        Assert.True(map.Objects.Count(o => o.Kind == MapObjectKind.Tree) > 150);
        Assert.True(map.Objects.Count(o => o.Kind == MapObjectKind.GoldMine) >= 3);
        Assert.True(map.Objects.Count(o => o.Kind == MapObjectKind.StoneMine) >= 3);
        Assert.Equal(3, map.Objects.Count(o => o.Kind == MapObjectKind.ForageBush));
        SkirmishMap clamped = SkirmishMap.Generate(1, 10, 99);
        Assert.Equal(SkirmishMap.MaxPlayers, clamped.Starts.Count);
        Assert.Equal(SkirmishMap.SmallestSide(SkirmishMap.MaxPlayers), clamped.Tiles);
        Assert.Equal(SkirmishMap.MinTiles, SkirmishMap.Generate(1, 10, 4).Tiles);
    }

    [Theory]
    [InlineData(SkirmishMapType.Highlands, true, false)]
    [InlineData(SkirmishMapType.Continental, true, true)]
    [InlineData(SkirmishMapType.Islands, false, true)]
    public void Map_types_make_mountains_and_sea_and_keep_starts_on_dry_level_ground(SkirmishMapType type, bool mountains, bool sea)
    {
        SkirmishMap map = SkirmishMap.Generate(7, 128, 4, type);
        SkirmishMap again = SkirmishMap.Generate(7, 128, 4, type);
        int cliffs = 0;
        int water = 0;
        int highest = 0;
        for (int row = 0; row < map.PointsPerSide; row++)
        {
            for (int column = 0; column < map.PointsPerSide; column++)
            {
                Assert.Equal(map.GetHeight(column, row), again.GetHeight(column, row));
                cliffs += map.IsCliff(column, row) ? 1 : 0;
                water += map.IsUnderWater(column, row) ? 1 : 0;
                highest = Math.Max(highest, map.GetHeight(column, row));
            }
        }

        int points = map.PointsPerSide * map.PointsPerSide;
        Assert.Equal(mountains, cliffs > points / 200);
        Assert.Equal(mountains, highest > 5 * SkirmishMap.HeightScale);
        Assert.Equal(sea, water > points / 8);
        if (type == SkirmishMapType.Islands)
        {
            Assert.True(water > points / 3);
        }

        foreach ((int x, int y) in map.Starts)
        {
            Assert.True(map.GetHeight(x, y) > 100);
            Assert.Equal(map.GetHeight(x, y), map.GetHeight(x + 5, y - 5));
            Assert.False(map.IsCliff(x, y));
        }

        // Nothing but fish is placed in the sea, fish only there, and nothing on a cliff.
        foreach (MapObject item in map.Objects)
        {
            int column = item.X.FloorToInt();
            int row = item.Y.FloorToInt();
            if (item.Kind == MapObjectKind.Fish)
            {
                Assert.True(map.GetHeight(column, row) < 0, $"Fish at {column},{row} is on land");
                continue;
            }

            Assert.True(map.GetHeight(column, row) > 0, $"{item.Kind} at {column},{row} is under water");
            Assert.False(map.IsCliff(column, row));
        }

        Assert.Equal(4, map.Objects.Count(o => o.Kind == MapObjectKind.TownCenter));
        Assert.True(map.Objects.Count(o => o.Kind == MapObjectKind.Tree) > 150);
    }

    [Fact]
    public void True_random_maps_mix_features_and_keep_starts_dry_and_level()
    {
        int withWater = 0;
        int withCliffs = 0;
        var looks = new HashSet<(bool Water, bool Cliffs, int Trees)>();
        for (int seed = 1; seed <= 16; seed++)
        {
            SkirmishMap map = SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.TrueRandom);
            SkirmishMap again = SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.TrueRandom);
            Assert.Equal(map.Objects, again.Objects);
            int water = 0;
            int cliffs = 0;
            for (int row = 0; row < map.PointsPerSide; row++)
            {
                for (int column = 0; column < map.PointsPerSide; column++)
                {
                    Assert.Equal(map.GetHeight(column, row), again.GetHeight(column, row));
                    water += map.IsUnderWater(column, row) ? 1 : 0;
                    cliffs += map.IsCliff(column, row) ? 1 : 0;
                }
            }

            int points = map.PointsPerSide * map.PointsPerSide;
            withWater += water > points / 50 ? 1 : 0;
            withCliffs += cliffs > points / 200 ? 1 : 0;
            looks.Add((water > points / 50, cliffs > points / 200, map.Objects.Count(o => o.Kind == MapObjectKind.Tree) / 200));
            foreach ((int x, int y) in map.Starts)
            {
                Assert.True(map.GetHeight(x, y) > 100);
                Assert.Equal(map.GetHeight(x, y), map.GetHeight(x + 5, y - 5));
                Assert.False(map.IsCliff(x, y));
            }

            foreach (MapObject item in map.Objects)
            {
                int height = map.GetHeight(item.X.FloorToInt(), item.Y.FloorToInt());
                Assert.True(item.Kind == MapObjectKind.Fish ? height < 0 : height > 0, $"seed {seed}: {item.Kind} on the wrong side of the shore");
            }

            Assert.Equal(4, map.Objects.Count(o => o.Kind == MapObjectKind.TownCenter));
        }

        Assert.True(withWater >= 4 && withCliffs is >= 4 and <= 15, $"water {withWater}, cliffs {withCliffs}, looks {looks.Count}");
        Assert.True(looks.Count >= 4);
    }

    [Fact]
    public void Buildings_train_units_when_the_player_can_pay()
    {
        NavGrid grid = Grid(
            ".......",
            "...#...",
            ".......");
        var world = new SimWorld(grid);
        int hall = world.SpawnUnit(1, 100, NavGrid.CellCenter(3, 1), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.Zero, 1));
        var worker = new UnitType(7, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20), Fix64.FromInt(2), 10, 20, 100, 0, 0, 50, 0, 30);
        world.DefineUnitType(worker);
        world.AddToStockpile(1, ResourceKind.Food, 120);

        // Three orders, but there is food for two; an order from another player is ignored.
        for (int i = 0; i < 3; i++)
        {
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { hall }, FixVector2.Zero, 7));
        }

        world.Enqueue(new PlayerCommand(0, 2, CommandType.Train, new[] { hall }, FixVector2.Zero, 7));
        world.Step();
        Assert.Equal(2, world.GetTrainQueueLength(hall));
        Assert.Equal(20, world.GetStockpile(1, ResourceKind.Food));

        for (int tick = 0; tick < 29; tick++)
        {
            world.Step();
        }

        Assert.Equal(2, world.UnitCount);
        Assert.True(world.GetTrainProgressPermille(hall) < 100);
        for (int tick = 0; tick < 30; tick++)
        {
            world.Step();
        }

        Assert.Equal(3, world.UnitCount);
        Assert.Equal(0, world.GetTrainQueueLength(hall));
        Assert.Equal(1, world.GetOwner(1));
        Assert.Equal(7, world.GetTypeId(2));
        Assert.True(world.IsGatherer(1));
        Assert.Equal(40, world.GetHitPoints(1));
        Assert.NotEqual(world.GetPosition(1), world.GetPosition(2));
        Assert.True(grid.IsWalkable(world.GetPosition(1).X.FloorToInt(), world.GetPosition(1).Y.FloorToInt()));
    }

    [Fact]
    public void Melee_units_can_hit_a_building_from_its_edge()
    {
        var walkable = new bool[100];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(10, 10, walkable));
        int fort = world.SpawnUnit(2, 5, NavGrid.CellCenter(6, 5), Fix64.Zero, new UnitStats(30, 0, Fix64.Zero, Fix64.Zero, 1));
        world.SetRadius(fort, Fix64.FromInt(2));
        int soldier = world.SpawnUnit(1, 6, NavGrid.CellCenter(3, 5), Fix64.Zero, new UnitStats(30, 10, Fix64.Zero, Fix64.FromInt(6), 5));
        for (int tick = 0; tick < 40; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsAlive(soldier));
        Assert.False(world.IsAlive(fort));
    }

    private static NavGrid Grid(params string[] rows)
    {
        var cells = new bool[rows.Length * rows[0].Length];
        for (int y = 0; y < rows.Length; y++)
        {
            for (int x = 0; x < rows[y].Length; x++)
            {
                cells[(y * rows[0].Length) + x] = rows[y][x] == '.';
            }
        }

        return new NavGrid(rows[0].Length, rows.Length, cells);
    }
}

public class ManyPlayerMapTests
{
    [Fact]
    public void TwentyPlayersEachGetATownWithRoomAround()
    {
        SkirmishMap map = SkirmishMap.Generate(7, 120, 20, SkirmishMapType.Plains);

        Assert.Equal(20, map.Starts.Count);
        Assert.True(map.Tiles >= SkirmishMap.SmallestSide(20));
        for (int a = 0; a < map.Starts.Count; a++)
        {
            for (int b = a + 1; b < map.Starts.Count; b++)
            {
                int dx = map.Starts[a].X - map.Starts[b].X;
                int dy = map.Starts[a].Y - map.Starts[b].Y;
                Assert.True((dx * dx) + (dy * dy) >= 26 * 26, $"starts {a} and {b} are too close");
            }
        }

        SkirmishMap again = SkirmishMap.Generate(7, 120, 20, SkirmishMapType.Plains);
        Assert.Equal(map.Starts, again.Starts);
    }
}

public class RallyPointTests
{
    [Fact]
    public void TrainedUnitsWalkToTheRallyPoint()
    {
        var grid = new NavGrid(12, 5, Enumerable.Repeat(true, 60).ToArray());
        var world = new SimWorld(grid);
        int hall = world.SpawnUnit(1, 100, NavGrid.CellCenter(2, 2), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.Zero, 1));
        world.DefineUnitType(new UnitType(7, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20), Fix64.FromInt(2), 10, 20, 100, 0, 0, 50, 0, 30));
        world.AddToStockpile(1, ResourceKind.Food, 50);
        FixVector2 rally = NavGrid.CellCenter(10, 2);

        // Another player cannot set it; the owner can.
        world.Enqueue(new PlayerCommand(0, 2, CommandType.SetRally, new[] { hall }, NavGrid.CellCenter(0, 0)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetRally, new[] { hall }, rally));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { hall }, FixVector2.Zero, 7));
        for (int tick = 0; tick < 200; tick++)
        {
            world.Step();
        }

        Assert.True(world.HasRallyPoint(hall));
        Assert.Equal(rally, world.GetRallyPoint(hall));
        Assert.Equal(2, world.UnitCount);
        Assert.Equal(10, world.GetPosition(1).X.FloorToInt());
        Assert.Equal(2, world.GetPosition(1).Y.FloorToInt());
    }

    [Fact]
    public void TrainedGatherersWorkTheResourceTheRallyPointIsOn()
    {
        var grid = new NavGrid(12, 5, Enumerable.Repeat(true, 60).ToArray());
        var world = new SimWorld(grid);
        int hall = world.SpawnUnit(1, 100, NavGrid.CellCenter(2, 2), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.Zero, 1));
        world.AddDropSite(1, NavGrid.CellCenter(2, 2), Fix64.FromInt(2));
        world.DefineUnitType(new UnitType(7, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20), Fix64.FromInt(2), 10, 20, 100, 0, 0, 50, 0, 30));
        world.AddToStockpile(1, ResourceKind.Food, 50);

        // The node the rally point is on is already used up; another of its kind is close by.
        int empty = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(9, 2), Fix64.One, 0);
        int full = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(9, 4), Fix64.One, 100);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetRally, new[] { hall }, world.GetNodePosition(empty)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { hall }, FixVector2.Zero, 7));
        for (int tick = 0; tick < 900; tick++)
        {
            world.Step();
        }

        Assert.Equal(2, world.UnitCount);
        Assert.True(world.IsGathering(1));
        Assert.Equal(full, world.GetGatherNode(1));
        Assert.True(world.GetStockpile(1, ResourceKind.Wood) > 0);
    }
}
