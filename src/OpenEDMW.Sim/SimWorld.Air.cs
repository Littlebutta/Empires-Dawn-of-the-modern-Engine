namespace OpenEDMW.Sim;

/// <summary>
/// Aircraft. Planes fly like planes: always forward, turning in banked curves no tighter than
/// <see cref="TurnRadius"/>; an idle one circles where it was left. Balloons and airships (types
/// that need no fuel) fly straight and may hover. Planes burn fuel while aloft; low on fuel one
/// flies back to the nearest airport of its owner with room, lands down the runway and is stored
/// in the hangar, where it is hidden, cannot be hurt, and is refuelled and repaired, but dies with
/// the hangar. One aircraft at a time uses an airport's runway, landing or taking off; the others
/// wait their turn, circling or in the hangar. A plane that came home for fuel goes back out to
/// where it was (or to the airport's rally point) once it is full, unless the airport keeps it.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Seconds it takes to fill an empty tank on the ground (my guess; the tables do not say).</summary>
    public const int RefuelSeconds = 15;

    /// <summary>Planes an airport's hangar holds (the game's manual: up to 15 per airport).</summary>
    public const int HangarCapacity = 15;

    /// <summary>
    /// Ticks a plane takes to roll the length of the runway, lift off near its far end and climb
    /// away past it (my guess; Devin: use the whole runway, they lifted off far too soon).
    /// </summary>
    public const int TakeOffTicks = 4 * TicksPerSecond;

    /// <summary>
    /// The share of a take-off at which the wheels leave the ground: by then the plane has rolled
    /// <see cref="TakeOffReach"/> x 0.75^2 = 84% of the runway (the view climbs from here on).
    /// </summary>
    public const int LiftOffPermille = 750;

    /// <summary>How far past the runway's start a take-off ends, in runway lengths.</summary>
    private static readonly Fix64 TakeOffReach = Fix64.FromRatio(3, 2);

    /// <summary>Ticks from the start of the final approach until the plane is in the hangar (my guess; was 2 s).</summary>
    public const int LandingTicks = 4 * TicksPerSecond;


    /// <summary>
    /// How much faster than its table speed an aircraft flies: not at all. The original's airplane
    /// physics (EEPMAirplane, 0x5b9ab3) caps a plane's speed at the same top speed as any unit
    /// (0x6b6b80: the table speed times factors that start at 1), times a manoeuvre factor that
    /// is always 1 (0x5b9f69). Kept as a method so every flying path reads one place.
    /// </summary>
    private Fix64 AirSpeedFactor(int unit) => Fix64.One;

    /// <summary>The tightest curve a plane flies, in tiles.</summary>
    public static readonly Fix64 TurnRadius = Fix64.FromRatio(5, 2);

    /// <summary>Radius of the circle an idle plane flies, in tiles.</summary>
    private static readonly Fix64 CircleRadius = Fix64.FromRatio(7, 2);

    /// <summary>Radius of the wide circle an idle bird (a falcon) flies, in tiles.</summary>
    private static readonly Fix64 WideCircleRadius = Fix64.FromInt(6);

    /// <summary>How far before the runway's far end a landing plane lines up, in tiles.</summary>
    private static readonly Fix64 ApproachDistance = Fix64.FromInt(5);

    /// <summary>How close to the approach point a plane must come before it may land.</summary>
    private static readonly Fix64 ApproachReach = Fix64.FromInt(3);

    /// <summary>A plane fires on a target in reach that lies within this cosine of straight ahead (about 60 degrees).</summary>
    private static readonly Fix64 StrafeCos = Fix64.FromRatio(1, 2);

    private readonly SortedDictionary<int, int> _aircraftFuel = new();

    /// <summary>Tank size in percent of the table's, for the flying types whose game type stretches it.</summary>
    private readonly SortedDictionary<int, int> _aircraftFuelPercent = new();
    private readonly SortedDictionary<int, Runway> _airbaseTypes = new();
    private readonly SortedDictionary<int, int> _fuelLeft = new();
    private readonly SortedDictionary<int, int> _landedAt = new();
    private readonly SortedDictionary<int, int> _flyingHome = new();
    private readonly SortedDictionary<int, (Fix64 X, Fix64 Y, int Step)> _circling = new();
    private readonly SortedDictionary<int, RunwayRoll> _rolling = new();
    private readonly SortedDictionary<int, int> _launchAsked = new();
    private readonly SortedDictionary<int, FixVector2> _returnTo = new();
    private readonly SortedSet<int> _keepsAircraft = new();
    private readonly SortedSet<int> _tirelessFlyers = new();

    /// <summary>
    /// Where an airport's runway lies, as offsets in tiles from the building's centre: planes come
    /// out of the hangar at <c>Start</c>, roll toward <c>End</c> and lift off past it; landing
    /// planes come in over <c>End</c> and roll back to <c>Start</c>.
    /// </summary>
    private readonly record struct Runway(FixVector2 Start, FixVector2 End);

    /// <summary>A plane on the runway: landing at, or taking off from, an airport, with ticks to go.</summary>
    private readonly record struct RunwayRoll(int Airbase, int Left, bool Landing, FixVector2 From);

    /// <summary>
    /// A unit type flies; <paramref name="fuelSeconds"/> is how long it stays up (0 for as long as it
    /// likes: kites, balloons, airships). <paramref name="fuelPercent"/> stretches the tank: an Action
    /// game fills every flying unit's tank for half as long again as the table says (the variant
    /// table's +284 for the units of its set +288, 0x7123e0).
    /// </summary>
    public void DefineAircraft(int typeId, int fuelSeconds, int fuelPercent = 100)
    {
        _aircraftFuel[typeId] = Math.Max(0, fuelSeconds);
        if (fuelPercent == 100)
        {
            _aircraftFuelPercent.Remove(typeId);
        }
        else
        {
            _aircraftFuelPercent[typeId] = Math.Max(1, fuelPercent);
        }
    }

    /// <summary>
    /// A flying type that moves like a plane (always forward, banked turns, circling wide when
    /// idle) but needs no fuel and never lands: the Korean Falcon.
    /// </summary>
    public void DefineTirelessFlyer(int typeId)
    {
        _aircraftFuel.TryAdd(typeId, 0);
        _tirelessFlyers.Add(typeId);
    }

    /// <summary>A building type where aircraft land and fill up (airports, carriers), with its runway along +Y through the centre.</summary>
    public void DefineAirbase(int typeId) =>
        DefineAirbase(typeId, new FixVector2(Fix64.Zero, Fix64.FromInt(-1)), new FixVector2(Fix64.Zero, Fix64.FromInt(3)));

    /// <summary>A building type where aircraft land and fill up, with its runway from <paramref name="start"/> to <paramref name="end"/> (tiles from the centre).</summary>
    public void DefineAirbase(int typeId, FixVector2 start, FixVector2 end) => _airbaseTypes[typeId] = new Runway(start, end);

    /// <summary>True for a unit of a flying type.</summary>
    public bool IsAircraft(int unitId) => unitId >= 0 && unitId < _typeId.Count && _aircraftFuel.ContainsKey(_typeId[unitId]);

    /// <summary>True for an aircraft that needs fuel: a plane, which flies like one and cannot hover.</summary>
    public bool IsPlane(int unitId) => IsAircraft(unitId) && (_aircraftFuel[_typeId[unitId]] > 0 || _tirelessFlyers.Contains(_typeId[unitId]));

    /// <summary>True for an aircraft that burns fuel and must land to fill up: a plane, not a falcon, kite, balloon or airship.</summary>
    public bool NeedsFuel(int unitId) => IsAircraft(unitId) && _aircraftFuel[_typeId[unitId]] > 0;

    /// <summary>True while an aircraft is in the air (not in a hangar and not on a runway).</summary>
    public bool IsFlying(int unitId) => IsAircraft(unitId) && !_landedAt.ContainsKey(unitId) && !_rolling.ContainsKey(unitId);

    /// <summary>True while an aircraft is stored in a hangar: hidden, out of reach of harm.</summary>
    public bool IsStowed(int unitId) => _landedAt.ContainsKey(unitId);

    /// <summary>The airport an aircraft is stored in, or -1.</summary>
    public int GetLandedAt(int unitId) => _landedAt.TryGetValue(unitId, out int airbase) ? airbase : -1;

    /// <summary>
    /// For an aircraft on a runway: how far through landing or take-off it is, in thousandths, and
    /// which. False when it is not on a runway.
    /// </summary>
    public bool TryGetRunwayRoll(int unitId, out int permille, out bool landing)
    {
        if (_rolling.TryGetValue(unitId, out RunwayRoll roll))
        {
            int total = roll.Landing ? LandingTicks : TakeOffTicks;
            permille = (total - roll.Left) * 1000 / total;
            landing = roll.Landing;
            return true;
        }

        permille = 0;
        landing = false;
        return false;
    }

    /// <summary>The aircraft stored in an airport's hangar, lowest id first.</summary>
    public IReadOnlyList<int> GetStowedAircraft(int airbase)
    {
        var stowed = new List<int>();
        foreach ((int unit, int at) in _landedAt)
        {
            if (at == airbase && _alive[unit])
            {
                stowed.Add(unit);
            }
        }

        return stowed;
    }

    /// <summary>Airbases that take only some aircraft (a carrier takes the planes it launches), by type.</summary>
    private readonly SortedDictionary<int, SortedSet<int>> _airbaseServes = new();

    /// <summary>
    /// Lets an airbase type take one more aircraft type. An airbase type given any is limited to
    /// those (a carrier serves only the planes made for it); others take every aircraft.
    /// </summary>
    public void DefineAirbaseServes(int airbaseTypeId, int aircraftTypeId)
    {
        if (!_airbaseServes.TryGetValue(airbaseTypeId, out SortedSet<int>? types))
        {
            _airbaseServes[airbaseTypeId] = types = new SortedSet<int>();
        }

        types.Add(aircraftTypeId);
    }

    /// <summary>True when an airbase may take an aircraft at all.</summary>
    private bool Serves(int airbase, int unit) =>
        !_airbaseServes.TryGetValue(_typeId[airbase], out SortedSet<int>? types) || types.Contains(_typeId[unit]);

    /// <summary>True for a building where aircraft land.</summary>
    public bool IsAirbase(int unitId) => unitId >= 0 && unitId < _typeId.Count && _airbaseTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True when an airport keeps aircraft that came home for fuel instead of sending them back out.</summary>
    public bool KeepsAircraft(int airbase) => _keepsAircraft.Contains(airbase);

    /// <summary>True while a plane heads for an airport to land: for fuel, for bombs, or when told to.</summary>
    public bool IsFlyingHome(int unitId) => _flyingHome.ContainsKey(unitId);

    /// <summary>True while a stored aircraft waits for the runway to take off.</summary>
    public bool IsWaitingToLaunch(int unitId) => _launchAsked.ContainsKey(unitId);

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

    private int FullTank(int unit)
    {
        int type = _typeId[unit];
        long ticks = (long)_aircraftFuel[type] * TicksPerSecond * _aircraftFuelPercent.GetValueOrDefault(type, 100) / 100;
        return (int)(ticks * (HasInnovation(_owner[unit], type, InnovationKind.FlightTime) ? 3 : 2) / 2);
    }

    /// <summary>A new aircraft from an airport is stored in its hangar (or takes off when the hangar is full); from anywhere else it starts in the air.</summary>
    private void OnAircraftMade(int unit, int maker)
    {
        if (!IsAircraft(unit))
        {
            return;
        }

        _fuelLeft[unit] = FullTank(unit);
        if (maker >= 0 && IsAirbase(maker) && IsPlane(unit))
        {
            int room = HangarCapacity - GetStowedAircraft(maker).Count;
            _landedAt[unit] = maker;
            _x[unit] = _x[maker];
            _y[unit] = _y[maker];
            if (room <= 0)
            {
                _launchAsked[unit] = Tick;
            }
        }
    }

    /// <summary>Launch, land and keep orders.</summary>
    private void RunAirOrder(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId)
            {
                continue;
            }

            switch (command.Type)
            {
                case CommandType.LaunchAircraft when IsStowed(unit):
                    _returnTo.Remove(unit);
                    _launchAsked.TryAdd(unit, Tick);
                    break;
                case CommandType.LaunchAircraft when IsAirbase(unit):
                    // Given the airport: everything in its hangar goes.
                    foreach (int plane in GetStowedAircraft(unit))
                    {
                        _returnTo.Remove(plane);
                        _launchAsked.TryAdd(plane, Tick);
                    }

                    break;
                case CommandType.LandAircraft when IsAircraft(unit) && !IsStowed(unit) && !_rolling.ContainsKey(unit):
                    int home = command.TargetUnitId;
                    if (home < 0 || !IsAlive(home) || !IsAirbase(home) || _owner[home] != command.PlayerId || _buildLeft[home] > 0 || !Serves(home, unit))
                    {
                        home = NearestAirbase(unit, out _);
                    }

                    if (home >= 0)
                    {
                        _returnTo.Remove(unit);
                        _target[unit] = -1;
                        _circling.Remove(unit);
                        _flyingHome[unit] = home;
                        HeadForApproach(unit, home);
                    }

                    break;
                case CommandType.KeepAircraft when IsAirbase(unit):
                    if (command.TargetUnitId != 0)
                    {
                        _keepsAircraft.Add(unit);
                    }
                    else
                    {
                        _keepsAircraft.Remove(unit);
                    }

                    break;
            }
        }
    }

    /// <summary>Every aircraft for one tick: hangars, runways, fuel, going home, circling.</summary>
    private void StepAircraft()
    {
        if (_aircraftFuel.Count == 0)
        {
            return;
        }

        StepRunways();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || !IsAircraft(unit) || _rolling.ContainsKey(unit))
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
                StepStowed(unit, airbase, full);
                continue;
            }

            if (full > 0)
            {
                if (_fuelLeft[unit] > 0)
                {
                    _fuelLeft[unit]--;
                }

                if (_fuelLeft[unit] <= 0 && !_flyingHome.ContainsKey(unit) && NearestAirbase(unit, out _) < 0)
                {
                    // Empty, and no airport of its own with room to ask for a landing: it is lost.
                    // Proven from Empires_DMW.exe: FlightTimeAlarm (0x6d498c) turns true when the
                    // tank is at 0, the unit script then runs RequestLanding (0x6d24df case 0x3fd),
                    // and when no airport takes it (0x5ad359 returns 0) the plane is destroyed
                    // (unit vtable +0x78). With an airport, it flies there on an empty tank.
                    _hitter = -1;
                    Damage(unit, _hitPoints[unit]);
                    continue;
                }

                if (FlyHome(unit))
                {
                    continue;
                }
            }

            if (IsPlane(unit) && !IsMoving(unit) && _target[unit] < 0)
            {
                CircleOn(unit);
            }
        }
    }

    /// <summary>A stored aircraft: dies with its hangar, fills up, and takes off when sent and the runway is free.</summary>
    private void StepStowed(int unit, int airbase, int full)
    {
        if (!_alive[airbase])
        {
            // Caught in the hangar when it fell.
            _landedAt.Remove(unit);
            _launchAsked.Remove(unit);
            _returnTo.Remove(unit);
            _hitter = -1;
            _hitPoints[unit] = 0;
            _alive[unit] = false;
            _target[unit] = -1;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            OnKilled(unit);
            return;
        }

        _x[unit] = _x[airbase];
        _y[unit] = _y[airbase];
        int fillTicks = RefuelSeconds * TicksPerSecond;
        if (full > 0)
        {
            _fuelLeft[unit] = Math.Min(full, _fuelLeft[unit] + Math.Max(1, full / fillTicks));
        }

        // The airport repairs what is inside.
        _hitPoints[unit] = Math.Min(_maxHitPoints[unit], _hitPoints[unit] + Math.Max(1, _maxHitPoints[unit] / fillTicks));
        bool ready = (full <= 0 || _fuelLeft[unit] >= full) && _hitPoints[unit] >= _maxHitPoints[unit];
        if (ready)
        {
            // Bombs are loaded while it fills up.
            LoadBombs(unit);
        }

        if (ready && _returnTo.TryGetValue(unit, out FixVector2 back))
        {
            // Full again: back out where it was, or where the airport's rally point says, unless the airport keeps it.
            _returnTo.Remove(unit);
            if (!_keepsAircraft.Contains(airbase))
            {
                FixVector2 to = _hasRally[airbase] ? _rally[airbase] : back;
                FlyStraightTo(unit, to.X, to.Y);
            }
        }

        if (IsMoving(unit) || _target[unit] >= 0)
        {
            _launchAsked.TryAdd(unit, Tick);
        }
    }

    /// <summary>Moves planes along runways, and lets the next one waiting at each free airport go.</summary>
    private void StepRunways()
    {
        var finished = new List<int>();
        foreach (int unit in new List<int>(_rolling.Keys))
        {
            RunwayRoll roll = _rolling[unit];
            if (!_alive[unit])
            {
                _rolling.Remove(unit);
                continue;
            }

            if (!_alive[roll.Airbase])
            {
                // The airport is gone: a plane taking off gets away, one landing goes round.
                _rolling.Remove(unit);
                if (roll.Landing)
                {
                    _flyingHome.Remove(unit);
                }

                continue;
            }

            Runway runway = _airbaseTypes[_typeId[roll.Airbase]];
            FixVector2 start = RunwayPoint(roll.Airbase, runway.Start);
            FixVector2 end = RunwayPoint(roll.Airbase, runway.End);
            int left = roll.Left - 1;
            int total = roll.Landing ? LandingTicks : TakeOffTicks;
            Fix64 done = Fix64.FromRatio(total - left, total);
            FixVector2 along = new(DeltaX(start.X, end.X), DeltaY(start.Y, end.Y));
            if (roll.Landing)
            {
                // Down over the far end and along the runway to the hangar: the first half gliding
                // in at flying speed to the runway's end, the second half rolling to its start,
                // slowing all the way (an easing out) instead of stopping dead.
                Fix64 half = Fix64.FromRatio(1, 2);
                Fix64 rolled = done < half ? Fix64.Zero : (done - half) / half;
                Fix64 slowing = Fix64.One - ((Fix64.One - rolled) * (Fix64.One - rolled));
                FixVector2 here = done < half
                    ? Lerp(roll.From, end, done / half)
                    : Lerp(end, start, slowing);
                _facingX[unit] = -along.X;
                _facingY[unit] = -along.Y;
                _x[unit] = here.X;
                _y[unit] = here.Y;
            }
            else
            {
                // Rolling faster and faster from the hangar end, lifting off near the far end
                // (LiftOffPermille) and climbing out past it.
                FixVector2 past = Lerp(start, end, TakeOffReach);
                FixVector2 here = Lerp(start, past, done * done);
                _facingX[unit] = along.X;
                _facingY[unit] = along.Y;
                _x[unit] = here.X;
                _y[unit] = here.Y;
            }

            if (left > 0)
            {
                _rolling[unit] = roll with { Left = left };
                continue;
            }

            _rolling.Remove(unit);
            finished.Add(unit);
            if (roll.Landing)
            {
                // A paratrooper plane takes a new load of soldiers aboard at its airport.
                _troopsDropped.Remove(unit);
                _landedAt[unit] = roll.Airbase;
                _flyingHome.Remove(unit);
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _target[unit] = -1;
                _x[unit] = _x[roll.Airbase];
                _y[unit] = _y[roll.Airbase];
            }
            else if (!IsMoving(unit) && _target[unit] < 0)
            {
                // Launched with nowhere to go: it circles out beyond the runway.
                FixVector2 round = KeepOnMap(_x[unit] + along.X, _y[unit] + along.Y);
                _circling[unit] = (round.X, round.Y, 0);
            }
        }

        // The next aircraft waiting in each hangar whose runway is clear takes off: first asked, first out.
        if (_launchAsked.Count == 0)
        {
            return;
        }

        var leaving = new SortedDictionary<int, (int Unit, int Asked)>();
        foreach ((int unit, int asked) in _launchAsked)
        {
            if (!_alive[unit] || !_landedAt.TryGetValue(unit, out int airbase))
            {
                continue;
            }

            if (RunwayBusy(airbase) || finished.Contains(unit))
            {
                continue;
            }

            if (!leaving.TryGetValue(airbase, out (int Unit, int Asked) first) || asked < first.Asked)
            {
                leaving[airbase] = (unit, asked);
            }
        }

        foreach ((int airbase, (int unit, _)) in leaving)
        {
            _launchAsked.Remove(unit);
            _landedAt.Remove(unit);
            _circling.Remove(unit);
            Runway runway = _airbaseTypes[_typeId[airbase]];
            FixVector2 start = RunwayPoint(airbase, runway.Start);
            _x[unit] = start.X;
            _y[unit] = start.Y;
            _rolling[unit] = new RunwayRoll(airbase, TakeOffTicks, false, start);
            // The "Takeoff" action (id 1000, 0x6d09b2) fills the tank as the plane leaves.
            _fuelLeft[unit] = FullTank(unit);
        }

        foreach (int unit in new List<int>(_launchAsked.Keys))
        {
            if (!_alive[unit] || !_landedAt.ContainsKey(unit))
            {
                _launchAsked.Remove(unit);
            }
        }
    }

    private bool RunwayBusy(int airbase)
    {
        foreach (RunwayRoll roll in _rolling.Values)
        {
            if (roll.Airbase == airbase)
            {
                return true;
            }
        }

        return false;
    }

    private FixVector2 RunwayPoint(int airbase, FixVector2 offset) =>
        KeepOnMap(_x[airbase] + offset.X, _y[airbase] + offset.Y);

    private FixVector2 Lerp(FixVector2 from, FixVector2 to, Fix64 share) =>
        KeepOnMap(from.X + (DeltaX(from.X, to.X) * share), from.Y + (DeltaY(from.Y, to.Y) * share));

    /// <summary>A point kept on the map: wrapped round on a globe, held inside the edges otherwise.</summary>
    private FixVector2 KeepOnMap(Fix64 x, Fix64 y) => Wraps
        ? WrapPoint(new FixVector2(x, y))
        : new FixVector2(Clamp(x, Fix64.Zero, MapEdgeX), Clamp(y, Fix64.Zero, MapEdgeY));

    private Fix64 MapEdgeX => Fix64.FromInt(Grid.Width) - Fix64.FromRatio(1, 100);

    private Fix64 MapEdgeY => Fix64.FromInt(Grid.Height) - Fix64.FromRatio(1, 100);

    /// <summary>Where a plane lines up to land at an airport: out beyond the runway's far end.</summary>
    private FixVector2 ApproachPoint(int airbase)
    {
        Runway runway = _airbaseTypes[_typeId[airbase]];
        FixVector2 start = RunwayPoint(airbase, runway.Start);
        FixVector2 end = RunwayPoint(airbase, runway.End);
        var along = new FixVector2(DeltaX(start.X, end.X), DeltaY(start.Y, end.Y));
        Fix64 length = along.Length;
        if (length <= Fix64.Zero)
        {
            return end;
        }

        return KeepOnMap(end.X + (along.X / length * ApproachDistance), end.Y + (along.Y / length * ApproachDistance));
    }

    private void HeadForApproach(int unit, int airbase)
    {
        FixVector2 approach = ApproachPoint(airbase);
        FlyStraightTo(unit, approach.X, approach.Y);
    }

    /// <summary>
    /// Turns a plane for home when it has just enough fuel to get there (remembering where it was so
    /// it can go back), brings it in, and lands it when the runway is free. True while it heads home.
    /// </summary>
    private bool FlyHome(int unit)
    {
        if (_flyingHome.TryGetValue(unit, out int home))
        {
            if (!_alive[home] || !HasRoom(home, unit))
            {
                // That airport is gone or full: the nearest other with room, if any.
                home = NearestAirbase(unit, out _);
                if (home < 0)
                {
                    // Nowhere left to land: it flies on until the tank is empty.
                    _flyingHome.Remove(unit);
                    return false;
                }

                _flyingHome[unit] = home;
            }

            FixVector2 approach = ApproachPoint(home);
            Fix64 distance = new FixVector2(DeltaX(_x[unit], approach.X), DeltaY(_y[unit], approach.Y)).Length;
            if (distance <= ApproachReach && !RunwayBusy(home))
            {
                _circling.Remove(unit);
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _target[unit] = -1;
                _rolling[unit] = new RunwayRoll(home, LandingTicks, true, new FixVector2(_x[unit], _y[unit]));
                return true;
            }

            if (distance <= ApproachReach)
            {
                // The runway is in use: another airport near by with a free runway and room takes
                // the plane instead (Devin: planes kept waiting should land elsewhere).
                int other = FreeAirbaseNear(unit, home);
                if (other >= 0)
                {
                    _flyingHome[unit] = other;
                    _circling.Remove(unit);
                    HeadForApproach(unit, other);
                    return true;
                }

                // Otherwise it waits in a holding circle off the runway's end.
                if (!_circling.ContainsKey(unit))
                {
                    _circling[unit] = (approach.X, approach.Y, 0);
                }

                if (!IsMoving(unit))
                {
                    CircleOn(unit);
                }

                return true;
            }

            _circling.Remove(unit);
            FlyStraightTo(unit, approach.X, approach.Y);
            return true;
        }

        int nearest = NearestAirbase(unit, out Fix64 way);
        if (nearest < 0 || _speedPerTick[unit] <= Fix64.Zero)
        {
            // With no airport to load more bombs at, a bomber makes do with what it is given.
            LoadBombs(unit);
            return false;
        }

        // The original turns a plane for home only when its tank is empty (FlightTimeAlarm,
        // 0x6d498c: in the air and flight time 0), or when its bombs are gone.
        if (_fuelLeft[unit] > 0 && !_outOfBombs.Contains(unit))
        {
            return false;
        }

        // Remember where it was going (or where it was), to go back there once it is full.
        List<FixVector2> waypoints = _waypoints[unit];
        FixVector2 back = _target[unit] >= 0 && _alive[_target[unit]]
            ? new FixVector2(_x[_target[unit]], _y[_target[unit]])
            : _waypointIndex[unit] < waypoints.Count && !_circling.ContainsKey(unit)
                ? waypoints[^1]
                : _circling.TryGetValue(unit, out (Fix64 X, Fix64 Y, int Step) circle) ? new FixVector2(circle.X, circle.Y) : new FixVector2(_x[unit], _y[unit]);
        _returnTo[unit] = back;
        _flyingHome[unit] = nearest;
        _target[unit] = -1;
        _circling.Remove(unit);
        HeadForApproach(unit, nearest);
        return true;
    }

    /// <summary>True when an airport has room in its hangar for one more plane (counting those already landing there).</summary>
    private bool HasRoom(int airbase, int unit)
    {
        if (!Serves(airbase, unit))
        {
            return false;
        }

        int count = GetStowedAircraft(airbase).Count;
        foreach ((int other, RunwayRoll roll) in _rolling)
        {
            if (other != unit && roll.Airbase == airbase && roll.Landing)
            {
                count++;
            }
        }

        return count < HangarCapacity;
    }

    /// <summary>Farthest a plane kept waiting for a runway goes to land at another airport, in tiles.</summary>
    private static readonly Fix64 DivertReach = Fix64.FromInt(30);

    /// <summary>
    /// The nearest other finished airport of the plane's owner, within <see cref="DivertReach"/>
    /// of it, whose runway is free and whose hangar has room, and which it has the fuel to reach;
    /// -1 when there is none.
    /// </summary>
    private int FreeAirbaseNear(int unit, int busy)
    {
        Fix64 speed = _speedPerTick[unit] * AirSpeedFactor(unit);
        int found = -1;
        Fix64 best = Fix64.Zero;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (other == busy || !_alive[other] || _owner[other] != _owner[unit] || _buildLeft[other] > 0
                || !_airbaseTypes.ContainsKey(_typeId[other]) || RunwayBusy(other) || !HasRoom(other, unit))
            {
                continue;
            }

            FixVector2 approach = ApproachPoint(other);
            Fix64 length = new FixVector2(DeltaX(_x[unit], approach.X), DeltaY(_y[unit], approach.Y)).Length;
            if (length > DivertReach || (found >= 0 && length >= best))
            {
                continue;
            }

            found = other;
            best = length;
        }

        return found;
    }

    /// <summary>The nearest finished airport of the aircraft's owner with room in its hangar; -1 when there is none.</summary>
    private int NearestAirbase(int unit, out Fix64 distance)
    {
        distance = Fix64.Zero;
        int found = -1;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || _owner[other] != _owner[unit] || _buildLeft[other] > 0 || !_airbaseTypes.ContainsKey(_typeId[other]) || !HasRoom(other, unit))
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

    /// <summary>An idle plane flies a circle around the spot where it was left.</summary>
    private void CircleOn(int unit)
    {
        if (!_circling.TryGetValue(unit, out (Fix64 X, Fix64 Y, int Step) circle))
        {
            circle = (_x[unit], _y[unit], 0);
        }

        // Eight points around the circle; with the plane's turning that makes a smooth loop.
        int step = (circle.Step + 1) % 8;
        Fix64 radius = _tirelessFlyers.Contains(_typeId[unit]) ? WideCircleRadius : CircleRadius;
        Fix64 diagonal = radius * Fix64.FromRatio(707, 1000);
        (Fix64 dx, Fix64 dy) = step switch
        {
            0 => (radius, Fix64.Zero),
            1 => (diagonal, diagonal),
            2 => (Fix64.Zero, radius),
            3 => (-diagonal, diagonal),
            4 => (-radius, Fix64.Zero),
            5 => (-diagonal, -diagonal),
            6 => (Fix64.Zero, -radius),
            _ => (diagonal, -diagonal),
        };
        _circling[unit] = (circle.X, circle.Y, step);
        _waypoints[unit].Clear();
        _waypoints[unit].Add(KeepOnMap(circle.X + dx, circle.Y + dy));
        _waypointIndex[unit] = 0;
    }

    private static Fix64 Clamp(Fix64 value, Fix64 low, Fix64 high) => Fix64.Max(low, Fix64.Min(high, value));

    /// <summary>Sends an aircraft in a straight line, over water, cliffs and woods alike.</summary>
    private void FlyStraightTo(int unit, Fix64 x, Fix64 y)
    {
        _waypoints[unit].Clear();
        _waypoints[unit].Add(KeepOnMap(x, y));
        _waypointIndex[unit] = 0;
    }

    /// <summary>
    /// One tick of a plane's flight: it always flies forward at full speed, turning toward its next
    /// waypoint no tighter than <see cref="TurnRadius"/>. A waypoint inside the turning circle counts
    /// as reached once the plane passes within that radius of it.
    /// </summary>
    private void FlyPlane(int unit)
    {
        Fix64 step = StepOf(unit) * AirSpeedFactor(unit);
        if (step <= Fix64.Zero)
        {
            return;
        }

        var heading = new FixVector2(_facingX[unit], _facingY[unit]);
        Fix64 length = heading.Length;
        heading = length > Fix64.Zero ? new FixVector2(heading.X / length, heading.Y / length) : new FixVector2(Fix64.Zero, Fix64.One);
        List<FixVector2> waypoints = _waypoints[unit];
        if (_waypointIndex[unit] < waypoints.Count)
        {
            FixVector2 goal = waypoints[_waypointIndex[unit]];
            var want = new FixVector2(DeltaX(_x[unit], goal.X), DeltaY(_y[unit], goal.Y));
            Fix64 distance = want.Length;
            if (distance > Fix64.Zero)
            {
                heading = TurnToward(heading, new FixVector2(want.X / distance, want.Y / distance), step / TurnRadius);
            }

            // A plane cannot always fly over a point inside its turning circle, so passing within
            // that radius counts as getting there.
            if (distance <= Fix64.Max(step, TurnRadius))
            {
                _waypointIndex[unit]++;
                if (_waypointIndex[unit] >= waypoints.Count && !_circling.ContainsKey(unit) && _target[unit] < 0 && !_flyingHome.ContainsKey(unit))
                {
                    // Arrived where it was sent: it circles there.
                    _circling[unit] = (goal.X, goal.Y, 0);
                }
            }
        }

        FixVector2 flown = KeepOnMap(_x[unit] + (heading.X * step), _y[unit] + (heading.Y * step));
        _x[unit] = flown.X;
        _y[unit] = flown.Y;
        _facingX[unit] = heading.X;
        _facingY[unit] = heading.Y;
    }

    /// <summary>Turns a unit vector toward another by at most <paramref name="angle"/> radians (small angles, by series).</summary>
    private static FixVector2 TurnToward(FixVector2 from, FixVector2 to, Fix64 angle)
    {
        Fix64 dot = (from.X * to.X) + (from.Y * to.Y);
        Fix64 squared = angle * angle;
        Fix64 cos = Fix64.One - (squared / Fix64.FromInt(2)) + (squared * squared / Fix64.FromInt(24));
        if (dot >= cos)
        {
            return to;
        }

        Fix64 sin = angle - (squared * angle / Fix64.FromInt(6));
        Fix64 cross = (from.X * to.Y) - (from.Y * to.X);
        if (cross < Fix64.Zero)
        {
            sin = -sin;
        }

        Fix64 x = (from.X * cos) - (from.Y * sin);
        Fix64 y = (from.X * sin) + (from.Y * cos);
        Fix64 norm = new FixVector2(x, y).Length;
        return norm > Fix64.Zero ? new FixVector2(x / norm, y / norm) : to;
    }

    /// <summary>
    /// A plane in reach of its target keeps flying at it and fires when the target is ahead; it
    /// overshoots and comes round again for another pass.
    /// </summary>
    private void StrafeRun(int unit, int target, FixVector2 delta, Fix64 gap)
    {
        FlyStraightTo(unit, _x[target], _y[target]);
        _circling.Remove(unit);
        if (_cooldownLeft[unit] > 0)
        {
            return;
        }

        Fix64 length = delta.Length;
        var heading = new FixVector2(_facingX[unit], _facingY[unit]);
        Fix64 headingLength = heading.Length;
        bool ahead = length <= _radius[target] + Fix64.FromRatio(1, 2) || headingLength <= Fix64.Zero
            || ((heading.X * delta.X) + (heading.Y * delta.Y)) / (length * headingLength) >= StrafeCos;
        if (ahead)
        {
            _lastAttackTick[unit] = Tick;
            Strike(unit, target, gap);
        }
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

        foreach ((int unit, RunwayRoll roll) in _rolling)
        {
            mix(unit);
            mix(roll.Airbase);
            mix(roll.Left);
            mix(roll.Landing ? 1 : 0);
        }

        foreach ((int unit, int asked) in _launchAsked)
        {
            mix(unit);
            mix(asked);
        }

        foreach ((int unit, FixVector2 back) in _returnTo)
        {
            mix(unit);
            mix(back.X.Raw);
            mix(back.Y.Raw);
        }

        mix(_flyingHome.Count);
        foreach ((int unit, int home) in _flyingHome)
        {
            mix(unit);
            mix(home);
        }

        mix(_keepsAircraft.Count);
        foreach (int type in _keepsAircraft)
        {
            mix(type);
        }
    }
}
