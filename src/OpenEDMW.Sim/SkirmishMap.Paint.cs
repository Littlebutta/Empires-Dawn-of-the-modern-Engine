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

    /// <summary>Snow-covered land: white ground, firs with snow on their needles and bare broadleaf trees.</summary>
    Snow = 4,
}

/// <summary>The land a skirmish lobby asks for (looks only: the shape of the land, the starts and the objects stay the same).</summary>
public enum MapBiome : byte
{
    /// <summary>The seed chooses, as before: mostly green, about three in ten desert and one in five winter.</summary>
    Random = 0,

    /// <summary>Green land with drier and lusher parts.</summary>
    Temperate = 1,

    /// <summary>Snow everywhere, with earth and grass showing through it here and there.</summary>
    Snow = 2,

    /// <summary>Sand with palms and cacti.</summary>
    Desert = 3,

    /// <summary>Every climate on one map: snow on one side, green land in the middle and desert on the far side.</summary>
    Mixed = 4,

    /// <summary>Dry golden grassland and sandy soil with acacias and junipers.</summary>
    Savanna = 5,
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
    // Open ground for each climate, from the original's terrain painting tables (Common Terrain
    // Painting.rmv), and the small patches laid over it: (ground, noise spacing, threshold of 1023).
    private static readonly MapGround[] GrassBases = { MapGround.GrassBase2, MapGround.GrassBase, MapGround.GrassBase, MapGround.GrassDying };
    private static readonly MapGround[] ColdBases = { MapGround.GrassDying, MapGround.GrassBase2, MapGround.GrassDying };
    private static readonly MapGround[] DryBases = { MapGround.GrassDying, MapGround.GrassBase2, MapGround.GrassDying };
    private static readonly MapGround[] DesertBases = { MapGround.SandRipple, MapGround.SandBase, MapGround.SandCracked };

    private static readonly (MapGround Ground, int Spacing, int Above)[] GrassAccents =
    {
        (MapGround.GrassFlowers, 5, 800), (MapGround.GrassTall, 6, 790), (MapGround.GrassFern, 5, 830), (MapGround.GrassPatch, 4, 850),
        (MapGround.GrassRocks, 6, 860), (MapGround.GrassBush, 4, 880), (MapGround.GrassLogs, 4, 900), (MapGround.GrassDirt, 5, 900),
    };

    private static readonly (MapGround Ground, int Spacing, int Above)[] ColdAccents =
    {
        (MapGround.GrassRocks, 6, 800), (MapGround.GrassDirt, 5, 850), (MapGround.GrassPatch, 4, 850), (MapGround.GrassLogs, 4, 890),
        (MapGround.GrassTall, 6, 860),
    };

    private static readonly (MapGround Ground, int Spacing, int Above)[] DryAccents =
    {
        (MapGround.GrassTall, 6, 800), (MapGround.GrassPatch, 4, 850), (MapGround.GrassDirt, 6, 870), (MapGround.GrassRocks, 6, 890),
    };

    private static readonly (MapGround Ground, int Spacing, int Above)[] DesertAccents =
    {
        (MapGround.SandDust, 7, 820), (MapGround.SandRocky, 6, 850), (MapGround.SandCactus, 4, 870), (MapGround.SandCactusBalls, 4, 880),
        (MapGround.SandCactusClumps, 4, 885), (MapGround.SandTallGrass, 5, 880), (MapGround.SandWildFlowers, 5, 900), (MapGround.SandBones, 4, 930),
    };

    private byte[] _ground = Array.Empty<byte>();
    private byte[] _climate = Array.Empty<byte>();
    private readonly List<MapDecor> _decor = new();

    /// <summary>True when the map as a whole is a desert map (the original rolls one in three or so).</summary>
    public bool IsDesertMap { get; private set; }

    /// <summary>True when the map as a whole is a winter map: snow everywhere, with a little frozen grass showing through.</summary>
    public bool IsWinterMap { get; private set; }

    /// <summary>True when the map runs from snow on one side to desert on the other.</summary>
    public bool IsMixedMap { get; private set; }

