namespace OpenEDMW.Sim;

public sealed partial class NavGrid
{
    /// <summary>How near its own goal (beyond the group goal's own distance from it) a unit leaves the group's way.</summary>
    private const int LeaveRouteSlack = 3 * StraightCost;

    /// <summary>
    /// Cells the measuring may look at for each start cell, well under what one search across a
    /// big map looks at (about 4,300 on a 240-cell map): a small group spread far apart could
    /// otherwise measure more than its own searches would have cost.
    /// </summary>
    private const int MeasuredPerStart = 600;

    /// <summary>
    /// How much longer than the shortest way to the group's goal a unit's way may grow while it keeps
    /// to its own line: this share (in percent) of the way gone so far, plus <see cref="LaneAllowance"/>.
    /// </summary>
    private const int LaneDetourPercent = 1;

    /// <summary>What a unit's way may grow by keeping to its own line before it has gone anywhere.</summary>
    private const int LaneAllowance = 2 * StraightCost;

    // Guides given back after an order, kept so the next big group order does not make new
    // map-sized tables (two cover an order of soldiers and ships together).
    private readonly Stack<RouteGuide> _spareGuides = new();

    /// <summary>How a search puts its open list in order, and where it ends.</summary>
    private interface IPathOrder
    {
        /// <summary>
        /// The open-list priority of cell <paramref name="cell"/> at (<paramref name="x"/>, <paramref name="y"/>)
        /// reached at <paramref name="cost"/>; <paramref name="sequence"/> counts the cells queued so far.
        /// </summary>
        long Priority(int cell, int x, int y, int cost, ref uint sequence);

        /// <summary>True when the search has arrived once it takes this cell off the open list.</summary>
        bool Arrived(int cell);
    }

    /// <summary>
    /// The plain order: cost plus the cost of the shortest way over open level ground to the goal,
    /// then first queued first. One long compares exactly as the pair (estimate, order) did.
    /// </summary>
    private readonly struct StraightOrder : IPathOrder
    {
        private readonly NavGrid _grid;
        private readonly int _goalX;
        private readonly int _goalY;
        private readonly int _goal;
        private readonly bool _wraps;

        public StraightOrder(NavGrid grid, int goalX, int goalY)
        {
            _grid = grid;
            _goalX = goalX;
            _goalY = goalY;
            _goal = (goalY * grid.Width) + goalX;
            _wraps = grid.Wraps;
        }

        public long Priority(int cell, int x, int y, int cost, ref uint sequence)
        {
            int estimate = cost + (_wraps ? _grid.Heuristic(x, y, _goalX, _goalY) : Octile(Math.Abs(x - _goalX), Math.Abs(y - _goalY)));
            return ((long)estimate << 32) | sequence++;
        }

        public bool Arrived(int cell) => cell == _goal;
    }

    /// <summary>
    /// The order of a search that joins a <see cref="RouteGuide"/>'s measured ways: cost plus the
    /// larger of the plain estimate to the guide's goal and what the measuring proves, then the
    /// cell furthest along first. It arrives at the first measured cell it takes.
    /// </summary>
    private readonly struct GuidedOrder : IPathOrder
    {
        private readonly RouteGuide _guide;
        private readonly int _goalX;
        private readonly int _goalY;
        private readonly bool _wraps;

        public GuidedOrder(RouteGuide guide)
        {
            _guide = guide;
            _goalX = guide.GoalX;
            _goalY = guide.GoalY;
            _wraps = guide.Grid.Wraps;
        }

        public long Priority(int cell, int x, int y, int cost, ref uint sequence)
        {
            int plain = _wraps ? _guide.Grid.Heuristic(x, y, _goalX, _goalY) : Octile(Math.Abs(x - _goalX), Math.Abs(y - _goalY));
            int estimate = cost + Math.Max(plain, _guide.LeastDistance(cell, x, y));

            // Measured cells have their true distance, so many cells tie (every equally short way
            // has the same total): the one furthest along goes first, so the search walks down
            // one of those ways instead of widening over all of them.
            return ((long)estimate << 32) | (uint)(int.MaxValue - cost);
        }

        public bool Arrived(int cell) => _guide.IsMeasured(cell);
    }

    /// <summary>
    /// Measures, backwards from a group's goal cell, the shortest ways to it from the group's start
    /// cells; <see cref="RouteGuide.FindPath"/> then finds each unit's way by them. Null when the
    /// goal cannot be entered or there are no starts. Give it back with <see cref="ReturnGuide"/>
    /// after the order.
    /// </summary>
    /// <param name="goalX">Goal column.</param>
    /// <param name="goalY">Goal row.</param>
    /// <param name="passMask">The players whose gates open for the group (bit n for player n).</param>
    /// <param name="startCells">Cell indices (y * width + x) of the group's start cells, all in the goal's region.</param>
    internal RouteGuide? MeasureRoutes(int goalX, int goalY, int passMask, IReadOnlyList<int> startCells)
    {
        if (_gateCount == 0)
        {
            passMask = 0;
        }

        goalX = WrapX(goalX);
        goalY = WrapY(goalY);
        if (startCells.Count == 0 || !CanEnter(goalX, goalY, passMask))
        {
            return null;
        }

        RouteGuide guide = _spareGuides.Count > 0 ? _spareGuides.Pop() : new RouteGuide(this);
        guide.Measure(goalX, goalY, passMask, startCells);
        return guide;
    }

