namespace OpenEDMW.Sim;

/// <summary>
/// Island maps (Small Islands, Large Islands, Team Islands, Oceania): every island is sized from
/// the room it has, so many players on one map still get separate islands with open sea between
/// them, and the map is made bigger when the players would not fit otherwise.
/// </summary>
public sealed partial class SkirmishMap
{
    /// <summary>
    /// Radius of the smallest island a player may start on, in tiles: room for the town centre,
    /// its mines (the stone mine stands 13 tiles out) and its two forests.
    /// </summary>
    private const int SmallestIsland = StartClearRadius + 5;

    /// <summary>Open sea left between two islands, in tiles, so a ship always passes.</summary>
    private const int IslandChannel = 8;

    /// <summary>Gap between two teams round the ring of Team Islands, in places of one player.</summary>
    private const int TeamGap = 2;

    /// <summary>
    /// Room each Team Islands player needs round the ring, in tiles from the next start of the
    /// same team: a town centre and its resources without crowding a team mate's.
    /// </summary>
    private const int TeamMateSpacing = 30;

    /// <summary>True for the map types whose players each start on an island of their own or their team's.</summary>
    public static bool IsIslandType(SkirmishMapType type) =>
        type is SkirmishMapType.Islands or SkirmishMapType.LargeIslands or SkirmishMapType.TeamIslands or SkirmishMapType.Oceania;

    /// <summary>
    /// Smallest map side, in tiles, on which this many players fit on this map type. Island maps
    /// need sea between every player's island, so they need more room than land maps.
    /// </summary>
    /// <param name="players">Number of players.</param>
    /// <param name="type">The lay of the land.</param>
    /// <param name="teams">Team of each player (0 plays alone); only Team Islands uses it.</param>
    public static int SmallestSide(int players, SkirmishMapType type, IReadOnlyList<int>? teams = null)
    {
        int side = SmallestSide(players);
        players = Math.Clamp(players, MinPlayers, MaxPlayers);
        if (type == SkirmishMapType.TeamIslands)
        {
            side = Math.Max(side, TeamIslandSide(players, teams));
        }
        else if (IsIslandType(type))
        {
            // Measured over many seeds: starts scattered at random on a square this size end up at
            // least two smallest islands and a channel apart.
            int spread = IslandSpread + (players / 2);
            side = Math.Max(side, (2 * IslandMargin(0)) + IntegerRoot((long)players * spread * spread));
        }

        return Math.Min(MaxTiles, side);
    }

    /// <summary>
    /// Side of the square, per square root of the player count, that random island starts need
    /// (plus half a tile more for each player: the more there are, the worse they pack).
    /// </summary>
    private const int IslandSpread = 46;

    /// <summary>How far island starts are kept from the map's edge, so the sea runs all round.</summary>
    private static int IslandMargin(int tiles) => Math.Max(SmallestIsland + 3, tiles * 6 / 100);

    /// <summary>
    /// Smallest side for Team Islands: round the ring of starts team mates stand close and two
    /// teams are kept a gap apart, wide enough for two islands and the sea between them.
    /// </summary>
    private static int TeamIslandSide(int players, IReadOnlyList<int>? teams)
    {
        int groups = TeamGroups(players, teams).Count;
        if (players <= StartSpots.Length)
        {
            // The corners stand 0.56 of the side apart: room for two islands, the sea between and
            // the roughness of their shores.
            return groups > 1 ? (((2 * SmallestIsland) + IslandChannel + 6) * 100 / 56) + 1 : MinTiles;
        }

        int places = TeamRingPlaces(players, groups);

        // The ring's radius is 0.38 of the side, so one place round it is 2.39 sides / places.
        int forMates = TeamMateSpacing * places * 100 / 239;
        int forRivals = ((2 * SmallestIsland) + IslandChannel) * places * 100 / (239 * (1 + TeamGap));
        return Math.Max(forMates, forRivals) + 1;
    }

