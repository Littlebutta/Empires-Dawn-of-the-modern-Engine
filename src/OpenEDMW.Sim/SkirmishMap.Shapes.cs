namespace OpenEDMW.Sim;

/// <summary>
/// The shapes of the original game's other random map types (its <c>Random Map Scripts</c>):
/// islands, inland seas, coasts, rivers and channels. Land is described as round blobs and
/// thick lines whose "landness" (how far inland a point is, in 1/1024 of a tile) is then sunk
/// into sea where it runs out. Every distance is measured the short way round on a globe, so
/// every shape runs on across the joined edges without a seam.
/// </summary>
public sealed partial class SkirmishMap
{
    /// <summary>A round piece of land, or with a negative radius a round piece of water.</summary>
    private readonly record struct Blob(int X, int Y, int Radius);

    /// <summary>A thick line of land (or water) from one point to another.</summary>
    private readonly record struct Ridge(int FromX, int FromY, int ToX, int ToY, int HalfWidth);

    /// <summary>
    /// Shapes one of the original's map types and returns how much forest to scatter, in percent
    /// of the usual amount.
    /// </summary>
    private int ShapeOriginalType(SkirmishMapType type, SimRandom random, IReadOnlyList<int>? teams)
    {
        int shapeSeed = random.Next(1 << 20);
        int ridgeSeed = random.Next(1 << 20);
        int rangeSeed = random.Next(1 << 20);
        int centre = Tiles / 2;
        var land = new List<Blob>();
        var bridges = new List<Ridge>();
        int forestShare = 100;
        switch (type)
        {
            case SkirmishMapType.LargeIslands:
            {
                // Neighbours pair up on one island; an odd one out gets its own.
                List<(int A, int B)> pairs = PairNeighbours();
                var islandOf = new int[_starts.Count];
                var links = new List<(int, int)>();
                for (int i = 0; i < pairs.Count; i++)
                {
                    islandOf[pairs[i].A] = i;
                    if (pairs[i].B >= 0)
                    {
                        islandOf[pairs[i].B] = i;
                        links.Add(pairs[i]);
                    }
                }

                LayIslands(islandOf, links, Math.Max(SmallestIsland, Tiles * 17 / 100), landPercent: 45, land, bridges);

                // The island in the middle for nobody, shrunk to the sea left there (none if too little).
                int middle = Math.Min(Math.Max(6, Tiles * 9 / 100), RoomForIsland(centre, centre, land, bridges));
                if (middle >= 6)
                {
                    land.Add(new Blob(centre, centre, middle));
                }

                // Mountains first, so the sea then drowns them: raised after, their ridges stood
                // up out of the sea bed and joined the islands.
                RaiseMountains(ridgeSeed, rangeSeed);
                SinkToShapes(land, bridges, shapeSeed, roughness: 6, keepEdgeSea: true);
                break;
            }

            case SkirmishMapType.TeamIslands:
            {
                // One island for each team: its players' islands joined one to the next.
                var islandOf = new int[_starts.Count];
                var links = new List<(int, int)>();
                List<List<int>> groups = TeamGroups(teams);
                for (int g = 0; g < groups.Count; g++)
                {
                    for (int i = 0; i < groups[g].Count; i++)
                    {
                        islandOf[groups[g][i]] = g;
                        if (i > 0)
                        {
                            links.Add((groups[g][i - 1], groups[g][i]));
                        }
                    }
                }

                LayIslands(islandOf, links, Math.Max(SmallestIsland, Tiles * 16 / 100), landPercent: 50, land, bridges);
                RaiseMountains(ridgeSeed, rangeSeed);
                SinkToShapes(land, bridges, shapeSeed, roughness: 6, keepEdgeSea: true);
                break;
            }

            case SkirmishMapType.Mediterranean:
            case SkirmishMapType.CaspianSea:
            {
                // An inland sea in the middle; the Caspian is smaller, drier and hillier.
                bool caspian = type == SkirmishMapType.CaspianSea;
                int sea = Tiles * (caspian ? 19 : 25) / 100;
                var islands = new List<Blob>();
                int count = caspian ? random.Next(2) : 1 + random.Next(3);
                for (int i = 0; i < count; i++)
                {
                    int angle = random.Next(360);
                    int away = sea * (30 + random.Next(40)) / 100;
                    islands.Add(new Blob(
                        centre + (away * SineThousandths(angle + 90) / 1000),
                        centre + (away * SineThousandths(angle) / 1000),
                        3 + random.Next(Math.Max(1, Tiles / 30))));
                }

                RaiseMountains(ridgeSeed, rangeSeed);
                if (caspian)
                {
                    RaiseMountains(ridgeSeed ^ 0x3C6EF372, rangeSeed ^ 0x3C6EF372);
                }

                ForEachPoint((column, row) =>
                {
                    int fromMiddle = Distance1024(column, row, centre, centre);
                    int landness = fromMiddle - (sea * 1024) + ((Noise(shapeSeed, column, row, 14) - 512) * 9);
                    foreach (Blob island in islands)
                    {
                        landness = Math.Max(landness, (island.Radius * 1024) - Distance1024(column, row, island.X, island.Y) + ((Noise(shapeSeed + 17, column, row, 6) - 512) * 3));
                    }

                    return landness;
                });
                forestShare = caspian ? 60 : 90;
                break;
            }

            case SkirmishMapType.Coastal:
            {
                // The open sea along the west side (on a globe: round the join), with islands offshore.
                int width = Math.Max(5, Tiles * 13 / 100);
                var islands = new List<Blob>();
                for (int i = 0; i < 2; i++)
                {
                    islands.Add(new Blob(Wraps ? 0 : width / 3, (Tiles / 4) + random.Next(Tiles / 2), 3 + random.Next(Math.Max(1, Tiles / 28))));
                }

                RaiseMountains(ridgeSeed, rangeSeed);
                ForEachPoint((column, row) =>
                {
                    int landness = (Apart(column, 0) * 1024) - (width * 1024) - (Noise(shapeSeed, column, row, 16) * width * 3 / 4);
                    foreach (Blob island in islands)
                    {
                        landness = Math.Max(landness, (island.Radius * 1024) - Distance1024(column, row, island.X, island.Y) + ((Noise(shapeSeed + 5, column, row, 6) - 512) * 3));
                    }

                    return landness;
                });
                break;
            }

            case SkirmishMapType.Rivers:
            {
                int fordSeed = random.Next(1 << 20);
                int riverSeed = random.Next(1 << 20);
                int bendSeed = random.Next(1 << 20);
                int spacing = Math.Max(24, Tiles / 3);
                ForEachPoint((column, row) =>
                {
                    // Two systems of rivers wind along the middle values of two noise fields. The
                    // points are looked up a little aside by a third field, so the rivers meander
                    // instead of following the lattice of the noise in arcs and rings.
                    int warp = Math.Max(3, Tiles / 16);
                    int x = column + ((Noise(bendSeed + 5, column, row, Math.Max(10, spacing / 2)) - 512) * warp / 512);
                    int y = row + ((Noise(bendSeed + 6, column, row, Math.Max(10, spacing / 2)) - 512) * warp / 512);
                    int a = Math.Abs(Fractal(riverSeed, x, y, spacing) - 512);
                    int b = Math.Abs(Fractal(bendSeed, x, y, spacing * 4 / 3) - 512);
                    int landness = (Math.Min(a, b + 10) - 30) * 100;
                    if (landness < 0 && Noise(fordSeed, column, row, 11) > 720)
                    {
                        // A ford: wadeable shallows across the river.
                        landness = Math.Max(landness, -340);
                    }

                    return landness;
                });
                forestShare = 120;
                break;
            }

            case SkirmishMapType.Channels:
            {
                // A channel runs out from the middle between every two neighbours, with a few fords.
                var angles = new List<int>();
                foreach ((int x, int y) in _starts)
                {
                    angles.Add(AngleOf(x - centre, y - centre));
                }

                angles.Sort();
                var channels = new List<Ridge>();
                int reach = Tiles * 3 / 4;
                for (int i = 0; i < angles.Count; i++)
                {
                    int next = i + 1 < angles.Count ? angles[i + 1] : angles[0] + 360;
                    int between = (angles[i] + next) / 2;
                    channels.Add(new Ridge(centre, centre, centre + (reach * SineThousandths(between + 90) / 1000), centre + (reach * SineThousandths(between) / 1000), 3));
                }

                int fordSeed = random.Next(1 << 20);
                int bendSeed = random.Next(1 << 20);
                int island = Math.Max(5, Tiles * 7 / 100);
                // The channels wind like rivers instead of running out from the middle in straight
                // spokes (Devin: "star-shaped water streaks"): each point is looked up a little
                // aside, by a broad, smooth noise, and the channels swell and narrow along their way.
                int bendSpacing = Math.Max(8, Tiles / 6);
                int bend = Math.Max(3, Tiles / 10);
                RaiseMountains(ridgeSeed, rangeSeed);
                ForEachPoint((column, row) =>
                {
                    // Broad bends, then smaller wiggles on top, so no stretch runs straight.
                    int bentColumn = column + ((Noise(bendSeed, column, row, bendSpacing) - 512) * bend / 512)
                        + ((Noise(bendSeed + 3, column, row, Math.Max(5, bendSpacing / 3)) - 512) * bend / 1536);
                    int bentRow = row + ((Noise(bendSeed + 1, column, row, bendSpacing) - 512) * bend / 512)
                        + ((Noise(bendSeed + 4, column, row, Math.Max(5, bendSpacing / 3)) - 512) * bend / 1536);
                    int swell = (Noise(bendSeed + 2, column, row, Math.Max(6, bendSpacing / 2)) - 512) * 2;
                    int water = int.MaxValue;
                    foreach (Ridge channel in channels)
                    {
                        water = Math.Min(water, RidgeDistance1024(bentColumn, bentRow, channel) - (channel.HalfWidth * 1024) - swell);
                    }

                    // Wobble the banks; the island where the channels meet stands in the water.
                    int landness = water + ((Noise(shapeSeed, column, row, 9) - 512) * 2);
                    int isle = (island * 1024) - Distance1024(column, row, centre, centre) - 2048;
                    if (isle > 0)
                    {
                        landness = Math.Max(landness, isle);
                    }

                    if (landness < 0 && Noise(fordSeed, column, row, 9) > 760)
                    {
                        landness = Math.Max(landness, -340);
                    }

                    return landness;
                });
                break;
            }

            case SkirmishMapType.Oceania:
            {
                for (int i = 0; i < _starts.Count; i++)
                {
                    int radius = IslandRadius(i, Math.Max(SmallestIsland, Tiles * 12 / 100), landPercent: 30, static (_, _) => false);
                    land.Add(new Blob(_starts[i].X, _starts[i].Y, radius));
                }

                int extra = 3 + (Tiles * Tiles / 1600);
                for (int i = 0; i < extra; i++)
                {
                    int x = random.Next(Tiles);
                    int y = random.Next(Tiles);
                    int radius = Math.Min(2 + random.Next(Math.Max(1, Tiles / 22)), RoomForIsland(x, y, land));
                    if (radius >= 2 && IsClearOfStarts(x, y))
                    {
                        land.Add(new Blob(x, y, radius));
                    }
                }

                SinkToShapes(land, bridges, shapeSeed, roughness: 5, keepEdgeSea: true);
                forestShare = 70;
                break;
            }

            case SkirmishMapType.Peloponnese:
            {
                // A ring of sea round a peninsula in the middle, joined to the mainland by one neck.
                int inner = Tiles * 15 / 100;
                int outer = Tiles * 27 / 100;
                int neckAngle = random.Next(360);
                var neck = new Ridge(centre, centre, centre + (outer * 12 / 10 * SineThousandths(neckAngle + 90) / 1000), centre + (outer * 12 / 10 * SineThousandths(neckAngle) / 1000), 2);
                RaiseMountains(ridgeSeed, rangeSeed);
                ForEachPoint((column, row) =>
                {
                    int fromMiddle = Distance1024(column, row, centre, centre);
                    int wobble = (Noise(shapeSeed, column, row, 12) - 512) * 6;
                    int landness = Math.Max((inner * 1024) - fromMiddle, fromMiddle - (outer * 1024)) + wobble;
                    landness = Math.Max(landness, (neck.HalfWidth * 1024) - RidgeDistance1024(column, row, neck) + 1024);
                    return landness;
                });
                break;
            }
        }

        MarkCliffs();
        return forestShare;
    }

