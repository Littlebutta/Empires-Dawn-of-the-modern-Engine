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
        _alive[unit] && _speedPerTick[unit] > Fix64.Zero && !_buildingTypes.ContainsKey(_typeId[unit]) && !_packed.Contains(unit) && !IsAircraft(unit) && !_missileTargets.ContainsKey(unit) && !_landedAt.ContainsKey(unit);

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
    private void SeparateUnits()
    {
        var cells = new Dictionary<(int X, int Y), List<int>>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!TakesRoom(unit))
            {
                continue;
            }

            (int, int) cell = (_x[unit].FloorToInt(), _y[unit].FloorToInt());
            if (!cells.TryGetValue(cell, out List<int>? list))
            {
                list = new List<int>();
                cells[cell] = list;
            }

            list.Add(unit);
        }

        ShoulderAsideForRollingBuildings();
        if (cells.Count == 0)
        {
            return;
        }

        var pushX = new Dictionary<int, Fix64>();
        var pushY = new Dictionary<int, Fix64>();
        void Push(int unit, Fix64 x, Fix64 y)
        {
            pushX[unit] = pushX.GetValueOrDefault(unit) + x;
            pushY[unit] = pushY.GetValueOrDefault(unit) + y;
        }

        Fix64 half = Fix64.FromRatio(1, 2);
        for (int a = 0; a < _alive.Count; a++)
        {
            if (!TakesRoom(a))
            {
                continue;
            }

            int cellX = _x[a].FloorToInt();
            int cellY = _y[a].FloorToInt();
            Fix64 radiusA = GetUnitRadius(a);
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!cells.TryGetValue((Grid.WrapX(cellX + dx), Grid.WrapY(cellY + dy)), out List<int>? near))
                    {
                        continue;
                    }

                    foreach (int b in near)
                    {
                        if (b <= a)
                        {
                            continue;
                        }

                        Fix64 reach = radiusA + GetUnitRadius(b);
                        Fix64 offX = DeltaX(_x[a], _x[b]);
                        Fix64 offY = DeltaY(_y[a], _y[b]);
                        bool walkingA = IsWalking(a);
                        bool walkingB = IsWalking(b);

                        // Two walkers that meet head on each step to their own right a little
                        // before they touch, so they pass instead of pushing against each other.
                        Fix64 sightReach = reach * Fix64.FromInt(2);
                        if (walkingA && walkingB && Fix64.Abs(offX) < sightReach && Fix64.Abs(offY) < sightReach
                            && TryHeading(a, out FixVector2 headA) && TryHeading(b, out FixVector2 headB)
                            && (headA.X * headB.X) + (headA.Y * headB.Y) < -Fix64.FromRatio(1, 2)
                            && (headA.X * offX) + (headA.Y * offY) > Fix64.Zero
                            && new FixVector2(offX, offY).Length < sightReach)
                        {
                            Push(a, headA.Y * SidestepPerTick, -headA.X * SidestepPerTick);
                            Push(b, headB.Y * SidestepPerTick, -headB.X * SidestepPerTick);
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
                        if (distance <= Fix64.FromRatio(1, 1000))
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

                        Fix64 overlap = Fix64.Min(reach - distance, MaxPushPerTick * Fix64.FromInt(2));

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
        foreach ((int unit, Fix64 x) in new SortedDictionary<int, Fix64>(pushX))
        {
            Fix64 moveX = Fix64.Max(-MaxPushPerTick, Fix64.Min(MaxPushPerTick, x));
            Fix64 moveY = Fix64.Max(-MaxPushPerTick, Fix64.Min(MaxPushPerTick, pushY[unit]));
            if (TryHeading(unit, out FixVector2 heading))
            {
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
