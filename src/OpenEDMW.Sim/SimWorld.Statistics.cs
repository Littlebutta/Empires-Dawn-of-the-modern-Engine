namespace OpenEDMW.Sim;

/// <summary>
/// What the Post Game Statistics screen shows, counted per player as the match goes: units and
/// buildings killed and lost, conversions, tributes, researches, the ages reached and when, the
/// most soldiers, citizens and wonders at once, and a point every 30 seconds for the timeline
/// graphs. The counts decide nothing in the match and are left out of the checksum; a loaded game
/// rebuilds them as it plays its orders again.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between two points of the timeline graphs: 30 seconds.</summary>
    public const int StatisticsSampleTicks = 30 * TicksPerSecond;

    /// <summary>Ticks between two counts of each player's soldiers, citizens and wonders.</summary>
    private const int StatisticsCountTicks = TicksPerSecond;

    private readonly SortedDictionary<int, PlayerStatistics> _statistics = new();

    /// <summary>The counts kept for a player (empty ones for a player not seen yet).</summary>
    public PlayerStatistics GetStatistics(int player) =>
        _statistics.TryGetValue(player, out PlayerStatistics? statistics) ? statistics : new PlayerStatistics();

    /// <summary>Tiles a player has explored (seen at least once).</summary>
    public int GetExploredTiles(int player)
    {
        if (!FogEnabled || SeesAll(player))
        {
            return Grid.Width * Grid.Height;
        }

        UpdateFogIfDue();
        if (!_fog.TryGetValue(player, out byte[]? map))
        {
            return 0;
        }

        int explored = 0;
        foreach (byte tile in map)
        {
            if (tile != FogUnexplored)
            {
                explored++;
            }
        }

        return explored;
    }

    private PlayerStatistics StatisticsOf(int player)
    {
        if (!_statistics.TryGetValue(player, out PlayerStatistics? statistics))
        {
            statistics = new PlayerStatistics();
            _statistics[player] = statistics;
        }

        return statistics;
    }

    /// <summary>A unit died: a loss for its player and, when another player's unit struck the blow, a kill or a razing for that one.</summary>
    private void NoteDeath(int unit, int killer)
    {
        int victim = _owner[unit];
        if (victim <= NeutralPlayer || _missileTypes.Contains(_typeId[unit]) || _wallTypes.Contains(_typeId[unit]) || _leftMap.Contains(unit))
        {
            // Animals and nature, missiles that went off, wall sections (a line has dozens) and
            // a wonder's plane flying off the map are not counted.
            return;
        }

        bool building = _buildingTypes.ContainsKey(_typeId[unit]);
        PlayerStatistics lost = StatisticsOf(victim);
        if (building)
        {
            lost.BuildingsLost++;
        }
        else
        {
            lost.UnitsLost++;
        }

        int winner = killer >= 0 && killer < _owner.Count ? _owner[killer] : -1;
        if (winner > NeutralPlayer && winner != victim)
        {
            PlayerStatistics won = StatisticsOf(winner);
            if (building)
            {
                won.BuildingsRazed++;
            }
            else
            {
                won.UnitsKilled++;
            }
        }
    }

    /// <summary>A player won a unit over: a monk's conversion, an ability's, or a rebellion.</summary>
    private void NoteConversion(int player)
    {
        if (player > NeutralPlayer)
        {
            StatisticsOf(player).Conversions++;
        }
    }

    /// <summary>A tribute went from one player to another: what left the giver and what reached the receiver.</summary>
    private void NoteTribute(int from, int to, int sent, int received)
    {
        StatisticsOf(from).TributeSent += sent;
        StatisticsOf(to).TributeReceived += received;
    }

    /// <summary>A player finished a research: a technology, a project or an age advance.</summary>
    private void NoteResearch(int player)
    {
        if (player > NeutralPlayer)
        {
            StatisticsOf(player).Researches++;
        }
    }

    /// <summary>A player moved into another epoch (at the start of the match, too, for a later starting age).</summary>
    private void NoteEpoch(int player, int epoch)
    {
        if (player > NeutralPlayer)
        {
            StatisticsOf(player).NoteAge(epoch, Tick);
        }
    }

    /// <summary>
    /// Before the first tick's orders: what each player starts with counts as collected, as in the
    /// original's tallies (a tribute sent at once must not make the start look smaller).
    /// </summary>
    private void NoteStartingStock()
    {
        if (Tick != 0)
        {
            return;
        }

        for (int player = NeutralPlayer + 1; player < _stockpiles.Count; player++)
        {
            StatisticsOf(player).SetStart(_stockpiles[player]);
        }
    }

    /// <summary>Each tick: every second counts soldiers, citizens and wonders; every 30 seconds adds a point to each player's timeline.</summary>
    private void StepStatistics()
    {
        if (Tick % StatisticsCountTicks != 0)
        {
            return;
        }

        foreach (PlayerStatistics statistics in _statistics.Values)
        {
            statistics.ClearCounts();
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            int owner = _owner[unit];
            if (!_alive[unit] || owner <= NeutralPlayer || _buildLeft[unit] > 0)
            {
                continue;
            }

            PlayerStatistics statistics = StatisticsOf(owner);
            if (_buildingTypes.ContainsKey(_typeId[unit]))
            {
                if (_wonderTypes.Contains(_typeId[unit]))
                {
                    statistics.CountWonder();
                }

                continue;
            }

            if (IsOffTheCount(unit) || _missileTypes.Contains(_typeId[unit]))
            {
                continue;
            }

            statistics.CountPerson(_populationCost.TryGetValue(_typeId[unit], out int cost) ? cost : 1);
            if (_carryCapacity[unit] > 0 && !IsShip(unit))
            {
                statistics.CountCitizen();
            }
            else if (AttackOf(unit) > 0 && _carryCapacity[unit] == 0)
            {
                statistics.CountSoldier();
            }
        }

        foreach (PlayerStatistics statistics in _statistics.Values)
        {
            statistics.KeepPeaks();
        }

        if (Tick % StatisticsSampleTicks == 0)
        {
            foreach ((int player, PlayerStatistics statistics) in _statistics)
            {
                statistics.AddSample(SampleOf(player, statistics));
            }
        }
    }

    /// <summary>A player's counts as they stand now, as one more point for the end of the timeline.</summary>
    public StatisticsSample CurrentSample(int player) => SampleOf(player, GetStatistics(player));

    private StatisticsSample SampleOf(int player, PlayerStatistics statistics)
    {
        long inventory = 0;
        for (int kind = 0; kind < ResourceKindCount; kind++)
        {
            inventory += GetStockpile(player, (ResourceKind)kind);
        }

        return new StatisticsSample(
            Tick,
            statistics.Population,
            statistics.Army,
            statistics.Citizens,
            statistics.Collected(this, player, ResourceKind.Food),
            statistics.Collected(this, player, ResourceKind.Wood),
            statistics.Collected(this, player, ResourceKind.Gold),
            statistics.Collected(this, player, ResourceKind.Stone),
            statistics.UnitsKilled,
            statistics.UnitsLost,
            statistics.BuildingsRazed,
            statistics.BuildingsLost,
            GetEpoch(player),
            statistics.Researches,
            GetExploredTiles(player),
            inventory);
    }

    /// <summary>
    /// A player's four scores on the summary page, worked out as the original does when a match
    /// ends (Empires_DMW.exe 0x593eb6): Military = 10 x most soldiers + 20 x conversions +
    /// (20 x razed buildings squared + 10 x kills squared) / units lost + 10; Economy = a tenth of
    /// the food, wood and stone and an eighth of the gold and iron collected, plus a quarter of
    /// what was started with, collected and received less what is left; Age = for each age
    /// reached, 100 x the ages gone up x the match's length / the time it took; Society = 10 x
    /// most citizens + 500 x most wonders + 2 x researches.
    /// </summary>
    public PostGameScores GetScores(int player)
    {
        PlayerStatistics statistics = GetStatistics(player);
        double lost = Math.Max(1.0, statistics.UnitsLost);
        double razed = statistics.BuildingsRazed;
        double killed = statistics.UnitsKilled;
        double military = (10.0 * statistics.PeakArmy) + (20.0 * statistics.Conversions)
            + (20.0 * razed / lost * razed) + (10.0 * killed / lost * killed) + 10.0;

        long gathered = 0;
        long started = 0;
        long left = 0;
        long collected = statistics.TributeReceived;
        foreach (ResourceKind kind in new[] { ResourceKind.Food, ResourceKind.Wood, ResourceKind.Gold, ResourceKind.Stone, ResourceKind.Iron })
        {
            long amount = statistics.Collected(this, player, kind);
            gathered += kind is ResourceKind.Gold or ResourceKind.Iron ? amount / 8 : amount / 10;
            started += statistics.StartOf(kind);
            left += GetStockpile(player, kind);
            collected += amount;
        }

        long economy = gathered + Math.Max(0, (started - left + collected) / 4);

        long age = 0;
        if (statistics.Ages.Count > 0)
        {
            long end = (long)Tick * MillisecondsPerTick;
            // Ages gone up count from the one the match began in (a later starting age is
            // reached by advances at the very start, which earn nothing).
            int first = _startEpoch.GetValueOrDefault(player, statistics.Ages[0].Epoch);
            foreach ((int epoch, int tick) in statistics.Ages)
            {
                double points = Math.Abs(Math.Max(0, epoch - first) * (end / ((tick * (double)MillisecondsPerTick) + 1.0)) * 100.0);
                age += (long)Math.Floor(points + 0.5);
            }
        }

        long society = (10L * statistics.PeakCitizens) + (500L * statistics.PeakWonders) + (2L * statistics.Researches);
        return new PostGameScores(
            (int)Math.Round(military),
            (int)Math.Min(int.MaxValue, economy),
            (int)Math.Min(int.MaxValue, age),
            (int)Math.Min(int.MaxValue, society));
    }
}

