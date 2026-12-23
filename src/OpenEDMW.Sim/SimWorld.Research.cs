namespace OpenEDMW.Sim;

/// <summary>
/// Technologies and innovations: researches that change how fast a player gathers, how much
/// their buildings make, or what one type of their units can do.
/// </summary>
public sealed partial class SimWorld
{
    private const int GatherGroupCount = 7;

    private readonly SortedSet<(int Player, int Research)> _researched = new();
    private readonly SortedDictionary<int, int[]> _gatherBonus = new();
    private readonly SortedDictionary<int, int> _incomeBonus = new();
    private readonly SortedDictionary<(int Player, int Research), int> _innovationsHeld = new();
    private readonly SortedDictionary<(int Player, int Type), int> _innovated = new();
    private readonly SortedSet<int> _lockedTypes = new();
    private readonly SortedSet<(int Player, int Type)> _unlockedTypes = new();
    private readonly SortedSet<(int Player, int Type)> _replacedTypes = new();

    /// <summary>False while a type waits for an upgrade the player has not researched, or after an upgrade replaced it.</summary>
    public bool IsTypeUnlocked(int player, int typeId) =>
        !_replacedTypes.Contains((player, typeId)) && (!_lockedTypes.Contains(typeId) || _unlockedTypes.Contains((player, typeId)));

    /// <summary>Notes the types an upgrade research unlocks, so that they wait for it.</summary>
    private void LockUnlocks(ResearchType research)
    {
        if (research.Effect is { Kind: ResearchEffectKind.Upgrade } && research.Unlocks is not null)
        {
            foreach (int type in research.Unlocks)
            {
                _lockedTypes.Add(type);
            }
        }
    }

    /// <summary>True once a player has finished a technology or innovation.</summary>
    public bool HasResearched(int player, int researchId) => _researched.Contains((player, researchId));

    /// <summary>The extra speed in percent that a player's gatherers of a group have from technologies.</summary>
    public int GetGatherBonus(int player, GatherGroup group) =>
        _gatherBonus.TryGetValue(player, out int[]? bonus) ? bonus[(int)group] : 0;

    /// <summary>How many of an innovation a player has researched and not given out yet.</summary>
    public int GetInnovationsHeld(int player, int researchId) =>
        _innovationsHeld.TryGetValue((player, researchId), out int count) ? count : 0;

    /// <summary>The innovations a player holds, by research number, with how many of each.</summary>
    public IReadOnlyList<(int Research, int Count)> GetHeldInnovations(int player)
    {
        var held = new List<(int, int)>();
        foreach (((int owner, int research), int count) in _innovationsHeld)
        {
            if (owner == player && count > 0)
            {
                held.Add((research, count));
            }
        }

        return held;
    }

    /// <summary>The innovation given to a player's unit type, or null when it has none.</summary>
    public InnovationKind? GetInnovation(int player, int typeId) =>
        _innovated.TryGetValue((player, typeId), out int kind) ? (InnovationKind)kind : null;

    /// <summary>The group a node's gatherers belong to for gather-rate technologies.</summary>
    public GatherGroup GetGatherGroup(int nodeId) => _nodeWater[nodeId] ? GatherGroup.Fish : (ResourceKind)_nodeKind[nodeId] switch
    {
        ResourceKind.Wood => GatherGroup.Wood,
        ResourceKind.Gold => GatherGroup.Gold,
        ResourceKind.Stone => GatherGroup.Stone,
        ResourceKind.Iron => GatherGroup.Iron,
        _ => _nodeHome[nodeId] >= 0 ? GatherGroup.Farm : GatherGroup.Forage,
    };

    private int GatherBonus(int player, int node) => GetGatherBonus(player, GetGatherGroup(node));

    private int IncomeBonus(int player) => _incomeBonus.TryGetValue(player, out int bonus) ? bonus : 0;

