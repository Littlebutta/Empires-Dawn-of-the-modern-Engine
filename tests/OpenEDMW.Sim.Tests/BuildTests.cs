using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class BuildTests
{
    private const int Citizen = 833;
    private const int House = 1485;

    private static SimWorld World(out int builder)
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(4, 4), Fix64.FromInt(3));
        return world;
    }

    [Fact]
    public void Builders_work_from_the_side_of_the_site_they_reach_first()
    {
        SimWorld world = World(out int first);
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        int second = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(24, 26), Fix64.FromInt(3));
        int third = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(16, 4), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { first, second, third }, NavGrid.CellCenter(15, 15), House));
        for (int tick = 0; tick < 200 && !new[] { first, second, third }.All(world.IsConstructing); tick++)
        {
            world.Step();
        }

        // Each works from the edge nearest where it came from, right beside the 3 by 3 footprint (14..16).
        foreach (int builder in new[] { first, second, third })
        {
            Assert.True(world.IsConstructing(builder), $"builder {builder} at {world.GetPosition(builder)}");
            FixVector2 at = world.GetPosition(builder);
            Fix64 gapX = Fix64.Max(Fix64.Zero, Fix64.Abs(at.X - Fix64.FromRatio(31, 2)) - Fix64.FromRatio(3, 2));
            Fix64 gapY = Fix64.Max(Fix64.Zero, Fix64.Abs(at.Y - Fix64.FromRatio(31, 2)) - Fix64.FromRatio(3, 2));
            Assert.True(new FixVector2(gapX, gapY).Length <= Fix64.One, $"builder {builder} works from {at}");
        }

        Assert.True(world.GetPosition(first).X < Fix64.FromInt(15) && world.GetPosition(first).Y < Fix64.FromInt(15), "the first came from the top left");
        Assert.True(world.GetPosition(second).Y > Fix64.FromInt(16), "the second came from below");
        Assert.True(world.GetPosition(third).Y < Fix64.FromInt(14), "the third came from above");
    }

    [Fact]
    public void A_finished_tower_shoots_enemies_in_reach_and_an_unfinished_one_does_not()
    {
        const int Tower = 1093;
        SimWorld world = World(out int builder);
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineBuildingType(new BuildingType(Tower, 1250, Fix64.FromInt(1), Fix64.FromInt(8), Citizen, 25, 0, 0, 0, 60, 0, 0, false)
        {
            Weapon = new UnitStats(1, 60, Fix64.FromInt(6), Fix64.FromInt(8), 20),
        });
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), Tower));
        world.Step();
        int tower = 1;
        int enemy = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(18, 10), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 20));
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        Assert.True(world.IsUnderConstruction(tower));
        Assert.Equal(500, world.GetHitPoints(enemy));
        for (int i = 0; i < 600 && world.IsUnderConstruction(tower); i++)
        {
            world.Step();
        }

        for (int i = 0; i < 100; i++)
        {
            world.Step();
        }

        Assert.True(world.GetHitPoints(enemy) < 500);
    }

    [Fact]
    public void BuilderPaysWalksOverAndFinishesTheBuilding()
    {
        SimWorld world = World(out int builder);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();

        Assert.Equal(2, world.UnitCount);
        Assert.Equal(75, world.GetStockpile(1, ResourceKind.Wood));
        Assert.True(world.IsUnderConstruction(1));
        Assert.False(world.Grid.IsWalkable(14, 10));
        Assert.False(world.Grid.IsWalkable(15, 11));
        Assert.True(world.Grid.IsWalkable(16, 10));

        for (int i = 0; i < 400 && world.IsUnderConstruction(1); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(1));
        Assert.Equal(400, world.GetHitPoints(1));
        Assert.Equal(1000, world.GetBuildProgressPermille(1));
        world.Step();
        Assert.Equal(-1, world.GetBuildJob(builder));
    }

    [Fact]
    public void EvenSizedBuildingsSitOnCellCornersAndCannotOverlap()
    {
        const int Granary = 900;
        SimWorld world = World(out int builder);
        world.AddToStockpile(1, ResourceKind.Wood, 500);
        world.DefineBuildingType(new BuildingType(Granary, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 0, 0, false) { Width = 2, Depth = 2 });

        FixVector2 snapped = world.SnapBuildingPosition(Granary, new FixVector2(Fix64.FromRatio(143, 10), Fix64.FromRatio(98, 10)));
        Assert.Equal(new FixVector2(Fix64.FromInt(14), Fix64.FromInt(10)), snapped);
        Assert.Equal((2, 2), world.GetBuildingCells(Granary));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, snapped, Granary));
        world.Step();
        Assert.False(world.Grid.IsWalkable(13, 9));
        Assert.False(world.Grid.IsWalkable(14, 10));
        Assert.True(world.Grid.IsWalkable(15, 10));
        Assert.True(world.Grid.IsWalkable(12, 10));

        // A second granary one cell over would overlap; two cells over it fits beside the first.
        Assert.False(world.CanPlaceBuilding(Granary, new FixVector2(Fix64.FromInt(15), Fix64.FromInt(10))));
        Assert.True(world.CanPlaceBuilding(Granary, new FixVector2(Fix64.FromInt(16), Fix64.FromInt(10))));
    }

    [Fact]
    public void BuilderGoesOnToTheNextUnfinishedBuilding()
    {
        SimWorld world = World(out int builder);
        int other = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(5, 5), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { other }, NavGrid.CellCenter(22, 10), House));
        world.Step();

        // The second builder is called away at once, so its house is left as a foundation.
        world.Enqueue(new PlayerCommand(1, 1, CommandType.Move, new[] { other }, NavGrid.CellCenter(2, 28)));
        for (int i = 0; i < 1200 && (world.IsUnderConstruction(2) || world.IsUnderConstruction(3)); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(2));
        Assert.False(world.IsUnderConstruction(3));
        world.Step();
        Assert.Equal(-1, world.GetBuildJob(builder));
    }

    [Fact]
    public void NothingIsBuiltOnClosedGroundOrWithoutTheMoney()
    {
        SimWorld world = World(out int builder);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        // The second one would overlap the first.
        world.Enqueue(new PlayerCommand(1, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(15, 10), House));
        world.Step();
        Assert.Equal(2, world.UnitCount);

        // Three more are paid for, the fifth is not.
        for (int i = 0; i < 4; i++)
        {
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(4 + (i * 4), 24), House));
            world.Step();
        }

        Assert.Equal(5, world.UnitCount);
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Wood));
    }

    [Fact]
    public void A_builder_kept_a_step_from_the_site_still_builds_it()
    {
        // Every cell touching the footprint (13-15, 9-11) is closed, as water or a cliff edge
        // would be: the nearest a builder gets is a cell further out.
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        for (int x = 12; x <= 16; x++)
        {
            for (int y = 8; y <= 12; y++)
            {
                bool footprint = x is >= 13 and <= 15 && y is >= 9 and <= 11;
                walkable[(y * 32) + x] = footprint;
            }
        }

        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        // It stands 1.2 tiles from the west edge of the footprint, as close as the ground lets it.
        int builder = world.SpawnUnit(1, Citizen, new FixVector2(Fix64.FromRatio(118, 10), Fix64.FromRatio(105, 10)), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        for (int i = 0; i < 600 && (world.Tick < 2 || world.IsUnderConstruction(1)); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(1));
    }

    [Fact]
    public void A_builder_held_two_cells_out_still_builds_it()
    {
        // Two rings of cells around the footprint (13-15, 9-11) are closed, as a crowd of
        // buildings would close them: the walk ends in the next ring, about two tiles out.
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        for (int x = 11; x <= 17; x++)
        {
            for (int y = 7; y <= 13; y++)
            {
                bool footprint = x is >= 13 and <= 15 && y is >= 9 and <= 11;
                walkable[(y * 32) + x] = footprint;
            }
        }

        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        int builder = world.SpawnUnit(1, Citizen, new FixVector2(Fix64.FromRatio(109, 10), Fix64.FromRatio(105, 10)), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        for (int i = 0; i < 600 && (world.Tick < 2 || world.IsUnderConstruction(1)); i++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(1));
    }

    [Fact]
    public void A_site_across_a_closed_line_cannot_be_reached()
    {
        // Column 10 is closed from top to bottom: the map is two pieces of ground.
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        for (int y = 0; y < 32; y++)
        {
            walkable[(y * 32) + 10] = false;
        }

        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(4, 4), Fix64.FromInt(3));
        Assert.True(world.CanReachSite(builder, House, NavGrid.CellCenter(5, 14)));
        Assert.False(world.CanReachSite(builder, House, NavGrid.CellCenter(20, 14)));
        // A footprint against the line is reached from its own side.
        Assert.True(world.CanReachSite(builder, House, NavGrid.CellCenter(8, 14)));
    }

    [Fact]
    public void AnotherOrderTakesTheBuilderOffTheSite()
    {
        SimWorld world = World(out int builder);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        Assert.Equal(1, world.GetBuildJob(builder));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { builder }, NavGrid.CellCenter(2, 2)));
        world.Step();
        Assert.Equal(-1, world.GetBuildJob(builder));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Assist, new[] { builder }, FixVector2.Zero, 1));
        world.Step();
        Assert.Equal(1, world.GetBuildJob(builder));
    }

    [Fact]
    public void BuildersRepairADamagedBuildingAndThenStop()
    {
        SimWorld world = World(out int builder);
        int enemy = world.SpawnUnit(2, 1, NavGrid.CellCenter(17, 10), Fix64.FromInt(3), new UnitStats(100, 50, Fix64.Zero, Fix64.FromInt(6), 5));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Enqueue(new PlayerCommand(0, 2, CommandType.Move, new[] { enemy }, NavGrid.CellCenter(29, 29)));
        for (int i = 0; i < 400 && (world.Tick < 2 || world.IsUnderConstruction(2)); i++)
        {
            world.Step();
        }

        Assert.False(world.NeedsRepair(2));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { builder }, NavGrid.CellCenter(4, 4)));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Attack, new[] { enemy }, FixVector2.Zero, 2));
        for (int i = 0; i < 400 && world.GetHitPoints(2) > 200; i++)
        {
            world.Step();
        }

        Assert.True(world.NeedsRepair(2));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { enemy }, NavGrid.CellCenter(29, 29)));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Assist, new[] { builder }, FixVector2.Zero, 2));
        world.Step();
        Assert.Equal(2, world.GetBuildJob(builder));
        for (int i = 0; i < 600 && world.NeedsRepair(2); i++)
        {
            world.Step();
        }

        Assert.Equal(400, world.GetHitPoints(2));
        world.Step();
        Assert.Equal(-1, world.GetBuildJob(builder));
    }

    [Fact]
    public void AFinishedIncomeBuildingPaysItsOwnerButAFoundationDoesNot()
    {
        SimWorld world = World(out int builder);
        world.DefineIncome(new BuildingIncome(House, ResourceKind.Food, 10, 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        world.Enqueue(new PlayerCommand(1, 1, CommandType.Stop, new[] { builder }, default));
        for (int i = 0; i < 60; i++)
        {
            world.Step();
        }

        Assert.True(world.IsUnderConstruction(1));
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Food));

        int warehouse = world.SpawnUnit(1, House, NavGrid.CellCenter(24, 24), Fix64.FromInt(1));
        Assert.False(world.IsUnderConstruction(warehouse));
        int before = world.Tick;
        for (int i = 0; i < 100; i++)
        {
            world.Step();
        }

        Assert.Equal(50, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(before + 100, world.Tick);
    }
}