/// <summary>The scores of the summary page of the Post Game Statistics.</summary>
/// <param name="Military">Soldiers, kills, razings and conversions.</param>
/// <param name="Economy">Resources collected and spent.</param>
/// <param name="Age">How soon the ages were reached.</param>
/// <param name="Society">Citizens, wonders and researches.</param>
public readonly record struct PostGameScores(int Military, int Economy, int Age, int Society)
{
    /// <summary>The four added up.</summary>
    public int Total => Military + Economy + Age + Society;
}

/// <summary>One point of a player's timeline: the counts at a moment of the match.</summary>
/// <param name="Tick">When.</param>
/// <param name="Population">People (units that take room in houses).</param>
/// <param name="Army">Soldiers: armed units that gather nothing.</param>
/// <param name="Citizens">Citizens (land gatherers).</param>
/// <param name="Food">Food collected so far, what the player started with included.</param>
/// <param name="Wood">Wood collected so far.</param>
/// <param name="Gold">Gold collected so far.</param>
/// <param name="Stone">Stone collected so far.</param>
/// <param name="UnitsKilled">Enemy units killed so far.</param>
/// <param name="UnitsLost">Own units lost so far.</param>
/// <param name="BuildingsRazed">Enemy buildings destroyed so far.</param>
/// <param name="BuildingsLost">Own buildings lost so far.</param>
/// <param name="Epoch">The epoch the player is in.</param>
/// <param name="Researches">Researches finished so far.</param>
/// <param name="Explored">Tiles explored so far.</param>
/// <param name="Inventory">Resources in the stockpile, all kinds together.</param>
public readonly record struct StatisticsSample(
    int Tick,
    int Population,
    int Army,
    int Citizens,
    long Food,
    long Wood,
    long Gold,
    long Stone,
    int UnitsKilled,
    int UnitsLost,
    int BuildingsRazed,
    int BuildingsLost,
    int Epoch,
    int Researches,
    int Explored,
    long Inventory);

