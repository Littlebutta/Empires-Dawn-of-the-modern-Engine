namespace OpenEDMW.Sim;

/// <summary>The kinds of things a generated skirmish map places.</summary>
public enum MapObjectKind
{
    /// <summary>A tree (wood).</summary>
    Tree = 0,

    /// <summary>A gold mine.</summary>
    GoldMine = 1,

    /// <summary>A stone mine.</summary>
    StoneMine = 2,

    /// <summary>A forage bush (food).</summary>
    ForageBush = 3,

    /// <summary>A player's first town centre.</summary>
    TownCenter = 4,

    /// <summary>One of a player's first citizens.</summary>
    Citizen = 5,
}

/// <summary>One thing placed on a generated map.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Player">Owning player, counted from 1; 0 for trees and other things nobody owns.</param>
/// <param name="X">Position along the columns, in tiles.</param>
/// <param name="Y">Position along the rows, in tiles.</param>
/// <param name="Variant">A small random number the client may use to vary looks, for example the tree model.</param>
public readonly record struct MapObject(MapObjectKind Kind, int Player, Fix64 X, Fix64 Y, int Variant);

/// <summary>
/// A generated skirmish map: rolling ground, a start for every player with a town centre,
/// citizens and resources close by, and forests and mines in between. The same seed, size and
/// player count always give exactly the same map on every computer, because only whole numbers
/// are used.
/// </summary>
public sealed class SkirmishMap
{
    /// <summary>Fewest players a map can be made for.</summary>
    public const int MinPlayers = 2;

    /// <summary>Most players a map can be made for.</summary>
    public const int MaxPlayers = 4;

    /// <summary>Smallest map side in tiles.</summary>
    public const int MinTiles = 48;

    /// <summary>Largest map side in tiles.</summary>
    public const int MaxTiles = 240;

    /// <summary>Heights are stored in 1/1024 of a tile.</summary>
    public const int HeightScale = 1024;

    private const int StartClearRadius = 13;
    private const int StartFlatRadius = 7;
    private const int CitizensPerPlayer = 5;

    // Start corners as thousandths of the map side, in player order.
    private static readonly (int X, int Y)[] StartSpots = { (220, 220), (780, 780), (780, 220), (220, 780) };

    private readonly int[] _heights;
    private readonly bool[] _sand;
    private readonly List<MapObject> _objects = new();
    private readonly List<(int X, int Y)> _starts = new();
    private readonly HashSet<(int, int)> _taken = new();

    private SkirmishMap(int tiles)
    {
        Tiles = tiles;
        PointsPerSide = tiles + 1;
        _heights = new int[PointsPerSide * PointsPerSide];
        _sand = new bool[PointsPerSide * PointsPerSide];
    }

    /// <summary>Map side in tiles.</summary>
    public int Tiles { get; }

    /// <summary>Grid points along each side: one more than <see cref="Tiles"/>.</summary>
    public int PointsPerSide { get; }

    /// <summary>Everything placed on the map, in a fixed order.</summary>
    public IReadOnlyList<MapObject> Objects => _objects;

    /// <summary>The start tile of each player; entry 0 is player 1.</summary>
    public IReadOnlyList<(int X, int Y)> Starts => _starts;

    /// <summary>Ground height at a grid point in 1/<see cref="HeightScale"/> of a tile; always above water.</summary>
    public int GetHeight(int column, int row) => _heights[(row * PointsPerSide) + column];

    /// <summary>True where the ground is sand instead of grass. Looks only; it does not change movement.</summary>
    public bool IsSand(int column, int row) => _sand[(row * PointsPerSide) + column];

