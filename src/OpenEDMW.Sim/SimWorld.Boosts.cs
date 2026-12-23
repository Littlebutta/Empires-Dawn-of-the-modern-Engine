namespace OpenEDMW.Sim;

/// <summary>What a technology of the <see cref="ResearchEffectKind.Boosts"/> kind makes better.</summary>
public enum BoostKind
{
    /// <summary>More hit points, in percent.</summary>
    HitPoints = 1,

    /// <summary>Faster movement, in percent.</summary>
    Speed = 2,

    /// <summary>Harder blows and shots, in percent.</summary>
    Attack = 3,

    /// <summary>A longer line of sight, in percent.</summary>
    Sight = 4,

    /// <summary>Wider bursts of shells and bombs, in percent. Missiles launched from a base are not shots and stay as they are.</summary>
    BlastRadius = 5,

    /// <summary>Power comes back faster, in percent.</summary>
    PowerRecharge = 6,

    /// <summary>The percent of their price the units cost from now on.</summary>
    Price = 7,

    /// <summary>The percent of their training time the units take from now on.</summary>
    TrainTime = 8,

    /// <summary>Units that heal themselves (the Medical School) do so faster, in percent.</summary>
    SelfHeal = 9,

    /// <summary>The percent of the militia's price a peasant pays from now on.</summary>
    MilitiaPrice = 10,

    /// <summary>Mining camps bring up gold faster, in percent.</summary>
    CampGold = 11,
}

/// <summary>One thing a technology makes better for some of a player's units.</summary>
/// <param name="Kind">What gets better.</param>
/// <param name="Percent">By how much; for prices and training times the percent that is left.</param>
/// <param name="Scope">
/// Which types: 0 for all, otherwise a group named with <see cref="SimWorld.DefineBoostScope"/>
/// (the client uses the row of the game's unit set table).
/// </param>
public readonly record struct ResearchBoost(BoostKind Kind, int Percent, int Scope = 0);

