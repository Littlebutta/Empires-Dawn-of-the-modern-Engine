using System;
using System.Collections.Generic;

namespace OpenEDMW.Sim;

/// <summary>
/// Priests (England's Vicar and the other nations' priests) and medics: they carry no weapon;
/// they walk to wounded units of their side that they see and heal them, a little each second.
/// A priest who finds nobody to heal preaches to enemies instead (see <see cref="ConvertStep"/>).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Hit points a healer gives back each second (my guess; the tables do not say).</summary>
    public const int HealPerSecond = 10;

    /// <summary>How near a healer must stand to the one it heals, in tiles.</summary>
    private static readonly Fix64 HealRange = Fix64.FromInt(2);

    private readonly SortedSet<int> _healerTypes = new();

    // The friend each healer is tending, and the healers sent to a friend by the player.
    private readonly SortedDictionary<int, int> _healing = new();

    /// <summary>Makes a unit type heal the wounded of its side.</summary>
    public void DefineHealerType(int typeId) => _healerTypes.Add(typeId);

    /// <summary>True for a unit whose type heals.</summary>
    public bool IsHealer(int unitId) => IsAlive(unitId) && _healerTypes.Contains(_typeId[unitId]);

    /// <summary>The unit a healer is tending; -1 when none.</summary>
    public int GetHealTarget(int unitId) => _healing.TryGetValue(unitId, out int friend) && IsAlive(friend) ? friend : -1;

    private void OrderPriest(int unit, int target)
    {
        _gatherPhase[unit] = GatherIdle;
        _repathLeft[unit] = 0;
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        if (AreAllies(_owner[target], _owner[unit]))
        {
            if (_healerTypes.Contains(_typeId[unit]) && !_buildingTypes.ContainsKey(_typeId[target]))
            {
                _healing[unit] = target;
                _target[unit] = -1;
            }

            return;
        }

        if (_converterTypes.Contains(_typeId[unit]))
        {
            _healing.Remove(unit);
            _toldToAttack.Add(unit);
            _target[unit] = target;
        }
    }

    private bool Wounded(int unit) => _alive[unit] && _hitPoints[unit] < _maxHitPoints[unit];

    /// <summary>One tick of a healer: true while it is busy healing (or going to heal) someone.</summary>
    private bool HealStep(int healer)
    {
        int friend = _healing.TryGetValue(healer, out int tending) ? tending : -1;
        if (friend >= 0 && (!Wounded(friend) || !AreAllies(_owner[friend], _owner[healer])))
        {
            _healing.Remove(healer);
            friend = -1;
        }

        if (friend < 0 && (_target[healer] < 0 || !_toldToAttack.Contains(healer)) && !IsMoving(healer) && (Tick + healer) % AcquireIntervalTicks == 0)
        {
            friend = FindWounded(healer);
            if (friend >= 0)
            {
                _healing[healer] = friend;
                _target[healer] = -1;
                _repathLeft[healer] = 0;
            }
        }

        if (friend < 0 || IsPanicked(healer))
        {
            return false;
        }

        var delta = new FixVector2(DeltaX(_x[healer], _x[friend]), DeltaY(_y[healer], _y[friend]));
        if (delta.Length - _radius[friend] > HealRange)
        {
            if (_repathLeft[healer] > 0 && IsMoving(healer))
            {
                _repathLeft[healer]--;
                return true;
            }

            _repathLeft[healer] = ChaseRepathTicks;
            if (!TryPathTo(healer, _x[friend].FloorToInt(), _y[friend].FloorToInt()))
            {
                _healing.Remove(healer);
            }

            return true;
        }

        _waypoints[healer].Clear();
        _waypointIndex[healer] = 0;
        Face(healer, delta);
        _lastAttackTick[healer] = Tick;
        if ((Tick + healer) % TicksPerSecond == 0)
        {
            _hitPoints[friend] = Math.Min(_maxHitPoints[friend], _hitPoints[friend] + HealPerSecond);
        }

        return true;
    }

    /// <summary>The most hurt unit of the healer's side that it sees (not a building, nor a plane in the air); -1 when none.</summary>
    private int FindWounded(int healer)
    {
        int owner = _owner[healer];
        Fix64 sight = Fix64.Max(_sightRange[healer], Fix64.FromInt(4));
        Fix64 reach = sight * sight;
        int best = -1;
        long worst = long.MaxValue;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (other == healer || !Wounded(other) || !AreAllies(_owner[other], owner) || _buildingTypes.ContainsKey(_typeId[other])
                || IsAircraft(other) || _landedAt.ContainsKey(other))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[healer], _x[other]);
            Fix64 dy = DeltaY(_y[healer], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared > reach)
            {
                continue;
            }

            // Lowest share of health first.
            long share = (long)_hitPoints[other] * 1000 / Math.Max(1, _maxHitPoints[other]);
            if (share < worst)
            {
                worst = share;
                best = other;
            }
        }

        return best;
    }

    private void MixHealerState(Action<long> mix)
    {
        mix(_healing.Count);
        foreach ((int healer, int friend) in _healing)
        {
            mix(healer);
            mix(friend);
        }
    }
}
