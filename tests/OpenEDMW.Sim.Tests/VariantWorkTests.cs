using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>
/// The variant's work-time factors (dbgamevariant +260..+272) and the way the game's program counts
/// a producing building's work (a step of 67 ms at a time, the unit made on the step after 0).
/// </summary>
public class VariantWorkTests
{
    private const int Shaft = 1511;
    private const int Warehouse = 1558;
    private const int Gate = 270;
    private const int Soldier = 835;
    private const int Second = SimWorld.TicksPerSecond;

    private static SimWorld World(GameVariant variant, out int gold)
    {
        var land = new bool[32 * 32];
        Array.Fill(land, true);
        var world = new SimWorld(new NavGrid(32, 32, land));
        world.ApplyRules(new MatchRules(Variant: variant), 2);
        gold = world.AddResourceNode(ResourceKind.Gold, new FixVector2(Fix64.FromInt(16), Fix64.FromInt(16)), Fix64.FromRatio(5, 2), 3000);
        foreach (int type in new[] { Shaft, Warehouse, Gate })
        {
            world.DefineBuildingType(new BuildingType(type, 1700, Fix64.One, Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        }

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
    public void Empire_Builder_stretches_each_resources_work_time_and_Action_keeps_the_tables()
    {
        SimWorld builder = World(GameVariant.EmpireBuilder, out _);
        Assert.Equal(250, builder.VariantWorkPercent(ResourceKind.Food));
        Assert.Equal(250, builder.VariantWorkPercent(ResourceKind.Wood));
        Assert.Equal(190, builder.VariantWorkPercent(ResourceKind.Stone));
        Assert.Equal(200, builder.VariantWorkPercent(ResourceKind.Gold));

        SimWorld action = World(GameVariant.Action, out _);
        foreach (ResourceKind kind in new[] { ResourceKind.Food, ResourceKind.Wood, ResourceKind.Stone, ResourceKind.Gold })
        {
            Assert.Equal(100, action.VariantWorkPercent(kind));
        }
    }

    [Fact]
    public void A_producing_building_takes_its_whole_steps_plus_one_for_each_unit()
    {
        SimWorld action = World(GameVariant.Action, out _);
        // A mine shaft's 872 ms of gold: 14 steps of 67 ms to run out, one more to make it; ten
        // units take 150 steps of the original's 15 a second, ten seconds.
        Assert.Equal(10 * Second, action.BuildingWorkTicks(872, ResourceKind.Gold, 10));
        // The Brandenburg Gate's 100 ms: 3 steps a unit, 10 gold every 2 s.
        Assert.Equal(2 * Second, action.BuildingWorkTicks(100, ResourceKind.Gold, 10));
        // The food warehouse's 1430 ms: 23 steps a unit, 10 food every 15.3 s.
        Assert.Equal(307, action.BuildingWorkTicks(1430, ResourceKind.Food, 10));

        SimWorld builder = World(GameVariant.EmpireBuilder, out _);
        // Twice the gold time (1744 ms): 28 steps a unit, 18.7 s for ten.
        Assert.Equal(373, builder.BuildingWorkTicks(872, ResourceKind.Gold, 10));
        // 2.5 times the food time (3575 ms): 55 steps a unit, 36.7 s for ten.
        Assert.Equal(733, builder.BuildingWorkTicks(1430, ResourceKind.Food, 10));
    }

    [Fact]
    public void A_mine_shaft_with_work_times_hands_in_ten_at_the_original_pace()
    {
        SimWorld action = World(GameVariant.Action, out int gold);
        action.DefineMineShaftWork(Shaft, 10, 872, 1250);
        action.SpawnUnit(1, Shaft, new FixVector2(Fix64.FromInt(17), Fix64.FromInt(16)), Fix64.One);
        int before = action.GetNodeAmount(gold);
        Run(action, 20 * Second);
        Assert.Equal(before - 20, action.GetNodeAmount(gold));

        SimWorld builder = World(GameVariant.EmpireBuilder, out int slowGold);
        builder.DefineMineShaftWork(Shaft, 10, 872, 1250);
        builder.SpawnUnit(1, Shaft, new FixVector2(Fix64.FromInt(17), Fix64.FromInt(16)), Fix64.One);
        int full = builder.GetNodeAmount(slowGold);
        Run(builder, 20 * Second);
        Assert.Equal(full - 10, builder.GetNodeAmount(slowGold));
    }

    [Fact]
    public void The_food_warehouse_and_the_Gate_pay_by_their_work_times()
    {
        SimWorld world = World(GameVariant.Action, out _);
        world.DefineIncome(new BuildingIncome(Warehouse, ResourceKind.Food, 10, 10 * Second, 1430));
        world.DefineIncome(new BuildingIncome(Gate, ResourceKind.Gold, 10, SimWorld.WonderGoldTicks, 100));
        world.DefineWonderPower(Gate, WonderKind.BrandenburgGate);
        world.SpawnUnit(1, Warehouse, NavGrid.CellCenter(4, 4), Fix64.Zero);
        world.SpawnUnit(1, Gate, NavGrid.CellCenter(8, 4), Fix64.Zero, new UnitStats(2000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        long food = world.GetStockpile(1, ResourceKind.Food);
        long goldBefore = world.GetStockpile(1, ResourceKind.Gold);
        Run(world, 31 * Second);

        // 307 ticks a lot: two lots of food in 31 s. The gate's 40 ticks a lot, and nothing more
        // from the wonder's own every-3-seconds payment: 15 lots of gold.
        Assert.Equal(food + 20, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(goldBefore + 150, world.GetStockpile(1, ResourceKind.Gold));
    }
}
