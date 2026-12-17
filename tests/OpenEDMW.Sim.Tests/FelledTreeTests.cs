using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class FelledTreeTests
{
    private const int Width = 20;
    private const int Height = 7;
    private const int TreeColumn = 8;
    private const int TreeRow = 3;

    /// <summary>A field with one closed cell where the trees (or the mine) stand, as a match starts it.</summary>
    private static (SimWorld World, int Worker) Field(bool rockThere = false)
    {
        bool[] Cells(bool forests)
        {
            var cells = new bool[Width * Height];
            Array.Fill(cells, true);
            cells[(TreeRow * Width) + TreeColumn] = forests && !rockThere;
            return cells;
        }

        var world = new SimWorld(new NavGrid(Width, Height, Cells(false)));
        world.SetRoughGrid(GroundPass.Cliffs, new NavGrid(Width, Height, Cells(false)));
        world.SetRoughGrid(GroundPass.Forests, new NavGrid(Width, Height, Cells(true)));
        world.SetRoughGrid(GroundPass.Cliffs | GroundPass.Forests, new NavGrid(Width, Height, Cells(true)));
        int worker = world.SpawnUnit(1, 9, NavGrid.CellCenter(6, TreeRow), Fix64.FromInt(4));
        world.MakeGatherer(worker, 30, 20);
        world.AddDropSite(1, NavGrid.CellCenter(3, TreeRow), Fix64.FromInt(2));
        return (world, worker);
    }

    private static int Node(SimWorld world, ResourceKind kind, int amount) =>
        world.AddResourceNode(kind, NavGrid.CellCenter(TreeColumn, TreeRow), Fix64.FromRatio(8, 5), amount);

    private static void Work(SimWorld world, int worker, int node, int seconds)
    {
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { worker }, FixVector2.Zero, node));
        for (int tick = 0; tick < seconds * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }
    }

    [Fact]
    public void A_tree_felled_to_its_last_log_gives_its_ground_back()
    {
        (SimWorld world, int worker) = Field();
        int tree = Node(world, ResourceKind.Wood, 3);
        Assert.False(world.Grid.IsWalkable(TreeColumn, TreeRow));

        Work(world, worker, tree, 60);
        Assert.Equal(0, world.GetNodeAmount(tree));
        Assert.True(world.Grid.IsWalkable(TreeColumn, TreeRow));

        // A soldier walks onto the very spot.
        int soldier = world.SpawnUnit(1, 5, NavGrid.CellCenter(12, TreeRow), Fix64.FromInt(4));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { soldier }, NavGrid.CellCenter(TreeColumn, TreeRow)));
        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.Equal(TreeColumn, world.GetPosition(soldier).X.FloorToInt());
        Assert.Equal(TreeRow, world.GetPosition(soldier).Y.FloorToInt());
    }

    [Fact]
    public void Two_trees_on_one_cell_keep_it_closed_until_both_are_down()
    {
        (SimWorld world, int worker) = Field();
        int first = Node(world, ResourceKind.Wood, 2);
        int second = Node(world, ResourceKind.Wood, 2);

        // The worker goes on to the second tree by itself: the cell stays closed for as long as that one stands.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, new[] { worker }, FixVector2.Zero, first));
        bool sawOneDown = false;
        for (int tick = 0; tick < 80 * SimWorld.TicksPerSecond && world.GetNodeAmount(second) > 0; tick++)
        {
            world.Step();
            if (world.GetNodeAmount(first) == 0 && world.GetNodeAmount(second) > 0)
            {
                sawOneDown = true;
                Assert.False(world.Grid.IsWalkable(TreeColumn, TreeRow));
            }
        }

        Assert.True(sawOneDown);
        Assert.Equal(0, world.GetNodeAmount(second));
        Assert.True(world.Grid.IsWalkable(TreeColumn, TreeRow));
    }

    [Fact]
    public void A_tree_beside_a_rock_or_on_a_cliff_opens_nothing()
    {
        (SimWorld world, int worker) = Field(rockThere: true);
        int tree = Node(world, ResourceKind.Wood, 2);

        Work(world, worker, tree, 40);
        Assert.Equal(0, world.GetNodeAmount(tree));
        Assert.False(world.Grid.IsWalkable(TreeColumn, TreeRow));
    }

    [Fact]
    public void A_stone_mine_dug_out_gives_its_ground_back()
    {
        (SimWorld world, int worker) = Field(rockThere: true);
        int mine = Node(world, ResourceKind.Stone, 2);

        Work(world, worker, mine, 60);
        Assert.Equal(0, world.GetNodeAmount(mine));
        Assert.True(world.Grid.IsWalkable(TreeColumn, TreeRow));
    }

    [Fact]
    public void A_gold_mine_worked_out_stays_and_still_gives_gold_slowly()
    {
        (SimWorld world, int worker) = Field(rockThere: true);
        int mine = Node(world, ResourceKind.Gold, 2);

        Work(world, worker, mine, 60);
        Assert.True(world.IsMineSpent(mine));
        Assert.Equal(SimWorld.SpentMineHolds, world.GetNodeAmount(mine));
        Assert.False(world.Grid.IsWalkable(TreeColumn, TreeRow));
        int fresh = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(2, 2), Fix64.FromRatio(8, 5), 100);
        Assert.Equal(world.GetWorkMilliseconds(worker, fresh) * 100 / SimWorld.SpentMinePercent, world.GetWorkMilliseconds(worker, mine));
        Work(world, worker, mine, 240);
        Assert.Equal(SimWorld.SpentMineHolds, world.GetNodeAmount(mine));
        Assert.True(world.IsMineSpent(mine));
    }
}
