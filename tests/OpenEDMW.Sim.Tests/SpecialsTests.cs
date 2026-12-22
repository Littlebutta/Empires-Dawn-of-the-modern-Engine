using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class SpecialsTests
{
    private const int Special = 700;
    private const int Horse = 701;
    private const int Foot = 702;
    private const int Archer = 703;
    private const int Brute = 704;
    private const int Tank = 705;
    private const int Crewman = 706;
    private const int Barracks = 1200;
    private const int Arrow = 77;
    private const int Axe = 78;
    private const int Second = SimWorld.TicksPerSecond;

    private static readonly UnitStats Dummy = new(10000, 0, Fix64.One, Fix64.FromInt(3), Second);
    private static readonly UnitStats Sword = new(500, 10, Fix64.One, Fix64.FromInt(3), Second);
    private static readonly UnitStats Club = new(500, 100, Fix64.One, Fix64.FromInt(3), Second);
    private static readonly UnitStats Bow = new(500, 100, Fix64.FromInt(6), Fix64.FromInt(8), Second, 0, Fix64.One, Arrow);
    private static readonly UnitStats Thrower = new(500, 50, Fix64.FromInt(6), Fix64.FromInt(8), Second, 0, Fix64.One, Axe);

    private static SimWorld Land()
    {
        var land = new bool[64 * 64];
        Array.Fill(land, true);
        return new SimWorld(new NavGrid(64, 64, land));
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    private static void Attack(SimWorld world, int unit, int target) =>
        world.Enqueue(new PlayerCommand(world.Tick, world.GetOwner(unit), CommandType.Attack, new[] { unit }, world.GetPosition(target), target));

    [Fact]
    public void A_spearman_stuns_the_cavalry_he_hits_but_not_a_foot_soldier()
    {
        SimWorld world = Land();
        world.DefineStunningBlow(Special, 100, 3 * Second, new[] { Horse });
        world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Sword);
        int horse = world.SpawnUnit(2, Horse, NavGrid.CellCenter(11, 10), Fix64.One, Dummy);
        world.SpawnUnit(1, Special, NavGrid.CellCenter(30, 30), Fix64.Zero, Sword);
        int foot = world.SpawnUnit(2, Foot, NavGrid.CellCenter(31, 30), Fix64.One, Dummy);
        Run(world, 2 * Second);
        Assert.True(world.GetHitPoints(horse) < 10000);
        Assert.True(world.GetHitPoints(foot) < 10000);
        Assert.True(world.IsHeld(horse));
        Assert.True(world.IsPanicked(horse));
        Assert.False(world.IsHeld(foot));

        // A stunned horse does not walk off when told to.
        FixVector2 stood = world.GetPosition(horse);
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { horse }, NavGrid.CellCenter(11, 20)));
        Run(world, Second);
        Assert.Equal(stood, world.GetPosition(horse));
    }

    [Fact]
    public void A_hwarang_ends_an_enemy_below_half_with_one_blow()
    {
        SimWorld world = Land();
        world.DefineFinishingBlow(Special, 50);
        world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Sword);
        int weak = world.SpawnUnit(2, Foot, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy);
        world.SetHitPoints(weak, 4999);
        world.SpawnUnit(1, Special, NavGrid.CellCenter(30, 30), Fix64.Zero, Sword);
        int hale = world.SpawnUnit(2, Foot, NavGrid.CellCenter(31, 30), Fix64.Zero, Dummy);
        world.SetHitPoints(hale, 6000);
        Run(world, 2 * Second);
        Assert.False(world.IsAlive(weak));
        Assert.True(world.IsAlive(hale));
        Assert.InRange(world.GetHitPoints(hale), 5950, 5999);
    }

    [Fact]
    public void A_twin_sword_cavalryman_wins_back_a_share_of_the_harm_he_does()
    {
        SimWorld world = Land();
        world.DefineLifeSteal(Special, 40);
        int rider = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Club);
        world.SetHitPoints(rider, 100);
        int foe = world.SpawnUnit(2, Foot, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy);
        Run(world, 2 * Second);
        int taken = 10000 - world.GetHitPoints(foe);
        Assert.True(taken > 0);
        Assert.Equal(100 + (taken * 40 / 100), world.GetHitPoints(rider));
    }

    [Fact]
    public void A_crossbow_bolt_slows_the_soldier_it_hits_for_a_while()
    {
        SimWorld world = Land();
        world.DefineSlowingShot(Archer, 50, 4 * Second);
        world.SpawnUnit(1, Archer, NavGrid.CellCenter(10, 10), Fix64.Zero, Bow);
        int slowed = world.SpawnUnit(2, Foot, NavGrid.CellCenter(14, 10), Fix64.One, Dummy);
        int free = world.SpawnUnit(2, Foot, NavGrid.CellCenter(14, 30), Fix64.One, Dummy);
        Run(world, 2 * Second);
        Assert.True(world.IsSlowed(slowed));
        Assert.False(world.IsSlowed(free));

        // Both walk east for two seconds; the slowed one gets half as far.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { slowed }, NavGrid.CellCenter(50, 10)));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { free }, NavGrid.CellCenter(50, 30)));
        Fix64 slowedFrom = world.GetPosition(slowed).X;
        Fix64 freeFrom = world.GetPosition(free).X;
        Run(world, 2 * Second);
        Fix64 slowWalk = world.GetPosition(slowed).X - slowedFrom;
        Fix64 freeWalk = world.GetPosition(free).X - freeFrom;
        Assert.True(freeWalk > Fix64.One);
        Assert.True(slowWalk < freeWalk * Fix64.FromRatio(7, 10), $"slowed {slowWalk.ToFloat()}, free {freeWalk.ToFloat()}");

        // Out of the archer's reach it wears off.
        Run(world, 20 * Second);
        Assert.False(world.IsSlowed(slowed));
    }

    [Fact]
    public void A_raised_shield_stops_most_of_an_arrow_but_lets_a_blow_land_harder()
    {
        SimWorld world = Land();
        world.DefineShield(Special, 90, 25);
        int up = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Dummy);
        int down = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 30), Fix64.Zero, Dummy);
        int plain = world.SpawnUnit(1, Foot, NavGrid.CellCenter(40, 10), Fix64.Zero, Dummy);
        Assert.True(world.HasShield(up));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Shield, new[] { up, plain }, FixVector2.Zero, 1));
        Run(world, 2);
        Assert.True(world.IsShieldUp(up));
        Assert.False(world.IsShieldUp(down));
        Assert.False(world.IsShieldUp(plain));

        world.SpawnUnit(2, Archer, NavGrid.CellCenter(14, 10), Fix64.Zero, Bow);
        world.SpawnUnit(2, Archer, NavGrid.CellCenter(14, 30), Fix64.Zero, Bow);
        Run(world, 3 * Second);
        int lostUp = 10000 - world.GetHitPoints(up);
        int lostDown = 10000 - world.GetHitPoints(down);
        Assert.True(lostDown >= 100);
        Assert.Equal(lostDown / 10, lostUp);

        // Lowered again, and then against clubs.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Shield, new[] { up }, FixVector2.Zero, 0));
        Run(world, 2);
        Assert.False(world.IsShieldUp(up));

        SimWorld melee = Land();
        melee.DefineShield(Special, 90, 25);
        int raised = melee.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Dummy);
        int lowered = melee.SpawnUnit(1, Special, NavGrid.CellCenter(10, 30), Fix64.Zero, Dummy);
        melee.Enqueue(new PlayerCommand(melee.Tick, 1, CommandType.Shield, new[] { raised }, FixVector2.Zero, 1));
        melee.SpawnUnit(2, Brute, NavGrid.CellCenter(11, 10), Fix64.Zero, Club);
        melee.SpawnUnit(2, Brute, NavGrid.CellCenter(11, 30), Fix64.Zero, Club);
        Run(melee, 3 * Second);
        int lostRaised = 10000 - melee.GetHitPoints(raised);
        int lostLowered = 10000 - melee.GetHitPoints(lowered);
        Assert.True(lostLowered >= 100);
        Assert.Equal(lostLowered * 125 / 100, lostRaised);
    }

    [Fact]
    public void A_commando_without_Power_hits_half_as_hard()
    {
        SimWorld world = Land();
        world.DefineUnitPower(Special, 100, Fix64.Zero);
        world.DefinePowerBlow(Special, 50);
        int fresh = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Club);
        int spent = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 30), Fix64.Zero, Club);
        world.DrainUnitPower(spent);
        int first = world.SpawnUnit(2, Foot, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy);
        int second = world.SpawnUnit(2, Foot, NavGrid.CellCenter(11, 30), Fix64.Zero, Dummy);
        Run(world, 3 * Second);
        Assert.True(world.IsAlive(fresh));
        int byFresh = 10000 - world.GetHitPoints(first);
        int bySpent = 10000 - world.GetHitPoints(second);
        Assert.True(byFresh >= 100);
        Assert.Equal(byFresh / 2, bySpent);
    }

    [Fact]
    public void A_thrown_axe_flies_on_into_the_soldier_behind_its_target()
    {
        SimWorld world = Land();
        world.DefinePiercingShot(Axe, Fix64.FromRatio(19, 10), 4);
        int berserk = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Thrower);
        int target = world.SpawnUnit(2, Foot, NavGrid.CellCenter(14, 10), Fix64.Zero, Dummy);
        int behind = world.SpawnUnit(2, Foot, NavGrid.CellCenter(15, 10), Fix64.Zero, Dummy);
        int beside = world.SpawnUnit(2, Foot, NavGrid.CellCenter(14, 12), Fix64.Zero, Dummy);
        int farBehind = world.SpawnUnit(2, Foot, NavGrid.CellCenter(17, 10), Fix64.Zero, Dummy);
        int friend = world.SpawnUnit(1, Foot, NavGrid.CellCenter(15, 11), Fix64.Zero, Dummy);
        Attack(world, berserk, target);
        Run(world, 3 * Second);
        Assert.True(world.GetHitPoints(target) < 10000);
        Assert.Equal(world.GetHitPoints(target), world.GetHitPoints(behind));
        Assert.Equal(10000, world.GetHitPoints(beside));
        Assert.Equal(10000, world.GetHitPoints(farBehind));
        Assert.Equal(10000, world.GetHitPoints(friend));
    }

    [Fact]
    public void A_french_tank_crew_fights_on_and_another_nations_does_not()
    {
        SimWorld world = Land();
        world.SetCivPowers(1, CivPowers.Crew);
        world.SetCivPowers(3, CivPowers.MasonsGuild);
        world.DefineUnitType(new UnitType(Crewman, Sword, Fix64.One, 0, 0, Barracks, 0, 0, 50, 0, 100));
        world.DefineSurvivors(Tank, Crewman, 2, 100);
        var wreck = new UnitStats(50, 0, Fix64.One, Fix64.FromInt(3), Second);
        int french = world.SpawnUnit(1, Tank, NavGrid.CellCenter(10, 10), Fix64.Zero, wreck);
        int other = world.SpawnUnit(3, Tank, NavGrid.CellCenter(10, 40), Fix64.Zero, wreck);
        world.SpawnUnit(2, Brute, NavGrid.CellCenter(11, 10), Fix64.Zero, Club);
        world.SpawnUnit(2, Brute, NavGrid.CellCenter(11, 40), Fix64.Zero, Club);
        int before = world.UnitCount;
        Run(world, 2 * Second);
        Assert.False(world.IsAlive(french));
        Assert.False(world.IsAlive(other));
        Assert.Equal(before + 2, world.UnitCount);
        for (int unit = before; unit < world.UnitCount; unit++)
        {
            Assert.Equal(1, world.GetOwner(unit));
            Assert.Equal(Crewman, world.GetTypeId(unit));
        }
    }

    [Fact]
    public void Reissue_equipment_returns_a_quarter_of_a_lost_soldiers_price()
    {
        SimWorld world = Land();
        world.SetCivPowers(1, CivPowers.ReissueEquipment);
        world.SetCivPowers(3, CivPowers.MasonsGuild);
        world.DefineUnitType(new UnitType(Foot, Sword, Fix64.One, 0, 0, Barracks, 0, 0, 100, 40, 100));
        var frail = new UnitStats(50, 0, Fix64.One, Fix64.FromInt(3), Second);
        int russian = world.SpawnUnit(1, Foot, NavGrid.CellCenter(10, 10), Fix64.Zero, frail);
        int other = world.SpawnUnit(3, Foot, NavGrid.CellCenter(10, 40), Fix64.Zero, frail);
        world.SpawnUnit(2, Brute, NavGrid.CellCenter(11, 10), Fix64.Zero, Club);
        world.SpawnUnit(2, Brute, NavGrid.CellCenter(11, 40), Fix64.Zero, Club);
        int food = world.GetStockpile(1, ResourceKind.Food);
        int gold = world.GetStockpile(1, ResourceKind.Gold);
        int otherFood = world.GetStockpile(3, ResourceKind.Food);
        Run(world, 2 * Second);
        Assert.False(world.IsAlive(russian));
        Assert.False(world.IsAlive(other));
        Assert.Equal(food + 25, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(gold + 10, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(otherFood, world.GetStockpile(3, ResourceKind.Food));
    }

    [Fact]
    public void Leaflets_make_the_enemies_under_them_strike_more_weakly()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(5, AbilityKind.Weaken, AbilityTarget.Ground)
        {
            Range = Fix64.FromInt(30),
            Radius = Fix64.FromInt(3),
            DurationTicks = 20 * Second,
            AttackPercent = 80,
        });
        world.DefineCaster(Special, 5);
        int balloon = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Dummy);
        int victim = world.SpawnUnit(1, Foot, NavGrid.CellCenter(20, 20), Fix64.Zero, Dummy);
        int brute = world.SpawnUnit(2, Brute, NavGrid.CellCenter(21, 20), Fix64.Zero, Club);
        int away = world.SpawnUnit(2, Brute, NavGrid.CellCenter(40, 40), Fix64.Zero, Club);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseAbility, new[] { balloon }, NavGrid.CellCenter(21, 20), 5));
        Run(world, 3);
        Assert.True(world.IsWeakened(brute));
        Assert.False(world.IsWeakened(away));
        int before = world.GetHitPoints(victim);
        Run(world, 3 * Second);
        int lost = before - world.GetHitPoints(victim);
        Assert.True(lost > 0);
        Assert.Equal(0, lost % 80);
        Assert.NotEqual(0, lost % 100);
    }

    [Fact]
    public void A_walking_bomb_blows_up_with_its_first_blow_and_hurts_the_other_side_around_it()
    {
        SimWorld world = Land();
        world.DefineBuildingType(new BuildingType(Barracks, 1500, Fix64.FromInt(1), Fix64.FromInt(4), Foot, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineExploder(Special, 500, Fix64.One, 50);
        int bomb = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.Zero, Sword);
        int near = world.SpawnUnit(2, Foot, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy);
        int far = world.SpawnUnit(2, Foot, NavGrid.CellCenter(10, 14), Fix64.Zero, Dummy);
        int friend = world.SpawnUnit(1, Foot, NavGrid.CellCenter(10, 11), Fix64.Zero, Dummy);
        // A building behind the enemy, its wall inside the blast though its middle is not.
        int hall = world.SpawnUnit(2, Barracks, NavGrid.CellCenter(13, 10), Fix64.Zero, new UnitStats(1500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SetRadius(hall, Fix64.FromInt(2));
        Assert.True(world.IsExploder(bomb));
        Assert.False(world.IsExploder(near));
        Run(world, 2 * Second);
        Assert.False(world.IsAlive(bomb));
        Assert.Equal(9500, world.GetHitPoints(near));
        Assert.Equal(10000, world.GetHitPoints(far));
        Assert.Equal(10000, world.GetHitPoints(friend));
        Assert.InRange(world.GetHitPoints(hall), 1000, 1249);
        Assert.Single(world.Explosions);
        Assert.Equal(Special, world.Explosions[0].TypeId);
    }

    [Fact]
    public void Self_Destruct_sets_a_bomb_off_where_it_stands_and_only_for_its_own_player()
    {
        SimWorld world = Land();
        world.DefineExploder(Special, 300, Fix64.FromInt(2));
        var unarmed = new UnitStats(100, 0, Fix64.One, Fix64.FromInt(3), Second);
        int bomb = world.SpawnUnit(1, Special, NavGrid.CellCenter(10, 10), Fix64.One, unarmed);
        int soldier = world.SpawnUnit(1, Foot, NavGrid.CellCenter(10, 11), Fix64.Zero, Dummy);
        int enemy = world.SpawnUnit(2, Foot, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy);
        Run(world, 2 * Second);
        Assert.True(world.IsAlive(bomb));
        Assert.Equal(10000, world.GetHitPoints(enemy));

        // Another player cannot set it off.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.SelfDestruct, new[] { bomb }, FixVector2.Zero));
        Run(world, 2);
        Assert.True(world.IsAlive(bomb));

        // Its own player can; a soldier without a bomb in the same order is left alone.
        ulong before = world.ComputeChecksum();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.SelfDestruct, new[] { bomb, soldier }, FixVector2.Zero));
        Run(world, 2);
        Assert.False(world.IsAlive(bomb));
        Assert.True(world.IsAlive(soldier));
        Assert.Equal(10000, world.GetHitPoints(soldier));
        Assert.Equal(9700, world.GetHitPoints(enemy));
        Assert.NotEqual(before, world.ComputeChecksum());
    }

    [Fact]
    public void Delete_removes_the_players_own_units_and_buildings_but_keeps_the_last_citizen()
    {
        SimWorld world = Land();
        int citizen = world.SpawnUnit(1, Foot, NavGrid.CellCenter(10, 10), Fix64.One, Dummy);
        int other = world.SpawnUnit(1, Foot, NavGrid.CellCenter(11, 10), Fix64.One, Dummy);
        world.MakeGatherer(citizen, 10, Second);
        world.MakeGatherer(other, 10, Second);
        int soldier = world.SpawnUnit(1, Horse, NavGrid.CellCenter(12, 10), Fix64.One, Dummy);
        int hall = world.SpawnUnit(1, Barracks, NavGrid.CellCenter(20, 20), Fix64.Zero, new UnitStats(1500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int enemy = world.SpawnUnit(2, Foot, NavGrid.CellCenter(30, 30), Fix64.One, Dummy);
        Run(world, 2);

        // Another player's units are not theirs to delete.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.DeleteUnits, new[] { soldier, hall }, FixVector2.Zero));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.DeleteUnits, new[] { enemy }, FixVector2.Zero));
        Run(world, 2);
        Assert.True(world.IsAlive(soldier));
        Assert.True(world.IsAlive(hall));
        Assert.True(world.IsAlive(enemy));

        // Shift+Delete on everything: the soldier, the building and one citizen go; the last citizen stays.
        ulong before = world.ComputeChecksum();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.DeleteUnits, new[] { citizen, other, soldier, hall }, FixVector2.Zero));
        Run(world, 2);
        Assert.False(world.IsAlive(soldier));
        Assert.False(world.IsAlive(hall));
        Assert.False(world.IsAlive(citizen));
        Assert.True(world.IsAlive(other));
        Assert.NotEqual(before, world.ComputeChecksum());

        // Alone, the last citizen cannot be deleted either.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.DeleteUnits, new[] { other }, FixVector2.Zero));
        Run(world, 2);
        Assert.True(world.IsAlive(other));
    }
}
