using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class GlobeTests
{
    private static SimWorld GlobeWorld(int side = 40)
    {
        var walkable = new bool[side * side];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(side, side, walkable, wraps: true));
    }

    [Theory]
    [InlineData(SkirmishMapType.Plains)]
    [InlineData(SkirmishMapType.Highlands)]
    [InlineData(SkirmishMapType.Continental)]
    [InlineData(SkirmishMapType.Islands)]
    [InlineData(SkirmishMapType.TrueRandom)]
    [InlineData(SkirmishMapType.LargeIslands)]
    [InlineData(SkirmishMapType.TeamIslands)]
    [InlineData(SkirmishMapType.Mediterranean)]
    [InlineData(SkirmishMapType.Coastal)]
    [InlineData(SkirmishMapType.Rivers)]
    [InlineData(SkirmishMapType.CaspianSea)]
    [InlineData(SkirmishMapType.Channels)]
    [InlineData(SkirmishMapType.Oceania)]
    [InlineData(SkirmishMapType.Peloponnese)]
    public void Globe_maps_join_at_the_edges_without_a_step(SkirmishMapType type)
    {
        for (int seed = 1; seed <= 6; seed++)
        {
            SkirmishMap map = SkirmishMap.Generate(seed, SkirmishMap.GlobeSide(120), 4, type, globe: true, teams: new[] { 1, 2, 1, 2 });
            Assert.True(map.Wraps);
            Assert.Equal(0, map.Tiles % 8);
            int last = map.Tiles;
            for (int i = 0; i <= last; i++)
            {
                Assert.Equal(map.GetHeight(0, i), map.GetHeight(last, i));
                Assert.Equal(map.GetHeight(i, 0), map.GetHeight(i, last));
                Assert.Equal(map.IsSand(0, i), map.IsSand(last, i));
                Assert.Equal(map.IsCliff(i, 0), map.IsCliff(i, last));
                Assert.Equal(map.GetGround(0, i), map.GetGround(last, i));
                Assert.Equal(map.GetGround(i, 0), map.GetGround(i, last));
            }

            // The ground just over the join differs no more than ground anywhere else does.
            int steepestInside = 0;
            int steepestAcross = 0;
            for (int row = 0; row < last; row++)
            {
                for (int column = 1; column < last; column++)
                {
                    steepestInside = Math.Max(steepestInside, Math.Abs(map.GetHeight(column, row) - map.GetHeight(column - 1, row)));
                }

                steepestAcross = Math.Max(steepestAcross, Math.Abs(map.GetHeight(1, row) - map.GetHeight(last - 1, row)) / 2);
            }

            Assert.True(steepestAcross <= steepestInside, $"{type} seed {seed}: {steepestAcross} across the join, {steepestInside} inside");
            Assert.All(map.Objects, item =>
            {
                Assert.InRange(item.X.ToFloat(), 0f, map.Tiles);
                Assert.InRange(item.Y.ToFloat(), 0f, map.Tiles);
            });
        }
    }

    [Fact]
    public void Normal_maps_are_unchanged_by_the_globe_option()
    {
        SkirmishMap a = SkirmishMap.Generate(7, 96, 3, SkirmishMapType.Highlands);
        Assert.False(a.Wraps);
        Assert.Equal(96, a.Tiles);
        SkirmishMap globe = SkirmishMap.Generate(7, SkirmishMap.GlobeSide(96), 3, SkirmishMapType.Highlands, globe: true);
        Assert.Equal(144, globe.Tiles);
    }

    [Fact]
    public void Paths_go_the_short_way_round_the_globe()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var grid = new NavGrid(40, 40, walkable, wraps: true);
        List<(int X, int Y)>? path = grid.FindPath(1, 20, 38, 20);
        Assert.NotNull(path);
        Assert.Equal(3, path!.Count);
        Assert.Equal((0, 20), path[0]);
        Assert.Equal((39, 20), path[1]);
        Assert.Equal((38, 20), path[2]);
    }

    [Fact]
    public void A_wall_of_water_down_the_middle_is_walked_round_over_the_join()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        for (int y = 0; y < 40; y++)
        {
            walkable[(y * 40) + 20] = false;
        }

        Assert.Null(new NavGrid(40, 40, walkable).FindPath(10, 5, 30, 5));
        Assert.NotNull(new NavGrid(40, 40, walkable, wraps: true).FindPath(10, 5, 30, 5));
    }

    [Fact]
    public void A_unit_walks_off_one_edge_and_comes_in_at_the_other()
    {
        SimWorld world = GlobeWorld();
        int walker = world.SpawnUnit(1, 1, NavGrid.CellCenter(1, 1), Fix64.FromInt(4));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { walker }, NavGrid.CellCenter(37, 38), -1));
        bool crossed = false;
        for (int tick = 0; tick < 3 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            FixVector2 at = world.GetPosition(walker);
            Assert.InRange(at.X.ToFloat(), 0f, 40f);
            Assert.InRange(at.Y.ToFloat(), 0f, 40f);
            crossed |= at.X.ToFloat() > 30f;
        }

        Assert.True(crossed);
        Assert.Equal(NavGrid.CellCenter(37, 38), world.GetPosition(walker));
    }

    [Fact]
    public void Fighters_reach_each_other_across_the_join()
    {
        SimWorld world = GlobeWorld();
        var stats = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        int a = world.SpawnUnit(1, 1, NavGrid.CellCenter(0, 10), Fix64.FromInt(2), stats);
        int b = world.SpawnUnit(2, 1, NavGrid.CellCenter(39, 10), Fix64.Zero, stats);
        Assert.Equal(Fix64.One, world.Distance(world.GetPosition(a).X, world.GetPosition(a).Y, world.GetPosition(b).X, world.GetPosition(b).Y));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { a }, FixVector2.Zero, b));
        for (int tick = 0; tick < 2 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.GetHitPoints(b) < 100);
        Assert.InRange(world.GetPosition(a).X.ToFloat(), 0f, 2f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_map_type_starts_every_player_on_dry_level_land(bool globe)
    {
        foreach (SkirmishMapType type in Enum.GetValues<SkirmishMapType>())
        {
            foreach (int players in new[] { 2, 4, 7, 12 })
            {
                int tiles = globe ? SkirmishMap.GlobeSide(120) : 120;
                SkirmishMap map = SkirmishMap.Generate(11 + players, tiles, players, type, globe, new[] { 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6 });
                Assert.Equal(players, map.Starts.Count);
                foreach ((int x, int y) in map.Starts)
                {
                    for (int dy = -3; dy <= 3; dy++)
                    {
                        for (int dx = -3; dx <= 3; dx++)
                        {
                            int column = ((x + dx) % map.Tiles + map.Tiles) % map.Tiles;
                            int row = ((y + dy) % map.Tiles + map.Tiles) % map.Tiles;
                            Assert.True(map.GetHeight(column, row) > 40, $"{type} with {players} players: water at a start");
                            Assert.False(map.IsCliff(column, row), $"{type} with {players} players: cliff at a start");
                        }
                    }
                }

                Assert.NotEmpty(map.Decor);
            }
        }
    }

    [Fact]
    public void Team_islands_seat_team_mates_side_by_side()
    {
        SkirmishMap map = SkirmishMap.Generate(3, 120, 4, SkirmishMapType.TeamIslands, teams: new[] { 1, 2, 1, 2 });
        int Apart(int a, int b) => ((map.Starts[a].X - map.Starts[b].X) * (map.Starts[a].X - map.Starts[b].X)) + ((map.Starts[a].Y - map.Starts[b].Y) * (map.Starts[a].Y - map.Starts[b].Y));
        Assert.True(Apart(0, 2) < Apart(0, 1));
        Assert.True(Apart(1, 3) < Apart(1, 0));
    }
}
