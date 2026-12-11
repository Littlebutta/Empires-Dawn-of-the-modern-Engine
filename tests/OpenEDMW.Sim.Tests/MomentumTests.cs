using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public sealed class MomentumTests
{
    private static (SimWorld World, int Unit) Walker(GameVariant variant)
    {
        var walkable = new bool[40 * 3];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 3, walkable));
        world.ApplyRules(new MatchRules(Variant: variant), 2);
        int unit = world.SpawnUnit(1, 1, NavGrid.CellCenter(0, 1), Fix64.FromInt(2));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { unit }, NavGrid.CellCenter(39, 1)));
        return (world, unit);
    }

    [Fact]
    public void UnitsPickUpPaceAndActionGamesDoItFaster()
    {
        (SimWorld builder, int slow) = Walker(GameVariant.EmpireBuilder);
        (SimWorld action, int fast) = Walker(GameVariant.Action);
        for (int tick = 0; tick < SimWorld.AccelerationTicks / 2 + 1; tick++)
        {
            builder.Step();
            action.Step();
        }

        Assert.Equal(1000, action.GetPacePermille(fast));
        Assert.InRange(builder.GetPacePermille(slow), 201, 999);
        Assert.True(action.GetPosition(fast).X > builder.GetPosition(slow).X);

        for (int tick = 0; tick < SimWorld.AccelerationTicks; tick++)
        {
            builder.Step();
        }

        Assert.Equal(1000, builder.GetPacePermille(slow));
    }

    [Fact]
    public void AStandingUnitHasNoPace()
    {
        (SimWorld world, int unit) = Walker(GameVariant.EmpireBuilder);
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { unit }, default));
        for (int tick = 0; tick < 5; tick++)
        {
            world.Step();
        }

        Assert.Equal(0, world.GetPacePermille(unit));
    }
}
