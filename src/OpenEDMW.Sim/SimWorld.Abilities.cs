namespace OpenEDMW.Sim;

/// <summary>What a unit ability does when it is used.</summary>
public enum AbilityKind
{
    /// <summary>One or more shots at a unit or a place: a blast, a share of the target's hit points, a fire that burns on.</summary>
    Shell = 0,

    /// <summary>A shot that leaves a cloud: it hurts, slows or blinds the other side's units inside it for a while.</summary>
    Cloud = 1,

    /// <summary>A blow that hurts every enemy unit around the caster.</summary>
    Whirl = 2,

    /// <summary>The caster, or the caster's side around it, moves, hits or holds out better for a while.</summary>
    Boost = 3,

    /// <summary>For a while each of the caster's blows lands on every enemy beside it, and harder.</summary>
    Trample = 4,

    /// <summary>One heavy blow on an enemy unit beside the caster.</summary>
    Ram = 5,

    /// <summary>Enemy units around the target cannot move for a while.</summary>
    Hold = 6,

    /// <summary>Enemy units around the target sicken: they lose hit points for a while, and may pass it on.</summary>
    Sicken = 7,

    /// <summary>Shocks that take a share of the hit points of the other side's buildings around the target.</summary>
    Quake = 8,

    /// <summary>For a while rocks rain on the other side's units and buildings around the target.</summary>
    Volcano = 9,

    /// <summary>A charge on an enemy building or vehicle that goes off after its fuse.</summary>
    Bomb = 10,

    /// <summary>Buries a mine under rubble: nobody can mine it for a while.</summary>
    Rubble = 11,

    /// <summary>After a while beside it, an enemy building changes sides.</summary>
    Capture = 12,

    /// <summary>Brings back a unit of the caster's side that fell near the target a short while ago.</summary>
    Revive = 13,

    /// <summary>For a while the caster detects stealthy units and submarines around it.</summary>
    Detect = 14,

    /// <summary>Shells fall around the target for a while, as long as the caster stays where it is.</summary>
    Barrage = 15,

    /// <summary>The other side's units around the target strike more weakly for a while (leaflets).</summary>
    Weaken = 16,
}

/// <summary>What an ability is aimed at.</summary>
public enum AbilityTarget
{
    /// <summary>Nothing: it works on or around the caster.</summary>
    None = 0,

    /// <summary>A place on the map.</summary>
    Ground = 1,

    /// <summary>A unit or building of another side.</summary>
    Enemy = 2,

    /// <summary>A unit of the caster's own player.</summary>
    Friend = 3,

    /// <summary>A resource site.</summary>
    Node = 4,
}

/// <summary>
/// A unit ability, as the game's ability table describes it: what it costs, how far it reaches,
/// how long it lasts. Which numbers a kind uses is noted on each.
/// </summary>
/// <param name="Id">Number of the ability (its entry in the technology table), above zero.</param>
/// <param name="Kind">What it does.</param>
/// <param name="Target">What it is aimed at.</param>
public sealed record AbilityDefinition(int Id, AbilityKind Kind, AbilityTarget Target)
{
    /// <summary>Power the caster pays.</summary>
    public int Power { get; init; }

    /// <summary>Wood the player pays.</summary>
    public int Wood { get; init; }

    /// <summary>Gold the player pays.</summary>
    public int Gold { get; init; }

    /// <summary>How far from the caster the target may be, in tiles; zero for the reach of the caster's own weapon.</summary>
    public Fix64 Range { get; init; }

    /// <summary>How far around the target (or the caster) it works, in tiles.</summary>
    public Fix64 Radius { get; init; }

    /// <summary>How long its effect lasts, in ticks.</summary>
    public int DurationTicks { get; init; }

    /// <summary>For a bomb its fuse, for a capture the time it takes, in ticks.</summary>
    public int DelayTicks { get; init; }

    /// <summary>Hit points each shot or blow takes off.</summary>
    public int Damage { get; init; }

    /// <summary>
    /// Share of the target's full hit points taken off, in percent. For a revived unit, the share
    /// of its hit points it comes back with.
    /// </summary>
    public int SharePercent { get; init; }

    /// <summary>How many shots or shocks.</summary>
    public int Shots { get; init; } = 1;

    /// <summary>How far from the aiming point the shots of a spread land, in tiles.</summary>
    public Fix64 Spread { get; init; }

    /// <summary>Radius of each shot's blast, in tiles; zero for a shot that hurts only its target.</summary>
    public Fix64 BlastRadius { get; init; }

    /// <summary>Share of the damage dealt at the rim of the blast, in percent.</summary>
    public int BlastEdgePercent { get; init; } = 100;

    /// <summary>Object type of the shot, for the view; 0 for none.</summary>
    public int ProjectileType { get; init; }

    /// <summary>How fast the shot flies, in tiles a tick; zero for one that lands at once.</summary>
    public Fix64 ProjectileSpeedPerTick { get; init; }

    /// <summary>Weapon class of the shot (a column of the family damage table); -1 when unknown.</summary>
    public int WeaponClass { get; init; } = -1;

    /// <summary>Hit points a fire, sickness or cloud takes off each time.</summary>
    public int TickDamage { get; init; }

    /// <summary>Ticks between those losses.</summary>
    public int TickEvery { get; init; }

    /// <summary>Chance, in percent, that a sick unit passes its sickness to a neighbour each time it hurts.</summary>
    public int SpreadPercent { get; init; }

    /// <summary>Speed of the units it works on, in percent of their own.</summary>
    public int SpeedPercent { get; init; } = 100;

    /// <summary>Strength of their blows, in percent.</summary>
    public int AttackPercent { get; init; } = 100;

    /// <summary>How fast they strike again, in percent.</summary>
    public int HastePercent { get; init; } = 100;

    /// <summary>Damage they take, in percent.</summary>
    public int DamageTakenPercent { get; init; } = 100;

    /// <summary>How far they see and shoot, in percent (a smokescreen).</summary>
    public int SightPercent { get; init; } = 100;

    /// <summary>True when the held units are also too frightened to fight.</summary>
    public bool Frightens { get; init; }

    /// <summary>True when the friendly target dies for the others' sake (Encouragement).</summary>
    public bool Sacrifice { get; init; }

