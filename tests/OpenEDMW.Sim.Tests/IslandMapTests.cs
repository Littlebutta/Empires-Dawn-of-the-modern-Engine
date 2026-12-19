using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>
/// Island maps keep open sea between the players however many there are, and the map sizes past
/// Huge are really made at their size.
/// </summary>
public sealed class IslandMapTests
{
    /// <summary>Number of separate pieces of dry land the starts stand on, and the share of the map under water in percent.</summary>
    private static (int Landmasses, int WaterPercent) Measure(SkirmishMap map)
    {
        int side = map.PointsPerSide;
        var piece = new int[side * side];
        int water = 0;
        for (int i = 0; i < piece.Length; i++)
        {
            if (map.IsUnderWater(i % side, i / side))
            {
                piece[i] = -1;
                water++;
            }
        }

        int pieces = 0;
        var open = new Stack<int>();
        for (int i = 0; i < piece.Length; i++)
        {
            if (piece[i] != 0)
            {
                continue;
            }

            pieces++;
            piece[i] = pieces;
            open.Push(i);
            while (open.Count > 0)
            {
                int at = open.Pop();
                int column = at % side;
                int row = at / side;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int x = column + dx;
                    int y = row + dy;
                    if (x < 0 || y < 0 || x >= side || y >= side || piece[(y * side) + x] != 0)
                    {
                        continue;
                    }

                    piece[(y * side) + x] = pieces;
                    open.Push((y * side) + x);
                }
            }
        }

        int landmasses = map.Starts.Select(start => piece[(start.Y * side) + start.X]).Distinct().Count();
        return (landmasses, water * 100 / piece.Length);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(20)]
    public void SmallIslandsGiveEveryPlayerAnIsland(int players)
    {
        for (int seed = 1; seed <= 3; seed++)
        {
            SkirmishMap map = SkirmishMap.Generate(seed, 80, players, SkirmishMapType.Islands);
            (int landmasses, int water) = Measure(map);
            Assert.Equal(players, landmasses);
            Assert.True(water >= 50, $"{players} players, seed {seed}: only {water}% water");
            Assert.Equal(SkirmishMap.SmallestSide(players, SkirmishMapType.Islands), map.Tiles);
        }
    }

    [Theory]
    [InlineData(SkirmishMapType.LargeIslands, 8, 4)]
    [InlineData(SkirmishMapType.Oceania, 12, 12)]
    public void OtherIslandMapsKeepSeaBetweenIslands(SkirmishMapType type, int players, int fewestIslands)
    {
        for (int seed = 1; seed <= 3; seed++)
        {
            (int landmasses, int water) = Measure(SkirmishMap.Generate(seed, 80, players, type));
            // A pair standing too far apart for a neck of land between them may get two islands.
            Assert.InRange(landmasses, fewestIslands, players);
            Assert.True(water >= 45, $"{type}, seed {seed}: only {water}% water");
        }
    }

    [Fact]
    public void TeamIslandsGiveEachTeamOneIsland()
    {
        int[] teams = { 1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2 };
        SkirmishMap map = SkirmishMap.Generate(4, 80, teams.Length, SkirmishMapType.TeamIslands, teams: teams);
        (int landmasses, int water) = Measure(map);
        Assert.Equal(2, landmasses);
        Assert.True(water >= 45, $"only {water}% water");
    }

    /// <summary>Every separate piece of dry land on the map, by its size in grid points, and the piece each start stands on.</summary>
    private static (List<int> Sizes, int[] StartPieces) Pieces(SkirmishMap map)
    {
        int side = map.PointsPerSide;
        var piece = new int[side * side];
        var sizes = new List<int> { 0 };
        var open = new Stack<int>();
        for (int i = 0; i < piece.Length; i++)
        {
            if (map.IsUnderWater(i % side, i / side))
            {
                piece[i] = -1;
            }
        }

        for (int i = 0; i < piece.Length; i++)
        {
            if (piece[i] != 0)
            {
                continue;
            }

            sizes.Add(0);
            piece[i] = sizes.Count - 1;
            open.Push(i);
            while (open.Count > 0)
            {
                int at = open.Pop();
                sizes[^1]++;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int x = (at % side) + dx;
                    int y = (at / side) + dy;
                    if (x >= 0 && y >= 0 && x < side && y < side && piece[(y * side) + x] == 0)
                    {
                        piece[(y * side) + x] = sizes.Count - 1;
                        open.Push((y * side) + x);
                    }
                }
            }
        }

        return (sizes, map.Starts.Select(start => piece[(start.Y * side) + start.X]).ToArray());
    }

    [Theory]
    [InlineData(SkirmishMapType.Islands)]
    [InlineData(SkirmishMapType.LargeIslands)]
    [InlineData(SkirmishMapType.TeamIslands)]
    [InlineData(SkirmishMapType.Oceania)]
    public void IslandsKeepTheirSizeOnBigMapsAndGrowInNumber(SkirmishMapType type)
    {
        // Devin (2026-12-18): on Colossal the islands were far too big; they should stay about the
        // size they are on Huge, with more of them spread over the map.
        for (int seed = 1; seed <= 2; seed++)
        {
            (List<int> huge, int[] hugeStarts) = Pieces(SkirmishMap.Generate(seed, 240, 4, type));
            (List<int> colossal, int[] colossalStarts) = Pieces(SkirmishMap.Generate(seed, 720, 4, type));
            int hugeLargest = hugeStarts.Max(p => huge[p]);
            int colossalLargest = colossalStarts.Max(p => colossal[p]);
            Assert.True(colossalLargest <= hugeLargest * 3 / 2 + 400, $"{type}, seed {seed}: start island {colossalLargest} points on Colossal against {hugeLargest} on Huge");
            Assert.True(colossal.Count > huge.Count * 4, $"{type}, seed {seed}: {colossal.Count - 1} islands on Colossal against {huge.Count - 1} on Huge");
        }
    }

    [Theory]
    [InlineData(SkirmishMapType.Mediterranean, 120)]
    [InlineData(SkirmishMapType.CaspianSea, 240)]
    [InlineData(SkirmishMapType.Peloponnese, 160)]
    [InlineData(SkirmishMapType.Mediterranean, 720)]
    [InlineData(SkirmishMapType.Peloponnese, 480)]
    [InlineData(SkirmishMapType.Continental, 720)]
    [InlineData(SkirmishMapType.Coastal, 480)]
    public void LandMapsKeepEveryStartOnOneLandmassWithWaterSomewhere(SkirmishMapType type, int tiles)
    {
        for (int seed = 1; seed <= 2; seed++)
        {
            SkirmishMap map = SkirmishMap.Generate(seed, tiles, 6, type);
            (_, int[] starts) = Pieces(map);
            Assert.All(starts, piece => Assert.True(piece > 0, $"{type} {tiles}, seed {seed}: a start is under water"));
            Assert.Single(starts.Distinct());
            int water = 0;
            for (int row = 0; row < map.PointsPerSide; row++)
            {
                for (int column = 0; column < map.PointsPerSide; column++)
                {
                    water += map.IsUnderWater(column, row) ? 1 : 0;
                }
            }

            Assert.True(water > 0, $"{type} {tiles}, seed {seed}: no water at all");
        }
    }

    [Fact]
    public void MapsPastHugeAreMadeAtTheirSize()
    {
        Assert.Equal(480, SkirmishMap.Generate(1, 480, 4).Tiles);
        Assert.Equal(720, SkirmishMap.MaxTiles);
        Assert.Equal(720, SkirmishMap.GlobeSide(480));
    }
}
