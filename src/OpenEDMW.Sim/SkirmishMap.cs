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

    /// <summary>A player's scout: the domestic wolf every player starts with in the game's map scripts.</summary>
    Scout = 6,

    /// <summary>A school of fish (food for fishing boats), out on the water.</summary>
    Fish = 7,
}

/// <summary>The lay of the land a generated map has.</summary>
public enum SkirmishMapType
{
    /// <summary>Rolling grassland, all of it walkable.</summary>
    Plains = 0,

    /// <summary>Grassland cut by mountain ridges that cannot be crossed.</summary>
    Highlands = 1,

    /// <summary>One landmass with mountains, surrounded by sea.</summary>
    Continental = 2,

    /// <summary>An island for every player and smaller ones between them.</summary>
    Islands = 3,

    /// <summary>
    /// Anything goes: each map rolls its own mix of the other types' features (mountain ranges,
    /// a coast, lakes and inland seas, winding rivers with fords, islands), and how much sand and
    /// forest it has.
    /// </summary>
    TrueRandom = 4,

    /// <summary>Few big islands, each shared by two neighbours, and one in the middle for nobody.</summary>
    LargeIslands = 5,

    /// <summary>One island for each team, its players side by side.</summary>
    TeamIslands = 6,

    /// <summary>Land all round an inland sea in the middle, with a few islands in it.</summary>
    Mediterranean = 7,

    /// <summary>Land with the open sea along one side and a few islands off the coast.</summary>
    Coastal = 8,

    /// <summary>Land cut by winding rivers that can be waded at fords.</summary>
    Rivers = 9,

    /// <summary>Dry, hilly land round a great lake in the middle.</summary>
    CaspianSea = 10,

    /// <summary>Each player's land is cut off from the next by a channel, with a few fords and an island where they meet.</summary>
    Channels = 11,

    /// <summary>Small islands scattered over a wide ocean.</summary>
    Oceania = 12,

    /// <summary>Land round a ring-shaped gulf, with a peninsula in the middle joined to it by a narrow neck.</summary>
    Peloponnese = 13,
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
public sealed partial class SkirmishMap
{
    /// <summary>Fewest players a map can be made for.</summary>
    public const int MinPlayers = 2;

    /// <summary>Most players a map can be made for.</summary>
    public const int MaxPlayers = 20;

    /// <summary>Smallest map side in tiles.</summary>
    public const int MinTiles = 48;

    /// <summary>Largest map side in tiles: three times the original's Huge (240).</summary>
    public const int MaxTiles = 720;

    /// <summary>Largest side of a globe map in tiles: globes are half as wide again as the size picked.</summary>
    public const int MaxGlobeTiles = 720;

    /// <summary>
    /// The side of a globe map made from a normal map side: half as big again, rounded up to a
    /// multiple of 8 so the ground texture and the noise repeat exactly where the edges join.
    /// </summary>
    public static int GlobeSide(int tiles) => Math.Min(MaxGlobeTiles, (((tiles * 3 / 2) + 7) / 8) * 8);

    /// <summary>Heights are stored in 1/1024 of a tile.</summary>
    public const int HeightScale = 1024;

    private const int StartClearRadius = 13;

    // Schools of fish off each start, and how far under the waterline their water must lie.
    private const int FishPerStart = 4;
    private const int FishDepth = HeightScale * 30 / 100;
    private const int StartFlatRadius = 7;
    /// <summary>Citizens each player starts with in an Empire Builder game, in a row beside the town centre.</summary>
    public const int CitizensPerPlayer = 5;

    /// <summary>
    /// Citizens each player starts with in an Action game: the game's map scripts ("Common
    /// Initial Units") place a town centre, 20 citizens in four rows of five and a domestic wolf
    /// scout for everyone.
    /// </summary>
    public const int ActionCitizensPerPlayer = 20;

    /// <summary>True when the map was made for an Action game: 20 citizens and a scout each.</summary>
    public bool ActionStart { get; private set; }

    // Start corners as thousandths of the map side, in player order.
    private static readonly (int X, int Y)[] StartSpots = { (220, 220), (780, 780), (780, 220), (220, 780) };

    /// <summary>
    /// Smallest map side, in tiles, on which this many players each get room for a town:
    /// with more than four players the starts stand on a ring, and neighbours need space.
    /// </summary>
    public static int SmallestSide(int players) => players <= StartSpots.Length ? MinTiles : Math.Min(MaxTiles, players * 12);

