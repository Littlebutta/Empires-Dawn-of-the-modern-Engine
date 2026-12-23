using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>
/// The pieces of connected ground a grid keeps up to date near each change must always be the
/// ones a grid made afresh from the same cells finds.
/// </summary>
public class RegionUpkeepTests
{
    private static readonly int[] Masks = { 1, 2, 4, 3, 5 };

    [Theory]
    [InlineData(24, 24, false, 1)]
    [InlineData(24, 24, false, 2)]
    [InlineData(31, 17, false, 3)]
    [InlineData(20, 16, true, 4)]
    [InlineData(18, 18, true, 5)]
    [InlineData(40, 40, false, 6)]
    public void Pieces_kept_near_each_change_match_numbering_afresh(int width, int height, bool wraps, int seed)
    {
        var random = new Random(seed);
        var walkable = new bool[width * height];
        for (int i = 0; i < walkable.Length; i++)
        {
            walkable[i] = random.Next(100) < 72;
        }

        var grid = new NavGrid(width, height, walkable, wraps: wraps);
        var gates = new Dictionary<(int X, int Y), int>();
        for (int step = 0; step < 400; step++)
        {
            int kind = random.Next(10);
            int x = random.Next(width);
            int y = random.Next(height);
            if (kind < 4)
            {
                // A building: a block of cells.
                grid.BlockCells(Block(x, y, 1 + random.Next(4), 1 + random.Next(4)));
            }
            else if (kind < 5)
            {
                // A wall: a line of cells.
                bool across = random.Next(2) == 0;
                grid.BlockCells(Enumerable.Range(0, 3 + random.Next(12)).Select(i => across ? (x + i, y) : (x, y + i)));
            }
            else if (kind < 8)
            {
                // A felled tree, or a building gone.
                grid.OpenCells(kind == 5 ? Block(x, y, 1 + random.Next(4), 1 + random.Next(4)) : new[] { (x, y) });
            }
            else if (kind < 9)
            {
                // A gate on a closed cell, or a gate taken away.
                int wx = ((x % width) + width) % width;
                int wy = ((y % height) + height) % height;
                if (!grid.IsWalkable(wx, wy))
                {
                    int owner = random.Next(4) - 1;
                    grid.SetGate(wx, wy, owner);
                    if (owner >= 0)
                    {
                        gates[(wx, wy)] = owner;
                    }
                    else
                    {
                        gates.Remove((wx, wy));
                    }
                }
            }
            else
            {
                // Several changes with nobody asking in between.
                for (int more = 0; more < 6; more++)
                {
                    grid.BlockCells(Block(random.Next(width), random.Next(height), 1 + random.Next(3), 1 + random.Next(3)));
                    grid.OpenCells(Block(random.Next(width), random.Next(height), 1 + random.Next(3), 1 + random.Next(3)));
                }
            }

            if (random.Next(3) > 0)
            {
                AssertSamePieces(grid, Afresh(grid, width, height, wraps, gates), width, height);
            }
        }
    }

    [Fact]
    public void A_building_in_open_ground_and_a_felled_tree_need_no_numbering_of_the_whole_map()
    {
        var walkable = new bool[200 * 200];
        Array.Fill(walkable, true);
        var grid = new NavGrid(200, 200, walkable);
        Assert.Equal(0, grid.GetRegion(5, 5));
        int before = grid.Renumberings;

        grid.BlockCells(Block(100, 100, 4, 4));
        Assert.Equal(grid.GetRegion(99, 99), grid.GetRegion(104, 104));
        Assert.Equal(-1, grid.GetRegion(101, 101));
        grid.OpenCells(Block(100, 100, 4, 4));
        grid.BlockCells(new[] { (50, 50) });
        grid.OpenCells(new[] { (50, 50) });
        Assert.Equal(grid.GetRegion(50, 50), grid.GetRegion(101, 101));
        Assert.Equal(before, grid.Renumberings);

        // A ring of wall cuts the ground in two: numbered again, and the inside is its own piece.
        var ring = new List<(int X, int Y)>();
        for (int i = 0; i <= 10; i++)
        {
            ring.AddRange(new[] { (20 + i, 20), (20 + i, 30), (20, 20 + i), (30, 20 + i) });
        }

        grid.BlockCells(ring);
        Assert.NotEqual(grid.GetRegion(25, 25), grid.GetRegion(5, 5));
        Assert.Equal(before + 1, grid.Renumberings);
    }

    private static IEnumerable<(int X, int Y)> Block(int x, int y, int wide, int deep)
    {
        for (int dy = 0; dy < deep; dy++)
        {
            for (int dx = 0; dx < wide; dx++)
            {
                yield return (x + dx, y + dy);
            }
        }
    }

    private static NavGrid Afresh(NavGrid grid, int width, int height, bool wraps, Dictionary<(int X, int Y), int> gates)
    {
        var walkable = new bool[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                walkable[(y * width) + x] = grid.IsWalkable(x, y);
            }
        }

        var fresh = new NavGrid(width, height, walkable, wraps: wraps);
        foreach (((int x, int y), int owner) in gates)
        {
            fresh.SetGate(x, y, owner);
        }

        return fresh;
    }

    private static void AssertSamePieces(NavGrid kept, NavGrid fresh, int width, int height)
    {
        foreach (int mask in Masks.Prepend(0))
        {
            var forward = new Dictionary<int, int>();
            var backward = new Dictionary<int, int>();
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int a = kept.GetRegion(x, y, mask);
                    int b = fresh.GetRegion(x, y, mask);
                    Assert.True(a < 0 == b < 0, $"cell {x},{y} mask {mask}: kept {a}, afresh {b}");
                    if (a < 0)
                    {
                        continue;
                    }

                    if (forward.TryGetValue(a, out int seen))
                    {
                        Assert.True(seen == b, $"cell {x},{y} mask {mask}: piece {a} is two pieces afresh");
                    }
                    else
                    {
                        forward[a] = b;
                    }

                    if (backward.TryGetValue(b, out int had))
                    {
                        Assert.True(had == a, $"cell {x},{y} mask {mask}: piece {b} afresh is two kept pieces");
                    }
                    else
                    {
                        backward[b] = a;
                    }
                }
            }
        }
    }
}
