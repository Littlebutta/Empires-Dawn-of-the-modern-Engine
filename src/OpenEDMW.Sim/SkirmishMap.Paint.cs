namespace OpenEDMW.Sim;

/// <summary>The broad climate at a place on a generated map; it picks the ground, the trees and the small details.</summary>
public enum MapClimate : byte
{
    /// <summary>Cold land: faded grass, bare earth, firs and spruces.</summary>
    Cold = 0,

    /// <summary>Green land with broadleaf woods, as on the original's grass maps.</summary>
    Temperate = 1,

    /// <summary>Dry grassland and sandy soil with acacias.</summary>
    Dry = 2,

    /// <summary>Desert, as on the original's desert maps, with palms.</summary>
    Desert = 3,
}

/// <summary>
/// The ground painted at a grid point. The names follow the game's own terrain types
/// (<c>db/dbterrain.dat</c>), which the original's random maps paint the same way
/// (<c>Common Terrain Painting.rmv</c>). Looks only: walking depends on height and cliffs.
/// </summary>
#pragma warning disable CS1591 // The members are named after the game's terrain types.
public enum MapGround : byte
{
    GrassBase, GrassBase2, GrassDying, GrassPatch, GrassFlowers, GrassTall, GrassFern, GrassRocks, GrassBush, GrassLogs,
    GrassDirt, GrassSand, Undergrowth, GrassBeach, GrassBeach2,
    SandBase, SandRipple, SandCracked, SandGravel, SandRocky, SandGrassy, SandBones, SandCactus, SandCactusBalls,
    SandCactusClumps, SandWildFlowers, SandTallGrass, SandDust, SandWet,
    Shallows, CoralTransition, BrainCoral, SeaFans, Seaweed, Kelp, DeepWater, Cliff,
}

#pragma warning restore CS1591

/// <summary>Small scenery the map is dressed with: flowers, rocks, bushes, cacti, kelp. Looks only, nothing blocks.</summary>
#pragma warning disable CS1591 // The members are named after the game's scenery objects.
public enum MapDecorKind : byte
{
    Flower, WildFlower, Fern, Bush, DryBush, Log, Stump, Rock, Granite, TallGrass, GreenGrass, DesertGrass,
    BeachGrass, Driftwood, Starfish, Cactus, CactusBall, CactusClump, SpikeBush, Bones, Tumbleweed,
    Kelp, Seaweed, BrainCoral, SeaFan, LilyPads,
}

#pragma warning restore CS1591

/// <summary>One small piece of scenery, at a position in 1/16 of a tile.</summary>
public readonly record struct MapDecor(MapDecorKind Kind, int X16, int Y16, int Variant);

/// <summary>Painting: climate, ground types and small scenery, so a map looks like a world rather than a board.</summary>
public sealed partial class SkirmishMap
{
    /// <summary>The original's grass table: value ranges (0 to 100) of a smooth noise and the ground each paints.</summary>
    private static readonly (int Upper, MapGround Ground)[] GrassTable =
    {
        (23, MapGround.GrassBase), (24, MapGround.GrassBush), (25, MapGround.GrassLogs), (32, MapGround.GrassBase2),
        (45, MapGround.GrassDying), (49, MapGround.GrassPatch), (52, MapGround.GrassFlowers), (55, MapGround.GrassBase),
        (60, MapGround.GrassTall), (64, MapGround.GrassDying), (68, MapGround.GrassFern), (77, MapGround.GrassBase),
        (80, MapGround.GrassRocks), (90, MapGround.GrassBase), (100, MapGround.GrassBase2),
    };

    /// <summary>The original's desert table.</summary>
    private static readonly (int Upper, MapGround Ground)[] DesertTable =
    {
        (12, MapGround.SandBase), (15, MapGround.SandCactusBalls), (20, MapGround.SandCracked), (22, MapGround.SandRipple),
        (25, MapGround.SandCactusClumps), (32, MapGround.SandCracked), (39, MapGround.SandRipple), (43, MapGround.SandCactus),
        (51, MapGround.SandCracked), (60, MapGround.SandBase), (62, MapGround.SandBones), (73, MapGround.SandRipple),
        (84, MapGround.SandBase), (88, MapGround.SandDust), (90, MapGround.SandWildFlowers), (95, MapGround.SandTallGrass),
        (100, MapGround.SandRipple),
    };

