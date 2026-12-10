using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class EpochTests
{
    private const int TownCenter = 1078;
    private const int Citizen = 833;
    private const int Knight = 900;

    private static SimWorld World(out int townCenter)
    {
        var walkable = new bool[24 * 24];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(24, 24, walkable));
        world.SetEpoch(1, 5);
        world.AddToStockpile(1, ResourceKind.Food, 2000);
        world.AddToStockpile(1, ResourceKind.Gold, 2000);
        world.DefineResearch(new ResearchType(1682, new[] { TownCenter }, 5, 6, 0, 0, 1300, 1300, 30));
        world.DefineUnitType(new UnitType(Knight, new UnitStats(100, 10, Fix64.One, Fix64.FromInt(5), 20), Fix64.FromInt(2), 0, 0, TownCenter, 0, 0, 10, 0, 5));
        world.SetTypeEpochs(Knight, 6, 7);
        townCenter = world.SpawnUnit(1, TownCenter, NavGrid.CellCenter(10, 10), Fix64.Zero);
        return world;
    }

    [Fact]
    public void ResearchIsPaidForTakesItsTimeAndMovesThePlayerOn()
    {
        SimWorld world = World(out int townCenter);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { townCenter }, FixVector2.Zero, 1682));
        // A second order for the same advance is ignored.
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { townCenter }, FixVector2.Zero, 1682));
        world.Step();

        Assert.Equal(700, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(700, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(1682, world.GetResearchInProgress(townCenter));
        Assert.True(world.IsResearching(1, 1682));
        Assert.Equal(5, world.GetEpoch(1));

        for (int i = 0; i < 40; i++)
        {
            world.Step();
        }

        Assert.Equal(6, world.GetEpoch(1));
        Assert.Equal(0, world.GetResearchInProgress(townCenter));

        // The advance from epoch 5 can no longer be ordered.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { townCenter }, FixVector2.Zero, 1682));
        world.Step();
        Assert.Equal(700, world.GetStockpile(1, ResourceKind.Food));
    }

    [Fact]
    public void TypesOfALaterEpochWaitForTheAdvance()
    {
        SimWorld world = World(out int townCenter);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { townCenter }, FixVector2.Zero, Knight));
        world.Step();
        Assert.Equal(0, world.GetTrainQueueLength(townCenter));
        Assert.False(world.IsTypeAvailable(1, Knight));

        world.SetEpoch(1, 6);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { townCenter }, FixVector2.Zero, Knight));
        world.Step();
        Assert.Equal(1, world.GetTrainQueueLength(townCenter));
    }
}