    /// <summary>
    /// Where a player starts when there are more than four: evenly spaced round a circle, in
    /// thousandths of the map side. Whole numbers only, so every machine gets the same map.
    /// </summary>
    private static (int X, int Y) RingSpot(int player, int players)
    {
        const int Radius = 380;
        int degrees = (360 * player / players) + 45;
        return (500 + (Radius * SineThousandths(degrees + 90) / 1000), 500 + (Radius * SineThousandths(degrees) / 1000));
    }

    /// <summary>Tries at each spacing before the spacing between starts is eased.</summary>
    private const int StartTries = 400;

    /// <summary>
    /// Puts the players' starts at random places, each at least a fair distance from every other
    /// (about as far apart as the map allows for that many players, eased a little at a time when
    /// no place is left) and, on a map with edges, kept off the edge.
    /// </summary>
    /// <param name="players">Number of players.</param>
    /// <param name="random">Where the places come from.</param>
    /// <param name="islands">
    /// True on island maps: starts may stand nearer the edge (the sea runs round their islands
    /// anyway) and are spread as far apart as they will go, so each island has sea round it.
    /// </param>
    private void ScatterStarts(int players, SimRandom random, bool islands)
    {
        int margin = Wraps ? 0 : islands ? IslandMargin(Tiles) : Math.Max(StartClearRadius + 4, Tiles * 12 / 100);
        int span = Math.Max(1, Tiles - (2 * margin));

        // Spacing for the players spread evenly: the side over the square root of the count, a bit
        // under (islands start at the full spacing and ease down only as far as they must).
        long area = (long)span * span;
        int spacing = IntegerRoot(area / Math.Max(1, players)) * (islands ? 5 : 4) / 5;
        while (true)
        {
            var placed = new List<(int X, int Y)>();
            for (int player = 0; player < players; player++)
            {
                bool found = false;
                for (int attempt = 0; attempt < StartTries && !found; attempt++)
                {
                    int x = margin + random.Next(span);
                    int y = margin + random.Next(span);
                    if (placed.TrueForAll(other => StartGapSquared(x, y, other.X, other.Y) >= (long)spacing * spacing))
                    {
                        placed.Add((x, y));
                        found = true;
                    }
                }

                if (!found)
                {
                    break;
                }
            }

            if (placed.Count == players || spacing <= 1)
            {
                while (placed.Count < players)
                {
                    placed.Add((margin + random.Next(span), margin + random.Next(span)));
                }

                _starts.AddRange(placed);
                return;
            }

            spacing = spacing * 9 / 10;
        }
    }

    /// <summary>The whole-number square root, rounded down (integers only, so every machine agrees).</summary>
    private static int IntegerRoot(long value)
    {
        long root = 0;
        while ((root + 1) * (root + 1) <= value)
        {
            root++;
        }

        return (int)root;
    }

    /// <summary>Squared distance between two starts, the short way round on a globe.</summary>
    private long StartGapSquared(int x1, int y1, int x2, int y2)
    {
        long dx = Math.Abs(x1 - x2);
        long dy = Math.Abs(y1 - y2);
        if (Wraps)
        {
            dx = Math.Min(dx, Tiles - dx);
            dy = Math.Min(dy, Tiles - dy);
        }

        return (dx * dx) + (dy * dy);
    }

    /// <summary>Sine of an angle in degrees, times 1000, by Bhaskara's whole-number formula (off by under 2 in 1000).</summary>
    private static int SineThousandths(int degrees)
    {
        degrees = ((degrees % 360) + 360) % 360;
        int sign = 1;
        if (degrees > 180)
        {
            degrees -= 180;
            sign = -1;
        }

        int product = degrees * (180 - degrees);
        return sign * 4000 * product / (40500 - product);
    }

    private readonly int[] _heights;
    private readonly bool[] _sand;
    private readonly bool[] _cliff;
    private readonly List<MapObject> _objects = new();
    private readonly List<(int X, int Y)> _starts = new();
    private readonly HashSet<(int, int)> _taken = new();

    private SkirmishMap(int tiles)
    {
        Tiles = tiles;
        PointsPerSide = tiles + 1;
        _heights = new int[PointsPerSide * PointsPerSide];
        _sand = new bool[PointsPerSide * PointsPerSide];
        _cliff = new bool[PointsPerSide * PointsPerSide];
    }

    /// <summary>The lay of the land.</summary>
    public SkirmishMapType Type { get; private set; }

    /// <summary>
    /// True for a globe map: the east edge joins the west and the north joins the south, and the
    /// ground runs on across the joins without a seam. Grid point <see cref="Tiles"/> along either
    /// side is the same point as 0.
    /// </summary>
    public bool Wraps { get; private set; }

    /// <summary>Map side in tiles.</summary>
    public int Tiles { get; }