    private void FinishTechnology(int player, ResearchType research)
    {
        ResearchEffect effect = research.Effect!;
        _researched.Add((player, research.Id));
        switch (effect.Kind)
        {
            case ResearchEffectKind.GatherRate when effect.Group is >= 0 and < GatherGroupCount:
                if (!_gatherBonus.TryGetValue(player, out int[]? bonus))
                {
                    bonus = new int[GatherGroupCount];
                    _gatherBonus[player] = bonus;
                }

                bonus[effect.Group] += effect.Percent;
                break;
            case ResearchEffectKind.Upgrade:
                foreach (int type in research.Unlocks ?? Array.Empty<int>())
                {
                    _unlockedTypes.Add((player, type));
                }

                if (research.Conversions is { Count: > 0 })
                {
                    foreach (int from in research.Conversions.Keys)
                    {
                        _replacedTypes.Add((player, from));
                    }

                    Convert(player, research.Conversions);
                }

                break;
            case ResearchEffectKind.IncomeRate:
                _incomeBonus[player] = IncomeBonus(player) + effect.Percent;
                break;
            case ResearchEffectKind.Project:
                // Each Classified Project of an epoch is bought once, as in the original; some
                // purchases give more than one use (the third value of the effect), and Empire
                // Builder doubles them.
                _innovationsHeld[(player, research.Id)] = GetInnovationsHeld(player, research.Id) + (Math.Max(1, effect.Percent) * ResearchUsesFactor);
                break;
            case ResearchEffectKind.Ballistics:
                GrantBallistics(player);
                break;
            case ResearchEffectKind.BuildingStrength:
                StrengthenBuildings(player, effect.Percent);
                break;
            case ResearchEffectKind.HalfPriceResearch:
                _halfPriceEpoch[player] = GetEpoch(player);
                break;
            case ResearchEffectKind.PopulationRoom:
                _extraRoom[player] = GetExtraRoom(player) + Math.Max(0, effect.Percent);
                break;
            case ResearchEffectKind.BuildingPrice:
                _buildingPricePercent[player] = Math.Clamp(effect.Percent, 1, 100);
                break;
            case ResearchEffectKind.Boosts:
                GrantBoosts(player, research.Boosts);
                break;
            case ResearchEffectKind.Innovation:
                // An innovation is bought once and held until it is given to a unit type (Devin:
                // armoury upgrades cannot be bought over and over); only then may it be bought
                // again, for another type, since a type takes one innovation for good. Empire
                // Builder gives two for one purchase.
                _innovationsHeld[(player, research.Id)] = GetInnovationsHeld(player, research.Id) + ResearchUsesFactor;
                break;
        }
    }

    private void GiveInnovation(int player, int researchId, int unit)
    {
        if (!IsAlive(unit) || _owner[unit] != player || _buildingTypes.ContainsKey(_typeId[unit]) || _speedPerTick[unit] <= Fix64.Zero
            || GetInnovationsHeld(player, researchId) <= 0
            || !_researches.TryGetValue(researchId, out ResearchType? research)
            || research.Effect is not { Kind: ResearchEffectKind.Innovation } effect
            || _innovated.ContainsKey((player, _typeId[unit])))
        {
            return;
        }

        _innovationsHeld[(player, researchId)]--;
        if (GetInnovationsHeld(player, researchId) <= 0)
        {
            _researched.Remove((player, researchId));
        }

        int type = _typeId[unit];

        // A type with two modes (a gun limbered and set up, a ship and its flagship form) is one
        // kind of unit: the innovation is for both.
        int otherMode = GetOtherMode(type);
        _innovated[(player, type)] = effect.Group;
        if (otherMode >= 0 && !_innovated.ContainsKey((player, otherMode)))
        {
            _innovated[(player, otherMode)] = effect.Group;
        }
        else
        {
            otherMode = -1;
        }

        for (int other = 0; other < _alive.Count; other++)
        {
            if (_alive[other] && _owner[other] == player && (_typeId[other] == type || _typeId[other] == otherMode))
            {
                ApplyTypeInnovation(other);
            }
        }
    }

    /// <summary>
    /// Gives a new unit, or one that has just changed its type or its owner, what its player's
    /// researches add: the innovation of its type and the technologies for its class.
    /// </summary>
    private void ApplyInnovation(int unit)
    {
        ApplyTypeInnovation(unit);
        ApplyBoosts(unit);
    }