/// <summary>What the Post Game Statistics screen shows of one player.</summary>
public sealed class PlayerStatistics
{
    private readonly List<(int Epoch, int Tick)> _ages = new();
    private readonly List<StatisticsSample> _timeline = new();
    private readonly long[] _start = new long[SimWorld.ResourceKindCount];
    private int _people;
    private int _soldiers;
    private int _citizens;
    private int _wonders;

    /// <summary>Enemy units this player killed.</summary>
    public int UnitsKilled { get; internal set; }

    /// <summary>Units this player lost.</summary>
    public int UnitsLost { get; internal set; }

    /// <summary>Enemy buildings this player destroyed.</summary>
    public int BuildingsRazed { get; internal set; }

    /// <summary>Buildings this player lost.</summary>
    public int BuildingsLost { get; internal set; }

    /// <summary>Units this player won over.</summary>
    public int Conversions { get; internal set; }

    /// <summary>Resources this player gave away in tributes.</summary>
    public long TributeSent { get; internal set; }

    /// <summary>Resources that reached this player in tributes (after the tax).</summary>
    public long TributeReceived { get; internal set; }

    /// <summary>Researches finished: technologies, projects and age advances.</summary>
    public int Researches { get; internal set; }

    /// <summary>People the player had at the last count.</summary>
    public int Population => _people;

