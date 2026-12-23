using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>Group move orders that measure the way back from their goal once (NavGrid.RouteGuide).</summary>
public class RouteGuideTests
{
    /// <summary>A map with walls, rocks and slow ground, the same each time for a seed.</summary>
    private static NavGrid Rough(int width, int height, int seed, bool wraps = false)
    {
        var random = new Random(seed);
        var walkable = new bool[width * height];
        Array.Fill(walkable, true);
        var speed = new int[width * height];
        Array.Fill(speed, NavGrid.FullSpeed);
        for (int i = 0; i < width * height / 9; i++)
        {
            int x = random.Next(width);
            int y = random.Next(height);
            if (random.Next(3) == 0)
            {
                // A block of slow ground (a slope).
                for (int dy = 0; dy < 4; dy++)
                {
                    for (int dx = 0; dx < 4; dx++)
                    {
                        int cell = (((y + dy) % height) * width) + ((x + dx) % width);
                        speed[cell] = NavGrid.SlowestSpeed + random.Next(NavGrid.FullSpeed - NavGrid.SlowestSpeed);
                    }
                }
            }
            else
            {
                walkable[(y * width) + x] = false;
            }
        }

        // Two long walls with gaps, so the ways go round.
        for (int y = 0; y < height - 6; y++)
        {
            walkable[(y * width) + (width / 3)] = false;
        }

        for (int y = 6; y < height; y++)
        {
            walkable[(y * width) + (2 * width / 3)] = false;
        }

        return new NavGrid(width, height, walkable, speed, wraps);
    }

    /// <summary>The cost of a way as the search counts it, after checking each step is one a unit may take.</summary>
    private static int CostOf(NavGrid grid, int startX, int startY, List<(int X, int Y)> path, int passMask = 0)
    {
        int cost = 0;
        (int X, int Y) at = (startX, startY);
        foreach ((int x, int y) in path)
        {
            int dx = grid.StepX(at.X, x);
            int dy = grid.StepY(at.Y, y);
            Assert.True(Math.Max(Math.Abs(dx), Math.Abs(dy)) == 1, $"step from {at} to {(x, y)}");
            Assert.True(grid.CanEnter(x, y, passMask), $"closed cell {(x, y)}");
            bool diagonal = dx != 0 && dy != 0;
            if (diagonal)
            {
                Assert.True(grid.CanEnter(at.X + dx, at.Y, passMask) && grid.CanEnter(at.X, at.Y + dy, passMask), $"corner cut at {(x, y)}");
            }

            cost += (diagonal ? 14 : 10) * NavGrid.FullSpeed / grid.GetSpeedPermille(grid.WrapX(x), grid.WrapY(y));
            at = (x, y);
        }

        return cost;
    }

