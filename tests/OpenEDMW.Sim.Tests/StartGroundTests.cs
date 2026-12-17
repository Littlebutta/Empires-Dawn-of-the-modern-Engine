using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class StartGroundTests
{
    private const int House = 600;
    private const int Soldier = 835;

    [Fact]
    public void A_building_on_the_map_from_the_start_frees_its_ground_when_destroyed()
    {
        var land = new bool[24 * 24];
        Array.Fill(land, true);
        var footprint = new List<(int X, int Y)>();
        for (int y = 10; y <= 12; y++)
        {
            for (int x = 10; x <= 12; x++)
            {
                land[(y * 24) + x] = false;
                footprint.Add((x, y));
            }
        }

        // A rock beside it that the building does not cover stays closed.
        land[(5 * 24) + 5] = false;
        var world = new SimWorld(new NavGrid(24, 24, land));
        int house = world.SpawnUnit(1, House, NavGrid.CellCenter(11, 11), Fix64.Zero, new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 10));
        world.SetRadius(house, Fix64.FromRatio(3, 2));
        footprint.Add((5, 5 + 20)); // off the closed ground: ignored
        world.HoldStartGround(house, footprint);
        Assert.False(world.Grid.IsWalkable(11, 11));

        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(11, 15), Fix64.Zero, new UnitStats(100, 1000, Fix64.FromInt(4), Fix64.FromInt(6), 5));
        for (int i = 0; i < 2000 && world.IsAlive(house); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(house));
        foreach ((int x, int y) in footprint.GetRange(0, 9))
        {
            Assert.True(world.Grid.IsWalkable(x, y));
        }

        Assert.False(world.Grid.IsWalkable(5, 5));
    }
}
