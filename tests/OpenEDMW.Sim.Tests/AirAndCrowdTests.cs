using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class AirAndCrowdTests
{
    private const int Tank = 5;
    private const int Plane = 6;
    private const int Airport = 50;

    private static SimWorld OpenWorld(int size = 40)
    {
        var walkable = new bool[size * size];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(size, size, walkable));
    }

    [Fact]
    public void Units_sent_one_by_one_to_the_same_spot_spread_out_instead_of_stacking()
    {
        SimWorld world = OpenWorld();
        world.DefineUnitRadius(Tank, Fix64.FromRatio(1, 2));
        var tanks = new List<int>();
        for (int i = 0; i < 12; i++)
        {
            tanks.Add(world.SpawnUnit(1, Tank, NavGrid.CellCenter(5 + (i % 4), 5 + (i / 4)), Fix64.FromInt(3)));
        }

        foreach (int tank in tanks)
        {
            // Separate orders: none of the group's own spreading out helps.
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { tank }, NavGrid.CellCenter(25, 25)));
        }

        for (int tick = 0; tick < 1200; tick++)
        {
            world.Step();
        }

        for (int a = 0; a < tanks.Count; a++)
        {
            for (int b = a + 1; b < tanks.Count; b++)
            {
                Fix64 apart = (world.GetPosition(tanks[a]) - world.GetPosition(tanks[b])).Length;
                Assert.True(apart > Fix64.FromRatio(7, 10), $"tanks {a} and {b} are {apart} apart");
            }
        }
    }

    [Fact]
    public void Aircraft_circle_when_idle_fly_home_for_fuel_and_crash_with_no_airport()
    {
        SimWorld world = OpenWorld();
        world.DefineAircraft(Plane, 30);
        world.DefineAirbase(Airport);
        world.DefineBuildingType(new BuildingType(Airport, 800, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        int airport = world.SpawnUnit(1, Airport, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int homed = world.SpawnUnit(1, Plane, NavGrid.CellCenter(20, 20), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        int stray = world.SpawnUnit(2, Plane, NavGrid.CellCenter(30, 30), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));

        // Ten seconds in: both are up and neither stands still.
        FixVector2 before = world.GetPosition(stray);
        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsFlying(homed));
        Assert.True(world.IsMoving(stray));
        Assert.NotEqual(before, world.GetPosition(stray));

        for (int tick = 0; tick < 25 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        // The one with an airport landed there and is filling up; the other fell out of the sky.
        Assert.Equal(airport, world.GetLandedAt(homed));
        Assert.True(world.IsAlive(homed));
        Assert.False(world.IsAlive(stray));

        for (int tick = 0; tick < SimWorld.RefuelSeconds * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.Equal(1000, world.GetFuelPermille(homed));

        // Sent off again, it takes off and flies straight there.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { homed }, NavGrid.CellCenter(15, 5)));
        for (int tick = 0; tick < 6 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsFlying(homed));
        Assert.True((world.GetPosition(homed) - NavGrid.CellCenter(15, 5)).Length < Fix64.FromRatio(7, 2), $"at {world.GetPosition(homed)} fuel {world.GetFuelPermille(homed)}");
    }
}
