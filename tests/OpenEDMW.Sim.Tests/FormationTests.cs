using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class FormationTests
{
    private static SimWorld World(int count, out int[] units, int owner = 1)
    {
        var walkable = new bool[60 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 40, walkable));
        var soldier = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        units = new int[count];
        for (int i = 0; i < count; i++)
        {
            // A column heading east: the first stands in front.
            units[i] = world.SpawnUnit(owner, 5, NavGrid.CellCenter(12 - i, 20), Fix64.FromInt(2), soldier);
        }

        return world;
    }

    private static void Run(SimWorld world, int seconds)
    {
        for (int i = 0; i < seconds * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }
    }

    private static void SetFormation(SimWorld world, int[] units, Formation formation, int player = 1)
    {
        world.Enqueue(new PlayerCommand(world.Tick, player, CommandType.SetFormation, units, FixVector2.Zero, (int)formation));
        world.Step();
    }

    private static List<(int X, int Y)> Cells(SimWorld world, int[] units) =>
        units.Select(unit => (world.GetPosition(unit).X.FloorToInt(), world.GetPosition(unit).Y.FloorToInt())).ToList();

    [Fact]
    public void A_group_in_Long_Line_draws_up_in_one_rank_across_its_march_and_fronts_the_way_it_came()
    {
        SimWorld world = World(6, out int[] units);
        SetFormation(world, units, Formation.LongLine);
        Assert.All(units, unit => Assert.Equal(Formation.LongLine, world.GetFormation(unit)));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, units, NavGrid.CellCenter(40, 20)));
        Run(world, 30);

        List<(int X, int Y)> cells = Cells(world, units);
        Assert.Equal(6, cells.Distinct().Count());
        // Marching east, the rank runs north to south through the place.
        Assert.All(cells, cell => Assert.Equal(40, cell.X));
        Assert.Equal(new[] { 18, 19, 20, 21, 22, 23 }, cells.Select(cell => cell.Y).OrderBy(y => y).ToArray());
        Assert.All(units, unit =>
        {
            FixVector2 facing = world.GetFacing(unit);
            Assert.True(facing.X > Fix64.FromRatio(9, 10), $"unit {unit} faces {facing.X.ToFloat()}, {facing.Y.ToFloat()}");
        });
    }

    [Fact]
    public void Each_formation_gives_every_unit_a_tile_of_its_own_in_its_shape()
    {
        foreach (Formation formation in Enum.GetValues<Formation>())
        {
            if (formation == Formation.None)
            {
                continue;
            }

            SimWorld world = World(9, out int[] units);
            SetFormation(world, units, formation);
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, units, NavGrid.CellCenter(40, 20)));
            Run(world, 40);

            List<(int X, int Y)> cells = Cells(world, units);
            Assert.True(cells.Distinct().Count() == 9, $"{formation}: units share a tile");
            int wide = cells.Max(cell => cell.Y) - cells.Min(cell => cell.Y) + 1;
            int deep = cells.Max(cell => cell.X) - cells.Min(cell => cell.X) + 1;
            switch (formation)
            {
                case Formation.ShortLine:
                    Assert.Equal((3, 3), (wide, deep));
                    break;
                case Formation.LongLine:
                    Assert.Equal((9, 1), (wide, deep));
                    break;
                case Formation.LooseLine:
                    Assert.Equal((17, 1), (wide, deep));
                    break;
                case Formation.StaggeredLine:
                    Assert.Equal(2, deep);
                    Assert.True(wide >= 9, $"{formation}: {wide} wide");
                    break;
                case Formation.DeepWedge:
                    Assert.Equal((9, 9), (wide, deep));
                    // The point of the wedge leads.
                    Assert.Single(cells, cell => cell.X == cells.Max(other => other.X));
                    break;
                case Formation.ShallowWedge:
                    Assert.Equal(17, wide);
                    Assert.True(deep <= 3, $"{formation}: {deep} deep");
                    break;
                default:
                    // A ring: nobody in the middle, and as wide one way as the other.
                    Assert.DoesNotContain((40, 20), cells);
                    Assert.Equal(wide, deep);
                    Assert.True(wide >= 5, $"{formation}: {wide} wide");
                    break;
            }
        }
    }

    [Fact]
    public void A_circle_facing_out_turns_every_unit_away_from_its_middle()
    {
        SimWorld world = World(8, out int[] units);
        SetFormation(world, units, Formation.OutwardCircle);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, units, NavGrid.CellCenter(40, 20)));
        Run(world, 40);

        FixVector2 middle = NavGrid.CellCenter(40, 20);
        foreach (int unit in units)
        {
            FixVector2 at = world.GetPosition(unit);
            FixVector2 facing = world.GetFacing(unit);
            Fix64 outward = ((at.X - middle.X) * facing.X) + ((at.Y - middle.Y) * facing.Y);
            Assert.True(outward > Fix64.One, $"unit {unit} at {at.X.ToFloat()}, {at.Y.ToFloat()} faces {facing.X.ToFloat()}, {facing.Y.ToFloat()}");
        }
    }

    [Fact]
    public void Units_without_a_formation_go_as_before_and_only_their_owner_sets_one()
    {
        SimWorld plain = World(4, out int[] plainUnits);
        SimWorld other = World(4, out int[] otherUnits);
        // Another player's order changes nothing.
        SetFormation(other, otherUnits, Formation.LongLine, player: 2);
        Assert.All(otherUnits, unit => Assert.Equal(Formation.None, other.GetFormation(unit)));
        plain.Step();
        Assert.Equal(plain.ComputeChecksum(), other.ComputeChecksum());

        // One set and taken away again leaves a group that goes like any other.
        SetFormation(other, otherUnits, Formation.DeepWedge);
        Assert.NotEqual(Formation.None, other.GetFormation(otherUnits[0]));
        plain.Step();
        Assert.NotEqual(plain.ComputeChecksum(), other.ComputeChecksum());
        SetFormation(other, otherUnits, Formation.None);
        plain.Step();
        Assert.Equal(plain.ComputeChecksum(), other.ComputeChecksum());

        plain.Enqueue(new PlayerCommand(plain.Tick, 1, CommandType.Move, plainUnits, NavGrid.CellCenter(40, 20)));
        other.Enqueue(new PlayerCommand(other.Tick, 1, CommandType.Move, otherUnits, NavGrid.CellCenter(40, 20)));
        Run(plain, 30);
        Run(other, 30);
        Assert.Equal(Cells(plain, plainUnits), Cells(other, otherUnits));
        Assert.Equal(plain.ComputeChecksum(), other.ComputeChecksum());
    }

    [Fact]
    public void Buildings_and_a_lone_unit_take_no_formation_place()
    {
        SimWorld world = World(1, out int[] units);
        int hall = world.SpawnUnit(1, 9, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(3), 1));
        SetFormation(world, new[] { units[0], hall }, Formation.LongLine);
        Assert.Equal(Formation.LongLine, world.GetFormation(units[0]));
        Assert.Equal(Formation.None, world.GetFormation(hall));

        // One unit alone walks to the very spot.
        var spot = new FixVector2(Fix64.FromRatio(403, 10), Fix64.FromRatio(207, 10));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, units, spot));
        Run(world, 30);
        Assert.Equal(spot, world.GetPosition(units[0]));
    }

    [Fact]
    public void A_move_with_a_facing_keeps_the_group_to_its_slowest_and_turns_it_that_way_on_arrival()
    {
        var walkable = new bool[60 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 40, walkable));
        var soldier = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        int rider = world.SpawnUnit(1, 6, NavGrid.CellCenter(10, 18), Fix64.FromInt(4), soldier);
        int walker = world.SpawnUnit(1, 5, NavGrid.CellCenter(10, 22), Fix64.FromInt(1), soldier);
        int[] both = { rider, walker };

        // Face north (up the map) once there.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MoveFacing, both, NavGrid.CellCenter(30, 20), SimWorld.PackFacing(0, -1000)));
        Run(world, 5);
        Assert.True(world.KeepsPace(rider));
        Assert.True(world.KeepsPace(walker));
        // Five seconds at one tile a second: the rider has not run ahead.
        Fix64 riderGone = world.GetPosition(rider).X - NavGrid.CellCenter(10, 18).X;
        Fix64 walkerGone = world.GetPosition(walker).X - NavGrid.CellCenter(10, 22).X;
        Assert.InRange(riderGone.ToFloat(), 4.0f, 5.6f);
        Assert.InRange((riderGone - walkerGone).ToFloat(), -1.0f, 1.0f);

        Run(world, 25);
        Assert.False(world.IsMoving(rider));
        Assert.False(world.IsMoving(walker));
        Assert.False(world.KeepsPace(rider));
        Assert.False(world.KeepsPace(walker));
        foreach (int unit in both)
        {
            FixVector2 facing = world.GetFacing(unit);
            Assert.True(facing.Y < -Fix64.FromRatio(9, 10), $"unit {unit} faces {facing.X.ToFloat()}, {facing.Y.ToFloat()}");
        }
    }

    [Fact]
    public void A_plain_move_keeps_the_group_together_only_with_group_speed()
    {
        var walkable = new bool[60 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 40, walkable));
        var soldier = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        int rider = world.SpawnUnit(1, 6, NavGrid.CellCenter(10, 18), Fix64.FromInt(4), soldier);
        int walker = world.SpawnUnit(1, 5, NavGrid.CellCenter(10, 22), Fix64.FromInt(1), soldier);
        int[] both = { rider, walker };

        // "Use Group Speed" off: each walks at its own speed.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, both, NavGrid.CellCenter(50, 20)));
        Run(world, 3);
        Assert.False(world.KeepsPace(rider));
        Assert.False(world.KeepsPace(walker));
        Fix64 riderGone = world.GetPosition(rider).X - NavGrid.CellCenter(10, 18).X;
        Assert.InRange(riderGone.ToFloat(), 10.0f, 12.6f);

        // On: the rider holds back to the walker's step until they get there.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, both, NavGrid.CellCenter(10, 20), SimWorld.MoveAtGroupSpeed));
        Fix64 before = world.GetPosition(rider).X;
        Run(world, 3);
        Assert.True(world.KeepsPace(rider));
        Assert.True(world.KeepsPace(walker));
        Assert.InRange((before - world.GetPosition(rider).X).ToFloat(), 2.0f, 3.6f);

        // A single unit has no group to keep to.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { rider }, NavGrid.CellCenter(50, 18), SimWorld.MoveAtGroupSpeed));
        Run(world, 1);
        Assert.False(world.KeepsPace(rider));
    }

    [Fact]
    public void A_new_order_gives_a_unit_its_own_pace_back()
    {
        var walkable = new bool[60 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 40, walkable));
        var soldier = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        int rider = world.SpawnUnit(1, 6, NavGrid.CellCenter(10, 18), Fix64.FromInt(4), soldier);
        int walker = world.SpawnUnit(1, 5, NavGrid.CellCenter(10, 22), Fix64.FromInt(1), soldier);

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MoveFacing, new[] { rider, walker }, NavGrid.CellCenter(50, 20), SimWorld.PackFacing(1000, 0)));
        Run(world, 2);
        Assert.True(world.KeepsPace(rider));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { rider }, NavGrid.CellCenter(50, 18)));
        Fix64 before = world.GetPosition(rider).X;
        Run(world, 5);
        Assert.False(world.KeepsPace(rider));
        Assert.True(world.KeepsPace(walker));
        Assert.InRange((world.GetPosition(rider).X - before).ToFloat(), 18.0f, 21.0f);
    }

    [Fact]
    public void A_formation_move_with_a_facing_draws_the_line_up_across_that_facing()
    {
        SimWorld world = World(5, out int[] units);
        SetFormation(world, units, Formation.LongLine);
        // Marching east but told to front south: the rank runs west to east.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MoveFacing, units, NavGrid.CellCenter(40, 20), SimWorld.PackFacing(0, 1000)));
        Run(world, 30);

        List<(int X, int Y)> cells = Cells(world, units);
        Assert.All(cells, cell => Assert.Equal(20, cell.Y));
        Assert.Equal(new[] { 38, 39, 40, 41, 42 }, cells.Select(cell => cell.X).OrderBy(x => x).ToArray());
        Assert.All(units, unit => Assert.True(world.GetFacing(unit).Y > Fix64.FromRatio(9, 10)));
    }

    [Fact]
    public void A_unit_shouldered_off_its_place_by_later_arrivals_steps_back_into_it()
    {
        // Units that take up room, coming back from a line into a wedge: the later ones walk
        // through the places of the earlier ones.
        var walkable = new bool[60 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(60, 40, walkable));
        world.DefineUnitRadius(5, Fix64.FromRatio(1, 4));
        var soldier = new UnitStats(100, 0, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        var units = new int[9];
        for (int i = 0; i < 9; i++)
        {
            units[i] = world.SpawnUnit(1, 5, NavGrid.CellCenter(40, 16 + i), Fix64.FromRatio(3, 2), soldier);
        }

        SetFormation(world, units, Formation.DeepWedge);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.MoveFacing, units, NavGrid.CellCenter(22, 20), SimWorld.PackFacing(0, 1000)));
        Run(world, 40);

        var places = new HashSet<(int, int)> { (0, 0), (1, -2), (-1, -2), (2, -4), (-2, -4), (3, -6), (-3, -6), (4, -8), (-4, -8) };
        foreach (int unit in units)
        {
            FixVector2 at = world.GetPosition(unit);
            Assert.False(world.IsMoving(unit));
            Assert.True(places.Remove((at.X.FloorToInt() - 22, at.Y.FloorToInt() - 20)), $"unit {unit} stands at {at.X.ToFloat()}, {at.Y.ToFloat()}");
            // On the middle of its tile, fronting south.
            Assert.Equal(NavGrid.CellCenter(at.X.FloorToInt(), at.Y.FloorToInt()), at);
            Assert.True(world.GetFacing(unit).Y > Fix64.FromRatio(9, 10));
        }
    }
}
