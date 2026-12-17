namespace OpenEDMW.Sim;

/// <summary>
/// Power: the store a unit or building draws its abilities from. The game's object table gives
/// each caster its most Power and how much comes back a second (a Chinese citizen 100 at 0.5,
/// an English town centre 100 at 0.5, a Korean swordsman 100 at 1), and the ability table the
/// price of each ability. A caster with no Power of its own falls back on one rest per player.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, (int Max, Fix64 PerTick)> _powerTypes = new();

    /// <summary>Power each unit has spent and not won back yet; units not listed are full.</summary>
    private readonly SortedDictionary<int, Fix64> _powerSpent = new();

    /// <summary>
    /// Gives a type Power: the most it holds and how much comes back each second. A most of 0
    /// takes it away.
    /// </summary>
    public void DefineUnitPower(int typeId, int max, Fix64 perSecond)
    {
        if (max <= 0)
        {
            _powerTypes.Remove(typeId);
        }
        else
        {
            _powerTypes[typeId] = (max, Fix64.Max(Fix64.Zero, perSecond) / Fix64.FromInt(TicksPerSecond));
        }
    }

    /// <summary>What an ability costs in Power (the game's ability table, +224).</summary>
    public static int PowerCost(PowerKind power) => power switch
    {
        PowerKind.Monsoon => 75,
        PowerKind.SecretService => 40,
        PowerKind.ZenMaster => 100,
        PowerKind.MartialArts => 100,
        _ => 0,
    };

    /// <summary>The most Power a unit holds; 0 for a unit with none.</summary>
    public int GetUnitPowerMax(int unitId) =>
        unitId >= 0 && unitId < _typeId.Count && _powerTypes.TryGetValue(_typeId[unitId], out (int Max, Fix64 PerTick) pool) ? pool.Max : 0;

    /// <summary>The Power a unit has now, rounded down.</summary>
    public int GetUnitPower(int unitId)
    {
        int max = GetUnitPowerMax(unitId);
        if (max == 0)
        {
            return 0;
        }

        return _powerSpent.TryGetValue(unitId, out Fix64 spent) ? Math.Clamp((Fix64.FromInt(max) - spent).FloorToInt(), 0, max) : max;
    }

    /// <summary>
    /// True when a unit could use an ability now: it has the Power, or, with no Power of its
    /// own, its player's rest for the ability is over.
    /// </summary>
    public bool CanUsePower(int unitId, PowerKind power)
    {
        if (!IsAlive(unitId))
        {
            return false;
        }

        return GetUnitPowerMax(unitId) > 0 ? GetUnitPower(unitId) >= PowerCost(power) : GetPowerRest(_owner[unitId], power) == 0;
    }

    /// <summary>
    /// Takes an ability's price from a unit. A unit with no Power of its own goes ahead when
    /// its player's rest is over, and <paramref name="rested"/> notes that the rest starts again.
    /// </summary>
    private bool PayPower(int unit, PowerKind power, ref bool rested)
    {
        int max = GetUnitPowerMax(unit);
        if (max == 0)
        {
            if (GetPowerRest(_owner[unit], power) > 0)
            {
                return false;
            }

            rested = true;
            return true;
        }

        int cost = PowerCost(power);
        if (GetUnitPower(unit) < cost)
        {
            return false;
        }

        if (cost > 0)
        {
            _powerSpent[unit] = (_powerSpent.TryGetValue(unit, out Fix64 spent) ? spent : Fix64.Zero) + Fix64.FromInt(cost);
        }

        return true;
    }

    /// <summary>Empties a unit's Power, as War Drums does to an enemy; for scenarios and checks.</summary>
    public void DrainUnitPower(int unitId)
    {
        if (IsAlive(unitId))
        {
            DrainPower(unitId);
        }
    }

    /// <summary>Fills a unit's Power (Rearm, Communist Propaganda).</summary>
    private void RestorePower(int unit) => _powerSpent.Remove(unit);

    /// <summary>Empties a unit's Power (War Drums).</summary>
    private void DrainPower(int unit)
    {
        int max = GetUnitPowerMax(unit);
        if (max > 0)
        {
            _powerSpent[unit] = Fix64.FromInt(max);
        }
    }

    /// <summary>Once a tick: spent Power comes back at each type's own pace.</summary>
    private void StepUnitPower()
    {
        if (_powerSpent.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_powerSpent.Keys))
        {
            if (!_alive[unit] || !_powerTypes.TryGetValue(_typeId[unit], out (int Max, Fix64 PerTick) pool))
            {
                _powerSpent.Remove(unit);
                continue;
            }

            int faster = GetBoost(_owner[unit], BoostKind.PowerRecharge, _typeId[unit]);
            Fix64 back = faster > 0 ? pool.PerTick * Fix64.FromRatio(100 + faster, 100) : pool.PerTick;
            Fix64 left = Fix64.Min(_powerSpent[unit], Fix64.FromInt(pool.Max)) - back;
            if (left <= Fix64.Zero)
            {
                _powerSpent.Remove(unit);
            }
            else
            {
                _powerSpent[unit] = left;
            }
        }
    }
}
