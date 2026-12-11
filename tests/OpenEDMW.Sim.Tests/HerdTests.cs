using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class HerdTests
{
    private const int Ox = 1878;
    private const int Chicken = 372;
    private const int Sheep = 326;
    private const int Wolf = 615;
    private const int Fish = 315;
    private const int Elk = 1618;
    private const int Enemy = 833;
    private const int Size = 40;

    private static readonly Dictionary<string, int> Types = new()
    {
        ["XSP - Ox"] = Ox,
        ["Res - Chicken"] = Chicken,
        ["Res - Sheep"] = Sheep,
        ["Res - Bighorn Sheep"] = 292,
        ["Res - Deer"] = 261,
        ["Res - Wild Pig"] = 1501,
        ["Res - Elk"] = Elk,
        ["XSP - Geoffreys Horse"] = 1633,
        ["Domestic Wolf"] = Wolf,
        ["Res - Bear"] = 301,
        ["Res - Eagle"] = 327,
        ["Falcon"] = 781,
        ["Res - Fish"] = Fish,
        ["Res - Dolphin"] = 661,
    };

    /// <summary>A 40 by 40 map of grass; with <paramref name="sea"/> the columns from 30 on are water.</summary>
    private static SimWorld World(bool sea = false)
    {
        var land = new bool[Size * Size];
        var water = new bool[Size * Size];
        var both = new bool[Size * Size];
        for (int cell = 0; cell < land.Length; cell++)
        {
            bool wet = sea && cell % Size >= 30;
            land[cell] = !wet;
            water[cell] = wet;
            both[cell] = true;
        }

        var world = new SimWorld(new NavGrid(Size, Size, land));
        if (sea)
        {
            world.SetWaterGrids(new NavGrid(Size, Size, water), new NavGrid(Size, Size, both));
        }

        foreach (HerdRosterEntry entry in HerdRoster.All)
        {
            int type = Types[entry.ObjectName];
            world.DefineUnitType(entry.ToUnitType(type, Ox));
            world.DefineHerdAnimal(entry.ToAnimal(type));
            if (entry.Flies)
            {
                world.DefineAircraft(type, 0);
            }
        }

        return world;
    }

    private static int Spawn(SimWorld world, int player, string name, int x, int y)
    {
        HerdRosterEntry entry = HerdRoster.All.First(item => item.ObjectName == name);
        return world.SpawnUnit(player, Types[name], NavGrid.CellCenter(x, y), entry.Speed, entry.Stats);
    }

    private static void Run(SimWorld world, int seconds)
    {
        for (int i = 0; i < seconds * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void OxGrazesForFoodLeavesTheTileBareAndItGrowsBack()
    {
        SimWorld world = World();
        int ox = Spawn(world, 1, "XSP - Ox", 10, 10);
        world.SetHerdPlayer(1);
        Assert.Equal(600, world.GetMaxHitPoints(ox));

        Run(world, SimWorld.OxSecondsPerTile);
        Assert.Equal(SimWorld.OxFoodPerSecond * SimWorld.OxSecondsPerTile, world.GetStockpile(1, ResourceKind.Food));
        Assert.True(world.IsBarren(10, 10));
        Assert.False(world.IsGrass(10, 10));

        // It walks on to fresh grass by itself and goes on eating.
        Run(world, 5);
        FixVector2 at = world.GetPosition(ox);
        Assert.NotEqual((10, 10), (at.X.FloorToInt(), at.Y.FloorToInt()));
        Assert.True(world.GetStockpile(1, ResourceKind.Food) > SimWorld.OxSecondsPerTile * SimWorld.OxFoodPerSecond);

        Run(world, SimWorld.RegrowSeconds);
        Assert.True(world.IsGrass(10, 10));
    }

    [Fact]
    public void TwoSheepGrazingTogetherHaveALambButOneAloneDoesNot()
    {
        SimWorld world = World();
        Spawn(world, 1, "XSP - Ox", 2, 2);
        Spawn(world, 1, "Res - Sheep", 10, 10);
        Spawn(world, 1, "Res - Sheep", 11, 10);
        Spawn(world, 1, "Res - Sheep", 30, 30);
        world.SetHerdPlayer(1);

        Run(world, 24);
        Assert.Equal(0, world.HerdBirths);
        Run(world, 2);
        Assert.Equal(1, world.HerdBirths);
        Assert.Equal(5, world.UnitCount);
        Assert.Equal(Sheep, world.GetTypeId(4));
        Assert.True(world.IsBarren(10, 10));
        Assert.True(world.IsBarren(11, 10));

        // The lone sheep waits, ready, for a partner.
        Assert.Equal(1000, world.GetBreedProgressPermille(3));
    }

    [Fact]
    public void AChickenLaysAlone()
    {
        SimWorld world = World();
        Spawn(world, 1, "XSP - Ox", 2, 2);
        int hen = Spawn(world, 1, "Res - Chicken", 10, 10);
        world.SetHerdPlayer(1);

        Run(world, 46);
        Assert.Equal(1, world.HerdBirths);
        Assert.Equal(Chicken, world.GetTypeId(2));
        Assert.True(world.GetBreedProgressPermille(hen) < 100);
    }

    [Fact]
    public void BirthsStopWhenTheOxHasNoRoomAndASecondOxMakesRoom()
    {
        SimWorld world = World();
        int ox = Spawn(world, 1, "XSP - Ox", 2, 2);
        for (int i = 0; i < SimWorld.HerdRoomPerOx - 1; i++)
        {
            Spawn(world, 1, "Res - Chicken", 5 + (i % 10) * 2, 8 + (i / 10) * 4);
        }

        world.SetHerdPlayer(1);
        Assert.Equal(SimWorld.HerdRoomPerOx, world.GetPopulationCapacity(1));
        Run(world, 40);
        Assert.Equal(0, world.HerdBirths);

        world.AddToStockpile(1, ResourceKind.Food, 1000);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { ox }, FixVector2.Zero, Ox));
        world.Step();
        Assert.Equal(1, world.GetTrainQueueLength(ox));

        // A second Ox is born even into a full herd, and brings room for twenty more.
        Run(world, 46);
        Assert.Equal(0, world.GetTrainQueueLength(ox));
        Assert.Equal(2 * SimWorld.HerdRoomPerOx, world.GetPopulationCapacity(1));

        // Nineteen chickens already fill more than 40% of that room: they lay no more.
        Run(world, 50);
        Assert.Equal(0, world.HerdBirths);
    }

    [Fact]
    public void TheOxGestatesAnimalsForFoodAndAnotherOxForMoreRoom()
    {
        SimWorld world = World();
        int ox = Spawn(world, 1, "XSP - Ox", 10, 10);
        world.SetHerdPlayer(1);
        world.AddToStockpile(1, ResourceKind.Food, 410);

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { ox }, FixVector2.Zero, Wolf));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { ox }, FixVector2.Zero, Ox));
        world.Step();
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Food));

        Run(world, 16);
        Assert.Equal(Wolf, world.GetTypeId(1));
        Assert.Equal(90, world.GetMaxHitPoints(1));
        Run(world, 46);
        Assert.Equal(Ox, world.GetTypeId(2));
        Assert.Equal(2 * SimWorld.HerdRoomPerOx, world.GetPopulationCapacity(1));
        Assert.Equal(0, world.GetEpoch(1));
    }

    [Fact]
    public void AWolfHasAPupAfterThreeKills()
    {
        SimWorld world = World();
        Spawn(world, 1, "XSP - Ox", 2, 2);
        int wolf = Spawn(world, 1, "Domestic Wolf", 20, 20);
        world.SetHerdPlayer(1);
        var prey = new List<int>();
        for (int i = 0; i < 3; i++)
        {
            prey.Add(world.SpawnUnit(2, Enemy, NavGrid.CellCenter(21 + i, 20), Fix64.Zero, new UnitStats(5, 0, Fix64.Zero, Fix64.FromInt(3), 20)));
        }

        Run(world, 20);
        Assert.All(prey, id => Assert.False(world.IsAlive(id)));
        Assert.Equal(1, world.HerdBirths);
        Assert.Equal(Wolf, world.GetTypeId(world.UnitCount - 1));
        Assert.True(world.IsAlive(wolf));
    }

    [Fact]
    public void FishSwimAndMultiplyOnlyInTheWaterAndTheOxNeedsWaterNearToMakeThem()
    {
        SimWorld world = World(sea: true);
        int ox = Spawn(world, 1, "XSP - Ox", 25, 10);
        int far = Spawn(world, 1, "XSP - Ox", 3, 30);
        int fish = Spawn(world, 1, "Res - Fish", 34, 10);
        Spawn(world, 1, "Res - Fish", 35, 11);
        world.SetHerdPlayer(1);
        world.AddToStockpile(1, ResourceKind.Food, 40);

        Assert.True(world.CanGestate(ox, Fish));
        Assert.False(world.CanGestate(far, Fish));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { far }, FixVector2.Zero, Fish));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { ox }, FixVector2.Zero, Fish));
        world.Step();
        Assert.Equal(0, world.GetTrainQueueLength(far));
        Assert.Equal(1, world.GetTrainQueueLength(ox));
        Run(world, 9);
        int made = 4;
        Assert.Equal(Fish, world.GetTypeId(made));
        Assert.True(world.GetPosition(made).X.FloorToInt() >= 30);

        // The two fish of the start idle side by side and multiply after a minute.
        Run(world, 52);
        Assert.Equal(1, world.HerdBirths);

        // Sent towards land, a fish stops at the shore.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { fish }, NavGrid.CellCenter(10, 10)));
        Run(world, 10);
        Assert.True(world.GetPosition(fish).X.FloorToInt() >= 30);
        for (int id = 0; id < world.UnitCount; id++)
        {
            if (world.GetTypeId(id) == Fish)
            {
                Assert.True(world.GetPosition(id).X.FloorToInt() >= 30);
            }
        }
    }

    [Fact]
    public void AFlockTakesLessHarmAndAnElkChargeHitsHard()
    {
        SimWorld world = World();
        Spawn(world, 1, "XSP - Ox", 2, 2);
        int lone = Spawn(world, 1, "Res - Sheep", 5, 30);
        int flocked = Spawn(world, 1, "Res - Sheep", 20, 30);
        Spawn(world, 1, "Res - Sheep", 21, 30);
        Spawn(world, 1, "Res - Sheep", 20, 31);
        int elk = Spawn(world, 1, "Res - Elk", 5, 5);
        world.SetHerdPlayer(1);
        var biter = new UnitStats(500, 20, Fix64.Zero, Fix64.FromInt(2), 1000);
        world.SpawnUnit(2, Enemy, NavGrid.CellCenter(5, 31), Fix64.Zero, biter);
        world.SpawnUnit(2, Enemy, NavGrid.CellCenter(20, 29), Fix64.Zero, biter);
        int target = world.SpawnUnit(2, Enemy, NavGrid.CellCenter(5, 12), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(1), 20));

        Run(world, 1);
        Assert.Equal(50, world.GetHitPoints(lone));
        Assert.Equal(54, world.GetHitPoints(flocked));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { elk }, FixVector2.Zero, target));
        for (int i = 0; i < 200 && world.GetHitPoints(target) == 500; i++)
        {
            world.Step();
        }

        Assert.Equal(470, world.GetHitPoints(target));
    }

    [Fact]
    public void TwoWorldsGivenTheSameHerdStayTheSame()
    {
        ulong Play()
        {
            SimWorld world = World(sea: true);
            Spawn(world, 1, "XSP - Ox", 10, 10);
            Spawn(world, 1, "Res - Sheep", 12, 10);
            Spawn(world, 1, "Res - Sheep", 12, 11);
            Spawn(world, 1, "Res - Chicken", 14, 14);
            Spawn(world, 1, "Res - Fish", 33, 5);
            Spawn(world, 1, "Res - Fish", 33, 6);
            world.SpawnUnit(2, Enemy, NavGrid.CellCenter(20, 20), Fix64.FromInt(1), new UnitStats(40, 4, Fix64.Zero, Fix64.FromInt(6), 20));
            world.SetHerdPlayer(1);
            world.AddToStockpile(1, ResourceKind.Food, 200);
            world.Enqueue(new PlayerCommand(5, 1, CommandType.Train, new[] { 0 }, FixVector2.Zero, Wolf));
            Run(world, 90);
            return world.ComputeChecksum();
        }

        Assert.Equal(Play(), Play());
    }
}