    /// <summary>Grid points along each side: one more than <see cref="Tiles"/>.</summary>
    public int PointsPerSide { get; }

    /// <summary>Everything placed on the map, in a fixed order.</summary>
    public IReadOnlyList<MapObject> Objects => _objects;

    /// <summary>The start tile of each player; entry 0 is player 1.</summary>
    public IReadOnlyList<(int X, int Y)> Starts => _starts;

    /// <summary>Ground height at a grid point in 1/<see cref="HeightScale"/> of a tile; the sea is at 0 and the sea bed is below it.</summary>
    public int GetHeight(int column, int row) => _heights[(row * PointsPerSide) + column];

    /// <summary>True where the ground is sand instead of grass. Looks only; it does not change movement.</summary>
    public bool IsSand(int column, int row) => _sand[(row * PointsPerSide) + column];

    /// <summary>True where the ground is rock too steep to walk on.</summary>
    public bool IsCliff(int column, int row) => _cliff[(row * PointsPerSide) + column];

    /// <summary>True where the ground lies under the sea.</summary>
    public bool IsUnderWater(int column, int row) => GetHeight(column, row) < 0;

    /// <summary>Makes a map.</summary>
    /// <param name="seed">Any number; the same seed gives the same map.</param>
    /// <param name="tiles">Map side in tiles; clamped to <see cref="MinTiles"/>..<see cref="MaxTiles"/>.</param>
    /// <param name="players">Number of players; clamped to <see cref="MinPlayers"/>..<see cref="MaxPlayers"/>.</param>
    /// <param name="type">The lay of the land.</param>
    /// <param name="globe">
    /// True for a globe map that wraps round on both axes. <paramref name="tiles"/> is then used as
    /// given (see <see cref="GlobeSide"/>), rounded up to a multiple of 8.
    /// </param>
    /// <param name="teams">
    /// Team of each player, player 1 first (0 plays alone); Team Islands puts every team on one
    /// island. Other map types ignore it.
    /// </param>
    /// <param name="actionStart">True for an Action game: 20 citizens and a scout each instead of 5 citizens.</param>
    /// <param name="biome">The land the lobby asked for; Random lets the seed choose (looks only).</param>
    public static SkirmishMap Generate(int seed, int tiles, int players, SkirmishMapType type = SkirmishMapType.Plains, bool globe = false, IReadOnlyList<int>? teams = null, bool actionStart = false, MapBiome biome = MapBiome.Random)
    {
        players = Math.Clamp(players, MinPlayers, MaxPlayers);
        int smallest = SmallestSide(players, type, teams);
        tiles = globe
            ? Math.Clamp(((Math.Max(tiles, smallest) + 7) / 8) * 8, MinTiles, MaxGlobeTiles)
            : Math.Clamp(Math.Max(tiles, smallest), MinTiles, MaxTiles);
        var map = new SkirmishMap(tiles) { Type = type, Wraps = globe, ActionStart = actionStart, Biome = biome };
        var random = new SimRandom(seed);
        int hillSeed = random.Next(1 << 20);
        int sandSeed = random.Next(1 << 20);

        if (type == SkirmishMapType.TeamIslands)
        {
            // Team Islands has its own rule: the players stand round a ring, team mates together.
            map.SeatTeamIslands(players, teams);
        }
        else if (IsInlandSeaType(type))
        {
            // The players stand round the sea or gulf in the middle, not in it.
            for (int player = 0; player < players; player++)
            {
                (int x, int y) = RingSpot(player, players);
                map._starts.Add((tiles * x / 1000, tiles * y / 1000));
            }
        }
        else
        {
            map.ScatterStarts(players, new SimRandom(seed ^ 0x3C6EF372), IsIslandType(type));
        }

        map.ShapeGround(hillSeed, sandSeed);
        map.SealSeams();
        int forestShare = 100;
        if (type >= SkirmishMapType.LargeIslands)
        {
            forestShare = map.ShapeOriginalType(type, new SimRandom(seed ^ 0x1B873593), teams);
        }
        else if (type == SkirmishMapType.TrueRandom)
        {
            forestShare = map.ShapeTrueRandom(new SimRandom(seed ^ 0x2545F491));
        }
        else if (type != SkirmishMapType.Plains)
        {
            // Drawn after the plain ground so that plains maps stay exactly as they were.
            var shapeRandom = new SimRandom(seed ^ 0x5F3759DF);
            if (type != SkirmishMapType.Islands)
            {
                map.RaiseMountains(shapeRandom.Next(1 << 20), shapeRandom.Next(1 << 20));
            }

            if (type == SkirmishMapType.Continental)
            {
                map.SinkCoast(shapeRandom.Next(1 << 20));
            }
            else if (type == SkirmishMapType.Islands)
            {
                map.SinkBetweenIslands(shapeRandom);
            }

            map.MarkCliffs();
        }

        for (int player = 0; player < players; player++)
        {
            map.PlaceStart(player + 1, map._starts[player], random);
        }

        map.ScatterResources(random, forestShare);
        // After everything else, from its own numbers, so that the rest of each map is as it was.
        map.PlaceMineRings(new SimRandom(seed ^ 0x7A3C51E9));
        map.PlaceFish(new SimRandom(seed ^ 0x2F15A0C3));
        map.Paint(new SimRandom(seed ^ 0x68E31DA4));
        return map;
    }