/// <summary>
/// Technologies that make a whole class of a player's units better at once: the University's
/// Antibiotics, RAF, TNT, Motorized Transportation and their like. Each names what gets better,
/// by how much and for which types.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, SortedSet<int>> _boostScopes = new();
    private readonly SortedDictionary<(int Player, int Kind, int Scope), int> _techBoosts = new();

    // What GetBoost answered before; emptied whenever a boost is granted. Never walked through.
    private readonly Dictionary<(int Player, int Kind, int Type), int> _techBoostCache = new();

    /// <summary>Names a group of types that a boost may be for. Naming it again replaces it.</summary>
    public void DefineBoostScope(int scope, IEnumerable<int> typeIds)
    {
        if (scope <= 0)
        {
            return;
        }

        _boostScopes[scope] = new SortedSet<int>(typeIds);
        _techBoostCache.Clear();
    }

    /// <summary>True when a boost for a group is for a type: group 0 is for all, an unnamed group for none.</summary>
    public bool IsInBoostScope(int scope, int typeId) =>
        scope <= 0 || (_boostScopes.TryGetValue(scope, out SortedSet<int>? types) && types.Contains(typeId));

    private static bool IsShare(BoostKind kind) => kind is BoostKind.Price or BoostKind.TrainTime or BoostKind.MilitiaPrice;

    /// <summary>
    /// What a player's technologies give a type: for prices and training times the percent that
    /// is left (100 with none), for everything else the percent added (0 with none).
    /// </summary>
    public int GetBoost(int player, BoostKind kind, int typeId)
    {
        bool share = IsShare(kind);
        if (_techBoosts.Count == 0)
        {
            return share ? 100 : 0;
        }

        (int, int, int) key = (player, (int)kind, typeId);
        if (_techBoostCache.TryGetValue(key, out int cached))
        {
            return cached;
        }

        int value = share ? 100 : 0;
        foreach (((int owner, int held, int scope), int percent) in _techBoosts)
        {
            if (owner == player && held == (int)kind && IsInBoostScope(scope, typeId))
            {
                value = share ? value * percent / 100 : value + percent;
            }
        }

        _techBoostCache[key] = value;
        return value;
    }

    /// <summary>A finished technology's boosts take hold: on the units that stand, and on all that follow.</summary>
    private void GrantBoosts(int player, IReadOnlyList<ResearchBoost>? boosts)
    {
        if (boosts is null)
        {
            return;
        }

        foreach (ResearchBoost boost in boosts)
        {
            bool share = IsShare(boost.Kind);
            int percent = share ? Math.Clamp(boost.Percent, 1, 100) : Math.Max(0, boost.Percent);
            (int, int, int) key = (player, (int)boost.Kind, Math.Max(0, boost.Scope));
            if (_techBoosts.TryGetValue(key, out int held))
            {
                _techBoosts[key] = share ? Math.Max(1, held * percent / 100) : held + percent;
            }
            else
            {
                _techBoosts[key] = percent;
            }

            _techBoostCache.Clear();
            if (boost.Kind is not (BoostKind.HitPoints or BoostKind.Speed or BoostKind.Attack))
            {
                continue;
            }

            for (int unit = 0; unit < _alive.Count; unit++)
            {
                if (_alive[unit] && _owner[unit] == player && !_buildingTypes.ContainsKey(_typeId[unit]) && IsInBoostScope(boost.Scope, _typeId[unit]))
                {
                    ApplyBoost(unit, boost.Kind, percent);
                }
            }
        }
    }

    /// <summary>Gives a new unit, or one that has just changed its type, what its player's technologies add to its body.</summary>
    private void ApplyBoosts(int unit)
    {
        if (_techBoosts.Count == 0 || _buildingTypes.ContainsKey(_typeId[unit]))
        {
            return;
        }

        foreach (((int owner, int kind, int scope), int percent) in _techBoosts)
        {
            if (owner == _owner[unit] && (BoostKind)kind is BoostKind.HitPoints or BoostKind.Speed or BoostKind.Attack && IsInBoostScope(scope, _typeId[unit]))
            {
                ApplyBoost(unit, (BoostKind)kind, percent);
            }
        }
    }

    private void ApplyBoost(int unit, BoostKind kind, int percent)
    {
        switch (kind)
        {
            case BoostKind.HitPoints:
                _maxHitPoints[unit] = (int)((long)_maxHitPoints[unit] * (100 + percent) / 100);
                _hitPoints[unit] = (int)((long)_hitPoints[unit] * (100 + percent) / 100);
                break;
            case BoostKind.Speed:
                _speedPerTick[unit] = _speedPerTick[unit] * Fix64.FromRatio(100 + percent, 100);
                break;
            case BoostKind.Attack:
                _attackDamage[unit] = (int)((long)_attackDamage[unit] * (100 + percent) / 100);
                break;
        }
    }

    /// <summary>How long a player trains a type, after technologies, in ticks.</summary>
    public int GetTrainTicks(int player, int typeId) =>
        _unitTypes.TryGetValue(typeId, out UnitType type) ? TrainTicksFor(player, type) : 0;

    private int TrainTicksFor(int player, UnitType type)
    {
        int ticks = Math.Max(1, type.TrainTicks);
        int share = GetBoost(player, BoostKind.TrainTime, type.TypeId);
        return share == 100 ? ticks : Math.Max(1, ticks * share / 100);
    }

    private void MixBoosts(Action<long> mix)
    {
        mix(_techBoosts.Count);
        foreach (((int player, int kind, int scope), int percent) in _techBoosts)
        {
            mix(player);
            mix(kind);
            mix(scope);
            mix(percent);
        }

        mix(_boostScopes.Count);
        foreach ((int scope, SortedSet<int> types) in _boostScopes)
        {
            mix(scope);
            mix(types.Count);
            foreach (int type in types)
            {
                mix(type);
            }
        }
    }
}
