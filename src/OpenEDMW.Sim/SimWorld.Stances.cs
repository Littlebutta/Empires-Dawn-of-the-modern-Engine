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

    /// <summary>True while a unit walks somewhere fighting on the way (attack-move or patrol).</summary>
    public bool IsMarching(int unitId) => _marchTo.ContainsKey(unitId);

    /// <summary>True while a unit patrols.</summary>
    public bool IsPatrolling(int unitId) => _patrolBack.ContainsKey(unitId);

    /// <summary>True while a unit explores.</summary>
    public bool IsExploring(int unitId) => _exploring.Contains(unitId);

    /// <summary>Two unit types are modes of one unit (the game's object table, +964); the Change Mode order swaps them.</summary>
    public void DefineModeChange(int typeId, int otherTypeId)
    {
        if (typeId != otherTypeId)
        {
            _modeOf[typeId] = otherTypeId;
        }
    }

    /// <summary>The other mode of a unit type; -1 when it has none.</summary>
    public int GetOtherMode(int typeId) => _modeOf.TryGetValue(typeId, out int other) ? other : -1;

    /// <summary>A new order of the player's own forgets marching, patrols, exploring and guarding.</summary>
    private void ForgetStandingOrders(int unit)
    {
        _toldToAttack.Remove(unit);
        _marchTo.Remove(unit);
        _patrolBack.Remove(unit);
        _exploring.Remove(unit);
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
                    if ((UnitStance)_stance[unit] == UnitStance.Guard)
                    {
                        _guardSpot[unit] = new FixVector2(_x[unit], _y[unit]);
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
                    ChangeMode(unit, other);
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
    }

    /// <summary>
    /// Once a tick: marching units walk on once their fight is over, patrols turn at each end,
    /// explorers pick the next unseen ground, and guards go back to their spot.
    /// </summary>
    private void StepStandingOrders()
    {
        if (_toldToAttack.Count > 0)
        {
            _toldToAttack.RemoveWhere(unit => !_alive[unit] || _target[unit] < 0);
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

            if (_target[unit] < 0 && !IsMoving(unit) && away > ArriveReach && (Tick + unit) % AcquireIntervalTicks == 0)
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
        GetStance(unit) != UnitStance.Scout && (GetStance(unit) != UnitStance.Passive || _marchTo.ContainsKey(unit)) && (!IsMoving(unit) || _marchTo.ContainsKey(unit) || _exploring.Contains(unit) || _circling.ContainsKey(unit));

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

        mix(_toldToAttack.Count);
        mix(_patrolBack.Count);
        mix(_exploring.Count);
        mix(_guardSpot.Count);
    }
}