    /// <summary>Dry grassland between the green land and the desert.</summary>
    private static readonly (int Upper, MapGround Ground)[] DryTable =
    {
        (18, MapGround.GrassDying), (26, MapGround.SandGrassy), (34, MapGround.GrassSand), (40, MapGround.SandTallGrass),
        (52, MapGround.GrassDying), (58, MapGround.GrassDirt), (64, MapGround.SandGrassy), (70, MapGround.GrassTall),
        (78, MapGround.GrassDying), (84, MapGround.SandGravel), (90, MapGround.GrassPatch), (100, MapGround.SandGrassy),
    };

    /// <summary>Cold land.</summary>
    private static readonly (int Upper, MapGround Ground)[] ColdTable =
    {
        (20, MapGround.GrassDying), (30, MapGround.GrassBase2), (38, MapGround.GrassDirt), (46, MapGround.GrassDying),
        (52, MapGround.GrassRocks), (60, MapGround.GrassPatch), (70, MapGround.GrassDying), (76, MapGround.GrassLogs),
        (84, MapGround.GrassBase2), (90, MapGround.GrassRocks), (100, MapGround.GrassDirt),
    };

    private byte[] _ground = Array.Empty<byte>();
    private byte[] _climate = Array.Empty<byte>();
    private readonly List<MapDecor> _decor = new();

    /// <summary>True when the map as a whole is a desert map (the original rolls one in three or so).</summary>
    public bool IsDesertMap { get; private set; }

    /// <summary>The small scenery on the map, in a fixed order.</summary>
    public IReadOnlyList<MapDecor> Decor => _decor;

    /// <summary>The ground painted at a grid point.</summary>
    public MapGround GetGround(int column, int row) => _ground.Length == 0 ? MapGround.GrassBase : (MapGround)_ground[(row * PointsPerSide) + column];

    /// <summary>The climate at a grid point.</summary>
    public MapClimate GetClimate(int column, int row) => _climate.Length == 0 ? MapClimate.Temperate : (MapClimate)_climate[(row * PointsPerSide) + column];