    /// <summary>
    /// Sinks everything that is not inside one of the blobs or along one of the ridges, with a
    /// ragged coast. <paramref name="keepEdgeSea"/> keeps open sea along the map edge on a normal map.
    /// </summary>
    private void SinkToShapes(List<Blob> land, List<Ridge> ridges, int shapeSeed, int roughness, bool keepEdgeSea)
    {
        ForEachPoint((column, row) =>
        {
            int landness = int.MinValue;
            foreach (Blob blob in land)
            {
                landness = Math.Max(landness, (blob.Radius * 1024) - Distance1024(column, row, blob.X, blob.Y));
            }

            foreach (Ridge ridge in ridges)
            {
                landness = Math.Max(landness, (ridge.HalfWidth * 1024) - RidgeDistance1024(column, row, ridge));
            }

            landness += (Noise(shapeSeed, column, row, 12) - 512) * roughness;
            if (keepEdgeSea && !Wraps)
            {
                int edge = Math.Min(Math.Min(column, row), Math.Min(Tiles - column, Tiles - row));
                landness = Math.Min(landness, (edge - 2) * 1024);
            }

            return landness;
        });
    }

    /// <summary>
    /// Runs <paramref name="landness"/> for every grid point and sinks the ground where it is
    /// low; ground near a start always stays land.
    /// </summary>
    private void ForEachPoint(Func<int, int, int> landness)
    {
        for (int row = 0; row < PointsPerSide; row++)
        {
            for (int column = 0; column < PointsPerSide; column++)
            {
                int value = landness(WrapPoint(column), WrapPoint(row));
                int nearest = int.MaxValue;
                foreach ((int x, int y) in _starts)
                {
                    nearest = Math.Min(nearest, Distance1024(column, row, x, y));
                }

                // A round patch of land round every start, so nobody starts in the water.
                value = Math.Max(value, ((StartClearRadius + 4) * 1024) - nearest);
                Sink(column, row, value);
            }
        }
    }

