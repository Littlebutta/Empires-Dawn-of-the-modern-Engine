using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class AbilityTests
{
    private const int Caster = 888;
    private const int Soldier = 900;
    private const int Tank = 776;
    private const int Barracks = 1200;
    private const int Size = 48;
    private const int Second = SimWorld.TicksPerSecond;

    private static readonly UnitStats Quiet = new(400, 0, Fix64.Zero, Fix64.FromInt(9), 20);
    private static readonly Fix64 Walk = Fix64.FromInt(1);

    private static SimWorld Land()
    {
        var land = new bool[Size * Size];
        Array.Fill(land, true);
        var world = new SimWorld(new NavGrid(Size, Size, land));
        world.DefineUnitPower(Caster, 100, Fix64.One);
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    private static void Use(SimWorld world, int ability, FixVector2 at, params int[] casters) =>
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UseAbility, casters, at, ability));

    [Fact]
    public void Whirling_Thunder_hurts_the_enemies_around_and_costs_its_Power()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(1, AbilityKind.Whirl, AbilityTarget.None) { Power = 100, Range = Fix64.One, Damage = 300 });
        world.DefineCaster(Caster, 1);
        int highlander = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int near = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(11, 10), Fix64.Zero, Quiet);
        int far = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(15, 10), Fix64.Zero, Quiet);
        int friend = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 11), Fix64.Zero, Quiet);
        Assert.True(world.CanUseAbility(highlander, 1));
        Use(world, 1, FixVector2.Zero, highlander);
        Run(world, 2);
        Assert.Equal(100, world.GetHitPoints(near));
        Assert.Equal(400, world.GetHitPoints(far));
        Assert.Equal(400, world.GetHitPoints(friend));
        Assert.True(world.GetUnitPower(highlander) < 5);
        Assert.False(world.CanUseAbility(highlander, 1));
        Assert.Single(world.AbilityUses);

        // A second use before the Power is back does nothing.
        Use(world, 1, FixVector2.Zero, highlander);
        Run(world, 2);
        Assert.Equal(100, world.GetHitPoints(near));
    }

    [Fact]
    public void A_shell_ability_walks_its_caster_into_range_and_takes_a_share_of_the_target()
    {
        SimWorld world = Land();
        // A Panzerfaust: 750 and half the vehicle's hit points, only against vehicles.
        world.DefineAbility(new AbilityDefinition(2, AbilityKind.Shell, AbilityTarget.Enemy)
        {
            Power = 100,
            Range = Fix64.FromInt(4),
            Damage = 750,
            SharePercent = 50,
            ProjectileSpeedPerTick = Fix64.FromRatio(1, 2),
            TargetTypes = new SortedSet<int> { Tank },
        });
        world.DefineCaster(Caster, 2);
        int sergeant = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int other = world.SpawnUnit(1, Caster, NavGrid.CellCenter(4, 10), Walk, Quiet);
        int tank = world.SpawnUnit(2, Tank, NavGrid.CellCenter(22, 10), Fix64.Zero, new UnitStats(2000, 0, Fix64.Zero, Fix64.FromInt(3), 20));
        int soldier = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(22, 16), Fix64.Zero, Quiet);

        // Aimed at a foot soldier it finds no target.
        Use(world, 2, world.GetPosition(soldier), sergeant);
        Run(world, 2);
        Assert.False(world.IsCasting(sergeant));
        Assert.Equal(-1, world.FindAbilityTarget(1, 2, world.GetPosition(soldier) + new FixVector2(Fix64.Zero, Fix64.FromInt(6))));

        // Aimed at the tank, only the nearer of the two casters goes.
        Use(world, 2, world.GetPosition(tank), sergeant, other);
        Run(world, 2);
        Assert.True(world.IsCasting(sergeant));
        Assert.False(world.IsCasting(other));
        Run(world, 12 * Second);
        Assert.False(world.IsCasting(sergeant));
        Assert.True(world.GetPosition(sergeant).X > Fix64.FromInt(15));
        Assert.Equal(2000 - 750 - 1000, world.GetHitPoints(tank));
        Assert.Equal(400, world.GetHitPoints(soldier));
        Assert.Equal(100, world.GetUnitPower(other));
    }

    [Fact]
    public void A_barrage_of_shots_spreads_over_the_ground_and_a_burning_target_burns_on()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(3, AbilityKind.Shell, AbilityTarget.Ground)
        {
            Power = 100,
            Range = Fix64.FromInt(7),
            Damage = 100,
            Shots = 9,
            Spread = Fix64.FromRatio(3, 2),
            BlastRadius = Fix64.FromRatio(1, 2),
            ProjectileSpeedPerTick = Fix64.FromRatio(1, 2),
        });
        world.DefineAbility(new AbilityDefinition(4, AbilityKind.Shell, AbilityTarget.Enemy)
        {
            Power = 0,
            Range = Fix64.FromInt(7),
            TickDamage = 20,
            TickEvery = Second,
            DurationTicks = 5 * Second,
            ProjectileSpeedPerTick = Fix64.FromRatio(1, 2),
        });
        world.DefineCaster(Caster, 3);
        world.DefineCaster(Caster, 4);
        int ribaud = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int middle = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(15, 10), Fix64.Zero, Quiet);
        int edge = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 10), Fix64.Zero, Quiet);
        int away = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(15, 14), Fix64.Zero, Quiet);
        Use(world, 3, world.GetPosition(middle), ribaud);
        Run(world, 2);
        Assert.Equal(9, world.Projectiles.Count);
        Run(world, 3 * Second);
        Assert.Empty(world.Projectiles);
        Assert.True(world.GetHitPoints(middle) < 400);
        Assert.True(world.GetHitPoints(edge) < 400);
        Assert.Equal(400, world.GetHitPoints(away));

        // A flaming bolt: nothing at once, then 20 a second for five seconds.
        Use(world, 4, world.GetPosition(away), ribaud);
        Run(world, 2 * Second);
        Assert.True(world.IsBurning(away));
        Run(world, 6 * Second);
        Assert.False(world.IsBurning(away));
        Assert.Equal(400 - 80, world.GetHitPoints(away));
    }

    [Fact]
    public void A_cloud_hurts_and_slows_the_other_side_inside_it_until_it_clears()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(5, AbilityKind.Cloud, AbilityTarget.Ground)
        {
            Power = 75,
            Range = Fix64.FromInt(8),
            Radius = Fix64.FromInt(3),
            DurationTicks = 10 * Second,
            TickDamage = 50,
            TickEvery = 2 * Second,
            SpeedPercent = 50,
        });
        world.DefineCaster(Caster, 5);
        int mortar = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int inside = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 10), Walk, Quiet);
        int outside = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 20), Walk, Quiet);
        int own = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(17, 10), Fix64.Zero, Quiet);
        Use(world, 5, world.GetPosition(inside), mortar);
        Run(world, 3);
        Assert.Single(world.AbilityZones);
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { inside }, NavGrid.CellCenter(16, 12)));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { outside }, NavGrid.CellCenter(16, 22)));
        Run(world, Second);
        Fix64 slow = world.GetPosition(inside).Y - NavGrid.CellCenter(16, 10).Y;
        Fix64 free = world.GetPosition(outside).Y - NavGrid.CellCenter(16, 20).Y;
        Assert.True(slow > Fix64.Zero && slow < free * Fix64.FromRatio(2, 3));
        Run(world, 10 * Second);
        Assert.Empty(world.AbilityZones);
        Assert.Equal(400 - (5 * 50), world.GetHitPoints(inside));
        Assert.Equal(400, world.GetHitPoints(outside));
        Assert.Equal(400, world.GetHitPoints(own));
        Assert.InRange(world.GetUnitPower(mortar), 34, 40);
    }

    [Fact]
    public void A_charge_quickens_and_strengthens_and_a_hold_stops_units_where_they_stand()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(6, AbilityKind.Boost, AbilityTarget.None) { Power = 75, DurationTicks = 5 * Second, SpeedPercent = 150, AttackPercent = 125 });
        world.DefineAbility(new AbilityDefinition(7, AbilityKind.Hold, AbilityTarget.Ground) { Power = 0, Range = Fix64.FromInt(40), Radius = Fix64.FromInt(3), DurationTicks = 4 * Second, Frightens = true });
        world.DefineCaster(Caster, 6);
        world.DefineCaster(Caster, 7);
        var armed = new UnitStats(400, 40, Fix64.FromRatio(3, 2), Fix64.FromInt(9), 20);
        int cossack = world.SpawnUnit(1, Caster, NavGrid.CellCenter(5, 5), Walk, armed);
        int plain = world.SpawnUnit(1, Caster, NavGrid.CellCenter(5, 8), Walk, armed);
        Use(world, 6, FixVector2.Zero, cossack);
        Run(world, 2);
        Assert.True(world.IsBoosted(cossack));
        Assert.Equal(50, world.GetAttackDamage(cossack));
        Assert.Equal(40, world.GetAttackDamage(plain));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { cossack }, NavGrid.CellCenter(25, 5)));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { plain }, NavGrid.CellCenter(25, 8)));
        Run(world, 3 * Second);
        Fix64 fast = world.GetPosition(cossack).X - NavGrid.CellCenter(5, 5).X;
        Fix64 slow = world.GetPosition(plain).X - NavGrid.CellCenter(5, 8).X;
        Assert.True(fast > slow * Fix64.FromRatio(14, 10), $"fast {fast.ToFloat()} slow {slow.ToFloat()}");
        Run(world, 3 * Second);
        Assert.False(world.IsBoosted(cossack));
        Assert.Equal(40, world.GetAttackDamage(cossack));

        // Petrify: the walker stands still for four seconds, then goes on.
        int walker = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(30, 30), Walk, Quiet);
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { walker }, NavGrid.CellCenter(30, 44)));
        Run(world, Second);
        Use(world, 7, world.GetPosition(walker), plain);
        Run(world, 3);
        Assert.True(world.IsHeld(walker));
        Assert.True(world.IsPanicked(walker));
        FixVector2 stopped = world.GetPosition(walker);
        Run(world, 3 * Second);
        Assert.Equal(stopped, world.GetPosition(walker));
        Run(world, 3 * Second);
        Assert.False(world.IsHeld(walker));
        Assert.True(world.GetPosition(walker).Y > stopped.Y + Fix64.One);
    }

    [Fact]
    public void An_engineer_on_guard_stays_at_the_building_he_walked_to_until_it_is_his()
    {
        SimWorld world = Land();
        world.DefineBuildingType(new BuildingType(Barracks, 1500, Fix64.FromInt(1), Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineAbility(new AbilityDefinition(9, AbilityKind.Capture, AbilityTarget.Enemy)
        {
            Power = 50,
            Range = Fix64.FromInt(2),
            DelayTicks = 10 * Second,
            TargetTypes = new SortedSet<int> { Barracks },
        });
        world.DefineCaster(Caster, 9);
        int engineer = world.SpawnUnit(1, Caster, NavGrid.CellCenter(6, 30), Walk, Quiet);
        int taken = world.SpawnUnit(2, Barracks, NavGrid.CellCenter(20, 30), Fix64.Zero, new UnitStats(1500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.SetStance, new[] { engineer }, FixVector2.Zero, (int)UnitStance.Guard));
        Run(world, 2);
        Use(world, 9, world.GetPosition(taken), engineer);
        Run(world, 40 * Second);
        Assert.Equal(1, world.GetOwner(taken));
        Assert.True(world.GetPosition(engineer).X > Fix64.FromInt(14));
    }

    [Fact]
    public void A_bomb_goes_off_after_its_fuse_and_an_engineer_captures_a_building_he_stays_beside()
    {
        SimWorld world = Land();
        world.DefineBuildingType(new BuildingType(Barracks, 1500, Fix64.FromInt(1), Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineAbility(new AbilityDefinition(8, AbilityKind.Bomb, AbilityTarget.Enemy)
        {
            Power = 50,
            Range = Fix64.FromRatio(11, 4),
            DelayTicks = 5 * Second,
            SharePercent = 100,
            TargetTypes = new SortedSet<int> { Barracks },
        });
        world.DefineAbility(new AbilityDefinition(9, AbilityKind.Capture, AbilityTarget.Enemy)
        {
            Power = 50,
            Range = Fix64.FromInt(2),
            DelayTicks = 5 * Second,
            TargetTypes = new SortedSet<int> { Barracks },
        });
        world.DefineCaster(Caster, 8);
        world.DefineCaster(Caster, 9);
        int sas = world.SpawnUnit(1, Caster, NavGrid.CellCenter(8, 10), Walk, Quiet);
        int engineer = world.SpawnUnit(1, Caster, NavGrid.CellCenter(8, 30), Walk, Quiet);
        int doomed = world.SpawnUnit(2, Barracks, NavGrid.CellCenter(12, 10), Fix64.Zero, new UnitStats(1500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int taken = world.SpawnUnit(2, Barracks, NavGrid.CellCenter(12, 30), Fix64.Zero, new UnitStats(1500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        Use(world, 8, world.GetPosition(doomed), sas);
        Use(world, 9, world.GetPosition(taken), engineer);
        Run(world, 3 * Second);
        Assert.True(world.GetFuseLeft(doomed) > 0);
        Assert.True(world.IsAlive(doomed));
        Assert.Equal(2, world.GetOwner(taken));
        Run(world, 5 * Second);
        Assert.False(world.IsAlive(doomed));
        Assert.Equal(1, world.GetOwner(taken));
        Assert.Equal(1500, world.GetHitPoints(taken));
    }

    [Fact]
    public void A_quake_takes_its_share_from_buildings_and_a_spotter_who_moves_ends_his_barrage()
    {
        SimWorld world = Land();
        world.DefineBuildingType(new BuildingType(Barracks, 1000, Fix64.FromInt(1), Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineAbility(new AbilityDefinition(10, AbilityKind.Quake, AbilityTarget.Ground)
        {
            Power = 0,
            Range = Fix64.FromInt(8),
            Radius = Fix64.FromInt(6),
            DurationTicks = 10 * Second,
            Shots = 5,
            SharePercent = 60,
        });
        world.DefineAbility(new AbilityDefinition(11, AbilityKind.Barrage, AbilityTarget.Ground)
        {
            Power = 0,
            Range = Fix64.FromInt(8),
            Radius = Fix64.FromInt(2),
            DurationTicks = 10 * Second,
            Shots = 20,
            Damage = 450,
            BlastRadius = Fix64.FromInt(3),
        });
        world.DefineCaster(Caster, 10);
        world.DefineCaster(Caster, 11);
        int cardinal = world.SpawnUnit(1, Caster, NavGrid.CellCenter(8, 10), Walk, Quiet);
        int building = world.SpawnUnit(2, Barracks, NavGrid.CellCenter(13, 10), Fix64.Zero, new UnitStats(1000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int beside = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(15, 10), Fix64.Zero, Quiet);
        Use(world, 10, world.GetPosition(building), cardinal);
        Run(world, 11 * Second);
        Assert.Equal(400, world.GetHitPoints(building));
        Assert.Equal(400, world.GetHitPoints(beside));

        int ranger = world.SpawnUnit(1, Caster, NavGrid.CellCenter(8, 30), Walk, Quiet);
        int victim = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(14, 30), Fix64.Zero, new UnitStats(20000, 0, Fix64.Zero, Fix64.FromInt(3), 20));
        Use(world, 11, world.GetPosition(victim), ranger);
        Run(world, 2 * Second);
        int after = world.GetHitPoints(victim);
        Assert.True(after < 20000);
        Assert.Single(world.AbilityZones);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { ranger }, NavGrid.CellCenter(4, 30)));
        Run(world, Second);
        Assert.Empty(world.AbilityZones);
        int stopped = world.GetHitPoints(victim);
        Run(world, 5 * Second);
        Assert.Equal(stopped, world.GetHitPoints(victim));
    }

    [Fact]
    public void A_citizen_turns_revolutionary_for_its_price_in_wood_and_blows_up_among_the_enemy()
    {
        const int Revolutionary = 778;
        SimWorld world = Land();
        world.DefineUnitType(new UnitType(Revolutionary, new UnitStats(75, 500, Fix64.Zero, Fix64.FromInt(6), 2 * Second), Walk, 0, 0, -1, 0, 0, 0, 50, 1));
        world.DefineExploder(Revolutionary, 500, Fix64.One);
        world.DefineAbility(new AbilityDefinition(20, AbilityKind.Become, AbilityTarget.None) { Wood = 175, BecomesType = Revolutionary });
        world.DefineAbility(new AbilityDefinition(21, AbilityKind.Become, AbilityTarget.None) { BecomesType = 4321 });
        world.DefineCaster(Caster, 20);
        world.DefineCaster(Caster, 21);
        int had = world.GetStockpile(1, ResourceKind.Wood);
        world.AddToStockpile(1, ResourceKind.Wood, 200 - had);
        int comrade = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int second = world.SpawnUnit(1, Caster, NavGrid.CellCenter(30, 30), Walk, Quiet);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 10), Fix64.Zero, Quiet);
        int far = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(22, 10), Fix64.Zero, Quiet);
        world.SetHitPoints(comrade, 200);

        // A kind of unit nobody has defined: nothing happens.
        Use(world, 21, FixVector2.Zero, comrade);
        Run(world, 3);
        Assert.Equal(Caster, world.GetTypeId(comrade));

        Use(world, 20, FixVector2.Zero, comrade);
        Run(world, 3);
        Assert.Equal(Revolutionary, world.GetTypeId(comrade));
        Assert.True(world.IsExploder(comrade));
        Assert.Equal(75, world.GetMaxHitPoints(comrade));
        Assert.Equal(37, world.GetHitPoints(comrade));
        Assert.Equal(25, world.GetStockpile(1, ResourceKind.Wood));
        Assert.False(world.CanUseAbility(comrade, 20));

        // The second comrade cannot pay.
        Assert.False(world.CanUseAbility(second, 20));

        // It walks up to the enemy and is gone with it.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { comrade }, world.GetPosition(enemy), enemy));
        Run(world, 12 * Second);
        Assert.False(world.IsAlive(comrade));
        Assert.False(world.IsAlive(enemy));
        Assert.Equal(400, world.GetHitPoints(far));
        Assert.Single(world.Explosions);
    }

    [Fact]
    public void A_fallen_enemy_soldier_joins_the_surgeon_but_a_wrecked_tank_stays_wrecked()
    {
        SimWorld world = Land();
        world.DefineUnitType(new UnitType(Soldier, Quiet, Walk, 0, 0, Barracks, 0, 0, 50, 0, 100));
        world.DefineUnitType(new UnitType(Tank, Quiet, Walk, 0, 0, Barracks, 0, 0, 50, 0, 100));
        world.DefineAbility(new AbilityDefinition(12, AbilityKind.Revive, AbilityTarget.Ground)
        {
            Power = 0,
            Range = Fix64.FromInt(3),
            SharePercent = 50,
            TargetTypes = new SortedSet<int> { Soldier },
        });
        world.DefineAbility(new AbilityDefinition(14, AbilityKind.Ram, AbilityTarget.Enemy) { Power = 0, Range = Fix64.FromInt(30), Damage = 5000 });
        world.DefineCaster(Caster, 12);
        world.DefineCaster(Caster, 14);
        int surgeon = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int tank = world.SpawnUnit(2, Tank, NavGrid.CellCenter(13, 10), Fix64.Zero, Quiet);
        Use(world, 14, world.GetPosition(tank), surgeon);
        Run(world, 3);
        Assert.False(world.IsAlive(tank));
        int before = world.UnitCount;
        Use(world, 12, NavGrid.CellCenter(13, 10), surgeon);
        Run(world, 3);
        Assert.Equal(before, world.UnitCount);

        int soldier = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(10, 13), Fix64.Zero, Quiet);
        Use(world, 14, world.GetPosition(soldier), surgeon);
        Run(world, 3);
        Assert.False(world.IsAlive(soldier));
        Assert.True(world.HasFallenNear(-1, NavGrid.CellCenter(10, 13), Fix64.FromInt(2)));
        Use(world, 12, NavGrid.CellCenter(10, 13), surgeon);
        Run(world, 3);
        Assert.Equal(before + 2, world.UnitCount);
        Assert.Equal(1, world.GetOwner(before + 1));
        Assert.Equal(Soldier, world.GetTypeId(before + 1));
    }

    [Fact]
    public void A_surgeon_brings_back_a_unit_that_just_fell_and_a_keg_buries_a_mine()
    {
        SimWorld world = Land();
        world.DefineUnitType(new UnitType(Soldier, Quiet, Walk, 0, 0, Barracks, 0, 0, 50, 0, 100));
        world.DefineAbility(new AbilityDefinition(12, AbilityKind.Revive, AbilityTarget.Ground) { Power = 80, Range = Fix64.FromInt(2), SharePercent = 50 });
        world.DefineAbility(new AbilityDefinition(13, AbilityKind.Rubble, AbilityTarget.Node) { Power = 0, Range = Fix64.FromInt(3), DurationTicks = 20 * Second });
        world.DefineAbility(new AbilityDefinition(14, AbilityKind.Ram, AbilityTarget.Enemy) { Power = 0, Range = Fix64.FromInt(30), Damage = 5000 });
        world.DefineCaster(Caster, 12);
        world.DefineCaster(Caster, 13);
        world.DefineCaster(Tank, 14);
        int surgeon = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int patient = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(14, 10), Fix64.Zero, Quiet);
        int killer = world.SpawnUnit(2, Tank, NavGrid.CellCenter(20, 10), Fix64.Zero, Quiet);

        // Nobody has fallen: surgery finds nothing and costs nothing.
        Use(world, 12, world.GetPosition(patient), surgeon);
        Run(world, 5 * Second);
        Assert.Equal(100, world.GetUnitPower(surgeon));

        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.UseAbility, new[] { killer }, world.GetPosition(patient), 14));
        Run(world, 3);
        Assert.False(world.IsAlive(patient));
        Assert.True(world.HasFallenNear(1, NavGrid.CellCenter(14, 10), Fix64.FromInt(2)));
        int before = world.UnitCount;
        Use(world, 12, NavGrid.CellCenter(14, 10), surgeon);
        Run(world, 3);
        Assert.Equal(before + 1, world.UnitCount);
        int revived = before;
        Assert.True(world.IsAlive(revived));
        Assert.Equal(1, world.GetOwner(revived));
        Assert.Equal(200, world.GetHitPoints(revived));
        Assert.False(world.HasFallenNear(1, NavGrid.CellCenter(14, 10), Fix64.FromInt(2)));
        Assert.True(world.GetUnitPower(surgeon) < 30);

        int mine = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(10, 20), Fix64.FromInt(2), 1000);
        Use(world, 13, NavGrid.CellCenter(10, 20), surgeon);
        Run(world, 12 * Second);
        Assert.True(world.IsNodeBlocked(mine));
        Run(world, 20 * Second);
        Assert.False(world.IsNodeBlocked(mine));
    }

    [Fact]
    public void Two_worlds_given_the_same_abilities_stay_in_step()
    {
        ulong Play()
        {
            SimWorld world = Land();
            world.DefineAbility(new AbilityDefinition(15, AbilityKind.Volcano, AbilityTarget.Ground)
            {
                Power = 0,
                Range = Fix64.FromInt(6),
                Radius = Fix64.FromInt(9),
                DurationTicks = 20 * Second,
                TickEvery = 2 * Second,
                Damage = 600,
                BlastRadius = Fix64.FromRatio(3, 2),
                BlastEdgePercent = 25,
            });
            world.DefineAbility(new AbilityDefinition(16, AbilityKind.Sicken, AbilityTarget.Ground)
            {
                Power = 0,
                Range = Fix64.FromInt(30),
                Radius = Fix64.FromInt(2),
                DurationTicks = 20 * Second,
                TickDamage = 20,
                TickEvery = 3 * Second,
                SpreadPercent = 50,
            });
            world.DefineCaster(Caster, 15);
            world.DefineCaster(Caster, 16);
            int sorcerer = world.SpawnUnit(1, Caster, NavGrid.CellCenter(8, 10), Walk, Quiet);
            for (int i = 0; i < 8; i++)
            {
                world.SpawnUnit(2, Soldier, NavGrid.CellCenter(14 + (i % 4), 9 + (i / 4)), Fix64.Zero, new UnitStats(3000, 0, Fix64.Zero, Fix64.FromInt(3), 20));
            }

            Use(world, 15, NavGrid.CellCenter(15, 10), sorcerer);
            Run(world, 2 * Second);
            Use(world, 16, NavGrid.CellCenter(14, 9), sorcerer);
            Run(world, 25 * Second);
            int hurt = 0;
            int total = 0;
            for (int unit = 1; unit <= 8; unit++)
            {
                hurt += world.GetHitPoints(unit) < 3000 ? 1 : 0;
                total += world.GetHitPoints(unit);
            }

            Assert.True(hurt >= 4);
            Assert.True(total < 8 * 3000 - 3000);
            return world.ComputeChecksum();
        }

        Assert.Equal(Play(), Play());
    }

    [Fact]
    public void A_unit_on_Autoattack_uses_its_ability_whenever_it_can_until_it_is_turned_off()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(1, AbilityKind.Whirl, AbilityTarget.None) { Power = 100, Range = Fix64.One, Damage = 30 });
        world.DefineAbility(new AbilityDefinition(2, AbilityKind.Revive, AbilityTarget.Ground) { Power = 10, Range = Fix64.FromInt(4) });
        world.DefineCaster(Caster, 1);
        world.DefineCaster(Caster, 2);
        // Its Power comes back in five seconds.
        world.DefineUnitPower(Caster, 100, Fix64.FromInt(20));
        int highlander = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int plain = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(30, 30), Walk, Quiet);
        int near = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(11, 10), Fix64.Zero, Quiet);
        Assert.True(world.MayAutoAbility(1));
        Assert.False(world.MayAutoAbility(2));
        Assert.False(world.MayAutoAbility(99));

        // Left alone, it does not use it.
        Run(world, 3 * Second);
        Assert.Equal(400, world.GetHitPoints(near));

        // Another player cannot switch it on, a unit without the ability does not take it,
        // and an ability that needs the player's choice stays off.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.AutoAbility, new[] { highlander }, new FixVector2(Fix64.One, Fix64.Zero), 1));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AutoAbility, new[] { plain }, new FixVector2(Fix64.One, Fix64.Zero), 1));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AutoAbility, new[] { highlander }, new FixVector2(Fix64.One, Fix64.Zero), 2));
        world.Step();
        Assert.False(world.IsAutoAbility(highlander, 1));
        Assert.False(world.IsAutoAbility(plain, 1));
        Assert.False(world.IsAutoAbility(highlander, 2));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AutoAbility, new[] { highlander }, new FixVector2(Fix64.One, Fix64.Zero), 1));
        Run(world, 2 * Second);
        Assert.True(world.IsAutoAbility(highlander, 1));
        Assert.Equal(370, world.GetHitPoints(near));
        Assert.Single(world.AbilityUses);

        // Once its Power is back it strikes again, without being told.
        Run(world, 5 * Second);
        Assert.Equal(340, world.GetHitPoints(near));

        // Turned off, it stops.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AutoAbility, new[] { highlander }, FixVector2.Zero, 1));
        Run(world, 6 * Second);
        Assert.False(world.IsAutoAbility(highlander, 1));
        Assert.Equal(340, world.GetHitPoints(near));
    }

    [Fact]
    public void Autoattack_aims_an_ability_at_the_enemy_in_sight_and_only_at_what_it_works_on()
    {
        SimWorld world = Land();
        world.DefineAbility(new AbilityDefinition(3, AbilityKind.Ram, AbilityTarget.Enemy) { Power = 100, Damage = 150, TargetTypes = new SortedSet<int> { Tank } });
        world.DefineCaster(Caster, 3);
        int sergeant = world.SpawnUnit(1, Caster, NavGrid.CellCenter(10, 10), Walk, Quiet);
        int soldier = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(13, 10), Fix64.Zero, Quiet);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AutoAbility, new[] { sergeant }, new FixVector2(Fix64.One, Fix64.Zero), 3));
        Run(world, 4 * Second);
        // A foot soldier is nothing the ability works on: it is kept.
        Assert.Equal(400, world.GetHitPoints(soldier));
        Assert.Empty(world.AbilityUses);

        int tank = world.SpawnUnit(2, Tank, NavGrid.CellCenter(10, 14), Fix64.Zero, Quiet);
        Run(world, 8 * Second);
        Assert.Equal(249, world.GetHitPoints(tank));
        Assert.Equal(400, world.GetHitPoints(soldier));
    }
}
