using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class NoFightTests
{
    private const int Soldier = 5;
    private const int Sas = 747;
    private const int AmphibiousTank = 804;
    private const int Musketeer = 861;
    private const int Size = 40;

    /// <summary>Land west of the first sea column, sea up to the last one, and land again east of it.</summary>
    private static SimWorld Sea(int firstSea, int lastSea)
    {
        var land = new bool[Size * Size];
        var sea = new bool[Size * Size];
        var both = new bool[Size * Size];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool wet = x >= firstSea && x <= lastSea;
                land[(y * Size) + x] = !wet;
                sea[(y * Size) + x] = wet;
                both[(y * Size) + x] = true;
            }
        }

        var world = new SimWorld(new NavGrid(Size, Size, land));
        world.SetWaterGrids(new NavGrid(Size, Size, sea), new NavGrid(Size, Size, both));
        world.DefineSwimmer(Sas, 60);
        world.DefineSwimmer(AmphibiousTank, 60);
        world.DefineWaterFighter(AmphibiousTank);
        return world;
    }

    /// <summary>Open land with a belt of forest in columns 10 to 13.</summary>
    private static SimWorld Woods()
    {
        bool[] Cells(bool forests)
        {
            var cells = new bool[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    cells[(y * Size) + x] = x < 10 || x > 13 || forests;
                }
            }

            return cells;
        }

        var world = new SimWorld(new NavGrid(Size, Size, Cells(false)));
        world.SetRoughGrid(GroundPass.Forests, new NavGrid(Size, Size, Cells(true)));
        world.DefineHumanType(Soldier);
        world.DefineHumanType(Musketeer);
        world.DefineForestShy(Musketeer);
        world.SetCivPowers(1, CivPowers.Partisans);
        return world;
    }

    private static readonly UnitStats Gun = new(200, 10, Fix64.FromInt(5), Fix64.FromInt(8), 10);
    private static readonly UnitStats Dummy = new(1000, 0, Fix64.Zero, Fix64.FromInt(2), 10);

    private static void Attack(SimWorld world, int unit, int target) =>
        world.Enqueue(new PlayerCommand(world.Tick, world.GetOwner(unit), CommandType.Attack, new[] { unit }, world.GetPosition(target), target));

    /// <summary>Steps until the target is first hurt; the number of ticks that took, or -1 for never.</summary>
    private static int TicksToFirstBlood(SimWorld world, int target, int seconds)
    {
        int full = world.GetHitPoints(target);
        for (int tick = 1; tick <= seconds * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            if (world.GetHitPoints(target) < full)
            {
                return tick;
            }
        }

        return -1;
    }

    [Fact]
    public void A_swimmer_in_the_water_holds_its_fire_until_it_is_ashore()
    {
        SimWorld world = Sea(20, 29);
        int sas = world.SpawnUnit(1, Sas, NavGrid.CellCenter(27, 10), Fix64.FromInt(2), Gun);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(31, 10), Fix64.Zero, Dummy);
        Assert.True(world.IsSwimming(sas));
        Assert.True(world.IsUnarmedHere(sas));

        // Four tiles away with a gun that reaches five: in range, but afloat.
        Attack(world, sas, enemy);
        int ticks = TicksToFirstBlood(world, enemy, 20);
        Assert.True(ticks > SimWorld.TicksPerSecond, $"first blow after {ticks} ticks");
        Assert.False(world.IsSwimming(sas));
        Assert.False(world.IsUnarmedHere(sas));
        Assert.True(world.GetPosition(sas).X >= Fix64.FromInt(30));
    }

    [Fact]
    public void The_amphibious_tank_fires_from_the_water()
    {
        SimWorld world = Sea(20, 29);
        int tank = world.SpawnUnit(1, AmphibiousTank, NavGrid.CellCenter(27, 10), Fix64.FromInt(2), Gun);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(31, 10), Fix64.Zero, Dummy);
        Assert.True(world.IsSwimming(tank));
        Assert.False(world.IsUnarmedHere(tank));

        Attack(world, tank, enemy);
        int ticks = TicksToFirstBlood(world, enemy, 20);
        Assert.InRange(ticks, 1, SimWorld.TicksPerSecond);
        Assert.True(world.IsSwimming(tank));
    }

    [Fact]
    public void A_swimmer_in_the_water_looks_for_no_enemy_but_the_tank_does()
    {
        SimWorld world = Sea(20, 29);
        int sas = world.SpawnUnit(1, Sas, NavGrid.CellCenter(27, 10), Fix64.FromInt(2), Gun);
        int tank = world.SpawnUnit(1, AmphibiousTank, NavGrid.CellCenter(27, 20), Fix64.FromInt(2), Gun);
        int nearSas = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(31, 10), Fix64.Zero, Dummy);
        int nearTank = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(31, 20), Fix64.Zero, Dummy);
        for (int i = 0; i < 5 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }

        Assert.Equal(-1, world.GetTarget(sas));
        Assert.Equal(1000, world.GetHitPoints(nearSas));
        Assert.Equal(NavGrid.CellCenter(27, 10), world.GetPosition(sas));
        Assert.True(world.GetHitPoints(nearTank) < 1000);
    }

    [Fact]
    public void A_ship_far_out_at_sea_is_no_target_for_a_swimmer()
    {
        SimWorld world = Sea(10, 39);
        int sas = world.SpawnUnit(1, Sas, NavGrid.CellCenter(5, 10), Fix64.FromInt(2), Gun);
        int ship = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(25, 10), Fix64.Zero, Dummy);
        Attack(world, sas, ship);
        for (int i = 0; i < 20 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }

        Assert.Equal(-1, world.GetTarget(sas));
        Assert.Equal(1000, world.GetHitPoints(ship));
        Assert.False(world.IsSwimming(sas));
    }

    [Fact]
    public void A_swimmer_on_the_shore_shoots_a_ship_within_its_reach()
    {
        SimWorld world = Sea(10, 39);
        int sas = world.SpawnUnit(1, Sas, NavGrid.CellCenter(9, 10), Fix64.FromInt(2), Gun);
        int ship = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(13, 10), Fix64.Zero, Dummy);
        Attack(world, sas, ship);
        int ticks = TicksToFirstBlood(world, ship, 10);
        Assert.InRange(ticks, 1, SimWorld.TicksPerSecond);
        Assert.False(world.IsSwimming(sas));
    }

    [Fact]
    public void A_french_gunman_among_the_trees_walks_out_before_he_fires()
    {
        SimWorld world = Woods();
        int gunman = world.SpawnUnit(1, Musketeer, NavGrid.CellCenter(11, 10), Fix64.FromInt(2), Gun);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(7, 10), Fix64.Zero, Dummy);
        Assert.True(world.IsUnarmedHere(gunman));

        Attack(world, gunman, enemy);
        int ticks = TicksToFirstBlood(world, enemy, 20);
        Assert.True(ticks > SimWorld.TicksPerSecond / 2, $"first shot after {ticks} ticks");
        Assert.False(world.IsUnarmedHere(gunman));
        Assert.True(world.GetPosition(gunman).X < Fix64.FromInt(10));
    }

    [Fact]
    public void Other_people_fire_from_among_the_trees_and_a_gunman_there_looks_for_no_enemy()
    {
        SimWorld world = Woods();
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(11, 10), Fix64.FromInt(2), Gun);
        int gunman = world.SpawnUnit(1, Musketeer, NavGrid.CellCenter(11, 25), Fix64.FromInt(2), Gun);
        int nearSoldier = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(7, 10), Fix64.Zero, Dummy);
        int nearGunman = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(7, 25), Fix64.Zero, Dummy);
        for (int i = 0; i < 5 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }

        Assert.True(world.GetHitPoints(nearSoldier) < 1000);
        Assert.Equal(NavGrid.CellCenter(11, 10), world.GetPosition(soldier));
        Assert.Equal(1000, world.GetHitPoints(nearGunman));
        Assert.Equal(-1, world.GetTarget(gunman));
        Assert.Equal(NavGrid.CellCenter(11, 25), world.GetPosition(gunman));
    }

    [Fact]
    public void A_gunman_whose_player_has_no_partisans_fights_as_before()
    {
        SimWorld world = Woods();
        world.SetCivPowers(1, CivPowers.None);
        int gunman = world.SpawnUnit(1, Musketeer, NavGrid.CellCenter(9, 10), Fix64.FromInt(2), Gun);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(5, 10), Fix64.Zero, Dummy);
        Assert.False(world.IsUnarmedHere(gunman));
        int ticks = TicksToFirstBlood(world, enemy, 10);
        Assert.InRange(ticks, 1, 2 * SimWorld.TicksPerSecond);
        Assert.Equal(NavGrid.CellCenter(9, 10), world.GetPosition(gunman));
    }
}