    /// <summary>Places round the Team Islands ring: one per player and a gap after every team.</summary>
    private static int TeamRingPlaces(int players, int groups) => groups > 1 ? players + (groups * TeamGap) : players;

    /// <summary>
    /// Seats Team Islands players round a ring, team mates next to each other and a gap between
    /// teams, so each team's island is parted from the next by open sea. Four or fewer players
    /// stand in the corners as before.
    /// </summary>
    private void SeatTeamIslands(int players, IReadOnlyList<int>? teams)
    {
        if (players <= StartSpots.Length)
        {
            for (int player = 0; player < players; player++)
            {
                (int x, int y) = StartSpots[player];
                _starts.Add((Tiles * x / 1000, Tiles * y / 1000));
            }

            if (teams is not null)
            {
                SeatTeamsTogether(teams);
            }

            return;
        }

        List<List<int>> groups = TeamGroups(players, teams);
        int places = TeamRingPlaces(players, groups.Count);
        var spots = new (int X, int Y)[players];
        int place = 0;
        foreach (List<int> group in groups)
        {
            foreach (int player in group)
            {
                (int x, int y) = RingSpot(place, places);
                spots[player] = (Tiles * x / 1000, Tiles * y / 1000);
                place++;
            }

            if (groups.Count > 1)
            {
                place += TeamGap;
            }
        }

        _starts.AddRange(spots);
    }

    /// <summary>
    /// Radius in tiles of the island round one start: at most <paramref name="widest"/>, small
    /// enough that all the players' islands cover about <paramref name="landPercent"/> of the map,
    /// and small enough to leave a channel to the nearest start that is not on the same island;
    /// never under <see cref="SmallestIsland"/>.
    /// </summary>
    private int IslandRadius(int index, int widest, int landPercent, Func<int, int, bool> sameIsland)
    {
        int share = IntegerRoot((long)landPercent * Tiles * Tiles / (314L * _starts.Count));
        int fit = int.MaxValue;
        for (int other = 0; other < _starts.Count; other++)
        {
            if (other != index && !sameIsland(index, other))
            {
                int apart = Distance1024(_starts[index].X, _starts[index].Y, _starts[other].X, _starts[other].Y) / 1024;
                fit = Math.Min(fit, (apart - IslandChannel) / 2);
            }
        }

        return Math.Max(SmallestIsland, Math.Min(widest, Math.Min(share, fit)));
    }

    /// <summary>
    /// Room left at a point for another island, in tiles from the shore of the nearest island
    /// already laid less a channel; negative where the point is on or too near one.
    /// </summary>
    private int RoomForIsland(int x, int y, List<Blob> islands, List<Ridge>? bridges = null)
    {
        int room = int.MaxValue;
        foreach (Blob island in islands)
        {
            int apart = Distance1024(x, y, island.X, island.Y) / 1024;
            room = Math.Min(room, apart - island.Radius - IslandChannel);
        }

        foreach (Ridge bridge in bridges ?? new List<Ridge>())
        {
            room = Math.Min(room, (RidgeDistance1024(x, y, bridge) / 1024) - bridge.HalfWidth - IslandChannel);
        }

        if (!Wraps)
        {
            int edge = Math.Min(Math.Min(x, y), Math.Min(Tiles - x, Tiles - y));
            room = Math.Min(room, edge - 3);
        }

        return room;
    }

    /// <summary>
    /// Lays up to <paramref name="count"/> small islands for nobody in the open sea, each tried at
    /// a few places and shrunk to the room there; skipped where there is no room.
    /// </summary>
    private void AddSpareIslands(List<Blob> islands, int count, int largest, SimRandom random)
    {
        const int Tries = 8;
        const int Smallest = 4;
        for (int i = 0; i < count; i++)
        {
            for (int attempt = 0; attempt < Tries; attempt++)
            {
                int x = Tiles / 8 + random.Next(Math.Max(1, Tiles * 3 / 4));
                int y = Tiles / 8 + random.Next(Math.Max(1, Tiles * 3 / 4));
                int radius = Math.Min(Smallest + random.Next(Math.Max(1, largest - Smallest + 1)), RoomForIsland(x, y, islands));
                if (radius >= Smallest)
                {
                    islands.Add(new Blob(x, y, radius));
                    break;
                }
            }
        }
    }

