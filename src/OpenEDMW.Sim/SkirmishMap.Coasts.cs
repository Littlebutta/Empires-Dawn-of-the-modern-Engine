namespace OpenEDMW.Sim;

/// <summary>
/// What keeps land and water from looking like round blobs, and keeps them the same size on every
/// map size: islands made of several lobes with capes, shores looked up through a bent copy of the
/// map, crinkled with fine noise, and features that repeat across Giant and Colossal maps instead
/// of growing with them.
/// </summary>
public sealed partial class SkirmishMap
{
    /// <summary>
    /// Map side up to which islands, seas and coasts grow with the map: the original's Huge. On
    /// bigger maps they keep the size they have on Huge and there are more of them instead
    /// (Devin, 2026-12-18: "the islands size should still be roughly the same size, but more
    /// smaller islands spread out through the map").
    /// </summary>
    public const int FeatureTiles = 240;

    /// <summary>The side features are sized from: the map side, but no more than <see cref="FeatureTiles"/>.</summary>
    private int Scale => Math.Min(Tiles, FeatureTiles);

    /// <summary>
    /// How many features a map has for each one a Huge map has: the map's area over a Huge map's
    /// area, in hundredths (100 up to Huge, 400 on Giant, 900 on Colossal).
    /// </summary>
    private int AreaShare => (int)((long)Tiles * Tiles * 100 / ((long)Scale * Scale));

    /// <summary>Spreads a count made for a Huge map over this map's area.</summary>
    private int PerArea(int count) => Math.Max(count, count * AreaShare / 100);

    /// <summary>
    /// Noise from 0 to 1023 with four layers, each half the size of the last: broad bends with
    /// ever finer crinkles on top, for shores that are ragged at every scale.
    /// </summary>
    private int Detail(int seed, int x, int y, int spacing) =>
        ((Noise(seed, x, y, spacing) * 8)
            + (Noise(seed + 1, x, y, Math.Max(2, spacing / 2)) * 4)
            + (Noise(seed + 2, x, y, Math.Max(2, spacing / 4)) * 2)
            + Noise(seed + 3, x, y, Math.Max(2, spacing / 8))) / 15;

    /// <summary>
    /// <see cref="Detail"/> with its spread widened two and a half times (still 0 to 1023): four
    /// layers of noise added together mostly stay near the middle, which left long, straight
    /// coasts with only small wiggles.
    /// </summary>
    private int WideDetail(int seed, int x, int y, int spacing) =>
        Math.Clamp(512 + ((Detail(seed, x, y, spacing) - 512) * 5 / 2), 0, 1023);

    /// <summary>
    /// The point a shape is looked up at instead of the grid point itself: moved aside by up to
    /// <paramref name="amount"/> tiles by two smooth noise fields. Every shape drawn through it gets
    /// bays and headlands, and because the whole map is bent smoothly (never by more than half a
    /// tile per tile) channels between islands narrow but never close.
    /// </summary>
    private (int X, int Y) Bent(int seed, int column, int row, int spacing, int amount)
    {
        int fine = Math.Max(4, spacing / 3);
        int x = column + ((Noise(seed, column, row, spacing) - 512) * amount / 512)
            + ((Noise(seed + 2, column, row, fine) - 512) * amount / 2048);
        int y = row + ((Noise(seed + 1, column, row, spacing) - 512) * amount / 512)
            + ((Noise(seed + 3, column, row, fine) - 512) * amount / 2048);
        return (x, y);
    }

    /// <summary>How far a shore may be bent at most for this spacing: a tenth of it, so the bend stays gentle.</summary>
    private static int BendFor(int spacing) => Math.Max(2, spacing / 10);

