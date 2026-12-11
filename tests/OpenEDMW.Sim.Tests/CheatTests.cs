using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CheatTests
{
    private const int Citizen = 833;
    private const int House = 1485;

    [Fact]
    public void Gooch_fills_the_stockpiles_and_builds_at_once_until_typed_again()
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 400, 1, 1, false));
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(13, 10), Fix64.FromInt(3));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(2, 2), Fix64.FromInt(3));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        Assert.True(world.HasCheat(1, CheatCode.Gooch));
        Assert.Equal(SimWorld.CheatStockpile, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(0, world.GetStockpile(2, ResourceKind.Gold));
        Assert.True(world.IsTileVisible(1, 30, 30));
        Assert.False(world.IsTileVisible(2, 30, 30));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        int house = world.UnitCount - 1;
        int ticks = 0;
        for (; ticks < 400 && world.IsUnderConstruction(house); ticks++)
        {
            world.Step();
        }

        // The house takes 400 ticks of work; with the cheat only the walk over is left.
        Assert.False(world.IsUnderConstruction(house), $"still building after {ticks} ticks");
        Assert.True(ticks < 100, $"took {ticks} ticks");
        world.Step();
        Assert.Equal(SimWorld.CheatStockpile, world.GetStockpile(1, ResourceKind.Wood));

        ulong with = world.ComputeChecksum();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        Assert.False(world.HasCheat(1, CheatCode.Gooch));
        Assert.False(world.IsTileVisible(1, 30, 30));
        Assert.NotEqual(with, world.ComputeChecksum());
    }

    [Fact]
    public void Gooch_lifts_the_population_limit()
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.DefineHousing(House, 10);
        world.SpawnUnit(1, Citizen, NavGrid.CellCenter(13, 10), Fix64.FromInt(3));
        int before = world.GetPopulationCapacity(1);
        Assert.True(before < int.MaxValue);

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        Assert.Equal(int.MaxValue, world.GetPopulationCapacity(1));
        Assert.Equal(before, world.GetPopulationCapacity(2));
    }
}
