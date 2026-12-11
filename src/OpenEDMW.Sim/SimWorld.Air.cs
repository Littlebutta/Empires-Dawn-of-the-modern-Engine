namespace OpenEDMW.Sim;

/// <summary>
/// Aircraft: they fly straight over anything, never stand still in the air (an idle one circles
/// where it was left), and burn fuel while aloft. Low on fuel, one flies back to the nearest
/// airport of its owner, lands and fills up; with no airport to reach it falls from the sky when
/// the tank runs dry. Aircraft made at an airport wait on it until they are sent somewhere.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Seconds it takes to fill an empty tank on the ground (my guess; the tables do not say).</summary>
    public const int RefuelSeconds = 15;

    /// <summary>Spare seconds of fuel kept for the way home.</summary>
    private const int FuelMarginTicks = 6 * TicksPerSecond;

    /// <summary>Radius of the circle an idle aircraft flies, in tiles.</summary>
    private static readonly Fix64 CircleRadius = Fix64.FromInt(2);

    private static readonly Fix64 LandingReach = Fix64.FromRatio(3, 2);

    private readonly SortedDictionary<int, int> _aircraftFuel = new();
    private readonly SortedSet<int> _airbaseTypes = new();
    private readonly SortedDictionary<int, int> _fuelLeft = new();
    private readonly SortedDictionary<int, int> _landedAt = new();
    private readonly SortedSet<int> _flyingHome = new();
    private readonly SortedDictionary<int, (Fix64 X, Fix64 Y, int Step)> _circling = new();

    /// <summary>A unit type flies; <paramref name="fuelSeconds"/> is how long it stays up (0 for as long as it likes: kites, balloons).</summary>
    public void DefineAircraft(int typeId, int fuelSeconds) => _aircraftFuel[typeId] = Math.Max(0, fuelSeconds);

    /// <summary>A building type where aircraft land and fill up (airports, carriers).</summary>
    public void DefineAirbase(int typeId) => _airbaseTypes.Add(typeId);

    /// <summary>True for a unit of a flying type.</summary>
    public bool IsAircraft(int unitId) => unitId >= 0 && unitId < _typeId.Count && _aircraftFuel.ContainsKey(_typeId[unitId]);

    /// <summary>True while an aircraft is in the air.</summary>
    public bool IsFlying(int unitId) => IsAircraft(unitId) && !_landedAt.ContainsKey(unitId);

    /// <summary>The airport an aircraft stands on, or -1 while it flies.</summary>
    public int GetLandedAt(int unitId) => _landedAt.TryGetValue(unitId, out int airbase) ? airbase : -1;

    /// <summary>Fuel left in thousandths of a full tank; 1000 for aircraft that need none, 0 for other units.</summary>
    public int GetFuelPermille(int unitId)
    {
        if (!IsAircraft(unitId))
        {
            return 0;
        }

        int full = FullTank(unitId);
        return full <= 0 ? 1000 : (int)(_fuelLeft.GetValueOrDefault(unitId, full) * 1000L / full);
    }

    private int FullTank(int unit) => _aircraftFuel[_typeId[unit]] * TicksPerSecond;

    /// <summary>A new aircraft from an airport waits on it; from anywhere else it starts in the air.</summary>
    private void OnAircraftMade(int unit, int maker)
    {
        if (!IsAircraft(unit))
        {
            return;
        }

        _fuelLeft[unit] = FullTank(unit);
        if (maker >= 0 && _airbaseTypes.Contains(_typeId[maker]))
        {
            _landedAt[unit] = maker;
            _x[unit] = _x[maker];
            _y[unit] = _y[maker];
        }
    }

    /// <summary>The flight of one aircraft for one tick: take off when sent, burn fuel, go home, land, circle.</summary>
    private void StepAircraft()
    {
        if (_aircraftFuel.Count == 0)
        {
            return;
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || !IsAircraft(unit))
            {
                continue;
            }

            int full = FullTank(unit);
            if (!_fuelLeft.ContainsKey(unit))
            {
                _fuelLeft[unit] = full;
            }

            if (_landedAt.TryGetValue(unit, out int airbase))
            {
                if (!_alive[airbase] || IsMoving(unit) || _target[unit] >= 0)
                {
                    // Sent somewhere, or the airport is gone: up it goes.
                    _landedAt.Remove(unit);
                    _circling.Remove(unit);
                }
                else
                {
                    _fuelLeft[unit] = Math.Min(full, _fuelLeft[unit] + Math.Max(1, full / (RefuelSeconds * TicksPerSecond)));
                    _x[unit] = _x[airbase];
                    _y[unit] = _y[airbase];
                    continue;
                }
            }

            if (full > 0)
            {
                _fuelLeft[unit]--;
                if (_fuelLeft[unit] <= 0)
                {
                    // Out of fuel in the air: it crashes.
                    _hitter = -1;
                    Damage(unit, _hitPoints[unit]);
                    continue;
                }

                if (FlyHomeIfLow(unit))
                {
                    continue;
                }
            }

            if (!IsMoving(unit) && _target[unit] < 0)
            {
                CircleOn(unit);
            }
        }
    }

    /// <summary>Turns an aircraft for home when it has just enough fuel to get there, and lands it on arrival. True while it heads home.</summary>
    private bool FlyHomeIfLow(int unit)
    {
        int home = NearestAirbase(unit, out Fix64 distance);
        if (_flyingHome.Contains(unit))
        {
            if (home < 0)
            {
                // Nowhere left to land: it flies on until the tank is empty.
                _flyingHome.Remove(unit);
                return false;
            }

            if (distance <= LandingReach)
            {
                _flyingHome.Remove(unit);
                _landedAt[unit] = home;
                _circling.Remove(unit);
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _target[unit] = -1;
                return true;
            }

            FlyStraightTo(unit, _x[home], _y[home]);
            return true;
        }

        if (home < 0 || _speedPerTick[unit] <= Fix64.Zero)
        {
            return false;
        }

        int ticksHome = (distance / _speedPerTick[unit]).FloorToInt() + FuelMarginTicks;
        if (_fuelLeft[unit] > ticksHome)
        {
            return false;
        }

        _flyingHome.Add(unit);
        _target[unit] = -1;
        _circling.Remove(unit);
        FlyStraightTo(unit, _x[home], _y[home]);
        return true;
    }

    /// <summary>The nearest finished airport of the aircraft's owner; -1 when there is none.</summary>
    private int NearestAirbase(int unit, out Fix64 distance)
    {
        distance = Fix64.Zero;
        int found = -1;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || _owner[other] != _owner[unit] || _buildLeft[other] > 0 || !_airbaseTypes.Contains(_typeId[other]))
            {
                continue;
            }

            Fix64 length = new FixVector2(DeltaX(_x[unit], _x[other]), DeltaY(_y[unit], _y[other])).Length;
            if (found < 0 || length < distance)
            {
                distance = length;
                found = other;
            }
        }

        return found;
    }

    /// <summary>An idle aircraft flies a circle around the spot where it was left.</summary>
    private void CircleOn(int unit)
    {
        if (!_circling.TryGetValue(unit, out (Fix64 X, Fix64 Y, int Step) circle))
        {
            circle = (_x[unit], _y[unit], 0);
        }

        // Eight points around the circle, a quarter turn at a time feels like a lazy loop.
        int step = (circle.Step + 1) % 8;
        Fix64 diagonal = CircleRadius * Fix64.FromRatio(707, 1000);
        (Fix64 dx, Fix64 dy) = step switch
        {
            0 => (CircleRadius, Fix64.Zero),
            1 => (diagonal, diagonal),
            2 => (Fix64.Zero, CircleRadius),
            3 => (-diagonal, diagonal),
            4 => (-CircleRadius, Fix64.Zero),
            5 => (-diagonal, -diagonal),
            6 => (Fix64.Zero, -CircleRadius),
            _ => (diagonal, -diagonal),
        };
        _circling[unit] = (circle.X, circle.Y, step);
        Fix64 x = Wraps ? WrapX(circle.X + dx) : Clamp(circle.X + dx, Fix64.Zero, Fix64.FromInt(Grid.Width) - Fix64.FromRatio(1, 100));
        Fix64 y = Wraps ? WrapY(circle.Y + dy) : Clamp(circle.Y + dy, Fix64.Zero, Fix64.FromInt(Grid.Height) - Fix64.FromRatio(1, 100));
        _waypoints[unit].Clear();
        _waypoints[unit].Add(new FixVector2(x, y));
        _waypointIndex[unit] = 0;
    }

    private static Fix64 Clamp(Fix64 value, Fix64 low, Fix64 high) => Fix64.Max(low, Fix64.Min(high, value));

    /// <summary>Sends an aircraft in a straight line, over water, cliffs and woods alike.</summary>
    private void FlyStraightTo(int unit, Fix64 x, Fix64 y)
    {
        _waypoints[unit].Clear();
        _waypoints[unit].Add(Wraps ? WrapPoint(new FixVector2(x, y)) : new FixVector2(
            Clamp(x, Fix64.Zero, Fix64.FromInt(Grid.Width) - Fix64.FromRatio(1, 100)),
            Clamp(y, Fix64.Zero, Fix64.FromInt(Grid.Height) - Fix64.FromRatio(1, 100))));
        _waypointIndex[unit] = 0;
    }

    private void MixAirState(Action<long> mix)
    {
        foreach ((int unit, int fuel) in _fuelLeft)
        {
            mix(unit);
            mix(fuel);
        }

        foreach ((int unit, int airbase) in _landedAt)
        {
            mix(unit);
            mix(airbase);
        }

        mix(_flyingHome.Count);
    }
}
