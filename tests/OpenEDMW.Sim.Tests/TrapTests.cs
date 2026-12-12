using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class TrapTests
{
    private const int Citizen = 833;
    private const int Trap = 670;
    private const int Mine = 1617;

    private static SimWorld World(out int trap, bool oneShot = false)
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable)) { FogEnabled = true };
        int type = oneShot ? Mine : Trap;
        world.AddToStockpile(1, ResourceKind.Gold, 100);
        world.DefineBuildingType(new BuildingType(type, 50, Fix64.FromRatio(1, 2), Fix64.One, Citizen, 0, 0, 0, 40, 20, 0, 0, false)
        {
            Weapon = new UnitStats(1, 1200, Fix64.FromRatio(3, 4), Fix64.One, SimWorld.TicksPerSecond * 50),
        });
        world.DefineTrapType(type, oneShot);
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(14, 12), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 14), type));
        world.Step();
        trap = 1;
        for (int i = 0; i < 400 && world.IsUnderConstruction(trap); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(trap));
        return world;
    }

    [Fact]
    public void A_trap_is_walked_over_hidden_from_enemies_and_springs_on_one()
    {
        SimWorld world = World(out int trap);
        Assert.True(world.Grid.IsWalkable(14, 14));
        int watcher = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(14, 18), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(8), 20));
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        Assert.True(world.IsUnitVisibleTo(1, trap));
        Assert.False(world.IsUnitVisibleTo(2, trap));
        Assert.Equal(500, world.GetHitPoints(watcher));

        int victim = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(14, 14), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 20));
        for (int i = 0; i < 5; i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(victim));
        Assert.Equal(500, world.GetHitPoints(watcher));
        Assert.True(world.GetTrapRisePermille(trap) > 0);
        Assert.True(world.IsUnitVisibleTo(2, trap));
        for (int i = 0; i < SimWorld.TrapShownTicks; i++)
        {
            world.Step();
        }

        Assert.Equal(0, world.GetTrapRisePermille(trap));
        Assert.False(world.IsUnitVisibleTo(2, trap));
        Assert.True(world.IsAlive(trap));
    }

    [Fact]
    public void A_mine_is_spent_when_it_goes_off()
    {
        SimWorld world = World(out int mine, oneShot: true);
        int victim = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(14, 14), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 20));
        for (int i = 0; i < 5; i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(victim));
        Assert.False(world.IsAlive(mine));
    }
}
