using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class FogTests
{
    [Fact]
    public void UnitsUncoverTheGroundAroundThemAndLeaveItExplored()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        int scout = world.SpawnUnit(1, 878, NavGrid.CellCenter(5, 5), Fix64.FromInt(3), new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int enemy = world.SpawnUnit(2, 878, NavGrid.CellCenter(30, 5), Fix64.FromInt(3), new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 1));

        Assert.True(world.IsTileVisible(1, 5, 5));
        Assert.True(world.IsTileVisible(1, 8, 5));
        Assert.False(world.IsTileExplored(1, 20, 5));
        Assert.False(world.IsUnitVisibleTo(1, enemy));
        Assert.True(world.IsUnitVisibleTo(1, scout));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { scout }, NavGrid.CellCenter(27, 5), -1));
        for (int i = 0; i < 400; i++)
        {
            world.Step();
        }

        Assert.True(world.IsUnitVisibleTo(1, enemy));
        Assert.Equal(SimWorld.FogExplored, world.GetFog(1, 5, 5));

        world.FogEnabled = false;
        Assert.True(world.IsTileVisible(2, 0, 39));
    }
}
