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

        // The first advance of a match: the table's 1300 at Empire Builder's 80% (the game's 1040).
        Assert.Equal(960, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(960, world.GetStockpile(1, ResourceKind.Gold));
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
        Assert.Equal(960, world.GetStockpile(1, ResourceKind.Food));
    }

    [Theory]
    [InlineData(GameVariant.EmpireBuilder, 1040, 1600, 1900)]
    [InlineData(GameVariant.Action, 780, 1200, 2280)]
    public void Age_advances_cost_the_variants_share_of_the_table_price_by_how_many_ages_were_gone_up(GameVariant variant, int first, int second, int third)
    {
        SimWorld world = World(out int townCenter);
        world.DefineResearch(new ResearchType(1683, new[] { TownCenter }, 6, 7, 0, 0, 1600, 1600, 30));
        world.DefineResearch(new ResearchType(1684, new[] { TownCenter }, 7, 8, 0, 0, 1900, 1900, 30));
        world.ApplyRules(new MatchRules(Variant: variant), 1);
        Assert.Equal(first, world.GetResearchPrice(1, 1682).Food);
        world.SetEpoch(1, 6);
        Assert.Equal(second, world.GetResearchPrice(1, 1683).Gold);
        world.SetEpoch(1, 7);
        Assert.Equal(third, world.GetResearchPrice(1, 1684).Food);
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

    [Fact]
    public void AnAdvanceToAnotherNationConvertsThePlayersOwnThingsAndOnlyOneChoiceRuns()
    {
        SimWorld world = World(out int townCenter);
        world.SetEpoch(1, 7);
        world.SetEpoch(2, 7);
        const int ModernTownCenter = 1132;
        const int ModernCitizen = 834;
        world.DefineUnitType(new UnitType(ModernCitizen, new UnitStats(60, 2, Fix64.One, Fix64.FromInt(5), 20), Fix64.FromInt(3), 10, 20, ModernTownCenter, 0, 0, 50, 0, 5));
        var toModern = new Dictionary<int, int> { [TownCenter] = ModernTownCenter, [Citizen] = ModernCitizen };
        world.DefineResearch(new ResearchType(1941, new[] { TownCenter }, 7, 8, 0, 0, 100, 100, 10, toModern));
        world.DefineResearch(new ResearchType(1940, new[] { TownCenter }, 7, 8, 0, 0, 100, 100, 10, new Dictionary<int, int> { [TownCenter] = 1337 }));
        int citizen = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 12), Fix64.FromInt(2), new UnitStats(40, 2, Fix64.One, Fix64.FromInt(5), 20));
        int other = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(20, 20), Fix64.FromInt(2), new UnitStats(40, 2, Fix64.One, Fix64.FromInt(5), 20));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { townCenter }, FixVector2.Zero, 1941));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { townCenter }, FixVector2.Zero, 1940));
        world.Step();
        Assert.Equal(1920, world.GetStockpile(1, ResourceKind.Food));
        for (int i = 0; i < 12; i++)
        {
            world.Step();
        }

        Assert.Equal(8, world.GetEpoch(1));
        Assert.Equal(ModernTownCenter, world.GetTypeId(townCenter));
        Assert.Equal(ModernCitizen, world.GetTypeId(citizen));
        Assert.Equal(60, world.GetMaxHitPoints(citizen));
        Assert.Equal(60, world.GetHitPoints(citizen));
        Assert.Equal(Citizen, world.GetTypeId(other));

        // The new town centre trains the new nation's citizens.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { townCenter }, FixVector2.Zero, ModernCitizen));
        world.Step();
        Assert.Equal(1, world.GetTrainQueueLength(townCenter));
    }
}
