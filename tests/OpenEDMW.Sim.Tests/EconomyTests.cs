using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class EconomyTests
{
    private static (SimWorld World, int Worker, int Tree, int Mine) Field()
    {
        var walkable = new bool[20 * 5];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(20, 5, walkable));
        int worker = world.SpawnUnit(1, 9, NavGrid.CellCenter(5, 2), Fix64.FromInt(4));
        world.MakeGatherer(worker, 30, 20);
        Fix64 reach = Fix64.FromRatio(8, 5);
        int tree = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(6, 2), reach, 500);
        int mine = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(6, 4), reach, 3600);
        world.AddDropSite(1, NavGrid.CellCenter(2, 2), Fix64.FromInt(2));
        return (world, worker, tree, mine);
    }

    private static int GatheredIn(SimWorld world, int worker, int node, int seconds)
    {
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { worker }, FixVector2.Zero, node));
        int before = world.GetNodeAmount(node);
        for (int tick = 0; tick < seconds * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        return before - world.GetNodeAmount(node);
    }

    [Fact]
    public void Work_times_set_how_fast_each_resource_is_gathered()
    {
        (SimWorld world, int worker, int tree, _) = Field();
        world.ApplyRules(new MatchRules(Variant: GameVariant.Action), 2);

        // The English citizen's times: 2.7 s a unit of wood, 2.55 s of gold.
        world.DefineWorkTimes(9, new[] { 2700, 2550, 4000, 2550, 2065, 1850, 1500 });
        Assert.Equal(2700, world.GetWorkMilliseconds(worker, tree));

        // Twenty seconds at the tree in an Action game: a few seconds' walk, then one unit every 2.7 s.
        int wood = GatheredIn(world, worker, tree, 20);
        Assert.InRange(wood, 5, 7);
    }

    [Fact]
    public void Empire_Builder_gathers_at_the_table_time_times_the_variants_factor()
    {
        (SimWorld world, int worker, int tree, _) = Field();
        world.ApplyRules(new MatchRules(Variant: GameVariant.EmpireBuilder), 2);
        world.DefineWorkTimes(9, new[] { 2700, 2550, 4000, 2550, 2065, 1850, 1500 });
        Assert.Equal(2700, world.GetWorkMilliseconds(worker, tree));

        // 2.5 times as long for wood: one unit every 6.75 s after the walk.
        int wood = GatheredIn(world, worker, tree, 20);
        Assert.InRange(wood, 2, 3);
    }

    [Fact]
    public void Types_without_work_times_use_their_own_ticks_per_resource()
    {
        (SimWorld world, int worker, _, int mine) = Field();
        world.ApplyRules(new MatchRules(Variant: GameVariant.Action), 2);
        Assert.Equal(20 * SimWorld.MillisecondsPerTick, world.GetWorkMilliseconds(worker, mine));
        int gold = GatheredIn(world, worker, mine, 20);
        Assert.InRange(gold, 15, 20);
    }
}
