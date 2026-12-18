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

    [Fact]
    public void MapsPastHugeAreMadeAtTheirSize()
    {
        Assert.Equal(480, SkirmishMap.Generate(1, 480, 4).Tiles);
        Assert.Equal(720, SkirmishMap.MaxTiles);
        Assert.Equal(720, SkirmishMap.GlobeSide(480));
    }
}