    /// <summary>True when the map as a whole is dry grassland.</summary>
    public bool IsSavannaMap { get; private set; }

    /// <summary>The land the lobby asked for (looks only); a globe keeps its own cold poles and hot middle.</summary>
    public MapBiome Biome { get; init; }

    /// <summary>The share of ordinary maps, in percent, that are winter maps (the same roll picks desert maps from its low end).</summary>
    private const int WinterMapPercent = 20;

    /// <summary>Below this temperature the land lies under snow (on winter maps and round a globe's poles).</summary>
    private const int SnowLine = 150;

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
        MapBiome biome = Wraps ? MapBiome.Random : Biome;
        if (biome == MapBiome.Random)
        {
            IsDesertMap = !Wraps && (roll < 30 || Type == SkirmishMapType.CaspianSea && roll < 70);
            IsWinterMap = !Wraps && !IsDesertMap && roll >= 100 - WinterMapPercent;
        }
        else
        {
            IsDesertMap = biome == MapBiome.Desert;
            IsWinterMap = biome == MapBiome.Snow;
            IsMixedMap = biome == MapBiome.Mixed;
            IsSavannaMap = biome == MapBiome.Savanna;
        }

        int baseTemperature = IsDesertMap ? 960 : IsWinterMap ? 40 : IsSavannaMap ? 715 : 450;
        // A mixed map grows warmer from one side to the other; the seed picks the cold side.
        int coldSide = temperatureSeed & 3;
        _ground = new byte[PointsPerSide * PointsPerSide];
        _climate = new byte[PointsPerSide * PointsPerSide];
        int points = PointsPerSide * PointsPerSide;
        var temperatures = new int[points];
        var moistures = new int[points];
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                int c = WrapPoint(column);
                int r = WrapPoint(row);
                // Climate borders wander: the field is warped and rough at several sizes, and a
                // light grain on top frays the border a little.
                int temperature;
                if (Wraps)
                {
                    // A globe has a cold band along its north and south join and a hot band round
                    // its middle, with temperate land between where the players start.
                    int warp = (Fractal(temperatureSeed + 7, c, r, 32) - 512) * Tiles / 1100;
                    temperature = (Apart(WrapPoint(r + warp), 0) * 2048 / Tiles) + ((Fractal(temperatureSeed, c, r, 30) - 512) * 3 / 4);
                }
                else if (IsMixedMap)
                {
                    // Snow along the cold side, green land across the middle, desert along the far
                    // side; the bands wander as a globe's do, so the borders are not straight lines.
                    int warp = (Fractal(temperatureSeed + 7, c, r, 32) - 512) * Tiles / 1400;
                    int across = coldSide switch
                    {
                        0 => r,
                        1 => Tiles - r,
                        2 => c,
                        _ => Tiles - c,
                    };
                    across = Math.Clamp(across + warp, 0, Tiles);
                    temperature = -60 + (across * 1120 / Math.Max(1, Tiles)) + ((Fractal(temperatureSeed, c, r, 30) - 512) / 3);
                }
                else
                {
                    // A normal map keeps one climate: green land with drier and lusher parts, or a desert.
                    // Sand turning up in odd places away from the coast looked wrong, so a green map
                    // never gets hot enough for sand (Devin: "little desert pockets").
                    temperature = baseTemperature + ((Fractal(temperatureSeed, c, r, 40) - 512) * 2 / 5);
                    if (IsWinterMap)
                    {
                        // Snow lies over all of a winter map (Devin: no green or frozen-grass patches);
                        // the ground's own kinds still show as earth and grass through it.
                        temperature = Math.Min(temperature, SnowLine - 40);
                    }
                }

                temperature += (Noise(temperatureSeed + 13, c, r, 3) - 512) / 12;
                if (IsSavannaMap)
                {
                    // Dry grass all over: never green enough for broadleaf woods, never bare sand.
                    temperature = Math.Clamp(temperature, SavannaCoolest, SavannaHottest);
                }
                else if (!Wraps && !IsDesertMap && !IsWinterMap && !IsMixedMap)
                {
                    temperature = Math.Min(temperature, GreenMapHottest);
                }