    /// <summary>
    /// Turns each round island of <paramref name="islands"/> into one of several shapes (a clump of
    /// lobes, a long bent island, a crescent round a lagoon, or a core with capes running out),
    /// bitten by a cove or two. Every piece stays inside the island's circle, so the sea kept
    /// round it stays open.
    /// </summary>
    /// <param name="islands">The islands as circles.</param>
    /// <param name="ownedCount">The first this many are players' islands: their middle stays solid land.</param>
    /// <param name="random">Where the shapes come from.</param>
    /// <param name="shapes">Gets the pieces.</param>
    private void ShapeIslands(List<Blob> islands, int ownedCount, SimRandom random, LandShapes shapes)
    {
        for (int i = 0; i < islands.Count; i++)
        {
            Blob island = islands[i];
            int r = island.Radius;
            bool owned = i < ownedCount;
            if (r < 5)
            {
                shapes.Add(island);
                continue;
            }

            int style = random.Next(100);
            int axis = random.Next(360);
            if (style < 30 || r < 8)
            {
                ClumpIsland(island, owned, axis, random, shapes);
            }
            else if (style < 58)
            {
                LongIsland(island, owned, axis, random, shapes);
            }
            else if (style < 78)
            {
                CrescentIsland(island, owned, axis, random, shapes);
            }
            else
            {
                CapedIsland(island, owned, axis, random, shapes);
            }

            // A cove or two bitten out of the shore, well away from any town.
            int coves = r >= 10 ? random.Next(3) : 0;
            for (int cove = 0; cove < coves; cove++)
            {
                int angle = random.Next(360);
                int bite = Math.Max(3, r * (14 + random.Next(16)) / 100);
                int away = r - (bite / 3);
                int x = island.X + (away * SineThousandths(angle + 90) / 1000);
                int y = island.Y + (away * SineThousandths(angle) / 1000);
                if (DistanceToStart(WrapCoord(x), WrapCoord(y)) > StartClearRadius + 6 + bite)
                {
                    shapes.Bite(new Blob(x, y, bite));
                }
            }
        }
    }

    /// <summary>A point <paramref name="away"/> tiles from a spot in a direction.</summary>
    private static (int X, int Y) Toward(int x, int y, int degrees, int away) =>
        (x + (away * SineThousandths(degrees + 90) / 1000), y + (away * SineThousandths(degrees) / 1000));

    /// <summary>Adds a lobe to an island, shrunk where it would reach past the island's circle.</summary>
    private void AddInside(Blob island, int x, int y, int radius, LandShapes shapes)
    {
        radius = Math.Min(radius, island.Radius - (Distance1024(WrapCoord(x), WrapCoord(y), island.X, island.Y) / 1024) - 1);
        if (radius >= 3)
        {
            shapes.Add(new Blob(x, y, radius));
        }
    }

    /// <summary>A clump of overlapping lobes: kidney and clover shapes.</summary>
    private void ClumpIsland(Blob island, bool owned, int axis, SimRandom random, LandShapes shapes)
    {
        int r = island.Radius;
        int coreRadius = owned ? r * 82 / 100 : r * (60 + random.Next(25)) / 100;
        (int cx, int cy) = owned ? (island.X, island.Y) : Toward(island.X, island.Y, axis, (r - coreRadius) * random.Next(100) / 100);
        shapes.Add(new Blob(cx, cy, coreRadius));
        int lobes = 1 + random.Next(4);
        for (int lobe = 0; lobe < lobes; lobe++)
        {
            int away = r * (15 + random.Next(35)) / 100;
            int lobeRadius = r - away - random.Next(Math.Max(1, r / 8));
            (int x, int y) = Toward(island.X, island.Y, random.Next(360), away);
            AddInside(island, x, y, lobeRadius, shapes);
        }
    }

    /// <summary>A long island: a string of lobes along a gently bent line across the circle.</summary>
    private void LongIsland(Blob island, bool owned, int axis, SimRandom random, LandShapes shapes)
    {
        int r = island.Radius;
        int width = Math.Max(3, r * (owned ? 52 : 28 + random.Next(22)) / 100);
        int length = r - width;
        int bend = random.Next(50) - 25;
        int pieces = 5;
        for (int piece = 0; piece < pieces; piece++)
        {
            // From one end to the other, the line turning a little as it goes.
            int along = (length * ((2 * piece) - (pieces - 1))) / (pieces - 1);
            int side = Math.Abs(along) * bend / 100;
            int sway = Math.Min(side, length - Math.Abs(along));
            (int x, int y) = Toward(island.X, island.Y, axis, along);
            (x, y) = Toward(x, y, axis + 90, Math.Max(0, sway));
            int pieceRadius = width - random.Next(Math.Max(1, width / 4));
            AddInside(island, x, y, piece == pieces / 2 && owned ? width : pieceRadius, shapes);
        }

        if (owned)
        {
            shapes.Add(new Blob(island.X, island.Y, Math.Max(width, r * 60 / 100)));
        }
    }

