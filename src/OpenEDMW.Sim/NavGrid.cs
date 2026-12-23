namespace OpenEDMW.Sim;

/// <summary>
/// The walkable cells of a map. Cell (x, y) covers the square from (x, y) to (x + 1, y + 1).
/// </summary>
public sealed partial class NavGrid
{
    private const int StraightCost = 10;
    private const int DiagonalCost = 14;
    private static readonly (int X, int Y)[] Neighbours =
    {
        (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (-1, -1), (1, -1),
    };

    /// <summary>Speed on level ground, in thousandths.</summary>
    public const int FullSpeed = 1000;

    /// <summary>The slowest a slope can make a unit, in thousandths of its normal speed.</summary>
    public const int SlowestSpeed = 250;

    private readonly bool[] _walkable;
    private readonly int[]? _speed;
    private int[] _region;
    // A number no piece of _region uses yet, for a piece that appears (an opened cell with no open
    // cell beside it). Region numbers are only ever compared with each other, so any numbering
    // that puts the same cells together does.
    private int _regionNext;
    private readonly Stack<int> _labelStack = new();
    // FindPath's open list. Each entry's priority is its estimate in the high 32 bits and its
    // order number in the low ones: one long compares exactly as the pair (estimate, order) did,
    // and a lot faster.
    private readonly PriorityQueue<int, long> _open = new();

    // Gates: a gate cell is closed in _walkable like any building, and opens only for the
    // players whose bit is in the pass mask a search is given. -1 where there is no gate.
    private int[]? _gateOwner;
    private int _gateCount;

    // Regions with the gates of some players open, by pass mask; kept up to date as cells close
    // and open like _region, and dropped when that cannot be done near the change or a gate changes.
    private readonly Dictionary<int, MaskRegions> _maskRegions = new();

    // Cells looked at by the region upkeep since a region was last asked for. When a run of
    // changes with no question between (a new map being laid out) costs more than numbering the
    // whole map once, the numbering is left until it is asked for.
    private int _upkeepWork;

    // Scratch space for the region upkeep, reused between changes.
    private readonly List<int> _upkeepCells = new();
    private readonly List<int> _upkeepQueue = new();
    private readonly List<int> _upkeepLabels = new();
    private readonly HashSet<int> _upkeepBorder = new();

    // Scratch space for FindPath, reused between calls. A cell's entries count only when its
    // stamp equals the current search number, so nothing has to be cleared.
    private readonly int[] _cost;
    private readonly int[] _cameFrom;
    private readonly int[] _stamp;
    private readonly bool[] _closed;
    private int _search;

    /// <summary>Creates a grid. <paramref name="walkable"/> is stored row by row.</summary>
    /// <param name="width">Number of cells along X.</param>
    /// <param name="height">Number of cells along Y.</param>
    /// <param name="walkable">One entry per cell, row by row.</param>
    /// <param name="speedPermille">
    /// Optional walking speed of each cell in thousandths of a unit's normal speed (see
    /// <see cref="SpeedForSlope"/>); values are clamped to <see cref="SlowestSpeed"/>..<see cref="FullSpeed"/>.
    /// </param>
    /// <param name="wraps">
    /// True for a globe map: the east edge joins the west edge and the north edge joins the south,
    /// so cell coordinates past an edge stand for the cell on the far side.
    /// </param>
    public NavGrid(int width, int height, bool[] walkable, int[]? speedPermille = null, bool wraps = false)
    {
        if (width <= 0 || height <= 0 || walkable.Length != width * height)
        {
            throw new ArgumentException("The walkable array must hold width * height cells.");
        }

        if (speedPermille is not null && speedPermille.Length != walkable.Length)
        {
            throw new ArgumentException("The speed array must hold width * height cells.");
        }

        Width = width;
        Height = height;
        Wraps = wraps;
        _walkable = (bool[])walkable.Clone();
        _cost = new int[walkable.Length];
        _cameFrom = new int[walkable.Length];
        _stamp = new int[walkable.Length];
        _closed = new bool[walkable.Length];
        _region = LabelRegions(0, null, out _regionNext);
        if (speedPermille is not null)
        {
            _speed = new int[speedPermille.Length];
            for (int i = 0; i < _speed.Length; i++)
            {
                _speed[i] = Math.Clamp(speedPermille[i], SlowestSpeed, FullSpeed);
            }
        }
    }

    /// <summary>
    /// Closes cells, for example under a new building, and works out afresh which cells can
    /// reach each other. Returns the cells that were open and are closed now.
    /// </summary>
    public List<(int X, int Y)> BlockCells(IEnumerable<(int X, int Y)> cells)
    {
        var closed = new List<(int X, int Y)>();
        foreach ((int rawX, int rawY) in cells)
        {
            int x = WrapX(rawX);
            int y = WrapY(rawY);
            if ((uint)x < (uint)Width && (uint)y < (uint)Height && _walkable[(y * Width) + x])
            {
                _walkable[(y * Width) + x] = false;
                closed.Add((x, y));
            }
        }

        if (closed.Count > 0)
        {
            KeepRegions(closed, opened: false);
        }

        return closed;
    }

    /// <summary>Opens cells again that <see cref="BlockCells"/> closed, as when a building moves away.</summary>
    public void OpenCells(IEnumerable<(int X, int Y)> cells)
    {
        var opened = new List<(int X, int Y)>();
        foreach ((int rawX, int rawY) in cells)
        {
            int x = WrapX(rawX);
            int y = WrapY(rawY);
            if ((uint)x < (uint)Width && (uint)y < (uint)Height && !_walkable[(y * Width) + x])
            {
                _walkable[(y * Width) + x] = true;
                opened.Add((x, y));
            }
        }

        if (opened.Count > 0)
        {
            KeepRegions(opened, opened: true);
        }
    }

    /// <summary>
    /// Brings the region numbers up to date after cells closed or opened, looking only near them
    /// when that is enough: on a big map, numbering every cell again took several milliseconds,
    /// and with towns building and citizens felling trees it was done every second or so (a
    /// stutter on the largest maps). The numbering is left to be done whole, when next asked
    /// for, after a change that may have cut a piece of ground in two or joined two pieces.
    /// </summary>
    private void KeepRegions(List<(int X, int Y)> cells, bool opened)
    {
        if (_upkeepWork > UpkeepBudget)
        {
            // Many changes since anyone asked (a map being laid out): cheaper to number it once, when asked.
            _regionStale = true;
            _maskRegions.Clear();
            return;
        }

        if (!_regionStale && !(opened ? OpenInRegions(_region, cells, 0, ref _regionNext) : CloseInRegions(_region, cells, 0)))
        {
            _regionStale = true;
        }

        if (_maskRegions.Count > 0)
        {
            List<int>? dropped = null;
            foreach ((int passMask, MaskRegions regions) in _maskRegions)
            {
                int next = regions.Next;
                if (!(opened ? OpenInRegions(regions.Labels, cells, passMask, ref next) : CloseInRegions(regions.Labels, cells, passMask)))
                {
                    (dropped ??= new List<int>()).Add(passMask);
                }

                regions.Next = next;
            }

            if (dropped is not null)
            {
                foreach (int passMask in dropped)
                {
                    _maskRegions.Remove(passMask);
                }
            }
        }
    }

    /// <summary>Cells the region upkeep may look at between two questions before it leaves the numbering to be done whole.</summary>
    private int UpkeepBudget => Math.Max(4096, _walkable.Length / 8);

    /// <summary>How far around closed cells the upkeep looks for a way round them, in cells.</summary>
    private const int UpkeepMargin = 12;

    /// <summary>True when units of the players in a pass mask may stand on a cell (by index).</summary>
    private bool CanEnterCell(int cell, int passMask) =>
        _walkable[cell] || (passMask != 0 && _gateOwner is not null && Passes(_gateOwner[cell], passMask));

    /// <summary>The cell beside one (0 east, 1 south, 2 west, 3 north), round the edges of a globe; -1 off the map.</summary>
    private int SideCell(int cell, int side)
    {
        int y = cell / Width;
        int x = cell - (y * Width);
        return side switch
        {
            0 => x < Width - 1 ? cell + 1 : Wraps ? cell - Width + 1 : -1,
            1 => y < Height - 1 ? cell + Width : Wraps ? x : -1,
            2 => x > 0 ? cell - 1 : Wraps ? cell + Width - 1 : -1,
            _ => y > 0 ? cell - Width : Wraps ? cell + ((Height - 1) * Width) : -1,
        };
    }

    /// <summary>A new search number for <see cref="_stamp"/>, shared with <see cref="FindPath(int, int, int, int, int)"/>.</summary>
    private int NextSearch()
    {
        if (_search == int.MaxValue)
        {
            Array.Clear(_stamp);
            _search = 0;
        }

        return ++_search;
    }

    /// <summary>
    /// Takes closed cells out of a region numbering. Returns false when they may have cut a piece
    /// of ground in two: the open cells beside them that were one piece no longer all reach each
    /// other near them (they may still, further round).
    /// </summary>
    private bool CloseInRegions(int[] labels, List<(int X, int Y)> cells, int passMask)
    {
        List<int> taken = _upkeepCells;
        List<int> pieces = _upkeepLabels;
        taken.Clear();
        pieces.Clear();
        int centreX = cells[0].X;
        int centreY = cells[0].Y;
        int reachX = 0;
        int reachY = 0;
        foreach ((int x, int y) in cells)
        {
            int cell = (y * Width) + x;
            if (labels[cell] < 0 || CanEnterCell(cell, passMask))
            {
                // (A gate of these players still lets them through.)
                continue;
            }

            if (!pieces.Contains(labels[cell]))
            {
                pieces.Add(labels[cell]);
            }

            taken.Add(cell);
            reachX = Math.Max(reachX, Math.Abs(StepX(centreX, x)));
            reachY = Math.Max(reachY, Math.Abs(StepY(centreY, y)));
        }

        if (taken.Count == 0)
        {
            return true;
        }

        // Each piece's cells beside the closed ones, by piece, before the closed cells leave it.
        reachX += UpkeepMargin;
        reachY += UpkeepMargin;
        var border = new List<int>[pieces.Count];
        for (int p = 0; p < pieces.Count; p++)
        {
            border[p] = new List<int>();
        }

        foreach (int cell in taken)
        {
            labels[cell] = -2;
        }

        foreach (int cell in taken)
        {
            for (int side = 0; side < 4; side++)
            {
                int beside = SideCell(cell, side);
                if (beside >= 0 && labels[beside] >= 0)
                {
                    int p = pieces.IndexOf(labels[beside]);
                    if (p >= 0 && !border[p].Contains(beside))
                    {
                        border[p].Add(beside);
                    }
                }
            }
        }

        foreach (int cell in taken)
        {
            labels[cell] = -1;
        }

        // A piece is still whole when its cells beside the closed ones reach each other: any two of
        // its cells that reached each other through the closed ones can go round them instead.
        int[] stamp = _stamp;
        for (int p = 0; p < pieces.Count; p++)
        {
            List<int> edge = border[p];
            if (edge.Count <= 1)
            {
                continue;
            }

            int piece = pieces[p];
            HashSet<int> wanted = _upkeepBorder;
            wanted.Clear();
            wanted.UnionWith(edge);
            int search = NextSearch();
            List<int> queue = _upkeepQueue;
            queue.Clear();
            queue.Add(edge[0]);
            stamp[edge[0]] = search;
            int found = 1;
            for (int at = 0; at < queue.Count && found < wanted.Count; at++)
            {
                int cell = queue[at];
                for (int side = 0; side < 4; side++)
                {
                    int beside = SideCell(cell, side);
                    if (beside < 0 || stamp[beside] == search || labels[beside] != piece)
                    {
                        continue;
                    }

                    int y = beside / Width;
                    int x = beside - (y * Width);
                    if (Math.Abs(StepX(centreX, x)) > reachX || Math.Abs(StepY(centreY, y)) > reachY)
                    {
                        continue;
                    }

                    stamp[beside] = search;
                    queue.Add(beside);
                    if (wanted.Contains(beside))
                    {
                        found++;
                    }
                }
            }

            _upkeepWork += queue.Count;
            if (found < wanted.Count)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Puts opened cells into a region numbering: each group of them that touches one piece of
    /// ground joins it; a group touching none becomes a piece of its own. Returns false when a
    /// group touches two or more pieces (they join, and the map is numbered again).
    /// </summary>
    private bool OpenInRegions(int[] labels, List<(int X, int Y)> cells, int passMask, ref int next)
    {
        int[] stamp = _stamp;
        int search = NextSearch();
        List<int> group = _upkeepCells;
        List<int> touched = _upkeepLabels;
        foreach ((int x, int y) in cells)
        {
            int seed = (y * Width) + x;
            if (labels[seed] >= 0 || stamp[seed] == search || !CanEnterCell(seed, passMask))
            {
                continue;
            }

            // The opened cells joined to this one: the open cells not numbered yet.
            group.Clear();
            touched.Clear();
            group.Add(seed);
            stamp[seed] = search;
            for (int at = 0; at < group.Count; at++)
            {
                int cell = group[at];
                for (int side = 0; side < 4; side++)
                {
                    int beside = SideCell(cell, side);
                    if (beside < 0 || !CanEnterCell(beside, passMask))
                    {
                        continue;
                    }

                    if (labels[beside] >= 0)
                    {
                        if (!touched.Contains(labels[beside]))
                        {
                            touched.Add(labels[beside]);
                        }
                    }
                    else if (stamp[beside] != search)
                    {
                        stamp[beside] = search;
                        group.Add(beside);
                    }
                }
            }

            _upkeepWork += group.Count;
            if (touched.Count > 1)
            {
                return false;
            }

            int piece = touched.Count == 1 ? touched[0] : next++;
            foreach (int cell in group)
            {
                labels[cell] = piece;
            }
        }

        return true;
    }

    /// <summary>True when the map has at least one gate.</summary>
    public bool HasGates => _gateCount > 0;

    /// <summary>
    /// Times the connected pieces of ground were numbered over the whole map since the grid was
    /// made (most changes are numbered near the change alone); for checks.
    /// </summary>
    public int Renumberings { get; private set; }

    /// <summary>
    /// Makes a closed cell a gate of a player (owner 0 to 31), or takes the gate away (owner below
    /// 0). A gate stays closed to everyone except searches whose pass mask holds its owner's bit.
    /// </summary>
    public void SetGate(int x, int y, int owner)
    {
        x = WrapX(x);
        y = WrapY(y);
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            return;
        }

        if (_gateOwner is null)
        {
            if (owner < 0)
            {
                return;
            }

            _gateOwner = new int[_walkable.Length];
            Array.Fill(_gateOwner, -1);
        }

        int cell = (y * Width) + x;
        int before = _gateOwner[cell];
        int after = owner is >= 0 and < 32 ? owner : -1;
        if (before == after)
        {
            return;
        }

        _gateCount += (after >= 0 ? 1 : 0) - (before >= 0 ? 1 : 0);
        _gateOwner[cell] = after;
        _maskRegions.Clear();
    }

    /// <summary>True when a gate stands on the cell.</summary>
    public bool IsGateCell(int x, int y) => GetGateOwner(x, y) >= 0;

    /// <summary>The player whose gate is on a cell, or -1.</summary>
    public int GetGateOwner(int x, int y)
    {
        if (_gateOwner is null)
        {
            return -1;
        }

        x = WrapX(x);
        y = WrapY(y);
        return (uint)x < (uint)Width && (uint)y < (uint)Height ? _gateOwner[(y * Width) + x] : -1;
    }

    /// <summary>True when units of the players in <paramref name="passMask"/> may stand on a cell: it is open, or one of their gates.</summary>
    public bool CanEnter(int x, int y, int passMask)
    {
        if (IsWalkable(x, y))
        {
            return true;
        }

        int owner = GetGateOwner(x, y);
        return owner >= 0 && ((passMask >> owner) & 1) != 0;
    }

    /// <summary>
    /// The region of a cell for units that may pass the gates of the players in <paramref name="passMask"/>;
    /// the same as <see cref="GetRegion(int, int)"/> when there are no such gates.
    /// </summary>
    public int GetRegion(int x, int y, int passMask)
    {
        if (passMask == 0 || _gateCount == 0)
        {
            return GetRegion(x, y);
        }

        x = WrapX(x);
        y = WrapY(y);
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            return -1;
        }

        _upkeepWork = 0;
        if (!_maskRegions.TryGetValue(passMask, out MaskRegions? regions))
        {
            int[] labels = LabelRegions(passMask, null, out int count);
            Renumberings++;
            regions = new MaskRegions(labels, count);
            _maskRegions[passMask] = regions;
        }

        return regions.Labels[(y * Width) + x];
    }

    /// <summary>Number of cells along X.</summary>
    public int Width { get; }

    /// <summary>
    /// True on a globe map, where walking off one edge comes back in at the opposite one. Every
    /// method then takes cell coordinates past an edge as the cell on the far side.
    /// </summary>
    public bool Wraps { get; }

    /// <summary>On a globe map, the column brought into 0..<see cref="Width"/>-1; otherwise unchanged.</summary>
    public int WrapX(int x) => Wraps ? (((x % Width) + Width) % Width) : x;

    /// <summary>On a globe map, the row brought into 0..<see cref="Height"/>-1; otherwise unchanged.</summary>
    public int WrapY(int y) => Wraps ? (((y % Height) + Height) % Height) : y;

    /// <summary>The shortest step count from column <paramref name="from"/> to <paramref name="to"/>, going round the globe when that is shorter.</summary>
    public int StepX(int from, int to)
    {
        int d = to - from;
        if (Wraps)
        {
            d = ((d % Width) + Width) % Width;
            if (d > Width / 2)
            {
                d -= Width;
            }
        }

        return d;
    }

    /// <inheritdoc cref="StepX"/>
    public int StepY(int from, int to)
    {
        int d = to - from;
        if (Wraps)
        {
            d = ((d % Height) + Height) % Height;
            if (d > Height / 2)
            {
                d -= Height;
            }
        }

        return d;
    }

    /// <summary>Number of cells along Y.</summary>
    public int Height { get; }

    /// <summary>True when the cell exists and units may stand on it.</summary>
    public bool IsWalkable(int x, int y)
    {
        x = WrapX(x);
        y = WrapY(y);
        return (uint)x < (uint)Width && (uint)y < (uint)Height && _walkable[(y * Width) + x];
    }

    /// <summary>
    /// Number of the connected piece of walkable ground a cell belongs to, or -1 for a blocked
    /// cell. Two cells can reach each other exactly when their regions are equal.
    /// </summary>
    public int GetRegion(int x, int y)
    {
        x = WrapX(x);
        y = WrapY(y);
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            return -1;
        }

        _upkeepWork = 0;
        if (_regionStale)
        {
            // Numbered again only when asked: a wall of many sections, or several buildings in
            // one tick, used to number the whole map once for each.
            _region = LabelRegions(0, _region, out _regionNext);
            _regionStale = false;
            Renumberings++;
        }

        return _region[(y * Width) + x];
    }

