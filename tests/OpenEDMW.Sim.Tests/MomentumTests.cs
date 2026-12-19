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
    public void UnitsPickUpPaceEvenlyAndActionGamesDoItSixteenTimesFaster()
    {
        (SimWorld builder, int slow) = Walker(GameVariant.EmpireBuilder);
        (SimWorld action, int fast) = Walker(GameVariant.Action);
        builder.Step();
        action.Step();
        int firstStep = builder.GetPacePermille(slow);

        // From standing, the first step adds one even share, as the original adds accel x dt to a velocity of 0.
        Assert.Equal(1000 / SimWorld.AccelerationTicks, firstStep);
        Assert.Equal(1000, action.GetPacePermille(fast));
        for (int tick = 1; tick < SimWorld.AccelerationTicks - 1; tick++)
        {
            builder.Step();
        }

        Assert.InRange(builder.GetPacePermille(slow), firstStep + 1, 999);
        builder.Step();
        builder.Step();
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