    /// <summary>Gives a unit what the innovation of its type adds.</summary>
    private void ApplyTypeInnovation(int unit)
    {
        if (!_innovated.TryGetValue((_owner[unit], _typeId[unit]), out int kind))
        {
            return;
        }

        switch ((InnovationKind)kind)
        {
            case InnovationKind.Attack:
                _attackDamage[unit] = _attackDamage[unit] * 3 / 2;
                break;
            case InnovationKind.HitPoints:
                _maxHitPoints[unit] = _maxHitPoints[unit] * 3 / 2;
                _hitPoints[unit] = _hitPoints[unit] * 3 / 2;
                break;
            case InnovationKind.Range:
                _attackRange[unit] = _attackRange[unit] * Fix64.FromRatio(3, 2);
                break;
            case InnovationKind.Speed:
                _speedPerTick[unit] = _speedPerTick[unit] * Fix64.FromRatio(3, 2);
                break;
        }
    }

    private readonly SortedDictionary<int, int> _extraRoom = new();
    private readonly SortedDictionary<int, int> _buildingPricePercent = new();

    /// <summary>Room for people a player has from technologies, beside houses; it also lifts the player's limit.</summary>
    public int GetExtraRoom(int player) => _extraRoom.TryGetValue(player, out int room) ? room : 0;

    /// <summary>
    /// The percent of its price a building costs a player: 100, or less after War Footing for
    /// everything but walls, gates and towers.
    /// </summary>
    public int GetBuildingPricePercent(int player, int typeId) =>
        _buildingPricePercent.TryGetValue(player, out int percent) && !_defensiveTypes.Contains(typeId) ? percent : 100;

    /// <summary>True when a player's units of a type have an innovation of the given kind.</summary>
    private bool HasInnovation(int player, int typeId, InnovationKind kind) =>
        _innovated.TryGetValue((player, typeId), out int held) && held == (int)kind;

    /// <summary>What training a type costs a player, after a cost-reduction innovation.</summary>
    private UnitType CostFor(int player, UnitType type)
    {
        UnitType cost = _innovated.TryGetValue((player, type.TypeId), out int kind) && kind == (int)InnovationKind.CostReduction
            ? type with { Wood = type.Wood / 2, Stone = type.Stone / 2, Food = type.Food / 2, Gold = type.Gold / 2 }
            : type;
        int share = GetBoost(player, BoostKind.Price, type.TypeId);
        return share == 100
            ? cost
            : cost with { Wood = cost.Wood * share / 100, Stone = cost.Stone * share / 100, Food = cost.Food * share / 100, Gold = cost.Gold * share / 100 };
    }

    /// <summary>The training cost of a type for a player, after innovations.</summary>
    public (int Wood, int Stone, int Food, int Gold) GetTrainCost(int player, int typeId)
    {
        if (!_unitTypes.TryGetValue(typeId, out UnitType type))
        {
            return default;
        }

        UnitType cost = CostFor(player, type);
        return (cost.Wood, cost.Stone, cost.Food, cost.Gold);
    }

    private void MixResearchState(Action<long> mix)
    {
        MixBoosts(mix);
        mix(_researched.Count);
        foreach ((int player, int research) in _researched)
        {
            mix(player);
            mix(research);
        }

        foreach ((int player, int[] bonus) in _gatherBonus)
        {
            mix(player);
            foreach (int percent in bonus)
            {
                mix(percent);
            }
        }

        foreach ((int player, int bonus) in _incomeBonus)
        {
            mix(player);
            mix(bonus);
        }

        foreach (((int player, int research), int count) in _innovationsHeld)
        {
            mix(player);
            mix(research);
            mix(count);
        }

        foreach (((int player, int type), int kind) in _innovated)
        {
            mix(player);
            mix(type);
            mix(kind);
        }

        foreach ((int player, int type) in _unlockedTypes)
        {
            mix(player);
            mix(type);
        }

        foreach ((int player, int type) in _replacedTypes)
        {
            mix(player);
            mix(type);
        }
    }
}