    /// <summary>Straight-line distance between two grid points in 1/1024 of a tile, the short way round on a globe.</summary>
    private int Distance1024(int column, int row, int x, int y)
    {
        long dx = Apart(column, x);
        long dy = Apart(row, y);
        return (int)IntegerSqrt(((dx * dx) + (dy * dy)) << 20);
    }

    /// <summary>Signed shortest step from <paramref name="from"/> to <paramref name="to"/>, round the globe when shorter.</summary>
    private int Step(int from, int to)
    {
        int d = to - from;
        if (Wraps)
        {
            d = ((d % Tiles) + Tiles) % Tiles;
            if (d > Tiles / 2)
            {
                d -= Tiles;
            }
        }

        return d;
    }

    /// <summary>Distance from a grid point to a thick line's centre line, in 1/1024 of a tile.</summary>
    private int RidgeDistance1024(int column, int row, Ridge ridge)
    {
        long vx = Step(ridge.FromX, ridge.ToX);
        long vy = Step(ridge.FromY, ridge.ToY);
        long px = Step(ridge.FromX, column);
        long py = Step(ridge.FromY, row);
        long lengthSquared = (vx * vx) + (vy * vy);
        long t = lengthSquared == 0 ? 0 : Math.Clamp(((px * vx) + (py * vy)) * 1024 / lengthSquared, 0, 1024);
        long dx = (px * 1024) - (vx * t);
        long dy = (py * 1024) - (vy * t);
        return (int)IntegerSqrt((dx * dx) + (dy * dy));
    }

