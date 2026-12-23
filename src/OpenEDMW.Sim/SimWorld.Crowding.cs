namespace OpenEDMW.Sim;

/// <summary>
/// Units take up room: after everyone has moved, units that overlap are pushed apart a little
/// each tick, so a crowd spreads out instead of standing on one spot. A walking unit shoulders
/// standing ones aside; two standing ones each give way by half.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Room a unit takes when its type has none of its own: a person's, about a third of a tile across.</summary>
    public static readonly Fix64 DefaultUnitRadius = Fix64.FromRatio(15, 100);

    /// <summary>Most a unit is pushed in one tick, so crowds part smoothly.</summary>
    private static readonly Fix64 MaxPushPerTick = Fix64.FromRatio(4, 100);

    private readonly SortedDictionary<int, Fix64> _typeRadius = new();

    /// <summary>The room a unit type takes, as a radius in tiles (the game's object table gives its ground size).</summary>
    public void DefineUnitRadius(int typeId, Fix64 radius)
    {
        if (radius > Fix64.Zero)
        {
            _typeRadius[typeId] = radius;
        }
    }

    /// <summary>The room a unit takes, as a radius in tiles.</summary>
    public Fix64 GetUnitRadius(int unitId) =>
        _typeRadius.TryGetValue(_typeId[unitId], out Fix64 radius) ? radius : DefaultUnitRadius;

    private bool TakesRoom(int unit) =>
        _alive[unit] && _speedPerTick[unit] > Fix64.Zero && !IsBuildingType(_typeId[unit]) && !_packed.Contains(unit) && !IsAircraft(unit) && !_missileTargets.ContainsKey(unit) && !_landedAt.ContainsKey(unit);

    private bool IsWalking(int unit) => _waypointIndex[unit] < _waypoints[unit].Count;

    /// <summary>How far a walker steps aside in one tick when it meets another head on, in tiles.</summary>
    private static readonly Fix64 SidestepPerTick = Fix64.FromRatio(3, 100);

    /// <summary>The direction a walker is heading in (toward its next waypoint), one tile long; false when it is on it.</summary>
    private bool TryHeading(int unit, out FixVector2 heading)
    {
        heading = default;
        if (!IsWalking(unit))
        {
            return false;
        }

        FixVector2 next = _waypoints[unit][_waypointIndex[unit]];
        Fix64 dx = DeltaX(_x[unit], next.X);
        Fix64 dy = DeltaY(_y[unit], next.Y);
        Fix64 length = new FixVector2(dx, dy).Length;
        if (length <= Fix64.FromRatio(1, 100))
        {
            return false;
        }

        heading = new FixVector2(dx / length, dy / length);
        return true;
    }

    /// <summary>Pushes overlapping units apart; cells of the walk grid sort them, so only neighbours are compared.</summary>
    /// <remarks>
    /// The tables below are kept from tick to tick (one new dictionary, list and sorted copy a tick
    /// cost a third of the step with 800 units). Pushes are sums of whole fixed-point numbers, so
    /// the order the pairs are met in does not change them: every pair is still met once.
    /// </remarks>
    private void SeparateUnits()
    {
        int count = _alive.Count;
        if (_crowdNext.Length < count)
        {
            int size = Math.Max(count, _crowdNext.Length * 2);
            Array.Resize(ref _crowdNext, size);
            Array.Resize(ref _crowdRoom, size);
            Array.Resize(ref _crowdRadius, size);
            Array.Resize(ref _crowdHeading, size);
            Array.Resize(ref _crowdHeads, size);
            Array.Resize(ref _pushX, size);
            Array.Resize(ref _pushY, size);
            Array.Resize(ref _pushed, size);
        }

        int width = Grid.Width;
        int height = Grid.Height;
        if (_crowdCells.Length != width * height)
        {
            _crowdCells = new int[width * height];
            Array.Fill(_crowdCells, -1);
            _crowdCellsUsed.Clear();
        }

        foreach (int used in _crowdCellsUsed)
        {
            _crowdCells[used] = -1;
        }

        _crowdCellsUsed.Clear();
        foreach (List<int> list in _crowdOutside.Values)
        {
            list.Clear();
        }

        bool anyRoom = false;
        bool outside = false;
        for (int unit = 0; unit < count; unit++)
        {
            bool room = TakesRoom(unit);
            _crowdRoom[unit] = room;
            if (!room)
            {
                continue;
            }

            anyRoom = true;
            int x = _x[unit].FloorToInt();
            int y = _y[unit].FloorToInt();
            if ((uint)x < (uint)width && (uint)y < (uint)height)
            {
                int cell = (y * width) + x;
                if (_crowdCells[cell] < 0)
                {
                    _crowdCellsUsed.Add(cell);
                }

                _crowdNext[unit] = _crowdCells[cell];
                _crowdCells[cell] = unit;
            }
            else
            {
                // Off the grid (only on a map that does not wrap): kept apart by cell as well.
                outside = true;
                if (!_crowdOutside.TryGetValue((x, y), out List<int>? list))
                {
                    list = new List<int>();
                    _crowdOutside[(x, y)] = list;
                }

                list.Add(unit);
            }
        }

        ShoulderAsideForRollingBuildings();
        if (!anyRoom)
        {
            return;
        }

        // Each unit's room and heading, once a tick (they were looked up again for every pair).
        for (int unit = 0; unit < count; unit++)
        {
            if (_crowdRoom[unit])
            {
                _crowdRadius[unit] = GetUnitRadius(unit);
                _crowdHeads[unit] = TryHeading(unit, out _crowdHeading[unit]);
            }
        }

        void Push(int unit, Fix64 x, Fix64 y)
        {
            if (!_pushed[unit])
            {
                _pushed[unit] = true;
                _pushX[unit] = Fix64.Zero;
                _pushY[unit] = Fix64.Zero;
            }

            _pushX[unit] += x;
            _pushY[unit] += y;
        }

        Fix64 half = Fix64.FromRatio(1, 2);
        Fix64 headOn = -Fix64.FromRatio(1, 2);
        Fix64 samePlace = Fix64.FromRatio(1, 1000);
        Fix64 mostOverlap = MaxPushPerTick * Fix64.FromInt(2);
        Fix64 two = Fix64.FromInt(2);
        for (int a = 0; a < count; a++)
        {
            if (!_crowdRoom[a])
            {
                continue;
            }

            int cellX = _x[a].FloorToInt();
            int cellY = _y[a].FloorToInt();
            Fix64 radiusA = _crowdRadius[a];
            bool walkingA = IsWalking(a);
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nearX = Grid.WrapX(cellX + dx);
                    int nearY = Grid.WrapY(cellY + dy);
                    int b;
                    List<int>? offGrid = null;
                    int offIndex = 0;
                    if ((uint)nearX < (uint)width && (uint)nearY < (uint)height)
                    {
                        b = _crowdCells[(nearY * width) + nearX];
                    }
                    else if (outside && _crowdOutside.TryGetValue((nearX, nearY), out offGrid) && offGrid.Count > 0)
                    {
                        b = offGrid[0];
                    }
                    else
                    {
                        continue;
                    }

                    for (; b >= 0; b = offGrid is null ? _crowdNext[b] : ++offIndex < offGrid.Count ? offGrid[offIndex] : -1)
                    {
                        if (b <= a)
                        {
                            continue;
                        }

                        Fix64 reach = radiusA + _crowdRadius[b];
                        Fix64 offX = DeltaX(_x[a], _x[b]);
                        Fix64 offY = DeltaY(_y[a], _y[b]);
                        bool walkingB = IsWalking(b);

                        // Two walkers that meet head on each step to their own right a little
                        // before they touch, so they pass instead of pushing against each other.
                        Fix64 sightReach = reach * two;
                        if (walkingA && walkingB && Fix64.Abs(offX) < sightReach && Fix64.Abs(offY) < sightReach
                            && _crowdHeads[a] && _crowdHeads[b])
                        {
                            FixVector2 headA = _crowdHeading[a];
                            FixVector2 headB = _crowdHeading[b];
                            if ((headA.X * headB.X) + (headA.Y * headB.Y) < headOn
                                && (headA.X * offX) + (headA.Y * offY) > Fix64.Zero
                                && new FixVector2(offX, offY).Length < sightReach)
                            {
                                Push(a, headA.Y * SidestepPerTick, -headA.X * SidestepPerTick);
                                Push(b, headB.Y * SidestepPerTick, -headB.X * SidestepPerTick);
                            }
                        }

                        if (Fix64.Abs(offX) >= reach || Fix64.Abs(offY) >= reach)
                        {
                            continue;
                        }

                        Fix64 distance = new FixVector2(offX, offY).Length;
                        if (distance >= reach)
                        {
                            continue;
                        }

                        Fix64 dirX;
                        Fix64 dirY;
                        if (distance <= samePlace)
                        {
                            // On the very same spot: a direction from the pair's numbers, the same everywhere.
                            int turn = ((a * 7) + (b * 13)) % 8;
                            dirX = Fix64.FromInt(turn is 0 or 1 or 7 ? 1 : turn is 3 or 4 or 5 ? -1 : 0);
                            dirY = Fix64.FromInt(turn is 1 or 2 or 3 ? 1 : turn is 5 or 6 or 7 ? -1 : 0);
                            distance = Fix64.Zero;
                        }
                        else
                        {
                            dirX = offX / distance;
                            dirY = offY / distance;
                        }

                        Fix64 overlap = Fix64.Min(reach - distance, mostOverlap);

                        // A walker shoulders a stander aside; otherwise both give way by half.
                        Fix64 shareA = walkingA && !walkingB ? Fix64.Zero : !walkingA && walkingB ? Fix64.One : half;
                        Fix64 shareB = Fix64.One - shareA;
                        Push(a, -dirX * overlap * shareA, -dirY * overlap * shareA);
                        Push(b, dirX * overlap * shareB, dirY * overlap * shareB);
                    }
                }
            }
        }

        // Applied in unit order, never onto ground the unit cannot stand on.
        for (int unit = 0; unit < count; unit++)
        {
            if (!_pushed[unit])
            {
                continue;
            }

            _pushed[unit] = false;
            Fix64 moveX = Fix64.Max(-MaxPushPerTick, Fix64.Min(MaxPushPerTick, _pushX[unit]));
            Fix64 moveY = Fix64.Max(-MaxPushPerTick, Fix64.Min(MaxPushPerTick, _pushY[unit]));

            // Only units that take room are pushed, and none of them has moved since its heading
            // was worked out above.
            if (_crowdHeads[unit])
            {
                FixVector2 heading = _crowdHeading[unit];
                // A walker is never pushed back by more than half its own step: in a crowd it
                // still gets on (more slowly) instead of standing locked against those coming the
                // other way, as citizens between a mine and the town centre did.
                Fix64 back = -((moveX * heading.X) + (moveY * heading.Y));
                Fix64 most = StepOf(unit) * CrowdHoldBack;
                if (back > most)
                {
                    moveX += heading.X * (back - most);
                    moveY += heading.Y * (back - most);
                }
            }

            Fix64 newX = _x[unit] + moveX;
            Fix64 newY = _y[unit] + moveY;
            NavGrid grid = GridOf(unit);
            if (!grid.IsWalkable(newX.FloorToInt(), newY.FloorToInt()))
            {
                // Against a wall or a building: slide along it with the part of the push that fits.
                if (grid.IsWalkable(newX.FloorToInt(), _y[unit].FloorToInt()))
                {
                    newY = _y[unit];
                }
                else if (grid.IsWalkable(_x[unit].FloorToInt(), newY.FloorToInt()))
                {
                    newX = _x[unit];
                }
                else
                {
                    continue;
                }
            }

            _x[unit] = newX;
            _y[unit] = newY;
            WrapUnit(unit);
        }
    }

    // Crowding tables kept from tick to tick (see SeparateUnits); none of them is game state.
    private int[] _crowdCells = Array.Empty<int>();
    private readonly List<int> _crowdCellsUsed = new();
    private readonly Dictionary<(int X, int Y), List<int>> _crowdOutside = new();
    private int[] _crowdNext = Array.Empty<int>();
    private bool[] _crowdRoom = Array.Empty<bool>();
    private Fix64[] _crowdRadius = Array.Empty<Fix64>();
    private FixVector2[] _crowdHeading = Array.Empty<FixVector2>();
    private bool[] _crowdHeads = Array.Empty<bool>();
    private Fix64[] _pushX = Array.Empty<Fix64>();
    private Fix64[] _pushY = Array.Empty<Fix64>();
    private bool[] _pushed = Array.Empty<bool>();

    /// <summary>The share of its own step a crowd may push a walker back by in one tick.</summary>
    private static readonly Fix64 CrowdHoldBack = Fix64.FromRatio(1, 2);

    /// <summary>
    /// A packed building on the move (China's town centre) is solid like a big unit: the units in
    /// its way are shoved aside, and where one cannot give way the building is held back.
    /// </summary>
    private void ShoulderAsideForRollingBuildings()
    {
        if (_packed.Count == 0)
        {
            return;
        }

        Fix64 shove = MaxPushPerTick * Fix64.FromInt(3);
        foreach (int building in _packed)
        {
            if (!_alive[building])
            {
                continue;
            }

            Fix64 radius = _radius[building];
            for (int unit = 0; unit < _alive.Count; unit++)
            {
                if (unit == building || !TakesRoom(unit))
                {
                    continue;
                }

                Fix64 reach = radius + GetUnitRadius(unit);
                Fix64 offX = DeltaX(_x[building], _x[unit]);
                Fix64 offY = DeltaY(_y[building], _y[unit]);
                if (Fix64.Abs(offX) >= reach || Fix64.Abs(offY) >= reach)
                {
                    continue;
                }

                Fix64 distance = new FixVector2(offX, offY).Length;
                if (distance >= reach)
                {
                    continue;
                }

                FixVector2 away = distance > Fix64.FromRatio(1, 1000)
                    ? new FixVector2(offX / distance, offY / distance)
                    : new FixVector2(Fix64.One, Fix64.Zero);
                Fix64 overlap = Fix64.Min(reach - distance, shove);
                Fix64 newX = _x[unit] + (away.X * overlap);
                Fix64 newY = _y[unit] + (away.Y * overlap);
                if (Grid.IsWalkable(newX.FloorToInt(), newY.FloorToInt()))
                {
                    _x[unit] = newX;
                    _y[unit] = newY;
                }
                else
                {
                    // Pinned against something: the building backs off instead.
                    _x[building] -= away.X * Fix64.Min(overlap, _speedPerTick[building]);
                    _y[building] -= away.Y * Fix64.Min(overlap, _speedPerTick[building]);
                }
            }
        }
    }
}
