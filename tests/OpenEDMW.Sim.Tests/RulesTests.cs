using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class RulesTests
{
    private const int Hall = 100;
    private const int House = 101;
    private const int Worker = 7;

    private static SimWorld World(out int hall)
    {
        var walkable = new bool[30 * 30];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(30, 30, walkable));
        world.DefineBuildingType(new BuildingType(Hall, 500, Fix64.FromInt(1), Fix64.FromInt(4), Worker, 0, 0, 0, 0, 10, 1, 1, true));
        world.DefineBuildingType(new BuildingType(House, 100, Fix64.FromInt(1), Fix64.FromInt(2), Worker, 0, 0, 0, 0, 10, 0, 0, false));
        world.DefineHousing(House, 10);
        world.DefineHousing(Hall, 10);
        world.DefineUnitType(new UnitType(Worker, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20), Fix64.FromInt(2), 10, 20, 100, 0, 0, 0, 0, 2));
        hall = world.SpawnUnit(1, Hall, NavGrid.CellCenter(15, 15), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        return world;
    }

    private static void Train(SimWorld world, int hall, int count)
    {
        for (int i = 0; i < count; i++)
        {
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { hall }, FixVector2.Zero, Worker));
        }

        for (int tick = 0; tick < (count * 3) + 20; tick++)
        {
            world.Step();
        }
    }

    [Fact]
    public void Training_waits_for_room_and_houses_give_room_up_to_the_shared_limit()
    {
        SimWorld world = World(out int hall);
        // 40 for the world: half of it would be 20, but a share is never under 100 or the whole limit.
        world.ApplyRules(new MatchRules(PopulationLimit: 40, Variant: GameVariant.Action), 2);
        Assert.Equal(40, world.PopulationLimitPerPlayer);

        // Action's starting room and the hall's ten, as the game's town centres give.
        Train(world, hall, world.BasePopulationCapacity + 15);
        Assert.Equal(world.BasePopulationCapacity + 10, world.GetPopulation(1));
        Assert.Equal(5, world.GetTrainQueueLength(hall));

        int builder = world.UnitCount - 1;
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(5, 5), House));
        for (int tick = 0; tick < 300; tick++)
        {
            world.Step();
        }

        // The house gives ten more, the share of the world limit stops it at forty.
        Assert.Equal(35, world.GetPopulation(1));
        Train(world, hall, 10);
        Assert.Equal(40, world.GetPopulation(1));
        Assert.Equal(40, world.GetPopulationCapacity(1));
    }

    [Fact]
    public void Nations_without_houses_have_room_up_to_the_limit()
    {
        SimWorld world = World(out int hall);
        world.ApplyRules(new MatchRules(PopulationLimit: 25), 2);
        world.SetNoHousesNeeded(1, true);
        Train(world, hall, 26);
        Assert.Equal(25, world.GetPopulation(1));
    }

    [Fact]
    public void Joining_a_nation_without_houses_gives_room_up_to_the_limit()
    {
        const int ToFrance = 4300;
        const int ToEngland = 4301;
        SimWorld world = World(out int hall);
        world.ApplyRules(new MatchRules(PopulationLimit: 25), 2);
        world.DefineResearch(new ResearchType(ToFrance, new[] { Hall }, 8, 9, 0, 0, 0, 0, 10));
        world.DefineResearch(new ResearchType(ToEngland, new[] { Hall }, 9, 10, 0, 0, 0, 0, 10));
        world.DefineAdvancePowers(ToFrance, CivPowers.None);
        world.DefineAdvanceHousing(ToFrance, true);
        world.DefineAdvancePowers(ToEngland, CivPowers.None);
        world.DefineAdvanceHousing(ToEngland, false);
        Assert.Equal(world.BasePopulationCapacity + 10, world.GetPopulationCapacity(1));
        Assert.Equal(-1, world.GetNationAdvance(1));

        world.GrantAdvance(1, ToFrance);
        Assert.Equal(25, world.GetPopulationCapacity(1));
        Assert.Equal(ToFrance, world.GetNationAdvance(1));
        Train(world, hall, 26);
        Assert.Equal(25, world.GetPopulation(1));

        world.GrantAdvance(1, ToEngland);
        Assert.Equal(Math.Min(25, world.BasePopulationCapacity + 10), world.GetPopulationCapacity(1));
        Assert.Equal(ToEngland, world.GetNationAdvance(1));
    }

    [Fact]
    public void Deathmatch_reveal_teams_and_the_last_epoch_come_from_the_rules()
    {
        SimWorld world = World(out _);
        world.SetEpoch(1, 5);
        world.SetEpoch(2, 5);
        world.ApplyRules(new MatchRules(StartEpoch: 6, EndEpoch: 7, Deathmatch: true, RevealMap: true, LockTeams: true, Teams: new[] { 1, 1 }), 2);
        Assert.Equal(6, world.GetEpoch(1));
        Assert.Equal(SimWorld.DeathmatchGold, world.GetStockpile(2, ResourceKind.Gold));
        Assert.Equal(SimWorld.DeathmatchStockpile, world.GetStockpile(2, ResourceKind.Wood));
        Assert.True(world.IsTileExplored(1, 29, 29));
        Assert.True(world.AreAllies(1, 2));
        Assert.True(world.TeamsLocked);
        Assert.True(world.IsBeyondLastEpoch(8));
        Assert.False(world.IsBeyondLastEpoch(7));
    }

    [Fact]
    public void A_wonder_held_long_enough_wins_and_a_player_with_nothing_left_is_defeated()
    {
        SimWorld world = World(out int hall);
        world.DefineWonder(Hall);
        int other = world.SpawnUnit(2, Hall, NavGrid.CellCenter(3, 3), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SpawnUnit(3, Worker, NavGrid.CellCenter(25, 25), Fix64.Zero, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
        world.ApplyRules(new MatchRules(WondersForVictory: true), 4);
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 2; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsDefeated(4));
        Assert.False(world.IsOver);
        Assert.InRange(world.WonderTicksLeft(1), 1, SimWorld.WonderVictoryTicks);
        Assert.Equal(-1, world.WonderTicksLeft(3));

        for (int tick = 0; tick < SimWorld.WonderVictoryTicks; tick++)
        {
            world.Step();
        }

        // Players 1 and 2 both held one from the start; the first to reach the time wins.
        Assert.True(world.IsOver);
        Assert.Contains(1, world.Victors);
        Assert.True(world.IsDefeated(3));
        Assert.True(world.IsAlive(other));
    }

    [Fact]
    public void A_player_who_loses_every_building_that_makes_units_is_defeated()
    {
        SimWorld world = World(out _);
        int theirHall = world.SpawnUnit(2, Hall, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SpawnUnit(2, Worker, NavGrid.CellCenter(25, 5), Fix64.Zero, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
        world.SpawnUnit(2, House, NavGrid.CellCenter(25, 8), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(2), 1));
        // A side that never had such a building (a herd) lasts as long as any of it lives.
        world.SpawnUnit(3, Worker, NavGrid.CellCenter(25, 25), Fix64.Zero, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
        world.ApplyRules(new MatchRules(), 3);
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 2; tick++)
        {
            world.Step();
        }

        Assert.False(world.IsDefeated(2));
        Assert.False(world.IsDefeated(3));
        int raider = world.SpawnUnit(1, Worker, NavGrid.CellCenter(7, 5), Fix64.Zero, new UnitStats(400, 100, Fix64.FromInt(3), Fix64.FromInt(4), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { raider }, default, theirHall));
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 6 && world.IsAlive(theirHall); tick++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(theirHall));
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 2; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsDefeated(2));
        Assert.False(world.IsDefeated(3));
        Assert.False(world.IsOver);
    }

    [Fact]
    public void With_the_tables_marks_a_player_is_out_once_no_marked_building_stands_and_leftovers_do_not_hold_the_match_up()
    {
        const int Camp = 102;
        const int Library = 103;
        SimWorld world = World(out _);
        world.DefineBuildingType(new BuildingType(Camp, 100, Fix64.FromInt(1), Fix64.FromInt(2), Worker, 0, 0, 0, 0, 10, 0, 0, false));
        world.DefineBuildingType(new BuildingType(Library, 100, Fix64.FromInt(1), Fix64.FromInt(2), Worker, 0, 0, 0, 0, 10, 0, 0, false));
        world.DefineUnitType(new UnitType(8, new UnitStats(60, 5, Fix64.Zero, Fix64.FromInt(4), 20), Fix64.FromInt(2), 0, 0, Camp, 0, 0, 0, 0, 1));
        world.DefineKeepsOwnerIn(Hall);
        world.DefineKeepsOwnerIn(Library);
        var weak = new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 1);

        // Player 2 has a marked hall, an unmarked camp that makes soldiers, a house and a worker;
        // player 3 has a hall and a marked library that makes nothing.
        int theirHall = world.SpawnUnit(2, Hall, NavGrid.CellCenter(5, 5), Fix64.Zero, weak);
        int camp = world.SpawnUnit(2, Camp, NavGrid.CellCenter(5, 25), Fix64.Zero, weak);
        int worker = world.SpawnUnit(2, Worker, NavGrid.CellCenter(25, 5), Fix64.Zero, new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
        int thirdHall = world.SpawnUnit(3, Hall, NavGrid.CellCenter(25, 25), Fix64.Zero, weak);
        world.SpawnUnit(3, Library, NavGrid.CellCenter(28, 20), Fix64.Zero, weak);
        world.ApplyRules(new MatchRules(), 3);
        world.Step();
        Assert.False(world.IsDefeated(2));
        Assert.False(world.IsDefeated(3));

        void Raze(int target)
        {
            int raider = world.SpawnUnit(1, Worker, world.GetPosition(target) + new FixVector2(Fix64.FromInt(2), Fix64.Zero), Fix64.Zero, new UnitStats(400, 100, Fix64.FromInt(3), Fix64.FromInt(4), 5));
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { raider }, default, target));
            for (int tick = 0; tick < SimWorld.TicksPerSecond * 6 && world.IsAlive(target); tick++)
            {
                world.Step();
            }

            for (int tick = 0; tick < SimWorld.TicksPerSecond * 2; tick++)
            {
                world.Step();
            }
        }

        // The camp makes units but carries no mark: losing the hall puts player 2 out.
        Raze(theirHall);
        Assert.True(world.IsDefeated(2));
        Assert.True(world.IsAlive(camp));
        Assert.True(world.IsAlive(worker));

        // The library makes nothing, but its mark keeps player 3 in.
        Raze(thirdHall);
        Assert.False(world.IsDefeated(3));
        Assert.False(world.IsOver);
    }

    [Fact]
    public void Player_2s_leftovers_do_not_keep_player_1_from_winning()
    {
        SimWorld world = World(out _);
        world.DefineKeepsOwnerIn(Hall);
        int theirHall = world.SpawnUnit(2, Hall, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(50, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int theirHouse = world.SpawnUnit(2, House, NavGrid.CellCenter(25, 8), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(2), 1));
        world.ApplyRules(new MatchRules(), 2);
        world.Step();
        int raider = world.SpawnUnit(1, Worker, NavGrid.CellCenter(7, 5), Fix64.Zero, new UnitStats(400, 100, Fix64.FromInt(3), Fix64.FromInt(4), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Attack, new[] { raider }, default, theirHall));
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 8; tick++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(theirHall));
        Assert.True(world.IsAlive(theirHouse));
        Assert.True(world.IsOver);
        Assert.Equal(new[] { 1 }, world.Victors);
        Assert.True(world.IsDefeated(2));
    }

    [Fact]
    public void A_player_who_resigns_is_out_at_once_gives_no_more_orders_and_the_match_goes_on_for_the_rest()
    {
        SimWorld world = World(out int hall);
        int second = world.SpawnUnit(2, Hall, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SpawnUnit(3, Hall, NavGrid.CellCenter(25, 25), Fix64.Zero, new UnitStats(500, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.ApplyRules(new MatchRules(), 3);
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero));
        world.Step();
        Assert.True(world.IsDefeated(2));
        Assert.True(world.HasResigned(2));
        Assert.False(world.HasResigned(3));
        Assert.True(world.IsAlive(second));

        // Their orders are no longer carried out.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Train, new[] { second }, FixVector2.Zero, Worker));
        world.Step();
        Assert.Equal(0, world.GetTrainQueueLength(second));

        // Players 1 and 3 still fight it out; when 3 gives up too, 1 wins.
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 2; tick++)
        {
            world.Step();
        }

        Assert.False(world.IsOver);
        world.Enqueue(new PlayerCommand(world.Tick, 3, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero));
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 2; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsOver);
        Assert.Equal(new[] { 1 }, world.Victors);
        Assert.False(world.IsDefeated(1));
        Assert.True(world.IsAlive(hall));
    }

    [Fact]
    public void A_type_that_needs_a_building_waits_until_one_is_finished()
    {
        SimWorld world = World(out int hall);
        world.DefineRequiredBuilding(Worker, House);
        world.Step();
        Assert.Equal(House, world.GetRequiredBuilding(Worker));
        Assert.True(world.IsTypeOnOffer(1, Worker));
        Assert.False(world.IsTypeAvailable(1, Worker));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { hall }, FixVector2.Zero, Worker));
        world.Step();
        Assert.Equal(0, world.GetTrainQueueLength(hall));

        // Another player's house does not count, and neither does a house still going up.
        world.SpawnUnit(2, House, NavGrid.CellCenter(25, 25), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(2), 1));
        world.Step();
        Assert.False(world.IsTypeAvailable(1, Worker));

        int house = world.SpawnUnit(1, House, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(2), 1));
        world.Step();
        Assert.True(world.IsTypeAvailable(1, Worker));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Train, new[] { hall }, FixVector2.Zero, Worker));
        world.Step();
        Assert.Equal(1, world.GetTrainQueueLength(hall));

        // Losing the house locks the type again.
        int raider = world.SpawnUnit(2, Worker, NavGrid.CellCenter(7, 5), Fix64.Zero, new UnitStats(400, 100, Fix64.FromInt(3), Fix64.FromInt(4), 5));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Attack, new[] { raider }, default, house));
        for (int tick = 0; tick < SimWorld.TicksPerSecond * 6 && world.IsAlive(house); tick++)
        {
            world.Step();
        }

        world.Step();
        Assert.False(world.IsAlive(house));
        Assert.False(world.IsTypeAvailable(1, Worker));
    }

    [Fact]
    public void A_site_takes_six_gatherers_in_Empire_Builder_and_holds_more()
    {
        SimWorld world = World(out _);
        int mine = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(5, 5), Fix64.FromInt(2), 1000);
        int second = world.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(8, 5), Fix64.FromInt(2), 1000);
        world.AddDropSite(1, NavGrid.CellCenter(15, 15), Fix64.FromInt(3));
        world.ApplyRules(new MatchRules(), 2);
        // Empire Builder's mines hold 7 times the table's amount, give or take up to 5000.
        Assert.InRange(world.GetNodeAmount(mine), 2000, 12000);
        Assert.InRange(world.GetNodeAmount(second), 2000, 12000);
        Assert.Equal(6, world.GatherersPerSite);

        var miners = new int[8];
        for (int i = 0; i < miners.Length; i++)
        {
            miners[i] = world.SpawnUnit(1, Worker, NavGrid.CellCenter(4 + i, 9), Fix64.FromInt(2), new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
            world.MakeGatherer(miners[i], 10, 20);
        }

        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, miners, FixVector2.Zero, mine));
        world.Step();
        int atFirst = 0;
        int atSecond = 0;
        foreach (int miner in miners)
        {
            atFirst += world.GetGatherNode(miner) == mine ? 1 : 0;
            atSecond += world.GetGatherNode(miner) == second ? 1 : 0;
        }

        // The seventh and eighth go to the mine next to it.
        Assert.Equal(6, atFirst);
        Assert.Equal(2, atSecond);
        world.Step();
        Assert.Equal(6, world.GetGatherersAt(mine));

        // Action lets twenty work one site (the variant table's number; the lobby says 16).
        SimWorld action = World(out _);
        action.ApplyRules(new MatchRules(Variant: GameVariant.Action), 2);
        Assert.Equal(20, action.GatherersPerSite);
    }

    [Fact]
    public void The_Mining_Guild_puts_eight_miners_on_a_mine_but_not_on_a_forest()
    {
        SimWorld world = World(out _);
        int mine = world.AddResourceNode(ResourceKind.Stone, NavGrid.CellCenter(5, 5), Fix64.FromInt(2), 1000);
        int second = world.AddResourceNode(ResourceKind.Stone, NavGrid.CellCenter(8, 5), Fix64.FromInt(2), 1000);
        int wood = world.AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(20, 5), Fix64.FromInt(2), 1000);
        world.AddDropSite(1, NavGrid.CellCenter(15, 15), Fix64.FromInt(3));
        world.SetCivPowers(1, CivPowers.MiningGuild);
        world.ApplyRules(new MatchRules(), 2);
        Assert.Equal(8, world.GatherersAllowedAt(mine, 1));
        Assert.Equal(6, world.GatherersAllowedAt(mine, 2));
        Assert.Equal(6, world.GatherersAllowedAt(wood, 1));

        var miners = new int[10];
        for (int i = 0; i < miners.Length; i++)
        {
            miners[i] = world.SpawnUnit(1, Worker, NavGrid.CellCenter(3 + i, 9), Fix64.FromInt(2), new UnitStats(40, 2, Fix64.Zero, Fix64.FromInt(4), 20));
            world.MakeGatherer(miners[i], 10, 20);
        }

        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Gather, miners, FixVector2.Zero, mine));
        world.Step();
        int atFirst = 0;
        int atSecond = 0;
        foreach (int miner in miners)
        {
            atFirst += world.GetGatherNode(miner) == mine ? 1 : 0;
            atSecond += world.GetGatherNode(miner) == second ? 1 : 0;
        }

        Assert.Equal(8, atFirst);
        Assert.Equal(2, atSecond);

        // In an Action game twenty work a site whoever they are.
        SimWorld action = World(out _);
        action.SetCivPowers(1, CivPowers.MiningGuild);
        int gold = action.AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(5, 5), Fix64.FromInt(2), 1000);
        action.ApplyRules(new MatchRules(Variant: GameVariant.Action), 2);
        Assert.Equal(20, action.GatherersAllowedAt(gold, 1));
    }

    [Fact]
    public void Communal_Living_adds_room_and_War_Footing_halves_building_prices()
    {
        const int CommunalLiving = 9001;
        const int WarFooting = 9002;
        SimWorld world = World(out int hall);
        world.ApplyRules(new MatchRules(PopulationLimit: 200), 2);
        world.SetEpoch(1, 8);
        world.AddToStockpile(1, ResourceKind.Wood, 100);
        world.DefineResearch(new ResearchType(CommunalLiving, new[] { Hall }, 8, 8, 0, 0, 0, 0, 5) { Effect = new ResearchEffect(ResearchEffectKind.PopulationRoom, 0, 50) });
        world.DefineResearch(new ResearchType(WarFooting, new[] { Hall }, 8, 8, 0, 0, 0, 0, 5) { Effect = new ResearchEffect(ResearchEffectKind.BuildingPrice, 0, 50) });
        int before = world.GetPopulationCapacity(1);
        Assert.Equal(100, world.GetBuildingPricePercent(1, House));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { hall }, default, CommunalLiving));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Research, new[] { hall }, default, WarFooting));
        for (int tick = 0; tick < 30; tick++)
        {
            world.Step();
        }

        Assert.Equal(before + 50, world.GetPopulationCapacity(1));
        Assert.Equal(50, world.GetBuildingPricePercent(1, House));
        Assert.Equal(100, world.GetBuildingPricePercent(2, House));
    }
}
