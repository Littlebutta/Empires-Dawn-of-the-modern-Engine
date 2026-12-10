namespace OpenEDMW.Sim;

/// <summary>The two ways the game can be played, as the lobby's "Game Variant" picture chooses.</summary>
public enum GameVariant
{
    /// <summary>
    /// Empire Builder: in the game's words, more resources per site but at most 6 citizens on
    /// one, technologies two for the price of one, dearer age advances, stronger walls and towers.
    /// </summary>
    EmpireBuilder = 0,

    /// <summary>Action: up to 16 citizens on a site, faster gathering, cheaper age advances.</summary>
    Action = 1,
}

/// <summary>The lobby's settings for a match; every computer of a network match gets the same.</summary>
/// <param name="StartEpoch">The epoch everyone starts in; 0 keeps the nations' own first epoch.</param>
/// <param name="EndEpoch">The last epoch anyone may advance to; 0 for no limit.</param>
/// <param name="PopulationLimit">The population of the whole world, shared evenly by the players; 0 for no limit.</param>
/// <param name="Variant">Empire Builder or Action.</param>
/// <param name="Deathmatch">Everyone starts with plenty of everything.</param>
/// <param name="RevealMap">Everyone starts with the whole map explored.</param>
/// <param name="LockTeams">Nobody may change sides during the match.</param>
/// <param name="WondersForVictory">A player wins by building a wonder and keeping it standing.</param>
/// <param name="Teams">Team of each player, player 1 first; 0 for none.</param>
public sealed record MatchRules(
    int StartEpoch = 0,
    int EndEpoch = 0,
    int PopulationLimit = 0,
    GameVariant Variant = GameVariant.EmpireBuilder,
    bool Deathmatch = false,
    bool RevealMap = false,
    bool LockTeams = false,
    bool WondersForVictory = false,
    IReadOnlyList<int>? Teams = null);

/// <summary>Match settings, population and the game variants.</summary>
public sealed partial class SimWorld
{
    /// <summary>What everyone's stockpiles start at in a deathmatch, of each resource.</summary>
    public const int DeathmatchStockpile = 20000;

    /// <summary>People every player has room for before building houses (my guess; the tables give town centres none).</summary>
    public const int BasePopulationCapacity = 20;

    private readonly SortedDictionary<int, int> _housing = new();
    private readonly SortedSet<int> _noHousesNeeded = new();

    /// <summary>The settings the match was started with.</summary>
    public MatchRules Rules { get; private set; } = new();

    /// <summary>Most people one player may have: the world's limit shared evenly; 0 for no limit.</summary>
    public int PopulationLimitPerPlayer { get; private set; }

    /// <summary>
    /// Puts the lobby's settings in place: teams, the shared population limit, the variant, the
    /// last epoch, a deathmatch's stockpiles and a revealed map. Call once, after the players'
    /// first units exist and before the first tick.
    /// </summary>
    /// <param name="rules">The settings.</param>
    /// <param name="players">Players in the match, numbered from 1.</param>
    public void ApplyRules(MatchRules rules, int players)
    {
        Rules = rules;
        TeamsLocked = rules.LockTeams;
        PopulationLimitPerPlayer = rules.PopulationLimit > 0 ? Math.Max(1, rules.PopulationLimit / Math.Max(1, players)) : 0;
        for (int player = 1; player <= players; player++)
        {
            if (rules.Teams is not null && player <= rules.Teams.Count)
            {
                SetTeam(player, rules.Teams[player - 1]);
            }

            if (rules.StartEpoch > 0 && GetEpoch(player) < rules.StartEpoch)
            {
                SetEpoch(player, rules.StartEpoch);
            }

            if (rules.RevealMap)
            {
                ExploreMap(player);
            }

            if (rules.Deathmatch)
            {
                for (int kind = 0; kind < ResourceKindCount; kind++)
                {
                    int missing = DeathmatchStockpile - GetStockpile(player, (ResourceKind)kind);
                    AddToStockpile(player, (ResourceKind)kind, missing);
                }
            }
        }
    }

    /// <summary>True when the match's last epoch keeps a player from advancing to an epoch.</summary>
    public bool IsBeyondLastEpoch(int epoch) => Rules.EndEpoch > 0 && epoch > Rules.EndEpoch;

    /// <summary>A building type gives room for people once finished (a house gives 10).</summary>
    public void DefineHousing(int typeId, int people)
    {
        if (people > 0)
        {
            _housing[typeId] = people;
        }
    }

    /// <summary>A player whose nation needs no houses (the French and the Germans): it has room up to the limit.</summary>
    public void SetNoHousesNeeded(int player, bool none)
    {
        if (none)
        {
            _noHousesNeeded.Add(player);
        }
        else
        {
            _noHousesNeeded.Remove(player);
        }
    }

    /// <summary>People a player has: every living unit that is not a building.</summary>
    public int GetPopulation(int player)
    {
        int people = 0;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && !_buildingTypes.ContainsKey(_typeId[unit]))
            {
                people++;
            }
        }

        return people;
    }

    /// <summary>
    /// How many people a player has room for: houses and the starting room, or the limit itself
    /// for nations that need no houses; never more than the player's share of the world limit.
    /// int.MaxValue when there is neither a limit nor any housing in the game.
    /// </summary>
    public int GetPopulationCapacity(int player)
    {
        int limit = PopulationLimitPerPlayer > 0 ? PopulationLimitPerPlayer : int.MaxValue;
        if (_housing.Count == 0 || _noHousesNeeded.Contains(player))
        {
            return limit;
        }

        int room = BasePopulationCapacity;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _buildLeft[unit] == 0 && _housing.TryGetValue(_typeId[unit], out int people))
            {
                room += people;
            }
        }

        return Math.Min(room, limit);
    }

    /// <summary>True when a player has room for one more person.</summary>
    public bool HasRoomForOneMore(int player) => GetPopulation(player) < GetPopulationCapacity(player);

    /// <summary>Gathering speed of the variant, in percent: Action gathers faster (by a quarter, my guess).</summary>
    private int VariantGatherPercent => Rules.Variant == GameVariant.Action ? 125 : 100;

    /// <summary>Price of an age advance in the variant, in percent: dearer in Empire Builder, cheaper in Action (by a quarter, my guess).</summary>
    private int VariantAdvancePercent => Rules.Variant == GameVariant.Action ? 75 : 100;

    private void MixRuleState(Action<long> mix)
    {
        mix(PopulationLimitPerPlayer);
        mix((long)Rules.Variant);
        mix(Rules.EndEpoch);
        mix(_noHousesNeeded.Count);
        foreach (int player in _noHousesNeeded)
        {
            mix(player);
        }

        mix(_housing.Count);
        foreach ((int type, int people) in _housing)
        {
            mix(type);
            mix(people);
        }
    }
}
