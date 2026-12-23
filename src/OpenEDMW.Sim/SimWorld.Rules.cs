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
/// <param name="DayCycleMinutes">Minutes of game time for one whole day and night; 0 for none (always day).</param>
/// <param name="Biome">The land of the map (looks only); Random lets the map's seed choose.</param>
public sealed record MatchRules(
    int StartEpoch = 0,
    int EndEpoch = 0,
    int PopulationLimit = 0,
    GameVariant Variant = GameVariant.EmpireBuilder,
    bool Deathmatch = false,
    bool RevealMap = false,
    bool LockTeams = false,
    bool WondersForVictory = false,
    IReadOnlyList<int>? Teams = null,
    int DayCycleMinutes = 0,
    MapBiome Biome = MapBiome.Random);

/// <summary>Match settings, population and the game variants.</summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// What everyone's stockpiles start at in a deathmatch: the "Death Match" row of
    /// db/dbstartingresources.dat gives 15000 of each resource but gold, which gets 2000.
    /// </summary>
    public const int DeathmatchStockpile = 15000;

    /// <summary>Gold in a deathmatch (the same table row).</summary>
    public const int DeathmatchGold = 2000;

    /// <summary>
    /// People every player has room for without houses in an Action game, on top of the town
    /// centre's 10 (dbobjects +644): Action starts everyone with 20 citizens, so it gives room for
    /// them (the object table's "XSP - Invisible House" is worth 10, most likely two per player).
    /// </summary>
    public const int ActionBasePopulationCapacity = 20;

    /// <summary>
    /// People every player has room for without any building: none in Empire Builder, where the
    /// town centre and houses give all the room (+644); <see cref="ActionBasePopulationCapacity"/>
    /// in Action.
    /// </summary>
    public int BasePopulationCapacity => Rules.Variant == GameVariant.Action ? ActionBasePopulationCapacity : 0;

    private readonly SortedDictionary<int, int> _housing = new();
    private readonly SortedSet<int> _noHousesNeeded = new();

    /// <summary>The settings the match was started with.</summary>
    public MatchRules Rules { get; private set; } = new();

    /// <summary>Most people one player may have: the world's limit shared evenly; 0 for no limit.</summary>
    public int PopulationLimitPerPlayer { get; private set; }

    /// <summary>The least room a player's share of the world limit gives (never more than the whole limit).</summary>
    public const int MinimumPopulationShare = 100;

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
        _playerCount = players;
        ScaleMinesForVariant();
        TeamsLocked = rules.LockTeams;
        // Shared evenly, but never so thin that houses stop counting in a crowded match.
        PopulationLimitPerPlayer = rules.PopulationLimit > 0
            ? Math.Max(rules.PopulationLimit / Math.Max(1, players), Math.Min(rules.PopulationLimit, MinimumPopulationShare))
            : 0;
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

            // Advances are priced by how many ages a player has gone up since now.
            _startEpoch[player] = GetEpoch(player);

            if (rules.Deathmatch)
            {
                for (int kind = 0; kind < ResourceKindCount; kind++)
                {
                    int target = (ResourceKind)kind == ResourceKind.Gold ? DeathmatchGold : DeathmatchStockpile;
                    int missing = target - GetStockpile(player, (ResourceKind)kind);
                    AddToStockpile(player, (ResourceKind)kind, missing);
                }
            }
        }
    }

    /// <summary>How long a finished wonder must stand for a wonder victory: 10 minutes (my guess; the game's tables do not say).</summary>
    public const int WonderVictoryTicks = 10 * 60 * TicksPerSecond;

    private readonly SortedSet<int> _wonderTypes = new();
    private readonly SortedDictionary<int, int> _wonderSince = new();
    private readonly SortedSet<int> _defeated = new();
    private readonly SortedSet<int> _resigned = new();
    private readonly SortedSet<int> _everProduced = new();
    private readonly HashSet<int> _keepsOwnerIn = new();
    private readonly SortedSet<int> _victors = new();
    private int _playerCount;

    /// <summary>Players who lost everything, in the order nobody cares about.</summary>
    public IReadOnlyCollection<int> DefeatedPlayers => _defeated;

    /// <summary>Players who won; empty while the match goes on.</summary>
    public IReadOnlyCollection<int> Victors => _victors;

    /// <summary>True once the match has a winner.</summary>
    public bool IsOver => _victors.Count > 0;

    /// <summary>Players in the match, numbered from 1 (as the lobby set it up).</summary>
    public int PlayerCount => _playerCount;

    /// <summary>True once a player is out: they lost what kept them in, gave up, or their side lost.</summary>
    public bool IsDefeated(int player) => _defeated.Contains(player);

    /// <summary>True for a player who gave up (<see cref="CommandType.Resign"/>); they count as defeated too.</summary>
    public bool HasResigned(int player) => _resigned.Contains(player);

    /// <summary>
    /// A building type keeps its owner in the match (the object table's +594 mark: town centres,
    /// barracks, docks, temples, universities, wonders...): a player with none of the marked
    /// kinds finished is defeated, as in the original. Until some type is marked, any building
    /// that makes units does.
    /// </summary>
    public void DefineKeepsOwnerIn(int typeId) => _keepsOwnerIn.Add(typeId);

    /// <summary>Carries out <see cref="CommandType.Resign"/>: the player is out at once.</summary>
    private void Resign(int player)
    {
        if (player <= NeutralPlayer || (_playerCount > 0 && player > _playerCount) || IsOver)
        {
            return;
        }

        _resigned.Add(player);
        _defeated.Add(player);
        _wonderSince.Remove(player);
    }

    /// <summary>A building type is a wonder: with Wonders For Victory on, holding one finished long enough wins.</summary>
    public void DefineWonder(int typeId) => _wonderTypes.Add(typeId);

    /// <summary>
    /// Ticks left until a player wins by their wonder; -1 when they hold no finished wonder or
    /// the match has no wonder victory.
    /// </summary>
    public int WonderTicksLeft(int player) =>
        Rules.WondersForVictory && _wonderSince.TryGetValue(player, out int since) ? Math.Max(0, since + WonderVictoryTicks - Tick) : -1;

    /// <summary>
    /// Finishes an age advance at once, as if researched: the player moves on to its epoch and,
    /// for the advance to the World Wars, becomes the new nation. Used for a later starting age.
    /// </summary>
    public void GrantAdvance(int player, int researchId)
    {
        if (!_researches.TryGetValue(researchId, out ResearchType? research) || research.Effect is not null)
        {
            return;
        }

        SetEpoch(player, Math.Max(GetEpoch(player), research.ToEpoch));
        if (research.Conversions is { Count: > 0 })
        {
            Convert(player, research.Conversions);
        }

        TakeAdvancePowers(player, researchId);
    }

    /// <summary>
    /// Once a second: players with nothing left are defeated, and so are players who have lost
    /// every finished building of the kinds that keep a player in (Empires_DMW.exe 0x5c95a8 and
    /// 0x59654e: the object table's +594 mark; without marks, every building that makes units).
    /// Soldiers and citizens alone do not keep a player in. A side that never had such a
    /// building, like a herd of animals, lasts as long as any of it lives. Once out, a player
    /// stays out, and what is left of theirs no longer holds the match up: the last side of
    /// players still in, or the holder of a wonder that stood long enough, wins with its allies.
    /// </summary>
    private void JudgeMatch()
    {
        if (_playerCount < 2 || IsOver || Tick % TicksPerSecond != 0)
        {
            return;
        }

        bool marked = _keepsOwnerIn.Count > 0;
        var makers = new SortedSet<int>();
        if (!marked)
        {
            foreach (UnitType type in _unitTypes.Values)
            {
                if (_buildingTypes.ContainsKey(type.TrainedAtTypeId))
                {
                    makers.Add(type.TrainedAtTypeId);
                }
            }
        }

        var holding = new SortedSet<int>();
        var standing = new SortedSet<int>();
        var producing = new SortedSet<int>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] < 1 || _owner[unit] > _playerCount)
            {
                continue;
            }

            standing.Add(_owner[unit]);
            if (marked ? _keepsOwnerIn.Contains(_typeId[unit]) && _buildLeft[unit] == 0 : makers.Contains(_typeId[unit]))
            {
                producing.Add(_owner[unit]);
                _everProduced.Add(_owner[unit]);
            }

            if (_buildLeft[unit] == 0 && _wonderTypes.Contains(_typeId[unit]))
            {
                holding.Add(_owner[unit]);
            }
        }

        for (int player = 1; player <= _playerCount; player++)
        {
            if (!standing.Contains(player) || (_everProduced.Contains(player) && !producing.Contains(player)))
            {
                _defeated.Add(player);
            }

            if (!holding.Contains(player) || _defeated.Contains(player))
            {
                _wonderSince.Remove(player);
            }
            else if (Rules.WondersForVictory && !_wonderSince.ContainsKey(player))
            {
                _wonderSince[player] = Tick;
            }
        }

        int winner = -1;
        foreach ((int player, int since) in _wonderSince)
        {
            if (Tick - since >= WonderVictoryTicks)
            {
                winner = player;
                break;
            }
        }

        if (winner < 0)
        {
            // The last side standing: everyone still in is allied with the first of them.
            int first = -1;
            foreach (int player in standing)
            {
                if (_defeated.Contains(player))
                {
                    continue;
                }

                if (first < 0)
                {
                    first = player;
                }
                else if (!AreAllies(first, player))
                {
                    return;
                }
            }

            winner = first;
        }

        if (winner < 0)
        {
            return;
        }

        DeclareWinner(winner);
    }

    /// <summary>The match ends: the winner and its allies still in win, everyone else is out.</summary>
    private void DeclareWinner(int winner)
    {
        for (int player = 1; player <= _playerCount; player++)
        {
            if (player == winner || (AreAllies(winner, player) && !_defeated.Contains(player)))
            {
                _victors.Add(player);
            }
            else
            {
                _defeated.Add(player);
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

    /// <summary>People a player has: every living unit that is not a building, less those garrisoned in a fortress.</summary>
    public int GetPopulation(int player)
    {
        int people = 0;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && !_buildingTypes.ContainsKey(_typeId[unit]) && !IsOffTheCount(unit))
            {
                people += _populationCost.TryGetValue(_typeId[unit], out int cost) ? cost : 1;
            }
        }

        return people;
    }

    /// <summary>
    /// How many people a player has room for: houses and the starting room, or the limit itself
    /// for nations that need no houses; never more than the player's share of the world limit.
    /// int.MaxValue when there is neither a limit nor any housing in the game, or with "/gooch" on.
    /// </summary>
    public int GetPopulationCapacity(int player)
    {
        if (HasCheat(player, CheatCode.Gooch))
        {
            // "/gooch" lifts every population limit.
            return int.MaxValue;
        }

        int extra = GetExtraRoom(player);
        int limit = PopulationLimitPerPlayer > 0 ? PopulationLimitPerPlayer + extra : int.MaxValue;
        if (_herdPlayers.Contains(player))
        {
            // Animals need no houses: each Ox makes room for a herd.
            return Math.Min(HerdCapacity(player), limit);
        }

        if (_housing.Count == 0 || _noHousesNeeded.Contains(player))
        {
            return limit;
        }

        int room = BasePopulationCapacity + extra;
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

    private readonly SortedDictionary<int, int> _populationCost = new();

    /// <summary>A unit type that counts as more than one person (cavalry and tanks 2, the heaviest tanks 3 or 4).</summary>
    public void DefinePopulationCost(int typeId, int people)
    {
        if (people > 1)
        {
            _populationCost[typeId] = people;
        }
    }

    /// <summary>People a unit type counts as toward the population limit.</summary>
    public int GetPopulationCost(int typeId) => _populationCost.TryGetValue(typeId, out int cost) ? cost : 1;

    /// <summary>True when a player has room for a unit of this type.</summary>
    public bool HasRoomFor(int player, int typeId)
    {
        int room = GetPopulationCapacity(player);
        return room == int.MaxValue || GetPopulation(player) + GetPopulationCost(typeId) <= room;
    }

    /// <summary>
    /// How long a unit of a resource takes to gather in this variant, in percent of the object
    /// table's work time. The game multiplies every work time by its variant's factor for the
    /// resource: dbgamevariant +260 food, +264 wood, +272 stone and +268 gold, loaded at 0x51cf2d
    /// into the variant's +0x5c, +0x60, +0x64 and +0x68 and read by resource kind for citizens and
    /// boats (0x6ebedc), mine shafts and England's food warehouse (0x6dd623, 0x6dd98c). Empire
    /// Builder: 2.5, 2.5, 1.9 and 2.0; Action: 1 each. Iron, which no map holds, takes gold's.
    /// </summary>
    public int VariantWorkPercent(ResourceKind kind) => Rules.Variant == GameVariant.Action
        ? 100
        : kind switch
        {
            ResourceKind.Food => 250,
            ResourceKind.Wood => 250,
            ResourceKind.Stone => 190,
            _ => 200,
        };

    /// <summary>Steps a second of the game's program, whose countdowns <see cref="BuildingWorkTicks"/> follows.</summary>
    public const int OriginalStepsPerSecond = 15;

    /// <summary>Milliseconds the game's program takes off a countdown each step (1000 / 15, rounded).</summary>
    public const int OriginalStepMilliseconds = 67;

    /// <summary>
    /// Ticks a producing building (England's food warehouse, a mine shaft, the Brandenburg Gate)
    /// takes to make <paramref name="units"/> units at <paramref name="millisecondsPerUnit"/> of
    /// work each (the object table's time). As the game's program does it (0x6dd741..0x6dd771): the
    /// work time is stretched by the variant (<see cref="VariantWorkPercent"/>) and counted down by
    /// 67 ms a step, and the unit is made on the step after the countdown reaches 0, so each unit
    /// takes its whole steps plus one. A mine shaft's 872 ms a unit of gold in an Action game: 14 + 1
    /// steps, one second.
    /// </summary>
    public int BuildingWorkTicks(int millisecondsPerUnit, ResourceKind kind, int units)
    {
        long timer = (((long)Math.Max(1, millisecondsPerUnit) * VariantWorkPercent(kind)) + 50) / 100;
        long steps = ((timer + OriginalStepMilliseconds - 1) / OriginalStepMilliseconds) + 1;
        long ticks = ((steps * Math.Max(1, units) * TicksPerSecond) + (OriginalStepsPerSecond / 2)) / OriginalStepsPerSecond;
        return (int)Math.Clamp(ticks, 1, int.MaxValue);
    }

    /// <summary>
    /// What a mine (gold, stone or iron) holds when the match starts, in percent of its amount on
    /// the map: the variant table's +256, 1.3 in Action and 7 in Empire Builder. As the match
    /// starts the game's program multiplies the amount of every object of resource kind 4 to 6
    /// by it, rounded, and adds <see cref="MineAmountSpread"/> (0x5909f8, called from 0x638452).
    /// Other sites (trees, bushes, fish, game) keep the table's amount. (The table's 2.86 for
    /// Empire Builder, +240, is not for sites: it scales what an ability hands out, 0x4d6937.)
    /// </summary>
    public int MineAmountPercent => Rules.Variant == GameVariant.Action ? 130 : 700;

    /// <summary>
    /// How far each mine's amount strays from <see cref="MineAmountPercent"/>, either way, drawn
    /// evenly for each mine: the variant table's +292, 500 in Action and 5000 in Empire Builder.
    /// </summary>
    public int MineAmountSpread => Rules.Variant == GameVariant.Action ? 500 : 5000;

    /// <summary>
    /// Citizens that may gather at one resource site at a time: 6 in Empire Builder, 20 in
    /// Action. The game's program copies the variant table's +304 (6 Scenario, 20 Action, 6
    /// Empire Builder) to each player (+0xe84, 0x5cd8dc) and turns gatherers away from a site
    /// that holds that many (0x6e74be); the lobby's help still says "up to 16" for Action. Farm
    /// plots keep their one farmer.
    /// </summary>
    public int GatherersPerSite => Rules.Variant == GameVariant.Action ? 20 : 6;

    /// <summary>
    /// How many an innovation or classified project purchase gives, times its own count: 2 in
    /// Empire Builder, 1 in Action. When such a research finishes, the game's program stores it
    /// (its count, or 1) times the variant table's +308 (1 Scenario, 1 Action, 2 Empire Builder)
    /// (0x67371c via 0x672e8c), which the lobby calls "All Technologies are researched 2 for the
    /// price of 1".
    /// </summary>
    public int ResearchUsesFactor => Rules.Variant == GameVariant.EmpireBuilder ? 2 : 1;

    private bool _sitesScaled;
    private int[] _siteCounts = Array.Empty<int>();

    /// <summary>How many sites <see cref="_siteCounts"/> counted when this tick began (it may have room for more).</summary>
    private int _siteCountsLength;

    /// <summary>The sites whose count went up since the counts were last cleared (some more than once).</summary>
    private readonly List<int> _siteCountsUsed = new();

    /// <summary>The variant's mines: once, when the rules are set, every mine on the map takes its variant's amount.</summary>
    private void ScaleMinesForVariant()
    {
        if (_sitesScaled)
        {
            return;
        }

        _sitesScaled = true;
        int percent = MineAmountPercent;
        int spread = MineAmountSpread;
        for (int node = 0; node < _nodeAmount.Count; node++)
        {
            if (_nodeHome[node] < 0 && _nodeLimit[node] == 0 && _nodeAmount[node] > 0
                && (ResourceKind)_nodeKind[node] is ResourceKind.Gold or ResourceKind.Stone or ResourceKind.Iron)
            {
                long amount = ((((long)_nodeAmount[node] * percent) + 50) / 100) + MineSpreadDraw(node, spread);
                _nodeAmount[node] = (int)Math.Clamp(amount, 1, int.MaxValue);
            }
        }
    }

    /// <summary>
    /// A mine's share of <see cref="MineAmountSpread"/>, from -spread to +spread: drawn from where
    /// the mine lies and its number, so that every machine in a match draws the same.
    /// </summary>
    private int MineSpreadDraw(int node, int spread)
    {
        if (spread <= 0)
        {
            return 0;
        }

        ulong z = unchecked(((ulong)_nodeX[node].Raw * 0x9E3779B97F4A7C15UL) ^ ((ulong)_nodeY[node].Raw * 0xC2B2AE3D27D4EB4FUL) ^ ((ulong)node * 0x165667B19E3779F9UL));
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        z ^= z >> 31;
        return (int)(z % (ulong)((2 * spread) + 1)) - spread;
    }

    /// <summary>Once a tick, before the orders run: how many gatherers are at work on each site.</summary>
    private void StepSiteCounts()
    {
        // Only the counts that went up are cleared: clearing a count for every tree, mine and
        // farm plot of the map in every tick (or making the table anew for each new plot) was a
        // fortieth of the whole tick late in a match.
        foreach (int node in _siteCountsUsed)
        {
            _siteCounts[node] = 0;
        }

        _siteCountsUsed.Clear();
        int count = _nodeKind.Count;
        if (_siteCounts.Length < count)
        {
            Array.Resize(ref _siteCounts, Math.Max(count, _siteCounts.Length * 2));
        }

        _siteCountsLength = count;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (WorksAt(unit, _gatherNode[unit]))
            {
                CountAtSite(_gatherNode[unit]);
            }
        }
    }

    private void CountAtSite(int node)
    {
        if (_siteCounts[node]++ == 0)
        {
            _siteCountsUsed.Add(node);
        }
    }

    private bool WorksAt(int unit, int node) =>
        node >= 0 && node < _siteCountsLength && _alive[unit] && _gatherNode[unit] == node && _gatherPhase[unit] != GatherIdle;

    /// <summary>True when a site can take the unit as one more gatherer (or already has it).</summary>
    private bool SiteHasRoom(int node, int unit) =>
        _nodeLimit[node] > 0 || node >= _siteCountsLength || WorksAt(unit, node) || _siteCounts[node] < GatherersAllowedAt(node, _owner[unit]);

    /// <summary>
    /// Miners the Mining Guild lets work one gold or stone mine: "The French can assign more
    /// miners to a single mine than other civilizations." The nation power table's row for it
    /// ("Advanced Mining", row 48) holds an 8; the game's program gives the player the larger of
    /// it and the variant's number (0x797295), so it counts in Empire Builder only.
    /// </summary>
    public const int MiningGuildMiners = 8;

    /// <summary>How many of a player's gatherers one site takes at a time.</summary>
    public int GatherersAllowedAt(int node, int player) =>
        (uint)node < (uint)_nodeKind.Count && (ResourceKind)_nodeKind[node] is ResourceKind.Gold or ResourceKind.Stone && HasPower(player, CivPowers.MiningGuild)
            ? Math.Max(GatherersPerSite, MiningGuildMiners)
            : GatherersPerSite;

    /// <summary>Keeps the count right when a unit is sent to a site within a tick.</summary>
    private void NoteSiteJoined(int unit, int node)
    {
        if (WorksAt(unit, node))
        {
            return;
        }

        if (WorksAt(unit, _gatherNode[unit]))
        {
            _siteCounts[_gatherNode[unit]]--;
        }

        if (node >= 0 && node < _siteCountsLength)
        {
            CountAtSite(node);
        }
    }

    /// <summary>How many gatherers were at work on a site when this tick began.</summary>
    public int GetGatherersAt(int nodeId) => nodeId >= 0 && nodeId < _siteCountsLength ? _siteCounts[nodeId] : 0;

    // The game's age advance price: the table price times a share chosen by how many ages the
    // player has advanced since the match began. The exe (0x66f352, 0x67154e) reads the
    // variant's factors from dbgamevariant: the first by rec192 x rec224, the second by rec192 x
    // rec228, every later one by rec192 (Empire Builder ("Standard") 1.6, 0.5, 1.0; Action
    // ("Tournament") 1.2, 0.5, 0.625). Devin, who plays the original, confirmed the first in
    // Empire Builder (Korea's 1300 food and gold is 1040) but found the second at the table's
    // own 1600, not the 2560 that reading gives, so Empire Builder charges the table price after
    // the first advance. The later Empire Builder advances follow the second until seen.
    private static readonly int[] EmpireBuilderAdvancePercent = { 80, 100, 100 };
    private static readonly int[] ActionAdvancePercent = { 60, 75, 120 };

    /// <summary>The epoch each player stood in when the match began (set by <see cref="ApplyRules"/>).</summary>
    private readonly SortedDictionary<int, int> _startEpoch = new();

    /// <summary>Price of the player's next age advance in the variant, in percent of the table price.</summary>
    private int VariantAdvancePercent(int player)
    {
        int[] steps = Rules.Variant == GameVariant.Action ? ActionAdvancePercent : EmpireBuilderAdvancePercent;
        int advanced = Math.Max(0, GetEpoch(player) - _startEpoch.GetValueOrDefault(player, GetEpoch(player)));
        return steps[Math.Min(advanced, steps.Length - 1)];
    }

    private void MixRuleState(Action<long> mix)
    {
        mix(PopulationLimitPerPlayer);
        mix((long)Rules.Variant);
        mix(Rules.EndEpoch);
        mix(Rules.DayCycleMinutes);
        foreach ((int player, int epoch) in _startEpoch)
        {
            mix(player);
            mix(epoch);
        }

        mix(_noHousesNeeded.Count);
        foreach (int player in _noHousesNeeded)
        {
            mix(player);
        }

        // Who is out, who gave up, who has made anything and who won: the players themselves,
        // not only how many (two computers each dropping the other's player matched before).
        foreach (SortedSet<int> players in new[] { _defeated, _resigned, _everProduced, _victors })
        {
            mix(players.Count);
            foreach (int player in players)
            {
                mix(player);
            }
        }
        foreach ((int player, int since) in _wonderSince)
        {
            mix(player);
            mix(since);
        }

        mix(_populationCost.Count);
        foreach ((int type, int people) in _populationCost)
        {
            mix(type);
            mix(people);
        }

        mix(_housing.Count);
        foreach ((int type, int people) in _housing)
        {
            mix(type);
            mix(people);
        }
    }
}
