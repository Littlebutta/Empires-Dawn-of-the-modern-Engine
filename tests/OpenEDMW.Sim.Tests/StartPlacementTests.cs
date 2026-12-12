using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class StartPlacementTests
{
    [Theory]
    [InlineData(1, 8, false)]
    [InlineData(2, 12, false)]
    [InlineData(3, 6, true)]
    public void Starts_are_scattered_apart_and_differ_from_map_to_map(int seed, int players, bool globe)
    {
        SkirmishMap map = SkirmishMap.Generate(seed, 160, players, SkirmishMapType.Plains, globe);
        SkirmishMap other = SkirmishMap.Generate(seed + 100, 160, players, SkirmishMapType.Plains, globe);
        Assert.Equal(players, map.Starts.Count);
        Assert.NotEqual(map.Starts, other.Starts);

        int side = map.Tiles;
        for (int a = 0; a < players; a++)
        {
            for (int b = a + 1; b < players; b++)
            {
                int dx = Math.Abs(map.Starts[a].X - map.Starts[b].X);
                int dy = Math.Abs(map.Starts[a].Y - map.Starts[b].Y);
                if (globe)
                {
                    dx = Math.Min(dx, side - dx);
                    dy = Math.Min(dy, side - dy);
                }

                Assert.True((dx * dx) + (dy * dy) >= 20 * 20, $"starts {a} and {b} are too close: {map.Starts[a]} {map.Starts[b]}");
            }
        }

        // Not all the same distance from the middle, as they were on the old ring.
        var radii = map.Starts.Select(start => ((start.X - (side / 2)) * (start.X - (side / 2))) + ((start.Y - (side / 2)) * (start.Y - (side / 2)))).Distinct().Count();
        Assert.True(radii > 1);
    }
}
