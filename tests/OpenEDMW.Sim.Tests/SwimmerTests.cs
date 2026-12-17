using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class SwimmerTests
{
    private const int Citizen = 833;
    private const int House = 1485;
    private const int Soldier = 5;
    private const int Swimmer = 747;
    private const int Size = 40;

    /// <summary>Land west of column 20, sea from column 20 to 29, and land again from column 30.</summary>
    private static SimWorld Strait()
    {
        var land = new bool[Size * Size];
        var sea = new bool[Size * Size];
        var both = new bool[Size * Size];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool wet = x >= 20 && x < 30;
                land[(y * Size) + x] = !wet;
                sea[(y * Size) + x] = wet;
                both[(y * Size) + x] = true;
            }
        }

        var world = new SimWorld(new NavGrid(Size, Size, land));
        world.SetWaterGrids(new NavGrid(Size, Size, sea), new NavGrid(Size, Size, both));
        world.DefineSwimmer(Swimmer, 60);
        world.AddToStockpile(1, ResourceKind.Wood, 1000);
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
    public void A_swimmer_crosses_the_water_that_stops_a_soldier()
    {
        SimWorld world = Strait();
        var stats = new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 10);
        int swimmer = world.SpawnUnit(1, Swimmer, NavGrid.CellCenter(15, 10), Fix64.FromInt(2), stats);
        int soldier = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(15, 12), Fix64.FromInt(2), stats);
        Assert.True(world.IsSwimmer(swimmer));
        Assert.False(world.IsSwimmer(soldier));
        Assert.False(world.IsSwimming(swimmer));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { swimmer }, NavGrid.CellCenter(35, 10)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { soldier }, NavGrid.CellCenter(35, 12)));
        Run(world, 5 * SimWorld.TicksPerSecond);
        // Five tiles of land in 2.5 s, then 2.5 s in the water at six tenths of its speed.
        Assert.True(world.IsSwimming(swimmer));
        Assert.InRange(world.GetPosition(swimmer).X.ToFloat(), 22.5f, 23.9f);

        Run(world, 20 * SimWorld.TicksPerSecond);
        Assert.False(world.IsSwimming(swimmer));
        Assert.Equal(NavGrid.CellCenter(35, 10), world.GetPosition(swimmer));
        // The soldier stays on its own shore.
        Assert.True(world.GetPosition(soldier).X < Fix64.FromInt(20));
    }

    [Fact]
    public void Ten_tiles_of_water_take_a_swimmer_longer_than_ten_tiles_of_land()
    {
        SimWorld world = Strait();
        var stats = new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 10);
        int afloat = world.SpawnUnit(1, Swimmer, NavGrid.CellCenter(20, 10), Fix64.FromInt(2), stats);
        int ashore = world.SpawnUnit(1, Swimmer, NavGrid.CellCenter(5, 20), Fix64.FromInt(2), stats);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { afloat }, NavGrid.CellCenter(29, 10)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { ashore }, NavGrid.CellCenter(14, 20)));
        int afloatTicks = 0;
        int ashoreTicks = 0;
        for (int tick = 1; tick <= 400 && (afloatTicks == 0 || ashoreTicks == 0); tick++)
        {
            world.Step();
            if (afloatTicks == 0 && tick > 1 && !world.IsMoving(afloat))
            {
                afloatTicks = tick;
            }

            if (ashoreTicks == 0 && tick > 1 && !world.IsMoving(ashore))
            {
                ashoreTicks = tick;
            }
        }

        // Nine tiles at 2 a second: 4.5 s ashore, 7.5 s afloat.
        Assert.InRange(ashoreTicks, 88, 98);
        Assert.InRange(afloatTicks, 148, 160);
    }

    [Fact]
    public void A_building_closes_its_ground_to_swimmers_too_and_frees_it_when_it_is_destroyed()
    {
        SimWorld world = Strait();
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 10), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        int house = world.UnitCount - 1;
        Assert.False(world.Grid.IsWalkable(14, 10));

        // A swimmer sent onto the house's ground ends beside it, as anyone would. (It is given
        // hit points enough to outlast the enemy that comes later.)
        var stats = new UnitStats(1000000, 0, Fix64.Zero, Fix64.FromInt(6), 10);
        int swimmer = world.SpawnUnit(1, Swimmer, NavGrid.CellCenter(25, 10), Fix64.FromInt(2), stats);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { swimmer }, NavGrid.CellCenter(14, 10)));
        Run(world, 20 * SimWorld.TicksPerSecond);
        FixVector2 at = world.GetPosition(swimmer);
        Assert.False(world.IsMoving(swimmer));
        Assert.False(world.Grid.IsWalkable(at.X.FloorToInt(), at.Y.FloorToInt()) == false, "the swimmer stands on closed ground");
        Assert.NotEqual((14, 10), (at.X.FloorToInt(), at.Y.FloorToInt()));
        Assert.InRange(at.X.FloorToInt(), 12, 17);

        // Knocked down, the house gives its ground back, to walkers and to swimmers.
        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(14, 13), Fix64.Zero, new UnitStats(100, 1000, Fix64.FromInt(4), Fix64.FromInt(6), 5));
        for (int i = 0; i < 2000 && world.IsAlive(house); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(house));
        Assert.True(world.IsAlive(swimmer));
        Assert.True(world.Grid.IsWalkable(14, 10));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { swimmer }, NavGrid.CellCenter(18, 5)));
        Run(world, 5 * SimWorld.TicksPerSecond);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { swimmer }, NavGrid.CellCenter(14, 10)));
        Run(world, 10 * SimWorld.TicksPerSecond);
        Assert.Equal(NavGrid.CellCenter(14, 10), world.GetPosition(swimmer));
    }
}
