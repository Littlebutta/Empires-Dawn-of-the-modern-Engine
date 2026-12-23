namespace OpenEDMW.Sim;

/// <summary>
/// The unit commands of the game's action buttons: stances (aggressive, stand ground, guard,
/// scout), attack-move, patrol, explore, and the change of mode some units have (a machine gun
/// team digging in, a gun switching between two kinds of fire).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How far a guard goes after an enemy before it comes back to its spot, in tiles.</summary>
    private static readonly Fix64 GuardLeash = Fix64.FromInt(6);

    private static readonly Fix64 ArriveReach = Fix64.FromRatio(3, 2);

    private readonly SortedDictionary<int, int> _stance = new();
    private readonly SortedDictionary<int, FixVector2> _marchTo = new();
    private readonly SortedDictionary<int, FixVector2> _patrolBack = new();
    private readonly SortedDictionary<int, FixVector2> _guardSpot = new();
    private readonly SortedSet<int> _exploring = new();
    private readonly SortedDictionary<int, int> _modeOf = new();

    /// <summary>Units whose target the player picked; even a unit standing its ground chases those.</summary>
    private readonly SortedSet<int> _toldToAttack = new();

    /// <summary>How a unit behaves on its own.</summary>
    public UnitStance GetStance(int unitId) =>
        _stance.TryGetValue(unitId, out int stance) ? (UnitStance)stance
        : unitId >= 0 && unitId < _typeId.Count && _defaultStance.TryGetValue(_typeId[unitId], out int byType) ? (UnitStance)byType
        : UnitStance.Aggressive;

    private readonly SortedDictionary<int, int> _defaultStance = new();

    /// <summary>
    /// The behaviour units of a type start in, from the game's object table: submarines and
    /// anti-aircraft guns stand their ground, a sergeant guards, rocket launchers hold their fire.
    /// </summary>
    public void DefineDefaultStance(int typeId, UnitStance stance)
    {
        if (stance == UnitStance.Aggressive)
        {
            _defaultStance.Remove(typeId);
        }
        else
        {
            _defaultStance[typeId] = (int)stance;
        }
    }

    /// <summary>
    /// Each player's "Default Unit Behavior" (the original's Game Settings, Interface tab), by
    /// player: the behaviour their buildings' new soldiers start in. A player who sent none (the
    /// computer players) leaves each type's own.
    /// </summary>
    private readonly SortedDictionary<int, int> _playerDefaultStance = new();

    /// <summary>The unit types a player's default behaviour is for (<see cref="DefineTakesDefaultStance"/>).</summary>
    private readonly SortedSet<int> _takesDefaultStance = new();

    /// <summary>Guards walking where they were sent: they guard the place they stop at, not the one they left.</summary>
    private readonly SortedSet<int> _guardMoving = new();

    /// <summary>Units to take out of one of the sets above, kept from tick to tick (none of it is game state).</summary>
    private readonly List<int> _leavingSet = new();

    /// <summary>
    /// New units of a type start in their player's default behaviour. In the original
    /// (Empires_DMW.exe 0x702b26, as a building finishes a unit) these are the types with the
    /// "Set Unit Behavior" button that are not in the unit set "Invalid Units For Default Unit
    /// Behavior" (citizens, priests and prophets, transports, carriers, the drummer, the surgeon,
    /// the Katyusha, the Cho-ku-nu and a few more).
    /// </summary>
    public void DefineTakesDefaultStance(int typeId) => _takesDefaultStance.Add(typeId);

    /// <summary>The behaviour a player's new soldiers start in, or null when the player set none.</summary>
    public UnitStance? GetDefaultStance(int player) =>
        _playerDefaultStance.TryGetValue(player, out int stance) ? (UnitStance)stance : null;

    /// <summary>
    /// Sets a player's default behaviour. The original's list offers Aggressive, Stand Ground,
    /// Guard and Scout; anything else is turned away.
    /// </summary>
    private void SetDefaultStance(int player, int stance)
    {
        if (player <= NeutralPlayer || (UnitStance)stance is not (UnitStance.Aggressive or UnitStance.StandGround or UnitStance.Guard or UnitStance.Scout))
        {
            return;
        }

        _playerDefaultStance[player] = stance;
    }

    /// <summary>A unit a building has just finished takes its player's default behaviour, when its type is one that does.</summary>
    private void TakeDefaultStance(int unit)
    {
        if (!_takesDefaultStance.Contains(_typeId[unit]) || !_playerDefaultStance.TryGetValue(_owner[unit], out int stance))
        {
            return;
        }

        _stance[unit] = stance;
        if ((UnitStance)stance == UnitStance.Guard)
        {
            _guardSpot[unit] = new FixVector2(_x[unit], _y[unit]);
        }
    }

    /// <summary>A guard sent somewhere guards the place where it stops (checked once it has).</summary>
    private void GuardWhereStopped(int unit)
    {
        if (_guardSpot.ContainsKey(unit) && GetStance(unit) == UnitStance.Guard)
        {
            _guardMoving.Add(unit);
        }
    }

    /// <summary>True while a unit walks somewhere fighting on the way (attack-move or patrol).</summary>
    public bool IsMarching(int unitId) => _marchTo.ContainsKey(unitId);

    /// <summary>True while a unit patrols.</summary>
    public bool IsPatrolling(int unitId) => _patrolBack.ContainsKey(unitId);

    /// <summary>True while a unit explores.</summary>
    public bool IsExploring(int unitId) => _exploring.Contains(unitId);

    private readonly SortedDictionary<int, int> _modeTicks = new();
    private readonly SortedDictionary<int, (int To, int At)> _changingMode = new();
    private readonly SortedDictionary<int, int> _coverPercent = new();

    /// <summary>
    /// Two unit types are modes of one unit (the game's object table, +964); the Change Mode
    /// order swaps them. <paramref name="ticks"/> is how long a unit of the first type takes to
    /// become the other (digging in takes five seconds); it neither moves nor fights meanwhile,
    /// and any new order calls the change off.
    /// </summary>
    public void DefineModeChange(int typeId, int otherTypeId, int ticks = 0)
    {
        if (typeId != otherTypeId)
        {
            _modeOf[typeId] = otherTypeId;
            _modeTicks[typeId] = Math.Max(0, ticks);
        }
    }

    /// <summary>
    /// A type under cover (dug in, behind sandbags or a pavise): shots from afar lose this
    /// percent of their damage against it. Blows in hand-to-hand fighting do not.
    /// </summary>
    public void DefineCover(int typeId, int percent)
    {
        if (percent <= 0)
        {
            _coverPercent.Remove(typeId);
        }
        else
        {
            _coverPercent[typeId] = Math.Min(percent, 99);
        }
    }

    /// <summary>The percent of a shot's damage a unit's cover keeps off; 0 for none.</summary>
    public int GetCoverPercent(int unitId) => IsAlive(unitId) && _coverPercent.TryGetValue(_typeId[unitId], out int percent) ? percent : 0;

    /// <summary>True while a unit is busy changing its mode; with how far along it is, in thousandths.</summary>
    public bool IsChangingMode(int unitId) => _changingMode.ContainsKey(unitId);

    /// <summary>How far a unit is with changing its mode, in thousandths; 0 when it is not changing.</summary>
    public int GetModeChangePermille(int unitId)
    {
        if (!_changingMode.TryGetValue(unitId, out (int To, int At) change) || !_modeTicks.TryGetValue(_typeId[unitId], out int ticks) || ticks <= 0)
        {
            return 0;
        }

        return Math.Clamp(1000 - ((change.At - Tick) * 1000 / ticks), 0, 1000);
    }

    /// <summary>Starts a unit's change of mode, or makes it at once when its type takes no time.</summary>
    private void BeginModeChange(int unit, int to)
    {
        int ticks = _modeTicks.TryGetValue(_typeId[unit], out int wait) ? wait : 0;
        if (ticks <= 0)
        {
            ChangeMode(unit, to);
            return;
        }

        if (_changingMode.ContainsKey(unit))
        {
            return;
        }

        ForgetStandingOrders(unit);
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        _target[unit] = -1;
        _swingLeft[unit] = 0;
        _cooldownLeft[unit] = Math.Max(_cooldownLeft[unit], ticks);
        _changingMode[unit] = (to, Tick + ticks);
    }

    /// <summary>Once a tick: units whose change of mode is due become their other mode.</summary>
    private void StepModeChanges()
    {
        if (_changingMode.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_changingMode.Keys))
        {
            (int to, int at) = _changingMode[unit];
            if (!_alive[unit])
            {
                _changingMode.Remove(unit);
            }
            else if (Tick >= at)
            {
                _changingMode.Remove(unit);
                ChangeMode(unit, to);
            }
            else if (IsMoving(unit))
            {
                // Pushed into walking by something other than an order: stay put until done.
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
            }
        }
    }

    /// <summary>
    /// True for a unit that can set up: it moves, and its other mode stands still (a field gun
    /// that digs in to fire high, a machine gun team that entrenches).
    /// </summary>
    public bool CanSetUp(int unitId) =>
        IsAlive(unitId) && _modeOf.TryGetValue(_typeId[unitId], out int other) && _unitTypes.TryGetValue(other, out UnitType set)
        && set.SpeedPerSecond <= Fix64.Zero && _speedPerTick[unitId] > Fix64.Zero;

    /// <summary>True for a unit that is set up: it stands still, and its other mode moves.</summary>
    public bool IsSetUp(int unitId) =>
        IsAlive(unitId) && _modeOf.TryGetValue(_typeId[unitId], out int other) && _unitTypes.TryGetValue(other, out UnitType walking)
        && walking.SpeedPerSecond > Fix64.Zero && _speedPerTick[unitId] <= Fix64.Zero;

    /// <summary>The other mode of a unit type; -1 when it has none.</summary>
    public int GetOtherMode(int typeId) => _modeOf.TryGetValue(typeId, out int other) ? other : -1;

    /// <summary>A new order of the player's own forgets marching, patrols, exploring and guarding.</summary>
    private void ForgetStandingOrders(int unit)
    {
        _toldToAttack.Remove(unit);
        _marchTo.Remove(unit);
        _patrolBack.Remove(unit);
        _exploring.Remove(unit);
        _changingMode.Remove(unit);
        if (GetStance(unit) == UnitStance.Guard)
        {
            _guardSpot[unit] = new FixVector2(_x[unit], _y[unit]);
        }
    }

    private bool IsOwnFighter(int unit, int player) =>
        IsAlive(unit) && _owner[unit] == player && _speedPerTick[unit] > Fix64.Zero && !_buildingTypes.ContainsKey(_typeId[unit]);

    private void RunStandingOrder(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            switch (command.Type)
            {
                case CommandType.SetStance when IsAlive(unit) && _owner[unit] == command.PlayerId && !_buildingTypes.ContainsKey(_typeId[unit]):
                    _stance[unit] = Math.Clamp(command.TargetUnitId, 0, 3);
                    _guardMoving.Remove(unit);
                    if ((UnitStance)_stance[unit] == UnitStance.Guard)
                    {
                        _guardSpot[unit] = new FixVector2(_x[unit], _y[unit]);
                        if (IsMoving(unit) && _target[unit] < 0)
                        {
                            // Told to guard on the way: it guards where it stops.
                            _guardMoving.Add(unit);
                        }
                    }
                    else
                    {
                        _guardSpot.Remove(unit);
                    }

                    if ((UnitStance)_stance[unit] == UnitStance.Scout)
                    {
                        _target[unit] = -1;
                    }

                    break;
                case CommandType.AttackMove or CommandType.Patrol when IsOwnFighter(unit, command.PlayerId):
                    ForgetStandingOrders(unit);
                    _gatherPhase[unit] = GatherIdle;
                    _buildJob[unit] = -1;
                    _target[unit] = -1;
                    _marchTo[unit] = command.Target;
                    if (command.Type == CommandType.Patrol)
                    {
                        _patrolBack[unit] = new FixVector2(_x[unit], _y[unit]);
                    }

                    _waypoints[unit].Clear();
                    _waypointIndex[unit] = 0;
                    break;
                case CommandType.Explore when IsOwnFighter(unit, command.PlayerId):
                    ForgetStandingOrders(unit);
                    _gatherPhase[unit] = GatherIdle;
                    _buildJob[unit] = -1;
                    _target[unit] = -1;
                    _exploring.Add(unit);
                    break;
                case CommandType.ChangeMode when IsAlive(unit) && _owner[unit] == command.PlayerId && _modeOf.TryGetValue(_typeId[unit], out int other):
                    BeginModeChange(unit, other);
                    break;
            }
        }
    }

    /// <summary>A unit becomes its other mode in place: its speed, strength and reach are the new type's.</summary>
    private void ChangeMode(int unit, int to)
    {
        if (!_unitTypes.TryGetValue(to, out UnitType type))
        {
            return;
        }

        ForgetStandingOrders(unit);
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        _target[unit] = -1;
        _swingLeft[unit] = 0;
        _typeId[unit] = to;
        int full = Math.Max(1, type.Stats.HitPoints);
        _hitPoints[unit] = Math.Max(1, (int)((long)_hitPoints[unit] * full / Math.Max(1, _maxHitPoints[unit])));
        _maxHitPoints[unit] = full;
        _speedPerTick[unit] = Fix64.Max(Fix64.Zero, type.SpeedPerSecond) / Fix64.FromInt(TicksPerSecond);
        _attackDamage[unit] = Math.Max(0, type.Stats.AttackDamage);
        _attackRange[unit] = Fix64.Max(MeleeReach, type.Stats.AttackRange);
        _sightRange[unit] = Fix64.Max(Fix64.Zero, type.Stats.SightRange);
        _cooldownTicks[unit] = Math.Max(1, type.Stats.AttackCooldownTicks);
        _cooldownLeft[unit] = Math.Min(_cooldownLeft[unit], _cooldownTicks[unit]);
        _windupTicks[unit] = Math.Max(0, type.Stats.AttackWindupTicks);
        _projectileSpeed[unit] = Fix64.Max(Fix64.Zero, type.Stats.ProjectileSpeedPerTick);
        _projectileType[unit] = type.Stats.ProjectileType;

        // What its player's researches add goes with the unit into its other mode.
        ApplyInnovation(unit);
        OnModeChanged(unit, to);
    }

    /// <summary>
    /// Once a tick: marching units walk on once their fight is over, patrols turn at each end,
    /// explorers pick the next unseen ground, and guards go back to their spot.
    /// </summary>
    private void StepStandingOrders()
    {
        // Looked through and then taken out one by one: RemoveWhere made a queue and a list in every
        // tick, and walked the whole set even when nothing left it.
        if (_toldToAttack.Count > 0)
        {
            foreach (int unit in _toldToAttack)
            {
                if (!_alive[unit] || _target[unit] < 0)
                {
                    _leavingSet.Add(unit);
                }
            }

            foreach (int unit in _leavingSet)
            {
                _toldToAttack.Remove(unit);
            }

            _leavingSet.Clear();
        }

        if (_guardMoving.Count > 0)
        {
            foreach (int unit in _guardMoving)
            {
                if (!_guardSpot.ContainsKey(unit))
                {
                    _leavingSet.Add(unit);
                }
            }

            foreach (int unit in _leavingSet)
            {
                _guardMoving.Remove(unit);
            }

            _leavingSet.Clear();
        }

        if (_marchTo.Count == 0 && _exploring.Count == 0 && _guardSpot.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_marchTo.Keys))
        {
            if (!_alive[unit])
            {
                _marchTo.Remove(unit);
                _patrolBack.Remove(unit);
                continue;
            }

            if (_target[unit] >= 0 || IsMoving(unit))
            {
                continue;
            }

            FixVector2 goal = _marchTo[unit];
            if (new FixVector2(DeltaX(_x[unit], goal.X), DeltaY(_y[unit], goal.Y)).Length <= ArriveReach)
            {
                if (_patrolBack.TryGetValue(unit, out FixVector2 back))
                {
                    _patrolBack[unit] = goal;
                    _marchTo[unit] = back;
                }
                else
                {
                    _marchTo.Remove(unit);
                }

                continue;
            }

            if ((Tick + unit) % AcquireIntervalTicks == 0 && !TryPathTo(unit, goal.X.FloorToInt(), goal.Y.FloorToInt()))
            {
                _marchTo.Remove(unit);
                _patrolBack.Remove(unit);
            }
        }

        foreach (int unit in new List<int>(_exploring))
        {
            if (!_alive[unit])
            {
                _exploring.Remove(unit);
                continue;
            }

            if (_target[unit] >= 0 || IsMoving(unit) || (Tick + unit) % AcquireIntervalTicks != 0)
            {
                continue;
            }

            if (!FindUnexplored(unit, out int cellX, out int cellY) || !TryPathTo(unit, cellX, cellY))
            {
                _exploring.Remove(unit);
            }
        }

        foreach ((int unit, FixVector2 spot) in new List<KeyValuePair<int, FixVector2>>(_guardSpot))
        {
            if (!_alive[unit] || GetStance(unit) != UnitStance.Guard)
            {
                _guardSpot.Remove(unit);
                _guardMoving.Remove(unit);
                continue;
            }

            if (_guardMoving.Contains(unit))
            {
                // Sent somewhere: once there (its waiting orders done too), that is its post.
                if (!IsMoving(unit) && _target[unit] < 0 && !_queuedOrders.ContainsKey(unit))
                {
                    _guardSpot[unit] = new FixVector2(_x[unit], _y[unit]);
                    _guardMoving.Remove(unit);
                }

                continue;
            }

            Fix64 away = new FixVector2(DeltaX(_x[unit], spot.X), DeltaY(_y[unit], spot.Y)).Length;
            if (away > GuardLeash && _target[unit] >= 0)
            {
                // Too far from the spot: let the enemy go and come back.
                _target[unit] = -1;
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
            }

            if (_target[unit] < 0 && !IsMoving(unit) && !_casts.ContainsKey(unit) && away > ArriveReach && (Tick + unit) % AcquireIntervalTicks == 0)
            {
                TryPathTo(unit, spot.X.FloorToInt(), spot.Y.FloorToInt());
            }
        }
    }

    /// <summary>The nearest cell the unit's player has not seen yet, searched in growing squares.</summary>
    private bool FindUnexplored(int unit, out int cellX, out int cellY)
    {
        int x0 = _x[unit].FloorToInt();
        int y0 = _y[unit].FloorToInt();
        int most = Wraps ? (Math.Max(Grid.Width, Grid.Height) / 2) + 1 : Math.Max(Grid.Width, Grid.Height);
        for (int radius = 1; radius < most; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius)
                    {
                        continue;
                    }

                    int x = Grid.WrapX(x0 + dx);
                    int y = Grid.WrapY(y0 + dy);
                    if (x >= 0 && y >= 0 && x < Grid.Width && y < Grid.Height && Grid.IsWalkable(x, y)
                        && !IsTileExplored(_owner[unit], x, y) && Grid.GetRegion(x, y) == Grid.GetRegion(x0, y0))
                    {
                        cellX = x;
                        cellY = y;
                        return true;
                    }
                }
            }
        }

        cellX = x0;
        cellY = y0;
        return false;
    }

    /// <summary>
    /// True when a unit may look for enemies on its own: scouts never do, units holding their fire
    /// only on an attack-move; marching units do even on the move.
    /// </summary>
    private bool MayAcquire(int unit) =>
        GetStance(unit) != UnitStance.Scout && (GetStance(unit) != UnitStance.Passive || _marchTo.ContainsKey(unit)) && (!IsMoving(unit) || _marchTo.ContainsKey(unit) || _exploring.Contains(unit) || _circling.ContainsKey(unit)) && !IsUnarmedHere(unit);

    private void MixStanceState(Action<long> mix)
    {
        foreach ((int unit, int stance) in _stance)
        {
            mix(unit);
            mix(stance);
        }

        foreach ((int unit, FixVector2 goal) in _marchTo)
        {
            mix(unit);
            mix(goal.X.Raw);
            mix(goal.Y.Raw);
        }

        foreach (SortedSet<int> units in new[] { _toldToAttack, _exploring })
        {
            mix(units.Count);
            foreach (int unit in units)
            {
                mix(unit);
            }
        }

        foreach (SortedDictionary<int, FixVector2> spots in new[] { _patrolBack, _guardSpot })
        {
            mix(spots.Count);
            foreach ((int unit, FixVector2 spot) in spots)
            {
                mix(unit);
                mix(spot.X.Raw);
                mix(spot.Y.Raw);
            }
        }

        if (_guardMoving.Count > 0 || _playerDefaultStance.Count > 0)
        {
            mix(_guardMoving.Count);
            foreach (int unit in _guardMoving)
            {
                mix(unit);
            }

            foreach ((int player, int stance) in _playerDefaultStance)
            {
                mix(player);
                mix(stance);
            }
        }

        mix(_changingMode.Count);
        foreach ((int unit, (int to, int at)) in _changingMode)
        {
            mix(unit);
            mix(to);
            mix(at);
        }

        mix(_powerSpent.Count);
        foreach ((int unit, Fix64 spent) in _powerSpent)
        {
            mix(unit);
            mix(spent.Raw);
        }

        mix(_hastened.Count);
        foreach ((int unit, (int until, int percent)) in _hastened)
        {
            mix(unit);
            mix(until);
            mix(percent);
        }

        mix(_heartened.Count);
        foreach ((int unit, (int until, int percent)) in _heartened)
        {
            mix(unit);
            mix(until);
            mix(percent);
        }
    }
}
