using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CheatTests
{
    private const int Citizen = 833;
    private const int House = 1485;

    [Fact]
    public void Gooch_fills_the_stockpiles_and_builds_at_once_until_typed_again()
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 400, 1, 1, false));
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(13, 10), Fix64.FromInt(3));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(2, 2), Fix64.FromInt(3));

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        Assert.True(world.HasCheat(1, CheatCode.Gooch));
        Assert.Equal(SimWorld.CheatStockpile, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(0, world.GetStockpile(2, ResourceKind.Gold));
        Assert.True(world.IsTileVisible(1, 30, 30));
        Assert.False(world.IsTileVisible(2, 30, 30));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        int house = world.UnitCount - 1;
        int ticks = 0;
        for (; ticks < 400 && world.IsUnderConstruction(house); ticks++)
        {
            world.Step();
        }

        // The house takes 400 ticks of work; with the cheat only the walk over is left.
        Assert.False(world.IsUnderConstruction(house), $"still building after {ticks} ticks");
        Assert.True(ticks < 100, $"took {ticks} ticks");
        world.Step();
        Assert.Equal(SimWorld.CheatStockpile, world.GetStockpile(1, ResourceKind.Wood));

        ulong with = world.ComputeChecksum();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        Assert.False(world.HasCheat(1, CheatCode.Gooch));
        Assert.False(world.IsTileVisible(1, 30, 30));
        Assert.NotEqual(with, world.ComputeChecksum());
    }

    [Fact]
    public void Gooch_lifts_the_population_limit()
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.DefineHousing(House, 10);
        world.SpawnUnit(1, Citizen, NavGrid.CellCenter(13, 10), Fix64.FromInt(3));
        int before = world.GetPopulationCapacity(1);
        Assert.True(before < int.MaxValue);

        world.Enqueue(new PlayerCommand(0, 1, CommandType.Cheat, Array.Empty<int>(), FixVector2.Zero, (int)CheatCode.Gooch));
        world.Step();
        Assert.Equal(int.MaxValue, world.GetPopulationCapacity(1));
        Assert.Equal(before, world.GetPopulationCapacity(2));
    }

    private static SimWorld OpenWorld(int players = 2)
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        world.ApplyRules(new MatchRules(), players);
        return world;
    }

    private static void Cheat(SimWorld world, int player, CheatCode code, int number = 0, params int[] picked)
    {
        world.Enqueue(new PlayerCommand(world.Tick, player, CommandType.Cheat, picked, new FixVector2(Fix64.FromInt(number), Fix64.Zero), (int)code));
        world.Step();
    }

    [Fact]
    public void The_original_stockpile_cheats_add_a_thousand_or_riches_and_empty_them_again()
    {
        SimWorld world = OpenWorld();
        world.SpawnUnit(1, Citizen, NavGrid.CellCenter(5, 5), Fix64.FromInt(3));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(25, 25), Fix64.FromInt(3));
        world.AddToStockpile(1, ResourceKind.Iron, 50);

        Cheat(world, 1, CheatCode.Food);
        Cheat(world, 1, CheatCode.Wood);
        Cheat(world, 1, CheatCode.Stone);
        Cheat(world, 1, CheatCode.Gold);
        Assert.Equal(SimWorld.CheatHandful, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(SimWorld.CheatHandful, world.GetStockpile(1, ResourceKind.Wood));
        Assert.Equal(SimWorld.CheatHandful, world.GetStockpile(1, ResourceKind.Stone));
        Assert.Equal(SimWorld.CheatHandful, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(0, world.GetStockpile(2, ResourceKind.Gold));

        Cheat(world, 1, CheatCode.Riches);
        Assert.Equal(SimWorld.CheatHandful + SimWorld.CheatRiches, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(SimWorld.CheatHandful + SimWorld.CheatRiches, world.GetStockpile(1, ResourceKind.Gold));

        // One of them is no switch: nothing stays on.
        Assert.False(world.HasCheat(1, CheatCode.Riches));

        Cheat(world, 1, CheatCode.NoGold);
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(SimWorld.CheatHandful + SimWorld.CheatRiches, world.GetStockpile(1, ResourceKind.Wood));
        Cheat(world, 1, CheatCode.NoWood);
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Wood));
        Cheat(world, 1, CheatCode.NoStockpiles);
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Food));
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Stone));

        // The original's cheats know food, wood, stone and gold only.
        Assert.Equal(50, world.GetStockpile(1, ResourceKind.Iron));
    }

    [Fact]
    public void Kung_fu_builds_and_repairs_at_once_and_switches_off_again()
    {
        SimWorld world = OpenWorld();
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 400, 1, 1, false));
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(13, 10), Fix64.FromInt(3));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(2, 2), Fix64.FromInt(3));
        world.AddToStockpile(1, ResourceKind.Wood, 100);

        Cheat(world, 1, CheatCode.KungFu);
        Assert.True(world.HasCheat(1, CheatCode.KungFu));

        // Unlike "/gooch", the stockpiles and the map stay as they were.
        Assert.Equal(100, world.GetStockpile(1, ResourceKind.Wood));
        Assert.False(world.IsTileVisible(1, 30, 30));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(14, 10), House));
        world.Step();
        int house = world.UnitCount - 1;
        int ticks = 0;
        for (; ticks < 400 && world.IsUnderConstruction(house); ticks++)
        {
            world.Step();
        }

        Assert.False(world.IsUnderConstruction(house), $"still building after {ticks} ticks");
        Assert.True(ticks < 100, $"took {ticks} ticks");

        world.SetHitPoints(house, 40);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Assist, new[] { builder }, FixVector2.Zero, house));
        for (ticks = 0; ticks < 100 && world.GetHitPoints(house) < world.GetMaxHitPoints(house); ticks++)
        {
            world.Step();
        }

        Assert.Equal(world.GetMaxHitPoints(house), world.GetHitPoints(house));
        Assert.True(ticks < 60, $"repaired in {ticks} ticks");

        Cheat(world, 1, CheatCode.KungFu);
        Assert.False(world.HasCheat(1, CheatCode.KungFu));
    }

    [Fact]
    public void The_see_all_cheat_shows_the_whole_map_until_typed_again()
    {
        SimWorld world = OpenWorld();
        world.SpawnUnit(1, Citizen, NavGrid.CellCenter(2, 2), Fix64.FromInt(3));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(29, 29), Fix64.FromInt(3));
        world.Step();
        Assert.False(world.IsTileVisible(1, 30, 30));

        Cheat(world, 1, CheatCode.SeeAll);
        Assert.True(world.IsTileVisible(1, 30, 30));
        Assert.False(world.IsTileVisible(2, 2, 30));

        Cheat(world, 1, CheatCode.SeeAll);
        Assert.False(world.IsTileVisible(1, 30, 30));
    }

    [Fact]
    public void Healing_and_power_cheats_fill_only_the_typing_players_units()
    {
        const int Caster = 900;
        SimWorld world = OpenWorld();
        world.DefineUnitPower(Caster, 100, Fix64.One);
        int mine = world.SpawnUnit(1, Caster, NavGrid.CellCenter(5, 5), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        int theirs = world.SpawnUnit(2, Caster, NavGrid.CellCenter(25, 25), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        world.SetHitPoints(mine, 30);
        world.SetHitPoints(theirs, 30);
        world.DrainUnitPower(mine);
        world.DrainUnitPower(theirs);

        Cheat(world, 1, CheatCode.Heal);
        Assert.Equal(100, world.GetHitPoints(mine));
        Assert.Equal(30, world.GetHitPoints(theirs));
        Assert.True(world.GetUnitPower(mine) < 10);

        Cheat(world, 1, CheatCode.FullPower);
        Assert.Equal(100, world.GetUnitPower(mine));
        Assert.True(world.GetUnitPower(theirs) < 10);
    }

    [Fact]
    public void The_everything_cheat_gives_riches_the_map_quick_work_power_and_health()
    {
        const int Caster = 900;
        SimWorld world = OpenWorld();
        world.DefineUnitPower(Caster, 100, Fix64.One);
        int mine = world.SpawnUnit(1, Caster, NavGrid.CellCenter(5, 5), Fix64.FromInt(3), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(25, 25), Fix64.FromInt(3));
        world.SetHitPoints(mine, 30);
        world.DrainUnitPower(mine);

        Cheat(world, 1, CheatCode.Everything);
        Assert.Equal(SimWorld.CheatRiches, world.GetStockpile(1, ResourceKind.Stone));
        Assert.True(world.HasCheat(1, CheatCode.SeeAll));
        Assert.True(world.HasCheat(1, CheatCode.KungFu));
        Assert.Equal(100, world.GetHitPoints(mine));
        Assert.Equal(100, world.GetUnitPower(mine));

        // Typed again, the two switches go off, as in the original.
        Cheat(world, 1, CheatCode.Everything);
        Assert.False(world.HasCheat(1, CheatCode.SeeAll));
        Assert.False(world.HasCheat(1, CheatCode.KungFu));
        Assert.Equal(2 * SimWorld.CheatRiches, world.GetStockpile(1, ResourceKind.Stone));
    }

    [Fact]
    public void Winning_and_losing_cheats_end_the_match_for_the_typing_player()
    {
        SimWorld won = OpenWorld(3);
        foreach (int player in new[] { 1, 2, 3 })
        {
            won.SpawnUnit(player, Citizen, NavGrid.CellCenter(5 * player, 5), Fix64.FromInt(3));
        }

        Cheat(won, 2, CheatCode.Win);
        Assert.True(won.IsOver);
        Assert.Equal(new[] { 2 }, won.Victors);
        Assert.True(won.IsDefeated(1));
        Assert.True(won.IsDefeated(3));
        Assert.False(won.HasResigned(1));

        SimWorld lost = OpenWorld(3);
        foreach (int player in new[] { 1, 2, 3 })
        {
            lost.SpawnUnit(player, Citizen, NavGrid.CellCenter(5 * player, 5), Fix64.FromInt(3));
        }

        Cheat(lost, 2, CheatCode.Lose);
        Assert.True(lost.IsDefeated(2));
        Assert.False(lost.HasResigned(2));
        Assert.False(lost.IsDefeated(1));
        Assert.False(lost.IsOver);
    }

    [Fact]
    public void The_destroy_cheat_takes_everything_a_player_owns_or_spares_the_picked_units()
    {
        SimWorld world = OpenWorld(3);
        int a = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(10, 10), Fix64.FromInt(3));
        int b = world.SpawnUnit(2, Citizen, NavGrid.CellCenter(11, 10), Fix64.FromInt(3));
        int c = world.SpawnUnit(3, Citizen, NavGrid.CellCenter(20, 20), Fix64.FromInt(3));
        int d = world.SpawnUnit(3, Citizen, NavGrid.CellCenter(21, 20), Fix64.FromInt(3));
        int own = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(2, 2), Fix64.FromInt(3));

        Cheat(world, 1, CheatCode.DestroyPlayer, 2);
        Assert.False(world.IsAlive(a));
        Assert.False(world.IsAlive(b));
        Assert.True(world.IsAlive(c));
        Assert.True(world.IsAlive(own));

        // Ten more: the same player, but what the typing player has picked out is spared.
        Cheat(world, 1, CheatCode.DestroyPlayer, 13, d);
        Assert.False(world.IsAlive(c));
        Assert.True(world.IsAlive(d));

        // A number that names nobody does nothing.
        Cheat(world, 1, CheatCode.DestroyPlayer, 9);
        Cheat(world, 1, CheatCode.DestroyPlayer, 0);
        Assert.True(world.IsAlive(d));
        Assert.True(world.IsAlive(own));
    }

    [Fact]
    public void The_refuel_cheat_fills_every_tank_and_sends_a_plane_going_home_empty_back_out()
    {
        const int Plane = 6;
        const int Airport = 50;
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        world.ApplyRules(new MatchRules(), 2);
        world.DefineAircraft(Plane, 20);
        world.DefineAirbase(Airport);
        world.DefineBuildingType(new BuildingType(Airport, 800, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        world.SpawnUnit(1, Airport, NavGrid.CellCenter(3, 3), Fix64.Zero, new UnitStats(800, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int plane = world.SpawnUnit(1, Plane, NavGrid.CellCenter(35, 35), Fix64.FromInt(1), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        int theirs = world.SpawnUnit(2, Plane, NavGrid.CellCenter(30, 5), Fix64.FromInt(1), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 1));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { plane }, NavGrid.CellCenter(36, 30)));

        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        // Full when the cheat is carried out; the rest of that tick's flying takes a little.
        Cheat(world, 1, CheatCode.Refuel);
        Assert.InRange(world.GetFuelPermille(plane), 990, 1000);
        Assert.InRange(world.GetFuelPermille(theirs), 400, 600);

        // Empty, it turns for home; the cheat sends it back out to where it was.
        for (int tick = 0; tick < 25 * SimWorld.TicksPerSecond && !world.IsFlyingHome(plane); tick++)
        {
            world.Step();
        }

        Assert.True(world.IsFlyingHome(plane));
        Assert.Equal(0, world.GetFuelPermille(plane));
        Cheat(world, 1, CheatCode.Refuel);
        Assert.False(world.IsFlyingHome(plane));
        Assert.InRange(world.GetFuelPermille(plane), 990, 1000);
        for (int tick = 0; tick < 8 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.IsAlive(plane));
        Assert.False(world.IsStowed(plane));
        Assert.True((world.GetPosition(plane) - NavGrid.CellCenter(36, 30)).Length < Fix64.FromInt(8), $"at {world.GetPosition(plane)}");
    }
}
