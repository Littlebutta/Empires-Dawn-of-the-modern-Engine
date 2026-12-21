using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class StraightPathTests
{
    private static NavGrid Open(int width, int height, bool wraps = false)
    {
        var walkable = new bool[width * height];
        Array.Fill(walkable, true);
        return new NavGrid(width, height, walkable, wraps: wraps);
    }

    [Fact]
    public void Open_ground_is_crossed_in_one_straight_line()
    {
        NavGrid grid = Open(30, 30);
        List<(int X, int Y)> path = grid.FindPath(2, 2, 14, 7)!;
        Assert.True(path.Count > 1);
        grid.Smooth(2, 2, path);
        Assert.Equal(new List<(int, int)> { (14, 7) }, path);
    }

    [Fact]
    public void A_long_walk_is_cut_into_straight_stretches_of_at_most_the_longest()
    {
        NavGrid grid = Open(80, 80);
        List<(int X, int Y)> path = grid.FindPath(1, 1, 70, 30)!;
        grid.Smooth(1, 1, path);
        Assert.Equal((70, 30), path[^1]);
        (int X, int Y) from = (1, 1);
        foreach ((int x, int y) in path)
        {
            Assert.True(Math.Max(Math.Abs(x - from.X), Math.Abs(y - from.Y)) <= NavGrid.LongestStraight);
            from = (x, y);
        }
    }

    [Fact]
    public void Straight_stretches_keep_half_a_cell_from_closed_cells()
    {
        var random = new Random(7);
        for (int map = 0; map < 40; map++)
        {
            const int size = 40;
            var walkable = new bool[size * size];
            for (int i = 0; i < walkable.Length; i++)
            {
                walkable[i] = random.Next(100) >= 18;
            }

            var grid = new NavGrid(size, size, walkable);
            for (int trial = 0; trial < 20; trial++)
            {
                int sx = random.Next(size);
                int sy = random.Next(size);
                int gx = random.Next(size);
                int gy = random.Next(size);
                List<(int X, int Y)>? path = grid.FindPath(sx, sy, gx, gy);
                if (path is null || path.Count == 0)
                {
                    continue;
                }

                var cells = new List<(int X, int Y)>(path);
                grid.Smooth(sx, sy, path);
                Assert.Equal(cells[^1], path[^1]);
                Assert.All(path, cell => Assert.Contains(cell, cells));
                (double X, double Y) from = (sx + 0.5, sy + 0.5);
                foreach ((int x, int y) in path)
                {
                    (double X, double Y) to = (x + 0.5, y + 0.5);
                    AssertClear(walkable, size, from, to);
                    from = to;
                }
            }
        }
    }

    [Fact]
    public void A_path_over_the_globes_edge_is_straightened_across_it()
    {
        NavGrid grid = Open(40, 40, wraps: true);
        List<(int X, int Y)> path = grid.FindPath(36, 10, 3, 14)!;
        Assert.True(path.Count > 1);
        grid.Smooth(36, 10, path);
        Assert.Equal(new List<(int, int)> { (3, 14) }, path);
    }

    [Fact]
    public void No_straight_line_over_ground_slower_than_the_paths_own()
    {
        const int size = 30;
        var walkable = new bool[size * size];
        Array.Fill(walkable, true);
        var speed = new int[size * size];
        Array.Fill(speed, NavGrid.FullSpeed);
        // A steep hill in the middle that the search walks round.
        for (int y = 8; y <= 16; y++)
        {
            for (int x = 10; x <= 16; x++)
            {
                speed[(y * size) + x] = NavGrid.SlowestSpeed;
            }
        }

        var grid = new NavGrid(size, size, walkable, speed);
        List<(int X, int Y)> path = grid.FindPath(5, 12, 22, 12)!;
        grid.Smooth(5, 12, path);
        Assert.True(path.Count > 1);
        (int X, int Y) from = (5, 12);
        foreach ((int x, int y) in path)
        {
            // Every stretch keeps off the hill: no point of it lies inside a slow cell.
            for (int i = 0; i < 200; i++)
            {
                double t = (i + 0.5) / 200;
                double px = from.X + 0.5 + ((x - from.X) * t);
                double py = from.Y + 0.5 + ((y - from.Y) * t);
                if (Math.Abs(px - Math.Round(px)) < 1e-6 || Math.Abs(py - Math.Round(py)) < 1e-6)
                {
                    continue;
                }

                Assert.Equal(NavGrid.FullSpeed, grid.GetSpeedPermille((int)Math.Floor(px), (int)Math.Floor(py)));
            }

            from = (x, y);
        }
    }

    /// <summary>Fails when the line between two points comes nearer than half a cell to the inside of a closed cell.</summary>
    private static void AssertClear(bool[] walkable, int size, (double X, double Y) from, (double X, double Y) to)
    {
        const int Samples = 400;
        for (int i = 0; i <= Samples; i++)
        {
            double t = i / (double)Samples;
            double px = from.X + ((to.X - from.X) * t);
            double py = from.Y + ((to.Y - from.Y) * t);
            for (int cy = (int)Math.Floor(py) - 1; cy <= (int)Math.Floor(py) + 1; cy++)
            {
                for (int cx = (int)Math.Floor(px) - 1; cx <= (int)Math.Floor(px) + 1; cx++)
                {
                    bool open = cx >= 0 && cy >= 0 && cx < size && cy < size && walkable[(cy * size) + cx];
                    if (open)
                    {
                        continue;
                    }

                    // Distance (along each axis, square room) from the point to the closed cell.
                    double gapX = Math.Max(Math.Max(cx - px, px - (cx + 1)), 0);
                    double gapY = Math.Max(Math.Max(cy - py, py - (cy + 1)), 0);
                    Assert.True(Math.Max(gapX, gapY) >= 0.5 - 1e-9, $"line {from}->{to} passes {Math.Max(gapX, gapY):0.000} from closed cell ({cx},{cy})");
                }
            }
        }
    }
}