    /// <summary>
    /// Paints the ground and dresses the map. Only looks are chosen here, with a random number
    /// generator of its own, so the objects and the ground's shape stay as they were.
    /// </summary>
    private void Paint(SimRandom random)
    {
        int temperatureSeed = random.Next(1 << 20);
        int moistureSeed = random.Next(1 << 20);
        int paintSeed = random.Next(1 << 20);
        int detailSeed = random.Next(1 << 20);
        int seaSeed = random.Next(1 << 20);
        int roll = random.Next(100);
        IsDesertMap = !Wraps && (roll < 30 || Type == SkirmishMapType.CaspianSea && roll < 70);
        int baseTemperature = IsDesertMap ? 880 : 520;
        _ground = new byte[PointsPerSide * PointsPerSide];
        _climate = new byte[PointsPerSide * PointsPerSide];
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                int c = WrapPoint(column);
                int r = WrapPoint(row);
                int temperature;
                if (Wraps)
                {
                    // A globe has a cold band along its north and south join and a hot band round
                    // its middle, with temperate land between where the players start.
                    temperature = (Apart(r, 0) * 2048 / Tiles) + ((Noise(temperatureSeed, c, r, 30) - 512) / 3);
                }
                else
                {
                    temperature = baseTemperature + ((Noise(temperatureSeed, c, r, 40) - 512) * 7 / 10);
                }

                int moisture = Noise(moistureSeed, c, r, 26);
                MapClimate climate = temperature < 250 ? MapClimate.Cold
                    : temperature > 790 && moisture < 600 ? MapClimate.Desert
                    : temperature > 640 ? MapClimate.Dry
                    : MapClimate.Temperate;
                int index = (row * PointsPerSide) + column;
                _climate[index] = (byte)climate;
                _ground[index] = (byte)PaintPoint(column, row, c, r, climate, paintSeed, detailSeed, seaSeed);
            }
        }

        // Forest floors under the trees and worn ground round mines and bushes, as the original paints them.
        foreach (MapObject item in _objects)
        {
            int x = item.X.FloorToInt();
            int y = item.Y.FloorToInt();
            MapGround floor = item.Kind switch
            {
                MapObjectKind.Tree => MapGround.Undergrowth,
                MapObjectKind.GoldMine or MapObjectKind.StoneMine or MapObjectKind.ForageBush => MapGround.GrassPatch,
                _ => MapGround.GrassBase,
            };
            if (item.Kind is MapObjectKind.TownCenter or MapObjectKind.Citizen)
            {
                continue;
            }

            for (int dy = 0; dy <= 1; dy++)
            {
                for (int dx = 0; dx <= 1; dx++)
                {
                    int px = WrapPoint(x + dx);
                    int py = WrapPoint(y + dy);
                    if (px > Tiles || py > Tiles || px < 0 || py < 0)
                    {
                        continue;
                    }

                    int index = (py * PointsPerSide) + px;
                    if (GetHeight(px, py) < 110 || _cliff[index])
                    {
                        continue;
                    }

                    bool dry = (MapClimate)_climate[index] is MapClimate.Dry or MapClimate.Desert;
                    MapGround ground = floor == MapGround.Undergrowth
                        ? (dry ? MapGround.SandGrassy : MapGround.Undergrowth)
                        : dry ? MapGround.SandCracked : floor;
                    _ground[index] = (byte)ground;
                }
            }
        }

        SealPaint();
        Dress(random);
    }

    private MapGround PaintPoint(int column, int row, int c, int r, MapClimate climate, int paintSeed, int detailSeed, int seaSeed)
    {
        int height = GetHeight(column, row);
        bool dry = climate is MapClimate.Dry or MapClimate.Desert;
        if (_cliff[(row * PointsPerSide) + column])
        {
            return MapGround.Cliff;
        }

        if (height < -300)
        {
            // Under deep water: weed and coral on the slope, open water further out.
            if (height < -680)
            {
                return MapGround.DeepWater;
            }

            int pick = Noise(seaSeed, c, r, 5) * 5 / 1024;
            return climate == MapClimate.Cold
                ? (pick < 3 ? MapGround.Kelp : MapGround.Seaweed)
                : pick switch
                {
                    0 => MapGround.CoralTransition,
                    1 => MapGround.BrainCoral,
                    2 => MapGround.SeaFans,
                    3 => MapGround.Seaweed,
                    _ => MapGround.Kelp,
                };
        }

        if (height < 0)
        {
            return MapGround.Shallows;
        }

        if (height < 110)
        {
            return dry ? MapGround.SandWet : Noise(detailSeed, c, r, 7) > 512 ? MapGround.GrassBeach2 : MapGround.GrassBeach;
        }

        if (DistanceToStart(column, row) <= StartFlatRadius + 1)
        {
            return dry ? MapGround.SandBase : Noise(detailSeed, c, r, 5) > 560 ? MapGround.GrassBase2 : MapGround.GrassBase;
        }

        if (height > 2500)
        {
            return MapGround.SandGravel;
        }

        if (height > 1900)
        {
            return dry ? MapGround.SandRocky : MapGround.GrassRocks;
        }

        if (_sand[(row * PointsPerSide) + column] && climate == MapClimate.Temperate)
        {
            return MapGround.GrassSand;
        }

        // A broad field and a finer one together, like the original's terrain chaos.
        int value = ((Noise(paintSeed, c, r, 9) * 3) + Noise(paintSeed + 101, c, r, 4)) / 4;
        value = Math.Clamp((value - 192) * 101 / 640, 0, 100);
        (int Upper, MapGround Ground)[] table = climate switch
        {
            MapClimate.Desert => DesertTable,
            MapClimate.Dry => DryTable,
            MapClimate.Cold => ColdTable,
            _ => GrassTable,
        };
        foreach ((int upper, MapGround ground) in table)
        {
            if (value <= upper)
            {
                return ground;
            }
        }

        return table[^1].Ground;
    }

    /// <summary>On a globe the last row and column of paint are the first again.</summary>
    private void SealPaint()
    {
        if (!Wraps)
        {
            return;
        }

        for (int i = 0; i < PointsPerSide; i++)
        {
            int from = WrapPoint(i);
            _ground[(i * PointsPerSide) + Tiles] = _ground[from * PointsPerSide];
            _climate[(i * PointsPerSide) + Tiles] = _climate[from * PointsPerSide];
            _ground[(Tiles * PointsPerSide) + i] = _ground[from];
            _climate[(Tiles * PointsPerSide) + i] = _climate[from];
        }
    }

    /// <summary>Scatters small scenery to match the ground: flowers in the flower meadows, cacti in the desert, kelp in the shallows.</summary>
    private void Dress(SimRandom random)
    {
        for (int y = 0; y < Tiles; y++)
        {
            for (int x = 0; x < Tiles; x++)
            {
                if (_taken.Contains((x, y)) || DistanceToStart(x, y) <= StartClearRadius - 3)
                {
                    continue;
                }

                MapGround ground = GetGround(x, y);
                (MapDecorKind Kind, int Chance, int Variants)? pick = DecorFor(ground, random.Next(100));
                if (pick is not { } decor || random.Next(100) >= decor.Chance)
                {
                    continue;
                }

                int count = decor.Kind is MapDecorKind.Flower or MapDecorKind.WildFlower or MapDecorKind.TallGrass or MapDecorKind.GreenGrass ? 1 + random.Next(3) : 1;
                for (int i = 0; i < count; i++)
                {
                    _decor.Add(new MapDecor(decor.Kind, (x * 16) + 2 + random.Next(12), (y * 16) + 2 + random.Next(12), random.Next(Math.Max(1, decor.Variants))));
                }
            }
        }
    }

    /// <summary>What a tile of some ground may carry, how likely (in percent) and in how many looks.</summary>
    private static (MapDecorKind Kind, int Chance, int Variants)? DecorFor(MapGround ground, int roll) => ground switch
    {
        MapGround.GrassFlowers => (roll < 70 ? MapDecorKind.Flower : MapDecorKind.WildFlower, 70, 10),
        MapGround.GrassFern => (MapDecorKind.Fern, 55, 2),
        MapGround.GrassBush => (MapDecorKind.Bush, 55, 3),
        MapGround.GrassLogs => (roll < 60 ? MapDecorKind.Log : MapDecorKind.Stump, 40, 3),
        MapGround.GrassRocks => (roll < 70 ? MapDecorKind.Rock : MapDecorKind.Granite, 35, 9),
        MapGround.GrassTall => (MapDecorKind.TallGrass, 60, 3),
        MapGround.GrassDying => (roll < 50 ? MapDecorKind.DryBush : MapDecorKind.TallGrass, 6, 2),
        MapGround.GrassBase or MapGround.GrassBase2 => (roll < 60 ? MapDecorKind.GreenGrass : roll < 85 ? MapDecorKind.Flower : MapDecorKind.Rock, 4, 9),
        MapGround.GrassPatch or MapGround.GrassDirt => (MapDecorKind.Rock, 6, 9),
        MapGround.Undergrowth => (roll < 50 ? MapDecorKind.Fern : roll < 80 ? MapDecorKind.Bush : MapDecorKind.Stump, 14, 3),
        MapGround.GrassBeach or MapGround.GrassBeach2 => (roll < 60 ? MapDecorKind.BeachGrass : MapDecorKind.Driftwood, 12, 3),
        MapGround.SandWet => (roll < 50 ? MapDecorKind.Starfish : MapDecorKind.Driftwood, 8, 3),
        MapGround.SandCactus => (roll < 70 ? MapDecorKind.Cactus : MapDecorKind.SpikeBush, 45, 3),
        MapGround.SandCactusBalls => (MapDecorKind.CactusBall, 45, 2),
        MapGround.SandCactusClumps => (MapDecorKind.CactusClump, 45, 2),
        MapGround.SandBones => (MapDecorKind.Bones, 30, 1),
        MapGround.SandWildFlowers => (MapDecorKind.WildFlower, 55, 6),
        MapGround.SandTallGrass => (MapDecorKind.DesertGrass, 50, 1),
        MapGround.SandDust => (MapDecorKind.Tumbleweed, 20, 1),
        MapGround.SandRocky or MapGround.SandGravel => (MapDecorKind.Rock, 20, 9),
        MapGround.SandGrassy => (roll < 60 ? MapDecorKind.DesertGrass : MapDecorKind.DryBush, 10, 2),
        MapGround.SandBase or MapGround.SandRipple or MapGround.SandCracked => (roll < 50 ? MapDecorKind.DesertGrass : roll < 80 ? MapDecorKind.DryBush : MapDecorKind.Rock, 3, 2),
        MapGround.Kelp => (MapDecorKind.Kelp, 25, 3),
        MapGround.Seaweed => (MapDecorKind.Seaweed, 25, 3),
        MapGround.BrainCoral => (MapDecorKind.BrainCoral, 25, 3),
        MapGround.SeaFans => (MapDecorKind.SeaFan, 25, 1),
        MapGround.Shallows => (MapDecorKind.LilyPads, 2, 1),
        _ => null,
    };
}