    /// <summary>Takes back a guide from <see cref="MeasureRoutes"/> for the next order to reuse.</summary>
    internal void ReturnGuide(RouteGuide guide)
    {
        if (guide.Grid == this && _spareGuides.Count < 2)
        {
            _spareGuides.Push(guide);
        }
    }

    /// <summary>
    /// The shortest ways to one goal cell, measured once for a group of units sent there together.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every unit of a move order used to search its own way. Across a 240-cell map each search
    /// looked at about 4,300 cells for a 200-cell way round lakes and hills, because the plain
    /// estimate (the way over open level ground) knows nothing of them: 105 units spent about
    /// 100 ms. The guide searches once, backwards from the goal (heading for the start cell
    /// furthest from it) until every start cell has its distance, and keeps for every cell it
    /// measured its true distance to the goal and the next cell of a shortest way there: about
    /// 7,800 cells for those 105 units, 3 ms, after which their ways took 1-2 ms together.
    /// </para>
    /// <para>
    /// A unit's way then goes over measured cells from its cell toward the group's goal (from a
    /// cell the measuring did not reach, after a search to the nearest measured cell, which the
    /// measured distances keep short: the cell it takes lies on a shortest way, as the search's
    /// estimates never overstate and never drop by more than a step costs). Each step goes to a
    /// measured neighbour nearer the goal, the one nearest the unit's own line (from its start to
    /// its own goal) of those that keep its way within 1% of the shortest plus two steps.
    /// Following one measured way (each cell's next cell) instead, a group sent across a big map
    /// closed up onto the first stretch its units shared and walked on in single file, where
    /// searching alone it had walked as a band several tiles wide; keeping to their lines it
    /// walks as one body. When a unit's own goal (a free cell near the group's goal) is another
    /// cell, it turns off where its way first comes about as near that as the group's goal is,
    /// by a short plain search, so its way can be a little longer than the shortest to its own
    /// cell (those 105 ways: 1.4% longer in all).
    /// </para>
    /// </remarks>
    internal sealed class RouteGuide
    {
        private readonly int[] _distance;
        private readonly int[] _toward;
        // A cell's entries count only when its stamp equals the current measuring number.
        private readonly int[] _reached;
        private readonly int[] _final;
        private readonly int[] _wanted;
        private readonly PriorityQueue<int, long> _open = new();
        private int _measuring;
        private int _passMask;
        private int[]? _gateOwner;
        private int _goal;
        private int _wantedLeft;

        // The start cell furthest from the goal (plain estimate): the measuring heads for it, so
        // it measures through the group.
        private int _leadX;
        private int _leadY;

        // The measuring's total (distance plus estimate) at the cell it made final last: every
        // cell not measured yet is at least this far along by the measuring's order.
        private int _frontier;

        public RouteGuide(NavGrid grid)
        {
            Grid = grid;
            int cells = grid.Width * grid.Height;
            _distance = new int[cells];
            _toward = new int[cells];
            _reached = new int[cells];
            _final = new int[cells];
            _wanted = new int[cells];
        }

        /// <summary>The grid measured.</summary>
        public NavGrid Grid { get; }

        /// <summary>The group's goal column.</summary>
        public int GoalX { get; private set; }

        /// <summary>The group's goal row.</summary>
        public int GoalY { get; private set; }

        /// <summary>Cells measured (for checks).</summary>
        public int Measured { get; private set; }

