using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CloakTests
{
    private const int Ranger = 749;
    private const int Commando = 1560;
    private const int Rifleman = 900;
    private const int Tower = 1093;
    private const int House = 1485;
    private const int Size = 40;

    private static readonly UnitStats Quiet = new(200, 0, Fix64.Zero, Fix64.FromInt(9), 20);

    private static SimWorld Land()
    {
        var land = new bool[Size * Size];
        Array.Fill(land, true);
        return new SimWorld(new NavGrid(Size, Size, land)) { FogEnabled = true };
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void A_stealthy_unit_shows_only_to_units_close_by_and_to_detectors()
    {
        SimWorld world = Land();
        // The Ranger is seen by anyone within three tiles; the Commando only by detectors.
        world.DefineCloak(Ranger, Fix64.FromInt(3));
        world.DefineCloak(Commando, Fix64.Zero);
        world.DefineDetector(Tower, Fix64.FromInt(8));
        int ranger = world.SpawnUnit(1, Ranger, NavGrid.CellCenter(10, 10), Fix64.Zero, Quiet);
        int commando = world.SpawnUnit(1, Commando, NavGrid.CellCenter(10, 30), Fix64.Zero, Quiet);
        // An enemy rifleman six tiles from the Ranger: well within sight, and it shoots what it sees.
        int rifleman = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(16, 10), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(7), Fix64.FromInt(9), 20));
        Run(world, 60);
        Assert.True(world.IsCloaked(ranger));
        Assert.True(world.IsUnitVisibleTo(1, ranger));
        Assert.False(world.IsUnitVisibleTo(2, ranger));
        Assert.Equal(200, world.GetHitPoints(ranger));

        // One that comes within three tiles sees it, and then both shoot.
        int scout = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(12, 10), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(9), 20));
        Run(world, 60);
        Assert.True(world.IsUnitVisibleTo(2, ranger));
        Assert.True(world.GetHitPoints(ranger) < 200);

        // Standing right beside the Commando does not find it; a detector within its reach does.
        world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(11, 30), Fix64.Zero, Quiet);
        Run(world, 2);
        Assert.False(world.IsUnitVisibleTo(2, commando));
        int tower = world.SpawnUnit(2, Tower, NavGrid.CellCenter(16, 30), Fix64.Zero, Quiet);
        Run(world, 2);
        Assert.True(world.IsDetector(tower));
        Assert.True(world.IsUnitVisibleTo(2, commando));
        Assert.True(world.IsAlive(scout));
    }

    [Fact]
    public void A_house_gives_Power_back_faster_to_the_units_near_it()
    {
        SimWorld world = Land();
        // A unit that wins back one Power in ten seconds on its own; the house adds one every second.
        world.DefineUnitPower(Rifleman, 100, Fix64.FromRatio(1, 10));
        world.DefineAreaPower(House, 1, SimWorld.TicksPerSecond, Fix64.FromInt(4), new[] { Rifleman });
        int near = world.SpawnUnit(1, Rifleman, NavGrid.CellCenter(10, 10), Fix64.Zero, Quiet);
        int far = world.SpawnUnit(1, Rifleman, NavGrid.CellCenter(30, 30), Fix64.Zero, Quiet);
        world.SpawnUnit(1, House, NavGrid.CellCenter(12, 10), Fix64.Zero, Quiet);
        // Both start empty.
        world.DrainUnitPower(near);
        world.DrainUnitPower(far);
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.InRange(world.GetUnitPower(far), 2, 3);
        Assert.InRange(world.GetUnitPower(near), 31, 34);
    }
}
