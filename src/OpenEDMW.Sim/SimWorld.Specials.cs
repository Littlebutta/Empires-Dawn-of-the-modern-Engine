namespace OpenEDMW.Sim;

/// <summary>
/// What single unit types do that others do not, as the manual lists it under "SPECIAL" and
/// the game's object and special unit tables give the numbers: Korean spearmen stun cavalry,
/// the Koryo Hwarang finishes off a weakened enemy with one blow, the Twin-Sword Cavalryman
/// gains health as he inflicts damage, the Crossbowman's bolt slows its target, the
/// Longswordsman raises his shield against arrows, the Commando hits by the Power he has left,
/// the Berserk's axe flies on into those behind its target, and crews, riders and guards who
/// survive their vehicle, horse or building fight on as foot soldiers.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, (int Percent, int Ticks, SortedSet<int>? Victims)> _stunTypes = new();
    private readonly SortedDictionary<int, int> _finisherTypes = new();
    private readonly SortedDictionary<int, int> _leechTypes = new();
    private readonly SortedDictionary<int, (int SpeedPercent, int Ticks)> _slowingTypes = new();
    private readonly SortedDictionary<int, (int BlockPercent, int ExtraPercent)> _shieldTypes = new();
    private readonly SortedDictionary<int, int> _powerBlowTypes = new();
    private readonly SortedDictionary<int, (Fix64 Reach, int Most)> _piercingShots = new();
    private readonly SortedDictionary<int, (int TypeId, int Count, int Percent)> _survivorTypes = new();

    private readonly SortedDictionary<int, Exploder> _exploderTypes = new();
    private readonly List<(int TypeId, FixVector2 At, int Tick)> _explosions = new();

    private readonly SortedSet<int> _shieldUp = new();
    private readonly SortedDictionary<int, (int Until, int Percent)> _slowed = new();
    private readonly SortedDictionary<int, (int Until, int Percent)> _weakened = new();

    /// <summary>
    /// Blows of a unit type may stun the one they land on: it neither moves nor fights for a
    /// while. Only the unit types in <paramref name="victims"/> are stunned when given.
    /// </summary>
    public void DefineStunningBlow(int typeId, int chancePercent, int ticks, IEnumerable<int>? victims = null)
    {
        if (chancePercent > 0 && ticks > 0)
        {
            _stunTypes[typeId] = (Math.Min(100, chancePercent), ticks, victims is null ? null : new SortedSet<int>(victims));
        }
    }

    /// <summary>A unit type kills with one blow any enemy unit that has less than a share of its hit points left.</summary>
    public void DefineFinishingBlow(int typeId, int belowPercent)
    {
        if (belowPercent > 0)
        {
            _finisherTypes[typeId] = Math.Min(100, belowPercent);
        }
    }

    /// <summary>A unit type wins back a share of the hit points its blows take off.</summary>
    public void DefineLifeSteal(int typeId, int percent)
    {
        if (percent > 0)
        {
            _leechTypes[typeId] = percent;
        }
    }

    /// <summary>Shots of a unit type slow the unit they hit to a share of its speed for a while.</summary>
    public void DefineSlowingShot(int typeId, int speedPercent, int ticks)
    {
        if (speedPercent is >= 0 and < 100 && ticks > 0)
        {
            _slowingTypes[typeId] = (speedPercent, ticks);
        }
    }

    /// <summary>
    /// A unit type can raise a shield (see <see cref="CommandType.Shield"/>): shots then lose
    /// <paramref name="blockPercent"/> of their force on it, and blows from beside it land
    /// <paramref name="extraPercent"/> harder.
    /// </summary>
    public void DefineShield(int typeId, int blockPercent, int extraPercent) =>
        _shieldTypes[typeId] = (Math.Clamp(blockPercent, 0, 100), Math.Max(0, extraPercent));

    /// <summary>
    /// The blows of a unit type depend on the Power it has left: with none they land with
    /// <paramref name="leastPercent"/> of their force, with all of it at full force.
    /// </summary>
    public void DefinePowerBlow(int typeId, int leastPercent) => _powerBlowTypes[typeId] = Math.Clamp(leastPercent, 0, 100);

    /// <summary>
    /// A shot type flies on after it hits: up to <paramref name="most"/> more enemy units within
    /// <paramref name="reach"/> tiles behind the target, along its flight, are hit as well.
    /// </summary>
    public void DefinePiercingShot(int shotType, Fix64 reach, int most)
    {
        if (reach > Fix64.Zero && most > 0)
        {
            _piercingShots[shotType] = (reach, most);
        }
    }

    /// <summary>
    /// When a unit or building of a type is destroyed, soldiers of another type may come out of
    /// it and fight on: a tank's or aircraft's crew and a cavalryman who lost his horse for
    /// players with <see cref="CivPowers.Crew"/>, a building's guard for those with
    /// <see cref="CivPowers.GardeNationale"/>.
    /// </summary>
    public void DefineSurvivors(int typeId, int survivorTypeId, int count, int chancePercent)
    {
        if (count > 0 && chancePercent > 0)
        {
            _survivorTypes[typeId] = (survivorTypeId, count, Math.Min(100, chancePercent));
        }
    }

    /// <summary>True when units of a type can raise a shield.</summary>
    public bool HasShield(int unitId) => unitId >= 0 && unitId < _typeId.Count && _shieldTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True while a unit holds its shield up.</summary>
    public bool IsShieldUp(int unitId) => _shieldUp.Contains(unitId);

    /// <summary>True while a bolt or the like slows a unit.</summary>
    public bool IsSlowed(int unitId) => _slowed.TryGetValue(unitId, out (int Until, int Percent) slow) && slow.Until > Tick;

    /// <summary>True while a unit's blows are weaker than usual (leaflets).</summary>
    public bool IsWeakened(int unitId) => _weakened.TryGetValue(unitId, out (int Until, int Percent) weak) && weak.Until > Tick;

    /// <summary>Raises (<c>TargetUnitId</c> 1) or lowers (0) the shields of the chosen units that have one.</summary>
    private void RunShield(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || !_shieldTypes.ContainsKey(_typeId[unit]))
            {
                continue;
            }

            if (command.TargetUnitId != 0)
            {
                _shieldUp.Add(unit);
            }
            else
            {
                _shieldUp.Remove(unit);
            }
        }
    }

    /// <summary>What a raised shield leaves of a hit: little of a shot, more than all of a blow.</summary>
    private int ShieldedDamage(int unit, int amount, bool shot)
    {
        if (amount <= 0 || !_shieldUp.Contains(unit) || !_shieldTypes.TryGetValue(_typeId[unit], out (int BlockPercent, int ExtraPercent) shield))
        {
            return amount;
        }

        return shot ? Math.Max(1, amount * (100 - shield.BlockPercent) / 100) : amount * (100 + shield.ExtraPercent) / 100;
    }

    /// <summary>A unit's blow as its own specials and what was done to it leave it: by its Power, weaker under leaflets.</summary>
    private int SpecialAttack(int unit, int attack)
    {
        if (_powerBlowTypes.Count > 0 && _powerBlowTypes.TryGetValue(_typeId[unit], out int least) && GetUnitPowerMax(unit) is > 0 and var max)
        {
            attack = Math.Max(1, (int)((long)attack * (least + ((long)(100 - least) * GetUnitPower(unit) / max)) / 100));
        }

        if (_weakened.Count > 0 && _weakened.TryGetValue(unit, out (int Until, int Percent) weak) && weak.Until > Tick)
        {
            attack = Math.Max(1, attack * weak.Percent / 100);
        }

        return attack;
    }

    /// <summary>A unit's step while a bolt slows it.</summary>
    private Fix64 SpecialStep(int unit, Fix64 step) =>
        _slowed.Count > 0 && _slowed.TryGetValue(unit, out (int Until, int Percent) slow) && slow.Until > Tick ? step * Fix64.FromRatio(slow.Percent, 100) : step;

    /// <summary>True when this blow ends its target at once (the Hwarang against a unit below half its hit points).</summary>
    private bool FinishesOff(int unit, int target) =>
        _finisherTypes.Count > 0 && _finisherTypes.TryGetValue(_typeId[unit], out int below) && !_buildingTypes.ContainsKey(_typeId[target])
        && (long)_hitPoints[target] * 100 < (long)_maxHitPoints[target] * below;

    /// <summary>What follows a blow from beside the target: the striker may stun it, or win health from the harm done.</summary>
    private void AfterSpecialBlow(int unit, int target, int hitPointsBefore)
    {
        if (_leechTypes.Count > 0 && _leechTypes.TryGetValue(_typeId[unit], out int share) && _alive[unit])
        {
            int taken = hitPointsBefore - _hitPoints[target];
            if (taken > 0)
            {
                _hitPoints[unit] = Math.Min(_maxHitPoints[unit], _hitPoints[unit] + Math.Max(1, taken * share / 100));
            }
        }

        if (_stunTypes.Count > 0 && _alive[target] && _stunTypes.TryGetValue(_typeId[unit], out (int Percent, int Ticks, SortedSet<int>? Victims) stun)
            && !_buildingTypes.ContainsKey(_typeId[target]) && (stun.Victims is null || stun.Victims.Contains(_typeId[target]))
            && Jumble(Tick + unit, target) % 100 < (uint)stun.Percent)
        {
            _heldUntil[target] = Math.Max(Until(_heldUntil, target), Tick + stun.Ticks);
            _panicUntil[target] = Math.Max(Until(_panicUntil, target), Tick + stun.Ticks);
            _target[target] = -1;
        }
    }

    /// <summary>What follows a shot that hit its target: a slowing bolt slows it, an axe flies on into those behind.</summary>
    private void AfterSpecialShot(Projectile shot, int damage)
    {
        int shooter = shot.Shooter;
        if (_slowingTypes.Count > 0 && shooter >= 0 && shooter < _typeId.Count && _alive[shot.Target] && !_buildingTypes.ContainsKey(_typeId[shot.Target])
            && _slowingTypes.TryGetValue(_typeId[shooter], out (int SpeedPercent, int Ticks) slowing))
        {
            _slowed[shot.Target] = (Tick + slowing.Ticks, slowing.SpeedPercent);
        }

        if (_piercingShots.Count == 0 || !_piercingShots.TryGetValue(shot.Type, out (Fix64 Reach, int Most) pierce))
        {
            return;
        }

        var targetAt = new FixVector2(_x[shot.Target], _y[shot.Target]);
        var flight = new FixVector2(DeltaX(shot.From.X, targetAt.X), DeltaY(shot.From.Y, targetAt.Y));
        Fix64 length = flight.Length;
        if (length <= Fix64.Zero)
        {
            return;
        }

        Fix64 alongX = flight.X / length;
        Fix64 alongY = flight.Y / length;
        var behind = new List<(Fix64 Along, int Unit)>();
        foreach (int other in UnitsNear(targetAt, pierce.Reach))
        {
            if (other == shot.Target || _owner[other] == NeutralPlayer || AreAllies(_owner[other], shot.Owner) || _buildingTypes.ContainsKey(_typeId[other])
                || _landedAt.ContainsKey(other) || IsFlying(other))
            {
                continue;
            }

            Fix64 dx = DeltaX(targetAt.X, _x[other]);
            Fix64 dy = DeltaY(targetAt.Y, _y[other]);
            Fix64 along = (dx * alongX) + (dy * alongY);
            Fix64 across = Fix64.Abs((dx * alongY) - (dy * alongX));
            if (along > Fix64.Zero && along <= pierce.Reach && across <= _radius[other] + Fix64.Half)
            {
                behind.Add((along, other));
            }
        }

        behind.Sort((a, b) => a.Along != b.Along ? a.Along.CompareTo(b.Along) : a.Unit.CompareTo(b.Unit));
        for (int i = 0; i < behind.Count && i < pierce.Most; i++)
        {
            _hitter = shooter;
            _strikeFrom = shot.From;
            Damage(behind[i].Unit, StruckBy(behind[i].Unit, damage, PercentAgainst(shot.WeaponClass, behind[i].Unit)));
            _strikeFrom = null;
            _hitter = -1;
        }
    }

    /// <summary>
    /// Who comes out of a destroyed unit or building: its crew, rider or guard, when the table
    /// names one and the owner's nation has the power for it. Returns false when the table
    /// names nobody for this type.
    /// </summary>
    private bool SpawnSurvivors(int unit, int owner)
    {
        if (!_survivorTypes.TryGetValue(_typeId[unit], out (int TypeId, int Count, int Percent) crew))
        {
            return false;
        }

        bool building = _buildingTypes.ContainsKey(_typeId[unit]);
        if (!HasPower(owner, building ? CivPowers.GardeNationale : CivPowers.Crew) || _buildLeft[unit] > 0 || _landedAt.ContainsKey(unit)
            || !_unitTypes.TryGetValue(crew.TypeId, out UnitType type) || Jumble(Tick, unit) % 100 >= (uint)crew.Percent)
        {
            return true;
        }

        if (!Grid.IsWalkable(_x[unit].FloorToInt(), _y[unit].FloorToInt()) && !building)
        {
            // Shot down or sunk over water: nobody swims home.
            bool shore = false;
            for (int dy = -1; dy <= 1 && !shore; dy++)
            {
                for (int dx = -1; dx <= 1 && !shore; dx++)
                {
                    shore = Grid.IsWalkable(_x[unit].FloorToInt() + dx, _y[unit].FloorToInt() + dy);
                }
            }

            if (!shore)
            {
                return true;
            }
        }

        for (int i = 0; i < crew.Count; i++)
        {
            int spawned = SpawnBeside(unit, type);
            ApplyInnovation(spawned);
        }

        return true;
    }

    /// <summary>The bomb a unit type carries: what its blast takes off, how far it reaches and how it fades.</summary>
    private readonly record struct Exploder(int Damage, Fix64 BlastRadius, int EdgePercent, int WeaponClass, int ShotType);

    /// <summary>
    /// A unit type is a walking bomb (the Russian Revolutionary, the Korean Fire Ox, the Chinese
    /// Thunder Boat): when its blow would land it blows up instead, hurting every unit and
    /// building of the other side within the blast, and is gone. The numbers are those of the
    /// bomb the object table names for it.
    /// </summary>
    public void DefineExploder(int typeId, int damage, Fix64 blastRadius, int edgePercent = 100, int weaponClass = -1, int shotType = 0)
    {
        if (damage > 0 && blastRadius > Fix64.Zero)
        {
            _exploderTypes[typeId] = new Exploder(damage, blastRadius, Math.Clamp(edgePercent, 0, 100), weaponClass, shotType);
        }
    }

    /// <summary>True for a living unit that blows itself up when it attacks.</summary>
    public bool IsExploder(int unitId) => IsAlive(unitId) && _exploderTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True when a kind of unit has been made known to the world with <see cref="DefineUnitType"/>.</summary>
    public bool HasUnitType(int typeId) => _unitTypes.ContainsKey(typeId);

    /// <summary>True for a unit type that blows itself up when it attacks.</summary>
    public bool IsExploderType(int typeId) => _exploderTypes.ContainsKey(typeId);

    /// <summary>The latest units that blew themselves up: their type, where and when, for the view to show.</summary>
    public IReadOnlyList<(int TypeId, FixVector2 At, int Tick)> Explosions => _explosions;

    /// <summary>
    /// The unit's bomb goes off and the unit does not live through it: where it stands, or, when
    /// it throws itself at a target, against the target's side. False for a unit without a bomb.
    /// </summary>
    private bool Explode(int unit, int target = -1)
    {
        if (!_alive[unit] || !_exploderTypes.TryGetValue(_typeId[unit], out Exploder bomb))
        {
            return false;
        }

        var at = new FixVector2(_x[unit], _y[unit]);
        if (target >= 0 && target < _alive.Count && _alive[target])
        {
            var toward = new FixVector2(DeltaX(_x[unit], _x[target]), DeltaY(_y[unit], _y[target]));
            Fix64 length = toward.Length;
            Fix64 step = length - _radius[target];
            if (length > Fix64.Zero && step > Fix64.Zero)
            {
                at = new FixVector2(at.X + (toward.X * step / length), at.Y + (toward.Y * step / length));
            }
        }

        Blast(
            new Projectile(unit, unit, bomb.ShotType, at, Tick, Tick, bomb.Damage)
            {
                TargetAt = at,
                WeaponClass = bomb.WeaponClass,
                BlastRadius = bomb.BlastRadius,
                BlastEdgePercent = bomb.EdgePercent,
                Owner = _owner[unit],
                AtGround = true,
            },
            at);
        _explosions.Add((_typeId[unit], at, Tick));
        if (_explosions.Count > 64)
        {
            _explosions.RemoveRange(0, _explosions.Count - 64);
        }

        if (_alive[unit])
        {
            _hitter = -1;
            Damage(unit, _hitPoints[unit] * 20);
        }

        return true;
    }

    /// <summary>Self Destruct: each of the chosen units that carries a bomb sets it off where it stands.</summary>
    private void RunSelfDestruct(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (IsAlive(unit) && _owner[unit] == command.PlayerId && !IsHeld(unit))
            {
                Explode(unit);
            }
        }
    }

    /// <summary>
    /// The Delete key (<see cref="CommandType.DeleteUnits"/>): each chosen unit or building of the
    /// player's own dies where it stands, with nobody to thank for it, except the player's last
    /// citizen (Empires_DMW.exe 0x6b5d66 refuses a citizen while the player's count of them,
    /// player +0xf1c, is one). Units inside a building, a ship or a hangar are left alone.
    /// </summary>
    private void DeleteUnits(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || _landedAt.ContainsKey(unit) || IsLastCitizen(unit))
            {
                continue;
            }

            _hitter = -1;
            _hitPoints[unit] = 0;
            Die(unit);
        }
    }

    /// <summary>True for a citizen whose owner has no other citizen left.</summary>
    private bool IsLastCitizen(int unit)
    {
        if (!IsCitizenUnit(unit))
        {
            return false;
        }

        for (int other = 0; other < _alive.Count; other++)
        {
            if (other != unit && _alive[other] && _owner[other] == _owner[unit] && IsCitizenUnit(other))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A unit that gathers and builds on land: a citizen of any nation (not a fishing boat).</summary>
    private bool IsCitizenUnit(int unit) => _carryCapacity[unit] > 0 && !IsShip(unit) && !_buildingTypes.ContainsKey(_typeId[unit]);

    /// <summary>
    /// Reissue Equipment, the Russian nation power: a quarter of the price of a fallen soldier
    /// or a destroyed weapon comes back (the nation power table's 0.25).
    /// </summary>
    private void ReissueEquipment(int unit, int owner)
    {
        if (!HasPower(owner, CivPowers.ReissueEquipment) || _buildingTypes.ContainsKey(_typeId[unit]) || _carryCapacity[unit] > 0
            || !_unitTypes.TryGetValue(_typeId[unit], out UnitType type))
        {
            return;
        }

        AddToStockpile(owner, ResourceKind.Wood, type.Wood * ReissuePercent / 100);
        AddToStockpile(owner, ResourceKind.Stone, type.Stone * ReissuePercent / 100);
        AddToStockpile(owner, ResourceKind.Food, type.Food * ReissuePercent / 100);
        AddToStockpile(owner, ResourceKind.Gold, type.Gold * ReissuePercent / 100);
    }

    /// <summary>Share of a lost unit's price that Reissue Equipment gives back, in percent.</summary>
    public const int ReissuePercent = 25;

    private void MixSpecialState(Action<long> mix)
    {
        mix(_shieldUp.Count);
        foreach (int unit in _shieldUp)
        {
            mix(unit);
        }

        mix(_slowed.Count);
        foreach ((int unit, (int until, int percent)) in _slowed)
        {
            mix(unit);
            mix(until);
            mix(percent);
        }

        mix(_weakened.Count);
        foreach ((int unit, (int until, int percent)) in _weakened)
        {
            mix(unit);
            mix(until);
            mix(percent);
        }
    }
}
