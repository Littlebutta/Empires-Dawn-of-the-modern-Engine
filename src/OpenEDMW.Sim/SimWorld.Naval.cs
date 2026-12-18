namespace OpenEDMW.Sim;

/// <summary>
/// Ships and docks: ships sail only on water, docks stand on the shore with a foot on land and
/// a foot in the water, and transports carry units across. Units that board a transport walk
/// to the shore by it and are stowed in its hold (as aircraft are in a hangar); an unload order
/// sails the transport to the shore nearest a spot and puts its passengers on land there.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How close, in tiles beyond the ship's own size, a unit must come to board it.</summary>
    private static readonly Fix64 BoardingReach = Fix64.FromInt(3);

    /// <summary>How near, in tiles, a transport must come to the shore by the spot it was sent to before it unloads.</summary>
    private static readonly Fix64 UnloadReach = Fix64.FromInt(4);

    /// <summary>How far round a ship, in cells, passengers look for dry land to step onto.</summary>
    private const int LandingSearchRadius = 6;

    private readonly SortedSet<int> _shipTypes = new();
    private readonly SortedSet<int> _shoreTypes = new();
    private readonly SortedDictionary<int, int> _transportCapacity = new();
    private readonly SortedDictionary<int, int> _boarding = new();

    // For each unit on its way to a ship: the nearest it has come, and the tick it got there.
    private readonly SortedDictionary<int, (Fix64 Gap, int Tick)> _boardingClosest = new();

    /// <summary>Ticks without getting nearer the ship after which a unit on the shore close by goes aboard anyway.</summary>
    private const int BoardingStallTicks = 2 * TicksPerSecond;
    private readonly SortedDictionary<int, FixVector2> _unloadAt = new();
    private readonly SortedDictionary<int, List<(int X, int Y)>> _heldWaterCells = new();

    /// <summary>Marks a unit type as a ship: it sails on water only, and is launched into the water by its dock.</summary>
    public void DefineShipType(int typeId) => _shipTypes.Add(typeId);

    /// <summary>Marks a building type as one that stands on the shore (docks): part of it on land and part in the water.</summary>
    public void DefineShoreBuildingType(int typeId) => _shoreTypes.Add(typeId);

    /// <summary>Lets a ship type carry this many units.</summary>
    public void DefineTransport(int typeId, int capacity)
    {
        if (capacity > 0)
        {
            _transportCapacity[typeId] = capacity;
        }
    }

    /// <summary>True for a ship.</summary>
    public bool IsShip(int unitId) => unitId >= 0 && unitId < _typeId.Count && _shipTypes.Contains(_typeId[unitId]);

    /// <summary>True for a building type that stands on the shore.</summary>
    public bool IsShoreBuildingType(int typeId) => _shoreTypes.Contains(typeId);

    /// <summary>How many units a ship carries; 0 for anything that carries none.</summary>
    public int GetTransportCapacity(int unitId) =>
        unitId >= 0 && unitId < _typeId.Count && _transportCapacity.TryGetValue(_typeId[unitId], out int capacity) ? capacity : 0;

    /// <summary>True while a unit rides in a transport.</summary>
    public bool IsAboard(int unitId) => _landedAt.TryGetValue(unitId, out int at) && GetTransportCapacity(at) > 0;

    /// <summary>The units in a transport's hold, lowest id first.</summary>
    public IReadOnlyList<int> GetPassengers(int transport)
    {
        var passengers = new List<int>();
        if (GetTransportCapacity(transport) <= 0)
        {
            return passengers;
        }

        foreach ((int unit, int at) in _landedAt)
        {
            if (at == transport && _alive[unit])
            {
                passengers.Add(unit);
            }
        }

        return passengers;
    }

    /// <summary>The transport a unit is on its way to board, or -1.</summary>
    public int GetBoardingTarget(int unitId) => _boarding.TryGetValue(unitId, out int transport) ? transport : -1;

    /// <summary>For checks: how a unit on its way to a transport stands (distance, reach, walking, near its path end).</summary>
    public string DescribeBoarding(int unitId)
    {
        if (!_boarding.TryGetValue(unitId, out int transport))
        {
            return "not boarding";
        }

        Fix64 gap = new FixVector2(DeltaX(_x[unitId], _x[transport]), DeltaY(_y[unitId], _y[transport])).Length;
        string end = _waypoints[unitId].Count > 0 ? $"{_waypoints[unitId][^1].X.ToFloat():0.0},{_waypoints[unitId][^1].Y.ToFloat():0.0}" : "-";
        return $"gap {gap.ToFloat():0.00} ship radius {_radius[transport].ToFloat():0.00} moving {IsMoving(unitId)} path end {end} may board {MayBoard(unitId)}";
    }

    /// <summary>True when a unit may go on board a ship: it walks on land and is no building, ship or aircraft.</summary>
    private bool MayBoard(int unit) =>
        _alive[unit] && _speedPerTick[unit] > Fix64.Zero && !IsShip(unit) && !IsAircraft(unit)
        && !_buildingTypes.ContainsKey(_typeId[unit]) && !_landedAt.ContainsKey(unit) && WalksLand(unit);

    /// <summary>
    /// True for a unit that walks the land: on the plain land grid, or on one of the rough-ground
    /// grids of those who also climb cliffs or cross forests (every human does one or the other,
    /// so checking for the plain grid alone kept all of them out of every garrison and transport).
    /// </summary>
    private bool WalksLand(int unit)
    {
        NavGrid grid = GridOf(unit);
        return grid == Grid || (RoughGridOf(unit) is { } rough && grid == rough);
    }

    /// <summary>Sends units to board a transport: they walk to the shore beside it.</summary>
    private void RunBoard(PlayerCommand command)
    {
        int transport = command.TargetUnitId;
        if (!IsAlive(transport) || GetTransportCapacity(transport) <= 0 || !AreAllies(_owner[transport], command.PlayerId))
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || !MayRide(unit, transport))
            {
                continue;
            }

            // Sent in by hand: no longer one of the Town Bell's.
            _bellJobs.Remove(unit);

            _boarding[unit] = transport;
            _boardingClosest.Remove(unit);
            _target[unit] = -1;
            _gatherPhase[unit] = GatherIdle;
            _buildJob[unit] = -1;
            WalkToShoreBy(unit, transport);
        }
    }

    /// <summary>Sails transports to the shore nearest a spot, where they put their passengers on land.</summary>
    private void RunUnload(PlayerCommand command)
    {
        foreach (int transport in command.UnitIds)
        {
            if (!IsAlive(transport) || _owner[transport] != command.PlayerId || GetTransportCapacity(transport) <= 0)
            {
                continue;
            }

            FixVector2 spot = WrapPoint(command.Target);
            _unloadAt[transport] = spot;
            if (_speedPerTick[transport] > Fix64.Zero)
            {
                TryPathTo(transport, spot.X.FloorToInt(), spot.Y.FloorToInt());
            }
        }
    }

    /// <summary>Paths a unit to the dry land nearest a ship.</summary>
    private void WalkToShoreBy(int unit, int ship)
    {
        if (Grid.TryFindNearestWalkable(_x[ship].FloorToInt(), _y[ship].FloorToInt(), LandingSearchRadius, out int landX, out int landY))
        {
            TryPathTo(unit, landX, landY);
        }
    }

    /// <summary>Any order other than boarding takes a unit off its way to a ship.</summary>
    private void ForgetBoarding(PlayerCommand command)
    {
        if (_boarding.Count == 0 || command.Type == CommandType.Board)
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            _boarding.Remove(unit);
            _boardingClosest.Remove(unit);
        }
    }

    /// <summary>One tick of the ships: boarding, passengers riding along, and unloading.</summary>
    private void StepNaval()
    {
        if (_boarding.Count > 0)
        {
            StepBoarding();
        }

        if (_shipTypes.Count == 0 && _transportCapacity.Count == 0)
        {
            return;
        }

        // Passengers (and planes on a carrier) ride where their ship or vehicle is, and go
        // down with a ship or an airship; those in a building or land vehicle get out.
        List<(int Unit, int At)>? lost = null;
        foreach ((int unit, int at) in _landedAt)
        {
            if (!IsShip(at) && GetTransportCapacity(at) <= 0)
            {
                continue;
            }

            if (!_alive[at])
            {
                (lost ??= new List<(int, int)>()).Add((unit, at));
                continue;
            }

            _x[unit] = _x[at];
            _y[unit] = _y[at];
        }

        if (lost is not null)
        {
            foreach ((int unit, int at) in lost)
            {
                if (EscapesFrom(at) && StepOut(unit, at))
                {
                    continue;
                }

                _landedAt.Remove(unit);
                _fireAdded.Remove(unit);
                _bellJobs.Remove(unit);
                _hitter = -1;
                _hitPoints[unit] = 0;
                _alive[unit] = false;
                _target[unit] = -1;
                _waypoints[unit].Clear();
            }
        }

        if (_unloadAt.Count > 0)
        {
            StepUnloading();
        }
    }

    private void StepBoarding()
    {
        foreach ((int unit, int transport) in new List<KeyValuePair<int, int>>(_boarding))
        {
            if (!_alive[unit] || !_alive[transport] || !MayRide(unit, transport) || GetPassengers(transport).Count >= GetTransportCapacity(transport))
            {
                _boarding.Remove(unit);
                _boardingClosest.Remove(unit);
                _bellJobs.Remove(unit);
                continue;
            }

            Fix64 gap = new FixVector2(DeltaX(_x[unit], _x[transport]), DeltaY(_y[unit], _y[transport])).Length;
            // Close beside the ship, or on the shore near it and no longer getting nearer (others
            // crowd the nearest spot, or a dock stands between).
            if (!_boardingClosest.TryGetValue(unit, out (Fix64 Gap, int Tick) closest) || gap < closest.Gap - Fix64.FromRatio(1, 10))
            {
                closest = (gap, Tick);
                _boardingClosest[unit] = closest;
            }

            bool stalledOnShore = gap <= _radius[transport] + Fix64.FromInt(LandingSearchRadius)
                && (!IsMoving(unit) || Tick - closest.Tick >= BoardingStallTicks);
            if (gap <= _radius[transport] + BoardingReach || stalledOnShore)
            {
                // Into the hold.
                _boarding.Remove(unit);
                _boardingClosest.Remove(unit);
                _landedAt[unit] = transport;
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _target[unit] = -1;
                _x[unit] = _x[transport];
                _y[unit] = _y[transport];
                OnWentAboard(unit, transport);
                continue;
            }

            if (!IsMoving(unit) && (Tick + unit) % TicksPerSecond == 0)
            {
                // The ship has moved on: walk to the shore by where it is now.
                WalkToShoreBy(unit, transport);
            }
        }
    }

    private void StepUnloading()
    {
        foreach ((int transport, FixVector2 spot) in new List<KeyValuePair<int, FixVector2>>(_unloadAt))
        {
            if (!_alive[transport])
            {
                _unloadAt.Remove(transport);
                continue;
            }

            Fix64 gap = new FixVector2(DeltaX(_x[transport], spot.X), DeltaY(_y[transport], spot.Y)).Length;
            if (gap > UnloadReach && IsMoving(transport))
            {
                continue;
            }

            // Arrived, or as near as the water goes: everyone steps ashore and walks on to the spot.
            _unloadAt.Remove(transport);
            foreach (int unit in GetPassengers(transport))
            {
                if (!Grid.TryFindNearestWalkable(_x[transport].FloorToInt(), _y[transport].FloorToInt(), LandingSearchRadius, out int landX, out int landY))
                {
                    break;
                }

                _landedAt.Remove(unit);
                FixVector2 land = NavGrid.CellCenter(landX, landY);
                _x[unit] = land.X;
                _y[unit] = land.Y;
                TryPathTo(unit, spot.X.FloorToInt(), spot.Y.FloorToInt());
                OnWentAshore(unit, transport);
            }
        }
    }

    /// <summary>
    /// Whether a shore building's footprint fits: every cell is open land or open water, with
    /// at least one of each.
    /// </summary>
    private bool FitsOnShore(BuildingType type, int left, int top)
    {
        if (_waterGrid is null)
        {
            return false;
        }

        bool land = false;
        bool water = false;
        for (int y = top; y < top + type.CellsDeep; y++)
        {
            for (int x = left; x < left + type.CellsWide; x++)
            {
                bool dry = Grid.IsWalkable(x, y);
                bool wet = _waterGrid.IsWalkable(x, y);
                if (!dry && !wet)
                {
                    return false;
                }

                land |= dry;
                water |= wet;
            }
        }

        return land && water;
    }

    /// <summary>A dock's footprint closes the water under it too, so ships go round it.</summary>
    private void HoldWaterCells(int building, List<(int, int)> cells)
    {
        if (_waterGrid is not null && _shoreTypes.Contains(_typeId[building]))
        {
            List<(int X, int Y)> held = _waterGrid.BlockCells(cells);
            _heldWaterCells[building] = held;
            if (held.Count > 0)
            {
                _shoreGrid?.BlockCells(held);
            }
        }
    }

    /// <summary>A ship made at a dock is put in the nearest water.</summary>
    private void OnShipLaunched(int ship, int dock)
    {
        if (!IsShip(ship) || _waterGrid is null)
        {
            return;
        }

        int fromX = dock >= 0 ? _x[dock].FloorToInt() : _x[ship].FloorToInt();
        int fromY = dock >= 0 ? _y[dock].FloorToInt() : _y[ship].FloorToInt();
        if (_waterGrid.TryFindNearestWalkable(fromX, fromY, LandingSearchRadius * 2, out int waterX, out int waterY))
        {
            FixVector2 at = NavGrid.CellCenter(waterX, waterY);
            _x[ship] = at.X;
            _y[ship] = at.Y;
            _waypoints[ship].Clear();
            _waypointIndex[ship] = 0;
        }
    }

    private void MixNavalState(Action<long> mix)
    {
        MixGarrisonState(mix);
        mix(_boarding.Count);
        foreach ((int unit, int transport) in _boarding)
        {
            mix(unit);
            mix(transport);
        }

        mix(_boardingClosest.Count);
        foreach ((int unit, (Fix64 gap, int tick)) in _boardingClosest)
        {
            mix(unit);
            mix(gap.Raw);
            mix(tick);
        }

        mix(_unloadAt.Count);
        foreach ((int transport, FixVector2 spot) in _unloadAt)
        {
            mix(transport);
            mix(spot.X.Raw);
            mix(spot.Y.Raw);
        }
    }
}
