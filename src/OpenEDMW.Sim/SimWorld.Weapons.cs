namespace OpenEDMW.Sim;

/// <summary>
/// Weapons as the original game's tables describe them: the family damage table (how hard each
/// weapon class hits each family, and which it cannot hurt at all), blasts that hurt everything
/// near where a shell or bomb lands, and bombers that drop a stick of bombs on each pass.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks a dropped bomb takes to fall to the ground (my guess; the tables do not say).</summary>
    public const int BombFallTicks = 14;

    /// <summary>
    /// Ticks between two bombs of one stick: the bomber's reload. Proven from Empires_DMW.exe and the
    /// unit script "unit ai scripts/bomber.tai": DropBomb is followed by LoadBomb, which waits for
    /// "Reloaded" (0x6fc953: the unit's reload timers +0x52c/+0x530 have run out) before the next
    /// DropBomb. Each bomb that leaves (EEUCBomb 0x6e0523 -> 0x70193a) starts the timer at the
    /// unit's reload (+0x6c +0x178, the table's +140 in ms). Most bombers: 0.75 s.
    /// </summary>
    private int BombGapTicks(int unit) => Math.Max(1, _cooldownTicks[unit] + _windupTicks[unit]);

    private int[,]? _damagePercent;
    private Func<int, WeaponInfo?>? _weaponLookup;
    private readonly SortedDictionary<int, WeaponInfo?> _weapons = new();
    private readonly SortedDictionary<int, (int Left, int Next, int Target)> _bombRuns = new();
    private readonly SortedSet<int> _outOfBombs = new();

    /// <summary>Bombs a bomber lets go of on one pass: dbobjects +496 (0x6d4820), never more than it carries.</summary>
    private static int BombsPerPass(WeaponInfo weapon)
    {
        int carried = Math.Max(1, weapon.ShotsPerAttack);
        return weapon.BombsPerPass > 0 ? Math.Min(weapon.BombsPerPass, carried) : carried;
    }

    /// <summary>Ticks after a pass before a bomber may bomb again: time to fly on, turn and come back round.</summary>
    public const int BombPassGapTicks = 5 * TicksPerSecond;

    // Bombs still aboard (absent: a full load of the type's bombs, dbobjects +ShotsPerAttack), and
    // the tick from which the next pass may start.
    private readonly SortedDictionary<int, int> _bombsLeft = new();
    private readonly SortedDictionary<int, int> _nextBombPass = new();

    /// <summary>
    /// The family damage table: percent of an attack's damage that a weapon class (second index)
    /// deals to a family (first index); 0 means the weapon cannot hurt that family at all.
    /// </summary>
    public void DefineDamageTable(int[,] percentByFamilyAndWeapon) => _damagePercent = (int[,])percentByFamilyAndWeapon.Clone();

    /// <summary>
    /// Where to look up how an object type fights and is hurt. The answer must come from data every
    /// computer in the game shares (the game's tables), and is kept once asked. Null for types that
    /// take and deal plain damage.
    /// </summary>
    public void DefineWeaponLookup(Func<int, WeaponInfo?> lookup)
    {
        _weaponLookup = lookup;
        _weapons.Clear();
    }

    /// <summary>How an object type fights and is hurt; null when nothing is known about it.</summary>
    public WeaponInfo? GetWeapon(int typeId)
    {
        if (_weaponLookup is null)
        {
            return null;
        }

        if (!_weapons.TryGetValue(typeId, out WeaponInfo? info))
        {
            info = _weaponLookup(typeId);
            _weapons[typeId] = info;
        }

        return info;
    }

    /// <summary>Percent of its attack a unit deals to another (100 when the tables say nothing; 0 when it cannot hurt it).</summary>
    public int DamagePercent(int attacker, int target)
    {
        if (attacker < 0 || attacker >= _typeId.Count || target < 0 || target >= _typeId.Count)
        {
            return 100;
        }

        if (IsLeavingMap(target))
        {
            // A Lincoln Memorial plane leaving after its drop is out of the fight.
            return 0;
        }

        if (RefusesTarget(attacker, target))
        {
            // Eagles and falcons of a herd go only for what flies.
            return 0;
        }

        int bombClass = FusedWeaponClassOf(attacker);
        return PercentAgainst(bombClass >= 0 ? bombClass : GetWeapon(_typeId[attacker])?.WeaponClass ?? -1, target);
    }

    /// <summary>True when a unit's weapon can hurt another unit at all.</summary>
    public bool CanHarm(int attacker, int target) => DamagePercent(attacker, target) > 0;

    /// <summary>
    /// Percent of its attack a unit of one type deals to a unit of another, by the family damage
    /// table (100 when the tables say nothing; 0 when it cannot hurt it). For estimates, such as a
    /// computer player choosing which soldier to train; a blow itself goes by <see cref="DamagePercent"/>.
    /// </summary>
    public int TypeDamagePercent(int attackerTypeId, int targetTypeId)
    {
        int weaponClass = GetWeapon(attackerTypeId)?.WeaponClass ?? -1;
        if (_damagePercent is null || weaponClass < 0 || weaponClass >= _damagePercent.GetLength(1))
        {
            return 100;
        }

        int family = GetWeapon(targetTypeId)?.Family ?? -1;
        return family < 0 || family >= _damagePercent.GetLength(0) ? 100 : _damagePercent[family, weaponClass];
    }

    /// <summary>True for a bomber with no bombs left, on its way home to load more.</summary>
    public bool IsOutOfBombs(int unit) => _outOfBombs.Contains(unit);

    private int PercentAgainst(int weaponClass, int target)
    {
        if (_damagePercent is null || weaponClass < 0 || weaponClass >= _damagePercent.GetLength(1))
        {
            return 100;
        }

        int family = GetWeapon(_typeId[target])?.Family ?? -1;
        if (family < 0 || family >= _damagePercent.GetLength(0))
        {
            return 100;
        }

        return _damagePercent[family, weaponClass];
    }

    private static int Scaled(int amount, int percent) => percent <= 0 ? 0 : Math.Max(1, (int)((long)amount * percent / 100));

    /// <summary>
    /// The harm the unit now striking (<c>_hitter</c>) does to a target with an attack whose family
    /// share is given: see <see cref="Struck"/>. With no striker known, the attack scaled by the share.
    /// </summary>
    private int StruckBy(int target, int attack, int familyPercent) =>
        _hitter >= 0 && _hitter < _typeId.Count && target >= 0 && target < _typeId.Count
            ? Struck(_typeId[_hitter], _typeId[target], attack, familyPercent, HeightPermille(_hitter, StrikeOrigin(), target))
            : Scaled(attack, familyPercent);

    /// <summary>
    /// How close to its target a bomber starts its stick: the bombs keep the plane's speed as they
    /// fall, so they are let go before the plane is over the target.
    /// </summary>
    private Fix64 BombLead(int unit)
    {
        WeaponInfo? weapon = GetWeapon(_typeId[unit]);
        Fix64 speed = _speedPerTick[unit] * AirSpeedFactor(unit);
        int shots = weapon is { } held ? BombsPerPass(held) : 1;
        // The middle of the stick lands on the target.
        return speed * Fix64.FromInt(BombFallTicks + (BombGapTicks(unit) * (shots - 1) / 2));
    }

    /// <summary>Kinds of damage: shock, arrow, pierce, gun, laser, missile.</summary>
    public const int DamageTypeCount = 6;

    private readonly SortedDictionary<int, (int DamageType, int[] Armour)> _defence = new();
    private int[,]? _toHitPercent;

    /// <summary>
    /// The game's table of how much of each kind of attack gets through to a defender of each kind
    /// (first index the defender's own kind of damage, second the attack's): pierce does half as
    /// much again against shock troops, shock against archers, and arrows against pikes.
    /// </summary>
    public void DefineToHitTable(int[,] percentByDefenderAndAttack)
    {
        if (percentByDefenderAndAttack.GetLength(0) >= DamageTypeCount && percentByDefenderAndAttack.GetLength(1) >= DamageTypeCount)
        {
            _toHitPercent = (int[,])percentByDefenderAndAttack.Clone();
        }
    }

    /// <summary>
    /// The kind of damage a unit type deals and its armour against each of the six kinds of damage
    /// (shock, arrow, pierce, gun, laser, missile), from the game's object table (+192, +200..+220).
    /// </summary>
    public void DefineDefence(int typeId, int damageType, IReadOnlyList<int> armour)
    {
        var plates = new int[DamageTypeCount];
        for (int i = 0; i < plates.Length && i < armour.Count; i++)
        {
            plates[i] = Math.Max(0, armour[i]);
        }

        _defence[typeId] = (damageType, plates);
    }

    // Set by Struck when the damage it returns already counts the target's armour, so that Damage
    // does not take it off a second time.
    private bool _armourCounted;

    /// <summary>
    /// The harm a weapon does, worked out as the original program does it (Empires_DMW.exe 0x700f3d
    /// for a shot or blow, 0x700433 for a blast): the attack, times the family table's share for the
    /// target's family and the attacker's weapon class, times the to-hit table's share for the
    /// target's kind of damage and the attacker's, less the target's armour against the attacker's
    /// kind of damage; rounded to the nearest point, and never less than one. When the two shares
    /// multiply to nothing the weapon does no harm at all.
    /// </summary>
    public int Struck(int attackerTypeId, int targetTypeId, int attack, int familyPercent, int heightPermille = 1000)
    {
        _armourCounted = true;
        if (familyPercent <= 0 || attack <= 0)
        {
            return 0;
        }

        long toHit = 100;
        long armour = 0;
        if (_defence.TryGetValue(attackerTypeId, out (int DamageType, int[] Armour) attacker)
            && attacker.DamageType >= 0 && attacker.DamageType < DamageTypeCount
            && _defence.TryGetValue(targetTypeId, out (int DamageType, int[] Armour) target))
        {
            if (_toHitPercent is not null && target.DamageType >= 0 && target.DamageType < DamageTypeCount)
            {
                toHit = _toHitPercent[target.DamageType, attacker.DamageType];
            }

            armour = target.Armour[attacker.DamageType];
        }

        if (toHit <= 0)
        {
            return 0;
        }

        // In ten-thousandths of a point: attack x family percent x to-hit percent, less the armour,
        // The height factor then moves it by at least a whole point (0x7011e3); then a half to round.
        long value = ((long)attack * familyPercent * toHit) - (armour * 10000);
        if (heightPermille > 1000)
        {
            value = Math.Max(value + 10000, value * heightPermille / 1000);
        }
        else if (heightPermille < 1000)
        {
            value = Math.Min(value - 10000, value * heightPermille / 1000);
        }

        value += 5000;
        long points = value >= 0 ? value / 10000 : -((-value + 9999) / 10000);
        return (int)Math.Max(1, Math.Min(int.MaxValue / 4, points));
    }

    /// <summary>
    /// What is left of a blow that did not go through <see cref="Struck"/> (a fixed amount from an
    /// ability): the to-hit table's share for the two kinds of damage, less the target's armour
    /// against the attacker's kind, at least one point.
    /// </summary>
    public int AfterArmour(int attackerTypeId, int targetTypeId, int amount)
    {
        if (amount <= 0 || !_defence.TryGetValue(attackerTypeId, out (int DamageType, int[] Armour) attacker)
            || attacker.DamageType < 0 || attacker.DamageType >= DamageTypeCount
            || !_defence.TryGetValue(targetTypeId, out (int DamageType, int[] Armour) target))
        {
            return amount;
        }

        if (_toHitPercent is not null && target.DamageType >= 0 && target.DamageType < DamageTypeCount)
        {
            amount = (int)((long)amount * _toHitPercent[target.DamageType, attacker.DamageType] / 100);
        }

        amount -= target.Armour[attacker.DamageType];
        return Math.Max(1, amount);
    }

    private readonly SortedDictionary<int, (int Shots, int RefillTicks)> _magazines = new();
    private readonly SortedDictionary<int, int> _shotsLeft = new();
    private readonly SortedDictionary<int, (int Shots, int Power)> _barrages = new();

    /// <summary>
    /// A weapon that fires only in barrages paid for with the unit's Power, as the Cho-ku-nu's
    /// Arrow Barrage is in the game's tables: sixty Power looses its magazine of fifty bolts,
    /// and with the Power gone it waits. A type with no Power of its own fires freely.
    /// </summary>
    public void DefineBarrage(int typeId, int shots, int power)
    {
        if (shots > 1 && power > 0)
        {
            _barrages[typeId] = (shots, power);
        }
    }

    /// <summary>
    /// Whether a unit has a shot to fire now. A barrage weapon with an empty magazine pays for
    /// the next one here, and holds its fire while it lacks the Power.
    /// </summary>
    private bool HasShotReady(int unit)
    {
        if (!_barrages.TryGetValue(_typeId[unit], out (int Shots, int Power) barrage) || GetUnitPowerMax(unit) == 0)
        {
            return true;
        }

        if (_shotsLeft.TryGetValue(unit, out int left) && left > 0)
        {
            return true;
        }

        if (GetUnitPower(unit) < barrage.Power)
        {
            return false;
        }

        _powerSpent[unit] = (_powerSpent.TryGetValue(unit, out Fix64 spent) ? spent : Fix64.Zero) + Fix64.FromInt(barrage.Power);
        _shotsLeft[unit] = barrage.Shots;
        return true;
    }

    /// <summary>
    /// A weapon that fires a magazine and then reloads, as the game's table gives the Katyusha
    /// twelve rockets and fifteen seconds to load the next twelve.
    /// </summary>
    public void DefineMagazine(int typeId, int shots, int refillTicks)
    {
        if (shots > 1 && refillTicks > 0)
        {
            _magazines[typeId] = (shots, refillTicks);
        }
    }

    /// <summary>Shots a unit has before it must reload; -1 for a unit without a magazine.</summary>
    public int GetShotsLeft(int unit)
    {
        if (unit >= 0 && unit < _typeId.Count && _barrages.ContainsKey(_typeId[unit]) && GetUnitPowerMax(unit) > 0)
        {
            return _shotsLeft.TryGetValue(unit, out int loaded) ? loaded : 0;
        }

        if (unit < 0 || unit >= _typeId.Count || !_magazines.TryGetValue(_typeId[unit], out (int Shots, int RefillTicks) magazine))
        {
            return -1;
        }

        return _shotsLeft.TryGetValue(unit, out int left) ? left : magazine.Shots;
    }

    /// <summary>One shot leaves the magazine; after the last the unit waits out the reload.</summary>
    private void UseMagazine(int unit)
    {
        if (_barrages.ContainsKey(_typeId[unit]) && GetUnitPowerMax(unit) > 0)
        {
            _shotsLeft[unit] = Math.Max(0, (_shotsLeft.TryGetValue(unit, out int loaded) ? loaded : 0) - 1);
            return;
        }

        if (!_magazines.TryGetValue(_typeId[unit], out (int Shots, int RefillTicks) magazine))
        {
            return;
        }

        int left = GetShotsLeft(unit) - 1;
        if (left <= 0)
        {
            left = magazine.Shots;
            _cooldownLeft[unit] = Math.Max(_cooldownLeft[unit], magazine.RefillTicks);
        }

        _shotsLeft[unit] = left;
    }

    /// <summary>True for a unit of a type that drops bombs.</summary>
    public bool IsBomber(int unit) => unit >= 0 && unit < _typeId.Count && GetWeapon(_typeId[unit]) is { Bomber: true };

    /// <summary>A bomber starts dropping its stick of bombs.</summary>
    private void StartBombRun(int unit, int target)
    {
        WeaponInfo weapon = GetWeapon(_typeId[unit]) ?? default;
        int left = _bombsLeft.TryGetValue(unit, out int aboard) ? aboard : Math.Max(1, weapon.ShotsPerAttack);
        int drop = Math.Clamp(left, 1, BombsPerPass(weapon));
        _bombsLeft[unit] = left - drop;
        _bombRuns[unit] = (drop, Tick, target);
    }

    /// <summary>Whether a bomber may start a pass now: it has come round since its last one.</summary>
    private bool MayStartBombPass(int unit) => !_nextBombPass.TryGetValue(unit, out int next) || Tick >= next;

    /// <summary>A bomber has taken on a full load of bombs again.</summary>
    private void LoadBombs(int unit)
    {
        _outOfBombs.Remove(unit);
        _bombsLeft.Remove(unit);
    }

    /// <summary>Bombers on a run let go of their next bomb; a bomber that has dropped them all goes home for more, unless it can make several runs.</summary>
    private void StepBombRuns()
    {
        if (_bombRuns.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_bombRuns.Keys))
        {
            (int left, int next, int target) = _bombRuns[unit];
            if (!_alive[unit] || _landedAt.ContainsKey(unit))
            {
                _bombRuns.Remove(unit);
                continue;
            }

            if (Tick < next)
            {
                continue;
            }

            DropBomb(unit, target);
            if (left > 1)
            {
                _bombRuns[unit] = (left - 1, Tick + BombGapTicks(unit), target);
                continue;
            }

            _bombRuns.Remove(unit);
            _nextBombPass[unit] = Tick + BombPassGapTicks;
            if (_bombsLeft.TryGetValue(unit, out int aboard) && aboard > 0)
            {
                // Bombs left for another pass.
                continue;
            }

            if (GetWeapon(_typeId[unit]) is { MultipleRuns: true } || !IsPlane(unit))
            {
                // The B-17 (and a Zeppelin-like craft) loads again in the air: it keeps making passes.
                _bombsLeft.Remove(unit);
            }
            else
            {
                _outOfBombs.Add(unit);
            }
        }
    }

    /// <summary>One bomb leaves the plane and falls ahead of it, keeping the plane's speed.</summary>
    private void DropBomb(int unit, int target)
    {
        var heading = new FixVector2(_facingX[unit], _facingY[unit]);
        Fix64 length = heading.Length;
        Fix64 speed = _speedPerTick[unit] * AirSpeedFactor(unit);
        Fix64 dx = length > Fix64.Zero ? heading.X / length * speed * Fix64.FromInt(BombFallTicks) : Fix64.Zero;
        Fix64 dy = length > Fix64.Zero ? heading.Y / length * speed * Fix64.FromInt(BombFallTicks) : Fix64.Zero;
        FixVector2 landing = KeepOnMap(_x[unit] + dx, _y[unit] + dy);
        WeaponInfo weapon = GetWeapon(_typeId[unit]) ?? default;
        _projectiles.Add(new Projectile(unit, target >= 0 ? target : unit, _projectileType[unit], new FixVector2(_x[unit], _y[unit]), Tick, Tick + BombFallTicks, AttackOf(unit))
        {
            TargetAt = landing,
            Dropped = true,
            WeaponClass = weapon.WeaponClass,
            BlastRadius = Fix64.Max(weapon.BlastRadius, Fix64.FromRatio(1, 2)),
            BlastEdgePercent = weapon.BlastEdgePercent,
            Owner = _owner[unit],
        });
    }

    /// <summary>
    /// A blast where a shot lands: every unit of another side within its radius is hurt by the whole
    /// blow, as much as the weapon class may hurt its family, less its armour. Units of the
    /// shooter's side are spared, except by bombs dropped from aircraft, which hurt everything (Devin,
    /// from the original game).
    /// </summary>
    private void Blast(Projectile shot, FixVector2 centre)
    {
        Fix64 radius = shot.BlastRadius;
        if (shot.Shooter >= 0 && shot.Shooter < _typeId.Count && HasInnovation(shot.Owner, _typeId[shot.Shooter], InnovationKind.BlastRadius))
        {
            radius = radius * Fix64.FromRatio(3, 2);
        }

        int wider = GetBoost(shot.Owner, BoostKind.BlastRadius, shot.Shooter >= 0 && shot.Shooter < _typeId.Count ? _typeId[shot.Shooter] : -1);
        if (wider > 0)
        {
            radius = radius * Fix64.FromRatio(100 + wider, 100);
        }

        SeeWhereStruck(shot.Type, shot.Owner, centre);
        _hitter = shot.Shooter;
        _strikeFrom = shot.From;
        for (int other = 0; other < _alive.Count; other++)
        {
            // Bombs dropped from aircraft hurt everything they land on, friend or foe (as in the original);
            // other blasts spare the shooter's side.
            if (!_alive[other] || _owner[other] == NeutralPlayer || (!shot.Dropped && AreAllies(_owner[other], shot.Owner)) || _landedAt.ContainsKey(other))
            {
                continue;
            }

            Fix64 dx = DeltaX(centre.X, _x[other]);
            Fix64 dy = DeltaY(centre.Y, _y[other]);
            Fix64 reach = radius + _radius[other];
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared > reach * reach)
            {
                continue;
            }

            int percent = PercentAgainst(shot.WeaponClass, other);
            if (percent <= 0)
            {
                continue;
            }

            // The original program (Empires_DMW.exe 0x700433) hurts every unit inside the radius by the
            // whole blow: there is no weakening toward the rim.
            Damage(other, StruckBy(other, shot.Damage, percent));
        }

        _strikeFrom = null;
        _hitter = -1;
    }

    /// <summary>True when a target this far off is inside the unit's shortest firing range.</summary>
    private bool TooClose(int unit, Fix64 gap) =>
        !IsAircraft(unit) && GetWeapon(_typeId[unit]) is { } weapon && weapon.MinimumRange > Fix64.Zero && gap < weapon.MinimumRange;

    /// <summary>A gun too close to its target pulls back straight away from it until it can fire. False when it cannot move.</summary>
    private bool BackOff(int unit, int target, FixVector2 delta)
    {
        if (_speedPerTick[unit] <= Fix64.Zero || GetStance(unit) == UnitStance.StandGround)
        {
            return false;
        }

        if (_repathLeft[unit] > 0 && IsMoving(unit))
        {
            _repathLeft[unit]--;
            return true;
        }

        _repathLeft[unit] = ChaseRepathWait(unit);
        Fix64 length = delta.Length;
        Fix64 away = (GetWeapon(_typeId[unit])?.MinimumRange ?? Fix64.Zero) + _radius[target] + Fix64.One;
        FixVector2 from = length > Fix64.Zero
            ? new FixVector2(-delta.X / length, -delta.Y / length)
            : new FixVector2(Fix64.Zero, -Fix64.One);
        FixVector2 to = KeepOnMap(_x[target] + (from.X * away), _y[target] + (from.Y * away));
        return TryPathTo(unit, to.X.FloorToInt(), to.Y.FloorToInt());
    }

    /// <summary>A blast made at once by a weapon without a shot.</summary>
    private Projectile BlastOf(int unit, int target, int damage, WeaponInfo weapon) =>
        new(unit, target, 0, new FixVector2(_x[unit], _y[unit]), Tick, Tick, damage)
        {
            WeaponClass = weapon.WeaponClass,
            BlastRadius = weapon.BlastRadius,
            BlastEdgePercent = weapon.BlastEdgePercent,
            Owner = _owner[unit],
        };

    private void MixWeaponState(Action<long> mix)
    {
        foreach ((int unit, (int left, int next, int target) run) in _bombRuns)
        {
            mix(unit);
            mix(run.left);
            mix(run.next);
            mix(run.target);
        }

        foreach (int unit in _outOfBombs)
        {
            mix(unit);
        }

        foreach ((int unit, int left) in _bombsLeft)
        {
            mix(unit);
            mix(left);
        }

        foreach ((int unit, int next) in _nextBombPass)
        {
            mix(unit);
            mix(next);
        }
    }
}
