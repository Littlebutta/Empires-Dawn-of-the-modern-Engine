using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class TechnologyTests
{
    private const int TownCenter = 1078;
    private const int Armory = 1575;
    private const int Citizen = 833;
    private const int Knight = 900;
    private const int WoodRate = 2311;
    private const int HitPointsInnovation = 3024;
    private const int CostInnovation = 2326;

    private static SimWorld World(out int townCenter, out int armory)
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.SetEpoch(1, 5);
        world.AddToStockpile(1, ResourceKind.Food, 2000);
        world.AddToStockpile(1, ResourceKind.Gold, 2000);
        world.DefineResearch(new ResearchType(WoodRate, new[] { TownCenter }, 5, 5, 0, 0, 200, 0, 10) { Effect = new ResearchEffect(ResearchEffectKind.GatherRate, (int)GatherGroup.Wood, 100) });
        world.DefineResearch(new ResearchType(HitPointsInnovation, new[] { Armory }, 5, 5, 0, 0, 0, 200, 10) { Effect = new ResearchEffect(ResearchEffectKind.Innovation, (int)InnovationKind.HitPoints, 50) });
        world.DefineResearch(new ResearchType(CostInnovation, new[] { Armory }, 5, 5, 0, 0, 0, 300, 10) { Effect = new ResearchEffect(ResearchEffectKind.Innovation, (int)InnovationKind.CostReduction, 50) });
        world.DefineResearch(new ResearchType(1682, new[] { TownCenter }, 5, 6, 0, 0, 100, 100, 30));
        world.DefineUnitType(new UnitType(Knight, new UnitStats(100, 10, Fix64.One, Fix64.FromInt(5), 20), Fix64.FromInt(2), 0, 0, TownCenter, 0, 0, 40, 20, 5));
        townCenter = world.SpawnUnit(1, TownCenter, NavGrid.CellCenter(10, 10), Fix64.Zero);
        armory = world.SpawnUnit(1, Armory, NavGrid.CellCenter(20, 10), Fix64.Zero);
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
    public void AGatherTechnologyRunsBesideAnAdvanceOnceAndSpeedsUpItsGatherers()
    {
        SimWorld world = World(out int townCenter, out _);
        int tree = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(12, 12), Fix64.FromInt(2), 1000);
        int cutter = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(11, 13), Fix64.FromInt(3));
        world.MakeGatherer(cutter, 1000, 10);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Gather, new[] { cutter }, default, tree));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { townCenter }, default, 1682));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { townCenter }, default, WoodRate));
        world.Step();
        Assert.True(world.IsResearching(1, WoodRate));

        Run(world, 199);
        int before = 1000 - world.GetNodeAmount(tree);
        Assert.Equal(6, world.GetEpoch(1));
        Assert.True(world.HasResearched(1, WoodRate));
        Assert.Equal(100, world.GetGatherBonus(1, GatherGroup.Wood));

        // 500 ms a unit, 2.5 times as long in Empire Builder, then twice as fast: 16 in ten seconds.
        Run(world, 200);
        int after = 1000 - world.GetNodeAmount(tree) - before;
        Assert.InRange(after, 15, 17);

        // A finished technology cannot be ordered again.
        world.SetEpoch(1, 5);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { townCenter }, default, WoodRate));
        world.Step();
        Assert.False(world.IsResearching(1, WoodRate));
    }

    [Fact]
    public void Empire_builder_gives_two_innovations_for_one_purchase()
    {
        // "All Technologies are researched 2 for the price of 1" (the variant table's +308).
        SimWorld world = World(out _, out int armory);
        world.ApplyRules(new MatchRules(Variant: GameVariant.EmpireBuilder), 1);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { armory }, default, HitPointsInnovation));
        Run(world, 12);
        Assert.Equal(2, world.GetInnovationsHeld(1, HitPointsInnovation));
    }

    [Fact]
    public void AnInnovationGoesToOneUnitTypeAndItsLaterRecruits()
    {
        SimWorld world = World(out int townCenter, out int armory);

        // One innovation a purchase, as in Action (Empire Builder gives two).
        world.ApplyRules(new MatchRules(Variant: GameVariant.Action), 1);
        int first = world.SpawnUnit(1, Knight, NavGrid.CellCenter(5, 5), Fix64.FromInt(2), new UnitStats(100, 10, Fix64.One, Fix64.FromInt(5), 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { armory }, default, HitPointsInnovation));
        Run(world, 12);
        Assert.Equal(1, world.GetInnovationsHeld(1, HitPointsInnovation));

        // While it is held it cannot be bought again.
        Assert.True(world.HasResearched(1, HitPointsInnovation));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { armory }, default, HitPointsInnovation));
        Run(world, 12);
        Assert.Equal(1, world.GetInnovationsHeld(1, HitPointsInnovation));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.GiveInnovation, new[] { first }, default, HitPointsInnovation));
        world.Step();
        Assert.False(world.HasResearched(1, HitPointsInnovation));
        Assert.Equal(150, world.GetMaxHitPoints(first));
        Assert.Equal(150, world.GetHitPoints(first));
        Assert.Equal(0, world.GetInnovationsHeld(1, HitPointsInnovation));
        Assert.Equal(InnovationKind.HitPoints, world.GetInnovation(1, Knight));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { townCenter }, default, Knight));
        Run(world, 10);
        int recruit = world.UnitCount - 1;
        Assert.Equal(Knight, world.GetTypeId(recruit));
        Assert.Equal(150, world.GetMaxHitPoints(recruit));

        // A type takes one innovation only.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { armory }, default, CostInnovation));
        Run(world, 12);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.GiveInnovation, new[] { first }, default, CostInnovation));
        world.Step();
        Assert.Equal(1, world.GetInnovationsHeld(1, CostInnovation));
        Assert.Equal((0, 0, 40, 20), world.GetTrainCost(1, Knight));
    }

    [Fact]
    public void An_innovation_and_a_technology_go_with_a_unit_into_its_other_mode()
    {
        const int Gun = 1322;
        const int SetUpGun = 1323;
        const int Drill = 2668;
        SimWorld world = World(out _, out int armory);
        var limbered = new UnitStats(80, 4, Fix64.FromInt(4), Fix64.FromInt(8), 20);
        world.DefineUnitType(new UnitType(Gun, limbered, Fix64.FromInt(2), 0, 0, 0, 0, 0, 0, 0, 1));
        world.DefineUnitType(new UnitType(SetUpGun, new UnitStats(160, 10, Fix64.FromInt(6), Fix64.FromInt(9), 10), Fix64.Zero, 0, 0, 0, 0, 0, 0, 0, 1));
        world.DefineModeChange(Gun, SetUpGun);
        world.DefineModeChange(SetUpGun, Gun);
        world.DefineResearch(new ResearchType(Drill, new[] { Armory }, 5, 5, 0, 0, 0, 100, 10)
        {
            Effect = new ResearchEffect(ResearchEffectKind.Boosts, 0, 0),
            Boosts = new[] { new ResearchBoost(BoostKind.Attack, 50) },
        });
        int gun = world.SpawnUnit(1, Gun, NavGrid.CellCenter(10, 20), Fix64.FromInt(2), limbered);

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { armory }, default, HitPointsInnovation));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { armory }, default, Drill));
        Run(world, 30);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.GiveInnovation, new[] { gun }, default, HitPointsInnovation));
        world.Step();
        Assert.Equal(120, world.GetMaxHitPoints(gun));
        Assert.Equal(InnovationKind.HitPoints, world.GetInnovation(1, SetUpGun));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.ChangeMode, new[] { gun }, FixVector2.Zero));
        world.Step();
        Assert.Equal(SetUpGun, world.GetTypeId(gun));
        // 160 and 10 by the table; half as much again of each from the innovation and the technology.
        Assert.Equal(240, world.GetMaxHitPoints(gun));
        Assert.Equal(240, world.GetHitPoints(gun));
        Assert.Equal(15, world.GetAttackDamage(gun));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.ChangeMode, new[] { gun }, FixVector2.Zero));
        world.Step();
        Assert.Equal(Gun, world.GetTypeId(gun));
        Assert.Equal(120, world.GetMaxHitPoints(gun));
        Assert.Equal(6, world.GetAttackDamage(gun));
    }
}