    /// <summary>A crescent: lobes round an arc, with a lagoon or open bay in the hollow.</summary>
    private void CrescentIsland(Blob island, bool owned, int axis, SimRandom random, LandShapes shapes)
    {
        int r = island.Radius;
        int width = Math.Max(3, r * (owned ? 45 : 26 + random.Next(16)) / 100);
        int ring = r - width;
        int span = 150 + random.Next(110);

        // Owned islands bend round the town, which sits on the middle of the arc.
        (int cx, int cy) = owned ? Toward(island.X, island.Y, axis + 180, ring) : (island.X, island.Y);
        int pieces = 7;
        for (int piece = 0; piece < pieces; piece++)
        {
            int angle = axis - (span / 2) + (span * piece / (pieces - 1));
            (int x, int y) = Toward(cx, cy, angle, ring);
            // Pieces are shrunk to the island's circle, so an owned crescent's tips taper off.
            AddInside(island, x, y, width - random.Next(Math.Max(1, width / 3)), shapes);
        }

        if (owned)
        {
            shapes.Add(new Blob(island.X, island.Y, Math.Max(width, r * 55 / 100)));
        }
    }

    /// <summary>A core with long capes and spits running out in a few directions.</summary>
    private void CapedIsland(Blob island, bool owned, int axis, SimRandom random, LandShapes shapes)
    {
        int r = island.Radius;
        int coreRadius = owned ? r * 62 / 100 : r * (40 + random.Next(20)) / 100;
        shapes.Add(new Blob(island.X, island.Y, coreRadius));
        int capes = 2 + random.Next(3);
        for (int cape = 0; cape < capes; cape++)
        {
            int angle = axis + (cape * 360 / capes) + random.Next(50) - 25;
            int half = Math.Max(2, r * (10 + random.Next(14)) / 100);
            int reach = r - half;

            // A cape that kinks part way out.
            (int midX, int midY) = Toward(island.X, island.Y, angle, reach / 2);
            (int endX, int endY) = Toward(island.X, island.Y, angle + random.Next(40) - 20, reach);
            shapes.Add(new Ridge(island.X, island.Y, midX, midY, half + (half / 2)));
            shapes.Add(new Ridge(midX, midY, endX, endY, half));
        }
    }

    /// <summary>
    /// Lays up to <paramref name="count"/> islands for nobody in the open sea, each tried at a few
    /// places and shrunk to the room there; skipped where there is no room. About one in four is a
    /// little archipelago of three to six islets instead of a single island. Islands keep a channel
    /// clear of <paramref name="bridges"/> too. With a <paramref name="densitySeed"/> the islands
    /// gather where a broad noise runs high, leaving stretches of open ocean between the groups.
    /// </summary>
    private void AddSpareIslands(List<Blob> islands, int count, int largest, SimRandom random, List<Ridge>? bridges = null, int densitySeed = -1)
    {
        const int Tries = 8;
        const int Smallest = 4;
        int margin = Wraps ? 0 : 4;
        int span = Math.Max(1, Tiles - (2 * margin));
        for (int i = 0; i < count; i++)
        {
            for (int attempt = 0; attempt < Tries; attempt++)
            {
                int x = margin + random.Next(span);
                int y = margin + random.Next(span);
                if (densitySeed >= 0 && random.Next(1024) > Math.Clamp((Noise(densitySeed, x, y, Math.Max(32, Scale / 2)) - 380) * 3, 40, 1024))
                {
                    // Thin water: open ocean between the island groups.
                    continue;
                }

                if (random.Next(100) < 25 && largest >= 8)
                {
                    // An archipelago: a scatter of islets round the spot, each in its own room.
                    int islets = 3 + random.Next(4);
                    int spread = largest + random.Next(largest);
                    int laid = 0;
                    for (int islet = 0; islet < islets; islet++)
                    {
                        int angle = random.Next(360);
                        int away = random.Next(spread);
                        int ix = WrapCoord(x + (away * SineThousandths(angle + 90) / 1000));
                        int iy = WrapCoord(y + (away * SineThousandths(angle) / 1000));
                        int radius = Math.Min(2 + random.Next(Math.Max(1, largest / 3)), RoomForIsland(ix, iy, islands, bridges));
                        if (radius >= 2)
                        {
                            islands.Add(new Blob(ix, iy, radius));
                            laid++;
                        }
                    }

                    if (laid > 0)
                    {
                        break;
                    }

                    continue;
                }

                int wanted = Smallest + random.Next(Math.Max(1, largest - Smallest + 1));
                int size = Math.Min(wanted, RoomForIsland(x, y, islands, bridges));

                // When filling a big map, an island squeezed to under half its size is not laid:
                // packing slivers into every gap made the sea look sprinkled with dust.
                if (size >= Smallest && (densitySeed < 0 || size * 2 >= wanted))
                {
                    islands.Add(new Blob(x, y, size));
                    break;
                }
            }
        }
    }

