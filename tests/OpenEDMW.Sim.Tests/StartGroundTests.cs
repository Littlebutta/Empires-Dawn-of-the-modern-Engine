using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class StartGroundTests
{
    private const int House = 600;
    private const int Soldier = 835;

    [Fact]
    public void A_building_on_the_map_from_the_start_frees_its_ground_when_destroyed()
    {
        var land = new bool[24 * 24];
        Array.Fill(land, true);
        var footprint = new List<(int X, int Y)>();
        for (int y = 10; y <= 12; y++)
        {
            for (int x = 10; x <= 12; x++)
            {
                land[(y * 24) + x] = false;
                footprint.Add((x, y));
            }
        }

        // A rock beside it that the building does not cover stays closed.
        land[(5 * 24) + 5] = false;
        var world = new SimWorld(new NavGrid(24, 24, land));
        int house = world.SpawnUnit(1, House, NavGrid.CellCenter(11, 11), Fix64.Zero, new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 10));
        world.SetRadius(house, Fix64.FromRatio(3, 2));
        footprint.Add((5, 5 + 20)); // off the closed ground: ignored
        world.HoldStartGround(house, footprint);
        Assert.False(world.Grid.IsWalkable(11, 11));

        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(11, 15), Fix64.Zero, new UnitStats(100, 1000, Fix64.FromInt(4), Fix64.FromInt(6), 5));
        for (int i = 0; i < 2000 && world.IsAlive(house); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(house));
        foreach ((int x, int y) in footprint.GetRange(0, 9))
        {
            Assert.True(world.Grid.IsWalkable(x, y));
        }

        Assert.False(world.Grid.IsWalkable(5, 5));
    }

    private static (SimWorld World, int Hall) Hall()
    {
        var land = new bool[32 * 32];
        Array.Fill(land, true);
        var footprint = new List<(int X, int Y)>();
        for (int y = 10; y <= 14; y++)
        {
            for (int x = 10; x <= 14; x++)
            {
                land[(y * 32) + x] = false;
                footprint.Add((x, y));
            }
        }

        var world = new SimWorld(new NavGrid(32, 32, land));
        int hall = world.SpawnUnit(1, House, NavGrid.CellCenter(12, 12), Fix64.Zero, new UnitStats(100000, 0, Fix64.Zero, Fix64.FromInt(4), 10));
        world.SetRadius(hall, Fix64.FromInt(2));
        world.HoldStartGround(hall, footprint);
        return (world, hall);
    }

    /// <summary>How far a point is from the box of cells 10 to 14 each way.</summary>
    private static double GapToHall(FixVector2 at)
    {
        double x = at.X.ToFloat();
        double y = at.Y.ToFloat();
        double gapX = Math.Max(0, Math.Max(10 - x, x - 15));
        double gapY = Math.Max(0, Math.Max(10 - y, y - 15));
        return Math.Sqrt((gapX * gapX) + (gapY * gapY));
    }

    [Fact]
    public void Workers_come_up_to_the_wall_of_a_start_town_centre_to_drop_off()
    {
        (SimWorld world, int hall) = Hall();
        // Put down the way the client does: reach round the middle from the model's size.
        world.AddDropSite(1, NavGrid.CellCenter(12, 12), Fix64.FromRatio(19, 4));
        int bush = world.AddResourceNode(ResourceKind.Food, NavGrid.CellCenter(12, 24), Fix64.FromRatio(8, 5), 500);
        int worker = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(12, 22), Fix64.FromInt(2));
        world.MakeGatherer(worker, 10, 5);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { worker }, FixVector2.Zero, bush));
        int food = 0;
        int drops = 0;
        for (int tick = 0; tick < 120 * SimWorld.TicksPerSecond && drops < 3; tick++)
        {
            world.Step();
            int now = world.GetStockpile(1, ResourceKind.Food);
            if (now > food)
            {
                drops++;
                food = now;
                Assert.True(GapToHall(world.GetPosition(worker)) <= 1.0, $"dropped off {GapToHall(world.GetPosition(worker)):0.00} tiles from the wall");
            }
        }

        Assert.True(drops >= 2);
        Assert.True(world.IsAlive(hall));
    }

    [Fact]
    public void A_swordsman_strikes_a_building_only_from_beside_its_wall()
    {
        (SimWorld world, int hall) = Hall();
        int sword = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(12, 22), Fix64.FromRatio(3, 10), new UnitStats(100, 10, Fix64.FromRatio(3, 2), Fix64.FromInt(6), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Attack, new[] { sword }, world.GetPosition(hall), hall));
        int hp = world.GetHitPoints(hall);
        for (int tick = 0; tick < 30 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            if (world.GetHitPoints(hall) < hp)
            {
                Assert.True(GapToHall(world.GetPosition(sword)) <= 1.0, $"struck from {GapToHall(world.GetPosition(sword)):0.00} tiles");
                return;
            }
        }

        Assert.Fail("the swordsman never struck");
    }
}