    /// <summary>A block of open start cells in one region with (x0, y0)'s, at most <paramref name="count"/>.</summary>
    private static List<int> Starts(NavGrid grid, int x0, int y0, int count, int passMask = 0)
    {
        int region = grid.GetRegion(x0, y0, passMask);
        var starts = new List<int>();
        for (int y = y0; starts.Count < count && y < y0 + 12; y++)
        {
            for (int x = x0; starts.Count < count && x < x0 + 8; x++)
            {
                if (grid.CanEnter(x, y, passMask) && grid.GetRegion(x, y, passMask) == region)
                {
                    starts.Add((grid.WrapY(y) * grid.Width) + grid.WrapX(x));
                }
            }
        }

        return starts;
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Ways_to_the_group_goal_are_nearly_as_short_as_each_units_own_search(int seed, bool wraps)
    {
        NavGrid grid = Rough(90, 70, seed, wraps);
        List<int> starts = Starts(grid, 4, 30, 40);
        (int goalX, int goalY) = (85, 35);
        while (!grid.CanEnter(goalX, goalY, 0) || grid.GetRegion(goalX, goalY) != grid.GetRegion(starts[0] % 90, starts[0] / 90))
        {
            goalY++;
        }

        NavGrid.RouteGuide guide = grid.MeasureRoutes(goalX, goalY, 0, starts)!;
        foreach (int start in starts)
        {
            (int x, int y) = (start % 90, start / 90);
            List<(int X, int Y)> plain = grid.FindPath(x, y, goalX, goalY)!;
            List<(int X, int Y)> guided = guide.FindPath(x, y, goalX, goalY)!;
            Assert.Equal((goalX, goalY), guided[^1]);

            // Keeping to its own line, a unit's way may be 1% longer than the shortest, plus two steps.
            int shortest = CostOf(grid, x, y, plain);
            Assert.InRange(CostOf(grid, x, y, guided), shortest, shortest + (shortest / 100) + 20);
        }

        grid.ReturnGuide(guide);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void A_group_keeps_its_width_on_uneven_ground(int seed)
    {
        // Open ground where every cell is a little faster or slower than the next.
        var random = new Random(seed);
        var walkable = new bool[100 * 40];
        Array.Fill(walkable, true);
        var speed = new int[100 * 40];
        for (int i = 0; i < speed.Length; i++)
        {
            speed[i] = 600 + random.Next(400);
        }

        var grid = new NavGrid(100, 40, walkable, speed);
        var starts = new List<int>();
        for (int y = 15; y < 20; y++)
        {
            for (int x = 4; x < 8; x++)
            {
                starts.Add((y * 100) + x);
            }
        }

        // Each unit goes for its own cell next to the group's goal, as a move order sends them.
        NavGrid.RouteGuide guide = grid.MeasureRoutes(90, 17, 0, starts)!;
        var middle = new HashSet<int>();
        foreach (int start in starts)
        {
            int y = start / 100;
            List<(int X, int Y)> way = guide.FindPath(start % 100, y, 90 + (start % 100) - 6, y)!;
            middle.Add(way.First(cell => cell.X == 47).Y);
        }

        // Following one measured way, they all met on one or two rows long before half way.
        Assert.True(middle.Count >= 3, $"rows at half way: {string.Join(",", middle)}");
        grid.ReturnGuide(guide);
    }

    [Fact]
    public void Ways_to_free_cells_round_the_goal_are_whole_and_nearly_as_short()
    {
        NavGrid grid = Rough(120, 80, 7);
        List<int> starts = Starts(grid, 3, 34, 60);
        int region = grid.GetRegion(starts[0] % 120, starts[0] / 120);
        (int goalX, int goalY) = (110, 40);
        while (!grid.CanEnter(goalX, goalY, 0) || grid.GetRegion(goalX, goalY) != region)
        {
            goalX--;
        }

        // Each unit's own cell, in rings round the goal as a move order picks them.
        var goals = new List<(int X, int Y)>();
        var taken = new HashSet<(int, int)>();
        for (int radius = 0; goals.Count < starts.Count; radius++)
        {
            for (int dy = -radius; dy <= radius && goals.Count < starts.Count; dy++)
            {
                for (int dx = -radius; dx <= radius && goals.Count < starts.Count; dx++)
                {
                    (int X, int Y) cell = (goalX + dx, goalY + dy);
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == radius && grid.GetRegion(cell.X, cell.Y) == region && taken.Add(cell))
                    {
                        goals.Add(cell);
                    }
                }
            }
        }

        NavGrid.RouteGuide guide = grid.MeasureRoutes(goalX, goalY, 0, starts)!;
        long plainCost = 0;
        long guidedCost = 0;
        for (int i = 0; i < starts.Count; i++)
        {
            (int x, int y) = (starts[i] % 120, starts[i] / 120);
            List<(int X, int Y)> guided = guide.FindPath(x, y, goals[i].X, goals[i].Y)!;
            Assert.Equal(goals[i], guided[^1]);
            guidedCost += CostOf(grid, x, y, guided);
            plainCost += CostOf(grid, x, y, grid.FindPath(x, y, goals[i].X, goals[i].Y)!);
        }

        // Each keeps to its own line within 1% of the shortest way, and turns off for its own cell early.
        Assert.InRange(guidedCost, plainCost, plainCost * 104 / 100);
        Assert.True(guide.Measured < 120 * 80, $"measured {guide.Measured} cells");
    }

    [Fact]
    public void A_group_goes_through_its_own_gate_and_not_through_anothers()
    {
        var walkable = new bool[60 * 40];
        Array.Fill(walkable, true);
        for (int y = 0; y < 40; y++)
        {
            walkable[(y * 60) + 30] = false;
        }

        var grid = new NavGrid(60, 40, walkable);
        grid.SetGate(30, 20, 1);
        int ownMask = 1 << 1;
        List<int> starts = Starts(grid, 5, 15, 30, ownMask);
        NavGrid.RouteGuide guide = grid.MeasureRoutes(55, 20, ownMask, starts)!;
        foreach (int start in starts)
        {
            List<(int X, int Y)> way = guide.FindPath(start % 60, start / 60, 55, 20)!;
            Assert.Contains((30, 20), way);
            int shortest = CostOf(grid, start % 60, start / 60, grid.FindPath(start % 60, start / 60, 55, 20, ownMask)!, ownMask);
            Assert.InRange(CostOf(grid, start % 60, start / 60, way, ownMask), shortest, shortest + (shortest / 100) + 20);
        }

        grid.ReturnGuide(guide);

        // Another player's group finds no way through: the wall is whole for it.
        List<int> others = Starts(grid, 5, 15, 30, 1 << 2);
        Assert.Null(grid.MeasureRoutes(55, 20, 1 << 2, others)!.FindPath(5, 15, 55, 20));
    }

    [Fact]
    public void A_big_group_sent_round_a_wall_all_gets_there()
    {
        var walkable = new bool[80 * 50];
        Array.Fill(walkable, true);
        for (int y = 0; y < 44; y++)
        {
            walkable[(y * 80) + 40] = false;
        }

        var world = new SimWorld(new NavGrid(80, 50, walkable));
        var soldier = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        var units = new List<int>();
        for (int i = 0; i < 24; i++)
        {
            units.Add(world.SpawnUnit(1, 5, NavGrid.CellCenter(5 + (i % 6), 10 + (i / 6)), Fix64.FromInt(4), soldier));
        }

        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, units.ToArray(), NavGrid.CellCenter(70, 10)));
        for (int i = 0; i < 60 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }

