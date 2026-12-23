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
    public void Two_walkers_meeting_head_on_step_aside_and_pass()
    {
        SimWorld world = OpenWorld();
        world.DefineUnitRadius(Tank, Fix64.FromRatio(3, 10));
        int east = world.SpawnUnit(1, Tank, NavGrid.CellCenter(5, 20), Fix64.FromRatio(12, 10));
        int west = world.SpawnUnit(1, Tank, NavGrid.CellCenter(30, 20), Fix64.FromRatio(12, 10));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { east }, NavGrid.CellCenter(30, 20)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { west }, NavGrid.CellCenter(5, 20)));
        Fix64 widest = Fix64.Zero;
        for (int tick = 0; tick < 1000; tick++)
        {
            world.Step();
            widest = Fix64.Max(widest, Fix64.Abs(world.GetPosition(east).Y - world.GetPosition(west).Y));
        }

        // They stepped apart sideways to pass, rather than shoving through each other.
        Assert.True(widest > Fix64.FromRatio(4, 10));
        Assert.True(world.GetPosition(east).X > Fix64.FromInt(28));
        Assert.True(world.GetPosition(west).X < Fix64.FromInt(7));
    }

    [Fact]
    public void Two_lines_of_walkers_pass_each_other_in_a_narrow_lane_beside_a_wall()
    {
        // Citizens between a gold mine and the town centre: a lane two tiles wide with walls on
        // both sides, six walking each way. Before walkers kept part of their own step, those who
        // met head on pushed each other back to a standstill.
        const int size = 40;
        var walkable = new bool[size * size];
        for (int x = 0; x < size; x++)
        {
            walkable[(20 * size) + x] = true;
            walkable[(21 * size) + x] = true;
        }

        var world = new SimWorld(new NavGrid(size, size, walkable));
        var east = new List<int>();
        var west = new List<int>();
        for (int i = 0; i < 6; i++)
        {
            east.Add(world.SpawnUnit(1, Tank, new FixVector2(Fix64.FromRatio(30 + (i * 6), 10), Fix64.FromRatio(203 + ((i % 2) * 14), 10)), Fix64.FromRatio(55, 100)));
            west.Add(world.SpawnUnit(1, Tank, new FixVector2(Fix64.FromRatio(340 - (i * 6), 10), Fix64.FromRatio(203 + (((i + 1) % 2) * 14), 10)), Fix64.FromRatio(55, 100)));
        }

        foreach (int unit in east)
        {
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { unit }, NavGrid.CellCenter(35, 20)));
        }

        foreach (int unit in west)
        {
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { unit }, NavGrid.CellCenter(3, 21)));
        }

        // 31 tiles at 0.55 tiles a second is 56 s alone; a crowd may cost some time, not all of it.
        for (int tick = 0; tick < 100 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.All(east, unit => Assert.True(world.GetPosition(unit).X > Fix64.FromInt(30), $"east walker {unit} at {world.GetPosition(unit).X.ToFloat()}"));
        Assert.All(west, unit => Assert.True(world.GetPosition(unit).X < Fix64.FromInt(8), $"west walker {unit} at {world.GetPosition(unit).X.ToFloat()}"));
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
    public void A_stretched_tank_lasts_half_as_long_again()
    {
        // An Action game fills a flying unit's tank for 1.5 times the table's seconds (0x7123e0).
        const int Stretched = 7;
        SimWorld world = OpenWorld();
        world.DefineAircraft(Plane, 20);
        world.DefineAircraft(Stretched, 20, 150);
        int plain = world.SpawnUnit(1, Plane, NavGrid.CellCenter(20, 20), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        int longer = world.SpawnUnit(1, Stretched, NavGrid.CellCenter(30, 30), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        // Ten seconds of a 20 s tank leave half; of a 30 s tank, two thirds.
        Assert.InRange(world.GetFuelPermille(plain), 495, 505);
        Assert.InRange(world.GetFuelPermille(longer), 662, 672);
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

        // With an empty tank, the one with an airport flies there and lands, hidden and out of harm's way.
        for (int tick = 0; tick < 60 * SimWorld.TicksPerSecond && !world.IsStowed(homed); tick++)
        {
            world.Step();
        }

        Assert.Equal(airport, world.GetLandedAt(homed));
        Assert.False(world.IsUnitVisibleTo(2, homed));
        Assert.True(world.IsAlive(homed));

        // Full again, it goes back out on its own, down the runway, to where it was.
        int waited = 0;
        while (world.IsStowed(homed) && waited < (SimWorld.RefuelSeconds + 2) * SimWorld.TicksPerSecond)
        {
            world.Step();
            waited++;
        }

        Assert.False(world.IsStowed(homed));
        Assert.True(world.TryGetRunwayRoll(homed, out _, out bool landing));
        Assert.False(landing);
        for (int tick = 0; tick < 16 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsFlying(homed));
        Assert.True((world.GetPosition(homed) - NavGrid.CellCenter(20, 20)).Length < Fix64.FromInt(6), $"at {world.GetPosition(homed)}");

        // The other had nowhere to land and fell out of the sky.
        Assert.False(world.IsAlive(stray));

        // Sent off again, it flies there and circles over it.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { homed }, NavGrid.CellCenter(15, 5)));
        for (int tick = 0; tick < 9 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsFlying(homed));
        Assert.True((world.GetPosition(homed) - NavGrid.CellCenter(15, 5)).Length < Fix64.FromInt(5), $"at {world.GetPosition(homed)} fuel {world.GetFuelPermille(homed)}");
    }

    [Fact]
    public void A_falcon_flies_on_without_fuel_and_circles_wide_when_idle()
    {
        SimWorld world = OpenWorld();
        world.DefineTirelessFlyer(Plane);
        int falcon = world.SpawnUnit(1, Plane, NavGrid.CellCenter(30, 30), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        FixVector2 home = world.GetPosition(falcon);
        Fix64 widest = Fix64.Zero;
        FixVector2 last = home;

        // Two minutes aloft: it never stops, never comes down, and swings wider than a plane's loop.
        for (int tick = 0; tick < 120 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            Assert.True(world.IsAlive(falcon));
            Assert.True(world.IsFlying(falcon));
            if (tick > SimWorld.TicksPerSecond)
            {
                Assert.True(world.GetPosition(falcon) != last, $"stopped at tick {tick}");
            }

            last = world.GetPosition(falcon);

            widest = Fix64.Max(widest, (world.GetPosition(falcon) - home).Length);
        }

        Assert.True(world.IsPlane(falcon));
        Assert.True(widest > Fix64.FromRatio(13, 2), $"widest {widest}");
        Assert.True(widest < Fix64.FromInt(20), $"widest {widest}");
    }

    [Fact]
    public void Planes_turn_in_curves_instead_of_on_the_spot()
    {
        SimWorld world = OpenWorld();
        world.DefineAircraft(Plane, 300);
        int plane = world.SpawnUnit(1, Plane, NavGrid.CellCenter(20, 20), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        world.Step();
        FixVector2 start = world.GetPosition(plane);
        FixVector2 heading = world.GetFacing(plane);

        // Sent straight back the way it faces: it cannot reverse at once, so it swings round in an arc.
        FixVector2 behind = start - (heading * (Fix64.FromInt(10) / heading.Length));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { plane }, behind));
        world.Step();
        world.Step();
        FixVector2 moved = world.GetPosition(plane) - start;
        Assert.True((moved.X * heading.X) + (moved.Y * heading.Y) > Fix64.Zero, "it still flew forward first");
        for (int tick = 0; tick < 16 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            Assert.True(world.IsMoving(plane) || world.IsFlying(plane));
        }

        Assert.True((world.GetPosition(plane) - behind).Length < Fix64.FromInt(5), $"at {world.GetPosition(plane)}, wanted {behind}");
    }

    [Fact]
    public void Airports_land_and_launch_one_plane_at_a_time_and_stored_planes_die_with_the_hangar()
    {
        SimWorld world = OpenWorld();
        world.DefineAircraft(Plane, 300);
        world.DefineAirbase(Airport);
        world.DefineBuildingType(new BuildingType(Airport, 800, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        int airport = world.SpawnUnit(1, Airport, NavGrid.CellCenter(10, 10), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        var planes = new List<int>();
        for (int i = 0; i < 3; i++)
        {
            planes.Add(world.SpawnUnit(1, Plane, NavGrid.CellCenter(25 + i, 25), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1)));
        }

        world.Enqueue(new PlayerCommand(0, 1, CommandType.LandAircraft, planes, FixVector2.Zero, airport));
        int mostOnRunway = 0;
        for (int tick = 0; tick < 30 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            mostOnRunway = Math.Max(mostOnRunway, planes.Count(plane => world.TryGetRunwayRoll(plane, out _, out _)));
        }

        Assert.Equal(1, mostOnRunway);
        Assert.Equal(planes, world.GetStowedAircraft(airport));

        // Launched from the hangar: one after the other down the runway, then all up.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.LaunchAircraft, new[] { airport }, FixVector2.Zero));
        mostOnRunway = 0;
        for (int tick = 0; tick < 4 * SimWorld.TakeOffTicks; tick++)
        {
            world.Step();
            mostOnRunway = Math.Max(mostOnRunway, planes.Count(plane => world.TryGetRunwayRoll(plane, out _, out _)));
        }

        Assert.Equal(1, mostOnRunway);
        Assert.All(planes, plane => Assert.True(world.IsFlying(plane)));

        // Back in, then the airport falls to a bombardment: an enemy gun cannot touch the planes
        // inside, but they are lost with the hangar.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.LandAircraft, planes, FixVector2.Zero, airport));
        for (int tick = 0; tick < 30 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.Equal(3, world.GetStowedAircraft(airport).Count);
        int gun = world.SpawnUnit(2, Tank, NavGrid.CellCenter(10, 14), Fix64.Zero, new UnitStats(500, 200, Fix64.FromInt(6), Fix64.FromInt(8), 2));
        for (int tick = 0; tick < 20 * SimWorld.TicksPerSecond && world.IsAlive(airport); tick++)
        {
            world.Step();
            Assert.All(planes, plane => Assert.True(!world.IsAlive(plane) || world.GetHitPoints(plane) == 100));
        }

        Assert.False(world.IsAlive(airport));
        world.Step();
        Assert.All(planes, plane => Assert.False(world.IsAlive(plane)));
        Assert.True(world.IsAlive(gun));
    }

    [Fact]
    public void Planes_kept_waiting_for_a_runway_land_at_a_free_airport_near_by()
    {
        SimWorld world = OpenWorld();
        world.DefineAircraft(Plane, 300);
        world.DefineAirbase(Airport);
        world.DefineBuildingType(new BuildingType(Airport, 800, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        int first = world.SpawnUnit(1, Airport, NavGrid.CellCenter(10, 10), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int second = world.SpawnUnit(1, Airport, NavGrid.CellCenter(10, 24), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        var planes = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            planes.Add(world.SpawnUnit(1, Plane, NavGrid.CellCenter(25 + i, 12), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1)));
        }

        world.Enqueue(new PlayerCommand(0, 1, CommandType.LandAircraft, planes, FixVector2.Zero, first));
        for (int tick = 0; tick < 30 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        // Every plane is down, and the second airport took those the first kept waiting.
        Assert.Equal(4, world.GetStowedAircraft(first).Count + world.GetStowedAircraft(second).Count);
        Assert.NotEmpty(world.GetStowedAircraft(second));
        Assert.NotEmpty(world.GetStowedAircraft(first));
    }
}