    /// <summary>
    /// On maps past Huge, keeps laying islands for nobody (of every size up to
    /// <paramref name="largest"/>) until the islands' circles cover about
    /// <paramref name="landPercent"/> of the map, so the sea between the players is dotted with
    /// islands the way it is on a Huge map instead of lying empty.
    /// </summary>
    private void FillWithIslands(List<Blob> islands, int landPercent, int largest, SimRandom random, List<Ridge>? bridges = null)
    {
        if (AreaShare <= 100)
        {
            return;
        }

        long target = (long)Tiles * Tiles * landPercent / 100;
        long area = 0;
        foreach (Blob island in islands)
        {
            area += 314L * island.Radius * island.Radius / 100;
        }

        int misses = 0;
        int densitySeed = random.Next(1 << 20);
        while (area < target && misses < 200)
        {
            int before = islands.Count;
            AddSpareIslands(islands, 1, largest, random, bridges, densitySeed);
            if (islands.Count == before)
            {
                misses++;
            }

            for (int i = before; i < islands.Count; i++)
            {
                area += 314L * islands[i].Radius * islands[i].Radius / 100;
            }
        }
    }

    /// <summary>
    /// Picks up to <paramref name="count"/> spots for a round feature of this radius (an inland sea,
    /// a gulf): the middle of the map first, then spread over a jittered grid. Each feature is
    /// shrunk to stay clear of every start and of the features already picked, and left out if
    /// that would make it smaller than half its size.
    /// </summary>
    private List<Blob> FeatureSpots(int count, int radius, int clearOfStarts, SimRandom random)
    {
        var spots = new List<Blob>();
        int perSide = Math.Max(1, IntegerRoot(count));
        int cell = Tiles / perSide;
        var candidates = new List<(int X, int Y)> { (Tiles / 2, Tiles / 2) };
        for (int gy = 0; gy < perSide; gy++)
        {
            for (int gx = 0; gx < perSide; gx++)
            {
                int jitter = Math.Max(1, cell / 3);
                candidates.Add(((gx * cell) + (cell / 2) + random.Next(jitter) - (jitter / 2), (gy * cell) + (cell / 2) + random.Next(jitter) - (jitter / 2)));
            }
        }

        foreach ((int x, int y) in candidates)
        {
            if (spots.Count >= count)
            {
                break;
            }

            int size = radius;
            foreach ((int startX, int startY) in _starts)
            {
                size = Math.Min(size, (Distance1024(x, y, startX, startY) / 1024) - clearOfStarts);
            }

            foreach (Blob other in spots)
            {
                size = Math.Min(size, (Distance1024(x, y, other.X, other.Y) / 1024) - other.Radius - (radius / 2));
            }

            if (!Wraps)
            {
                int edge = Math.Min(Math.Min(x, y), Math.Min(Tiles - x, Tiles - y));
                size = Math.Min(size, edge + (radius / 3));
            }

            if (size >= radius / 2)
            {
                spots.Add(new Blob(x, y, size));
            }
        }

        return spots;
    }

    /// <summary>
    /// The round lobes and thick lines that make up the land of a map, kept in buckets of the map
    /// so that a grid point only looks at the shapes near it (a Colossal map of islands has
    /// hundreds of them).
    /// </summary>
    private sealed class LandShapes
    {
        private const int CellTiles = 32;

        /// <summary>How far past its own edge a shape is looked for: shores are bent and crinkled up to this far.</summary>
        private const int Reach = 16;

        private readonly SkirmishMap _map;
        private readonly int _cells;
        private readonly List<int>[] _buckets;
        private readonly List<Blob> _blobs = new();
        private readonly List<Ridge> _ridges = new();
        private readonly List<Blob> _bites = new();

