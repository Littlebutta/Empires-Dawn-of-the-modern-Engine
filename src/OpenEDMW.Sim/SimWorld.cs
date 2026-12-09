namespace OpenEDMW.Sim;

/// <summary>
/// The game state and the rules that advance it. It runs at a fixed 20 ticks per second, uses
/// only fixed-point maths and changes only through <see cref="PlayerCommand"/>s, so two computers
/// given the same commands stay in exactly the same state.
/// </summary>
public sealed class SimWorld
{
    /// <summary>Simulation steps per second.</summary>
    public const int TicksPerSecond = 20;

    private const int TargetSearchRadius = 12;

    private readonly List<bool> _alive = new();
    private readonly List<int> _owner = new();
    private readonly List<int> _typeId = new();
    private readonly List<Fix64> _x = new();
    private readonly List<Fix64> _y = new();
    private readonly List<Fix64> _facingX = new();
    private readonly List<Fix64> _facingY = new();
    private readonly List<Fix64> _speedPerTick = new();
    private readonly List<List<FixVector2>> _waypoints = new();
    private readonly List<int> _waypointIndex = new();
    private readonly List<(PlayerCommand Command, long Sequence)> _pending = new();
    private long _nextSequence;

    /// <summary>Creates an empty world on a map.</summary>
    public SimWorld(NavGrid grid)
    {
        Grid = grid;
    }

    /// <summary>The walkable cells of the map.</summary>
    public NavGrid Grid { get; }

    /// <summary>Number of ticks simulated so far.</summary>
    public int Tick { get; private set; }

    /// <summary>Number of unit slots, including dead units. Unit ids run from 0 to this minus 1.</summary>
    public int UnitCount => _alive.Count;

    /// <summary>Adds a unit and returns its id.</summary>
    /// <param name="owner">Owning player.</param>
    /// <param name="typeId">Object type from the game's object table.</param>
    /// <param name="position">Starting point in tiles.</param>
    /// <param name="speedPerSecond">Walking speed in tiles per second; 0 for things that never move.</param>
    public int SpawnUnit(int owner, int typeId, FixVector2 position, Fix64 speedPerSecond)
    {
        _alive.Add(true);
        _owner.Add(owner);
        _typeId.Add(typeId);
        _x.Add(position.X);
        _y.Add(position.Y);
        _facingX.Add(Fix64.Zero);
        _facingY.Add(Fix64.One);
        _speedPerTick.Add(Fix64.Max(Fix64.Zero, speedPerSecond) / Fix64.FromInt(TicksPerSecond));
        _waypoints.Add(new List<FixVector2>());
        _waypointIndex.Add(0);
        return _alive.Count - 1;
    }

    /// <summary>True when the unit exists and has not been removed.</summary>
    public bool IsAlive(int unitId) => (uint)unitId < (uint)_alive.Count && _alive[unitId];

    /// <summary>The player who owns a unit.</summary>
    public int GetOwner(int unitId) => _owner[unitId];

    /// <summary>The object type of a unit.</summary>
    public int GetTypeId(int unitId) => _typeId[unitId];

    /// <summary>Where a unit is, in tiles.</summary>
    public FixVector2 GetPosition(int unitId) => new(_x[unitId], _y[unitId]);

    /// <summary>The direction a unit last moved in (not normalized to any particular length).</summary>
    public FixVector2 GetFacing(int unitId) => new(_facingX[unitId], _facingY[unitId]);

    /// <summary>True while a unit still has somewhere to walk to.</summary>
    public bool IsMoving(int unitId) => _waypointIndex[unitId] < _waypoints[unitId].Count;

    /// <summary>
    /// Queues a command. Commands for the same tick run ordered by player, then by the order
    /// they were queued in. A command for a tick that has already passed is rejected.
    /// </summary>
    public bool Enqueue(PlayerCommand command)
    {
        if (command.ExecuteTick < Tick)
        {
            return false;
        }

        _pending.Add((command, _nextSequence++));
        return true;
    }