    /// <summary>The caster does not live through its own ability (the Revolutionary's bomb). Its blast reaches buildings too.</summary>
    public bool CasterDies { get; init; }

    /// <summary>The unit types it can be aimed at and works on; null for any.</summary>
    public IReadOnlySet<int>? TargetTypes { get; init; }
}

/// <summary>
/// Unit abilities: the "Cal-" entries of the game's technology table that a unit uses from a
/// button for Power (a Highlander's Whirling Thunder, a Sergeant's Panzerfaust, a Cardinal's
/// Plague). The table gives each its price, range, radius and duration; what the other numbers
/// mean is not labelled, and each use of them is noted where it is defined.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How close to the clicked place a unit must be to be taken as the target, in tiles.</summary>
    private static readonly Fix64 AbilityPickReach = Fix64.FromInt(2);

    /// <summary>How long after it fell a unit can still be brought back.</summary>
    private const int FallenTicks = 30 * TicksPerSecond;

    private const int MostFallen = 64;

    /// <summary>A use of an ability, for the view to show and sound.</summary>
    /// <param name="Player">Who used it.</param>
    /// <param name="AbilityId">Which.</param>
    /// <param name="Caster">The unit that used it.</param>
    /// <param name="At">Where it was aimed (the caster's place when it has no target).</param>
    /// <param name="Tick">When.</param>
    public readonly record struct AbilityUse(int Player, int AbilityId, int Caster, FixVector2 At, int Tick);

    /// <summary>A lasting effect on a patch of ground: a cloud, a rain of rocks, an earthquake, a barrage.</summary>
    /// <param name="AbilityId">The ability that made it.</param>
    /// <param name="Owner">The player it belongs to; it spares that player's side.</param>
    /// <param name="Caster">The unit that made it.</param>
    /// <param name="Centre">Where it is.</param>
    /// <param name="From">The tick it began.</param>
    /// <param name="Until">The tick it ends.</param>
    /// <param name="CasterAt">Where the caster stood (a barrage ends when it moves away).</param>
    public readonly record struct AbilityZone(int AbilityId, int Owner, int Caster, FixVector2 Centre, int From, int Until, FixVector2 CasterAt);

    private readonly record struct Cast(int AbilityId, FixVector2 At, int Target, int Node);

    private readonly record struct Boost(int Until, int Speed, int Attack, int Haste, int Taken);

    private readonly record struct Burn(int From, int Until, int Damage, int Every, int Spread, int By);

    private readonly record struct Fuse(int AbilityId, int Caster, int Target, int At, int Owner);

    private readonly record struct Fallen(int Owner, int TypeId, FixVector2 At, int Tick);

    private readonly SortedDictionary<int, AbilityDefinition> _abilities = new();
    private readonly SortedDictionary<int, List<int>> _casterAbilities = new();
    private readonly SortedDictionary<int, Cast> _casts = new();
    private readonly SortedDictionary<int, Boost> _boosts = new();
    private readonly SortedDictionary<int, Burn> _burns = new();
    private readonly SortedDictionary<int, int> _heldUntil = new();
    private readonly SortedDictionary<int, (int Until, int Percent)> _trampling = new();
    private readonly SortedDictionary<int, (int Until, Fix64 Radius)> _sonar = new();
    private readonly List<AbilityZone> _zones = new();
    private readonly List<Fuse> _fuses = new();
    private readonly List<Fallen> _fallen = new();
    private readonly List<AbilityUse> _abilityUses = new();
    private bool _keepsFallen;

    /// <summary>Every ability used so far, in order.</summary>
    public IReadOnlyList<AbilityUse> AbilityUses => _abilityUses;

    /// <summary>The clouds, quakes and barrages at work now.</summary>
    public IReadOnlyList<AbilityZone> AbilityZones => _zones;

    /// <summary>Adds an ability, or replaces the one with its number.</summary>
    public void DefineAbility(AbilityDefinition ability)
    {
        if (ability.Id > 0)
        {
            _abilities[ability.Id] = ability;
            _keepsFallen |= ability.Kind == AbilityKind.Revive;
        }
    }

    /// <summary>Lets a unit type use an ability.</summary>
    public void DefineCaster(int typeId, int abilityId)
    {
        if (!_casterAbilities.TryGetValue(typeId, out List<int>? list))
        {
            list = new List<int>();
            _casterAbilities[typeId] = list;
        }

        if (!list.Contains(abilityId))
        {
            list.Add(abilityId);
        }
    }

    /// <summary>The ability with a number; null when there is none.</summary>
    public AbilityDefinition? GetAbility(int abilityId) => _abilities.TryGetValue(abilityId, out AbilityDefinition? ability) ? ability : null;

    /// <summary>The abilities a unit's type has, in the order they were given.</summary>
    public IReadOnlyList<int> GetAbilities(int unitId) =>
        unitId >= 0 && unitId < _typeId.Count && _casterAbilities.TryGetValue(_typeId[unitId], out List<int>? list) ? list : Array.Empty<int>();

    /// <summary>True when units of a type have an ability.</summary>
    public bool IsCasterType(int typeId, int abilityId) =>
        _casterAbilities.TryGetValue(typeId, out List<int>? list) && list.Contains(abilityId);

    /// <summary>True when a unit has an ability and can pay for it now.</summary>
    public bool CanUseAbility(int unitId, int abilityId)
    {
        if (!IsAlive(unitId) || _buildLeft[unitId] > 0 || !_abilities.TryGetValue(abilityId, out AbilityDefinition? ability)
            || !_casterAbilities.TryGetValue(_typeId[unitId], out List<int>? list) || !list.Contains(abilityId))
        {
            return false;
        }

        int owner = _owner[unitId];
        return GetUnitPower(unitId) >= ability.Power
            && GetStockpile(owner, ResourceKind.Wood) >= ability.Wood
            && GetStockpile(owner, ResourceKind.Gold) >= ability.Gold;
    }

    /// <summary>True while a unit cannot move (Chain Shot, Petrify).</summary>
    public bool IsHeld(int unitId) => _heldUntil.Count > 0 && Until(_heldUntil, unitId) > Tick;

    /// <summary>True while a unit burns or is sick.</summary>
    public bool IsBurning(int unitId) => _burns.ContainsKey(unitId);

    /// <summary>True while an ability makes a unit faster, stronger or tougher.</summary>
    public bool IsBoosted(int unitId) => _boosts.TryGetValue(unitId, out Boost boost) && boost.Until > Tick;

    /// <summary>True while a unit's blows land on everything beside it (Stampede).</summary>
    public bool IsTrampling(int unitId) => _trampling.TryGetValue(unitId, out (int Until, int Percent) trample) && trample.Until > Tick;

    /// <summary>True while a unit is on its way to use an ability.</summary>
    public bool IsCasting(int unitId) => _casts.ContainsKey(unitId);

    /// <summary>The unit of the right kind nearest a place that an ability could be aimed at; -1 for none.</summary>
    public int FindAbilityTarget(int player, int abilityId, FixVector2 at)
    {
        if (!_abilities.TryGetValue(abilityId, out AbilityDefinition? ability) || ability.Target is not (AbilityTarget.Enemy or AbilityTarget.Friend))
        {
            return -1;
        }

        int found = -1;
        Fix64 best = Fix64.Zero;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || !MayAimAt(player, ability, unit))
            {
                continue;
            }

            Fix64 gap = Fix64.Max(Fix64.Zero, new FixVector2(DeltaX(at.X, _x[unit]), DeltaY(at.Y, _y[unit])).Length - _radius[unit]);
            if (gap <= AbilityPickReach && (found < 0 || gap < best))
            {
                found = unit;
                best = gap;
            }
        }

        return found;
    }

    private bool MayAimAt(int player, AbilityDefinition ability, int unit)
    {
        if (_owner[unit] == NeutralPlayer || _landedAt.ContainsKey(unit) || _leftMap.Contains(unit)
            || (ability.TargetTypes is not null && !ability.TargetTypes.Contains(_typeId[unit])))
        {
            return false;
        }

        return ability.Target == AbilityTarget.Friend
            ? _owner[unit] == player
            : !AreAllies(_owner[unit], player) && !HiddenFrom(unit, player);
    }

    /// <summary>Any order other than an ability takes a unit off its way to use one.</summary>
    private void ForgetCasts(PlayerCommand command)
    {
        if (_casts.Count == 0 || command.Type is CommandType.UseAbility or CommandType.Shield)
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            _casts.Remove(unit);
        }
    }

    /// <summary>
    /// Carries out <see cref="CommandType.UseAbility"/>: <c>TargetUnitId</c> holds the ability's
    /// number and <c>Target</c> the place it is aimed at. An ability with no target is used by
    /// every chosen unit that has it; an aimed one by the nearest chosen unit that can pay.
    /// </summary>
    private void RunAbility(PlayerCommand command)
    {
        if (!_abilities.TryGetValue(command.TargetUnitId, out AbilityDefinition? ability))
        {
            return;
        }

        int player = command.PlayerId;
        if (ability.Target == AbilityTarget.None)
        {
            foreach (int unit in command.UnitIds)
            {
                if (IsAlive(unit) && _owner[unit] == player && CanUseAbility(unit, ability.Id) && !IsStowed(unit))
                {
                    var here = new FixVector2(_x[unit], _y[unit]);
                    if (Carry(unit, ability, here, -1, -1))
                    {
                        Pay(unit, ability);
                        _abilityUses.Add(new AbilityUse(player, ability.Id, unit, here, Tick));
                        EndCaster(unit, ability);
                    }
                }
            }

            return;
        }

        int target = -1;
        int node = -1;
        FixVector2 at = command.Target;
        if (ability.Target is AbilityTarget.Enemy or AbilityTarget.Friend)
        {
            target = FindAbilityTarget(player, ability.Id, at);
            if (target < 0)
            {
                return;
            }

            at = new FixVector2(_x[target], _y[target]);
        }
        else if (ability.Target == AbilityTarget.Node)
        {
            node = FindNodeAt(at);
            if (node < 0 || _nodeAmount[node] <= 0 || (ResourceKind)_nodeKind[node] is not (ResourceKind.Gold or ResourceKind.Stone or ResourceKind.Iron))
            {
                return;
            }

            at = new FixVector2(_nodeX[node], _nodeY[node]);
        }

        int caster = -1;
        Fix64 nearest = Fix64.Zero;
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != player || unit == target || !CanUseAbility(unit, ability.Id) || IsStowed(unit))
            {
                continue;
            }

            Fix64 gap = new FixVector2(DeltaX(_x[unit], at.X), DeltaY(_y[unit], at.Y)).Length;
            if (_speedPerTick[unit] <= Fix64.Zero && gap > CastReach(unit, ability, target))
            {
                // A tower cannot walk into range.
                continue;
            }

            if (caster < 0 || gap < nearest)
            {
                caster = unit;
                nearest = gap;
            }
        }

        if (caster >= 0)
        {
            _casts[caster] = new Cast(ability.Id, at, target, node);
            _target[caster] = -1;
            _buildJob[caster] = -1;
            ForgetStandingOrders(caster);
        }
    }

    /// <summary>A caster whose ability is its own end (the Revolutionary) dies with it.</summary>
    private void EndCaster(int unit, AbilityDefinition ability)
    {
        if (ability.CasterDies && _alive[unit])
        {
            _hitter = -1;
            Damage(unit, _hitPoints[unit] * 20);
        }
    }

    private Fix64 CastReach(int unit, AbilityDefinition ability, int target) =>
        (ability.Range > Fix64.Zero ? ability.Range : _attackRange[unit]) + (target >= 0 ? _radius[target] : Fix64.Zero) + _radius[unit];

    /// <summary>Takes an ability's price from its caster and the caster's player.</summary>
    private void Pay(int unit, AbilityDefinition ability)
    {
        if (ability.Power > 0 && GetUnitPowerMax(unit) > 0)
        {
            _powerSpent[unit] = (_powerSpent.TryGetValue(unit, out Fix64 spent) ? spent : Fix64.Zero) + Fix64.FromInt(ability.Power);
        }

        int owner = _owner[unit];
        if ((uint)owner < (uint)_stockpiles.Count)
        {
            _stockpiles[owner][(int)ResourceKind.Wood] -= ability.Wood;
            _stockpiles[owner][(int)ResourceKind.Gold] -= ability.Gold;
        }
    }

    /// <summary>One tick of the abilities: casters walk into range and act; fires, clouds and fuses run on.</summary>
    private void StepAbilities()
    {
        if (_casts.Count > 0)
        {
            StepCasts();
        }

        if (_burns.Count > 0)
        {
            StepBurns();
        }

        if (_zones.Count > 0)
        {
            StepZones();
        }

        if (_fuses.Count > 0)
        {
            StepFuses();
        }

        if (_fallen.Count > 0 && Tick % TicksPerSecond == 0)
        {
            _fallen.RemoveAll(fallen => Tick - fallen.Tick > FallenTicks);
        }
    }

    private void StepCasts()
    {
        foreach (int unit in new List<int>(_casts.Keys))
        {
            Cast cast = _casts[unit];
            if (!_alive[unit] || !_abilities.TryGetValue(cast.AbilityId, out AbilityDefinition? ability)
                || (cast.Target >= 0 && (!_alive[cast.Target] || !MayAimAt(_owner[unit], ability, cast.Target)))
                || !CanUseAbility(unit, ability.Id) || IsHeld(unit))
            {
                _casts.Remove(unit);
                continue;
            }

            FixVector2 at = cast.Target >= 0 ? new FixVector2(_x[cast.Target], _y[cast.Target]) : cast.At;
            var delta = new FixVector2(DeltaX(_x[unit], at.X), DeltaY(_y[unit], at.Y));
            if (delta.Length > CastReach(unit, ability, cast.Target))
            {
                if (_speedPerTick[unit] <= Fix64.Zero)
                {
                    _casts.Remove(unit);
                }
                else if (_repathLeft[unit] > 0 && IsMoving(unit))
                {
                    _repathLeft[unit]--;
                }
                else
                {
                    _repathLeft[unit] = ChaseRepathTicks;
                    if (!TryPathTo(unit, at.X.FloorToInt(), at.Y.FloorToInt()))
                    {
                        _casts.Remove(unit);
                    }
                }

                continue;
            }

            _casts.Remove(unit);
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            Face(unit, delta);
            if (_guardSpot.ContainsKey(unit))
            {
                // A unit on guard now guards the place it used its ability from, and does not walk back.
                _guardSpot[unit] = new FixVector2(_x[unit], _y[unit]);
            }

            if (Carry(unit, ability, at, cast.Target, cast.Node))
            {
                Pay(unit, ability);
                _lastAttackTick[unit] = Tick;
                _abilityUses.Add(new AbilityUse(_owner[unit], ability.Id, unit, at, Tick));
                OnCloakedFired(unit);
                OnSubmarineFired(unit);
                EndCaster(unit, ability);
            }
        }
    }

    /// <summary>Does what an ability does. False when it found nothing to work on, and then it costs nothing.</summary>
    private bool Carry(int unit, AbilityDefinition ability, FixVector2 at, int target, int node)
    {
        int owner = _owner[unit];
        switch (ability.Kind)
        {
            case AbilityKind.Shell:
            case AbilityKind.Cloud:
            {
                int shots = ability.Kind == AbilityKind.Cloud ? 1 : Math.Max(1, ability.Shots);
                var from = new FixVector2(_x[unit], _y[unit]);
                for (int i = 0; i < shots; i++)
                {
                    FixVector2 point = i == 0 ? at : Scattered(at, ability.Spread, i, shots);
                    Fix64 gap = new FixVector2(DeltaX(from.X, point.X), DeltaY(from.Y, point.Y)).Length;
                    int flight = ability.ProjectileSpeedPerTick > Fix64.Zero ? Math.Max(1, (gap / ability.ProjectileSpeedPerTick).FloorToInt() + 1) : 1;
                    int launch = Tick + (i * 2);
                    _projectiles.Add(new Projectile(unit, target >= 0 ? target : unit, ability.ProjectileType, from, launch, launch + flight, ability.Damage)
                    {
                        TargetAt = point,
                        WeaponClass = ability.WeaponClass,
                        BlastRadius = ability.BlastRadius,
                        BlastEdgePercent = ability.BlastEdgePercent,
                        Owner = owner,
                        Ability = ability.Id,
                        AtGround = target < 0,
                    });
                }

                return true;
            }

            case AbilityKind.Whirl:
            {
                Fix64 reach = ability.Range > Fix64.Zero ? ability.Range : _attackRange[unit];
                bool any = false;
                _hitter = unit;
                // A bomb reaches the walls of the buildings beside it, not only their middles.
                Fix64 wide = ability.CasterDies ? Fix64.FromInt(4) : Fix64.Zero;
                foreach (int other in UnitsNear(at, reach + _radius[unit] + wide))
                {
                    bool building = _buildingTypes.ContainsKey(_typeId[other]);
                    if (!Suffers(ability, owner, other) || (building && !ability.CasterDies) || IsFlying(other))
                    {
                        continue;
                    }

                    if (wide > Fix64.Zero)
                    {
                        Fix64 gap = new FixVector2(DeltaX(at.X, _x[other]), DeltaY(at.Y, _y[other])).Length;
                        if (gap > reach + _radius[unit] + (building ? _radius[other] : Fix64.Zero))
                        {
                            continue;
                        }
                    }

                    Damage(other, ability.Damage);
                    any = true;
                }

                _hitter = -1;
                return any;
            }

            case AbilityKind.Boost:
            {
                FixVector2 centre = at;
                if (ability.Sacrifice)
                {
                    if (target < 0 || !_alive[target])
                    {
                        return false;
                    }

                    centre = new FixVector2(_x[target], _y[target]);
                    _hitter = -1;
                    Damage(target, _hitPoints[target] * 20);
                }

                var boost = new Boost(Tick + ability.DurationTicks, ability.SpeedPercent, ability.AttackPercent, ability.HastePercent, ability.DamageTakenPercent);
                if (ability.Radius <= Fix64.Zero)
                {
                    _boosts[unit] = boost;
                    return true;
                }

                foreach (int other in UnitsNear(centre, ability.Radius))
                {
                    if (_owner[other] != NeutralPlayer && AreAllies(_owner[other], owner) && !_buildingTypes.ContainsKey(_typeId[other]) && !_landedAt.ContainsKey(other)
                        && (ability.Sacrifice || ability.TargetTypes is null || ability.TargetTypes.Contains(_typeId[other])))
                    {
                        _boosts[other] = boost;
                    }
                }

                return true;
            }

            case AbilityKind.Trample:
                _trampling[unit] = (Tick + ability.DurationTicks, Math.Max(100, ability.AttackPercent));
                return true;

            case AbilityKind.Ram:
                if (target < 0 || !_alive[target])
                {
                    return false;
                }

                _hitter = unit;
                Damage(target, Scaled(Math.Max(1, AttackOf(unit)), ability.AttackPercent) + ability.Damage);
                _hitter = -1;
                return true;

            case AbilityKind.Weaken:
            {
                bool any = false;
                foreach (int other in UnitsNear(at, ability.Radius))
                {
                    if (Suffers(ability, owner, other) && !_buildingTypes.ContainsKey(_typeId[other]))
                    {
                        any = true;
                        _weakened[other] = (Tick + ability.DurationTicks, Math.Clamp(ability.AttackPercent, 0, 100));
                    }
                }

                return any;
            }

            case AbilityKind.Hold:
            case AbilityKind.Sicken:
            {
                bool any = false;
                foreach (int other in ability.Radius > Fix64.Zero ? UnitsNear(at, ability.Radius) : new List<int> { target })
                {
                    if (other < 0 || !Suffers(ability, owner, other) || _buildingTypes.ContainsKey(_typeId[other]))
                    {
                        continue;
                    }

                    any = true;
                    if (ability.Kind == AbilityKind.Hold)
                    {
                        _heldUntil[other] = Tick + ability.DurationTicks;
                        if (ability.Frightens)
                        {
                            _panicUntil[other] = Tick + ability.DurationTicks;
                            _target[other] = -1;
                        }
                    }
                    else
                    {
                        _burns[other] = new Burn(Tick, Tick + ability.DurationTicks, ability.TickDamage, Math.Max(1, ability.TickEvery), ability.SpreadPercent, unit);
                    }
                }

                return any;
            }

            case AbilityKind.Quake:
            case AbilityKind.Volcano:
            case AbilityKind.Barrage:
                _zones.Add(new AbilityZone(ability.Id, owner, unit, at, Tick, Tick + Math.Max(1, ability.DurationTicks), new FixVector2(_x[unit], _y[unit])));
                return true;

            case AbilityKind.Bomb:
            case AbilityKind.Capture:
                if (target < 0 || !_alive[target] || _fuses.Exists(fuse => fuse.Target == target && fuse.AbilityId == ability.Id))
                {
                    return false;
                }

                _fuses.Add(new Fuse(ability.Id, unit, target, Tick + Math.Max(1, ability.DelayTicks), owner));
                return true;

            case AbilityKind.Rubble:
                if (node < 0)
                {
                    return false;
                }

                _nodeBlockedUntil[node] = Tick + ability.DurationTicks;
                return true;

            case AbilityKind.Revive:
            {
                int found = -1;
                Fix64 best = Fix64.Zero;
                Fix64 reach = Fix64.Max(AbilityPickReach, ability.Radius);
                for (int i = 0; i < _fallen.Count; i++)
                {
                    Fallen fallen = _fallen[i];
                    Fix64 gap = new FixVector2(DeltaX(at.X, fallen.At.X), DeltaY(at.Y, fallen.At.Y)).Length;
                    // "Revives mortally wounded ones. Revived enemies join your side": whose it was does not matter.
                    if (Tick - fallen.Tick <= FallenTicks && gap <= reach && _unitTypes.ContainsKey(fallen.TypeId)
                        && (ability.TargetTypes is null || ability.TargetTypes.Contains(fallen.TypeId)) && (found < 0 || gap < best))
                    {
                        found = i;
                        best = gap;
                    }
                }

                if (found < 0)
                {
                    return false;
                }

                Fallen back = _fallen[found];
                _fallen.RemoveAt(found);
                UnitType type = _unitTypes[back.TypeId];
                int revived = SpawnUnit(owner, type.TypeId, back.At, type.SpeedPerSecond, type.Stats);
                if (type.CarryCapacity > 0)
                {
                    MakeGatherer(revived, type.CarryCapacity, type.TicksPerResource);
                }

                ApplyInnovation(revived);
                if (ability.SharePercent is > 0 and < 100)
                {
                    _hitPoints[revived] = Math.Max(1, _maxHitPoints[revived] * ability.SharePercent / 100);
                }

                return true;
            }

            case AbilityKind.Detect:
                _sonar[unit] = (Tick + ability.DurationTicks, ability.Radius);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Whether a unit is one an ability of a player works against: another side's, and of the right kind.</summary>
    private bool Suffers(AbilityDefinition ability, int owner, int unit) =>
        _alive[unit] && _owner[unit] != NeutralPlayer && !AreAllies(_owner[unit], owner) && !_landedAt.ContainsKey(unit)
        && (ability.TargetTypes is null || ability.TargetTypes.Contains(_typeId[unit]));

    private static readonly (int X, int Y)[] ScatterDirections =
    {
        (10, 0), (7, 7), (0, 10), (-7, 7), (-10, 0), (-7, -7), (0, -10), (7, -7),
    };

    /// <summary>Where the i-th shot of a spread lands: the first on the mark, the others in rings around it.</summary>
    private static FixVector2 Scattered(FixVector2 at, Fix64 spread, int index, int shots)
    {
        (int x, int y) = ScatterDirections[(index - 1) % ScatterDirections.Length];
        int ring = ((index - 1) / ScatterDirections.Length) + 1;
        int rings = ((Math.Max(2, shots) - 2) / ScatterDirections.Length) + 1;
        Fix64 reach = spread * Fix64.FromRatio(ring, rings);
        return new FixVector2(at.X + (reach * Fix64.FromRatio(x, 10)), at.Y + (reach * Fix64.FromRatio(y, 10)));
    }

    /// <summary>A number that looks random and is the same on every machine.</summary>
    private static uint Jumble(int a, int b)
    {
        uint h = unchecked(((uint)a * 2654435761u) ^ ((uint)b * 40503u) ^ 0x9E3779B9u);
        h ^= h >> 15;
        h = unchecked(h * 2246822519u);
        h ^= h >> 13;
        h = unchecked(h * 3266489917u);
        h ^= h >> 16;
        return h;
    }

    /// <summary>A place inside a circle, picked by <see cref="Jumble"/>.</summary>
    private static FixVector2 PlaceWithin(FixVector2 centre, Fix64 radius, int a, int b)
    {
        uint h = Jumble(a, b);
        int x = (int)(h & 0xFF) - 128;
        int y = (int)((h >> 8) & 0xFF) - 128;
        if ((x * x) + (y * y) > 128 * 128)
        {
            x /= 2;
            y /= 2;
        }

        return new FixVector2(centre.X + (radius * Fix64.FromRatio(x, 128)), centre.Y + (radius * Fix64.FromRatio(y, 128)));
    }

    /// <summary>An ability's shot comes down: it bursts, takes its share, sets alight, or leaves its cloud.</summary>
    private void LandAbilityShot(Projectile shot)
    {
        if (!_abilities.TryGetValue(shot.Ability, out AbilityDefinition? ability))
        {
            return;
        }

        bool aimed = !shot.AtGround && shot.Target >= 0 && shot.Target < _alive.Count && _alive[shot.Target];
        FixVector2 centre = aimed ? new FixVector2(_x[shot.Target], _y[shot.Target]) : shot.TargetAt;
        if (ability.Kind == AbilityKind.Cloud)
        {
            _zones.Add(new AbilityZone(ability.Id, shot.Owner, shot.Shooter, centre, Tick, Tick + Math.Max(1, ability.DurationTicks), shot.From));
            return;
        }

        if (shot.BlastRadius > Fix64.Zero && shot.Damage > 0)
        {
            Blast(shot, centre);
        }
        else if (aimed && shot.Damage > 0)
        {
            _hitter = shot.Shooter;
            Damage(shot.Target, shot.WeaponClass >= 0 ? Scaled(shot.Damage, PercentAgainst(shot.WeaponClass, shot.Target)) : shot.Damage);
            _hitter = -1;
        }

        if (!aimed || !_alive[shot.Target])
        {
            return;
        }

        if (ability.SharePercent > 0)
        {
            _hitter = shot.Shooter;
            Damage(shot.Target, Math.Max(1, (int)((long)_maxHitPoints[shot.Target] * ability.SharePercent / 100)));
            _hitter = -1;
        }

        if (_alive[shot.Target] && ability.TickDamage > 0 && ability.DurationTicks > 0)
        {
            _burns[shot.Target] = new Burn(Tick, Tick + ability.DurationTicks, ability.TickDamage, Math.Max(1, ability.TickEvery), 0, shot.Shooter);
        }
    }

    private void StepBurns()
    {
        foreach (int unit in new List<int>(_burns.Keys))
        {
            Burn burn = _burns[unit];
            if (!_alive[unit] || burn.Until <= Tick)
            {
                _burns.Remove(unit);
                continue;
            }

            if (Tick == burn.From || (Tick - burn.From) % burn.Every != 0)
            {
                continue;
            }

            if (burn.Spread > 0 && Jumble(Tick, unit) % 100 < (uint)burn.Spread)
            {
                // The sickness passes to the nearest healthy unit of the same player close by.
                int next = -1;
                Fix64 nearest = Fix64.Zero;
                foreach (int other in UnitsNear(new FixVector2(_x[unit], _y[unit]), Fix64.One))
                {
                    if (other == unit || _owner[other] != _owner[unit] || _burns.ContainsKey(other) || _buildingTypes.ContainsKey(_typeId[other]))
                    {
                        continue;
                    }

                    Fix64 gap = new FixVector2(DeltaX(_x[unit], _x[other]), DeltaY(_y[unit], _y[other])).Length;
                    if (next < 0 || gap < nearest)
                    {
                        next = other;
                        nearest = gap;
                    }
                }

                if (next >= 0)
                {
                    _burns[next] = burn with { From = Tick };
                }
            }

            // Fire and sickness go past armour.
            _hitter = -1;
            Damage(unit, burn.Damage);
        }
    }

    private void StepZones()
    {
        for (int i = 0; i < _zones.Count; i++)
        {
            AbilityZone zone = _zones[i];
            if (zone.Until < Tick || !_abilities.TryGetValue(zone.AbilityId, out AbilityDefinition? ability))
            {
                continue;
            }

            // A zone works through its last tick and is gone on the next.
            int age = Tick - zone.From;
            switch (ability.Kind)
            {
                case AbilityKind.Cloud:
                    if (ability.TickDamage > 0 && age > 0 && age % Math.Max(1, ability.TickEvery) == 0)
                    {
                        foreach (int unit in UnitsNear(zone.Centre, ability.Radius))
                        {
                            if (Suffers(ability, zone.Owner, unit) && !_buildingTypes.ContainsKey(_typeId[unit]) && !IsFlying(unit))
                            {
                                Damage(unit, ability.TickDamage);
                            }
                        }
                    }

                    break;

                case AbilityKind.Quake:
                {
                    int shocks = Math.Max(1, ability.Shots);
                    int every = Math.Max(1, ability.DurationTicks / shocks);
                    if (age > 0 && age % every == 0 && age / every <= shocks)
                    {
                        foreach (int unit in UnitsNear(zone.Centre, ability.Radius))
                        {
                            if (Suffers(ability, zone.Owner, unit) && _buildingTypes.ContainsKey(_typeId[unit]))
                            {
                                Damage(unit, Math.Max(1, (int)((long)_maxHitPoints[unit] * ability.SharePercent / 100 / shocks)));
                            }
                        }
                    }

                    break;
                }

                case AbilityKind.Volcano:
                    if (age > 0 && age % Math.Max(1, ability.TickEvery) == 0)
                    {
                        // A rock falls on one of the other side's units or buildings in reach, or on bare ground.
                        var near = UnitsNear(zone.Centre, ability.Radius).FindAll(unit => Suffers(ability, zone.Owner, unit) && !IsFlying(unit));
                        FixVector2 at = near.Count > 0
                            ? new FixVector2(_x[near[(int)(Jumble(Tick, i) % (uint)near.Count)]], _y[near[(int)(Jumble(Tick, i) % (uint)near.Count)]])
                            : PlaceWithin(zone.Centre, ability.Radius, Tick, i);
                        Blast(ZoneShot(zone, ability, at), at);
                    }

                    break;

                case AbilityKind.Barrage:
                {
                    bool stays = zone.Caster >= 0 && zone.Caster < _alive.Count && _alive[zone.Caster]
                        && _x[zone.Caster] == zone.CasterAt.X && _y[zone.Caster] == zone.CasterAt.Y;
                    if (!stays)
                    {
                        // The spotter moved or fell: the guns stop.
                        _zones[i] = zone with { Until = Tick };
                        break;
                    }

                    int shots = Math.Max(1, ability.Shots);
                    int every = Math.Max(1, ability.DurationTicks / shots);
                    if (age > 0 && age % every == 0)
                    {
                        FixVector2 at = PlaceWithin(zone.Centre, ability.Radius, Tick, zone.Caster);
                        Blast(ZoneShot(zone, ability, at), at);
                        _zoneShots.Add((zone.AbilityId, at, Tick));
                    }

                    break;
                }
            }
        }

        _zones.RemoveAll(zone => zone.Until <= Tick);
        if (_zoneShots.Count > 64)
        {
            _zoneShots.RemoveRange(0, _zoneShots.Count - 64);
        }
    }

    private readonly List<(int AbilityId, FixVector2 At, int Tick)> _zoneShots = new();

    /// <summary>The latest shells and rocks that barrages and volcanoes dropped, for the view to show.</summary>
    public IReadOnlyList<(int AbilityId, FixVector2 At, int Tick)> ZoneShots => _zoneShots;

    private Projectile ZoneShot(AbilityZone zone, AbilityDefinition ability, FixVector2 at)
    {
        if (ability.Kind == AbilityKind.Volcano)
        {
            _zoneShots.Add((zone.AbilityId, at, Tick));
        }

        return new Projectile(zone.Caster, zone.Caster, ability.ProjectileType, zone.Centre, Tick, Tick, ability.Damage)
        {
            TargetAt = at,
            WeaponClass = ability.WeaponClass,
            BlastRadius = ability.BlastRadius,
            BlastEdgePercent = ability.BlastEdgePercent,
            Owner = zone.Owner,
            Ability = ability.Id,
            AtGround = true,
        };
    }

    private void StepFuses()
    {
        int kept = 0;
        for (int i = 0; i < _fuses.Count; i++)
        {
            Fuse fuse = _fuses[i];
            if (fuse.At > Tick)
            {
                _fuses[kept++] = fuse;
                continue;
            }

            if (!_abilities.TryGetValue(fuse.AbilityId, out AbilityDefinition? ability) || !_alive[fuse.Target])
            {
                continue;
            }

            if (ability.Kind == AbilityKind.Bomb)
            {
                _hitter = fuse.Caster;
                Damage(fuse.Target, Math.Max(1, (int)((long)_maxHitPoints[fuse.Target] * ability.SharePercent / 100)) + ability.Damage);
                _hitter = -1;
                continue;
            }

            // A capture: the engineer must still live and stand beside the building.
            if (!_alive[fuse.Caster] || AreAllies(_owner[fuse.Target], fuse.Owner) || _owner[fuse.Caster] != fuse.Owner)
            {
                continue;
            }

            Fix64 gap = new FixVector2(DeltaX(_x[fuse.Caster], _x[fuse.Target]), DeltaY(_y[fuse.Caster], _y[fuse.Target])).Length;
            if (gap <= CastReach(fuse.Caster, ability, fuse.Target) + Fix64.One)
            {
                _trainQueue[fuse.Target].Clear();
                ChangeSides(fuse.Target, fuse.Owner);
                for (int unit = 0; unit < _alive.Count; unit++)
                {
                    if (_target[unit] == fuse.Target && AreAllies(_owner[unit], fuse.Owner))
                    {
                        _target[unit] = -1;
                    }
                }
            }
        }

        _fuses.RemoveRange(kept, _fuses.Count - kept);
    }

    /// <summary>Ticks until a bomb on a unit goes off or its capture is done; 0 when there is none.</summary>
    public int GetFuseLeft(int unitId)
    {
        int left = 0;
        foreach (Fuse fuse in _fuses)
        {
            if (fuse.Target == unitId)
            {
                left = left == 0 ? fuse.At - Tick : Math.Min(left, fuse.At - Tick);
            }
        }

        return Math.Max(0, left);
    }

    /// <summary>A unit's step under abilities: none while held, longer or shorter under a boost or in a cloud.</summary>
    private Fix64 AbilityStep(int unit, Fix64 step)
    {
        if (_heldUntil.Count > 0 && IsHeld(unit))
        {
            return Fix64.Zero;
        }

        step = SpecialStep(unit, step);

        if (_boosts.Count > 0 && _boosts.TryGetValue(unit, out Boost boost) && boost.Until > Tick && boost.Speed != 100)
        {
            step = step * Fix64.FromRatio(boost.Speed, 100);
        }

        if (_zones.Count > 0 && ZonePercent(unit, sight: false) is var percent and not 100)
        {
            step = step * Fix64.FromRatio(percent, 100);
        }

        return step;
    }

    /// <summary>The lowest speed, or sight, any cloud of another side leaves a unit, in percent.</summary>
    private int ZonePercent(int unit, bool sight)
    {
        int percent = 100;
        foreach (AbilityZone zone in _zones)
        {
            if (!_abilities.TryGetValue(zone.AbilityId, out AbilityDefinition? ability) || ability.Kind != AbilityKind.Cloud
                || (sight ? ability.SightPercent : ability.SpeedPercent) >= percent
                || AreAllies(_owner[unit], zone.Owner) || IsFlying(unit) || _buildingTypes.ContainsKey(_typeId[unit])
                || (ability.TargetTypes is not null && !ability.TargetTypes.Contains(_typeId[unit])))
            {
                continue;
            }

            Fix64 dx = DeltaX(zone.Centre.X, _x[unit]);
            Fix64 dy = DeltaY(zone.Centre.Y, _y[unit]);
            Fix64 reach = ability.Radius + _radius[unit];
            if ((dx * dx) + (dy * dy) <= reach * reach)
            {
                percent = sight ? ability.SightPercent : ability.SpeedPercent;
            }
        }

        return Math.Max(0, percent);
    }

    /// <summary>A unit's blow under a boost.</summary>
    private int AbilityAttack(int unit, int attack) =>
        _boosts.Count > 0 && _boosts.TryGetValue(unit, out Boost boost) && boost.Until > Tick && boost.Attack != 100 ? Scaled(attack, boost.Attack) : attack;

    /// <summary>The damage a unit takes under a boost.</summary>
    private int AbilityDamageTaken(int unit, int amount) =>
        _boosts.Count > 0 && _boosts.TryGetValue(unit, out Boost boost) && boost.Until > Tick && boost.Taken != 100 ? amount * boost.Taken / 100 : amount;

    /// <summary>Extra ticks of rest that pass this tick for a unit that strikes faster under a boost.</summary>
    private int AbilityHaste(int unit)
    {
        if (_boosts.Count == 0 || !_boosts.TryGetValue(unit, out Boost boost) || boost.Until <= Tick || boost.Haste <= 100)
        {
            return 0;
        }

        int extra = boost.Haste - 100;
        return (int)(((long)extra * (Tick + 1) / 100) - ((long)extra * Tick / 100));
    }

    /// <summary>How far a unit shoots: less inside another side's smoke.</summary>
    private Fix64 RangeOf(int unit)
    {
        if (_zones.Count == 0 || _attackRange[unit] <= MeleeReach)
        {
            return _attackRange[unit];
        }

        int percent = ZonePercent(unit, sight: true);
        return percent == 100 ? _attackRange[unit] : Fix64.Max(MeleeReach, _attackRange[unit] * Fix64.FromRatio(percent, 100));
    }

    /// <summary>How far a unit sees under abilities: less inside another side's smoke.</summary>
    private Fix64 AbilitySight(int unit, Fix64 sight)
    {
        if (_zones.Count == 0)
        {
            return sight;
        }

        int percent = ZonePercent(unit, sight: true);
        return percent == 100 ? sight : sight * Fix64.FromRatio(percent, 100);
    }

    /// <summary>A trampling unit's blow also lands on every other enemy beside it.</summary>
    private void TrampleAround(int unit, int target, int blow)
    {
        if (!_trampling.TryGetValue(unit, out (int Until, int Percent) trample) || trample.Until <= Tick)
        {
            return;
        }

        int owner = _owner[unit];
        foreach (int other in UnitsNear(new FixVector2(_x[unit], _y[unit]), _attackRange[unit] + _radius[unit]))
        {
            if (other != unit && other != target && _owner[other] != NeutralPlayer && !AreAllies(_owner[other], owner)
                && !_buildingTypes.ContainsKey(_typeId[other]) && !IsFlying(other) && !_landedAt.ContainsKey(other))
            {
                Damage(other, Scaled(blow, DamagePercent(unit, other)));
            }
        }
    }

    /// <summary>The strength of a trampling unit's blow, in percent.</summary>
    private int TramplePercent(int unit) => _trampling.TryGetValue(unit, out (int Until, int Percent) trample) && trample.Until > Tick ? trample.Percent : 100;

    /// <summary>How far a unit with its sonar on detects, if it has.</summary>
    private bool SonarReach(int unit, out Fix64 reach)
    {
        if (_sonar.TryGetValue(unit, out (int Until, Fix64 Radius) sonar) && sonar.Until > Tick)
        {
            reach = sonar.Radius;
            return true;
        }

        reach = Fix64.Zero;
        return false;
    }

    /// <summary>Remembers where a unit fell, for a surgeon to bring it back.</summary>
    private void RememberFallen(int unit)
    {
        if (!_keepsFallen || _owner[unit] == NeutralPlayer || _buildingTypes.ContainsKey(_typeId[unit]) || IsAircraft(unit) || IsShip(unit)
            || !_unitTypes.ContainsKey(_typeId[unit]) || _leftMap.Contains(unit))
        {
            return;
        }

        _fallen.Add(new Fallen(_owner[unit], _typeId[unit], new FixVector2(_x[unit], _y[unit]), Tick));
        if (_fallen.Count > MostFallen)
        {
            _fallen.RemoveAt(0);
        }
    }

    /// <summary>
    /// True when a unit fell near a place a short while ago and a surgeon could bring it back:
    /// one of <paramref name="player"/>'s, or anybody's when that is below 0.
    /// </summary>
    public bool HasFallenNear(int player, FixVector2 at, Fix64 reach)
    {
        foreach (Fallen fallen in _fallen)
        {
            if ((player < 0 || fallen.Owner == player) && Tick - fallen.Tick <= FallenTicks
                && new FixVector2(DeltaX(at.X, fallen.At.X), DeltaY(at.Y, fallen.At.Y)).Length <= reach)
            {
                return true;
            }
        }

        return false;
    }

    private void MixAbilityState(Action<long> mix)
    {
        mix(_casts.Count);
        foreach ((int unit, Cast cast) in _casts)
        {
            mix(unit);
            mix(cast.AbilityId);
            mix(cast.At.X.Raw);
            mix(cast.At.Y.Raw);
            mix(cast.Target);
            mix(cast.Node);
        }

        mix(_boosts.Count);
        foreach ((int unit, Boost boost) in _boosts)
        {
            mix(unit);
            mix(boost.Until);
            mix(boost.Speed);
            mix(boost.Attack);
            mix(boost.Haste);
            mix(boost.Taken);
        }

        mix(_burns.Count);
        foreach ((int unit, Burn burn) in _burns)
        {
            mix(unit);
            mix(burn.From);
            mix(burn.Until);
            mix(burn.Damage);
        }

        mix(_heldUntil.Count);
        foreach ((int unit, int until) in _heldUntil)
        {
            mix(unit);
            mix(until);
        }

        mix(_trampling.Count);
        foreach ((int unit, (int until, int percent)) in _trampling)
        {
            mix(unit);
            mix(until);
            mix(percent);
        }

        mix(_sonar.Count);
        foreach ((int unit, (int until, Fix64 radius)) in _sonar)
        {
            mix(unit);
            mix(until);
            mix(radius.Raw);
        }

        mix(_zones.Count);
        foreach (AbilityZone zone in _zones)
        {
            mix(zone.AbilityId);
            mix(zone.Centre.X.Raw);
            mix(zone.Centre.Y.Raw);
            mix(zone.Until);
        }

        mix(_fuses.Count);
        foreach (Fuse fuse in _fuses)
        {
            mix(fuse.Target);
            mix(fuse.At);
        }

        mix(_fallen.Count);
    }
}
