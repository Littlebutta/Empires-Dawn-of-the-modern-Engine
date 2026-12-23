using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>The fog's whole-map steps, done many tiles at a time, give what tile by tile gives.</summary>
public class FogTileTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(1073)]
    [InlineData(57600)]
    public void Seen_tiles_turn_explored_and_the_rest_stay(int length)
    {
        var random = new Random(length);
        byte[] map = Fog(random, length);
        byte[] expected = (byte[])map.Clone();
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] == SimWorld.FogVisible)
            {
                expected[i] = SimWorld.FogExplored;
            }
        }

        SimWorld.DimSeenTiles(map);
        Assert.Equal(expected, map);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(1073)]
    [InlineData(57600)]
    public void Allies_both_get_the_better_of_each_tile(int length)
    {
        var random = new Random(length + 7);
        byte[] first = Fog(random, length);
        byte[] second = Fog(random, length);
        byte[] expected = new byte[length];
        for (int i = 0; i < length; i++)
        {
            expected[i] = Math.Max(first[i], second[i]);
        }

        SimWorld.ShareTiles(first, second);
        Assert.Equal(expected, first);
        Assert.Equal(expected, second);
    }

    private static byte[] Fog(Random random, int length)
    {
        var map = new byte[length];
        for (int i = 0; i < length; i++)
        {
            // Long runs of one value, as on a real map, and odd tiles between.
            map[i] = (byte)(random.Next(10) < 8 && i > 0 ? map[i - 1] : random.Next(3));
        }

        return map;
    }
}