    /// <summary>True for the map types with a sea or gulf in the middle that the players stand round.</summary>
    private static bool IsInlandSeaType(SkirmishMapType type) =>
        type is SkirmishMapType.Mediterranean or SkirmishMapType.CaspianSea or SkirmishMapType.Peloponnese;

    private void ShapeGround(int hillSeed, int sandSeed)
    {
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                // Layers of smooth noise: broad rises, hills, smaller bumps and a little roughness,
                // lifted clear of the water.
                int height = 300
                    + (Noise(hillSeed + 104729, column, row, 64) * 500 / 1024)
                    + (Noise(hillSeed, column, row, 24) * 1150 / 1024)
                    + (Noise(hillSeed + 7919, column, row, 9) * 380 / 1024)
                    + (Noise(hillSeed + 15485, column, row, 4) * 110 / 1024);
                _heights[(row * PointsPerSide) + column] = height;
                _sand[(row * PointsPerSide) + column] = Noise(sandSeed, column, row, 14) > 760;
            }
        }

        // Level the ground around every start so the first buildings stand on flat land.
        foreach ((int startX, int startY) in _starts)
        {
            int level = GetHeight(startX, startY);
            int firstRow = Wraps ? startY - StartClearRadius : Math.Max(0, startY - StartClearRadius);
            int lastRow = Wraps ? startY + StartClearRadius : Math.Min(Tiles, startY + StartClearRadius);
            int firstColumn = Wraps ? startX - StartClearRadius : Math.Max(0, startX - StartClearRadius);
            int lastColumn = Wraps ? startX + StartClearRadius : Math.Min(Tiles, startX + StartClearRadius);
            for (int rawRow = firstRow; rawRow <= lastRow; rawRow++)
            {
                for (int rawColumn = firstColumn; rawColumn <= lastColumn; rawColumn++)
                {
                    int row = WrapPoint(rawRow);
                    int column = WrapPoint(rawColumn);
                    int dx = rawColumn - startX;
                    int dy = rawRow - startY;
                    int distance = (int)IntegerSqrt((dx * dx) + (dy * dy));
                    if (distance > StartClearRadius)
                    {
                        continue;
                    }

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

    /// <summary>How far a point is from the nearest start, in tiles.</summary>
    private int DistanceToStart(int column, int row)
    {
        int nearest = int.MaxValue;
        foreach ((int startX, int startY) in _starts)
        {
            // Round, not square: a square fade left boxes of flat land in the hills.
            int dx = Apart(column, startX);
            int dy = Apart(row, startY);
            nearest = Math.Min(nearest, (dx * dx) + (dy * dy));
        }

        return nearest == int.MaxValue ? nearest : (int)IntegerSqrt(nearest);
    }

    /// <summary>Adds ridges of high, steep ground away from the starts.</summary>
    private void RaiseMountains(int ridgeSeed, int rangeSeed)
    {
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                // A ridge runs where the noise crosses its middle value; ranges exist only in some regions.
                int noise = Noise(ridgeSeed, column, row, 22);
                int ridge = 1023 - Math.Abs((2 * noise) - 1023);
                int range = Noise(rangeSeed, column, row, 40);
                int crest = Math.Max(0, ridge - 800) * Math.Clamp(range - 380, 0, 200) / 200;
                int fade = Math.Clamp(DistanceToStart(column, row) - StartClearRadius - 2, 0, 8);
                _heights[(row * PointsPerSide) + column] += crest * 34 * fade / 8;
            }
        }
    }

    /// <summary>Lowers the ground toward the sea bed where <paramref name="landness"/> (in 1/1024 tile inland) runs out.</summary>
    private void Sink(int column, int row, int landness)
    {
        const int Beach = 3 * 1024;
        const int ShoreHeight = 70;
        const int SeaBed = -900;
        int index = (row * PointsPerSide) + column;
        if (landness >= Beach || DistanceToStart(column, row) <= StartFlatRadius + 2)
        {
            return;
        }

        if (landness >= 0)
        {
            _heights[index] = ShoreHeight + (int)((long)(_heights[index] - ShoreHeight) * landness / Beach);
            _sand[index] = landness < Beach * 2 / 3;
        }
        else
        {
            int depth = Math.Min(-landness, Beach);
            _heights[index] = ShoreHeight + (int)((long)(SeaBed - ShoreHeight) * depth / Beach);
            _sand[index] = true;
        }
    }

    /// <summary>
    /// Puts the sea around the edge of the map, with an uneven coast: big bays bitten into the
    /// land, capes, and islands off the shore.
    /// </summary>
    private void SinkCoast(int coastSeed)
    {
        // As wide as on a Huge map at most; the shore is looked up through a bent copy of the map
        // and pushed in and out at every scale.
        var random = new SimRandom(coastSeed);
        int widest = Math.Max(3, Scale / 9);
        int bendSpacing = Math.Max(24, Scale / 3);
        var bays = new LandShapes(this);
        var isles = new LandShapes(this);
        int along = 6 * (Tiles / Scale);
        for (int i = 0; i < along; i++)
        {
            // A bay: a shaped piece of water reaching in from the coast, clear of every town.
            int radius = Scale * (8 + random.Next(12)) / 100;
            (int x, int y) = NearEdge(random, widest + random.Next(radius));
            if (DistanceToStart(WrapCoord(x), WrapCoord(y)) > radius + StartClearRadius + 6)
            {
                ShapeIslands(new List<Blob> { new(x, y, radius) }, 0, random, bays);
            }
        }

        var offshore = new List<Blob>();
        for (int i = 0; i < 2 * along; i++)
        {
            (int x, int y) = NearEdge(random, 2 + random.Next(widest));
            int radius = Math.Min(3 + random.Next(Math.Max(1, Scale / 26)), RoomForIsland(x, y, offshore) + IslandChannel - 3);
            if (radius >= 3 && DistanceToStart(x, y) > radius + StartClearRadius + 6)
            {
                offshore.Add(new Blob(x, y, radius));
            }
        }

        ShapeIslands(offshore, 0, random, isles);
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                (int x, int y) = Bent(coastSeed + 11, column, row, bendSpacing, BendFor(bendSpacing) * 3);
                int edge = EdgeDistance(x, y);
                int shore = 1024 + (WideDetail(coastSeed, column, row, Math.Max(18, Scale / 4)) * widest * 2);
                int landness = Math.Min((edge * 1024) - shore, -bays.Landness(x, y));
                landness = Math.Max(landness, isles.Landness(x, y) + ((Detail(coastSeed + 5, column, row, 12) - 512) * 3));
                // The shore swings out round a town near the water in a broad sweep, and a patch
                // round the town stays land whatever happens.
                int toStart = DistanceToStart(column, row);
                landness += Math.Max(0, StartClearRadius + 22 - toStart) * 768;
                Sink(column, row, Math.Max(landness, (StartClearRadius + 3 - toStart) * 1024));
            }
        }
    }

    /// <summary>
    /// Tiles from a point (which may lie a little off the map) to the nearest map edge; on a globe,
    /// to the nearest join, the short way round, so shapes measured from it meet at the join.
    /// </summary>
    private int EdgeDistance(int x, int y) =>
        Wraps ? Math.Min(Apart(x, 0), Apart(y, 0)) : Math.Min(Math.Min(x, y), Math.Min(Tiles - x, Tiles - y));

    /// <summary>A random point <paramref name="depth"/> tiles in from one of the map's four edges.</summary>
    private (int X, int Y) NearEdge(SimRandom random, int depth)
    {
        int side = random.Next(4);
        int along = random.Next(Tiles + 1);
        depth = Math.Min(depth, Tiles / 2);
        return side switch
        {
            0 => (depth, along),
            1 => (Tiles - depth, along),
            2 => (along, depth),
            _ => (along, Tiles - depth),
        };
    }

    /// <summary>
    /// Shapes a true random map: every feature of the other map types is rolled on its own, so one
    /// map may be a mountainous continent cut by a river and the next a lake country of islands.
    /// Returns how much forest to scatter, in percent of the usual amount.
    /// </summary>
    private int ShapeTrueRandom(SimRandom random)
    {
        int ridgeSeed = random.Next(1 << 20);
        int rangeSeed = random.Next(1 << 20);
        int coastSeed = random.Next(1 << 20);
        int lakeSeed = random.Next(1 << 20);
        int riverSeed = random.Next(1 << 20);
        int fordSeed = random.Next(1 << 20);
        int sandSeed = random.Next(1 << 20);

        // At least one feature, so it never comes out as plain grassland.
        bool mountains, coast, lakes, rivers, islands;
        do
        {
            mountains = random.Next(100) < 60;
            islands = random.Next(100) < 20;
            coast = !islands && random.Next(100) < 45;
            lakes = random.Next(100) < 55;
            rivers = random.Next(100) < 45;
        }
        while (!(mountains || coast || lakes || rivers || islands));

        int lakeLevel = 560 + random.Next(220);
        int riverWidth = 22 + random.Next(26);
        int riverSpacing = 26 + random.Next(30);
        int sandLevel = 640 + random.Next(300);
        int forestShare = 50 + random.Next(110);

        if (mountains)
        {
            RaiseMountains(ridgeSeed, rangeSeed);
        }

        if (islands)
        {
            SinkBetweenIslands(random);
        }

        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                _sand[(row * PointsPerSide) + column] = DistanceToStart(column, row) > StartClearRadius
                    && Noise(sandSeed, column, row, 14) > sandLevel;
                int landness = int.MaxValue;
                // Every water feature is looked up a little aside by a broad noise, so shores and
                // rivers wander instead of running straight or following the noise lattice in rings.
                int bend = Math.Max(3, Scale / 14);
                int x = column + ((Noise(coastSeed + 31, column, row, Math.Max(10, Scale / 6)) - 512) * bend / 512);
                int y = row + ((Noise(coastSeed + 32, column, row, Math.Max(10, Scale / 6)) - 512) * bend / 512);
                if (coast)
                {
                    // The sea along the map's edges, its shore pushed in and out a long way.
                    int edge = EdgeDistance(x, y);
                    landness = Math.Min(landness, (edge * 1024) - 1024 - (WideDetail(coastSeed, column, row, Math.Max(18, Scale / 5)) * Math.Max(4, Scale / 6)));
                }

                if (lakes)
                {
                    // Low ground of broad noise fills with water: ponds, lakes or inland seas.
                    landness = Math.Min(landness, (lakeLevel - Detail(lakeSeed, x, y, 36)) * 12);
                }

                if (rivers && Noise(fordSeed, column, row, 16) < 800)
                {
                    // A river winds along the middle value of a noise field; fords break it where a
                    // second noise runs high, so no river shuts a player in.
                    int fromMiddle = Math.Abs(Fractal(riverSeed, x, y, riverSpacing) - 512);
                    landness = Math.Min(landness, (fromMiddle - riverWidth) * 20);
                }

                if (landness != int.MaxValue)
                {
                    // Land rises gently toward every start, so a town never stands on a cliff above the water.
                    landness = Math.Max(landness, (StartClearRadius + 3 - DistanceToStart(column, row)) * 1024);
                    Sink(column, row, landness);
                }
            }
        }

        MarkCliffs();
        return forestShare;
    }

    /// <summary>Marks the points where the ground is too steep to walk on.</summary>
    private void MarkCliffs()
    {
        const int Steepest = 720;
        SealSeams();
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                int here = GetHeight(column, row);
                int steep = 0;
                if (column > 0 || Wraps) steep = Math.Max(steep, Math.Abs(here - GetHeight(WrapPoint(column - 1), row)));
                if (column < Tiles || Wraps) steep = Math.Max(steep, Math.Abs(here - GetHeight(WrapPoint(column + 1), row)));
                if (row > 0 || Wraps) steep = Math.Max(steep, Math.Abs(here - GetHeight(column, WrapPoint(row - 1))));
                if (row < Tiles || Wraps) steep = Math.Max(steep, Math.Abs(here - GetHeight(column, WrapPoint(row + 1))));
                _cliff[(row * PointsPerSide) + column] = steep > Steepest && here > 0;
            }
        }
    }

    /// <summary>On a globe map, a grid coordinate brought into 0..Tiles-1; otherwise unchanged.</summary>
    private int WrapPoint(int value) => Wraps ? (((value % Tiles) + Tiles) % Tiles) : value;

    /// <summary>How far apart two grid coordinates are, the short way round on a globe.</summary>
    private int Apart(int a, int b)
    {
        int d = Math.Abs(a - b);
        return Wraps ? Math.Min(d % Tiles, Tiles - (d % Tiles)) : d;
    }

    /// <summary>On a globe map, makes the last row and column of grid points equal the first, so the edges meet exactly.</summary>
    private void SealSeams()
    {
        if (!Wraps)
        {
            return;
        }

        for (int i = 0; i < PointsPerSide; i++)
        {
            int from = WrapPoint(i);
            _heights[(i * PointsPerSide) + Tiles] = _heights[(from * PointsPerSide) + 0];
            _sand[(i * PointsPerSide) + Tiles] = _sand[(from * PointsPerSide) + 0];
            _cliff[(i * PointsPerSide) + Tiles] = _cliff[(from * PointsPerSide) + 0];
        }

        for (int column = 0; column < PointsPerSide; column++)
        {
            _heights[(Tiles * PointsPerSide) + column] = _heights[column];
            _sand[(Tiles * PointsPerSide) + column] = _sand[column];
            _cliff[(Tiles * PointsPerSide) + column] = _cliff[column];
        }
    }

    private static long IntegerSqrt(long value)
    {
        if (value <= 0)
        {
            return 0;
        }

        long root = (long)Math.Sqrt(value);
        while (root * root > value)
        {
            root--;
        }

        while ((root + 1) * (root + 1) <= value)
        {
            root++;
        }

        return root;
    }

    /// <summary>True when nothing can stand on the tile: sea, shore line or cliff at any of its corners.</summary>
    private bool IsBadGround(int x, int y)
    {
        for (int dy = 0; dy <= 1; dy++)
        {
            for (int dx = 0; dx <= 1; dx++)
            {
                if (GetHeight(x + dx, y + dy) < 40 || IsCliff(x + dx, y + dy))
                {
                    return true;
                }
            }
        }

        return false;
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
        if (ActionStart)
        {
            // Four rows of five, as in the scripts: two rows on the side toward the middle of the
            // map in one direction, two on the side toward it in the other; then the scout.
            for (int i = 0; i < ActionCitizensPerPlayer; i++)
            {
                int row = i / 5;
                int along = (i % 5) - 2;
                int depth = 4 + (row % 2);
                if (row < 2)
                {
                    Add(MapObjectKind.Citizen, player, start.X + (towardX * along), start.Y + (towardY * depth), i, half: true, force: true);
                }
                else
                {
                    Add(MapObjectKind.Citizen, player, start.X + (towardX * depth), start.Y + (towardY * along), i, half: true, force: true);
                }
            }

            Add(MapObjectKind.Scout, player, start.X + (towardX * 2), start.Y + (towardY * 7), 0, half: true, force: true);
        }
        else
        {
            for (int i = 0; i < CitizensPerPlayer; i++)
            {
                Add(MapObjectKind.Citizen, player, start.X + (towardX * (i - 2)), start.Y + (towardY * 5), i, half: true, force: true);
            }
        }

        // As the game's random map scripts place them for each player (Plains, Medium): one gold
        // mine 7 to 9 tiles from the town centre, one stone mine 12 to 17, one forage bush 6 to 7
        // (a bush holds 2000 food, a gold mine 3600, a stone mine 2800), and 2 or 3 lone trees 3 to 5.
        Add(MapObjectKind.GoldMine, 0, start.X + (towardX * 8), start.Y - (towardY * 2), 0, half: true, force: true);
        Add(MapObjectKind.StoneMine, 0, start.X - (towardX * 3), start.Y + (towardY * 13), 0, half: true, force: true);
        Add(MapObjectKind.ForageBush, 0, start.X - (towardX * 6), start.Y + (towardY * 3), random.Next(4), half: true, force: true);
        int loneTrees = 2 + random.Next(2);
        for (int i = 0; i < loneTrees; i++)
        {
            Add(MapObjectKind.Tree, 0, start.X - (towardX * (4 + i)), start.Y - (towardY * (2 + (i * 2))), random.Next(1024), half: true, force: true);
        }

        PlaceForest(start.X + (towardX * 9), start.Y + (towardY * 9), 30, 4, random);
        PlaceForest(start.X - (towardX * 9), start.Y - (towardY * 5), 18, 3, random);
    }

    private void ScatterResources(SimRandom random, int forestShare)
    {
        int forests = Tiles * Tiles * forestShare / 26000;
        for (int i = 0; i < forests; i++)
        {
            int x = random.Next(Tiles);
            int y = random.Next(Tiles);
            if (IsClearOfStarts(x, y))
            {
                PlaceForest(x, y, 14 + random.Next(26), 3 + random.Next(3), random);
            }
        }

        // Up to Huge (240) the original's spread; past it as many again for each 7200 tiles, so a
        // Giant or Colossal map is not bare between the towns.
        int mines = Tiles <= 240 ? Math.Max(2, Tiles / 30) : Tiles * Tiles / 7200;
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

    /// <summary>
    /// Puts schools of fish on open water: a few off the shore nearest each start (as the game's
    /// map scripts give every player fish), and more scattered across the sea.
    /// </summary>
    private void PlaceFish(SimRandom random)
    {
        foreach ((int startX, int startY) in _starts)
        {
            int placed = 0;
            for (int ring = StartClearRadius; ring <= StartClearRadius + 18 && placed < FishPerStart; ring++)
            {
                for (int step = 0; step < ring * 8 && placed < FishPerStart; step += 3 + random.Next(4))
                {
                    (int x, int y) = RingCell(startX, startY, ring, step);
                    if (IsOpenWater(x, y))
                    {
                        int before = _objects.Count;
                        Add(MapObjectKind.Fish, 0, x, y, random.Next(1024), half: true, water: true);
                        placed += _objects.Count - before;
                    }
                }
            }
        }

        int tries = Tiles * Tiles / 700;
        for (int i = 0; i < tries; i++)
        {
            int x = 3 + random.Next(Tiles - 6);
            int y = 3 + random.Next(Tiles - 6);
            if (IsOpenWater(x, y) && IsClearOfStarts(x, y))
            {
                Add(MapObjectKind.Fish, 0, x, y, random.Next(1024), half: true, water: true);
            }
        }
    }

    /// <summary>The cell at a step along the square ring a number of cells out from a point.</summary>
    private static (int X, int Y) RingCell(int centerX, int centerY, int ring, int step)
    {
        int side = ring * 2;
        int along = step % (side * 4);
        return (along / side) switch
        {
            0 => (centerX - ring + along, centerY - ring),
            1 => (centerX + ring, centerY - ring + (along - side)),
            2 => (centerX + ring - (along - (side * 2)), centerY + ring),
            _ => (centerX - ring, centerY + ring - (along - (side * 3))),
        };
    }

    /// <summary>A cell with water on and around it deep enough for a boat to sail round the fish.</summary>
    private bool IsOpenWater(int x, int y)
    {
        for (int dy = -1; dy <= 2; dy++)
        {
            for (int dx = -1; dx <= 2; dx++)
            {
                if (GetHeight(WrapCoord(x + dx), WrapCoord(y + dy)) > -FishDepth)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private int WrapCoord(int value) => Wraps ? WrapPoint(value) % Tiles : Math.Clamp(value, 0, Tiles);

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
            if (Math.Max(Apart(x, startX), Apart(y, startY)) <= StartClearRadius + 4)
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
    private void Add(MapObjectKind kind, int player, int x, int y, int variant, bool half, bool force = false, bool water = false)
    {
        if (Wraps)
        {
            x = WrapPoint(x) % Tiles;
            y = WrapPoint(y) % Tiles;
        }
        else if (x < 2 || y < 2 || x > Tiles - 3 || y > Tiles - 3)
        {
            return;
        }

        if (!force && !water && IsBadGround(x, y))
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

    /// <summary>
    /// Smooth noise from 0 to 1023. On a globe map the lattice repeats exactly once across the map,
    /// so the noise runs on across the joined edges without a seam.
    /// </summary>
    private int Noise(int seed, int x, int y, int spacing) =>
        Wraps ? WrappedNoise(seed, x, y, spacing) : PlainNoise(seed, x, y, spacing);

    /// <summary>Noise whose lattice has a whole number of cells across the map and wraps round.</summary>
    private int WrappedNoise(int seed, int x, int y, int spacing)
    {
        int cells = Math.Max(1, (Tiles + (spacing / 2)) / spacing);
        long posX = (long)WrapPoint(x) * cells * 1024 / Tiles;
        long posY = (long)WrapPoint(y) * cells * 1024 / Tiles;
        int cellX = (int)(posX >> 10);
        int cellY = (int)(posY >> 10);
        int fx = (int)(posX & 1023);
        int fy = (int)(posY & 1023);
        fx = fx * fx / 1024 * (3072 - (2 * fx)) / 1024;
        fy = fy * fy / 1024 * (3072 - (2 * fy)) / 1024;
        int x0 = cellX % cells;
        int x1 = (cellX + 1) % cells;
        int y0 = cellY % cells;
        int y1 = (cellY + 1) % cells;
        int top = (Lattice(seed, x0, y0) * (1024 - fx)) + (Lattice(seed, x1, y0) * fx);
        int bottom = (Lattice(seed, x0, y1) * (1024 - fx)) + (Lattice(seed, x1, y1) * fx);
        return (int)((((long)top * (1024 - fy)) + ((long)bottom * fy)) >> 20);
    }

    /// <summary>Smooth noise from 0 to 1023: random values on a coarse lattice, blended in between.</summary>
    private static int PlainNoise(int seed, int x, int y, int spacing)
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
