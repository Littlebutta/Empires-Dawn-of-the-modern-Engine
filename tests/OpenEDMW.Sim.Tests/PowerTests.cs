using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class PowerTests
{
    private const int Citizen = 833;
    private const int House = 1485;
    private const int TownCenter = 1078;
    private const int Soldier = 900;
    private static readonly UnitStats SoldierStats = new(100, 50, Fix64.One, Fix64.FromInt(5), 20);

    private static SimWorld World()
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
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
    public void TheMasonsGuildFinishesABuildingItsBuilderLeft()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.MasonsGuild);
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 10), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        Run(world, 20);
        int house = 1;
        Assert.True(world.IsUnderConstruction(house));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { builder }, NavGrid.CellCenter(2, 28)));
        Run(world, 400 * 3);
        Assert.False(world.IsUnderConstruction(house));
    }

    [Fact]
    public void AnEnglishBuildingNobodyStartedWaitsForAWorker()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.MasonsGuild);
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(2, 28), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        int house = 1;
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { builder }, default, -1));
        Run(world, 400 * 3);
        Assert.True(world.IsUnderConstruction(house));
        Assert.Equal(0, world.GetBuildProgressPermille(house));
    }

    [Fact]
    public void BondservantsBringACitizenForEachEnemyCitizenKilled()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Bondservants);
        world.DefineUnitType(new UnitType(Citizen, new UnitStats(25, 0, Fix64.One, Fix64.FromInt(4), 20), Fix64.FromInt(3), 10, 10, TownCenter, 0, 0, 50, 0, 10));
        world.SpawnUnit(1, TownCenter, NavGrid.CellCenter(4, 4), Fix64.Zero);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(20, 20), Fix64.FromInt(2), SoldierStats);
        int victim = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(21, 20), Fix64.FromInt(3), new UnitStats(25, 0, Fix64.One, Fix64.FromInt(4), 20));
        world.MakeGatherer(victim, 1000, 10);
        int before = world.UnitCount;
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { soldier }, default, victim));
        Run(world, 100);
        Assert.False(world.IsAlive(victim));
        Assert.Equal(before + 1, world.UnitCount);
        Assert.Equal(1, world.GetOwner(before));
    }

    [Fact]
    public void MartialArtsQuickensThenTiresAndRests()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.MartialArts);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(20, 20), Fix64.FromInt(2), SoldierStats);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.UsePower, new[] { soldier }, default, (int)PowerKind.MartialArts));
        world.Step();
        Assert.True(world.IsDrilled(soldier));
        Assert.True(world.GetPowerRest(1, PowerKind.MartialArts) > 0);
        Run(world, 15 * SimWorld.TicksPerSecond);
        Assert.False(world.IsDrilled(soldier));
        Assert.True(world.IsTired(soldier));

        // Without the power, nothing happens.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.UsePower, new[] { soldier }, default, (int)PowerKind.Monsoon));
        world.Step();
        Assert.Empty(world.Storms);
    }

    [Fact]
    public void AMonsoonSlowsTheEnemyUnderIt()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Monsoon);
        int citizen = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), SoldierStats);
        world.MakeGatherer(citizen, 10, 20);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(14, 10), Fix64.FromInt(2), SoldierStats);
        int own = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(14, 11), Fix64.FromInt(2), SoldierStats);
        int far = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(40, 40), Fix64.FromInt(2), SoldierStats);

        // Called on a place far away, the rain falls at the edge of the citizen's reach.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { citizen }, NavGrid.CellCenter(30, 10), (int)PowerKind.Monsoon));
        world.Step();
        SimWorld.Storm storm = Assert.Single(world.Storms);
        Assert.True(storm.Rain);
        Assert.Equal(NavGrid.CellCenter(16, 10).X, storm.Centre.X);
        Assert.True(world.IsRainedOn(enemy));
        Assert.False(world.IsRainedOn(own));
        Assert.False(world.IsRainedOn(far));
        Assert.True(world.GetPowerRest(1, PowerKind.Monsoon) > 0);
        Run(world, 31 * SimWorld.TicksPerSecond);
        Assert.Empty(world.Storms);
        Assert.False(world.IsRainedOn(enemy));
    }
}
