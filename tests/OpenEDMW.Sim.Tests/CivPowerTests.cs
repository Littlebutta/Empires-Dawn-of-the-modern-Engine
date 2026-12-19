using System.Collections.Generic;
using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CivPowerTests
{
    private const int Citizen = 833;
    private const int TownCenter = 1078;
    private const int Barracks = 1100;
    private const int Fortress = 1101;
    private const int Soldier = 900;
    private const int Cannon = 901;
    private const int Monk = 902;
    private const int University = 1584;
    private const int Buddhism = 4100;
    private static readonly UnitStats SoldierStats = new(100, 10, Fix64.One, Fix64.FromInt(5), 20);
    private static readonly UnitStats CitizenStats = new(25, 2, Fix64.One, Fix64.FromInt(4), 20);
    private static readonly UnitStats CannonStats = new(80, 30, Fix64.FromInt(6), Fix64.FromInt(8), 40, 0, Fix64.FromRatio(1, 2), 7);
    private static readonly UnitStats MonkStats = new(40, 0, Fix64.One, Fix64.FromInt(8), 20);

    private static SimWorld World()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.DefineWeaponLookup(type => type == Cannon ? new WeaponInfo(0, 0, Fix64.FromRatio(1, 2), 50) : new WeaponInfo(0, 0));
        world.DefineDamageTable(new int[,] { { 100 } });
        world.DefineUnitType(new UnitType(Citizen, CitizenStats, Fix64.FromInt(2), 10, 10, TownCenter, 0, 0, 50, 0, 10));
        world.DefineUnitType(new UnitType(Soldier, SoldierStats, Fix64.FromInt(2), 0, 0, Barracks, 0, 0, 40, 20, 50));
        world.DefineBuildingType(new BuildingType(Barracks, 400, Fix64.One, Fix64.FromInt(4), Citizen, 100, 0, 0, 0, 40, 1, 1, false));
        world.AddToStockpile(1, ResourceKind.Food, 1000);
        world.AddToStockpile(1, ResourceKind.Gold, 1000);
        world.AddToStockpile(1, ResourceKind.Wood, 1000);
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
    public void TheSecretServiceLiftsTheFogOverAPlaceForAWhile()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.SecretService);
        int centre = world.SpawnUnit(1, TownCenter, NavGrid.CellCenter(4, 4), Fix64.Zero);
        world.Step();
        Assert.False(world.IsTileVisible(1, 30, 30));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { centre }, NavGrid.CellCenter(30, 30), (int)PowerKind.SecretService));
        Run(world, 2);
        Assert.True(world.IsTileVisible(1, 30, 30));
        Assert.True(world.GetPowerRest(1, PowerKind.SecretService) > 0);
        Run(world, SimWorld.SecretServiceTicks + 10);
        Assert.False(world.IsTileVisible(1, 30, 30));
        Assert.True(world.IsTileExplored(1, 30, 30));
    }

    [Fact]
    public void TheRoyalGeologicalSocietyMapsTheResourcesNearTheTownCentre()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.RoyalGeologicalSociety);
        world.SpawnUnit(1, TownCenter, NavGrid.CellCenter(4, 4), Fix64.Zero);
        world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(25, 25), Fix64.FromInt(2), 1000);
        world.SpawnUnit(2, TownCenter, NavGrid.CellCenter(35, 35), Fix64.Zero);
        world.Step();
        Assert.True(world.IsTileExplored(1, 25, 25));
        Assert.False(world.IsTileVisible(1, 25, 25));
        Assert.False(world.IsTileExplored(2, 25, 25));
    }

    [Fact]
    public void ABombardingGunCannotMoveAndHitsHarderOverAWiderArea()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Bombardment);
        int gun = world.SpawnUnit(1, Cannon, NavGrid.CellCenter(10, 10), Fix64.FromInt(1), CannonStats);
        Assert.True(world.IsFieldWeapon(gun));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.UsePower, new[] { gun }, default, (int)PowerKind.Bombardment));
        world.Step();
        Assert.True(world.IsBombarding(gun));

        // Two enemies, one beyond the gun's normal range but within the bombardment's, one beside it.
        int target = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(17, 10), Fix64.Zero, new UnitStats(1000, 0, Fix64.One, Fix64.FromInt(4), 20));
        int beside = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(18, 11), Fix64.Zero, new UnitStats(1000, 0, Fix64.One, Fix64.FromInt(4), 20));
        FixVector2 before = world.GetPosition(gun);
        Run(world, 100);
        Assert.Equal(before, world.GetPosition(gun));
        Assert.True(world.GetHitPoints(target) <= 1000 - 45);
        Assert.True(world.GetHitPoints(beside) < 1000);

        // A move order makes it limber up and go.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { gun }, NavGrid.CellCenter(4, 10)));
        Run(world, 40);
        Assert.False(world.IsBombarding(gun));
        Assert.NotEqual(before, world.GetPosition(gun));
    }

    [Fact]
    public void SiegeCraftCommonersMakeAWeaponWhereTheyStand()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.SiegeCraft);
        world.DefineUnitType(new UnitType(Cannon, CannonStats, Fix64.One, 0, 0, Citizen, 50, 0, 0, 50, 40));
        int commoner = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), CitizenStats);
        world.MakeGatherer(commoner, 10, 10);
        int count = world.UnitCount;
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { commoner }, default, Cannon));
        Run(world, 60);
        Assert.Equal(count + 1, world.UnitCount);
        Assert.Equal(Cannon, world.GetTypeId(count));
        Assert.Equal(1, world.GetOwner(count));
    }

    [Fact]
    public void ColonialismLetsUnitsAtOneFortressComeOutOfAnother()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Colonialism);
        world.DefineFortressType(Fortress);
        world.SpawnUnit(1, Fortress, NavGrid.CellCenter(5, 5), Fix64.Zero);
        int far = world.SpawnUnit(1, Fortress, NavGrid.CellCenter(32, 32), Fix64.Zero);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(7, 5), Fix64.FromInt(2), SoldierStats);
        int away = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(20, 5), Fix64.FromInt(2), SoldierStats);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.UsePower, new[] { soldier, away }, NavGrid.CellCenter(31, 31), (int)PowerKind.Colonialism));
        world.Step();
        FixVector2 at = world.GetPosition(soldier);
        FixVector2 fort = world.GetPosition(far);
        Assert.True((at - fort).Length < Fix64.FromInt(4));
        Assert.Equal(NavGrid.CellCenter(20, 5), world.GetPosition(away));
    }

    [Fact]
    public void MilitiaTurnsPeasantsIntoInfantryForAFlatPrice()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Militia);
        int peasant = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), CitizenStats);
        world.MakeGatherer(peasant, 10, 10);
        world.AddToStockpile(1, ResourceKind.Food, 500);
        world.AddToStockpile(1, ResourceKind.Gold, 500);
        long food = world.GetStockpile(1, ResourceKind.Food);
        long gold = world.GetStockpile(1, ResourceKind.Gold);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.UsePower, new[] { peasant }, default, (int)PowerKind.Militia));
        world.Step();
        Assert.Equal(Soldier, world.GetTypeId(peasant));
        Assert.False(world.IsGatherer(peasant));
        Assert.Equal(food - SimWorld.MilitiaFood, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(gold - SimWorld.MilitiaGold, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(SoldierStats.AttackDamage, world.GetAttackDamage(peasant));
    }

    [Fact]
    public void APlaneOfParatroopersDropsItsSoldiersOnceWhereItIsSent()
    {
        const int Skytrain = 1858;
        SimWorld world = World();
        world.DefineAircraft(Skytrain, 300);
        world.DefineParatroopers(Skytrain, 4);
        int plane = world.SpawnUnit(1, Skytrain, NavGrid.CellCenter(5, 5), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        Assert.True(world.HasParatroopers(plane));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.DropTroops, new[] { plane }, NavGrid.CellCenter(25, 25)));
        Run(world, 25 * SimWorld.TicksPerSecond);

        var landed = new List<int>();
        for (int id = 0; id < 40; id++)
        {
            if (world.IsAlive(id) && world.GetTypeId(id) == Soldier && world.GetOwner(id) == 1)
            {
                landed.Add(id);
            }
        }

        Assert.Equal(4, landed.Count);
        Assert.All(landed, id => Assert.True((world.GetPosition(id) - NavGrid.CellCenter(25, 25)).Length < Fix64.FromInt(5), $"landed at {world.GetPosition(id)}"));
        Assert.False(world.HasParatroopers(plane));

        // A second order finds the hold empty.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.DropTroops, new[] { plane }, NavGrid.CellCenter(10, 30)));
        Run(world, 20 * SimWorld.TicksPerSecond);
        int soldiers = 0;
        for (int id = 0; id < 60; id++)
        {
            soldiers += world.IsAlive(id) && world.GetTypeId(id) == Soldier ? 1 : 0;
        }

        Assert.Equal(4, soldiers);
    }

    [Fact]
    public void A_skytrain_drops_its_own_soldiers_and_loads_again_at_its_airport()
    {
        const int Skytrain = 1858;
        const int Airport = 1500;
        const int GI = 966;
        SimWorld world = World();
        world.DefineUnitType(new UnitType(GI, SoldierStats, Fix64.FromInt(2), 0, 0, Barracks, 0, 0, 60, 30, 50));
        world.DefineAircraft(Skytrain, 300);
        world.DefineParatroopers(Skytrain, 3, GI);
        world.DefineAirbase(Airport);
        world.DefineBuildingType(new BuildingType(Airport, 800, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 0, 0, 0, 0, 10, 1, 1, false));
        world.SpawnUnit(1, Airport, NavGrid.CellCenter(5, 20), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int plane = world.SpawnUnit(1, Skytrain, NavGrid.CellCenter(8, 20), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.DropTroops, new[] { plane }, NavGrid.CellCenter(30, 20)));
        int GIs()
        {
            int count = 0;
            for (int id = 0; id < world.UnitCount; id++)
            {
                count += world.IsAlive(id) && world.GetTypeId(id) == GI ? 1 : 0;
            }

            return count;
        }

        for (int i = 0; i < 20 * SimWorld.TicksPerSecond && GIs() < 3; i++)
        {
            world.Step();
        }

        // America's plane brings G.I.s, not the cheapest foot soldier of whoever owns it.
        Assert.Equal(3, GIs());
        Assert.False(world.HasParatroopers(plane));

        // Home at its airport it takes a new load aboard.
        for (int i = 0; i < 60 * SimWorld.TicksPerSecond && !world.IsStowed(plane); i++)
        {
            world.Step();
        }

        Assert.True(world.IsAlive(plane));
        Assert.True(world.IsStowed(plane));
        Assert.True(world.HasParatroopers(plane));
    }

    [Fact]
    public void TheLincolnMemorialSendsAFlightThatDropsSoldiersAndLeavesTheMap()
    {
        const int Memorial = 658;
        const int Transport = 979;
        SimWorld world = World();
        world.DefineBuildingType(new BuildingType(Memorial, 2000, Fix64.One, Fix64.FromInt(4), Citizen, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineWonderPower(Memorial, WonderKind.LincolnMemorial);
        world.DefineAircraft(Transport, 100);
        world.DefineParatroopers(Transport, SimWorld.WonderDropTroopsEach);
        world.DefineWonderPlane(Transport, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1), Fix64.FromInt(3));
        int memorial = world.SpawnUnit(1, Memorial, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(2000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(20, 20), Fix64.Zero, SoldierStats);
        int before = world.UnitCount;
        Run(world, 2);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { memorial }, NavGrid.CellCenter(20, 20), (int)PowerKind.WonderDrop));
        Run(world, 3);
        int planes = 0;
        for (int id = before; id < world.UnitCount; id++)
        {
            planes += world.GetTypeId(id) == Transport ? 1 : 0;
        }

        Assert.Equal(SimWorld.WonderDropPlanes, planes);

        // The V points at the spot: the lead plane is the one nearest it.
        int lead = before;
        Fix64 Distance(int id) => (world.GetPosition(id) - NavGrid.CellCenter(20, 20)).Length;
        for (int id = before + 1; id < before + planes; id++)
        {
            Assert.True(Distance(lead) < Distance(id));
        }

        // Once its soldiers are out a plane flies on, out of the fight.
        for (int i = 0; i < 60 * SimWorld.TicksPerSecond && world.HasParatroopers(lead); i++)
        {
            world.Step();
        }

        Run(world, SimWorld.TicksPerSecond);
        int gunner = world.SpawnUnit(2, Soldier, world.GetPosition(lead), Fix64.Zero, SoldierStats);
        if (world.IsAlive(lead))
        {
            Assert.Equal(0, world.DamagePercent(gunner, lead));
        }

        Run(world, 60 * SimWorld.TicksPerSecond);
        int soldiers = 0;
        int flying = 0;
        int left = 0;
        for (int id = 0; id < world.UnitCount; id++)
        {
            soldiers += world.IsAlive(id) && world.GetTypeId(id) == Soldier && world.GetOwner(id) == 1 ? 1 : 0;
            flying += world.IsAlive(id) && world.GetTypeId(id) == Transport ? 1 : 0;
            left += world.HasLeftMap(id) ? 1 : 0;
        }

        Assert.Equal(1 + (SimWorld.WonderDropPlanes * SimWorld.WonderDropTroopsEach), soldiers);
        Assert.Equal(0, flying);
        Assert.Equal(SimWorld.WonderDropPlanes, left);
    }

    [Fact]
    public void JoiningANewNationLeavesTheOldNationsPowersBehind()
    {
        const int ToWorldWar = 4200;
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Bondservants | CivPowers.ProvincialMarkets);
        Assert.Equal(0, world.GetGatherBonus(1, GatherGroup.Gold));
        world.DefineResearch(new ResearchType(ToWorldWar, new[] { TownCenter }, 8, 9, 0, 0, 0, 0, 10));
        world.DefineAdvancePowers(ToWorldWar, CivPowers.None);
        world.GrantAdvance(1, ToWorldWar);
        Assert.False(world.HasPower(1, CivPowers.Bondservants));
        Assert.Equal(0, world.GetGatherBonus(1, GatherGroup.Gold));
    }

    [Fact]
    public void ArmourAndTheKindOfTroopsChangeABlow()
    {
        SimWorld world = World();
        var toHit = new int[SimWorld.DamageTypeCount, SimWorld.DamageTypeCount];
        for (int defender = 0; defender < SimWorld.DamageTypeCount; defender++)
        {
            for (int attack = 0; attack < SimWorld.DamageTypeCount; attack++)
            {
                toHit[defender, attack] = 100;
            }
        }

        // Pierce against shock troops: half as much again.
        toHit[0, 2] = 150;
        world.DefineToHitTable(toHit);
        const int Pikeman = 901;
        const int Knight = 902;
        const int Gunner = 903;
        world.DefineDefence(Pikeman, 2, new[] { 0, 0, 0, 0 });
        world.DefineDefence(Knight, 0, new[] { 4, 0, 0, 3 });
        world.DefineDefence(Gunner, 3, new[] { 0, 0, 0, 0 });
        Assert.Equal(30, world.AfterArmour(Pikeman, Knight, 20));
        Assert.Equal(17, world.AfterArmour(Gunner, Knight, 20));
        Assert.Equal(16, world.AfterArmour(Knight, Knight, 20));
        Assert.Equal(1, world.AfterArmour(Gunner, Knight, 2));
        Assert.Equal(20, world.AfterArmour(Knight, Pikeman, 20));
        Assert.Equal(20, world.AfterArmour(999, Knight, 20));
    }

    [Fact]
    public void AStrikeCountsFamilyToHitAndArmourAsTheOriginalProgramDoes()
    {
        SimWorld world = World();
        var toHit = new int[SimWorld.DamageTypeCount, SimWorld.DamageTypeCount];
        for (int defender = 0; defender < SimWorld.DamageTypeCount; defender++)
        {
            for (int attack = 0; attack < SimWorld.DamageTypeCount; attack++)
            {
                toHit[defender, attack] = 100;
            }
        }

        toHit[0, 2] = 150;
        world.DefineToHitTable(toHit);
        const int Pikeman = 901;
        const int Knight = 902;
        const int Gunner = 903;
        const int Tank = 904;
        const int Laser = 905;
        world.DefineDefence(Pikeman, 2, new[] { 0, 0, 0, 0, 0, 0 });
        world.DefineDefence(Knight, 0, new[] { 4, 0, 0, 3, 0, 0 });
        world.DefineDefence(Gunner, 3, new[] { 0, 0, 0, 0, 0, 0 });
        world.DefineDefence(Tank, 3, new[] { 5, 5, 7, 3, 5, 0 });
        world.DefineDefence(Laser, 4, new[] { 0, 0, 0, 0, 0, 0 });

        // 26 x 75% x 150% = 29.25, less no armour: 29 (rounded to the nearest point).
        Assert.Equal(29, world.Struck(Pikeman, Knight, 26, 75));
        // 26 x 50% = 13, less 3 gun armour = 10; 27 x 50% = 13.5 - 3 = 10.5, rounded up to 11.
        Assert.Equal(10, world.Struck(Gunner, Knight, 26, 50));
        Assert.Equal(11, world.Struck(Gunner, Knight, 27, 50));
        // Armour that outweighs the blow still lets one point through.
        Assert.Equal(1, world.Struck(Gunner, Knight, 2, 100));
        // A family the weapon cannot hurt takes nothing at all.
        Assert.Equal(0, world.Struck(Gunner, Knight, 50, 0));
        // The fifth armour slot counts against the fifth kind of damage.
        Assert.Equal(15, world.Struck(Laser, Tank, 20, 100));
    }

    [Fact]
    public void AUnitHoldingItsFireAttacksOnlyWhenTold()
    {
        SimWorld world = World();
        world.DefineDefaultStance(Soldier, UnitStance.Passive);
        int launcher = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, SoldierStats);
        int target = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(11, 10), Fix64.Zero, SoldierStats with { HitPoints = 100000, AttackDamage = 0 });
        Assert.Equal(UnitStance.Passive, world.GetStance(launcher));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(100000, world.GetHitPoints(target));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { launcher }, default, target));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.True(world.GetHitPoints(target) < 100000);
    }

    [Fact]
    public void AMechanicMendsMachinesAndAMedicPeople()
    {
        const int Tank = 950;
        const int Engineer = 951;
        SimWorld world = World();
        world.DefineTurnsInPlace(Tank, 1f);
        world.DefineHealerType(Engineer, 20, HealerKind.Mechanic);
        world.DefineHealerType(Monk, 15);
        int tank = world.SpawnUnit(1, Tank, NavGrid.CellCenter(10, 10), Fix64.Zero, SoldierStats with { HitPoints = 1000 });
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 12), Fix64.Zero, SoldierStats with { HitPoints = 1000 });
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(11, 11), Fix64.Zero, SoldierStats with { HitPoints = 40 });
        Run(world, 4 * SimWorld.TicksPerSecond);
        Assert.False(world.IsAlive(enemy));
        int tankHurt = world.GetHitPoints(tank);
        int soldierHurt = world.GetHitPoints(soldier);
        Assert.True(tankHurt < 1000 || soldierHurt < 1000);

        // With only an engineer about, only the tank is mended.
        world.SpawnUnit(1, Engineer, NavGrid.CellCenter(9, 11), Fix64.FromInt(2), MonkStats);
        Run(world, 6 * SimWorld.TicksPerSecond);
        Assert.Equal(soldierHurt, world.GetHitPoints(soldier));
        Assert.True(tankHurt == 1000 || world.GetHitPoints(tank) > tankHurt);
    }

    [Fact]
    public void ARocketLauncherReloadsAfterItsMagazine()
    {
        int HealthLeft(bool magazine)
        {
            SimWorld world = World();
            if (magazine)
            {
                world.DefineMagazine(Soldier, 2, 30 * SimWorld.TicksPerSecond);
            }

            int shooter = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, SoldierStats);
            int target = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(11, 10), Fix64.Zero, SoldierStats with { HitPoints = 100000, AttackDamage = 0 });
            Assert.Equal(magazine ? 2 : -1, world.GetShotsLeft(shooter));
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { shooter }, default, target));
            Run(world, 20 * SimWorld.TicksPerSecond);
            Assert.Equal(magazine ? 2 : -1, world.GetShotsLeft(shooter));
            return world.GetHitPoints(target);
        }

        int without = HealthLeft(false);
        int with = HealthLeft(true);
        Assert.True(with > without);
        Assert.True(with < 100000);
    }

    [Fact]
    public void ABarrageWeaponFiresOnlyWhatItsPowerPaysFor()
    {
        SimWorld world = World();
        // Five bolts for sixty Power; the unit holds a hundred and wins one back each second.
        world.DefineUnitPower(Soldier, 100, Fix64.One);
        world.DefineBarrage(Soldier, 5, 60);
        int shooter = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, SoldierStats);
        int target = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(11, 10), Fix64.Zero, SoldierStats with { HitPoints = 100000, AttackDamage = 0 });
        Assert.Equal(0, world.GetShotsLeft(shooter));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { shooter }, default, target));
        Run(world, 10 * SimWorld.TicksPerSecond);
        // One barrage of five, and not enough Power yet for the next (40 left, 10 won back).
        Assert.Equal(100000 - 50, world.GetHitPoints(target));
        Assert.Equal(0, world.GetShotsLeft(shooter));
        Assert.InRange(world.GetUnitPower(shooter), 45, 52);

        // After the Power is back the next five fly.
        Run(world, 20 * SimWorld.TicksPerSecond);
        Assert.Equal(100000 - 100, world.GetHitPoints(target));
    }

    [Fact]
    public void APriestHealsAWoundedSoldierOfItsSide()
    {
        int HealthAfterFight(bool withPriest)
        {
            SimWorld world = World();
            world.DefineHealerType(Monk);
            int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, SoldierStats with { HitPoints = 1000 });
            int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(11, 10), Fix64.Zero, SoldierStats);
            if (withPriest)
            {
                world.SpawnUnit(1, Monk, NavGrid.CellCenter(10, 14), Fix64.FromInt(2), MonkStats);
            }

            world.Enqueue(new PlayerCommand(0, 2, CommandType.Attack, new[] { enemy }, default, soldier));
            Run(world, 3 * SimWorld.TicksPerSecond);
            world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Stop, new[] { enemy }, default));
            world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { enemy }, NavGrid.CellCenter(30, 30)));
            Run(world, 10 * SimWorld.TicksPerSecond);
            return world.GetHitPoints(soldier);
        }

        int alone = HealthAfterFight(withPriest: false);
        int tended = HealthAfterFight(withPriest: true);
        Assert.True(alone < 1000, $"alone {alone}");
        Assert.True(tended > alone + 20, $"tended {tended}, alone {alone}");
    }

    [Fact]
    public void WondersMakeGoldAndReplaceLostSoldiers()
    {
        const int Gate = 270;
        const int Kremlin = 245;
        SimWorld world = World();
        world.DefineBuildingType(new BuildingType(Gate, 2000, Fix64.One, Fix64.FromInt(4), Citizen, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineBuildingType(new BuildingType(Kremlin, 2000, Fix64.One, Fix64.FromInt(4), Citizen, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineWonderPower(Gate, WonderKind.BrandenburgGate);
        world.DefineWonderPower(Kremlin, WonderKind.Kremlin);
        world.SpawnUnit(1, Gate, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(2000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SpawnUnit(2, Kremlin, NavGrid.CellCenter(30, 30), Fix64.Zero, new UnitStats(2000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        long gold = world.GetStockpile(1, ResourceKind.Gold);
        Run(world, 10 * SimWorld.TicksPerSecond + 1);
        Assert.True(world.HoldsWonder(1, WonderKind.BrandenburgGate));
        Assert.True(world.GetStockpile(1, ResourceKind.Gold) >= gold + (3 * SimWorld.WonderGoldPerPayment));

        // Three Russian soldiers fall; the Kremlin sends back about a third of them, all at once.
        world.SetEpoch(2, 1);
        int killer = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(21, 20), Fix64.Zero, SoldierStats);
        for (int fallen = 0; fallen < 3; fallen++)
        {
            int doomed = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(20, 20), Fix64.Zero, SoldierStats with { HitPoints = 5 });
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { killer }, default, doomed));
            Run(world, 3 * SimWorld.TicksPerSecond);
            Assert.False(world.IsAlive(doomed));
        }

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { killer }, default));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { killer }, NavGrid.CellCenter(5, 8)));
        int Russians()
        {
            int count = 0;
            for (int id = 0; id < world.UnitCount; id++)
            {
                count += world.IsAlive(id) && world.GetTypeId(id) == Soldier && world.GetOwner(id) == 2 ? 1 : 0;
            }

            return count;
        }

        Assert.Equal(0, Russians());
        Run(world, SimWorld.KremlinTicks);
        int russians = Russians();
        Assert.Equal(1, russians);
    }

    [Fact]
    public void AMonkConvertsAnEnemyAndBuddhismMakesItInstant()
    {
        SimWorld world = World();
        world.DefineConverterType(Monk);
        world.SetEpoch(1, 5);
        world.DefineResearch(new ResearchType(Buddhism, new[] { University }, 5, 5, 0, 0, 0, 100, 10) { Effect = new ResearchEffect(ResearchEffectKind.Project, (int)ProjectKind.Buddhism, 0) });
        int university = world.SpawnUnit(1, University, NavGrid.CellCenter(2, 2), Fix64.Zero);
        int monk = world.SpawnUnit(1, Monk, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), MonkStats);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(13, 10), Fix64.Zero, SoldierStats);
        Run(world, 20);
        Assert.Equal(2, world.GetOwner(enemy));
        Run(world, SimWorld.ConvertTicks);
        Assert.Equal(1, world.GetOwner(enemy));
        Assert.Equal(100, world.GetHitPoints(enemy));

        int second = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(10, 13), Fix64.Zero, SoldierStats);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { university }, default, Buddhism));
        Run(world, 12);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseProject, Array.Empty<int>(), default, Buddhism));
        Run(world, 10);
        Assert.True(world.HasBuddhism(1));
        Assert.Equal(1, world.GetOwner(second));
    }

    [Fact]
    public void ASiegeCraftSiteTurnsIntoItsWeaponWhenFinished()
    {
        SimWorld world = World();
        const int Site = 1497;
        world.DefineBuildingType(new BuildingType(Site, 200, Fix64.One, Fix64.FromInt(4), Citizen, 50, 0, 0, 0, 20, 1, 1, false));
        world.DefineUnitType(new UnitType(Cannon, CannonStats, Fix64.One, 0, 0, Site, 0, 0, 0, 0, 1));
        world.DefineSiteBecomes(Site, Cannon);
        int commoner = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), CitizenStats);
        world.MakeGatherer(commoner, 10, 10);
        int count = world.UnitCount;
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { commoner }, NavGrid.CellCenter(13, 10), Site));
        Run(world, 200);
        Assert.Equal(count + 1, world.UnitCount);
        int weapon = count;
        Assert.Equal(Cannon, world.GetTypeId(weapon));
        Assert.False(world.IsUnderConstruction(weapon));
        Assert.Equal(CannonStats.HitPoints, world.GetHitPoints(weapon));
        Assert.True(world.Grid.IsWalkable(13, 10));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { weapon }, NavGrid.CellCenter(20, 10)));
        Run(world, 40);
        Assert.NotEqual(NavGrid.CellCenter(13, 10), world.GetPosition(weapon));
    }
}
