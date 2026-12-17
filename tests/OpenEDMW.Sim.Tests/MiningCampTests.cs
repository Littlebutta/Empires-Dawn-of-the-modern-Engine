using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class MiningCampTests
{
    private const int Camp = 1511;
    private const int Barracks = 811;
    private const int Soldier = 835;
    private const int Second = SimWorld.TicksPerSecond;

    private static SimWorld World(out int gold)
    {
        var land = new bool[32 * 32];
        Array.Fill(land, true);
        // The mine closes a 2 x 2 block of cells, as the mine's model does in a match.
        foreach ((int x, int y) in new[] { (15, 15), (16, 15), (15, 16), (16, 16) })
        {
            land[(y * 32) + x] = false;
        }

        var world = new SimWorld(new NavGrid(32, 32, land));
        gold = world.AddResourceNode(ResourceKind.Gold, new FixVector2(Fix64.FromInt(16), Fix64.FromInt(16)), Fix64.FromRatio(5, 2), 3000);
        world.DefineBuildingType(new BuildingType(Camp, 1700, Fix64.One, Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 2, 2, false));
        world.DefineBuildingType(new BuildingType(Barracks, 1700, Fix64.One, Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 2, 2, false));
        return world;
    }

    [Fact]
    public void A_mining_camp_may_stand_on_top_of_its_mine_and_other_buildings_may_not()
    {
        SimWorld world = World(out _);
        world.DefineMiningCampType(Camp, 10, 5 * Second, 5 * Second);
        var onMine = new FixVector2(Fix64.FromInt(16), Fix64.FromInt(16));
        Assert.True(world.CanPlaceBuilding(Camp, onMine));
        Assert.False(world.CanPlaceBuilding(Barracks, onMine));
        Assert.True(world.CanPlaceBuilding(Barracks, new FixVector2(Fix64.FromInt(6), Fix64.FromInt(6))));
    }

    [Fact]
    public void A_mining_camp_may_not_stand_on_ground_closed_by_anything_else_or_on_an_empty_mine()
    {
        var lone = new bool[32 * 32];
        Array.Fill(lone, true);
        lone[(5 * 32) + 5] = false;
        lone[(20 * 32) + 20] = false;
        var world = new SimWorld(new NavGrid(32, 32, lone));
        world.AddResourceNode(ResourceKind.Stone, NavGrid.CellCenter(20, 20), Fix64.FromInt(2), 0);
        world.DefineBuildingType(new BuildingType(Camp, 1700, Fix64.One, Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineMiningCampType(Camp, 10, 5 * Second, 5 * Second);
        Assert.False(world.CanPlaceBuilding(Camp, NavGrid.CellCenter(5, 5)));
        Assert.False(world.CanPlaceBuilding(Camp, NavGrid.CellCenter(20, 20)));
    }
}
