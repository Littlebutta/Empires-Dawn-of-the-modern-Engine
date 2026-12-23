using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class WeaponTests
{
    // Families (rows) and weapon classes (columns) of a small damage table.
    private const int InfantryFamily = 0;
    private const int BuildingFamily = 1;
    private const int AircraftFamily = 2;
    private const int SwordClass = 0;
    private const int GunClass = 1;
    private const int BombClass = 2;

    private const int Swordsman = 10;
    private const int Gunner = 11;
    private const int Bomber = 12;
    private const int House = 13;
    private const int Plane = 14;
    private const int Airport = 15;
    private const int Mortar = 16;

    private static SimWorld Open()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.DefineDamageTable(new int[,]
        {
            // sword, gun, bomb
            { 100, 100, 100 }, // infantry
            { 50, 100, 200 },  // building
            { 0, 0, 0 },       // aircraft: nothing here can hurt it
        });
        world.DefineWeaponLookup(type => type switch
        {
            Swordsman => new WeaponInfo(InfantryFamily, SwordClass),
            Gunner => new WeaponInfo(InfantryFamily, GunClass, Fix64.FromRatio(3, 2), 50),
            Bomber => new WeaponInfo(AircraftFamily, BombClass, Fix64.FromRatio(7, 5), 25, 8, true),
            Plane => new WeaponInfo(AircraftFamily, -1),
            House => new WeaponInfo(BuildingFamily, -1),
            Mortar => new WeaponInfo(InfantryFamily, GunClass, MinimumRange: Fix64.FromInt(3)),
            _ => null,
        });
        return world;
    }

    private static UnitStats Dummy(int hitPoints = 1000) => new(hitPoints, 0, Fix64.Zero, Fix64.Zero, 1);

    [Fact]
    public void The_family_table_scales_damage_and_a_zero_means_the_target_cannot_be_hurt()
    {
        SimWorld world = Open();
        var sword = new UnitStats(100, 40, Fix64.One, Fix64.FromInt(8), 10);
        int knight = world.SpawnUnit(1, Swordsman, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), sword);
        int house = world.SpawnUnit(2, House, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy());
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { knight }, FixVector2.Zero, house));
        for (int i = 0; i < 25; i++)
        {
            world.Step();
        }

        int lost = 1000 - world.GetHitPoints(house);
        Assert.True(lost > 0 && lost % 20 == 0, $"each blow should take 20 (half of 40), took {lost} in all");

        // A plane cannot be hurt by a sword: the order is refused and nothing is picked on its own either.
        int plane = world.SpawnUnit(2, Plane, NavGrid.CellCenter(10, 11), Fix64.Zero, Dummy());
        int other = world.SpawnUnit(1, Swordsman, NavGrid.CellCenter(10, 12), Fix64.FromInt(2), sword);
        Assert.False(world.CanHarm(other, plane));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { other }, FixVector2.Zero, plane));
        for (int i = 0; i < 60; i++)
        {
            world.Step();
        }

        Assert.Equal(1000, world.GetHitPoints(plane));
        Assert.NotEqual(plane, world.GetTarget(other));
    }

    [Fact]
    public void The_family_table_is_read_by_type_for_estimates()
    {
        SimWorld world = Open();
        Assert.Equal(50, world.TypeDamagePercent(Swordsman, House));
        Assert.Equal(200, world.TypeDamagePercent(Bomber, House));
        Assert.Equal(0, world.TypeDamagePercent(Gunner, Plane));
        Assert.Equal(100, world.TypeDamagePercent(Gunner, Swordsman));

        // No weapon, or a type the tables do not know: the whole attack.
        Assert.Equal(100, world.TypeDamagePercent(Plane, Swordsman));
        Assert.Equal(100, world.TypeDamagePercent(Swordsman, 99));
    }

    [Fact]
    public void A_shot_with_a_blast_hurts_enemies_around_its_target_fully_but_spares_its_own_side()
    {
        SimWorld world = Open();
        var gun = new UnitStats(100, 100, Fix64.FromInt(8), Fix64.FromInt(10), 40, 0, Fix64.FromRatio(1, 2), 100);
        int gunner = world.SpawnUnit(1, Gunner, NavGrid.CellCenter(5, 10), Fix64.Zero, gun);
        int target = world.SpawnUnit(2, Swordsman, NavGrid.CellCenter(12, 10), Fix64.Zero, Dummy());
        int beside = world.SpawnUnit(2, Swordsman, NavGrid.CellCenter(13, 10), Fix64.Zero, Dummy());
        int faraway = world.SpawnUnit(2, Swordsman, NavGrid.CellCenter(16, 10), Fix64.Zero, Dummy());
        int friend = world.SpawnUnit(1, Swordsman, NavGrid.CellCenter(12, 11), Fix64.Zero, Dummy());
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { gunner }, FixVector2.Zero, target));
        for (int i = 0; i < 30; i++)
        {
            world.Step();
        }

        Assert.Equal(900, world.GetHitPoints(target));
        // The whole blow lands on everything inside the blast, as in the original program.
        Assert.Equal(900, world.GetHitPoints(beside));
        Assert.Equal(1000, world.GetHitPoints(faraway));
        Assert.Equal(1000, world.GetHitPoints(friend));
    }

    [Fact]
    public void A_bomber_drops_a_stick_of_bombs_that_blast_the_ground_then_goes_home_to_load_more()
    {
        SimWorld world = Open();
        world.DefineAircraft(Bomber, 120);
        world.DefineAirbase(Airport);
        world.DefineBuildingType(new BuildingType(Airport, 800, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        world.SpawnUnit(1, Airport, NavGrid.CellCenter(3, 3), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        var bombs = new UnitStats(1125, 165, Fix64.FromRatio(1, 4), Fix64.FromInt(8), 15, 0, Fix64.FromRatio(1, 4), 199);
        int bomber = world.SpawnUnit(1, Bomber, NavGrid.CellCenter(10, 30), Fix64.FromRatio(11, 10), bombs);
        int house = world.SpawnUnit(2, House, NavGrid.CellCenter(25, 30), Fix64.Zero, Dummy(5000));
        world.SetRadius(house, Fix64.One);
        int ownHouse = world.SpawnUnit(1, House, NavGrid.CellCenter(24, 31), Fix64.Zero, Dummy(5000));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { bomber }, FixVector2.Zero, house));

        int dropped = 0;
        int seenTick = -1;
        for (int i = 0; i < 60 * SimWorld.TicksPerSecond && !world.IsOutOfBombs(bomber); i++)
        {
            world.Step();
            foreach (Projectile shot in world.Projectiles)
            {
                if (shot.Dropped && shot.LaunchTick > seenTick)
                {
                    seenTick = shot.LaunchTick;
                    dropped++;
                }
            }
        }

        Assert.Equal(8, dropped);
        Assert.True(world.IsOutOfBombs(bomber));
        for (int i = 0; i < SimWorld.BombFallTicks + 2; i++)
        {
            world.Step();
        }

        // Bombs do double damage to buildings; several of the eight land on or near it.
        int lost = 5000 - world.GetHitPoints(house);
        Assert.True(lost >= 330 * 3, $"the house lost only {lost}");

        // Bombs hurt everything they fall on, the bomber's own side too.
        Assert.True(world.GetHitPoints(ownHouse) < 5000);
        Assert.Equal(-1, world.GetTarget(bomber));
    }

    [Fact]
    public void A_gun_with_a_shortest_range_backs_off_from_a_target_that_is_too_close_then_fires()
    {
        SimWorld world = Open();
        var gun = new UnitStats(100, 50, Fix64.FromInt(8), Fix64.FromInt(10), 20);
        int mortar = world.SpawnUnit(1, Mortar, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), gun);
        int target = world.SpawnUnit(2, Swordsman, NavGrid.CellCenter(11, 10), Fix64.Zero, Dummy());
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { mortar }, FixVector2.Zero, target));
        for (int i = 0; i < 10; i++)
        {
            world.Step();
        }

        Assert.Equal(1000, world.GetHitPoints(target));
        for (int i = 0; i < 200; i++)
        {
            world.Step();
        }

        Assert.True((world.GetPosition(mortar) - world.GetPosition(target)).Length >= Fix64.FromInt(3));
        Assert.True(world.GetHitPoints(target) < 1000);
    }
}
