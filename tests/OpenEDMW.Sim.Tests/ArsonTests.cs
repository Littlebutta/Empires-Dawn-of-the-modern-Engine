using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class ArsonTests
{
    private const int University = 1584;
    private const int Citizen = 833;
    private const int House = 1485;
    private const int Arson = 4001;
    private const int Second = SimWorld.TicksPerSecond;

    private static SimWorld World(int spreadPercent, int mostSpreads)
    {
        var walkable = new bool[60 * 60];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 60, walkable));
        world.SetEpoch(1, 5);
        world.SetEpoch(2, 5);

        // Action stores one use a purchase; Empire Builder two.
        world.ApplyRules(new MatchRules(Variant: GameVariant.Action), 2);
        world.AddToStockpile(1, ResourceKind.Gold, 5000);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        world.DefineResearch(new ResearchType(Arson, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.Project, (int)ProjectKind.Arson, 0) });
        world.DefineArson(new ArsonFire(250, 2 * Second, 45 * Second, Fix64.FromInt(5), spreadPercent, mostSpreads));
        int university = world.SpawnUnit(1, University, NavGrid.CellCenter(5, 5), Fix64.Zero);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { university }, default, Arson));
        Run(world, 12);
        Assert.Equal(1, world.GetInnovationsHeld(1, Arson));
        return world;
    }

    private static int Building(SimWorld world, int owner, int x, int y, int hitPoints) =>
        world.SpawnUnit(owner, House, NavGrid.CellCenter(x, y), Fix64.Zero, new UnitStats(hitPoints, 0, Fix64.Zero, Fix64.FromInt(4), 10));

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    private static void SetAlight(SimWorld world, int building) =>
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, new[] { building }, world.GetPosition(building), Arson));

    [Fact]
    public void The_chosen_building_burns_for_the_tables_time_and_loses_the_tables_hit_points()
    {
        SimWorld world = World(0, 0);
        int hall = Building(world, 2, 30, 30, 10000);
        SetAlight(world, hall);
        world.Step();
        Assert.Equal(0, world.GetInnovationsHeld(1, Arson));
        Assert.True(world.IsOnFire(hall));
        Assert.Equal(10000, world.GetHitPoints(hall));

        Run(world, 2 * Second);
        Assert.Equal(9750, world.GetHitPoints(hall));
        Run(world, 8 * Second);
        Assert.Equal(8750, world.GetHitPoints(hall));

        // 45 seconds: 22 times 250 before it goes out.
        Run(world, 40 * Second);
        Assert.False(world.IsOnFire(hall));
        Assert.Equal(10000 - (22 * 250), world.GetHitPoints(hall));
        Run(world, 10 * Second);
        Assert.Equal(4500, world.GetHitPoints(hall));
    }

    [Fact]
    public void A_small_building_burns_down()
    {
        SimWorld world = World(0, 0);
        int hut = Building(world, 2, 30, 30, 1000);
        SetAlight(world, hut);
        Run(world, 7 * Second);
        Assert.True(world.IsAlive(hut));
        Run(world, 2 * Second);
        Assert.False(world.IsAlive(hut));
    }

    [Fact]
    public void The_fire_jumps_to_the_owners_buildings_close_by_and_no_further_than_it_may()
    {
        SimWorld world = World(100, 2);
        int hall = Building(world, 2, 30, 30, 20000);
        int near = Building(world, 2, 33, 30, 20000);
        int nearer = Building(world, 2, 30, 32, 20000);
        int third = Building(world, 2, 27, 30, 20000);
        int far = Building(world, 2, 30, 40, 20000);
        int neighbour = Building(world, 3, 31, 28, 20000);
        SetAlight(world, hall);
        Run(world, 2 * Second + 1);

        // The first jump goes to the nearest.
        Assert.True(world.IsOnFire(nearer));
        Assert.False(world.IsOnFire(near));
        Run(world, 44 * Second);

        // Two jumps were allowed: one of the two others close by caught fire, the far one and another player's did not.
        Assert.Equal(1, (world.GetHitPoints(near) < 20000 ? 1 : 0) + (world.GetHitPoints(third) < 20000 ? 1 : 0));
        Assert.True(world.GetHitPoints(nearer) < 20000);
        Assert.Equal(20000, world.GetHitPoints(far));
        Assert.Equal(20000, world.GetHitPoints(neighbour));
    }

    [Fact]
    public void Arson_stays_stored_when_it_is_aimed_at_ones_own_building_or_at_a_unit()
    {
        SimWorld world = World(0, 0);
        int own = Building(world, 1, 30, 30, 1000);
        int soldier = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(35, 30), Fix64.FromInt(2), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(4), 10));
        SetAlight(world, own);
        world.Step();
        SetAlight(world, soldier);
        world.Step();
        Assert.Equal(1, world.GetInnovationsHeld(1, Arson));
        Assert.False(world.IsOnFire(own));
        Assert.False(world.IsOnFire(soldier));
    }
}