                int index = (row * PointsPerSide) + column;
                temperatures[index] = temperature;
                moistures[index] = Fractal(moistureSeed, c, r, 26) + ((Noise(moistureSeed + 13, c, r, 3) - 512) / 12);
                _climate[index] = (byte)ClimateOf(temperature, moistures[index]);
            }
        }

        SmoothClimate();
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                int c = WrapPoint(column);
                int r = WrapPoint(row);
                int index = (row * PointsPerSide) + column;
                var climate = (MapClimate)_climate[index];
                int temperature = temperatures[index];
                int moisture = moistures[index];
                // Near a border the ground is in between: faded grass, or sand with grass in it.
                // A point the smoothing moved into another climate takes that climate's middle ground.
                MapGround? fringe = ClimateOf(temperature, moisture) != climate ? null : climate switch
                {
                    MapClimate.Snow => null,
                    MapClimate.Cold => temperature > 180 ? MapGround.GrassDying : null,
                    MapClimate.Temperate => temperature < 320 || temperature > 570 ? MapGround.GrassDying : null,
                    MapClimate.Dry => temperature < 710 ? MapGround.GrassDying
                        : temperature > 720 && moisture < 680 ? MapGround.SandGrassy : null,
                    _ => temperature < 860 || moisture > 530 ? MapGround.SandGrassy : null,
                };
                _ground[index] = (byte)PaintPoint(column, row, c, r, climate, fringe, paintSeed, detailSeed, seaSeed);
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
                    if (GetHeight(px, py) < BeachTop || _cliff[index])
                    {
                        continue;
                    }

                    bool desert = (MapClimate)_climate[index] == MapClimate.Desert;
                    MapGround ground = floor == MapGround.Undergrowth
                        ? (desert ? MapGround.SandGrassy : MapGround.Undergrowth)
                        : desert ? MapGround.SandCracked : floor;
                    _ground[index] = (byte)ground;
                }
            }
        }

        SealPaint();
        Dress(random);
    }

    /// <summary>Height of the drawn water surface (the client's water line, 0.15 tiles under sea level).</summary>
    private const int WaterSurface = -(HeightScale * 15 / 100);

    /// <summary>Up to this height the shore is bare wet sand.</summary>
    private const int WetSandTop = 90;

    /// <summary>Up to this height the shore is beach (sand, or grassy sand away from dry climates).</summary>
    private const int BeachTop = 220;

    private MapGround PaintPoint(int column, int row, int c, int r, MapClimate climate, MapGround? fringe, int paintSeed, int detailSeed, int seaSeed)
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
            return climate is MapClimate.Cold or MapClimate.Snow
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

        if (height < WaterSurface)
        {
            return MapGround.Shallows;
        }

        bool shore = height < BeachTop && NearWater(column, row);
        if (height < WetSandTop && shore)
        {
            // The strip the water laps: sand in every climate, so no sea-bed texture shows on dry land.
            return MapGround.SandWet;
        }

        if (shore)
        {
            return dry ? MapGround.SandWet : Noise(detailSeed, c, r, 7) > 512 ? MapGround.GrassBeach2 : MapGround.GrassBeach;
        }

        if (DistanceToStart(column, row) <= StartFlatRadius + 1)
        {
            return climate == MapClimate.Desert ? MapGround.SandBase : Noise(detailSeed, c, r, 5) > 560 ? MapGround.GrassBase2 : MapGround.GrassBase;
        }

        if (height > 1500 && DistanceToStart(column, row) > StartClearRadius)
        {
            // Mountains are earth and rock (a start levelled high up keeps its own ground), never sand, whatever the climate below.
            return climate is MapClimate.Desert or MapClimate.Dry || Noise(detailSeed + 29, c, r, 5) > 560
                ? MapGround.GrassDirt
                : height > 2200 ? MapGround.GrassRocks : MapGround.GrassDying;
        }

        // Small patches first (flowers, ferns, rocks, cacti), each from a noise field of its own,
        // so they come as blobs. Ground picked from bands of one field made thin winding
        // ribbons that read as roads.
        (MapGround Ground, int Spacing, int Above)[] accents = climate switch
        {
            MapClimate.Desert => DesertAccents,
            MapClimate.Dry => DryAccents,
            MapClimate.Cold or MapClimate.Snow => ColdAccents,
            _ => GrassAccents,
        };
        for (int i = 0; i < accents.Length; i++)
        {
            if (Noise(paintSeed + ((i + 1) * 977), c, r, accents[i].Spacing) > accents[i].Above)
            {
                return accents[i].Ground;
            }
        }

        if (fringe is MapGround between)
        {
            return between;
        }

        // The open ground: two or three broad kinds in large soft areas.
        MapGround[] bases = climate switch
        {
            MapClimate.Desert => DesertBases,
            MapClimate.Dry => DryBases,
            MapClimate.Cold or MapClimate.Snow => ColdBases,
            _ => GrassBases,
        };
        int value = Fractal(paintSeed, c, r, 14);
        return bases[Math.Clamp((value - 256) * bases.Length / 512, 0, bases.Length - 1)];
    }

    /// <summary>True when there is water within a few tiles: only there is low ground a beach (a dip inland stays grass).</summary>
    private bool NearWater(int column, int row)
    {
        for (int reach = 1; reach <= 5; reach += 2)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = Wraps ? WrapPoint(column + (dx * reach)) : column + (dx * reach);
                    int y = Wraps ? WrapPoint(row + (dy * reach)) : row + (dy * reach);
                    if (x >= 0 && y >= 0 && x < PointsPerSide && y < PointsPerSide && GetHeight(x, y) < WaterSurface)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>The hottest a green (not desert) map gets: dry grass, never sand.</summary>
    private const int GreenMapHottest = 700;

    /// <summary>The coolest a savanna map gets: still dry grass.</summary>
    private const int SavannaCoolest = 655;

    /// <summary>The hottest a savanna map gets: sandy grass, never desert.</summary>
    private const int SavannaHottest = 785;

    private MapClimate ClimateOf(int temperature, int moisture) =>
        temperature < SnowLine && (IsWinterMap || Wraps || IsMixedMap) ? MapClimate.Snow
        : temperature < 250 ? MapClimate.Cold
        : temperature > 790 && moisture < (IsDesertMap ? 820 : IsMixedMap ? 760 : 600) ? MapClimate.Desert
        : temperature > 640 ? MapClimate.Dry
        : MapClimate.Temperate;

    /// <summary>
    /// Blends the climates: each point takes the climate most of the points round it have, a few
    /// times over, so no lone pocket of one climate is left inside another and borders run smooth.
    /// </summary>
    private void SmoothClimate()
    {
        var next = new byte[_climate.Length];
        var counts = new int[8];
        for (int pass = 0; pass < 3; pass++)
        {
            for (int row = 0; row < PointsPerSide; row++)
            {
                for (int column = 0; column < PointsPerSide; column++)
                {
                    Array.Clear(counts);
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int x = Wraps ? WrapPoint(column + dx) : Math.Clamp(column + dx, 0, PointsPerSide - 1);
                            int y = Wraps ? WrapPoint(row + dy) : Math.Clamp(row + dy, 0, PointsPerSide - 1);
                            counts[_climate[(y * PointsPerSide) + x] & 7]++;
                        }
                    }

                    int index = (row * PointsPerSide) + column;
                    int best = _climate[index];
                    for (int kind = 0; kind < counts.Length; kind++)
                    {
                        if (counts[kind] > counts[best])
                        {
                            best = kind;
                        }
                    }

                    next[index] = (byte)best;
                }
            }

            Array.Copy(next, _climate, next.Length);
        }
    }

    /// <summary>Rougher noise: three sizes of <see cref="Noise"/> added, the largest strongest.</summary>
    private int Fractal(int seed, int x, int y, int spacing) =>
        ((Noise(seed, x, y, spacing) * 4) + (Noise(seed + 1, x, y, Math.Max(2, spacing / 2)) * 2) + Noise(seed + 2, x, y, Math.Max(2, spacing / 4))) / 7;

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