        /// <summary>
        /// A way from a start cell to a goal cell near the group's goal, both in the group goal's
        /// region, as <see cref="NavGrid.FindPath(int, int, int, int, int)"/> gives one (start left
        /// out, goal last); null when there is none.
        /// </summary>
        public List<(int X, int Y)>? FindPath(int startX, int startY, int goalX, int goalY)
        {
            NavGrid grid = Grid;
            int passMask = _passMask;
            int width = grid.Width;
            startX = grid.WrapX(startX);
            startY = grid.WrapY(startY);
            goalX = grid.WrapX(goalX);
            goalY = grid.WrapY(goalY);
            int region = grid.GetRegion(GoalX, GoalY, passMask);
            if (!grid.CanEnter(startX, startY, passMask)
                || !grid.CanEnter(goalX, goalY, passMask)
                || grid.GetRegion(startX, startY, passMask) != region
                || grid.GetRegion(goalX, goalY, passMask) != region)
            {
                return null;
            }

            // A unit already about as near its own goal as the group's goal is searches alone.
            int goal = (goalY * width) + goalX;
            int reach = grid.Heuristic(GoalX, GoalY, goalX, goalY) + LeaveRouteSlack;
            if (goal != _goal && grid.Heuristic(startX, startY, goalX, goalY) <= reach)
            {
                return grid.FindPath(startX, startY, goalX, goalY, passMask);
            }

            int start = (startY * width) + startX;
            List<(int X, int Y)>? path = grid.Search(start, passMask, new GuidedOrder(this));
            if (path is null)
            {
                return null;
            }

            // Off toward its own goal where the way first comes about as near it as the group's
            // goal is (at the latest at the group's goal), then a short plain search to it.
            int keep = -1;
            if (goal != _goal)
            {
                for (int i = 0; i < path.Count; i++)
                {
                    if (grid.Heuristic(path[i].X, path[i].Y, goalX, goalY) <= reach)
                    {
                        keep = i + 1;
                        break;
                    }
                }
            }

            if (keep < 0)
            {
                // On over measured cells toward the group's goal, keeping to the unit's own line.
                int lineX = grid.StepX(startX, goalX);
                int lineY = grid.StepY(startY, goalY);
                int cell = path.Count > 0 ? (path[^1].Y * width) + path[^1].X : start;
                int first = _distance[cell];
                int spent = 0;
                while (cell != _goal)
                {
                    cell = NextOnLine(cell, startX, startY, lineX, lineY, first, ref spent);
                    path.Add((cell % width, cell / width));
                    if (goal != _goal && grid.Heuristic(cell % width, cell / width, goalX, goalY) <= reach)
                    {
                        keep = path.Count;
                        break;
                    }
                }
            }

            if (goal == _goal)
            {
                return path;
            }

            if (keep < 0)
            {
                keep = path.Count;
            }

            List<(int X, int Y)>? last = grid.FindPath(path[keep - 1].X, path[keep - 1].Y, goalX, goalY, passMask);
            if (last is null)
            {
                return null;
            }

            path.RemoveRange(keep, path.Count - keep);
            path.AddRange(last);
            return path;
        }

        /// <summary>
        /// The next cell of a unit's way from measured cell <paramref name="cell"/> toward the group's
        /// goal: a measured neighbour nearer the goal, and of those the one nearest the unit's own line
        /// (from its start at (<paramref name="startX"/>, <paramref name="startY"/>) along
        /// (<paramref name="lineX"/>, <paramref name="lineY"/>) to its own goal) that keeps what the
        /// way has grown by, <paramref name="spent"/>, within <see cref="LaneDetourPercent"/> of the
        /// way gone since distance <paramref name="first"/> plus <see cref="LaneAllowance"/>. The cell
        /// the measuring came from is always one of them, so every step gets nearer the goal.
        /// </summary>
        private int NextOnLine(int cell, int startX, int startY, int lineX, int lineY, int first, ref int spent)
        {
            NavGrid grid = Grid;
            int width = grid.Width;
            int height = grid.Height;
            bool wraps = grid.Wraps;
            bool[] walkable = grid._walkable;
            int[]? speed = grid._speed;
            int[]? gateOwner = _gateOwner;
            int passMask = _passMask;
            int cx = cell % width;
            int cy = cell / width;
            int here = _distance[cell];
            int best = _toward[cell];
            long bestOff = OffLine(grid, best % width, best / width, startX, startY, lineX, lineY);
            int bestExtra = 0;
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

                // Measured cells are all ones the group may enter; only nearer ones count.
                int next = (ny * width) + nx;
                if (_final[next] != _measuring || _distance[next] >= here)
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

                // What the way to the group's goal grows by going there instead of the shortest way.
                int stepCost = (diagonal ? DiagonalCost : StraightCost) * FullSpeed / (speed is null ? FullSpeed : speed[next]);
                int extra = _distance[next] + stepCost - here;
                if (extra > 0 && spent + extra > LaneAllowance + ((first - _distance[next]) * LaneDetourPercent / 100))
                {
                    continue;
                }

                long off = OffLine(grid, nx, ny, startX, startY, lineX, lineY);
                if (off < bestOff || (off == bestOff && extra < bestExtra))
                {
                    best = next;
                    bestOff = off;
                    bestExtra = extra;
                }
            }

            spent += bestExtra;
            return best;
        }

        /// <summary>How far a cell is off a unit's line, times the line's length (for comparing cells).</summary>
        private static long OffLine(NavGrid grid, int x, int y, int startX, int startY, int lineX, int lineY) =>
            Math.Abs(((long)lineY * grid.StepX(startX, x)) - ((long)lineX * grid.StepY(startY, y)));

