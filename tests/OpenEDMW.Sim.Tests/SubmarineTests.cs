using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class SubmarineTests
{
    private const int Sub = 973;
    private const int Battleship = 970;
    private const int Size = 40;

    private static SimWorld Sea()
    {
        var land = new bool[Size * Size];
        var sea = new bool[Size * Size];
        Array.Fill(sea, true);
        var world = new SimWorld(new NavGrid(Size, Size, land)) { FogEnabled = true };
        world.SetWaterGrids(new NavGrid(Size, Size, sea), new NavGrid(Size, Size, sea));
        world.DefineShipType(Sub);
        world.DefineShipType(Battleship);
        world.DefineSubmarine(Sub);
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void A_submarine_is_heard_only_near_enemy_ships_and_seen_after_it_fires()
    {
        SimWorld world = Sea();
        int sub = world.SpawnUnit(1, Sub, NavGrid.CellCenter(10, 20), Fix64.Zero, new UnitStats(500, 600, Fix64.FromInt(6), Fix64.FromInt(9), 100));
        int ship = world.SpawnUnit(2, Battleship, NavGrid.CellCenter(18, 20), Fix64.Zero, new UnitStats(5000, 100, Fix64.FromInt(9), Fix64.FromInt(9), 100));
        Run(world, 5);
        Assert.False(world.IsUnitVisibleTo(2, sub), "8 tiles off: in sight range but out of sonar range");
        Assert.True(world.IsUnitVisibleTo(1, sub));

        // Brought near, the sub is heard; it also fires and so shows for a while.
        int near = world.SpawnUnit(2, Battleship, NavGrid.CellCenter(14, 20), Fix64.Zero, new UnitStats(5000, 10, Fix64.FromInt(2), Fix64.FromInt(9), 100));
        Run(world, 2);
        Assert.True(world.IsUnitVisibleTo(2, sub));
        Run(world, 60);
        Assert.True(world.GetHitPoints(near) < 5000 || world.GetHitPoints(ship) < 5000, "the sub fired");
        Assert.True(world.IsSubmarineSurfaced(sub));
    }

    [Fact]
    public void Ships_do_not_fire_on_a_submarine_they_cannot_hear()
    {
        SimWorld world = Sea();
        int sub = world.SpawnUnit(1, Sub, NavGrid.CellCenter(10, 20), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(9), 100));
        world.SpawnUnit(2, Battleship, NavGrid.CellCenter(17, 20), Fix64.Zero, new UnitStats(5000, 100, Fix64.FromInt(9), Fix64.FromInt(9), 100));
        Run(world, 100);
        Assert.Equal(500, world.GetHitPoints(sub));
    }
}
