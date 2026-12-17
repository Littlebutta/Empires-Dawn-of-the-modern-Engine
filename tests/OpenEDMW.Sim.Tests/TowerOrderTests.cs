using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class TowerOrderTests
{
    private const int Tower = 700;
    private const int Soldier = 835;

    [Fact]
    public void A_tower_told_to_shoot_one_enemy_shoots_it_before_a_nearer_one()
    {
        var land = new bool[32 * 32];
        Array.Fill(land, true);
        var world = new SimWorld(new NavGrid(32, 32, land));
        var gun = new UnitStats(1000, 10, Fix64.FromInt(7), Fix64.FromInt(8), SimWorld.TicksPerSecond);
        int tower = world.SpawnUnit(1, Tower, NavGrid.CellCenter(10, 10), Fix64.Zero, gun);
        var still = new UnitStats(500, 0, Fix64.One, Fix64.FromInt(2), 10);
        int near = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(12, 10), Fix64.Zero, still);
        int far = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 10), Fix64.Zero, still);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { tower }, world.GetPosition(far), far));
        for (int tick = 0; tick < 6 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.GetHitPoints(far) < 500, "the picked enemy was not shot");
        Assert.Equal(500, world.GetHitPoints(near));
    }
}
