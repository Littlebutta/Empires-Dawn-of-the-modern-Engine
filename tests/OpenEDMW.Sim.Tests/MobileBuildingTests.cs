using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class MobileBuildingTests
{
    private const int TownCenter = 1107;
    private const int Citizen = 878;

    [Fact]
    public void ATownCentrePacksUpTravelsAndSettlesWithItsDropOff()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.DefineMobileBuilding(TownCenter, Fix64.FromInt(2), 1, 1);
        world.DefineUnitType(new UnitType(Citizen, new UnitStats(50, 2, Fix64.One, Fix64.FromInt(4), 20), Fix64.FromInt(3), 10, 4, TownCenter, 0, 0, 0, 0, 10));
        world.AddToStockpile(1, ResourceKind.Food, 500);
        FixVector2 start = NavGrid.CellCenter(8, 8);
        world.AddDropSite(1, start, Fix64.FromInt(2));
        int centre = world.SpawnUnit(1, TownCenter, start, Fix64.Zero, new UnitStats(3000, 0, Fix64.Zero, Fix64.FromInt(8), 1));
        world.HoldGround(centre);
        Assert.False(world.Grid.IsWalkable(8, 8));
        Assert.False(world.Grid.IsWalkable(9, 9));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { centre }, NavGrid.CellCenter(28, 8)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { centre }, default, Citizen));
        world.Step();
        Assert.True(world.IsPacked(centre));
        Assert.True(world.Grid.IsWalkable(8, 8));

        for (int i = 0; i < 400 && world.IsPacked(centre); i++)
        {
            world.Step();
        }

        Assert.False(world.IsPacked(centre));
        Assert.Equal(28, world.GetPosition(centre).X.FloorToInt());
        Assert.False(world.Grid.IsWalkable(28, 8));
        Assert.True(world.Grid.IsWalkable(8, 8));

        // Training waited for the move; the new citizen comes out at the new place and hands in there.
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        int citizen = world.UnitCount - 1;
        Assert.Equal(Citizen, world.GetTypeId(citizen));
        Assert.True(world.GetPosition(citizen).X.FloorToInt() > 24);
    }
}
