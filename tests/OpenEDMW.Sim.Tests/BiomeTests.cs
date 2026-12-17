using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>The lobby's choice of land: each biome paints the climates it promises and leaves the land itself alone.</summary>
public sealed class BiomeTests
{
    private static Dictionary<MapClimate, int> Shares(SkirmishMap map)
    {
        var counts = new Dictionary<MapClimate, int>();
        int total = 0;
        for (int row = 0; row < map.PointsPerSide; row++)
        {
            for (int column = 0; column < map.PointsPerSide; column++)
            {
                if (map.IsUnderWater(column, row))
                {
                    continue;
                }

                MapClimate climate = map.GetClimate(column, row);
                counts[climate] = counts.GetValueOrDefault(climate) + 1;
                total++;
            }
        }

        // Percent of the dry land in each climate.
        foreach (MapClimate climate in counts.Keys.ToList())
        {
            counts[climate] = counts[climate] * 100 / Math.Max(1, total);
        }

        return counts;
    }

    [Theory]
    [InlineData(3)]
    [InlineData(11)]
    public void Each_biome_paints_its_own_climates(int seed)
    {
        Dictionary<MapClimate, int> snow = Shares(SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.Plains, biome: MapBiome.Snow));
        Assert.True(snow.GetValueOrDefault(MapClimate.Snow) >= 60, $"snow {snow.GetValueOrDefault(MapClimate.Snow)}%");
        Assert.Equal(0, snow.GetValueOrDefault(MapClimate.Desert));

        Dictionary<MapClimate, int> desert = Shares(SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.Plains, biome: MapBiome.Desert));
        Assert.True(desert.GetValueOrDefault(MapClimate.Desert) >= 50, $"desert {desert.GetValueOrDefault(MapClimate.Desert)}%");
        Assert.Equal(0, desert.GetValueOrDefault(MapClimate.Snow));

        Dictionary<MapClimate, int> green = Shares(SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.Plains, biome: MapBiome.Temperate));
        Assert.Equal(0, green.GetValueOrDefault(MapClimate.Snow) + green.GetValueOrDefault(MapClimate.Desert));
        Assert.True(green.GetValueOrDefault(MapClimate.Temperate) >= 50);

        Dictionary<MapClimate, int> savanna = Shares(SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.Plains, biome: MapBiome.Savanna));
        Assert.True(savanna.GetValueOrDefault(MapClimate.Dry) >= 90, $"dry {savanna.GetValueOrDefault(MapClimate.Dry)}%");

        Dictionary<MapClimate, int> mixed = Shares(SkirmishMap.Generate(seed, 128, 4, SkirmishMapType.Plains, biome: MapBiome.Mixed));
        Assert.True(mixed.GetValueOrDefault(MapClimate.Snow) >= 5, $"snow {mixed.GetValueOrDefault(MapClimate.Snow)}%");
        Assert.True(mixed.GetValueOrDefault(MapClimate.Desert) >= 5, $"desert {mixed.GetValueOrDefault(MapClimate.Desert)}%");
        Assert.True(mixed.GetValueOrDefault(MapClimate.Temperate) >= 10, $"green {mixed.GetValueOrDefault(MapClimate.Temperate)}%");
    }

    [Fact]
    public void The_biome_changes_only_the_looks()
    {
        SkirmishMap random = SkirmishMap.Generate(5, 128, 4, SkirmishMapType.Continental);
        SkirmishMap snow = SkirmishMap.Generate(5, 128, 4, SkirmishMapType.Continental, biome: MapBiome.Snow);
        Assert.Equal(random.Starts, snow.Starts);
        for (int row = 0; row < random.PointsPerSide; row += 7)
        {
            for (int column = 0; column < random.PointsPerSide; column += 7)
            {
                Assert.Equal(random.GetHeight(column, row), snow.GetHeight(column, row));
            }
        }
    }

    [Fact]
    public void A_globe_keeps_its_poles_whatever_the_lobby_asks()
    {
        SkirmishMap globe = SkirmishMap.Generate(5, SkirmishMap.GlobeSide(96), 4, SkirmishMapType.Plains, globe: true, biome: MapBiome.Desert);
        Assert.True(Shares(globe).GetValueOrDefault(MapClimate.Snow) > 0);
    }
}
