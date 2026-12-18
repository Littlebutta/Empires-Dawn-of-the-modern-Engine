using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class GarrisonTests
{
    private const int Hall = 100;
    private const int House = 101;
    private const int Settlement = 102;
    private const int Fortress = 103;
    private const int Pillbox = 104;
    private const int Carrier = 105;
    private const int Worker = 7;
    private const int Rifleman = 8;
    private const int Tank = 9;

    private static SimWorld World()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.DefineBuildingType(new BuildingType(Hall, 3000, Fix64.FromInt(1), Fix64.FromInt(9), Worker, 0, 0, 0, 0, 10, 1, 1, true));
        world.DefineBuildingType(new BuildingType(House, 100, Fix64.FromInt(1), Fix64.FromInt(2), Worker, 0, 0, 0, 0, 10, 0, 0, false));
        world.DefineBuildingType(new BuildingType(Settlement, 1000, Fix64.FromInt(1), Fix64.FromInt(4), Worker, 0, 0, 0, 0, 10, 1, 1, true));
        world.DefineBuildingType(new BuildingType(Fortress, 5000, Fix64.FromInt(1), Fix64.FromInt(4), Worker, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineBuildingType(new BuildingType(Pillbox, 1000, Fix64.FromInt(1), Fix64.FromInt(9), Worker, 0, 0, 0, 0, 10, 0, 0, false));
        world.DefineUnitType(new UnitType(Worker, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20), Fix64.FromInt(2), 10, 20, Hall, 0, 0, 0, 0, 2));
        world.DefineUnitType(new UnitType(Rifleman, new UnitStats(100, 10, Fix64.FromInt(5), Fix64.FromInt(6), 20), Fix64.FromInt(2), 0, 0, Hall, 0, 0, 0, 0, 2));
        return world;
    }

    private static int Citizen(SimWorld world, int x, int y)
    {
        int unit = world.SpawnUnit(1, Worker, NavGrid.CellCenter(x, y), Fix64.FromInt(2), new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
        world.MakeGatherer(unit, 10, 20);
        return unit;
    }

    private static int Soldier(SimWorld world, int player, int x, int y) =>
        world.SpawnUnit(player, Rifleman, NavGrid.CellCenter(x, y), Fix64.FromInt(2), new UnitStats(100, 10, Fix64.FromInt(5), Fix64.FromInt(6), 20));

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void Six_citizens_make_a_settlement_a_town_centre_and_stay_in_it()
    {
        SimWorld world = World();
        world.DefineSettlement(Settlement, Hall);
        int settlement = world.SpawnUnit(1, Settlement, NavGrid.CellCenter(20, 20), Fix64.Zero, new UnitStats(1000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        var citizens = new int[7];
        for (int i = 0; i < citizens.Length; i++)
        {
            citizens[i] = Citizen(world, 14 + i, 26);
        }

        int soldier = Soldier(world, 1, 24, 26);
        world.Step();
        Assert.True(world.IsSettlement(settlement));
        Assert.True(world.MayRide(citizens[0], settlement));
        // Soldiers do not settle.
        Assert.False(world.MayRide(soldier, settlement));
        Assert.Equal(8, world.GetPopulation(1));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { citizens[0], citizens[1], citizens[2], soldier }, FixVector2.Zero, settlement));
        Run(world, 200);
        Assert.Equal(3, world.GetSettlers(settlement));
        Assert.Equal(Settlement, world.GetTypeId(settlement));
        // Settled citizens are gone without having died, and no longer count as people.
        Assert.False(world.IsAlive(citizens[0]));
        Assert.True(world.HasLeftMap(citizens[0]));
        Assert.True(world.IsAlive(soldier));
        Assert.Equal(5, world.GetPopulation(1));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { citizens[3], citizens[4], citizens[5], citizens[6] }, FixVector2.Zero, settlement));
        Run(world, 200);
        // The sixth makes it a town centre; the seventh stays a citizen.
        Assert.Equal(Hall, world.GetTypeId(settlement));
        Assert.Equal(3000, world.GetMaxHitPoints(settlement));
        Assert.False(world.IsSettlement(settlement));
        int left = 0;
        foreach (int citizen in citizens)
        {
            left += world.IsAlive(citizen) ? 1 : 0;
        }

        Assert.Equal(1, left);
        Assert.Equal(2, world.GetPopulation(1));
    }

    [Fact]
    public void The_town_bell_sends_citizens_into_houses_and_back_to_their_work()
    {
        SimWorld world = World();
        world.DefineGarrison(House, 2, GarrisonRiders.Citizens);
        world.AddDropSite(1, NavGrid.CellCenter(10, 10), Fix64.FromInt(3));
        int mine = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(14, 10), Fix64.FromInt(2), 5000);
        int house = world.SpawnUnit(1, House, NavGrid.CellCenter(20, 14), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(2), 1));
        int miner = Citizen(world, 14, 12);
        int idle = Citizen(world, 18, 16);
        int third = Citizen(world, 30, 30);
        int soldier = Soldier(world, 1, 22, 16);
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { miner }, FixVector2.Zero, mine));
        Run(world, 40);
        Assert.Equal(mine, world.GetGatherNode(miner));
        Assert.True(world.IsBellHouse(house));
        Assert.False(world.HasRungBell(1));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, 1));
        Run(world, 300);
        // The house holds two: the two nearest go in, and nothing can hit them there.
        Assert.True(world.IsAboard(miner));
        Assert.True(world.IsAboard(idle));
        Assert.False(world.IsAboard(third));
        Assert.False(world.IsAboard(soldier));
        Assert.True(world.HasRungBell(1));
        Assert.Equal(2, world.GetPassengers(house).Count);

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, 0));
        Run(world, 5);
        Assert.False(world.IsAboard(miner));
        Assert.False(world.IsAboard(idle));
        Assert.False(world.HasRungBell(1));
        // The miner goes back to its mine; the one that stood idle stays idle.
        Assert.Equal(mine, world.GetGatherNode(miner));
        Assert.Equal(-1, world.GetGatherNode(idle));
    }

    [Fact]
    public void Troops_in_a_fortress_are_off_the_population_count_and_come_out_when_it_falls()
    {
        SimWorld world = World();
        world.DefineGarrison(Fortress, 40, GarrisonRiders.Any, freesRoom: true);
        int fortress = world.SpawnUnit(1, Fortress, NavGrid.CellCenter(20, 20), Fix64.Zero, new UnitStats(200, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int first = Soldier(world, 1, 18, 24);
        int second = Soldier(world, 1, 22, 24);
        world.Step();
        Assert.Equal(2, world.GetPopulation(1));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { first, second }, FixVector2.Zero, fortress));
        Run(world, 200);
        Assert.Equal(2, world.GetPassengers(fortress).Count);
        Assert.Equal(0, world.GetPopulation(1));

        // Unload puts them beside the fortress, and they count again.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Unload, new[] { fortress }, world.GetPosition(fortress)));
        Run(world, 5);
        Assert.Empty(world.GetPassengers(fortress));
        Assert.Equal(2, world.GetPopulation(1));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { first, second }, FixVector2.Zero, fortress));
        Run(world, 200);
        Assert.Equal(2, world.GetPassengers(fortress).Count);
        int raider = world.SpawnUnit(2, Tank, NavGrid.CellCenter(23, 20), Fix64.Zero, new UnitStats(4000, 150, Fix64.FromInt(4), Fix64.FromInt(6), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Attack, new[] { raider }, default, fortress));
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 6 && world.IsAlive(fortress); tick++)
        {
            world.Step();
        }

        Run(world, 2);
        Assert.False(world.IsAlive(fortress));
        Assert.True(world.IsAlive(first));
        Assert.True(world.IsAlive(second));
        Assert.False(world.IsAboard(first));
    }

    [Fact]
    public void Soldiers_who_climb_cliffs_still_go_into_a_pillbox()
    {
        // In the game every soldier crosses cliffs or forests, so it walks a rough-ground grid of
        // its own; that alone kept them all out of every pillbox, house and transport.
        SimWorld world = World();
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        world.SetRoughGrid(GroundPass.Cliffs, new NavGrid(40, 40, walkable));
        world.DefineGroundPass(Rifleman, GroundPass.Cliffs);
        world.DefineGarrison(Pillbox, 8, GarrisonRiders.Listed, new[] { Rifleman }, addsFire: true);
        int pillbox = world.SpawnUnit(1, Pillbox, NavGrid.CellCenter(20, 20), Fix64.Zero, new UnitStats(1000, 0, Fix64.FromInt(8), Fix64.FromInt(9), 20));
        int soldier = Soldier(world, 1, 18, 23);
        Assert.True(world.MayRide(soldier, pillbox));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { soldier }, FixVector2.Zero, pillbox));
        Run(world, 200);
        Assert.Single(world.GetPassengers(pillbox));
    }

    [Fact]
    public void A_pillbox_shoots_only_with_soldiers_inside_and_a_land_carrier_takes_them_along()
    {
        SimWorld world = World();
        world.DefineGarrison(Pillbox, 8, GarrisonRiders.Listed, new[] { Rifleman }, addsFire: true);
        world.DefineGarrison(Carrier, 8, GarrisonRiders.Listed, new[] { Rifleman });
        int pillbox = world.SpawnUnit(1, Pillbox, NavGrid.CellCenter(20, 20), Fix64.Zero, new UnitStats(1000, 0, Fix64.FromInt(8), Fix64.FromInt(9), 20));
        int enemy = world.SpawnUnit(2, Tank, NavGrid.CellCenter(25, 20), Fix64.Zero, new UnitStats(4000, 0, Fix64.Zero, Fix64.FromInt(2), 20));
        int first = Soldier(world, 1, 18, 23);
        int second = Soldier(world, 1, 19, 23);
        int worker = Citizen(world, 20, 23);
        Run(world, 100);
        // Empty, it cannot attack.
        Assert.Equal(0, world.GetAttackDamage(pillbox));
        Assert.Equal(4000, world.GetHitPoints(enemy));
        Assert.False(world.MayRide(worker, pillbox));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { first, second, worker }, FixVector2.Zero, pillbox));
        Run(world, 200);
        Assert.Equal(2, world.GetPassengers(pillbox).Count);
        // Each adds its own damage at the pillbox's rate of fire.
        Assert.Equal(20, world.GetAttackDamage(pillbox));
        Assert.True(world.GetHitPoints(enemy) < 4000);

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Unload, new[] { pillbox }, world.GetPosition(pillbox)));
        Run(world, 5);
        Assert.Equal(0, world.GetAttackDamage(pillbox));

        // A carrier on land takes soldiers where it goes and sets them down there.
        int carrier = world.SpawnUnit(1, Carrier, NavGrid.CellCenter(10, 30), Fix64.FromInt(3), new UnitStats(1100, 0, Fix64.Zero, Fix64.FromInt(6), 20));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, new[] { first, second }, FixVector2.Zero, carrier));
        Run(world, 400);
        Assert.Equal(2, world.GetPassengers(carrier).Count);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Unload, new[] { carrier }, NavGrid.CellCenter(34, 34)));
        Run(world, 400);
        Assert.Empty(world.GetPassengers(carrier));
        Assert.True(world.GetPosition(first).X > Fix64.FromInt(28));
        Assert.True(world.GetPosition(first).Y > Fix64.FromInt(28));
    }

    [Fact]
    public void Watchmen_inside_a_town_centre_let_it_see_farther()
    {
        SimWorld world = World();
        world.DefineGarrison(Hall, 10, GarrisonRiders.Citizens);
        world.DefineGarrison(House, 10, GarrisonRiders.Citizens);
        world.SetCivPowers(1, CivPowers.Watchmen);
        var stats = new UnitStats(3000, 0, Fix64.Zero, Fix64.FromInt(9), 1);
        int hall = world.SpawnUnit(1, Hall, NavGrid.CellCenter(20, 20), Fix64.Zero, stats);
        int house = world.SpawnUnit(1, House, NavGrid.CellCenter(30, 20), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(2), 1));
        int other = world.SpawnUnit(2, Hall, NavGrid.CellCenter(8, 8), Fix64.Zero, stats);
        var inHall = new[] { Citizen(world, 18, 23), Citizen(world, 19, 23), Citizen(world, 20, 23), Citizen(world, 21, 23) };
        var inHouse = new[] { Citizen(world, 30, 23), Citizen(world, 31, 23) };
        int soldier = Soldier(world, 1, 22, 23);
        world.Step();
        Assert.Equal(Fix64.FromInt(9), world.GetSight(hall));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, inHall, FixVector2.Zero, hall));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, inHouse, FixVector2.Zero, house));
        Run(world, 200);
        Assert.Equal(4, world.GetPassengers(hall).Count);
        Assert.Equal(2, world.GetPassengers(house).Count);
        // Four workers, half a tile each; a house sees no farther for those in it.
        Assert.Equal(Fix64.FromInt(11), world.GetSight(hall));
        Assert.Equal(Fix64.FromInt(2), world.GetSight(house));
        Assert.Equal(Fix64.FromInt(9), world.GetSight(other));
        Assert.True(world.IsAlive(soldier));

        // Without the power the workers inside change nothing.
        world.SetCivPowers(1, CivPowers.None);
        Assert.Equal(Fix64.FromInt(9), world.GetSight(hall));
    }
}