        foreach (int unit in units)
        {
            FixVector2 at = world.GetPosition(unit);
            Assert.True(at.X.FloorToInt() > 60, $"unit {unit} at {at.X.FloorToInt()},{at.Y.FloorToInt()}");
        }
    }

    [Fact]
    public void A_big_group_told_to_attack_across_the_map_all_reaches_the_target()
    {
        var walkable = new bool[80 * 50];
        Array.Fill(walkable, true);
        for (int y = 6; y < 50; y++)
        {
            walkable[(y * 80) + 40] = false;
        }

        var world = new SimWorld(new NavGrid(80, 50, walkable));
        var soldier = new UnitStats(100, 1, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        var units = new List<int>();
        for (int i = 0; i < 20; i++)
        {
            units.Add(world.SpawnUnit(1, 5, NavGrid.CellCenter(5 + (i % 5), 30 + (i / 5)), Fix64.FromInt(4), soldier));
        }

        int target = world.SpawnUnit(2, 5, NavGrid.CellCenter(70, 40), Fix64.Zero, new UnitStats(100000, 0, Fix64.Zero, Fix64.FromInt(1), 1));
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, units.ToArray(), FixVector2.Zero, target));
        world.Step();

        // Every one of them is on its way in the order's own tick.
        Assert.All(units, unit => Assert.True(world.IsMoving(unit), $"unit {unit} still"));
        for (int i = 0; i < 60 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }

        FixVector2 at = world.GetPosition(target);
        foreach (int unit in units)
        {
            FixVector2 position = world.GetPosition(unit);
            Fix64 dx = position.X - at.X;
            Fix64 dy = position.Y - at.Y;
            Assert.True((dx * dx) + (dy * dy) < Fix64.FromInt(64), $"unit {unit} at {position.X.FloorToInt()},{position.Y.FloorToInt()}");
        }
    }

    [Fact]
    public void A_chaser_finds_a_new_way_when_a_wall_goes_up_across_its_way()
    {
        var walkable = new bool[80 * 50];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(80, 50, walkable));
        int soldier = world.SpawnUnit(1, 5, NavGrid.CellCenter(5, 25), Fix64.FromInt(4), new UnitStats(100, 1, Fix64.FromInt(1), Fix64.FromInt(6), 10));
        int target = world.SpawnUnit(2, 5, NavGrid.CellCenter(70, 25), Fix64.Zero, new UnitStats(100000, 0, Fix64.Zero, Fix64.FromInt(1), 1));
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { soldier }, FixVector2.Zero, target));
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        // A wall across the whole way but for a gap at the bottom, well ahead of the soldier: it
        // keeps the way it has only while nothing stands on it.
        var wall = new List<(int X, int Y)>();
        for (int y = 0; y < 44; y++)
        {
            wall.Add((40, y));
        }

        world.Grid.BlockCells(wall);
        for (int i = 0; i < 60 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            FixVector2 at = world.GetPosition(soldier);
            Assert.True(world.Grid.IsWalkable(at.X.FloorToInt(), at.Y.FloorToInt()), $"in the wall at {at.X.FloorToInt()},{at.Y.FloorToInt()} (tick {world.Tick})");
        }

        FixVector2 end = world.GetPosition(soldier);
        Fix64 dx = end.X - world.GetPosition(target).X;
        Fix64 dy = end.Y - world.GetPosition(target).Y;
        Assert.True((dx * dx) + (dy * dy) < Fix64.FromInt(9), $"soldier at {end.X.FloorToInt()},{end.Y.FloorToInt()}");
    }
}