        public LandShapes(SkirmishMap map)
        {
            _map = map;
            _cells = (map.Tiles / CellTiles) + 1;
            _buckets = new List<int>[_cells * _cells];
            for (int i = 0; i < _buckets.Length; i++)
            {
                _buckets[i] = new List<int>();
            }
        }

        public void Add(Blob blob)
        {
            _blobs.Add(blob);
            Register(blob.X - blob.Radius, blob.Y - blob.Radius, blob.X + blob.Radius, blob.Y + blob.Radius, _blobs.Count - 1);
        }

        public void Add(Ridge ridge)
        {
            _ridges.Add(ridge);
            int toX = ridge.FromX + _map.Step(ridge.FromX, ridge.ToX);
            int toY = ridge.FromY + _map.Step(ridge.FromY, ridge.ToY);
            Register(
                Math.Min(ridge.FromX, toX) - ridge.HalfWidth,
                Math.Min(ridge.FromY, toY) - ridge.HalfWidth,
                Math.Max(ridge.FromX, toX) + ridge.HalfWidth,
                Math.Max(ridge.FromY, toY) + ridge.HalfWidth,
                -_ridges.Count);
        }

        /// <summary>Takes a round bite of water out of whatever land is there.</summary>
        public void Bite(Blob bite)
        {
            _bites.Add(bite);
            Register(bite.X - bite.Radius, bite.Y - bite.Radius, bite.X + bite.Radius, bite.Y + bite.Radius, BiteBase + _bites.Count - 1);
        }

        /// <summary>Ids from here up in a bucket are bites.</summary>
        private const int BiteBase = 1 << 24;

        public void AddAll(IEnumerable<Blob> blobs)
        {
            foreach (Blob blob in blobs)
            {
                Add(blob);
            }
        }

        public void AddAll(IEnumerable<Ridge> ridges)
        {
            foreach (Ridge ridge in ridges)
            {
                Add(ridge);
            }
        }

        /// <summary>
        /// How far inland a point is, in 1/1024 of a tile, measured to the nearest shape; far out
        /// at sea where no shape is near.
        /// </summary>
        public int Landness(int x, int y)
        {
            int landness = -(Reach + 4) * 1024;
            int bitten = int.MaxValue;
            foreach (int id in _buckets[Bucket(x, y)])
            {
                if (id >= BiteBase)
                {
                    Blob bite = _bites[id - BiteBase];
                    bitten = Math.Min(bitten, _map.Distance1024(x, y, bite.X, bite.Y) - (bite.Radius * 1024));
                }
                else if (id >= 0)
                {
                    Blob blob = _blobs[id];
                    landness = Math.Max(landness, (blob.Radius * 1024) - _map.Distance1024(x, y, blob.X, blob.Y));
                }
                else
                {
                    Ridge ridge = _ridges[-id - 1];
                    landness = Math.Max(landness, (ridge.HalfWidth * 1024) - _map.RidgeDistance1024(x, y, ridge));
                }
            }

            return Math.Min(landness, bitten);
        }

        private int Bucket(int x, int y) => (Cell(y) * _cells) + Cell(x);

        private int Cell(int value)
        {
            int point = _map.Wraps ? _map.WrapPoint(value) : Math.Clamp(value, 0, _map.Tiles);
            return Math.Min(_cells - 1, point / CellTiles);
        }

        private void Register(int left, int top, int right, int bottom, int id)
        {
            left -= Reach;
            top -= Reach;
            right += Reach;
            bottom += Reach;
            if (_map.Wraps && right - left >= _map.Tiles)
            {
                left = 0;
                right = _map.Tiles - 1;
            }

            if (_map.Wraps && bottom - top >= _map.Tiles)
            {
                top = 0;
                bottom = _map.Tiles - 1;
            }

            var cellsX = new HashSet<int>();
            var cellsY = new HashSet<int>();
            for (int x = left; x <= right + CellTiles; x += CellTiles)
            {
                cellsX.Add(Cell(Math.Min(x, right)));
            }

            for (int y = top; y <= bottom + CellTiles; y += CellTiles)
            {
                cellsY.Add(Cell(Math.Min(y, bottom)));
            }

            foreach (int cy in cellsY)
            {
                foreach (int cx in cellsX)
                {
                    _buckets[(cy * _cells) + cx].Add(id);
                }
            }
        }
    }
}
