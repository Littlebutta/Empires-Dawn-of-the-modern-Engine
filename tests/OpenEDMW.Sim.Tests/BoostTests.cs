using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class BoostTests
{
    private const int University = 1585;
    private const int Barracks = 811;
    private const int Soldier = 835;
    private const int Tank = 777;
    private const int Plane = 849;
    private const int Cannon = 900;
    private const int MineShaft = 1511;
    private const int Tech = 2668;
    private const int Humans = 330;
    private const int Vehicles = 362;
    private const int Camps = 384;
    private const int Second = SimWorld.TicksPerSecond;

    private static readonly UnitStats Rifle = new(200, 20, Fix64.FromInt(4), Fix64.FromInt(6), Second);

    private static SimWorld World(out int university, out int barracks)
    {
        var land = new bool[48 * 48];
        Array.Fill(land, true);
        var world = new SimWorld(new NavGrid(48, 48, land));
        world.SetEpoch(1, 9);
        world.SetEpoch(2, 9);
        foreach (ResourceKind kind in new[] { ResourceKind.Wood, ResourceKind.Food, ResourceKind.Gold })
        {
            world.AddToStockpile(1, kind, 5000);
            world.AddToStockpile(2, kind, 5000);
        }

        world.DefineBoostScope(Humans, new[] { Soldier });
        world.DefineBoostScope(Vehicles, new[] { Tank, Plane });
        world.DefineBoostScope(Camps, new[] { MineShaft });
        world.DefineUnitType(new UnitType(Soldier, Rifle, Fix64.FromInt(2), 0, 0, Barracks, 0, 0, 50, 0, 10 * Second));
        world.DefineUnitType(new UnitType(Tank, Rifle with { HitPoints = 1000 }, Fix64.FromInt(3), 0, 0, Barracks, 100, 0, 0, 200, 20 * Second));
        university = world.SpawnUnit(1, University, NavGrid.CellCenter(10, 10), Fix64.Zero);
        barracks = world.SpawnUnit(1, Barracks, NavGrid.CellCenter(20, 10), Fix64.Zero);
        return world;
    }

    private static void Learn(SimWorld world, int university, params ResearchBoost[] boosts)
    {
        world.DefineResearch(new ResearchType(Tech, new[] { University }, 9, 9, 0, 0, 0, 100, 10)
        {
            Effect = new ResearchEffect(ResearchEffectKind.Boosts, 0, 0),
            Boosts = boosts,
        });
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { university }, default, Tech));
        Run(world, 15);
        Assert.True(world.HasResearched(1, Tech));
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void Antibiotics_strengthens_the_people_who_stand_and_those_trained_later_but_no_tank_and_no_enemy()
    {
        SimWorld world = World(out int university, out int barracks);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(12, 20), Fix64.One, Rifle);
        int tank = world.SpawnUnit(1, Tank, NavGrid.CellCenter(14, 20), Fix64.One, Rifle with { HitPoints = 1000 });
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(40, 40), Fix64.One, Rifle);
        world.SetHitPoints(soldier, 100);

        Learn(world, university, new ResearchBoost(BoostKind.HitPoints, 20, Humans));
        Assert.Equal(240, world.GetMaxHitPoints(soldier));
        Assert.Equal(120, world.GetHitPoints(soldier));
        Assert.Equal(1000, world.GetMaxHitPoints(tank));
        Assert.Equal(200, world.GetMaxHitPoints(enemy));

        int before = world.UnitCount;
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { barracks }, FixVector2.Zero, Soldier));
        Run(world, 11 * Second);
        Assert.Equal(before + 1, world.UnitCount);
        Assert.Equal(240, world.GetMaxHitPoints(before));
    }

    [Fact]
    public void Physical_Education_adds_to_blows_and_to_the_pace_of_those_it_is_for()
    {
        SimWorld world = World(out int university, out _);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(12, 20), Fix64.FromInt(2), Rifle);
        int tank = world.SpawnUnit(1, Tank, NavGrid.CellCenter(12, 24), Fix64.FromInt(2), Rifle);
        Learn(world, university, new ResearchBoost(BoostKind.Attack, 50, Humans), new ResearchBoost(BoostKind.Speed, 50, Humans));
        Assert.Equal(30, world.GetAttackDamage(soldier));
        Assert.Equal(20, world.GetAttackDamage(tank));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { soldier }, NavGrid.CellCenter(40, 20)));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { tank }, NavGrid.CellCenter(40, 24)));
        Run(world, 4 * Second);
        Fix64 walked = world.GetPosition(soldier).X - Fix64.FromRatio(25, 2);
        Fix64 drove = world.GetPosition(tank).X - Fix64.FromRatio(25, 2);
        Assert.True(walked > drove * Fix64.FromRatio(14, 10) && walked < drove * Fix64.FromRatio(16, 10), $"{walked} against {drove}");
    }

    [Fact]
    public void Secret_Police_lets_every_unit_and_building_see_farther()
    {
        SimWorld world = World(out int university, out _);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(12, 20), Fix64.One, Rifle);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(40, 40), Fix64.One, Rifle);
        Fix64 before = world.GetSight(soldier);
        Learn(world, university, new ResearchBoost(BoostKind.Sight, 25));
        Assert.Equal(before * Fix64.FromRatio(125, 100), world.GetSight(soldier));
        Assert.Equal(before, world.GetSight(enemy));
    }

    [Fact]
    public void Lorraine_Iron_cheapens_vehicles_and_the_Steamroller_trains_its_men_in_a_moment()
    {
        SimWorld world = World(out int university, out int barracks);
        Assert.Equal((100, 0, 0, 200), world.GetTrainCost(1, Tank));
        Assert.Equal(10 * Second, world.GetTrainTicks(1, Soldier));
        Learn(world, university, new ResearchBoost(BoostKind.Price, 80, Vehicles), new ResearchBoost(BoostKind.TrainTime, 10, Humans));
        Assert.Equal((80, 0, 0, 160), world.GetTrainCost(1, Tank));
        Assert.Equal((0, 0, 50, 0), world.GetTrainCost(1, Soldier));
        Assert.Equal((100, 0, 0, 200), world.GetTrainCost(2, Tank));
        Assert.Equal(Second, world.GetTrainTicks(1, Soldier));
        Assert.Equal(20 * Second, world.GetTrainTicks(1, Tank));

        int wood = world.GetStockpile(1, ResourceKind.Wood);
        int before = world.UnitCount;
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { barracks }, FixVector2.Zero, Soldier));
        Run(world, Second + 3);
        Assert.Equal(before + 1, world.UnitCount);

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { barracks }, FixVector2.Zero, Tank));
        Run(world, 2);
        Assert.Equal(wood - 80, world.GetStockpile(1, ResourceKind.Wood));
    }

    [Fact]
    public void USO_brings_Power_back_faster()
    {
        SimWorld world = World(out int university, out _);
        world.DefineUnitPower(Soldier, 100, Fix64.One);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(12, 20), Fix64.One, Rifle);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(40, 40), Fix64.One, Rifle);
        Learn(world, university, new ResearchBoost(BoostKind.PowerRecharge, 100));
        world.DrainUnitPower(soldier);
        world.DrainUnitPower(enemy);
        Run(world, 20 * Second);
        Assert.InRange(world.GetUnitPower(soldier), 39, 41);
        Assert.InRange(world.GetUnitPower(enemy), 19, 21);
    }

    [Fact]
    public void TNT_widens_the_burst_of_a_shell()
    {
        SimWorld world = World(out int university, out _);
        world.DefineWeaponLookup(type => type == Cannon ? new WeaponInfo(0, -1, Fix64.FromInt(2), 50) : null);
        var gun = new UnitStats(300, 100, Fix64.FromInt(8), Fix64.FromInt(9), 2 * Second, 0, Fix64.One, 77);
        var quiet = new UnitStats(400, 0, Fix64.One, Fix64.FromInt(3), 20);
        int cannon = world.SpawnUnit(1, Cannon, NavGrid.CellCenter(10, 30), Fix64.One, gun);
        FixVector2 place = NavGrid.CellCenter(16, 30);
        // Two and a half tiles from where the shells land: out of a burst of 2, inside one of 3.
        int near = world.SpawnUnit(2, Soldier, new FixVector2(place.X, place.Y + Fix64.FromRatio(5, 2)), Fix64.Zero, quiet);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AttackGround, new[] { cannon }, place));
        Run(world, 6 * Second);
        Assert.Equal(400, world.GetHitPoints(near));

        Learn(world, university, new ResearchBoost(BoostKind.BlastRadius, 50));
        Run(world, 6 * Second);
        Assert.True(world.GetHitPoints(near) < 400);
    }

    [Fact]
    public void A_mine_shaft_works_for_any_owner_and_faster_on_gold_after_Hydrometallurgy()
    {
        SimWorld world = World(out int university, out _);
        world.DefineMiningCampType(MineShaft, 10, 5 * Second, 5 * Second);
        world.DefineBuildingType(new BuildingType(MineShaft, 1700, Fix64.One, Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        int gold = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(30, 30), Fix64.One, 3600);
        world.SpawnUnit(1, MineShaft, NavGrid.CellCenter(31, 30), Fix64.One);
        Assert.Equal(CivPowers.None, world.GetCivPowers(1));
        Run(world, 20 * Second);
        Assert.Equal(3600 - 40, world.GetNodeAmount(gold));

        Learn(world, university, new ResearchBoost(BoostKind.CampGold, 25, Camps));
        int left = world.GetNodeAmount(gold);
        Run(world, 20 * Second);
        Assert.Equal(left - 50, world.GetNodeAmount(gold));
    }

    [Fact]
    public void Enlistment_cuts_the_militias_price_and_two_such_technologies_add_up()
    {
        SimWorld world = World(out int university, out _);
        Assert.Equal(100, world.GetBoost(1, BoostKind.MilitiaPrice, -1));
        Learn(world, university, new ResearchBoost(BoostKind.MilitiaPrice, 50), new ResearchBoost(BoostKind.MilitiaPrice, 50));
        Assert.Equal(25, world.GetBoost(1, BoostKind.MilitiaPrice, -1));
        Assert.Equal(100, world.GetBoost(2, BoostKind.MilitiaPrice, -1));
        // A group nobody named holds no type.
        Assert.False(world.IsInBoostScope(999, Soldier));
        Assert.True(world.IsInBoostScope(0, Soldier));
    }
}
