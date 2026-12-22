using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class ProjectTests
{
    private const int University = 1584;
    private const int TownCenter = 1078;
    private const int Soldier = 900;
    private const int Lightning = 4001;
    private const int Embargo = 4002;
    private const int KiHap = 4003;
    private const int Ballistics = 4004;
    private const int HalfPrice = 4005;
    private const int Strength = 4006;
    private const int Infiltration = 4007;
    private const int Spying = 4008;
    private const int Heroism = 4009;
    private const int Forest = 4010;
    private static readonly UnitStats SoldierStats = new(100, 10, Fix64.One, Fix64.FromInt(5), 20);

    private static SimWorld World(out int university)
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.SetEpoch(1, 5);
        world.SetEpoch(2, 5);

        // Action stores one use a purchase; Empire Builder two.
        world.ApplyRules(new MatchRules(Variant: GameVariant.Action), 2);
        world.AddToStockpile(1, ResourceKind.Food, 5000);
        world.AddToStockpile(1, ResourceKind.Gold, 5000);
        world.AddToStockpile(2, ResourceKind.Food, 5000);
        world.AddToStockpile(2, ResourceKind.Gold, 5000);
        void Project(int id, ProjectKind kind) =>
            world.DefineResearch(new ResearchType(id, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.Project, (int)kind, 0) });
        Project(Lightning, ProjectKind.Lightning);
        Project(Embargo, ProjectKind.Embargo);
        Project(KiHap, ProjectKind.KiHap);
        Project(Infiltration, ProjectKind.Infiltration);
        Project(Spying, ProjectKind.UnitEspionage);
        Project(Heroism, ProjectKind.Heroism);
        Project(Forest, ProjectKind.NewForest);
        world.DefineResearch(new ResearchType(Ballistics, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.Ballistics, 0, 0) });
        world.DefineResearch(new ResearchType(HalfPrice, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.HalfPriceResearch, 0, 0) });
        world.DefineResearch(new ResearchType(Strength, new[] { University }, 5, 5, 0, 0, 0, 400, 10) { Effect = new ResearchEffect(ResearchEffectKind.BuildingStrength, 0, 50) });
        world.DefineUnitType(new UnitType(Soldier, SoldierStats, Fix64.FromInt(2), 0, 0, TownCenter, 0, 0, 40, 20, 50));
        university = world.SpawnUnit(1, University, NavGrid.CellCenter(5, 5), Fix64.Zero);
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    private static void Research(SimWorld world, int university, int id)
    {
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { university }, default, id));
        Run(world, 12);
    }

    [Fact]
    public void AProjectIsStoredAndUsedOnceOnTheChosenPlace()
    {
        SimWorld world = World(out int university);
        int near = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(30, 30), Fix64.FromInt(2), SoldierStats);
        int far = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(20, 30), Fix64.FromInt(2), SoldierStats);
        Research(world, university, Lightning);
        Assert.Equal(1, world.GetInnovationsHeld(1, Lightning));

        // Bought once, as in the original: a second purchase is refused.
        Assert.True(world.HasResearched(1, Lightning));
        Research(world, university, Lightning);
        Assert.Equal(1, world.GetInnovationsHeld(1, Lightning));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(30, 30), Lightning));
        world.Step();
        Assert.False(world.IsAlive(near));
        Assert.True(world.IsAlive(far));
        Assert.Equal(0, world.GetInnovationsHeld(1, Lightning));

        // The view learns who used what, where, when, and the research it was bought as (its
        // name for the "has employed" notice every player sees).
        SimWorld.ProjectUse use = Assert.Single(world.ProjectsUsed);
        Assert.Equal((1, ProjectKind.Lightning, NavGrid.CellCenter(30, 30), Lightning), (use.Player, use.Kind, use.At, use.Research));

        // Used up: a second strike does nothing.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(20, 30), Lightning));
        world.Step();
        Assert.True(world.IsAlive(far));
    }

    [Fact]
    public void Some_projects_give_several_uses_for_one_purchase()
    {
        SimWorld world = World(out int university);
        const int Panic = 9100;
        world.DefineResearch(new ResearchType(Panic, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.Project, (int)ProjectKind.Lightning, 3) });
        Research(world, university, Panic);
        Assert.Equal(3, world.GetInnovationsHeld(1, Panic));
    }

    [Fact]
    public void Empire_builder_gives_two_for_the_price_of_one()
    {
        // The variant table's +308 doubles what a purchase stores (0x67371c via 0x672e8c).
        SimWorld world = World(out int university);
        world.ApplyRules(new MatchRules(Variant: GameVariant.EmpireBuilder), 2);
        const int Panic = 9100;
        world.DefineResearch(new ResearchType(Panic, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.Project, (int)ProjectKind.Lightning, 3) });
        Research(world, university, Lightning);
        Research(world, university, Panic);
        Assert.Equal(2, world.GetInnovationsHeld(1, Lightning));
        Assert.Equal(6, world.GetInnovationsHeld(1, Panic));
    }

    [Fact]
    public void AnEmbargoHoldsEnemyTrainingAndKiHapMakesEnemiesTakeMore()
    {
        SimWorld world = World(out int university);
        int enemyCentre = world.SpawnUnit(2, TownCenter, NavGrid.CellCenter(30, 30), Fix64.Zero);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(10, 30), Fix64.FromInt(2), SoldierStats);
        Research(world, university, Embargo);
        Research(world, university, KiHap);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), default, Embargo));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Train, new[] { enemyCentre }, default, Soldier));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(10, 30), KiHap));
        world.Step();
        Assert.True(world.IsEmbargoed(2));
        Assert.True(world.IsVulnerable(enemy));

        int units = world.UnitCount;
        Run(world, 100);
        Assert.Equal(units, world.UnitCount);
        Run(world, SimWorld.EffectTicks * 2);
        Assert.True(world.UnitCount > units);
        Assert.False(world.IsVulnerable(enemy));
    }

    [Fact]
    public void Projects_last_and_reach_as_far_as_their_row_of_the_ability_table_says()
    {
        SimWorld world = World(out int university);
        const int Hurricane = 9101;
        const int LongKiHap = 9102;

        // The Hurricane's row: 45 seconds over 10 tiles (the simulation's own storm is 30 s and 4 tiles).
        world.DefineResearch(new ResearchType(Hurricane, new[] { University }, 5, 5, 0, 0, 0, 100, 10)
        {
            Effect = new ResearchEffect(ResearchEffectKind.Project, (int)ProjectKind.Typhoon, 1) { Ticks = 45 * SimWorld.TicksPerSecond, Radius = Fix64.FromInt(10) },
        });
        world.DefineResearch(new ResearchType(LongKiHap, new[] { University }, 5, 5, 0, 0, 0, 100, 10)
        {
            Effect = new ResearchEffect(ResearchEffectKind.Project, (int)ProjectKind.KiHap, 1) { Ticks = 50 * SimWorld.TicksPerSecond, Radius = Fix64.FromInt(9) },
        });
        var sturdy = new UnitStats(1000, 10, Fix64.One, Fix64.FromInt(5), 20);
        int reached = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(28, 20), Fix64.FromInt(2), sturdy);
        int beyond = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(32, 20), Fix64.FromInt(2), sturdy);
        Research(world, university, Hurricane);
        Research(world, university, LongKiHap);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(20, 20), Hurricane));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(20, 20), LongKiHap));
        world.Step();
        SimWorld.Storm storm = Assert.Single(world.Storms);
        Assert.Equal(Fix64.FromInt(10), storm.Radius);
        Assert.True(world.IsVulnerable(reached));
        Assert.False(world.IsVulnerable(beyond));

        int health = world.GetHitPoints(reached);
        Run(world, 40 * SimWorld.TicksPerSecond);
        Assert.Single(world.Storms);
        Assert.True(world.GetHitPoints(reached) < health);
        Assert.Equal(world.GetMaxHitPoints(beyond), world.GetHitPoints(beyond));
        Assert.True(world.IsVulnerable(reached));
        Run(world, 6 * SimWorld.TicksPerSecond);
        Assert.Empty(world.Storms);
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.False(world.IsVulnerable(reached));
    }

    [Fact]
    public void OneOffTechnologiesHalveResearchAndStrengthenBuildings()
    {
        SimWorld world = World(out int university);
        Research(world, university, Ballistics);
        Assert.True(world.HasBallistics(1));

        Research(world, university, HalfPrice);
        int gold = world.GetStockpile(1, ResourceKind.Gold);
        int max = world.GetMaxHitPoints(university);
        Research(world, university, Strength);
        Assert.Equal(gold - 200, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(max * 3 / 2, world.GetMaxHitPoints(university));
        Assert.Equal(50, world.GetBuildingBonus(1));
    }

    [Fact]
    public void CancellingAQueuedUnitGivesItsPriceBack()
    {
        SimWorld world = World(out _);
        int centre = world.SpawnUnit(1, TownCenter, NavGrid.CellCenter(20, 20), Fix64.Zero);
        int food = world.GetStockpile(1, ResourceKind.Food);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { centre }, default, Soldier));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { centre }, default, Soldier));
        world.Step();
        Assert.Equal(2, world.GetTrainQueueLength(centre));
        Assert.Equal(food - 80, world.GetStockpile(1, ResourceKind.Food));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.CancelQueued, new[] { centre }, default, 1));
        world.Step();
        Assert.Equal(1, world.GetTrainQueueLength(centre));
        Assert.Equal(food - 40, world.GetStockpile(1, ResourceKind.Food));
    }

    [Fact]
    public void A_ministers_report_lifts_the_fog_for_good_and_army_recon_shows_every_enemy_unit()
    {
        SimWorld world = World(out int university);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(30, 30), Fix64.FromInt(2), SoldierStats);
        world.Step();
        Assert.False(world.IsTileVisible(1, 30, 30));
        Assert.False(world.IsUnitVisibleTo(1, enemy));

        Research(world, university, Spying);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), default, Spying));
        world.Step();
        Assert.True(world.IsUnitVisibleTo(1, enemy));
        Assert.False(world.IsTileVisible(1, 30, 30));
        Run(world, SimWorld.ReconTicks + 1);
        Assert.False(world.IsUnitVisibleTo(1, enemy));

        Research(world, university, Infiltration);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(30, 30), Infiltration));
        Run(world, 5);
        Assert.True(world.IsTileVisible(1, 30, 30));
        Assert.True(world.IsUnitVisibleTo(1, enemy));
        Run(world, SimWorld.EffectTicks * 3);
        Assert.True(world.IsTileVisible(1, 30, 30));
        Assert.False(world.IsTileVisible(1, 20, 20));
    }

    [Fact]
    public void Heroes_take_half_damage_and_a_new_forest_grows_trees()
    {
        SimWorld world = World(out int university);
        int hero = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), SoldierStats);
        int plain = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(30, 10), Fix64.FromInt(2), SoldierStats);
        Research(world, university, Heroism);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(10, 10), Heroism));
        world.Step();
        Assert.True(world.IsHeroic(hero));
        Assert.False(world.IsHeroic(plain));

        int nodes = world.ResourceNodeCount;
        Research(world, university, Forest);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), NavGrid.CellCenter(20, 25), Forest));
        world.Step();
        Assert.True(world.PlantedTrees.Count > 8);
        Assert.Equal(nodes + world.PlantedTrees.Count, world.ResourceNodeCount);
        foreach (int tree in world.PlantedTrees)
        {
            Assert.Equal(ResourceKind.Wood, world.GetNodeKind(tree));
            Assert.True(world.GetNodeAmount(tree) > 0);
            FixVector2 at = world.GetNodePosition(tree);
            Assert.False(world.Grid.IsWalkable(at.X.FloorToInt(), at.Y.FloorToInt()));
        }
    }
}
