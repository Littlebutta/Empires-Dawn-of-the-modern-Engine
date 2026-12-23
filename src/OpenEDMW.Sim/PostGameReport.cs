namespace OpenEDMW.Sim;

/// <summary>
/// Everything the Post Game Statistics screen shows, taken from a match when it is left: one line
/// per player with the numbers of each page, the scores of the summary page, the ages reached and
/// the timeline. It keeps no hold on the match, which may be thrown away afterwards.
/// </summary>
public sealed class PostGameReport
{
    private PostGameReport(int endTick, IReadOnlyList<PostGamePlayer> players)
    {
        EndTick = endTick;
        Players = players;
    }

    /// <summary>The tick the match was left at.</summary>
    public int EndTick { get; }

    /// <summary>The players, in the order given.</summary>
    public IReadOnlyList<PostGamePlayer> Players { get; }

    /// <summary>The match's length in seconds.</summary>
    public double Seconds => EndTick / (double)SimWorld.TicksPerSecond;

    /// <summary>
    /// Takes the numbers of a match. Hot keys and mouse clicks are known only for the player at
    /// this computer; the others show "N/A" for them, as the original shows for computer players.
    /// </summary>
    /// <param name="world">The match.</param>
    /// <param name="players">The players to show.</param>
    /// <param name="localPlayer">The player at this computer, or 0 for none (a spectator).</param>
    /// <param name="hotKeys">Keys that player pressed during the match.</param>
    /// <param name="mouseClicks">Mouse clicks that player made during the match.</param>
    public static PostGameReport Create(SimWorld world, IEnumerable<int> players, int localPlayer, int hotKeys, int mouseClicks)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(players);
        long tiles = Math.Max(1L, (long)world.Grid.Width * world.Grid.Height);
        double seconds = world.Tick * (double)SimWorld.MillisecondsPerTick * 0.001;
        var lines = new List<PostGamePlayer>();
        foreach (int player in players)
        {
            PlayerStatistics statistics = world.GetStatistics(player);
            long food = statistics.Collected(world, player, ResourceKind.Food);
            long wood = statistics.Collected(world, player, ResourceKind.Wood);
            long gold = statistics.Collected(world, player, ResourceKind.Gold);
            long stone = statistics.Collected(world, player, ResourceKind.Stone);
            long iron = statistics.Collected(world, player, ResourceKind.Iron);
            long stock = 0;
            foreach (ResourceKind kind in new[] { ResourceKind.Food, ResourceKind.Wood, ResourceKind.Gold, ResourceKind.Stone, ResourceKind.Iron })
            {
                stock += world.GetStockpile(player, kind);
            }

            // As the original's timeline adds them up: all collected (the start included) and
            // received is the total, and what of it is gone from the stockpile was spent.
            long total = food + wood + gold + stone + iron + statistics.TributeReceived;
            bool local = player == localPlayer && localPlayer > SimWorld.NeutralPlayer;
            var timeline = new List<StatisticsSample>(statistics.Timeline);
            if (timeline.Count == 0 || timeline[^1].Tick < world.Tick)
            {
                timeline.Add(world.CurrentSample(player));
            }

            lines.Add(new PostGamePlayer
            {
                Player = player,
                Team = world.GetTeam(player),
                Won = world.Victors.Contains(player),
                Defeated = world.IsDefeated(player),
                UnitsKilled = statistics.UnitsKilled,
                UnitsLost = statistics.UnitsLost,
                BuildingsRazed = statistics.BuildingsRazed,
                BuildingsLost = statistics.BuildingsLost,
                Conversions = statistics.Conversions,
                ArmySize = statistics.PeakArmy,
                Food = food,
                Wood = wood,
                Gold = gold,
                Stone = stone,
                ResourceTotal = total,
                TotalSpent = Math.Max(0, total - stock),
                WonderCount = statistics.PeakWonders,
                CitizenCount = statistics.PeakCitizens,
                TributeSent = statistics.TributeSent,
                TributeReceived = statistics.TributeReceived,
                ResearchCount = statistics.Researches,
                MapExplored = (int)(((world.GetExploredTiles(player) * 100L) + (tiles / 2)) / tiles),
                HotKeys = local ? hotKeys : null,
                MouseClicks = local ? mouseClicks : null,
                // The original's "Player Speed" (0x699519): three for a hot key and one for a
                // click, per thousand seconds of play.
                PlayerSpeed = local ? (int)Math.Floor((((3.0 * hotKeys) + mouseClicks) * 1000.0 / Math.Max(1.0, seconds)) + 0.5) : null,
                Scores = world.GetScores(player),
                Ages = statistics.Ages.ToArray(),
                Timeline = timeline,
            });
        }

        return new PostGameReport(world.Tick, lines);
    }
}

/// <summary>One player's line on the Post Game Statistics screen.</summary>
public sealed class PostGamePlayer
{
    /// <summary>The player's number in the match.</summary>
    public int Player { get; init; }

    /// <summary>The player's team, 0 for none.</summary>
    public int Team { get; init; }

    /// <summary>True when the player won the match.</summary>
    public bool Won { get; init; }

    /// <summary>True when the player was defeated.</summary>
    public bool Defeated { get; init; }

    /// <summary>Enemy units killed.</summary>
    public int UnitsKilled { get; init; }

    /// <summary>Own units lost.</summary>
    public int UnitsLost { get; init; }

    /// <summary>Enemy buildings destroyed.</summary>
    public int BuildingsRazed { get; init; }

    /// <summary>Own buildings lost.</summary>
    public int BuildingsLost { get; init; }

    /// <summary>Units won over.</summary>
    public int Conversions { get; init; }

    /// <summary>The most soldiers at once.</summary>
    public int ArmySize { get; init; }

    /// <summary>Food collected, what the player started with included.</summary>
    public long Food { get; init; }

    /// <summary>Wood collected.</summary>
    public long Wood { get; init; }

    /// <summary>Gold collected.</summary>
    public long Gold { get; init; }

    /// <summary>Stone collected.</summary>
    public long Stone { get; init; }

    /// <summary>All resources collected and received.</summary>
    public long ResourceTotal { get; init; }

    /// <summary>What of <see cref="ResourceTotal"/> is no longer in the stockpile.</summary>
    public long TotalSpent { get; init; }

    /// <summary>The most wonders held at once.</summary>
    public int WonderCount { get; init; }

    /// <summary>The most citizens at once.</summary>
    public int CitizenCount { get; init; }

    /// <summary>Resources given away.</summary>
    public long TributeSent { get; init; }

    /// <summary>Resources received (after the tax).</summary>
    public long TributeReceived { get; init; }

    /// <summary>Researches finished.</summary>
    public int ResearchCount { get; init; }

    /// <summary>Share of the map explored, in percent.</summary>
    public int MapExplored { get; init; }

    /// <summary>Keys pressed; null when not known (another computer's player).</summary>
    public int? HotKeys { get; init; }

    /// <summary>Mouse clicks; null when not known.</summary>
    public int? MouseClicks { get; init; }

    /// <summary>The original's speed rating; null when not known.</summary>
    public int? PlayerSpeed { get; init; }

    /// <summary>The summary page's scores.</summary>
    public PostGameScores Scores { get; init; }

    /// <summary>The epochs reached and when.</summary>
    public IReadOnlyList<(int Epoch, int Tick)> Ages { get; init; } = Array.Empty<(int, int)>();

    /// <summary>The timeline, a point every 30 seconds and one at the end.</summary>
    public IReadOnlyList<StatisticsSample> Timeline { get; init; } = Array.Empty<StatisticsSample>();
}