    /// <summary>Soldiers the player had at the last count.</summary>
    public int Army => _soldiers;

    /// <summary>Citizens the player had at the last count.</summary>
    public int Citizens => _citizens;

    /// <summary>The most soldiers the player had at once.</summary>
    public int PeakArmy { get; private set; }

    /// <summary>The most citizens the player had at once.</summary>
    public int PeakCitizens { get; private set; }

    /// <summary>The most finished wonders the player held at once.</summary>
    public int PeakWonders { get; private set; }

    /// <summary>The epochs the player moved into and when (the starting age is at tick 0).</summary>
    public IReadOnlyList<(int Epoch, int Tick)> Ages => _ages;

    /// <summary>A point every 30 seconds, from the start of the match.</summary>
    public IReadOnlyList<StatisticsSample> Timeline => _timeline;

    /// <summary>What the player started the match with, of a resource.</summary>
    public long StartOf(ResourceKind kind) => (uint)kind < (uint)_start.Length ? _start[(int)kind] : 0;

    /// <summary>All of a resource the player has had: what it started with and what its gatherers handed in.</summary>
    public long Collected(SimWorld world, int player, ResourceKind kind) => StartOf(kind) + world.GetGathered(player, kind);

    internal void SetStart(int[] stock)
    {
        for (int kind = 0; kind < _start.Length && kind < stock.Length; kind++)
        {
            _start[kind] = stock[kind];
        }
    }

    internal void NoteAge(int epoch, int tick)
    {
        if (_ages.Count > 0 && _ages[^1].Epoch == epoch)
        {
            return;
        }

        _ages.Add((epoch, tick));
    }

    internal void ClearCounts()
    {
        _people = 0;
        _soldiers = 0;
        _citizens = 0;
        _wonders = 0;
    }

    internal void CountPerson(int cost) => _people += cost;

    internal void CountSoldier() => _soldiers++;

    internal void CountCitizen() => _citizens++;

    internal void CountWonder() => _wonders++;

    internal void KeepPeaks()
    {
        PeakArmy = Math.Max(PeakArmy, _soldiers);
        PeakCitizens = Math.Max(PeakCitizens, _citizens);
        PeakWonders = Math.Max(PeakWonders, _wonders);
    }

    internal void AddSample(StatisticsSample sample) => _timeline.Add(sample);
}