    /// <summary>Angle of a direction in whole degrees, 0 to 359, from whole numbers only.</summary>
    private static int AngleOf(int dx, int dy)
    {
        int best = 0;
        long bestScore = long.MinValue;
        for (int degrees = 0; degrees < 360; degrees++)
        {
            long score = ((long)dx * SineThousandths(degrees + 90)) + ((long)dy * SineThousandths(degrees));
            if (score > bestScore)
            {
                bestScore = score;
                best = degrees;
            }
        }

        return best;
    }

    /// <summary>Pairs every start with its nearest unpaired neighbour, in player order; the second of a pair is -1 for one left alone.</summary>
    private List<(int A, int B)> PairNeighbours()
    {
        var pairs = new List<(int, int)>();
        var used = new bool[_starts.Count];
        for (int a = 0; a < _starts.Count; a++)
        {
            if (used[a])
            {
                continue;
            }

            used[a] = true;
            int best = -1;
            int bestDistance = int.MaxValue;
            for (int b = 0; b < _starts.Count; b++)
            {
                int distance = used[b] ? int.MaxValue : Distance1024(_starts[a].X, _starts[a].Y, _starts[b].X, _starts[b].Y);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = b;
                }
            }

            if (best >= 0)
            {
                used[best] = true;
            }

            pairs.Add((a, best));
        }

        return pairs;
    }

    /// <summary>The players of each team (counted from 0), in player order; a player with team 0 is a team alone.</summary>
    private List<List<int>> TeamGroups(IReadOnlyList<int>? teams) => TeamGroups(_starts.Count, teams);

    /// <summary>
    /// Re-seats the players so that team mates stand next to each other round the ring of starts,
    /// which lets each team share one island.
    /// </summary>
    private void SeatTeamsTogether(IReadOnlyList<int> teams)
    {
        int centre = Tiles / 2;
        var spots = new List<(int X, int Y)>(_starts);
        spots.Sort((a, b) => AngleOf(a.X - centre, a.Y - centre).CompareTo(AngleOf(b.X - centre, b.Y - centre)));
        var order = new List<int>();
        foreach (List<int> group in TeamGroups(teams))
        {
            order.AddRange(group);
        }

        for (int i = 0; i < order.Count; i++)
        {
            _starts[order[i]] = spots[i];
        }
    }
}
