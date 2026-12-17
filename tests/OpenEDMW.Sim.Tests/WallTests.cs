using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class WallTests
{
    private const int Citizen = 833;
    private const int Wall = 469;
    private const int Gate = 444;
    private const int Soldier = 100;

    /// <summary>A 20 x 20 map split by a wall along column 10, finished at once, with a citizen of player 1 on each side.</summary>
    private static SimWorld WalledWorld(out int[] sections)
    {
        var walkable = new bool[20 * 20];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(20, 20, walkable));
        world.AddToStockpile(1, ResourceKind.Stone, 1000);
        world.DefineBuildingType(new BuildingType(Wall, 300, Fix64.Half, Fix64.FromInt(2), Citizen, 0, 10, 0, 0, 1, 0, 0, false));
        world.DefineBuildingType(new BuildingType(Gate, 400, Fix64.Half, Fix64.FromInt(2), Wall, 0, 0, 0, 0, 5, 0, 0, false));
        world.DefineWallType(Wall, Gate);
        world.DefineUnitType(new UnitType(Soldier, new UnitStats(100, 5, Fix64.One, Fix64.FromInt(4), 20), Fix64.FromInt(3), 0, 0, -1, 0, 0, 0, 0, 1));
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(8, 1), Fix64.FromInt(3));
        sections = new int[20];
        for (int y = 0; y < 20; y++)
        {
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(10, y), Wall));
        }

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        for (int y = 0; y < 20; y++)
        {
            sections[y] = y + 1;
        }

        for (int i = 0; i < 2000; i++)
        {
            bool done = true;
            foreach (int section in sections)
            {
                done &= !world.IsUnderConstruction(section);
            }

            if (done)
            {
                break;
            }

            world.Step();
        }

        return world;
    }

    [Fact]
    public void AWallSplitsTheMapAndAGateOpensItForItsOwnerOnly()
    {
        SimWorld world = WalledWorld(out int[] sections);
        foreach (int section in sections)
        {
            Assert.False(world.IsUnderConstruction(section));
            Assert.Equal(Wall, world.GetTypeId(section));
        }

        Assert.False(world.Grid.IsWalkable(10, 5));
        Assert.NotEqual(world.Grid.GetRegion(5, 5), world.Grid.GetRegion(15, 5));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MakeGate, new[] { sections[10] }, FixVector2.Zero, Gate));
        world.Step();
        Assert.Equal(Gate, world.GetTypeId(sections[10]));
        for (int i = 0; i < 20 && world.IsUnderConstruction(sections[10]); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(sections[10]));
        Assert.True(world.IsOpenGate(sections[10]));
        Assert.Equal(1, world.Grid.GetGateOwner(10, 10));

        int mask1 = world.GatePassMask(1);
        int mask2 = world.GatePassMask(2);
        Assert.NotNull(world.Grid.FindPath(5, 10, 15, 10, mask1));
        Assert.Null(world.Grid.FindPath(5, 10, 15, 10, mask2));
        Assert.Equal(world.Grid.GetRegion(5, 5, mask1), world.Grid.GetRegion(15, 5, mask1));
        Assert.NotEqual(world.Grid.GetRegion(5, 5, mask2), world.Grid.GetRegion(15, 5, mask2));

        // Units walk the same way: player 1's soldier goes through, player 2's stays on its side.
        int own = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(5, 10), Fix64.FromInt(3));
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(5, 12), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { own }, NavGrid.CellCenter(15, 10), -1));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { enemy }, NavGrid.CellCenter(15, 12), -1));
        for (int i = 0; i < 200; i++)
        {
            world.Step();
        }

        Assert.True(world.GetPosition(own).X > Fix64.FromInt(11));
        Assert.True(world.GetPosition(enemy).X < Fix64.FromInt(10));
    }

    [Fact]
    public void FourSectionsMakeOneWideGateThatOpensAllItsCellsAndFallsWhole()
    {
        SimWorld world = WalledWorld(out int[] sections);

        // Sections that are not in one straight run are refused whole.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MakeGate, new[] { sections[4], sections[5], sections[7] }, FixVector2.Zero, Gate));
        world.Step();
        Assert.Equal(Wall, world.GetTypeId(sections[4]));
        Assert.Equal(Wall, world.GetTypeId(sections[5]));

        int[] run = { sections[8], sections[9], sections[10], sections[11] };
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MakeGate, run, FixVector2.Zero, Gate));
        world.Step();
        foreach (int section in run)
        {
            Assert.Equal(Gate, world.GetTypeId(section));
            Assert.Equal(run, world.GetGateSections(section));
        }

        for (int i = 0; i < 40 && world.IsUnderConstruction(run[3]); i++)
        {
            world.Step();
        }

        for (int y = 8; y <= 11; y++)
        {
            Assert.Equal(1, world.Grid.GetGateOwner(10, y));
        }

        Assert.Equal(new[] { sections[3] }, world.GetGateSections(sections[3]));

        // Knocking down one section brings the whole gate down and frees its four cells.
        int attacker = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(9, 9), Fix64.FromInt(3), new UnitStats(100, 80, Fix64.One, Fix64.FromInt(4), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Attack, new[] { attacker }, FixVector2.Zero, run[1]));
        for (int i = 0; i < 4000 && world.IsAlive(run[1]); i++)
        {
            world.Step();
        }

        foreach (int section in run)
        {
            Assert.False(world.IsAlive(section));
        }

        for (int y = 8; y <= 11; y++)
        {
            Assert.True(world.Grid.IsWalkable(10, y));
        }
    }

    [Fact]
    public void ABrokenSectionFreesItsCell()
    {
        SimWorld world = WalledWorld(out int[] sections);
        Assert.False(world.Grid.IsWalkable(10, 3));
        int attacker = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(9, 3), Fix64.FromInt(3), new UnitStats(100, 50, Fix64.One, Fix64.FromInt(4), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Attack, new[] { attacker }, FixVector2.Zero, sections[3]));
        for (int i = 0; i < 3000 && world.IsAlive(sections[3]); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(sections[3]));
        Assert.True(world.Grid.IsWalkable(10, 3));
        Assert.Equal(world.Grid.GetRegion(5, 5), world.Grid.GetRegion(15, 5));
    }
}