    /// <summary>Narrowest neck of land worth laying between two starts of one island, in tiles.</summary>
    private const int MinBridge = 4;

    /// <summary>
    /// Lays a round island at every start, starts with the same number in
    /// <paramref name="islandOf"/> sharing one island, and a neck of land along each of
    /// <paramref name="links"/>. Every island and neck keeps a channel clear of the other islands;
    /// a neck with too little room is left out.
    /// </summary>
    private void LayIslands(int[] islandOf, List<(int A, int B)> links, int widest, int landPercent, List<Blob> land, List<Ridge> bridges)
    {
        var radius = new int[_starts.Count];
        for (int i = 0; i < _starts.Count; i++)
        {
            radius[i] = IslandRadius(i, widest, landPercent, (one, other) => islandOf[one] == islandOf[other]);
            land.Add(new Blob(_starts[i].X, _starts[i].Y, radius[i]));
        }

        foreach ((int a, int b) in links)
        {
            var bridge = new Ridge(_starts[a].X, _starts[a].Y, _starts[b].X, _starts[b].Y, Math.Min(radius[a], radius[b]) * 4 / 5);
            int halfWidth = bridge.HalfWidth;
            for (int other = 0; other < _starts.Count; other++)
            {
                if (islandOf[other] != islandOf[a])
                {
                    int apart = RidgeDistance1024(_starts[other].X, _starts[other].Y, bridge) / 1024;
                    halfWidth = Math.Min(halfWidth, apart - radius[other] - IslandChannel);
                }
            }

            if (halfWidth >= MinBridge)
            {
                bridges.Add(bridge with { HalfWidth = halfWidth });
            }
        }
    }

    /// <summary>Leaves an island round every start and a few smaller ones in the sea between, and sinks the rest.</summary>
    private void SinkBetweenIslands(SimRandom random)
    {
        var islands = new List<Blob>();
        for (int i = 0; i < _starts.Count; i++)
        {
            int radius = IslandRadius(i, Math.Max(SmallestIsland, Tiles * 19 / 100), landPercent: 40, static (_, _) => false);
            islands.Add(new Blob(_starts[i].X, _starts[i].Y, radius));
        }

        AddSpareIslands(islands, 1 + (Tiles / 40), Math.Max(6, Tiles / 12), random);
        int shapeSeed = random.Next(1 << 20);
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                int landness = int.MinValue;
                foreach (Blob island in islands)
                {
                    landness = Math.Max(landness, (island.Radius * 1024) - Distance1024(column, row, island.X, island.Y));
                }

                landness += (Noise(shapeSeed, column, row, 12) - 512) * 5;
                if (!Wraps)
                {
                    int edge = Math.Min(Math.Min(column, row), Math.Min(Tiles - column, Tiles - row));
                    landness = Math.Min(landness, (edge - 2) * 1024);
                }

                Sink(column, row, landness);
            }
        }
    }

    /// <summary>The players of each team (counted from 0), in player order; a player with team 0 is a team alone.</summary>
    private static List<List<int>> TeamGroups(int players, IReadOnlyList<int>? teams)
    {
        var groups = new List<List<int>>();
        var byTeam = new Dictionary<int, List<int>>();
        for (int player = 0; player < players; player++)
        {
            int team = teams is not null && player < teams.Count ? teams[player] : 0;
            if (team <= 0)
            {
                groups.Add(new List<int> { player });
                continue;
            }

            if (!byTeam.TryGetValue(team, out List<int>? members))
            {
                members = new List<int>();
                byTeam[team] = members;
                groups.Add(members);
            }

            members.Add(player);
        }

        return groups;
    }
}
