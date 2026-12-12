namespace OpenEDMW.Sim;

/// <summary>
/// Booby traps and land mines: a patch of ground only their owner (and allies) can see. The first
/// enemy on foot or wheels to step on one springs it: the spikes shoot up and hurt everyone on the
/// patch, and for a few moments everyone can see it. England's spike pit sets itself again after its
/// reload; a mine (no reload in the tables) is spent.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How long the spikes take to come up or go down, in ticks.</summary>
    public const int TrapRiseTicks = TicksPerSecond / 5;

    /// <summary>How long a sprung trap stays in sight with its spikes up, in ticks.</summary>
    public const int TrapShownTicks = TicksPerSecond * 4;

    /// <summary>Trap types: true for those spent when they spring (mines).</summary>
    private readonly SortedDictionary<int, bool> _trapTypes = new();

    /// <summary>The tick each trap last sprang.</summary>
    private readonly SortedDictionary<int, int> _trapSprung = new();

    /// <summary>Marks a building type as a hidden trap; a one-shot trap is spent when it springs.</summary>
    public void DefineTrapType(int typeId, bool oneShot) => _trapTypes[typeId] = oneShot;

    /// <summary>True for a trap type.</summary>
    public bool IsTrapType(int typeId) => _trapTypes.ContainsKey(typeId);

    /// <summary>True for a trap on the map.</summary>
    public bool IsTrap(int unitId) => unitId >= 0 && unitId < _typeId.Count && _trapTypes.ContainsKey(_typeId[unitId]);

    /// <summary>
    /// How far a trap's spikes are up, 0 to 1000: 0 while it lies in wait, rising when it springs,
    /// held while it is in sight, and sinking again before it hides.
    /// </summary>
    public int GetTrapRisePermille(int unitId)
    {
        if (!IsTrap(unitId) || !_trapSprung.TryGetValue(unitId, out int sprung))
        {
            return 0;
        }

        int since = Tick - sprung;
        if (since < 0 || since >= TrapShownTicks)
        {
            return 0;
        }

        if (since < TrapRiseTicks)
        {
            return (since + 1) * 1000 / TrapRiseTicks;
        }

        int left = TrapShownTicks - since;
        return left < TrapRiseTicks ? left * 1000 / TrapRiseTicks : 1000;
    }

    /// <summary>True when a finished trap lies hidden: not sprung lately.</summary>
    private bool IsHiddenTrap(int unit)
    {
        if (!IsTrap(unit) || _buildLeft[unit] > 0)
        {
            return false;
        }

        return !_trapSprung.TryGetValue(unit, out int sprung) || Tick - sprung >= TrapShownTicks;
    }

    /// <summary>True when a player who is not the trap's owner or ally cannot see it.</summary>
    private bool TrapHiddenFrom(int unit, int player) =>
        IsHiddenTrap(unit) && !AreAllies(_owner[unit], player) && !SeesAll(player);

    /// <summary>True when a unit can spring a trap: an enemy on the ground (not a building, plane or ship).</summary>
    private bool CanSpringTrap(int trap, int other) =>
        other != trap
        && _alive[other]
        && _owner[other] != NeutralPlayer
        && !AreAllies(_owner[other], _owner[trap])
        && !_buildingTypes.ContainsKey(_typeId[other])
        && !IsAircraft(other)
        && !IsShip(other)
        && !IsStowed(other)
        && !_landedAt.ContainsKey(other);

    /// <summary>A finished trap waits for an enemy to step on it, then hurts all on the patch.</summary>
    private void TrapStep(int trap)
    {
        if (_buildLeft[trap] > 0 || _cooldownLeft[trap] > 0 || _attackDamage[trap] <= 0)
        {
            return;
        }

        Fix64 reach = _attackRange[trap];
        var victims = new List<int>();
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!CanSpringTrap(trap, other))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[trap], _x[other]);
            Fix64 dy = DeltaY(_y[trap], _y[other]);
            Fix64 within = reach + _radius[other];
            if ((dx * dx) + (dy * dy) <= within * within)
            {
                victims.Add(other);
            }
        }

        if (victims.Count == 0)
        {
            return;
        }

        _trapSprung[trap] = Tick;
        _lastAttackTick[trap] = Tick;
        foreach (int victim in victims)
        {
            var delta = new FixVector2(DeltaX(_x[trap], _x[victim]), DeltaY(_y[trap], _y[victim]));
            Strike(trap, victim, delta.Length);
        }

        if (_trapTypes[_typeId[trap]])
        {
            // A mine goes off once.
            _hitter = -1;
            _hitPoints[trap] = 1;
            Damage(trap, int.MaxValue / 4);
        }
    }

    /// <summary>True when another trap already lies on one of the cells a new one would cover.</summary>
    private bool TrapAlreadyThere(int left, int top, int wide, int deep)
    {
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || !IsTrap(other))
            {
                continue;
            }

            int x = _x[other].FloorToInt();
            int y = _y[other].FloorToInt();
            if (x >= left && x < left + wide && y >= top && y < top + deep)
            {
                return true;
            }
        }

        return false;
    }

    private void MixTraps(Action<long> mix)
    {
        mix(_trapSprung.Count);
        foreach ((int trap, int tick) in _trapSprung)
        {
            mix(trap);
            mix(tick);
        }
    }
}