    /// <summary>Advances the game by one tick.</summary>
    public void Step()
    {
        RunCommands();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit])
            {
                MoveUnit(unit);
            }
        }

        Tick++;
    }

    /// <summary>
    /// A hash of the whole game state. Two computers compare it to notice at once when their
    /// games have drifted apart.
    /// </summary>
    public ulong ComputeChecksum()
    {
        const ulong Prime = 1099511628211UL;
        ulong hash = 14695981039346656037UL;

        void Mix(long value)
        {
            for (int shift = 0; shift < 64; shift += 8)
            {
                hash ^= (byte)(value >> shift);
                hash *= Prime;
            }
        }

        Mix(Tick);
        Mix(_alive.Count);
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            Mix(_alive[unit] ? 1 : 0);
            Mix(_owner[unit]);
            Mix(_typeId[unit]);
            Mix(_x[unit].Raw);
            Mix(_y[unit].Raw);
            Mix(_facingX[unit].Raw);
            Mix(_facingY[unit].Raw);
            Mix(_speedPerTick[unit].Raw);
            Mix(_waypointIndex[unit]);
            Mix(_waypoints[unit].Count);
            foreach (FixVector2 point in _waypoints[unit])
            {
                Mix(point.X.Raw);
                Mix(point.Y.Raw);
            }
        }

        return hash;
    }

    private void RunCommands()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var due = new List<(PlayerCommand Command, long Sequence)>();
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Command.ExecuteTick <= Tick)
            {
                due.Add(_pending[i]);
                _pending.RemoveAt(i);
            }
        }

        due.Sort((a, b) =>
        {
            int byPlayer = a.Command.PlayerId.CompareTo(b.Command.PlayerId);
            return byPlayer != 0 ? byPlayer : a.Sequence.CompareTo(b.Sequence);
        });

        foreach ((PlayerCommand command, _) in due)
        {
            switch (command.Type)
            {
                case CommandType.Move:
                    RunMove(command);
                    break;
                case CommandType.Stop:
                    foreach (int unit in command.UnitIds)
                    {
                        if (IsAlive(unit) && _owner[unit] == command.PlayerId)
                        {
                            _waypoints[unit].Clear();
                            _waypointIndex[unit] = 0;
                        }
                    }

                    break;
            }
        }
    }

    private void RunMove(PlayerCommand command)
    {
        int targetX = command.Target.X.FloorToInt();
        int targetY = command.Target.Y.FloorToInt();
        var taken = new HashSet<(int, int)>();
        bool first = true;
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || _speedPerTick[unit] <= Fix64.Zero)
            {
                continue;
            }

            // Each unit of a group gets its own cell near the target, so they do not pile up.
            if (!TryFindFreeCell(targetX, targetY, taken, out int goalX, out int goalY))
            {
                continue;
            }

            int startX = _x[unit].FloorToInt();
            int startY = _y[unit].FloorToInt();
            var waypoints = new List<FixVector2>();
            if (!Grid.IsWalkable(startX, startY))
            {
                if (!Grid.TryFindNearestWalkable(startX, startY, TargetSearchRadius, out startX, out startY))
                {
                    continue;
                }

                waypoints.Add(NavGrid.CellCenter(startX, startY));
            }

            List<(int X, int Y)>? path = Grid.FindPath(startX, startY, goalX, goalY);
            if (path is null)
            {
                continue;
            }

            taken.Add((goalX, goalY));
            foreach ((int x, int y) in path)
            {
                waypoints.Add(NavGrid.CellCenter(x, y));
            }

            // The first unit walks to the exact point that was clicked when that point is reachable.
            if (first && goalX == targetX && goalY == targetY)
            {
                if (waypoints.Count > 0 && path.Count > 0)
                {
                    waypoints[^1] = command.Target;
                }
                else
                {
                    waypoints.Add(command.Target);
                }
            }

            first = false;
            _waypoints[unit] = waypoints;
            _waypointIndex[unit] = 0;
        }
    }

    private bool TryFindFreeCell(int x, int y, HashSet<(int, int)> taken, out int foundX, out int foundY)
    {
        for (int radius = 0; radius <= TargetSearchRadius; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == radius
                        && Grid.IsWalkable(x + dx, y + dy)
                        && !taken.Contains((x + dx, y + dy)))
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

    private void MoveUnit(int unit)
    {
        List<FixVector2> waypoints = _waypoints[unit];
        if (_waypointIndex[unit] >= waypoints.Count)
        {
            return;
        }

        // Slopes slow a unit down; the ground under it at the start of the tick decides by how much.
        int groundSpeed = Grid.GetSpeedPermille(_x[unit].FloorToInt(), _y[unit].FloorToInt());
        Fix64 remaining = _speedPerTick[unit] * Fix64.FromRatio(groundSpeed, NavGrid.FullSpeed);
        while (remaining > Fix64.Zero && _waypointIndex[unit] < waypoints.Count)
        {
            FixVector2 target = waypoints[_waypointIndex[unit]];
            var delta = new FixVector2(target.X - _x[unit], target.Y - _y[unit]);
            Fix64 distance = delta.Length;
            if (distance > Fix64.Zero)
            {
                _facingX[unit] = delta.X;
                _facingY[unit] = delta.Y;
            }

            if (distance <= remaining)
            {
                _x[unit] = target.X;
                _y[unit] = target.Y;
                remaining -= distance;
                _waypointIndex[unit]++;
            }
            else
            {
                Fix64 share = remaining / distance;
                _x[unit] += delta.X * share;
                _y[unit] += delta.Y * share;
                remaining = Fix64.Zero;
            }
        }

        if (_waypointIndex[unit] >= waypoints.Count && waypoints.Count > 0)
        {
            waypoints.Clear();
            _waypointIndex[unit] = 0;
        }
    }
}