public class UpgradeTests
{
    [Fact]
    public void AnUpgradeTurnsTheLineIntoTheNextAndSwapsWhatCanBeTrained()
    {
        const int Barracks = 881, Infantryman = 893, Infantryman2 = 894, Upgrade = 1680;
        var walkable = new bool[24 * 24];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(24, 24, walkable));
        world.SetEpoch(1, 6);
        world.AddToStockpile(1, ResourceKind.Gold, 500);
        world.AddToStockpile(1, ResourceKind.Food, 500);
        world.DefineUnitType(new UnitType(Infantryman, new UnitStats(100, 10, Fix64.One, Fix64.FromInt(5), 20), Fix64.FromInt(2), 0, 0, Barracks, 0, 0, 50, 30, 5));
        world.DefineUnitType(new UnitType(Infantryman2, new UnitStats(140, 14, Fix64.One, Fix64.FromInt(5), 20), Fix64.FromInt(2), 0, 0, Barracks, 0, 0, 45, 35, 5));
        world.DefineResearch(new ResearchType(Upgrade, new[] { Barracks }, 6, 6, 0, 0, 0, 20, 10, new Dictionary<int, int> { [Infantryman] = Infantryman2 })
        {
            Effect = new ResearchEffect(ResearchEffectKind.Upgrade, 0, 0),
            Unlocks = new[] { Infantryman2 },
        });
        int barracks = world.SpawnUnit(1, Barracks, NavGrid.CellCenter(10, 10), Fix64.Zero);
        int soldier = world.SpawnUnit(1, Infantryman, NavGrid.CellCenter(4, 4), Fix64.FromInt(2), new UnitStats(100, 10, Fix64.One, Fix64.FromInt(5), 20));
        Assert.True(world.IsTypeAvailable(1, Infantryman));
        Assert.False(world.IsTypeAvailable(1, Infantryman2));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Research, new[] { barracks }, default, Upgrade));
        for (int i = 0; i < 12; i++)
        {
            world.Step();
        }

        Assert.Equal(Infantryman2, world.GetTypeId(soldier));
        Assert.Equal(140, world.GetMaxHitPoints(soldier));
        Assert.False(world.IsTypeAvailable(1, Infantryman));
        Assert.True(world.IsTypeAvailable(1, Infantryman2));
        Assert.False(world.IsTypeAvailable(2, Infantryman2));
    }
}
