namespace OpenEDMW.Sim;

/// <summary>
/// The walkable cells of a map. Cell (x, y) covers the square from (x, y) to (x + 1, y + 1).
/// </summary>
public sealed class NavGrid
{
    private const int StraightCost = 10;
    private const int DiagonalCost = 14;
    private static readonly (int X, int Y)[] Neighbours =
    {
        (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (-1, -1), (1, -1),
    };

    private readonly bool[] _walkable;

    /// <summary>Creates a grid. <paramref name="walkable"/> is stored row by row.</summary>
    public NavGrid(int width, int height, bool[] walkable)
    {
        if (width <= 0 || height <= 0 || walkable.Length != width * height)
        {
            throw new ArgumentException("The walkable array must hold width * height cells.");
        }

        Width = width;
        Height = height;
        _walkable = (bool[])walkable.Clone();
    }

    /// <summary>Number of cells along X.</summary>
    public int Width { get; }

    /// <summary>Number of cells along Y.</summary>
    public int Height { get; }

    /// <summary>True when the cell exists and units may stand on it.</summary>
    public bool IsWalkable(int x, int y) =>
        (uint)x < (uint)Width && (uint)y < (uint)Height && _walkable[(y * Width) + x];

    /// <summary>The centre of a cell.</summary>
    public static FixVector2 CellCenter(int x, int y) =>
        new(Fix64.FromInt(x) + Fix64.Half, Fix64.FromInt(y) + Fix64.Half);

    /// <summary>
    /// Finds the walkable cell nearest to (x, y), searching outward ring by ring in a fixed order.
    /// Returns false when nothing is walkable within <paramref name="maxRadius"/>.
    /// </summary>
    public bool TryFindNearestWalkable(int x, int y, int maxRadius, out int foundX, out int foundY)
    {
        for (int radius = 0; radius <= maxRadius; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == radius && IsWalkable(x + dx, y + dy))
                    {
                        foundX = x + dx;
                        foundY = y + dy;
                        return true;
                    }
                }
            }
        }

        foundX = x;
        foundY = y;
        return false;
    }

    /// <summary>
    /// Finds a shortest path between two walkable cells with A*. Diagonal steps never cut a blocked
    /// corner. The result lists the cells after the start, ending with the goal; it is empty when
    /// start equals goal, and null when there is no path. Ties are broken in a fixed order, so the
    /// same input always gives the same path.
    /// </summary>
    public List<(int X, int Y)>? FindPath(int startX, int startY, int goalX, int goalY)
    {
        if (!IsWalkable(startX, startY) || !IsWalkable(goalX, goalY))
        {
            return null;
        }

        int start = (startY * Width) + startX;
        int goal = (goalY * Width) + goalX;
        if (start == goal)
        {
            return new List<(int, int)>();
        }

        var cost = new int[_walkable.Length];
        Array.Fill(cost, int.MaxValue);
        var cameFrom = new int[_walkable.Length];
        var closed = new bool[_walkable.Length];
        var open = new PriorityQueue<int, (int Estimate, int Order)>();
        int order = 0;
        cost[start] = 0;
        cameFrom[start] = -1;
        open.Enqueue(start, (Heuristic(startX, startY, goalX, goalY), order++));

        while (open.TryDequeue(out int current, out _))
        {
            if (closed[current])
            {
                continue;
            }

            if (current == goal)
            {
                var path = new List<(int, int)>();
                for (int cell = goal; cell != start; cell = cameFrom[cell])
                {
                    path.Add((cell % Width, cell / Width));
                }

                path.Reverse();
                return path;
            }

            closed[current] = true;
            int cx = current % Width;
            int cy = current / Width;
            foreach ((int dx, int dy) in Neighbours)
            {
                int nx = cx + dx;
                int ny = cy + dy;
                if (!IsWalkable(nx, ny))
                {
                    continue;
                }

                bool diagonal = dx != 0 && dy != 0;
                if (diagonal && (!IsWalkable(cx + dx, cy) || !IsWalkable(cx, cy + dy)))
                {
                    continue;
                }

                int next = (ny * Width) + nx;
                int newCost = cost[current] + (diagonal ? DiagonalCost : StraightCost);
                if (closed[next] || newCost >= cost[next])
                {
                    continue;
                }

                cost[next] = newCost;
                cameFrom[next] = current;
                open.Enqueue(next, (newCost + Heuristic(nx, ny, goalX, goalY), order++));
            }
        }

        return null;
    }

    private static int Heuristic(int x, int y, int goalX, int goalY)
    {
        int dx = Math.Abs(x - goalX);
        int dy = Math.Abs(y - goalY);
        return (StraightCost * Math.Max(dx, dy)) + ((DiagonalCost - StraightCost) * Math.Min(dx, dy));
    }
}
