namespace OpenEDMW.Sim;

/// <summary>
/// Submarines run under water: other players see one only when one of their ships or another
/// submarine is near it (sonar), when one of their aircraft passes right over it, or for a few
/// seconds after it fires. What cannot see a submarine cannot shoot at it.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How near a ship or submarine must be to hear a submarine, in tiles.</summary>
    public static readonly Fix64 SonarRange = Fix64.FromInt(5);

    /// <summary>How near an aircraft must pass to spot a submarine below, in tiles.</summary>
    public static readonly Fix64 AirSpottingRange = Fix64.FromRatio(5, 2);

    /// <summary>How long a submarine stays in sight after it fires, in ticks.</summary>
    public const int SubmarineFiringShownTicks = TicksPerSecond * 5;

    private readonly SortedSet<int> _submarineTypes = new();

    /// <summary>The tick until which a submarine that fired is in sight of all.</summary>
    private readonly SortedDictionary<int, int> _subShownUntil = new();

    /// <summary>Who has a submarine in hearing this tick: (submarine, player) to the answer.</summary>
    private readonly Dictionary<(int Sub, int Player), bool> _sonarCache = new();
    private int _sonarCacheTick = -1;

    /// <summary>Marks a unit type as a submarine.</summary>
    public void DefineSubmarine(int typeId) => _submarineTypes.Add(typeId);

    /// <summary>True for a submarine.</summary>
    public bool IsSubmarine(int unitId) => unitId >= 0 && unitId < _typeId.Count && _submarineTypes.Contains(_typeId[unitId]);

    /// <summary>True while a submarine shows to everyone because it fired.</summary>
    public bool IsSubmarineSurfaced(int unitId) => IsSubmarine(unitId) && _subShownUntil.TryGetValue(unitId, out int until) && Tick < until;

    /// <summary>True when a player cannot see a unit for what it is: a trap lying in wait, a submarine nobody of theirs hears, or a stealthy unit nobody of theirs has found.</summary>
    private bool HiddenFrom(int unit, int player) => TrapHiddenFrom(unit, player) || SubmarineHiddenFrom(unit, player) || CloakHiddenFrom(unit, player);

    private bool SubmarineHiddenFrom(int unit, int player)
    {
        if (!IsSubmarine(unit) || AreAllies(_owner[unit], player) || SeesAll(player) || IsSubmarineSurfaced(unit))
        {
            return false;
        }

        if (_sonarCacheTick != Tick)
        {
            _sonarCache.Clear();
            _sonarCacheTick = Tick;
        }

        if (!_sonarCache.TryGetValue((unit, player), out bool heard))
        {
            heard = Hears(player, unit);
            _sonarCache[(unit, player)] = heard;
        }

        return !heard;
    }

    /// <summary>True when one of a player's (or an ally's) ships, submarines or aircraft is close enough to find a submarine.</summary>
    private bool Hears(int player, int sub)
    {
        if (DetectorNear(player, _x[sub], _y[sub], sub))
        {
            // The table's detectors (towers, aircraft, other submarines) find submarines too.
            return true;
        }

        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || other == sub || !AreAllies(_owner[other], player) || IsStowed(other))
            {
                continue;
            }

            Fix64 reach;
            if (IsAircraft(other))
            {
                reach = AirSpottingRange;
            }
            else if (IsShip(other) && (_attackDamage[other] > 0 || IsSubmarine(other)))
            {
                reach = SonarRange;
            }
            else
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[sub], _x[other]);
            Fix64 dy = DeltaY(_y[sub], _y[other]);
            if ((dx * dx) + (dy * dy) <= reach * reach)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A submarine that fires gives itself away for a few seconds.</summary>
    private void OnSubmarineFired(int unit)
    {
        if (IsSubmarine(unit))
        {
            _subShownUntil[unit] = Tick + SubmarineFiringShownTicks;
        }
    }

    private void MixSubmarines(Action<long> mix)
    {
        MixCloaking(mix);
        mix(_subShownUntil.Count);
        foreach ((int sub, int until) in _subShownUntil)
        {
            mix(sub);
            mix(until);
        }
    }
}
