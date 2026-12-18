namespace OpenEDMW.Sim;

/// <summary>Who may go into a building or vehicle that holds units.</summary>
public enum GarrisonRiders
{
    /// <summary>Anything that walks on land.</summary>
    Any = 0,

    /// <summary>Citizens only (houses, settlements).</summary>
    Citizens = 1,

    /// <summary>Only the unit types listed for it (the original's "All Humans" set for pillboxes, towers and troop carriers).</summary>
    Listed = 2,
}

/// <summary>
/// Garrisons: buildings and land or air vehicles that take units in, as ships do. The
/// original's rules, from its help texts: troops in a fortress are safe and do not count as
/// population; French towers and pillboxes add the firepower of those inside (an empty
/// pillbox cannot shoot); the Town Bell sends citizens into houses and Return to Work sends
/// them back to what they did; a settlement filled with citizens becomes a town centre and
/// the citizens stay in it for good.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Citizens that make a settlement a town centre (the manual's "Garrison Settlements").</summary>
    public const int SettlementCitizens = 6;

    private readonly SortedDictionary<int, GarrisonRiders> _garrisonRule = new();
    private readonly SortedDictionary<int, SortedSet<int>> _garrisonListed = new();
    private readonly SortedSet<int> _garrisonFire = new();
    private readonly SortedSet<int> _garrisonFreesRoom = new();
    private readonly SortedDictionary<int, (int Becomes, int Needed)> _settlementTypes = new();

    /// <summary>Citizens that have moved into each settlement so far.</summary>
    private readonly SortedDictionary<int, int> _settlers = new();

    /// <summary>For each unit inside a tower or pillbox: the damage it adds to that building's shots.</summary>
    private readonly SortedDictionary<int, int> _fireAdded = new();

    /// <summary>For each citizen the Town Bell sent home: the resource site it worked at, or -1.</summary>
    private readonly SortedDictionary<int, int> _bellJobs = new();

    /// <summary>
    /// Lets a building or vehicle type take units in. <paramref name="listed"/> names the types
    /// allowed when <paramref name="riders"/> is <see cref="GarrisonRiders.Listed"/>;
    /// <paramref name="addsFire"/> makes those inside add to its shots, and
    /// <paramref name="freesRoom"/> takes them off the population count while they are inside.
    /// </summary>
    public void DefineGarrison(int typeId, int capacity, GarrisonRiders riders, IEnumerable<int>? listed = null, bool addsFire = false, bool freesRoom = false)
    {
        if (capacity <= 0)
        {
            return;
        }

        DefineTransport(typeId, capacity);
        _garrisonRule[typeId] = riders;
        if (riders == GarrisonRiders.Listed)
        {
            _garrisonListed[typeId] = new SortedSet<int>(listed ?? Array.Empty<int>());
        }

        if (addsFire)
        {
            _garrisonFire.Add(typeId);
        }

        if (freesRoom)
        {
            _garrisonFreesRoom.Add(typeId);
        }
    }

    /// <summary>
    /// Marks a building type as a settlement: citizens sent into it stay for good, and with
    /// <paramref name="citizens"/> of them it becomes the building type <paramref name="becomes"/>.
    /// </summary>
    public void DefineSettlement(int typeId, int becomes, int citizens = SettlementCitizens)
    {
        if (citizens > 0 && _buildingTypes.ContainsKey(becomes))
        {
            _settlementTypes[typeId] = (becomes, citizens);
            _transportCapacity[typeId] = citizens;
            _garrisonRule[typeId] = GarrisonRiders.Citizens;
        }
    }

    /// <summary>True for a settlement that citizens can still move into.</summary>
    public bool IsSettlement(int unitId) => unitId >= 0 && unitId < _typeId.Count && _settlementTypes.ContainsKey(_typeId[unitId]);

    /// <summary>Citizens that live in a settlement so far.</summary>
    public int GetSettlers(int unitId) => _settlers.TryGetValue(unitId, out int count) ? count : 0;

    /// <summary>The unit types a garrison type lets in when it takes only listed ones; empty otherwise.</summary>
    public IReadOnlyCollection<int> GetGarrisonListed(int typeId) =>
        _garrisonListed.TryGetValue(typeId, out SortedSet<int>? listed) ? listed : Array.Empty<int>();

    /// <summary>True for a building type whose occupants shoot from it.</summary>
    public bool AddsGarrisonFire(int unitId) => unitId >= 0 && unitId < _typeId.Count && _garrisonFire.Contains(_typeId[unitId]);

    /// <summary>True for a building the Town Bell sends citizens to.</summary>
    public bool IsBellHouse(int unitId) =>
        unitId >= 0 && unitId < _typeId.Count && _buildingTypes.ContainsKey(_typeId[unitId]) && !_settlementTypes.ContainsKey(_typeId[unitId])
        && _garrisonRule.TryGetValue(_typeId[unitId], out GarrisonRiders rule) && rule == GarrisonRiders.Citizens;

    /// <summary>True for a citizen in a house, or on its way to one, because of the Town Bell.</summary>
    public bool IsSheltering(int unitId) => _bellJobs.ContainsKey(unitId);

    /// <summary>True while any of a player's citizens is in a house, or on its way to one, because of the Town Bell.</summary>
    public bool HasRungBell(int player)
    {
        foreach (int unit in _bellJobs.Keys)
        {
            if (_alive[unit] && _owner[unit] == player)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when a unit may go into a transport, vehicle or building that holds units.</summary>
    public bool MayRide(int unitId, int carrier)
    {
        if (unitId < 0 || unitId >= _alive.Count || carrier < 0 || carrier >= _alive.Count || unitId == carrier
            || !_alive[carrier] || !MayBoard(unitId) || GetTransportCapacity(carrier) <= 0 || _buildLeft[carrier] > 0
            || !AreAllies(_owner[carrier], _owner[unitId]))
        {
            return false;
        }

        int type = _typeId[carrier];
        if (_buildingTypes.ContainsKey(type) && _owner[carrier] != _owner[unitId])
        {
            // An ally's ship gives a lift; an ally's house or fortress does not take people in.
            return false;
        }

        return (_garrisonRule.TryGetValue(type, out GarrisonRiders rule) ? rule : GarrisonRiders.Any) switch
        {
            GarrisonRiders.Citizens => _carryCapacity[unitId] > 0,
            GarrisonRiders.Listed => _garrisonListed.TryGetValue(type, out SortedSet<int>? listed) && listed.Contains(_typeId[unitId]),
            _ => true,
        };
    }

    /// <summary>True for a unit inside something that takes its occupants off the population count.</summary>
    private bool IsOffTheCount(int unit) =>
        _garrisonFreesRoom.Count > 0 && _landedAt.TryGetValue(unit, out int at) && _garrisonFreesRoom.Contains(_typeId[at]);

    /// <summary>What happens as a unit goes in: a settler stays for good, a soldier in a tower adds its fire.</summary>
    private void OnWentAboard(int unit, int carrier)
    {
        int type = _typeId[carrier];
        if (_settlementTypes.TryGetValue(type, out (int Becomes, int Needed) settlement))
        {
            // Gone into the settlement for good: no longer a unit, and no longer population.
            _landedAt.Remove(unit);
            _bellJobs.Remove(unit);
            _leftMap.Add(unit);
            _hitPoints[unit] = 0;
            _alive[unit] = false;
            _gatherPhase[unit] = GatherIdle;
            _buildJob[unit] = -1;
            int settled = GetSettlers(carrier) + 1;
            if (settled < settlement.Needed)
            {
                _settlers[carrier] = settled;
                return;
            }

            _settlers.Remove(carrier);
            foreach ((int other, int to) in new List<KeyValuePair<int, int>>(_boarding))
            {
                if (to == carrier)
                {
                    // Full: the rest stay citizens.
                    _boarding.Remove(other);
                    _boardingClosest.Remove(other);
                    _waypoints[other].Clear();
                    _waypointIndex[other] = 0;
                }
            }

            BecomeBuilding(carrier, settlement.Becomes);
            return;
        }

        if (_garrisonFire.Contains(type) && _attackDamage[unit] > 0)
        {
            // My reading of "add their firepower": each one inside adds its own damage per
            // second to the building's shots, at the building's rate of fire.
            int added = Math.Max(1, (int)((long)_attackDamage[unit] * _cooldownTicks[carrier] / Math.Max(1, _cooldownTicks[unit])));
            _fireAdded[unit] = added;
            _attackDamage[carrier] += added;
        }
    }

    /// <summary>What happens as a unit comes out: its fire leaves the tower, and a citizen the bell sent home goes back to work.</summary>
    private void OnWentAshore(int unit, int carrier)
    {
        if (_fireAdded.Remove(unit, out int added) && carrier >= 0 && carrier < _alive.Count)
        {
            _attackDamage[carrier] = Math.Max(0, _attackDamage[carrier] - added);
            if (_attackDamage[carrier] == 0)
            {
                _target[carrier] = -1;
            }
        }

        if (_bellJobs.Remove(unit, out int site) && _alive[unit])
        {
            BackToWork(unit, site);
        }
    }

    /// <summary>A citizen takes up the site it worked at before the bell, or one like it.</summary>
    private void BackToWork(int unit, int site)
    {
        if (site < 0 || site >= _nodeKind.Count || _carryCapacity[unit] <= 0)
        {
            return;
        }

        if (_nodeAmount[site] <= 0 || !SiteHasRoom(site, unit))
        {
            site = FindNodeLike(unit, site);
            if (site < 0)
            {
                return;
            }
        }

        NoteSiteJoined(unit, site);
        _target[unit] = -1;
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        _gatherNode[unit] = site;
        _walkTried[unit] = false;
        if (_carryKind[unit] != _nodeKind[site])
        {
            _carryAmount[unit] = 0;
        }

        _gatherPhase[unit] = _carryAmount[unit] >= _carryCapacity[unit] ? GatherWalkToDrop : GatherWalkToNode;
    }

    /// <summary>A building becomes another type where it stands (a settlement grown into a town centre).</summary>
    private void BecomeBuilding(int building, int typeId)
    {
        if (!_buildingTypes.TryGetValue(typeId, out BuildingType type))
        {
            return;
        }

        _typeId[building] = typeId;
        int full = Math.Max(1, type.HitPoints * (100 + BuildingPercent(_owner[building], typeId)) / 100);
        _hitPoints[building] = Math.Max(1, (int)((long)_hitPoints[building] * full / Math.Max(1, _maxHitPoints[building])));
        _maxHitPoints[building] = full;
        _sightRange[building] = Fix64.Max(Fix64.Zero, type.SightRange);
        _radius[building] = type.Radius;
    }

    /// <summary>
    /// The Town Bell (<c>TargetUnitId</c> 1): every citizen of the player goes into the nearest
    /// house with room. Return to Work (0): they come out and take up what they did before.
    /// </summary>
    private void RunTownBell(PlayerCommand command)
    {
        int player = command.PlayerId;
        if (command.TargetUnitId == 0)
        {
            foreach (int unit in new List<int>(_bellJobs.Keys))
            {
                if (!_alive[unit] || _owner[unit] != player)
                {
                    continue;
                }

                if (_landedAt.TryGetValue(unit, out int house))
                {
                    StepOut(unit, house);
                    continue;
                }

                // Still on the way home: turn round.
                _boarding.Remove(unit);
                _boardingClosest.Remove(unit);
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _bellJobs.Remove(unit, out int site);
                BackToWork(unit, site);
            }

            return;
        }

        // Room left in each house, counting those already inside or on their way.
        var room = new SortedDictionary<int, int>();
        for (int house = 0; house < _alive.Count; house++)
        {
            if (_alive[house] && _owner[house] == player && _buildLeft[house] == 0 && IsBellHouse(house))
            {
                room[house] = GetTransportCapacity(house) - GetPassengers(house).Count;
            }
        }

        foreach (int to in _boarding.Values)
        {
            if (room.ContainsKey(to))
            {
                room[to]--;
            }
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] != player || _carryCapacity[unit] <= 0 || !MayBoard(unit) || _boarding.ContainsKey(unit))
            {
                continue;
            }

            int best = -1;
            Fix64 bestDistance = Fix64.Zero;
            foreach ((int house, int left) in room)
            {
                if (left <= 0)
                {
                    continue;
                }

                Fix64 distance = new FixVector2(DeltaX(_x[unit], _x[house]), DeltaY(_y[unit], _y[house])).Length;
                if (best < 0 || distance < bestDistance)
                {
                    best = house;
                    bestDistance = distance;
                }
            }

            if (best < 0)
            {
                // Every house is full: the rest stay at work.
                break;
            }

            room[best]--;
            _bellJobs[unit] = _gatherPhase[unit] != GatherIdle ? _gatherNode[unit] : -1;
            _boarding[unit] = best;
            _boardingClosest.Remove(unit);
            _target[unit] = -1;
            _gatherPhase[unit] = GatherIdle;
            _buildJob[unit] = -1;
            WalkToShoreBy(unit, best);
        }
    }

    /// <summary>Puts one occupant on the ground beside its building or vehicle. False when there is nowhere to stand.</summary>
    private bool StepOut(int unit, int carrier)
    {
        if (!Grid.TryFindNearestWalkable(_x[carrier].FloorToInt(), _y[carrier].FloorToInt(), LandingSearchRadius, out int landX, out int landY))
        {
            return false;
        }

        _landedAt.Remove(unit);
        FixVector2 land = NavGrid.CellCenter(landX, landY);
        _x[unit] = land.X;
        _y[unit] = land.Y;
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        OnWentAshore(unit, carrier);
        return true;
    }

    /// <summary>
    /// Those inside something that was destroyed: a ship or aircraft takes them down with it; a
    /// building or land vehicle lets them out where it stood (my reading; the original's help
    /// texts do not say).
    /// </summary>
    private bool EscapesFrom(int carrier) => !IsShip(carrier) && !IsAircraft(carrier);

    private void MixGarrisonState(Action<long> mix)
    {
        mix(_settlers.Count);
        foreach ((int building, int count) in _settlers)
        {
            mix(building);
            mix(count);
        }

        mix(_fireAdded.Count);
        foreach ((int unit, int added) in _fireAdded)
        {
            mix(unit);
            mix(added);
        }

        mix(_bellJobs.Count);
        foreach ((int unit, int site) in _bellJobs)
        {
            mix(unit);
            mix(site);
        }
    }
}
