namespace OpenEDMW.Sim;

/// <summary>
/// Germany's rocket base: it makes V-1 and V-2 missiles and keeps them until the player picks a
/// target, then launches one. A missile in flight is a unit that can be seen, hit and shot down,
/// but nobody can give it orders; it flies straight to its target and bursts there, hurting
/// everything close by.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How far a missile's burst reaches when its type names no blast of its own, in tiles.</summary>
    public static readonly Fix64 MissileBlastRadius = Fix64.FromInt(3);

    /// <summary>
    /// How far a missile type's burst reaches: the blast in the game's table (V-2 4.5 tiles, V-1 2),
    /// or <see cref="MissileBlastRadius"/> when the type has none.
    /// </summary>
    public Fix64 GetMissileBlastRadius(int typeId) =>
        GetWeapon(typeId) is { } weapon && weapon.BlastRadius > Fix64.Zero ? weapon.BlastRadius : MissileBlastRadius;

    /// <summary>
    /// Top speed of a missile: the table's speed, with no factor. Proven from Empires_DMW.exe: the
    /// V-1 and V-2 (family 55, EEPMMissile slot 7 = 0x5c022c) fly by 0x5c0b6d, which caps the speed
    /// at the unit's top speed 0x6b6b80 (table speed x factors that start at 1) and adds the
    /// acceleration each step. A unit starts at speed 0 (0x6b754a).
    /// </summary>
    private static readonly Fix64 MissileSpeedFactor = Fix64.One;

    private readonly SortedSet<int> _missileTypes = new();
    private readonly SortedSet<int> _missileBaseTypes = new();
    private readonly SortedDictionary<int, SortedDictionary<int, int>> _storedMissiles = new();
    private readonly SortedDictionary<int, FixVector2> _missileTargets = new();
    private readonly List<(int Owner, FixVector2 At, int TypeId)> _missileBursts = new();

    /// <summary>A unit type is a missile: made and kept at a rocket base, launched at a spot, never ordered about.</summary>
    public void DefineMissile(int typeId) => _missileTypes.Add(typeId);

    /// <summary>A building type keeps the missiles it makes until they are launched.</summary>
    public void DefineMissileBase(int typeId) => _missileBaseTypes.Add(typeId);

    /// <summary>True for a missile in flight.</summary>
    public bool IsMissile(int unitId) => _missileTargets.ContainsKey(unitId);

    /// <summary>True for a building that keeps missiles.</summary>
    public bool IsMissileBase(int unitId) => unitId >= 0 && unitId < _typeId.Count && _missileBaseTypes.Contains(_typeId[unitId]);

    /// <summary>Where a missile in flight is headed.</summary>
    public FixVector2 GetMissileTarget(int unitId) => _missileTargets.TryGetValue(unitId, out FixVector2 at) ? at : default;

    /// <summary>The missiles a base holds ready, by type.</summary>
    public IReadOnlyDictionary<int, int> GetStoredMissiles(int building) =>
        _storedMissiles.TryGetValue(building, out SortedDictionary<int, int>? held) ? held : new SortedDictionary<int, int>();

    /// <summary>The bursts of missiles since the last call (owner, where, missile type), for the view; emptied as it is read.</summary>
    public IReadOnlyList<(int Owner, FixVector2 At, int TypeId)> TakeMissileBursts()
    {
        var bursts = new List<(int, FixVector2, int)>(_missileBursts);
        _missileBursts.Clear();
        return bursts;
    }

    /// <summary>A missile finished at a rocket base goes into its store instead of out onto the ground. True when it was kept.</summary>
    private bool StoreMissile(int building, int typeId)
    {
        if (!_missileTypes.Contains(typeId) || !IsMissileBase(building))
        {
            return false;
        }

        if (!_storedMissiles.TryGetValue(building, out SortedDictionary<int, int>? held))
        {
            held = new SortedDictionary<int, int>();
            _storedMissiles[building] = held;
        }

        held[typeId] = held.GetValueOrDefault(typeId) + 1;
        return true;
    }

    /// <summary>Launches one kept missile of a type (TargetUnitId, or any kind for -1) from each base named, at the spot.</summary>
    private void LaunchMissile(PlayerCommand command)
    {
        foreach (int building in command.UnitIds)
        {
            if (!IsAlive(building) || _owner[building] != command.PlayerId || !_storedMissiles.TryGetValue(building, out SortedDictionary<int, int>? held))
            {
                continue;
            }

            int typeId = command.TargetUnitId;
            if (typeId < 0)
            {
                foreach ((int kind, int count) in held)
                {
                    if (count > 0)
                    {
                        typeId = kind;
                        break;
                    }
                }
            }

            if (typeId < 0 || held.GetValueOrDefault(typeId) <= 0 || !_unitTypes.TryGetValue(typeId, out UnitType type))
            {
                continue;
            }

            held[typeId]--;
            if (held[typeId] == 0)
            {
                held.Remove(typeId);
            }

            FixVector2 target = KeepOnMap(command.Target.X, command.Target.Y);
            int missile = SpawnUnit(_owner[building], typeId, new FixVector2(_x[building], _y[building]), type.SpeedPerSecond * MissileSpeedFactor, type.Stats);
            _missileTargets[missile] = target;
            var toward = new FixVector2(DeltaX(_x[building], target.X), DeltaY(_y[building], target.Y));
            if (toward.Length > Fix64.Zero)
            {
                _facingX[missile] = toward.X;
                _facingY[missile] = toward.Y;
            }

            _waypoints[missile].Clear();
            _waypoints[missile].Add(target);
            _waypointIndex[missile] = 0;
        }
    }

    /// <summary>Missiles that got where they were going burst, hurting everything within reach (the nearer, the harder).</summary>
    private void StepMissiles()
    {
        if (_missileTargets.Count == 0)
        {
            return;
        }

        foreach ((int missile, FixVector2 target) in new List<KeyValuePair<int, FixVector2>>(_missileTargets))
        {
            if (!_alive[missile])
            {
                // Shot down on the way.
                _missileTargets.Remove(missile);
                continue;
            }

            if (IsMoving(missile))
            {
                continue;
            }

            _missileTargets.Remove(missile);
            int damage = Math.Max(1, _attackDamage[missile]);
            Fix64 blast = GetMissileBlastRadius(_typeId[missile]);
            // The share of the harm left at the rim, from the table (all of it for the V-2); a
            // quarter when the type has no blast of its own.
            WeaponInfo? missileWeapon = GetWeapon(_typeId[missile]);
            int rimPercent = missileWeapon is { } known && known.BlastRadius > Fix64.Zero ? Math.Clamp(known.BlastEdgePercent, 0, 100) : 25;
            _hitter = missile;
            for (int other = 0; other < _alive.Count; other++)
            {
                if (other == missile || !_alive[other] || _landedAt.ContainsKey(other))
                {
                    continue;
                }

                Fix64 reach = blast + _radius[other];
                Fix64 distance = new FixVector2(DeltaX(target.X, _x[other]), DeltaY(target.Y, _y[other])).Length;
                if (distance >= reach)
                {
                    continue;
                }

                // Full harm at the centre, falling off to the rim's share at the edge.
                Fix64 share = Fix64.One - (distance / reach * Fix64.FromRatio(100 - rimPercent, 100));
                Damage(other, Math.Max(1, (Fix64.FromInt(damage) * share).FloorToInt()));
            }

            _hitter = -1;
            SeeWhereStruck(_typeId[missile], _owner[missile], target);
            _missileBursts.Add((_owner[missile], target, _typeId[missile]));
            _hitPoints[missile] = 0;
            _alive[missile] = false;
            _waypoints[missile].Clear();
            _waypointIndex[missile] = 0;
            OnKilled(missile);
        }
    }

    private void MixMissileState(Action<long> mix)
    {
        foreach ((int building, SortedDictionary<int, int> held) in _storedMissiles)
        {
            mix(building);
            foreach ((int typeId, int count) in held)
            {
                mix(typeId);
                mix(count);
            }
        }

        foreach ((int missile, FixVector2 target) in _missileTargets)
        {
            mix(missile);
            mix(target.X.Raw);
            mix(target.Y.Raw);
        }
    }
}
