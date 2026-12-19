using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public sealed class HeightTests
{
    [Fact]
    public void TheHeightFactorMovesDamageByAtLeastOnePoint()
    {
        var world = new SimWorld(new NavGrid(4, 4, new bool[16]));
        // 10 attack, full family and to-hit shares, no armour: 10 points on level ground.
        Assert.Equal(10, world.Struck(1, 2, 10, 100));
        Assert.Equal(13, world.Struck(1, 2, 10, 100, SimWorld.HigherGroundPermille));
        Assert.Equal(8, world.Struck(1, 2, 10, 100, SimWorld.LowerGroundPermille));
        // A 2-point blow: x1.25 is 2.5, but the bonus gives at least one more (3); x0.8 gives one fewer (1).
        Assert.Equal(3, world.Struck(1, 2, 2, 100, SimWorld.HigherGroundPermille));
        Assert.Equal(1, world.Struck(1, 2, 2, 100, SimWorld.LowerGroundPermille));
    }

    [Fact]
    public void GroundSoldiersHitHarderFromAboveAndSofterFromBelow()
    {
        int Fight(float attackerHeight, int attackerKind)
        {
            var walkable = new bool[8 * 2];
            System.Array.Fill(walkable, true);
            var world = new SimWorld(new NavGrid(8, 2, walkable));
            var heights = new Fix64[9 * 9];
            for (int row = 0; row < 9; row++)
            {
                for (int column = 0; column < 9; column++)
                {
                    heights[(row * 9) + column] = column < 2 ? Fix64.FromFloatData(attackerHeight) : Fix64.Zero;
                }
            }

            world.SetGroundHeights(9, heights);
            world.DefineObjectKind(1, attackerKind);
            world.DefineObjectKind(2, 5);
            int attacker = world.SpawnUnit(1, 1, NavGrid.CellCenter(0, 0), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(9), Fix64.FromInt(9), 5));
            int target = world.SpawnUnit(2, 2, NavGrid.CellCenter(4, 0), Fix64.Zero, new UnitStats(1000, 0, Fix64.One, Fix64.One, 5));
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { attacker }, default, target));
            for (int tick = 0; tick < 3 && world.GetHitPoints(target) == 1000; tick++)
            {
                world.Step();
            }

            return 1000 - world.GetHitPoints(target);
        }

        Assert.Equal(10, Fight(0f, 5));
        Assert.Equal(13, Fight(1f, 5));
        Assert.Equal(8, Fight(-0.5f, 5));
        Assert.Equal(13, Fight(1f, 6));
        // An aircraft (kind 3) gets nothing from height.
        Assert.Equal(10, Fight(1f, 3));
    }
}