    /// <summary>True when cells were closed or opened since the regions were last numbered.</summary>
    private bool _regionStale;

    /// <summary>
    /// Walking speed on a cell in thousandths of a unit's normal speed; <see cref="FullSpeed"/> on
    /// level ground and outside the map.
    /// </summary>
    public int GetSpeedPermille(int x, int y)
    {
        x = WrapX(x);
        y = WrapY(y);
        return _speed is not null && (uint)x < (uint)Width && (uint)y < (uint)Height ? _speed[(y * Width) + x] : FullSpeed;
    }

    /// <summary>
    /// The walking speed for a cell from the ground heights at its four corners (heights use the
    /// same unit as cell sizes). Speed is 1 / (1 + slope): a 45 degree slope halves it, which
    /// follows the slope angle closely without needing trigonometry.
    /// </summary>
    public static int SpeedForSlope(Fix64 height00, Fix64 height10, Fix64 height01, Fix64 height11)
    {
        Fix64 alongX = ((height10 + height11) - (height00 + height01)) * Fix64.Half;
        Fix64 alongY = ((height01 + height11) - (height00 + height10)) * Fix64.Half;
        Fix64 slope = new FixVector2(alongX, alongY).Length;
        Fix64 speed = Fix64.FromInt(FullSpeed) / (Fix64.One + slope);
        return Math.Clamp(speed.FloorToInt(), SlowestSpeed, FullSpeed);
    }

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
                        foundX = WrapX(x + dx);
                        foundY = WrapY(y + dy);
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
    /// Finds the cell of one region nearest to (x, y), searching outward ring by ring in a fixed
    /// order. Returns false when the region has no cell within <paramref name="maxRadius"/>
    /// (by default the whole map).
    /// </summary>
    public bool TryFindNearestInRegion(int x, int y, int region, out int foundX, out int foundY, int maxRadius = int.MaxValue) =>
        TryFindNearestInRegion(x, y, region, 0, out foundX, out foundY, maxRadius);

