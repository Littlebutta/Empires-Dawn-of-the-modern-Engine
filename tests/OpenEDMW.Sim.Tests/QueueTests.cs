using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class QueueTests
{
    private const int Citizen = 833;
    private const int House = 1485;

    private static SimWorld World(out int builder)
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(4, 4), Fix64.FromInt(3));
        return world;
    }

    [Fact]
    public void Shift_builds_are_laid_out_at_once_and_built_one_after_another()
    {
        SimWorld world = World(out int builder);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.QueueBuild, new[] { builder }, NavGrid.CellCenter(10, 4), House));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.QueueBuild, new[] { builder }, NavGrid.CellCenter(20, 4), House));
        world.Step();

        // Both are paid for and stand as sites; the builder goes to the first.
        Assert.Equal(50, world.GetStockpile(1, ResourceKind.Wood));
        Assert.True(world.IsUnderConstruction(1));
        Assert.True(world.IsUnderConstruction(2));
        world.Step();
        Assert.Equal(1, world.GetBuildJob(builder));

        for (int i = 0; i < 1200 && world.IsUnderConstruction(2); i++)
        {
            world.Step();
            if (world.IsUnderConstruction(1))
            {
                Assert.NotEqual(2, world.GetBuildJob(builder));
            }
        }

        Assert.False(world.IsUnderConstruction(1));
        Assert.False(world.IsUnderConstruction(2));
    }

    [Fact]
    public void Shift_moves_chain_and_a_plain_order_drops_the_rest()
    {
        SimWorld world = World(out int walker);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { walker }, NavGrid.CellCenter(4, 20)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.QueueMove, new[] { walker }, NavGrid.CellCenter(20, 20)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.QueueMove, new[] { walker }, NavGrid.CellCenter(20, 4)));
        world.Step();
        Assert.Equal(2, world.GetQueuedStops(walker).Count);

        bool passedFirst = false;
        for (int i = 0; i < 1200 && world.GetQueuedStops(walker).Count > 1; i++)
        {
            world.Step();
            passedFirst |= (world.GetPosition(walker) - NavGrid.CellCenter(4, 20)).Length < Fix64.One;
        }

        Assert.True(passedFirst);
        Assert.Single(world.GetQueuedStops(walker));

        // A plain move throws away what is left.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { walker }, NavGrid.CellCenter(10, 10)));
        world.Step();
        Assert.Empty(world.GetQueuedStops(walker));
    }
}
