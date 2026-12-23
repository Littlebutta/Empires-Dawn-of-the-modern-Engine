namespace OpenEDMW.Sim;

/// <summary>
/// Attack Ground: "Order selected units to attack a point on the map." Weapons whose shot
/// bursts (catapults, cannon, artillery, ships' guns) keep firing at a place until told
/// something else, whether or not anything stands there.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, FixVector2> _groundTargets = new();

    /// <summary>True when a unit's weapon can be told to fire at a place: it throws a shot that bursts.</summary>
    public bool CanAttackGround(int unitId) =>
        IsAlive(unitId) && _buildLeft[unitId] == 0 && _attackDamage[unitId] > 0 && _projectileSpeed[unitId] > Fix64.Zero
        && !IsAircraft(unitId) && _carryCapacity[unitId] == 0 && !_trapTypes.ContainsKey(_typeId[unitId])
        && GetWeapon(_typeId[unitId]) is { } weapon && weapon.BlastRadius > Fix64.Zero;

    /// <summary>The place a unit has been told to keep firing at; null for none.</summary>
    public FixVector2? GetGroundTarget(int unitId) => _groundTargets.TryGetValue(unitId, out FixVector2 at) ? at : null;

    /// <summary>Carries out <see cref="CommandType.AttackGround"/> for every chosen unit whose weapon allows it.</summary>
    private void RunAttackGround(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!CanAttackGround(unit) || _owner[unit] != command.PlayerId || IsStowed(unit) || _missileTargets.ContainsKey(unit))
            {
                continue;
            }

            ForgetStandingOrders(unit);
            _groundTargets[unit] = command.Target;
            _target[unit] = -1;
            _swingLeft[unit] = 0;
            _repathLeft[unit] = 0;
            _buildJob[unit] = -1;
        }
    }

    /// <summary>Any other order ends the firing at a place.</summary>
    private void ForgetGroundTargets(PlayerCommand command)
    {
        if (_groundTargets.Count == 0 || command.Type is CommandType.AttackGround or CommandType.SetStance or CommandType.Shield or CommandType.AutoAbility or CommandType.Cheat)
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            _groundTargets.Remove(unit);
        }
    }

    /// <summary>
    /// A unit's turn while it has a place to fire at: it moves into range if it must and can,
    /// turns its gun there and fires whenever it is loaded. True when the turn was used.
    /// </summary>
    private bool GroundAttackStep(int unit)
    {
        if (_groundTargets.Count == 0 || !_groundTargets.TryGetValue(unit, out FixVector2 at))
        {
            return false;
        }

        if (!CanAttackGround(unit) || IsPanicked(unit) || IsUnarmedHere(unit))
        {
            _groundTargets.Remove(unit);
            _swingLeft[unit] = 0;
            return false;
        }

        var delta = new FixVector2(DeltaX(_x[unit], at.X), DeltaY(_y[unit], at.Y));
        Fix64 gap = delta.Length;
        if (TooClose(unit, gap))
        {
            // Inside the gun's shortest range: it cannot fire there from here.
            _groundTargets.Remove(unit);
            _swingLeft[unit] = 0;
            return true;
        }

        if (gap > RangeOf(unit))
        {
            _swingLeft[unit] = 0;
            if (_speedPerTick[unit] <= Fix64.Zero || IsBombarding(unit))
            {
                // Things that cannot move give up on a place out of reach.
                _groundTargets.Remove(unit);
            }
            else if (_repathLeft[unit] > 0 && IsMoving(unit))
            {
                _repathLeft[unit]--;
            }
            else
            {
                _repathLeft[unit] = ChaseRepathWait(unit);
                if (!TryPathTo(unit, at.X.FloorToInt(), at.Y.FloorToInt()))
                {
                    _groundTargets.Remove(unit);
                }
            }

            return true;
        }

        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        bool aimed = AimAt(unit, delta);
        Face(unit, delta);
        if (_swingLeft[unit] > 0)
        {
            _swingLeft[unit]--;
            if (_swingLeft[unit] == 0)
            {
                FireAtGround(unit, at, gap);
            }

            return true;
        }

        if (_cooldownLeft[unit] == 0 && aimed && HasShotReady(unit))
        {
            _lastAttackTick[unit] = Tick;
            if (_windupTicks[unit] == 0)
            {
                FireAtGround(unit, at, gap);
            }
            else
            {
                _swingLeft[unit] = _windupTicks[unit];
            }
        }

        return true;
    }

    private void FireAtGround(int unit, FixVector2 at, Fix64 gap)
    {
        _cooldownLeft[unit] = _cooldownTicks[unit];
        UseMagazine(unit);
        OnSubmarineFired(unit);
        OnCloakedFired(unit);
        WeaponInfo weapon = GetWeapon(_typeId[unit])!.Value;
        Fix64 blast = weapon.BlastRadius;
        int flight = ShotFlightTicks(unit, gap, new FixVector2(_x[unit], _y[unit]), at);
        int shotDamage = AttackOf(unit);
        if (IsBombarding(unit))
        {
            shotDamage = shotDamage * BombardDamagePercent / 100;
            blast = Fix64.Max(blast, BombardBlast);
            flight += flight / 2;
        }

        _projectiles.Add(new Projectile(unit, unit, _projectileType[unit], new FixVector2(_x[unit], _y[unit]), Tick, Tick + flight, shotDamage)
        {
            TargetAt = at,
            WeaponClass = weapon.WeaponClass,
            BlastRadius = blast,
            BlastEdgePercent = weapon.BlastEdgePercent,
            Owner = _owner[unit],
            AtGround = true,
        });
    }

    private void MixGroundAttackState(Action<long> mix)
    {
        mix(_groundTargets.Count);
        foreach ((int unit, FixVector2 at) in _groundTargets)
        {
            mix(unit);
            mix(at.X.Raw);
            mix(at.Y.Raw);
        }
    }
}
