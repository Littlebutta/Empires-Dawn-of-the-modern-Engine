using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class DayNightTests
{
    private const int Scout = 7;

    private static SimWorld World(int dayCycleMinutes)
    {
        var walkable = new bool[60 * 60];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 60, walkable));
        world.DefineUnitType(new UnitType(Scout, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(10), 20), Fix64.FromInt(2), 10, 20, 100, 0, 0, 0, 0, 2));
        world.SpawnUnit(1, Scout, NavGrid.CellCenter(30, 30), Fix64.Zero, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(10), 20));
        world.SpawnUnit(2, Scout, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(10), 20));
        world.ApplyRules(new MatchRules(DayCycleMinutes: dayCycleMinutes), 2);
        return world;
    }

    private static int VisibleTiles(SimWorld world, int player)
    {
        int count = 0;
        for (int y = 0; y < 60; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                count += world.IsTileVisible(player, x, y) ? 1 : 0;
            }
        }

        return count;
    }

    private static void StepTo(SimWorld world, int tick)
    {
        while (world.Tick < tick)
        {
            world.Step();
        }
    }

    [Fact]
    public void Night_falls_at_sixty_percent_of_the_cycle_and_ends_at_dawn()
    {
        SimWorld world = World(1);
        int cycle = 60 * SimWorld.TicksPerSecond;
        Assert.Equal(cycle, world.DayCycleTicks);
        Assert.False(world.IsNight);

        StepTo(world, (cycle * 6 / 10) - 1);
        Assert.False(world.IsNight);
        world.Step();
        Assert.True(world.IsNight);

        StepTo(world, cycle);
        Assert.False(world.IsNight);
        Assert.Equal(0, world.TimeOfDayTicks);
    }

    [Fact]
    public void Night_cuts_sight_by_a_tenth()
    {
        SimWorld world = World(1);
        int cycle = 60 * SimWorld.TicksPerSecond;
        StepTo(world, 8);
        int day = VisibleTiles(world, 1);

        StepTo(world, (cycle * 7 / 10) + 8);
        Assert.True(world.IsNight);
        int night = VisibleTiles(world, 1);

        Assert.True(night < day, $"night {night} should be less than day {day}");
        // Area goes with the square of sight: 0.9 * 0.9 of the day's, give or take the tile edges.
        // The radius is the sight plus half a tile, so the area shrinks a little less than 0.81.
        Assert.InRange(night, day * 75 / 100, day * 90 / 100);
    }

    [Fact]
    public void Without_a_cycle_it_is_always_day()
    {
        SimWorld world = World(0);
        StepTo(world, 2000);
        Assert.False(world.IsNight);
        Assert.Equal(0, world.DayCycleTicks);
    }
}
