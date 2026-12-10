using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class FarmTests
{
    private const int Citizen = 878;
    private const int Granary = 1674;

    private static SimWorld World(int wood, out int[] citizens)
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.AddToStockpile(1, ResourceKind.Wood, wood);
        world.DefineBuildingType(new BuildingType(Granary, 1000, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 0, 0, 0, 0, 20, 1, 1, false));
        var offsets = new[]
        {
            new FixVector2(Fix64.FromInt(4), Fix64.Zero),
            new FixVector2(Fix64.Zero, Fix64.FromInt(4)),
            new FixVector2(Fix64.FromInt(-4), Fix64.Zero),
            new FixVector2(Fix64.Zero, Fix64.FromInt(-4)),
        };
        world.DefineFarms(new FarmLayout(Granary, new[] { 1601, 1602, 1603, 1604 }, offsets, Fix64.FromRatio(3, 2), 30, 50));
        citizens = new int[3];
        for (int i = 0; i < citizens.Length; i++)
        {
            citizens[i] = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(6 + i, 6), Fix64.FromInt(3));
            world.MakeGatherer(citizens[i], 10, 4);
        }

        return world;
    }

    private static int BuildGranary(SimWorld world, int builder)
    {
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(20, 20), Granary));
        world.Step();
        int granary = world.UnitCount - 1;
        for (int i = 0; i < 600 && world.IsUnderConstruction(granary); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(granary));
        return granary;
    }

    [Fact]
    public void AFinishedGranaryPlantsItsPlotsAndReplantingCostsWood()
    {
        SimWorld world = World(120, out int[] citizens);
        int granary = BuildGranary(world, citizens[0]);

        Assert.Equal(4, world.FarmPlots.Count);
        Assert.Equal(120, world.GetStockpile(1, ResourceKind.Wood));
        foreach (FarmPlot plot in world.FarmPlots)
        {
            Assert.Equal(granary, plot.Granary);
            Assert.Equal(1, world.GetNodeOwner(plot.Node));
            Assert.Equal(30, world.GetNodeAmount(plot.Node));
        }

        // The builder would go on to farm; keep it out of the way here.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { citizens[0] }, default, -1));
        world.Step();

        // Replanting fills used-up plots, as many as the wood pays for.
        int used = world.FarmPlots[0].Node;
        int citizen = citizens[1];
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { citizen }, default, used));
        for (int i = 0; i < 2000 && world.GetNodeAmount(used) > 0; i++)
        {
            world.Step();
        }

        Assert.Equal(0, world.GetNodeAmount(used));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Replant, Array.Empty<int>(), default, granary));
        world.Step();
        Assert.Equal(4, world.FarmPlots.Count);
        Assert.Equal(30, world.GetNodeAmount(used));
        Assert.Equal(70, world.GetStockpile(1, ResourceKind.Wood));
    }

    [Fact]
    public void OneFarmerPerPlotAndTheHarvestGoesToTheGranary()
    {
        SimWorld world = World(400, out int[] citizens);
        BuildGranary(world, citizens[0]);
        int firstPlot = world.FarmPlots[0].Node;
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { citizens[1], citizens[2] }, default, firstPlot));
        for (int i = 0; i < 80; i++)
        {
            world.Step();
        }

        int one = world.GetGatherNode(citizens[1]);
        int two = world.GetGatherNode(citizens[2]);
        Assert.NotEqual(one, two);
        Assert.True(one == firstPlot || two == firstPlot);
        Assert.True(world.IsNodeFull(firstPlot));

        int food = world.GetStockpile(1, ResourceKind.Food);
        for (int i = 0; i < 400; i++)
        {
            world.Step();
        }

        Assert.True(world.GetStockpile(1, ResourceKind.Food) > food);
        Assert.True(world.GetNodeAmount(firstPlot) < 30);
    }

    [Fact]
    public void AnotherPlayersCitizensMayNotWorkTheFarm()
    {
        SimWorld world = World(400, out int[] citizens);
        BuildGranary(world, citizens[0]);
        int stranger = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(30, 30), Fix64.FromInt(3));
        world.MakeGatherer(stranger, 10, 4);
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Gather, new[] { stranger }, default, world.FarmPlots[0].Node));
        for (int i = 0; i < 40; i++)
        {
            world.Step();
        }

        Assert.Equal(-1, world.GetGatherNode(stranger));
    }

    [Fact]
    public void PlotsGoOnAllEightSidesButNotOnBlockedGround()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        walkable[(20 * 40) + 25] = false; // under the east plot
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.DefineBuildingType(new BuildingType(Granary, 1000, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 0, 0, 0, 0, 20, 1, 1, false));
        Fix64 d = Fix64.FromInt(4);
        var offsets = new[]
        {
            new FixVector2(d, Fix64.Zero), new FixVector2(Fix64.Zero, d), new FixVector2(-d, Fix64.Zero), new FixVector2(Fix64.Zero, -d),
            new FixVector2(d, d), new FixVector2(-d, d), new FixVector2(-d, -d), new FixVector2(d, -d),
        };
        var types = new[] { 1601, 1602, 1603, 1604, 1601, 1602, 1603, 1604 };
        world.DefineFarms(new FarmLayout(Granary, types, offsets, Fix64.FromRatio(3, 2), 30, 50, Fix64.FromRatio(3, 2)));
        int citizen = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(6, 6), Fix64.FromInt(3));
        world.MakeGatherer(citizen, 10, 4);

        Assert.False(world.CanPlantPlotAt(Granary, NavGrid.CellCenter(24, 20)));
        Assert.True(world.CanPlantPlotAt(Granary, NavGrid.CellCenter(24, 24)));

        BuildGranary(world, citizen);
        Assert.Equal(7, world.FarmPlots.Count);
        Assert.DoesNotContain(world.FarmPlots, plot => plot.Slot == 0);
    }

    [Fact]
    public void A_new_plot_is_built_by_its_first_farmer_before_anything_is_harvested()
    {
        SimWorld world = World(400, out int[] citizens);
        BuildGranary(world, citizens[0]);
        int plot = world.FarmPlots[0].Node;
        Assert.Equal(0, world.GetPlotBuildPermille(plot));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { citizens[1] }, default, plot));
        for (int i = 0; i < 400 && world.GetPlotBuildPermille(plot) < 1000; i++)
        {
            Assert.Equal(30, world.GetNodeAmount(plot));
            world.Step();
        }

        Assert.Equal(1000, world.GetPlotBuildPermille(plot));
        for (int i = 0; i < 200; i++)
        {
            world.Step();
        }

        Assert.True(world.GetNodeAmount(plot) < 30);
    }

    [Fact]
    public void The_builders_of_a_granary_go_on_to_lay_out_its_plots()
    {
        SimWorld world = World(400, out int[] citizens);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { citizens[0], citizens[1] }, NavGrid.CellCenter(20, 20), Granary));
        world.Step();
        int granary = world.UnitCount - 1;
        for (int i = 0; i < 600 && world.IsUnderConstruction(granary); i++)
        {
            world.Step();
        }

        world.Step();
        int one = world.GetGatherNode(citizens[0]);
        int two = world.GetGatherNode(citizens[1]);
        Assert.True(world.IsFarmPlot(one));
        Assert.True(world.IsFarmPlot(two));
        Assert.NotEqual(one, two);
    }
}