    /// <summary>As <see cref="TryFindNearestInRegion(int, int, int, out int, out int, int)"/>, with the gates of the players in a pass mask open.</summary>
    public bool TryFindNearestInRegion(int x, int y, int region, int passMask, out int foundX, out int foundY, int maxRadius = int.MaxValue)
    {
        foundX = x;
        foundY = y;
        if (region < 0)
        {
            return false;
        }

        x = Wraps ? WrapX(x) : Math.Clamp(x, 0, Width - 1);
        y = Wraps ? WrapY(y) : Math.Clamp(y, 0, Height - 1);
        int limit = Math.Min(maxRadius, Math.Max(Width, Height));
        for (int radius = 0; radius <= limit; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                // Only the edge of the square is new at each radius.
                int step = Math.Abs(dy) == radius ? 1 : Math.Max(1, 2 * radius);
                for (int dx = -radius; dx <= radius; dx += step)
                {
                    if (GetRegion(x + dx, y + dy, passMask) == region)
                    {
                        foundX = WrapX(x + dx);
                        foundY = WrapY(y + dy);
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the quickest path between two walkable cells with A*; slow (steep) cells cost more. Diagonal steps never cut a blocked
    /// corner. The result lists the cells after the start, ending with the goal; it is empty when
    /// start equals goal, and null when there is no path. Ties are broken in a fixed order, so the
    /// same input always gives the same path.
    /// </summary>
    public List<(int X, int Y)>? FindPath(int startX, int startY, int goalX, int goalY) => FindPath(startX, startY, goalX, goalY, 0);

    /// <summary>
    /// As <see cref="FindPath(int, int, int, int)"/>, for units that may pass through the gates of
    /// the players in <paramref name="passMask"/> (bit n for player n).
    /// </summary>
    public List<(int X, int Y)>? FindPath(int startX, int startY, int goalX, int goalY, int passMask)
    {
        if (_gateCount == 0)
        {
            passMask = 0;
        }

        startX = WrapX(startX);
        startY = WrapY(startY);
        goalX = WrapX(goalX);
        goalY = WrapY(goalY);
        if (!CanEnter(startX, startY, passMask)
            || !CanEnter(goalX, goalY, passMask)
            || GetRegion(startX, startY, passMask) != GetRegion(goalX, goalY, passMask))
        {
            return null;
        }

        int start = (startY * Width) + startX;
        int goal = (goalY * Width) + goalX;
        if (start == goal)
        {
            return new List<(int, int)>();
        }

        return Search(start, passMask, new StraightOrder(this, goalX, goalY));
    }

    /// <summary>
    /// The search behind <see cref="FindPath(int, int, int, int, int)"/> and <see cref="RouteGuide.FindPath"/>:
    /// from cell index <paramref name="start"/> (open) to the first cell <paramref name="order"/>
    /// takes as arrived, with <paramref name="order"/> putting the open list in order. The way
    /// leaves out the start and ends with that cell; null when no such cell can be reached.
    /// </summary>
    private List<(int X, int Y)>? Search<TOrder>(int start, int passMask, TOrder order)
        where TOrder : struct, IPathOrder
    {
        int search = NextSearch();
        int width = Width;
        int height = Height;
        bool wraps = Wraps;
        bool[] walkable = _walkable;
        int[]? speed = _speed;
        // Gates open only for searches that pass some player's gates.
        int[]? gateOwner = passMask != 0 ? _gateOwner : null;
        int[] cost = _cost;
        int[] cameFrom = _cameFrom;
        int[] stamp = _stamp;
        bool[] closed = _closed;
        // Kept from search to search (each one made a new queue). In the plain order every entry's
        // order number makes its priority unique, so a reused queue gives cells back in exactly the
        // same order; the cells are visited in the same order as by the plain search this replaced
        // (same neighbours, costs, estimates and ties), so the paths are the same to the cell. A
        // guided order's equal priorities come back in the queue's own order, the same everywhere.
        PriorityQueue<int, long> open = _open;
        open.Clear();
        uint sequence = 0;
        stamp[start] = search;
        closed[start] = false;
        cost[start] = 0;
        cameFrom[start] = -1;
        open.Enqueue(start, order.Priority(start, start % width, start / width, 0, ref sequence));

        while (open.TryDequeue(out int current, out _))
        {
            if (closed[current])
            {
                continue;
            }

            if (order.Arrived(current))
            {
                var path = new List<(int, int)>();
                for (int cell = current; cell != start; cell = cameFrom[cell])
                {
                    path.Add((cell % width, cell / width));
                }

                path.Reverse();
                return path;
            }

            closed[current] = true;
            int cx = current % width;
            int cy = current / width;
            int costHere = cost[current];
            for (int n = 0; n < Neighbours.Length; n++)
            {
                (int dx, int dy) = Neighbours[n];
                int nx = cx + dx;
                int ny = cy + dy;
                if (wraps)
                {
                    nx = nx < 0 ? nx + width : nx >= width ? nx - width : nx;
                    ny = ny < 0 ? ny + height : ny >= height ? ny - height : ny;
                }
                else if ((uint)nx >= (uint)width || (uint)ny >= (uint)height)
                {
                    continue;
                }

                int next = (ny * width) + nx;
                if (!walkable[next] && (gateOwner is null || !Passes(gateOwner[next], passMask)))
                {
                    continue;
                }

                bool diagonal = dx != 0 && dy != 0;
                if (diagonal)
                {
                    // Never across a blocked corner.
                    int side = (cy * width) + nx;
                    int other = (ny * width) + cx;
                    if ((!walkable[side] && (gateOwner is null || !Passes(gateOwner[side], passMask)))
                        || (!walkable[other] && (gateOwner is null || !Passes(gateOwner[other], passMask))))
                    {
                        continue;
                    }
                }

                if (stamp[next] != search)
                {
                    stamp[next] = search;
                    cost[next] = int.MaxValue;
                    closed[next] = false;
                }
                else if (closed[next])
                {
                    continue;
                }

                int stepCost = (diagonal ? DiagonalCost : StraightCost) * FullSpeed / (speed is null ? FullSpeed : speed[next]);
                int newCost = costHere + stepCost;
                if (newCost >= cost[next])
                {
                    continue;
                }

                cost[next] = newCost;
                cameFrom[next] = current;
                open.Enqueue(next, order.Priority(next, nx, ny, newCost, ref sequence));
            }
        }

        return null;
    }

    /// <summary>True when a gate of <paramref name="owner"/> (-1: no gate) opens for the players in <paramref name="passMask"/>.</summary>
    private static bool Passes(int owner, int passMask) => owner >= 0 && ((passMask >> owner) & 1) != 0;

    /// <summary>
    /// Numbers the connected pieces of walkable ground. Sideways steps are enough: a diagonal
    /// step needs both cells beside it open, so it never joins two pieces on its own.
    /// </summary>
    private int[] LabelRegions(int passMask, int[]? reuse, out int count)
    {
        int[] region = reuse is not null && reuse.Length == _walkable.Length ? reuse : new int[_walkable.Length];
        Array.Fill(region, -1);
        Stack<int> stack = _labelStack;
        stack.Clear();
        if (passMask == 0)
        {
            count = LabelWalkable(region, stack);
            return region;
        }

        int next = 0;
        for (int seed = 0; seed < region.Length; seed++)
        {
            if (!CanEnter(seed % Width, seed / Width, passMask) || region[seed] >= 0)
            {
                continue;
            }

            region[seed] = next;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                int cell = stack.Pop();
                int x = cell % Width;
                int y = cell / Width;
                for (int side = 0; side < 4; side++)
                {
                    (int dx, int dy) = Neighbours[side];
                    int nx = WrapX(x + dx);
                    int ny = WrapY(y + dy);
                    if (CanEnter(nx, ny, passMask) && region[(ny * Width) + nx] < 0)
                    {
                        region[(ny * Width) + nx] = next;
                        stack.Push((ny * Width) + nx);
                    }
                }
            }

            next++;
        }

        count = next;
        return region;
    }

    /// <summary>
    /// <see cref="LabelRegions"/> for walkable ground alone, read straight from the cells: the
    /// same numbers (each piece is numbered by its first cell in row order, whatever order it is
    /// filled in), several times faster, as it runs whenever a building goes up.
    /// </summary>
    private int LabelWalkable(int[] region, Stack<int> stack)
    {
        int width = Width;
        int height = Height;
        bool[] walkable = _walkable;
        int next = 0;
        for (int seed = 0; seed < region.Length; seed++)
        {
            if (!walkable[seed] || region[seed] >= 0)
            {
                continue;
            }

            region[seed] = next;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                int cell = stack.Pop();
                int y = cell / width;
                int x = cell - (y * width);

                // The four sideways neighbours, round the edges on a wrapping map.
                int left = x > 0 ? cell - 1 : Wraps ? cell + width - 1 : -1;
                int right = x < width - 1 ? cell + 1 : Wraps ? cell - width + 1 : -1;
                int up = y > 0 ? cell - width : Wraps ? cell + ((height - 1) * width) : -1;
                int down = y < height - 1 ? cell + width : Wraps ? x : -1;
                Visit(right);
                Visit(down);
                Visit(left);
                Visit(up);
            }

            next++;
        }

        return next;

        void Visit(int cell)
        {
            if (cell >= 0 && walkable[cell] && region[cell] < 0)
            {
                region[cell] = next;
                stack.Push(cell);
            }
        }
    }

    /// <summary>The longest straight stretch <see cref="Smooth"/> makes, in steps of the path it straightens.</summary>
    public const int LongestStraight = 24;

    // Scratch space for Smooth: the path's cells with the globe's edges unwrapped.
    private int[] _straightX = new int[64];
    private int[] _straightY = new int[64];

    /// <summary>
    /// Straightens, in place, a path that <see cref="FindPath(int, int, int, int, int)"/> found from
    /// (<paramref name="startX"/>, <paramref name="startY"/>): from each kept cell the walk goes
    /// straight to a cell further on, keeping the half cell of room from every closed cell that
    /// a path from cell to cell keeps, over ground no slower than the slowest the path itself
    /// crosses in between. Units then walk straight across open ground instead of in steps of 0
    /// and 45 degrees. The last cell is always kept; a straight stretch spans at most
    /// <see cref="LongestStraight"/> of the path's steps.
    /// </summary>
    public void Smooth(int startX, int startY, List<(int X, int Y)> path, int passMask = 0)
    {
        int count = path.Count;
        if (count < 2)
        {
            return;
        }

        if (_gateCount == 0)
        {
            passMask = 0;
        }

        if (_straightX.Length < count + 1)
        {
            _straightX = new int[Math.Max(count + 1, _straightX.Length * 2)];
            _straightY = new int[_straightX.Length];
        }

        // Unwrapped: on a globe, a path across the map's edge goes on past it.
        int[] ux = _straightX;
        int[] uy = _straightY;
        ux[0] = WrapX(startX);
        uy[0] = WrapY(startY);
        for (int i = 0; i < count; i++)
        {
            (int x, int y) = path[i];
            ux[i + 1] = ux[i] + StepX(WrapX(ux[i]), x);
            uy[i + 1] = uy[i] + StepY(WrapY(uy[i]), y);
        }

        int kept = 0;
        int anchor = 0;
        while (anchor < count)
        {
            // The next cell of the path is always reachable; the farthest one in reach that can be
            // walked to straight is found by halving (a near one is taken when a far one is not
            // clear, which is still a straight walk that was checked).
            int reached = anchor + 1;
            int beyond = Math.Min(count, anchor + LongestStraight);
            if (beyond > reached)
            {
                if (IsStraightWalk(ux, uy, anchor, beyond, passMask))
                {
                    reached = beyond;
                }
                else
                {
                    while (beyond - reached > 1)
                    {
                        int middle = (reached + beyond) / 2;
                        if (IsStraightWalk(ux, uy, anchor, middle, passMask))
                        {
                            reached = middle;
                        }
                        else
                        {
                            beyond = middle;
                        }
                    }
                }
            }

            path[kept++] = path[reached - 1];
            anchor = reached;
        }

        path.RemoveRange(kept, count - kept);
    }

    /// <summary>
    /// True when a unit can walk straight from unwrapped path point <paramref name="from"/> to
    /// <paramref name="to"/>: every cell within half a cell of the line between their centres can
    /// be entered, and every cell the line itself crosses is no slower than the slowest of the
    /// path's own cells from one to the other.
    /// </summary>
    private bool IsStraightWalk(int[] ux, int[] uy, int from, int to, int passMask)
    {
        int slowest = FullSpeed;
        for (int i = from; i <= to; i++)
        {
            slowest = Math.Min(slowest, GetSpeedPermille(ux[i], uy[i]));
        }

        return IsOpenLine(ux[from], uy[from], ux[to] - ux[from], uy[to] - uy[from], slowest, passMask);
    }

    /// <summary>
    /// True when every cell within half a cell of the line from the centre of cell
    /// (<paramref name="ax"/>, <paramref name="ay"/>) to the centre of the cell <paramref name="dx"/>
    /// columns and <paramref name="dy"/> rows on (unwrapped) can be entered, and every cell the line
    /// itself crosses is no slower than <paramref name="slowest"/> (0: any speed will do).
    /// </summary>
    private bool IsOpenLine(int ax, int ay, int dx, int dy, int slowest, int passMask)
    {
        int reach = Math.Abs(dx) + Math.Abs(dy);
        if (reach == 0)
        {
            return true;
        }

        // In cell units with the cell centres on whole numbers, a cell is within half a cell of
        // the line when the line meets the open square of side 2 round its centre, and is crossed
        // by the line when it meets the cell's own square. Along x and y that is any cell between
        // the ends; across the line, |dy (cx - ax) - dx (cy - ay)| below (|dx| + |dy|) for the
        // first and below half of it for the second (exact, in whole numbers).
        bool alongX = Math.Abs(dx) >= Math.Abs(dy);
        int lowX = Math.Min(ax, ax + dx);
        int highX = Math.Max(ax, ax + dx);
        int lowY = Math.Min(ay, ay + dy);
        int highY = Math.Max(ay, ay + dy);
        int first = alongX ? lowX : lowY;
        int last = alongX ? highX : highY;
        for (int major = first; major <= last; major++)
        {
            // Where the line is across at this column (or row), to within one cell.
            int minorAt = alongX ? ay + ((major - ax) * dy / dx) : ax + ((major - ay) * dx / dy);
            for (int minor = minorAt - 2; minor <= minorAt + 2; minor++)
            {
                int cx = alongX ? major : minor;
                int cy = alongX ? minor : major;
                if (cx < lowX || cx > highX || cy < lowY || cy > highY)
                {
                    continue;
                }

                int across = Math.Abs((dy * (cx - ax)) - (dx * (cy - ay)));
                if (across >= reach)
                {
                    continue;
                }

                if (!CanEnter(cx, cy, passMask) || (2 * across < reach && GetSpeedPermille(cx, cy) < slowest))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// True when a unit in cell (<paramref name="x"/>, <paramref name="y"/>) can still walk its way:
    /// its own cell is open to it, and so is every cell within half a cell of each straight stretch,
    /// first to <paramref name="waypoints"/>[<paramref name="next"/>], then from waypoint to waypoint.
    /// </summary>
    /// <param name="x">The unit's column.</param>
    /// <param name="y">The unit's row.</param>
    /// <param name="waypoints">The way, in tiles.</param>
    /// <param name="next">The waypoint the unit is walking to.</param>
    /// <param name="passMask">The players whose gates open for the unit (bit n for player n).</param>
    public bool IsWayOpen(int x, int y, List<FixVector2> waypoints, int next, int passMask = 0)
    {
        if (_gateCount == 0)
        {
            passMask = 0;
        }

        int ax = WrapX(x);
        int ay = WrapY(y);
        if (!CanEnter(ax, ay, passMask))
        {
            return false;
        }

        for (int i = next; i < waypoints.Count; i++)
        {
            int bx = WrapX(waypoints[i].X.FloorToInt());
            int by = WrapY(waypoints[i].Y.FloorToInt());
            if (!IsOpenLine(ax, ay, StepX(ax, bx), StepY(ay, by), 0, passMask))
            {
                return false;
            }

            ax = bx;
            ay = by;
        }

        return true;
    }

    private int Heuristic(int x, int y, int goalX, int goalY) => Octile(Math.Abs(StepX(goalX, x)), Math.Abs(StepY(goalY, y)));

    /// <summary>The cost of the shortest way over open level ground across dx columns and dy rows.</summary>
    private static int Octile(int dx, int dy) => (StraightCost * Math.Max(dx, dy)) + ((DiagonalCost - StraightCost) * Math.Min(dx, dy));

    /// <summary>A region numbering with some players' gates open, and the next unused number.</summary>
    private sealed class MaskRegions
    {
        public MaskRegions(int[] labels, int next)
        {
            Labels = labels;
            Next = next;
        }

        public int[] Labels { get; }

        public int Next { get; set; }
    }
}
