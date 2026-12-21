namespace OpenEDMW.Sim;

/// <summary>
/// Effects a building or unit spreads around it, from the game's area effect table: healing
/// (an ambulance, a dock for ships, an airport for landed planes, the Korean temple), speed
/// (the Drummer Boy) and Power (English houses, the supply wagon and the ambulance give the
/// units near them their Power back faster). Each works on its own side and its allies, and
/// only on the types its unit set names.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How often the speed effects look for units around them, in ticks.</summary>
    private const int AreaSpeedEvery = 10;

    private sealed record AreaHeal(int Amount, int IntervalTicks, Fix64 Radius, SortedSet<int> Targets);

    private sealed record AreaSpeed(int Percent, Fix64 Radius, SortedSet<int> Targets);

    private readonly SortedDictionary<int, List<AreaHeal>> _areaHeals = new();
    private readonly SortedDictionary<int, List<AreaHeal>> _areaPowers = new();
    private readonly SortedDictionary<int, AreaSpeed> _areaSpeeds = new();
    private readonly SortedDictionary<int, (int Until, int Percent)> _hastened = new();
    private readonly SortedDictionary<int, List<AreaSpeed>> _areaMorale = new();
    private readonly SortedDictionary<int, (int Until, int Percent)> _heartened = new();

    /// <summary>
    /// A type heals around it: <paramref name="amount"/> hit points every
    /// <paramref name="intervalTicks"/> to wounded units of <paramref name="targetTypes"/>
    /// within <paramref name="radius"/> tiles. A type can have several such effects.
    /// </summary>
    public void DefineAreaHeal(int typeId, int amount, int intervalTicks, Fix64 radius, IEnumerable<int> targetTypes)
    {
        var targets = new SortedSet<int>(targetTypes);
        if (amount <= 0 || radius <= Fix64.Zero || targets.Count == 0)
        {
            return;
        }

        if (!_areaHeals.TryGetValue(typeId, out List<AreaHeal>? heals))
        {
            heals = new List<AreaHeal>();
            _areaHeals[typeId] = heals;
        }

        heals.Add(new AreaHeal(amount, Math.Max(1, intervalTicks), radius, targets));
    }

    /// <summary>
    /// A type restores Power around it: <paramref name="amount"/> every
    /// <paramref name="intervalTicks"/> to units of <paramref name="targetTypes"/> within
    /// <paramref name="radius"/> tiles, on top of what they win back themselves.
    /// </summary>
    public void DefineAreaPower(int typeId, int amount, int intervalTicks, Fix64 radius, IEnumerable<int> targetTypes)
    {
        var targets = new SortedSet<int>(targetTypes);
        if (amount <= 0 || radius <= Fix64.Zero || targets.Count == 0)
        {
            return;
        }

        if (!_areaPowers.TryGetValue(typeId, out List<AreaHeal>? powers))
        {
            powers = new List<AreaHeal>();
            _areaPowers[typeId] = powers;
        }

        powers.Add(new AreaHeal(amount, Math.Max(1, intervalTicks), radius, targets));
    }

    /// <summary>
    /// A type makes units of <paramref name="targetTypes"/> within <paramref name="radius"/>
    /// tiles move at <paramref name="percent"/> of their speed (150 for the Drummer Boy).
    /// </summary>
    public void DefineAreaSpeed(int typeId, int percent, Fix64 radius, IEnumerable<int> targetTypes)
    {
        var targets = new SortedSet<int>(targetTypes);
        if (percent <= 0 || percent == 100 || radius <= Fix64.Zero || targets.Count == 0)
        {
            _areaSpeeds.Remove(typeId);
            return;
        }

        _areaSpeeds[typeId] = new AreaSpeed(percent, radius, targets);
    }

    /// <summary>The most that morale can take off the damage of a blow, in percent.</summary>
    public const int MostMoralePercent = 80;

    /// <summary>
    /// A type gives morale to the friendly units of <paramref name="targetTypes"/> within
    /// <paramref name="radius"/> tiles: they take <paramref name="percent"/> percent less
    /// battle damage (a Sergeant, a Drummer Boy, an American house). A unit under several
    /// sources has the strongest one, not their sum.
    /// </summary>
    public void DefineAreaMorale(int typeId, int percent, Fix64 radius, IEnumerable<int> targetTypes)
    {
        var targets = new SortedSet<int>(targetTypes);
        if (percent <= 0 || radius <= Fix64.Zero || targets.Count == 0)
        {
            return;
        }

        if (!_areaMorale.TryGetValue(typeId, out List<AreaSpeed>? sources))
        {
            sources = new List<AreaSpeed>();
            _areaMorale[typeId] = sources;
        }

        sources.Add(new AreaSpeed(Math.Min(MostMoralePercent, percent), radius, targets));
    }

    /// <summary>True when a type gives morale around it.</summary>
    public bool HasAreaMorale(int typeId) => _areaMorale.ContainsKey(typeId);

    /// <summary>The percent less battle damage a unit takes from the morale around it; 0 for none.</summary>
    public int GetMoralePercent(int unitId) =>
        _heartened.TryGetValue(unitId, out (int Until, int Percent) morale) && morale.Until > Tick ? morale.Percent : 0;

    /// <summary>
    /// A blow on a unit after its morale has taken its share off: blow - floor(share * blow + 0.5),
    /// as the exe does it (FUN_0078aee7).
    /// </summary>
    private int MoraleDamageTaken(int unit, int amount)
    {
        int percent = _heartened.Count > 0 ? Math.Min(100, GetMoralePercent(unit)) : 0;
        return percent <= 0 || amount <= 0 ? amount : amount - (int)((((long)amount * percent) + 50) / 100);
    }

    /// <summary>True when a type heals around it.</summary>
    public bool HasAreaHeal(int typeId) => _areaHeals.ContainsKey(typeId);

    /// <summary>The percent of its speed a unit moves at because of a speed effect near it; 100 for none.</summary>
    public int GetAreaSpeedPercent(int unitId) =>
        _hastened.TryGetValue(unitId, out (int Until, int Percent) haste) && haste.Until > Tick ? haste.Percent : 100;

    /// <summary>Once a tick: the healing and speed effects of every finished building and living unit that has one.</summary>
    private void StepAreaEffects()
    {
        if (_areaHeals.Count == 0 && _areaSpeeds.Count == 0 && _areaPowers.Count == 0 && _areaMorale.Count == 0)
        {
            return;
        }

        for (int source = 0; source < _alive.Count; source++)
        {
            if (!_alive[source] || _buildLeft[source] > 0 || _owner[source] == NeutralPlayer)
            {
                continue;
            }

            int type = _typeId[source];
            if (_areaHeals.TryGetValue(type, out List<AreaHeal>? heals))
            {
                foreach (AreaHeal heal in heals)
                {
                    if ((Tick + source) % heal.IntervalTicks == 0)
                    {
                        HealAround(source, heal);
                    }
                }
            }

            if (_powerSpent.Count > 0 && _areaPowers.TryGetValue(type, out List<AreaHeal>? powers))
            {
                foreach (AreaHeal power in powers)
                {
                    if ((Tick + source) % power.IntervalTicks == 0)
                    {
                        RestorePowerAround(source, power);
                    }
                }
            }

            if ((Tick + source) % AreaSpeedEvery == 0 && _areaSpeeds.TryGetValue(type, out AreaSpeed? speed))
            {
                foreach (int other in UnitsNear(new FixVector2(_x[source], _y[source]), speed.Radius))
                {
                    if (other != source && AreAllies(_owner[other], _owner[source]) && speed.Targets.Contains(_typeId[other]))
                    {
                        _hastened[other] = (Tick + AreaSpeedEvery + 2, speed.Percent);
                    }
                }
            }

            if ((Tick + source) % AreaSpeedEvery == 0 && _areaMorale.TryGetValue(type, out List<AreaSpeed>? morale))
            {
                foreach (AreaSpeed give in morale)
                {
                    foreach (int other in UnitsNear(new FixVector2(_x[source], _y[source]), give.Radius))
                    {
                        if (other == source || !_alive[other] || !AreAllies(_owner[other], _owner[source]) || !give.Targets.Contains(_typeId[other]))
                        {
                            continue;
                        }

                        int until = Tick + AreaSpeedEvery + 2;
                        if (_heartened.TryGetValue(other, out (int Until, int Percent) had) && had.Until > Tick && had.Percent > give.Percent)
                        {
                            // The stronger source stays in force for as long as it lasts.
                            continue;
                        }

                        _heartened[other] = (until, give.Percent);
                    }
                }
            }
        }

        if (_heartened.Count > 0 && Tick % (AreaSpeedEvery * 8) == 0)
        {
            foreach (int unit in new List<int>(_heartened.Keys))
            {
                if (_heartened[unit].Until <= Tick)
                {
                    _heartened.Remove(unit);
                }
            }
        }

        if (_hastened.Count > 0 && Tick % (AreaSpeedEvery * 8) == 0)
        {
            foreach (int unit in new List<int>(_hastened.Keys))
            {
                if (_hastened[unit].Until <= Tick)
                {
                    _hastened.Remove(unit);
                }
            }
        }
    }

    private void RestorePowerAround(int source, AreaHeal power)
    {
        // Only units that have spent power can take it back: those few are looked at, in unit
        // order, instead of every unit on the map.
        var at = new FixVector2(_x[source], _y[source]);
        _powerScratch.Clear();
        _powerScratch.AddRange(_powerSpent.Keys);
        foreach (int other in _powerScratch)
        {
            if (other != source && other < _alive.Count && _alive[other] && IsWithin(at, power.Radius, other) && _powerSpent.TryGetValue(other, out Fix64 spent)
                && AreAllies(_owner[other], _owner[source]) && power.Targets.Contains(_typeId[other]))
            {
                Fix64 left = spent - Fix64.FromInt(power.Amount);
                if (left <= Fix64.Zero)
                {
                    _powerSpent.Remove(other);
                }
                else
                {
                    _powerSpent[other] = left;
                }
            }
        }
    }

    private readonly List<int> _powerScratch = new();

    private void HealAround(int source, AreaHeal heal)
    {
        foreach (int other in UnitsNear(new FixVector2(_x[source], _y[source]), heal.Radius))
        {
            if (other != source && _alive[other] && _buildLeft[other] == 0 && _hitPoints[other] < _maxHitPoints[other]
                && AreAllies(_owner[other], _owner[source]) && heal.Targets.Contains(_typeId[other])
                && (!IsAircraft(other) || _landedAt.ContainsKey(other)))
            {
                _hitPoints[other] = Math.Min(_maxHitPoints[other], _hitPoints[other] + heal.Amount);
            }
        }
    }
}
