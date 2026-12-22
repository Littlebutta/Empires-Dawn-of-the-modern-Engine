using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class StatisticsTests
{
    private const int Soldier = 5;
    private const int Hall = 300;

    private static SimWorld World()
    {
        var walkable = new bool[40 * 20];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(40, 20, walkable));
    }

    [Fact]
    public void Kills_losses_and_razings_are_counted_for_both_sides()
    {
        SimWorld world = World();
        world.DefineBuildingType(new BuildingType(Hall, 50, Fix64.FromInt(1), Fix64.FromInt(4), Soldier, 0, 0, 0, 0, 10, 1, 1, false));
        var strong = new UnitStats(1000, 25, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        int fighter = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), strong);
        int victim = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(12, 10), Fix64.Zero, new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(3), 1));
        int hall = world.SpawnUnit(2, Hall, NavGrid.CellCenter(16, 10), Fix64.Zero, new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { fighter }, FixVector2.Zero, victim));
        for (int i = 0; i < 200 && world.IsAlive(victim); i++)
        {
            world.Step();
        }

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { fighter }, FixVector2.Zero, hall));
        for (int i = 0; i < 400 && world.IsAlive(hall); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(victim));
        Assert.False(world.IsAlive(hall));
        PlayerStatistics winner = world.GetStatistics(1);
        PlayerStatistics loser = world.GetStatistics(2);
        Assert.Equal(1, winner.UnitsKilled);
        Assert.Equal(1, winner.BuildingsRazed);
        Assert.Equal(0, winner.UnitsLost);
        Assert.Equal(1, loser.UnitsLost);
        Assert.Equal(1, loser.BuildingsLost);
        Assert.Equal(0, loser.UnitsKilled);
    }

    [Fact]
    public void The_timeline_gets_a_point_every_thirty_seconds_with_the_starting_stock_counted_as_collected()
    {
        SimWorld world = World();
        world.AddToStockpile(1, ResourceKind.Food, 200);
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10));
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(11, 10), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10));
        for (int i = 0; i <= SimWorld.StatisticsSampleTicks; i++)
        {
            world.Step();
        }

        PlayerStatistics statistics = world.GetStatistics(1);
        Assert.Equal(2, statistics.Timeline.Count);
        Assert.Equal(0, statistics.Timeline[0].Tick);
        Assert.Equal(SimWorld.StatisticsSampleTicks, statistics.Timeline[1].Tick);
        Assert.Equal(2, statistics.Timeline[1].Army);
        Assert.Equal(2, statistics.PeakArmy);
        Assert.Equal(200, statistics.Timeline[1].Food);
        Assert.Equal(200, statistics.StartOf(ResourceKind.Food));
    }

    [Fact]
    public void Tributes_and_ages_are_noted_with_the_tax_taken_off_what_arrives()
    {
        SimWorld world = World();
        world.SetEpoch(1, 5);
        world.AddToStockpile(1, ResourceKind.Gold, 300);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Tribute, Array.Empty<int>(), new FixVector2(Fix64.FromInt((int)ResourceKind.Gold), Fix64.FromInt(100)), 2));
        for (int i = 0; i < 40; i++)
        {
            world.Step();
        }

        world.SetEpoch(1, 6);
        Assert.Equal(100, world.GetStatistics(1).TributeSent);
        Assert.Equal(60, world.GetStatistics(2).TributeReceived);
        Assert.Equal(new[] { (5, 0), (6, 40) }, world.GetStatistics(1).Ages);
    }

    [Fact]
    public void Scores_follow_the_originals_formulas()
    {
        SimWorld world = World();
        world.SetEpoch(1, 5);
        world.SetEpoch(2, 5);
        world.AddToStockpile(1, ResourceKind.Food, 200);
        var strong = new UnitStats(1000, 50, Fix64.FromInt(1), Fix64.FromInt(8), 10);
        var weak = new UnitStats(40, 0, Fix64.Zero, Fix64.FromInt(3), 1);
        int first = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), strong);
        int second = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 12), Fix64.FromInt(2), strong);
        int a = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(12, 10), Fix64.Zero, weak);
        int b = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(12, 12), Fix64.Zero, weak);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { first }, FixVector2.Zero, a));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { second }, FixVector2.Zero, b));
        while (world.Tick < 40)
        {
            world.Step();
        }

        world.SetEpoch(1, 6);
        while (world.Tick < 80)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(a) || world.IsAlive(b));
        PostGameScores winner = world.GetScores(1);
        // 10 x 2 soldiers + 10 x 2 kills squared / 1 (no losses) + 10.
        Assert.Equal(70, winner.Military);
        // A tenth of the 200 food it started with, and a quarter of start - stock + collected.
        Assert.Equal(20 + 50, winner.Economy);
        // One age up at 2 s of a 4 s match: 100 x 4000 / 2001, rounded.
        Assert.Equal(200, winner.Age);
        Assert.Equal(0, winner.Society);
        Assert.Equal(340, winner.Total);
        // The loser: no soldiers (its units were unarmed), two losses.
        Assert.Equal(10, world.GetScores(2).Military);
        Assert.Equal(0, world.GetScores(2).Age);
    }

    [Fact]
    public void The_report_counts_totals_and_keeps_hot_keys_only_for_the_player_here()
    {
        SimWorld world = World();
        world.AddToStockpile(1, ResourceKind.Food, 200);
        world.AddToStockpile(1, ResourceKind.Gold, 100);
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10));
        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(30, 10), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Tribute, Array.Empty<int>(), new FixVector2(Fix64.FromInt((int)ResourceKind.Gold), Fix64.FromInt(100)), 2));
        while (world.Tick < 80)
        {
            world.Step();
        }

        PostGameReport report = PostGameReport.Create(world, new[] { 1, 2 }, localPlayer: 1, hotKeys: 10, mouseClicks: 20);
        Assert.Equal(80, report.EndTick);
        PostGamePlayer giver = report.Players[0];
        PostGamePlayer taker = report.Players[1];
        Assert.Equal(300, giver.ResourceTotal);
        // The tribute left the stockpile: spent, as the original counts it.
        Assert.Equal(100, giver.TotalSpent);
        Assert.Equal(60, taker.ResourceTotal);
        Assert.Equal(0, taker.TotalSpent);
        // One soldier with a sight of 6 on a 40 x 20 map.
        Assert.InRange(giver.MapExplored, 10, 25);
        Assert.Equal(10, giver.HotKeys);
        Assert.Equal(20, giver.MouseClicks);
        // (3 x 10 + 20) x 1000 / 4 s.
        Assert.Equal(12500, giver.PlayerSpeed);
        Assert.Null(taker.HotKeys);
        Assert.Null(taker.PlayerSpeed);
        Assert.Equal(1, giver.ArmySize);
        // The last 30-second point and one more at the end.
        Assert.Equal(new[] { 0, 80 }, giver.Timeline.Select(sample => sample.Tick));
    }
}