        /// <summary>True once a cell's distance to the goal is measured and final.</summary>
        public bool IsMeasured(int cell) => _final[cell] == _measuring;

        /// <summary>
        /// The least distance from a cell to the goal: exact once measured, otherwise what the
        /// measuring proves (its frontier less the cell's estimate toward the start cell it heads for).
        /// </summary>
        public int LeastDistance(int cell, int x, int y) =>
            _final[cell] == _measuring ? _distance[cell] : Math.Max(0, _frontier - TowardLead(x, y));

        /// <summary>
        /// Measures backwards from the goal until every start cell is final, or until it has
        /// measured <see cref="MeasuredPerStart"/> cells for each start cell.
        /// </summary>
        public void Measure(int goalX, int goalY, int passMask, IReadOnlyList<int> startCells)
        {
            NavGrid grid = Grid;
            if (_measuring == int.MaxValue)
            {
                Array.Clear(_reached);
                Array.Clear(_final);
                Array.Clear(_wanted);
                _measuring = 0;
            }

            _measuring++;
            _passMask = passMask;
            _gateOwner = passMask != 0 ? grid._gateOwner : null;
            GoalX = goalX;
            GoalY = goalY;
            Measured = 0;
            _frontier = 0;

            int width = grid.Width;
            int lead = startCells[0];
            int furthest = -1;
            foreach (int cell in startCells)
            {
                int away = grid.Heuristic(cell % width, cell / width, goalX, goalY);
                if (away > furthest)
                {
                    furthest = away;
                    lead = cell;
                }
            }

            _leadX = lead % width;
            _leadY = lead / width;
            _wantedLeft = 0;
            foreach (int cell in startCells)
            {
                if (_wanted[cell] != _measuring)
                {
                    _wanted[cell] = _measuring;
                    _wantedLeft++;
                }
            }

            _open.Clear();
            _goal = (goalY * width) + goalX;
            _distance[_goal] = 0;
            _toward[_goal] = _goal;
            _reached[_goal] = _measuring;
            _open.Enqueue(_goal, Priority(0, TowardLead(goalX, goalY)));
            int limit = startCells.Count * MeasuredPerStart;
            while (_wantedLeft > 0 && Measured < limit && MeasureOne())
            {
            }
        }

        /// <summary>The measuring's estimate from a cell to the start cell it heads for (the plain one).</summary>
        private int TowardLead(int x, int y) => Grid.Heuristic(x, y, _leadX, _leadY);

        /// <summary>Distance plus estimate in the high half, then the cell furthest from the goal first.</summary>
        private static long Priority(int distance, int estimate) =>
            ((long)(distance + estimate) << 32) | (uint)(int.MaxValue - distance);

        /// <summary>
        /// Makes the nearest waiting cell final and passes its distance on to the cells a unit
        /// could step from into it. False when no cell is left.
        /// </summary>
        private bool MeasureOne()
        {
            NavGrid grid = Grid;
            int width = grid.Width;
            int height = grid.Height;
            bool wraps = grid.Wraps;
            bool[] walkable = grid._walkable;
            int[]? speed = grid._speed;
            int[]? gateOwner = _gateOwner;
            int passMask = _passMask;
            while (_open.TryDequeue(out int current, out long priority))
            {
                if (_final[current] == _measuring)
                {
                    continue;
                }

                _final[current] = _measuring;
                _frontier = (int)(priority >> 32);
                Measured++;
                if (_wanted[current] == _measuring)
                {
                    _wantedLeft--;
                }

                int cx = current % width;
                int cy = current / width;
                int distanceHere = _distance[current];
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
                        // Never across a blocked corner: the same two cells for either way of the step.
                        int side = (cy * width) + nx;
                        int other = (ny * width) + cx;
                        if ((!walkable[side] && (gateOwner is null || !Passes(gateOwner[side], passMask)))
                            || (!walkable[other] && (gateOwner is null || !Passes(gateOwner[other], passMask))))
                        {
                            continue;
                        }
                    }

                    if (_final[next] == _measuring)
                    {
                        continue;
                    }

                    // The step from the neighbour into this cell, costed as the search costs it
                    // (the ground of the cell stepped into counts).
                    int stepCost = (diagonal ? DiagonalCost : StraightCost) * FullSpeed / (speed is null ? FullSpeed : speed[current]);
                    int newDistance = distanceHere + stepCost;
                    if (_reached[next] == _measuring && newDistance >= _distance[next])
                    {
                        continue;
                    }

                    _reached[next] = _measuring;
                    _distance[next] = newDistance;
                    _toward[next] = current;
                    _open.Enqueue(next, Priority(newDistance, TowardLead(nx, ny)));
                }

                return true;
            }

            return false;
        }
    }
}
