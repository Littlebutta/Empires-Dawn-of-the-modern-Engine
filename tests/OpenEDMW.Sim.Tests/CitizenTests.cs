using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CitizenTests
{
    private static SimWorld World()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(40, 40, walkable));
    }

    [Fact]
    public void CitizensDoNotStartFightsButIdleOnesRunWhenHit()
    {
        SimWorld world = World();
        int citizen = world.SpawnUnit(1, 878, NavGrid.CellCenter(20, 20), Fix64.FromInt(3), new UnitStats(50, 3, Fix64.FromInt(1), Fix64.FromInt(6), 20));
        world.MakeGatherer(citizen, 10, 4);
        int soldier = world.SpawnUnit(2, 900, NavGrid.CellCenter(22, 20), Fix64.FromInt(2), new UnitStats(200, 2, Fix64.FromInt(1), Fix64.FromInt(6), 20));

        FixVector2 start = world.GetPosition(citizen);
        int farthest = 0;
        for (int i = 0; i < 200; i++)
        {
            world.Step();
            Assert.NotEqual(soldier, world.GetTarget(citizen));
            FixVector2 now = world.GetPosition(citizen);
            farthest = Math.Max(farthest, (now - start).Length.FloorToInt());
        }

        // The soldier came over and hit; the citizen ran off instead of hitting back.
        Assert.True(farthest >= 3, $"citizen moved {farthest} tiles");
    }
}
