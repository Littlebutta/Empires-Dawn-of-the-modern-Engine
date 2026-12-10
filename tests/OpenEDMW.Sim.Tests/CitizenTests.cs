using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CitizenTests
{
    private static SimWorld World()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(40, 40, walkable));
    }

    [Fact]
    public void CitizensDoNotStartFightsButIdleOnesRunWhenHit()
    {
        SimWorld world = World();
        int citizen = world.SpawnUnit(1, 878, NavGrid.CellCenter(20, 20), Fix64.FromInt(3), new UnitStats(50, 3, Fix64.FromInt(1), Fix64.FromInt(6), 20));
        world.MakeGatherer(citizen, 10, 4);
        int soldier = world.SpawnUnit(2, 900, NavGrid.CellCenter(22, 20), Fix64.FromInt(2), new UnitStats(200, 2, Fix64.FromInt(1), Fix64.FromInt(6), 20));

        FixVector2 start = world.GetPosition(citizen);
        int farthest = 0;
        for (int i = 0; i < 200; i++)
        {
            world.Step();
            Assert.NotEqual(soldier, world.GetTarget(citizen));
            FixVector2 now = world.GetPosition(citizen);
            farthest = Math.Max(farthest, (now - start).Length.FloorToInt());
        }

        // The soldier came over and hit; the citizen ran off instead of hitting back.
        Assert.True(farthest >= 3, $"citizen moved {farthest} tiles");
    }

    [Fact]
    public void A_move_order_onto_a_drop_off_building_takes_the_load_there_and_stops()
    {
        const int Store = 901;
        var walkable = new bool[40 * 20];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 20, walkable));
        world.DefineBuildingType(new BuildingType(Store, 400, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 1, 0, 0, true));
        int builder = world.SpawnUnit(1, 7, NavGrid.CellCenter(5, 5), Fix64.FromInt(4));
        world.MakeGatherer(builder, 10, 2);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(4, 10), Store));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(22, 10), Store));
        for (int i = 0; i < 2000; i++)
        {
            world.Step();
        }

        int near = 1;
        int far = 2;
        Assert.False(world.IsUnderConstruction(near));
        Assert.False(world.IsUnderConstruction(far));

        int tree = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(10, 4), Fix64.FromRatio(8, 5), 100);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { builder }, FixVector2.Zero, tree));
        for (int i = 0; i < 2000 && world.GetCarriedAmount(builder) < 5; i++)
        {
            world.Step();
        }

        int carried = world.GetCarriedAmount(builder);
        Assert.True(carried >= 5);
        Assert.True(world.CanDropOffAt(builder, far));
        int before = world.GetStockpile(1, ResourceKind.Wood);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.DropOff, new[] { builder }, FixVector2.Zero, far));
        for (int i = 0; i < 1500 && world.GetCarriedAmount(builder) > 0; i++)
        {
            world.Step();
        }

        Assert.Equal(0, world.GetCarriedAmount(builder));
        Assert.Equal(before + carried, world.GetStockpile(1, ResourceKind.Wood));
        Assert.True(world.GetPosition(builder).X > Fix64.FromInt(17), "the load went to the building it was sent to");
        for (int i = 0; i < 100; i++)
        {
            world.Step();
        }

        Assert.False(world.IsGathering(builder));
    }
}