    /// <summary>Makes a map.</summary>
    /// <param name="seed">Any number; the same seed gives the same map.</param>
    /// <param name="tiles">Map side in tiles; clamped to <see cref="MinTiles"/>..<see cref="MaxTiles"/>.</param>
    /// <param name="players">Number of players; clamped to <see cref="MinPlayers"/>..<see cref="MaxPlayers"/>.</param>
    public static SkirmishMap Generate(int seed, int tiles, int players)
    {
        tiles = Math.Clamp(tiles, MinTiles, MaxTiles);
        players = Math.Clamp(players, MinPlayers, MaxPlayers);
        var map = new SkirmishMap(tiles);
        var random = new SimRandom(seed);
        int hillSeed = random.Next(1 << 20);
        int sandSeed = random.Next(1 << 20);

        for (int player = 0; player < players; player++)
        {
            (int x, int y) = StartSpots[player];
            map._starts.Add((tiles * x / 1000, tiles * y / 1000));
        }

        map.ShapeGround(hillSeed, sandSeed);
        for (int player = 0; player < players; player++)
        {
            map.PlaceStart(player + 1, map._starts[player], random);
        }

        map.ScatterResources(random);
        return map;
    }

    private void ShapeGround(int hillSeed, int sandSeed)
    {
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                // Two layers of smooth noise: broad hills and smaller bumps, lifted clear of the water.
                int height = 300
                    + (Noise(hillSeed, column, row, 24) * 1500 / 1024)
                    + (Noise(hillSeed + 7919, column, row, 9) * 420 / 1024);
                _heights[(row * PointsPerSide) + column] = height;
                _sand[(row * PointsPerSide) + column] = Noise(sandSeed, column, row, 14) > 760;
            }
        }

        // Level the ground around every start so the first buildings stand on flat land.
        foreach ((int startX, int startY) in _starts)
        {
            int level = GetHeight(startX, startY);
            for (int row = Math.Max(0, startY - StartClearRadius); row <= Math.Min(Tiles, startY + StartClearRadius); row++)
            {
                for (int column = Math.Max(0, startX - StartClearRadius); column <= Math.Min(Tiles, startX + StartClearRadius); column++)
                {
                    int distance = Math.Max(Math.Abs(column - startX), Math.Abs(row - startY));
                    int index = (row * PointsPerSide) + column;
                    if (distance <= StartFlatRadius)
                    {
                        _heights[index] = level;
                    }
                    else
                    {
                        int blend = distance - StartFlatRadius;
                        int span = StartClearRadius - StartFlatRadius + 1;
                        _heights[index] = ((level * (span - blend)) + (_heights[index] * blend)) / span;
                    }

                    _sand[index] = false;
                }
            }
        }
    }

    private void PlaceStart(int player, (int X, int Y) start, SimRandom random)
    {
        Add(MapObjectKind.TownCenter, player, start.X, start.Y, 0, half: false);

        // Keep the town centre's surroundings free of trees.
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                _taken.Add((start.X + dx, start.Y + dy));
            }
        }

        // Everything else sits on the side that faces the middle of the map.
        int towardX = start.X < Tiles / 2 ? 1 : -1;
        int towardY = start.Y < Tiles / 2 ? 1 : -1;
        for (int i = 0; i < CitizensPerPlayer; i++)
        {
            Add(MapObjectKind.Citizen, player, start.X + (towardX * (i - 2)), start.Y + (towardY * 5), i, half: true, force: true);
        }

        Add(MapObjectKind.GoldMine, 0, start.X + (towardX * 8), start.Y - (towardY * 2), 0, half: true, force: true);
        Add(MapObjectKind.StoneMine, 0, start.X - (towardX * 2), start.Y + (towardY * 9), 0, half: true, force: true);
        for (int i = 0; i < 6; i++)
        {
            Add(MapObjectKind.ForageBush, 0, start.X - (towardX * 6) + (i % 3), start.Y + (towardY * 3) + (i / 3), random.Next(4), half: true, force: true);
        }

        PlaceForest(start.X + (towardX * 9), start.Y + (towardY * 9), 30, 4, random);
        PlaceForest(start.X - (towardX * 9), start.Y - (towardY * 5), 18, 3, random);
    }

    private void ScatterResources(SimRandom random)
    {
        int forests = Tiles * Tiles / 260;
        for (int i = 0; i < forests; i++)
        {
            int x = random.Next(Tiles);
            int y = random.Next(Tiles);
            if (IsClearOfStarts(x, y))
            {
                PlaceForest(x, y, 14 + random.Next(26), 3 + random.Next(3), random);
            }
        }

        int mines = Math.Max(2, Tiles / 30);
        for (int i = 0; i < mines * 2; i++)
        {
            int x = 4 + random.Next(Tiles - 8);
            int y = 4 + random.Next(Tiles - 8);
            if (IsClearOfStarts(x, y))
            {
                Add(i % 2 == 0 ? MapObjectKind.GoldMine : MapObjectKind.StoneMine, 0, x, y, 0, half: true);
            }
        }
    }

    private void PlaceForest(int centerX, int centerY, int trees, int spread, SimRandom random)
    {
        for (int i = 0; i < trees; i++)
        {
            // Two rolls added together bunch the trees toward the middle of the clump.
            int x = centerX + random.Next(spread + 1) + random.Next(spread + 1) - spread;
            int y = centerY + random.Next(spread + 1) + random.Next(spread + 1) - spread;
            Add(MapObjectKind.Tree, 0, x, y, random.Next(1024), half: true);
        }
    }

    private bool IsClearOfStarts(int x, int y)
    {
        foreach ((int startX, int startY) in _starts)
        {
            if (Math.Max(Math.Abs(x - startX), Math.Abs(y - startY)) <= StartClearRadius + 4)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Places one object on a tile unless the tile is off the map or (without <paramref name="force"/>)
    /// already used. <paramref name="half"/> puts it in the middle of the tile instead of on its corner.
    /// </summary>
    private void Add(MapObjectKind kind, int player, int x, int y, int variant, bool half, bool force = false)
    {
        if (x < 2 || y < 2 || x > Tiles - 3 || y > Tiles - 3)
        {
            return;
        }

        if (!_taken.Add((x, y)) && !force)
        {
            return;
        }

        Fix64 offset = half ? Fix64.Half : Fix64.Zero;
        _objects.Add(new MapObject(kind, player, Fix64.FromInt(x) + offset, Fix64.FromInt(y) + offset, variant));
    }

    /// <summary>Smooth noise from 0 to 1023: random values on a coarse lattice, blended in between.</summary>
    private static int Noise(int seed, int x, int y, int spacing)
    {
        int cellX = x / spacing;
        int cellY = y / spacing;
        int fx = (x % spacing) * 1024 / spacing;
        int fy = (y % spacing) * 1024 / spacing;

        // Ease the blend so the lattice does not show as creases.
        fx = fx * fx / 1024 * (3072 - (2 * fx)) / 1024;
        fy = fy * fy / 1024 * (3072 - (2 * fy)) / 1024;
        int top = (Lattice(seed, cellX, cellY) * (1024 - fx)) + (Lattice(seed, cellX + 1, cellY) * fx);
        int bottom = (Lattice(seed, cellX, cellY + 1) * (1024 - fx)) + (Lattice(seed, cellX + 1, cellY + 1) * fx);
        return (int)((((long)top * (1024 - fy)) + ((long)bottom * fy)) >> 20);
    }

    private static int Lattice(int seed, int x, int y)
    {
        unchecked
        {
            uint hash = (uint)seed;
            hash = (hash ^ (uint)x) * 0x9E3779B1u;
            hash = (hash ^ (uint)y) * 0x85EBCA77u;
            hash ^= hash >> 15;
            hash *= 0xC2B2AE3Du;
            hash ^= hash >> 13;
            return (int)(hash & 1023);
        }
    }
}

/// <summary>
/// A small random number generator that gives the same numbers on every computer. Everything
/// random in the simulation must come from one of these.
/// </summary>
public sealed class SimRandom
{
    private uint _state;

    /// <summary>Starts a sequence; the same seed gives the same numbers.</summary>
    public SimRandom(int seed)
    {
        _state = unchecked((uint)seed) ^ 0x6C8E9CF5u;
        if (_state == 0)
        {
            _state = 0x1234567u;
        }
    }

    /// <summary>The next number from 0 to <paramref name="bound"/> minus 1; 0 when the bound is below 1.</summary>
    public int Next(int bound)
    {
        unchecked
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
        }

        return bound < 1 ? 0 : (int)(_state % (uint)bound);
    }
}
