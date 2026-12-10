using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CombatTests
{
    private static SimWorld Open()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(40, 40, walkable));
    }

    [Fact]
    public void AShotLeavesAfterTheWindUpAndHurtsOnlyWhenItLands()
    {
        SimWorld world = Open();
        var bow = new UnitStats(100, 30, Fix64.FromInt(6), Fix64.FromInt(8), 20, 6, Fix64.FromRatio(1, 2), 98);
        int archer = world.SpawnUnit(1, 1, NavGrid.CellCenter(10, 10), Fix64.Zero, bow);
        int dummy = world.SpawnUnit(2, 2, NavGrid.CellCenter(15, 10), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.Zero, 1));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { archer }, FixVector2.Zero, dummy));

        int released = -1;
        for (int i = 0; i < 40 && released < 0; i++)
        {
            world.Step();
            if (world.Projectiles.Count > 0)
            {
                released = world.Tick;
            }
        }

        Assert.True(released > 0);
        Assert.Equal(100, world.GetHitPoints(dummy));
        Projectile shot = world.Projectiles[0];
        Assert.Equal(98, shot.Type);
        Assert.Equal(dummy, shot.Target);
        Assert.True(shot.ArriveTick - shot.LaunchTick >= 10);

        while (world.Tick <= shot.ArriveTick)
        {
            world.Step();
        }

        Assert.Equal(70, world.GetHitPoints(dummy));
        Assert.Empty(world.Projectiles);
    }

    [Fact]
    public void AChaserCatchesARunnerAndLandsBlows()
    {
        SimWorld world = Open();
        var sword = new UnitStats(100, 10, Fix64.One, Fix64.FromInt(8), 10, 5);
        int knight = world.SpawnUnit(1, 1, NavGrid.CellCenter(5, 5), Fix64.FromInt(4), sword);
        int runner = world.SpawnUnit(2, 2, NavGrid.CellCenter(8, 5), Fix64.FromInt(2), new UnitStats(100, 0, Fix64.Zero, Fix64.Zero, 1));
        world.Enqueue(new PlayerCommand(0, 2, CommandType.Move, new[] { runner }, NavGrid.CellCenter(35, 5)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { knight }, FixVector2.Zero, runner));

        for (int i = 0; i < 300; i++)
        {
            world.Step();
        }

        Assert.True(world.GetHitPoints(runner) < 100);
    }
}
