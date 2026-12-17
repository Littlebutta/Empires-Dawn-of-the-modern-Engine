namespace OpenEDMW.Sim;

/// <summary>
/// Stealthy units, from the game's area effect table. A cloaked type (the Army Ranger, the
/// Saboteur, the Commando, the hidden Surveillance Post) is out of sight of other players
/// until one of their units comes within its own short "reveal" distance, or one of their
/// detectors (towers, priests, aircraft, the Surveillance Van and so on, "Detects stealthy
/// units") has it within the detector's reach. Firing gives a cloaked unit away for a few
/// seconds, as it does a submarine. What a player cannot see, their units cannot aim at.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, (Fix64 Radius, SortedSet<int>? Revealers)> _cloakTypes = new();
    private readonly SortedDictionary<int, Fix64> _detectorTypes = new();

    /// <summary>The tick until which a cloaked unit that fired is in plain sight.</summary>
    private readonly SortedDictionary<int, int> _cloakShownUntil = new();

    private readonly Dictionary<(int Unit, int Player), bool> _cloakCache = new();
    private int _cloakCacheTick = -1;

    /// <summary>
    /// Marks a unit type as stealthy. Other players' units within <paramref name="revealRadius"/>
    /// see it anyway: all of them, or only the types in <paramref name="revealers"/> when given.
    /// With a radius of zero only detectors find it.
    /// </summary>
    public void DefineCloak(int typeId, Fix64 revealRadius, IEnumerable<int>? revealers = null) =>
        _cloakTypes[typeId] = (Fix64.Max(Fix64.Zero, revealRadius), revealers is null ? null : new SortedSet<int>(revealers));

    /// <summary>Marks a unit type as one that detects stealthy units (submarines too) within a distance.</summary>
    public void DefineDetector(int typeId, Fix64 radius)
    {
        if (radius > Fix64.Zero)
        {
            _detectorTypes[typeId] = _detectorTypes.TryGetValue(typeId, out Fix64 known) ? Fix64.Max(known, radius) : radius;
        }
    }

    /// <summary>True for a unit of a stealthy type.</summary>
    public bool IsCloaked(int unitId) => unitId >= 0 && unitId < _typeId.Count && _cloakTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True for a unit that detects stealthy units.</summary>
    public bool IsDetector(int unitId) => unitId >= 0 && unitId < _typeId.Count && _detectorTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True when a player's detector has a spot within its reach.</summary>
    private bool DetectorNear(int player, Fix64 x, Fix64 y, int except)
    {
        if (_detectorTypes.Count == 0 && _sonar.Count == 0)
        {
            return false;
        }

        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || other == except || (!_detectorTypes.TryGetValue(_typeId[other], out Fix64 reach) && !SonarReach(other, out reach))
                || !AreAllies(_owner[other], player) || IsStowed(other) || _buildLeft[other] > 0)
            {
                continue;
            }

            Fix64 dx = DeltaX(x, _x[other]);
            Fix64 dy = DeltaY(y, _y[other]);
            if ((dx * dx) + (dy * dy) <= reach * reach)
            {
                return true;
            }
        }

        return false;
    }

    private bool CloakHiddenFrom(int unit, int player)
    {
        if (_cloakTypes.Count == 0 || !_cloakTypes.TryGetValue(_typeId[unit], out (Fix64 Radius, SortedSet<int>? Revealers) cloak)
            || AreAllies(_owner[unit], player) || SeesAll(player) || (_cloakShownUntil.TryGetValue(unit, out int until) && Tick < until))
        {
            return false;
        }

        if (_cloakCacheTick != Tick)
        {
            _cloakCache.Clear();
            _cloakCacheTick = Tick;
        }

        if (_cloakCache.TryGetValue((unit, player), out bool found))
        {
            return !found;
        }

        found = DetectorNear(player, _x[unit], _y[unit], unit);
        if (!found && cloak.Radius > Fix64.Zero)
        {
            Fix64 reach = cloak.Radius + _radius[unit];
            for (int other = 0; other < _alive.Count && !found; other++)
            {
                if (!_alive[other] || other == unit || _owner[other] == NeutralPlayer || !AreAllies(_owner[other], player) || IsStowed(other)
                    || (cloak.Revealers is not null && !cloak.Revealers.Contains(_typeId[other])))
                {
                    continue;
                }

                Fix64 dx = DeltaX(_x[unit], _x[other]);
                Fix64 dy = DeltaY(_y[unit], _y[other]);
                found = (dx * dx) + (dy * dy) <= reach * reach;
            }
        }

        _cloakCache[(unit, player)] = found;
        return !found;
    }

    /// <summary>A stealthy unit that fires is in plain sight for a few seconds.</summary>
    private void OnCloakedFired(int unit)
    {
        if (_cloakTypes.Count > 0 && _cloakTypes.ContainsKey(_typeId[unit]))
        {
            _cloakShownUntil[unit] = Tick + SubmarineFiringShownTicks;
        }
    }

    private void MixCloaking(Action<long> mix)
    {
        mix(_cloakShownUntil.Count);
        foreach ((int unit, int until) in _cloakShownUntil)
        {
            mix(unit);
            mix(until);
        }
    }
}
