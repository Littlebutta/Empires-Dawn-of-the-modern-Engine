using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class NavalTests
{
    private const int Citizen = 833;
    private const int Dock = 807;
    private const int Transport = 829;
    private const int Size = 40;

    /// <summary>Land west of column 20, sea from column 20 east, and land again from column 34.</summary>
    private static SimWorld Coast(out int builder)
    {
        var land = new bool[Size * Size];
        var sea = new bool[Size * Size];
        var both = new bool[Size * Size];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool wet = x >= 20 && x < 34;
                land[(y * Size) + x] = !wet;
                sea[(y * Size) + x] = wet;
                both[(y * Size) + x] = true;
            }
        }

        var world = new SimWorld(new NavGrid(Size, Size, land));
        world.SetWaterGrids(new NavGrid(Size, Size, sea), new NavGrid(Size, Size, both));
        world.AddToStockpile(1, ResourceKind.Wood, 1000);
        world.AddToStockpile(1, ResourceKind.Gold, 1000);
        world.AddToStockpile(1, ResourceKind.Food, 1000);
        world.DefineBuildingType(new BuildingType(Dock, 1000, Fix64.FromInt(1), Fix64.FromInt(6), Citizen, 100, 0, 0, 0, 40, 1, 1, false));
        world.DefineShoreBuildingType(Dock);
        world.DefineUnitType(new UnitType(Transport, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(6), 20), Fix64.FromInt(2), 0, 0, Dock, 100, 0, 0, 0, 20));
        world.DefineShipType(Transport);
        world.DefineTransport(Transport, 5);
        builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(15, 10), Fix64.FromInt(2));
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void A_dock_goes_only_on_the_shore_and_its_ships_are_launched_into_the_water()
    {
        SimWorld world = Coast(out int builder);
        Assert.False(world.CanPlaceBuilding(Dock, NavGrid.CellCenter(10, 10)));
        Assert.False(world.CanPlaceBuilding(Dock, NavGrid.CellCenter(26, 10)));
        Assert.True(world.CanPlaceBuilding(Dock, NavGrid.CellCenter(20, 10)));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(20, 10), Dock));
        Run(world, 400);
        int dock = 1;
        Assert.False(world.IsUnderConstruction(dock));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { dock }, default, Transport));
        Run(world, 60);
        int ship = world.UnitCount - 1;
        Assert.True(world.IsShip(ship));
        Assert.True(world.GetPosition(ship).X >= Fix64.FromInt(20));

        // Sent at a spot on land, it sails only as far as the water goes.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { ship }, NavGrid.CellCenter(5, 25)));
        Run(world, 400);
        Assert.InRange(world.GetPosition(ship).X.FloorToInt(), 20, 33);
    }

    [Fact]
    public void Several_units_board_one_transport_beside_a_dock()
    {
        SimWorld world = Coast(out int builder);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(20, 10), Dock));
        Run(world, 400);
        int ship = world.SpawnUnit(1, Transport, NavGrid.CellCenter(22, 10), Fix64.FromInt(2), new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(6), 20));
        var riders = new List<int> { builder };
        for (int i = 0; i < 3; i++)
        {
            riders.Add(world.SpawnUnit(1, Citizen, NavGrid.CellCenter(10, 8 + (i * 2)), Fix64.FromInt(2)));
        }

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Board, riders.ToArray(), default, ship));
        Run(world, 600);
        Assert.True(riders.All(world.IsAboard), string.Join("; ", riders.Select(id =>
            $"{id} at {world.GetPosition(id)} moving {world.IsMoving(id)} boarding {world.GetBoardingTarget(id)}")));
    }

    [Fact]
    public void A_transport_carries_units_across_the_water()
    {
        SimWorld world = Coast(out int builder);
        int ship = world.SpawnUnit(1, Transport, NavGrid.CellCenter(21, 12), Fix64.FromInt(2), new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(6), 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Board, new[] { builder }, default, ship));
        Run(world, 300);
        Assert.True(world.IsAboard(builder), $"builder at {world.GetPosition(builder)}, ship at {world.GetPosition(ship)}, moving {world.IsMoving(builder)}");
        Assert.Equal(new[] { builder }, world.GetPassengers(ship));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Unload, new[] { ship }, NavGrid.CellCenter(37, 12)));
        Run(world, 600);
        Assert.False(world.IsAboard(builder));
        Assert.True(world.GetPosition(builder).X >= Fix64.FromInt(34));
    }

    [Fact]
    public void A_fishing_boat_fishes_at_sea_and_brings_the_catch_to_its_dock()
    {
        const int FishingBoat = 830;
        SimWorld world = Coast(out int builder);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(20, 10), Dock));
        Run(world, 400);
        Assert.False(world.IsUnderConstruction(1));

        world.DefineShipType(FishingBoat);
        int boat = world.SpawnUnit(1, FishingBoat, NavGrid.CellCenter(23, 12), Fix64.FromInt(2));
        world.MakeGatherer(boat, 30, 10);
        int fish = world.AddFishNode(NavGrid.CellCenter(28, 20), Fix64.FromRatio(8, 5), 1000);

        // A citizen on the shore cannot fish; the boat can.
        Assert.False(world.MayGather(builder, fish));
        Assert.True(world.MayGather(boat, fish));
        Assert.Equal(GatherGroup.Fish, world.GetGatherGroup(fish));

        int foodBefore = world.GetStockpile(1, ResourceKind.Food);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { boat }, default, fish));
        Run(world, 1500);
        Assert.True(world.GetNodeAmount(fish) < 1000, $"boat at {world.GetPosition(boat)}");
        Assert.True(world.GetStockpile(1, ResourceKind.Food) > foodBefore, $"boat at {world.GetPosition(boat)} carrying");
    }

    [Fact]
    public void A_player_has_one_flagship_and_its_special_shot_costs_its_Power()
    {
        const int Battleship = 828;
        const int Flagship = 1474;
        SimWorld world = Coast(out _);
        var guns = new UnitStats(3500, 100, Fix64.FromInt(6), Fix64.FromInt(9), 40);
        world.DefineUnitType(new UnitType(Battleship, guns, Fix64.FromInt(1), 0, 0, Dock, 0, 0, 0, 0, 20));
        world.DefineUnitType(new UnitType(Flagship, guns, Fix64.FromInt(1), 0, 0, -1, 0, 0, 0, 0, 20));
        world.DefineShipType(Battleship);
        world.DefineShipType(Flagship);
        world.DefineModeChange(Battleship, Flagship);
        world.DefineModeChange(Flagship, Battleship);
        world.DefineUnitPower(Flagship, 100, Fix64.FromInt(2));
        world.DefineFlagship(Flagship, 1000, 100);
        int first = world.SpawnUnit(1, Battleship, NavGrid.CellCenter(24, 10), Fix64.FromInt(1), guns);
        int second = world.SpawnUnit(1, Battleship, NavGrid.CellCenter(24, 34), Fix64.FromInt(1), guns);
        int enemy = world.SpawnUnit(2, Transport, NavGrid.CellCenter(28, 10), Fix64.Zero, new UnitStats(100000, 0, Fix64.Zero, Fix64.FromInt(2), 20));
        world.Step();

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.ChangeMode, new[] { first }, FixVector2.Zero));
        world.Step();
        Assert.True(world.IsFlagship(first));
        // The flag comes with empty Power.
        Assert.Equal(0, world.GetUnitPower(first));

        // Passing the flag to another ship takes it from the first.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.ChangeMode, new[] { second }, FixVector2.Zero));
        world.Step();
        Assert.True(world.IsFlagship(second));
        Assert.False(world.IsFlagship(first));
        Assert.Equal(Battleship, world.GetTypeId(first));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.ChangeMode, new[] { first }, FixVector2.Zero));
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { first }, default, enemy));
        // Forty seconds: twenty shots of 100, and no special shot yet (80 Power of 100).
        Run(world, 40 * SimWorld.TicksPerSecond - 2);
        Assert.Equal(-1, world.GetSpecialShotTick(first));
        Assert.InRange(world.GetHitPoints(enemy), 100000 - 2100, 100000 - 1900);

        // With the Power full, one shot does a thousand more, and the Power is spent.
        Run(world, 14 * SimWorld.TicksPerSecond);
        Assert.True(world.GetSpecialShotTick(first) > 0);
        Assert.InRange(world.GetHitPoints(enemy), 100000 - 3800, 100000 - 3500);
        Assert.True(world.GetUnitPower(first) < 20);
    }
}
