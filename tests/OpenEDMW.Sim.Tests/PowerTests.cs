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
    public void EnglishWorkersOnlyStartABuildingAndTheGuildBuildsItAtOneWorkersPace()
    {
        SimWorld world = World();
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.SetCivPowers(1, CivPowers.MasonsGuild);
        int first = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 10), Fix64.FromInt(3));
        int second = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 11), Fix64.FromInt(3));
        int third = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 12), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { first, second, third }, NavGrid.CellCenter(14, 10), House));
        Run(world, 30);
        int house = 3;
        Assert.True(world.IsUnderConstruction(house));
        Assert.True(world.GetBuildProgressPermille(house) > 0);
        int left = 1000 - world.GetBuildProgressPermille(house);

        // Nobody stays on a started house: the workers have left it to the guild.
        foreach (int worker in new[] { first, second, third })
        {
            Assert.NotEqual(house, world.GetBuildJob(worker));
        }

        // Three workers or none, it goes up at one worker's pace (40 steps), not three times that.
        Run(world, 40 * left / 1000 / 2);
        Assert.True(world.IsUnderConstruction(house));
        Run(world, 40);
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
        Assert.Equal(new SimWorld.PowerUse(1, PowerKind.Monsoon, 0), Assert.Single(world.PowerUses));
        Run(world, 31 * SimWorld.TicksPerSecond);
        Assert.Empty(world.Storms);
        Assert.False(world.IsRainedOn(enemy));

        // Called again while resting, nothing happens and nobody is told.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { citizen }, NavGrid.CellCenter(12, 10), (int)PowerKind.Monsoon));
        world.Step();
        Assert.Single(world.PowerUses);
    }

    [Fact]
    public void ACasterPaysForItsAbilitiesFromItsOwnPower()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Monsoon);
        // A Chinese citizen: 100 Power, half a point back each second; a Monsoon costs 75.
        world.DefineUnitPower(Citizen, 100, Fix64.FromRatio(1, 2));
        int first = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), SoldierStats);
        int second = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 12), Fix64.FromInt(2), SoldierStats);
        world.MakeGatherer(first, 10, 20);
        world.MakeGatherer(second, 10, 20);
        Assert.Equal(100, world.GetUnitPower(first));
        Assert.True(world.CanUsePower(first, PowerKind.Monsoon));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { first }, NavGrid.CellCenter(12, 10), (int)PowerKind.Monsoon));
        world.Step();
        Assert.Single(world.Storms);
        Assert.Equal(25, world.GetUnitPower(first));
        Assert.False(world.CanUsePower(first, PowerKind.Monsoon));
        // The player has no rest to sit out: the other citizen still has its Power.
        Assert.Equal(0, world.GetPowerRest(1, PowerKind.Monsoon));
        Assert.True(world.CanUsePower(second, PowerKind.Monsoon));

        // Too little Power: nothing happens.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { first }, NavGrid.CellCenter(12, 10), (int)PowerKind.Monsoon));
        world.Step();
        Assert.Single(world.Storms);

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.UsePower, new[] { second }, NavGrid.CellCenter(12, 12), (int)PowerKind.Monsoon));
        world.Step();
        Assert.Equal(2, world.Storms.Count);

        // 50 more Power takes a hundred seconds.
        Run(world, 99 * SimWorld.TicksPerSecond);
        Assert.False(world.CanUsePower(first, PowerKind.Monsoon));
        Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.True(world.CanUsePower(first, PowerKind.Monsoon));
    }

    [Fact]
    public void AnAmbulanceHealsThoseAroundItAndADrummerQuickensThem()
    {
        const int Ambulance = 1361;
        const int Drummer = 1363;
        SimWorld world = World();
        world.DefineAreaHeal(Ambulance, 15, 2 * SimWorld.TicksPerSecond, Fix64.FromInt(6), new[] { Soldier });
        world.DefineAreaSpeed(Drummer, 150, Fix64.FromInt(5), new[] { Soldier });
        var idle = new UnitStats(100, 0, Fix64.One, Fix64.FromInt(5), 20);
        world.SpawnUnit(1, Ambulance, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), idle);
        int near = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(13, 10), Fix64.FromInt(2), idle);
        int far = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(25, 25), Fix64.FromInt(2), idle);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(10, 13), Fix64.FromInt(2), idle);
        int other = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(11, 11), Fix64.FromInt(2), idle);
        foreach (int unit in new[] { near, far, enemy, other })
        {
            world.SetHitPoints(unit, 40);
        }

        Run(world, 4 * SimWorld.TicksPerSecond);
        Assert.Equal(70, world.GetHitPoints(near));
        Assert.Equal(40, world.GetHitPoints(far));
        Assert.Equal(40, world.GetHitPoints(enemy));
        // Not in the effect's unit set.
        Assert.Equal(40, world.GetHitPoints(other));

        Assert.Equal(100, world.GetAreaSpeedPercent(near));
        world.SpawnUnit(1, Drummer, NavGrid.CellCenter(14, 10), Fix64.FromInt(2), idle);
        Run(world, SimWorld.TicksPerSecond);
        Assert.Equal(150, world.GetAreaSpeedPercent(near));
        Assert.Equal(100, world.GetAreaSpeedPercent(far));
        Assert.Equal(100, world.GetAreaSpeedPercent(enemy));
    }

    [Fact]
    public void ASergeantsMoraleTakesAShareOffTheDamageOfThoseNearHim()
    {
        const int Sergeant = 1357;
        const int Capitol = 41;
        SimWorld world = World();
        world.DefineAreaMorale(Sergeant, 20, Fix64.FromInt(7), new[] { Soldier });
        world.DefineAreaMorale(Capitol, 40, Fix64.FromInt(10), new[] { Soldier });
        var quiet = new UnitStats(1000, 0, Fix64.One, Fix64.FromInt(5), 20);
        var striker = new UnitStats(1000, 50, Fix64.One, Fix64.FromInt(5), 20);
        world.SpawnUnit(1, Sergeant, NavGrid.CellCenter(10, 13), Fix64.Zero, quiet);
        int near = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, quiet);
        int far = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(40, 40), Fix64.Zero, quiet);
        int citizen = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(11, 12), Fix64.Zero, quiet);
        // Morale reaches those around within half a second; then the enemy comes.
        Run(world, SimWorld.TicksPerSecond);
        int foe = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(10, 9), Fix64.Zero, striker);
        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(40, 39), Fix64.Zero, striker);
        Run(world, 10 * SimWorld.TicksPerSecond);

        Assert.Equal(20, world.GetMoralePercent(near));
        Assert.Equal(0, world.GetMoralePercent(far));
        // Not his own side's, and not in the effect's unit set.
        Assert.Equal(0, world.GetMoralePercent(foe));
        Assert.Equal(0, world.GetMoralePercent(citizen));
        int lostNear = 1000 - world.GetHitPoints(near);
        int lostFar = 1000 - world.GetHitPoints(far);
        Assert.True(lostFar >= 100, $"the far soldier lost {lostFar}");
        Assert.Equal(lostFar * 80 / 100, lostNear);

        // Two sources do not add up: the stronger one counts.
        world.SpawnUnit(1, Capitol, NavGrid.CellCenter(14, 14), Fix64.Zero, quiet);
        Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.Equal(40, world.GetMoralePercent(near));
    }
}
