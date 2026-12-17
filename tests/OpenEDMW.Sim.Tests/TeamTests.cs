using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class TeamTests
{
    private static SimWorld World(out int first, out int second)
    {
        var walkable = new bool[40 * 20];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 20, walkable));
        var soldier = new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10);
        first = world.SpawnUnit(1, 5, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), soldier);
        second = world.SpawnUnit(2, 5, NavGrid.CellCenter(12, 10), Fix64.FromInt(2), soldier);
        return world;
    }

    [Fact]
    public void Team_mates_do_not_fight_and_share_what_they_see()
    {
        SimWorld world = World(out int first, out int second);
        world.SpawnUnit(2, 5, NavGrid.CellCenter(35, 10), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(3), 1));
        world.SetTeam(1, 1);
        world.SetTeam(2, 1);
        for (int i = 0; i < 200; i++)
        {
            world.Step();
        }

        Assert.Equal(100, world.GetHitPoints(first));
        Assert.Equal(100, world.GetHitPoints(second));
        Assert.True(world.AreAllies(1, 2));
        Assert.True(world.IsTileVisible(1, 35, 10));
    }

    [Fact]
    public void Players_become_allies_only_when_both_declare_it_and_not_while_teams_are_locked()
    {
        SimWorld world = World(out int first, out int second);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetDiplomacy, Array.Empty<int>(), new FixVector2(Fix64.One, Fix64.Zero), 2));
        world.Step();
        Assert.True(world.HasDeclaredAlly(1, 2));
        Assert.False(world.AreAllies(1, 2));

        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.SetDiplomacy, Array.Empty<int>(), new FixVector2(Fix64.One, Fix64.Zero), 1));
        world.Step();
        Assert.True(world.AreAllies(1, 2));

        world.TeamsLocked = true;
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.SetDiplomacy, Array.Empty<int>(), FixVector2.Zero, 1));
        world.Step();
        Assert.True(world.AreAllies(1, 2));

        world.TeamsLocked = false;
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.SetDiplomacy, Array.Empty<int>(), FixVector2.Zero, 1));
        for (int i = 0; i < 200; i++)
        {
            world.Step();
        }

        Assert.False(world.AreAllies(1, 2));
        Assert.True(world.GetHitPoints(first) < 100 || world.GetHitPoints(second) < 100 || !world.IsAlive(first) || !world.IsAlive(second));
    }

    [Fact]
    public void Tribute_pays_the_other_player_less_the_tax()
    {
        SimWorld world = World(out _, out _);
        world.AddToStockpile(1, ResourceKind.Gold, 300);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Tribute, Array.Empty<int>(), new FixVector2(Fix64.FromInt((int)ResourceKind.Gold), Fix64.FromInt(500)), 2));
        world.Step();
        Assert.Equal(0, world.GetStockpile(1, ResourceKind.Gold));
        Assert.Equal(180, world.GetStockpile(2, ResourceKind.Gold));
    }

    [Fact]
    public void Units_can_be_given_to_an_ally_but_not_to_anyone_else_and_buildings_stay()
    {
        SimWorld world = World(out int first, out int second);
        const int Hall = 300;
        world.DefineBuildingType(new BuildingType(Hall, 1000, Fix64.FromInt(1), Fix64.FromInt(4), 5, 0, 0, 0, 0, 10, 1, 1, false));
        int hall = world.SpawnUnit(1, Hall, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(1000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int third = world.SpawnUnit(3, 5, NavGrid.CellCenter(30, 10), Fix64.Zero, new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(3), 1));
        int mate = world.SpawnUnit(1, 5, NavGrid.CellCenter(8, 10), Fix64.FromInt(2), new UnitStats(100, 10, Fix64.FromInt(1), Fix64.FromInt(6), 10));

        // To an enemy: nothing happens.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.GiveUnits, new[] { mate }, FixVector2.Zero, 3));
        world.Step();
        Assert.Equal(1, world.GetOwner(mate));
        Assert.False(world.MayGive(hall, 1));
        Assert.True(world.MayGive(mate, 1));
        Assert.False(world.MayGive(mate, 2));

        world.SetTeam(1, 1);
        world.SetTeam(2, 1);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { mate }, NavGrid.CellCenter(8, 16)));
        world.Step();
        world.Step();
        Assert.True(world.IsMoving(mate));

        // To an ally: the soldier goes over and stops; the building and the other player's unit do not.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.GiveUnits, new[] { mate, hall, second, third }, FixVector2.Zero, 2));
        world.Step();
        world.Step();
        Assert.Equal(2, world.GetOwner(mate));
        Assert.False(world.IsMoving(mate));
        Assert.Equal(1, world.GetOwner(hall));
        Assert.Equal(2, world.GetOwner(second));
        Assert.Equal(3, world.GetOwner(third));
        Assert.Equal(1, world.GetOwner(first));

        // Its old player can no longer order it about; its new one can.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { mate }, NavGrid.CellCenter(8, 4)));
        world.Step();
        world.Step();
        Assert.False(world.IsMoving(mate));
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { mate }, NavGrid.CellCenter(8, 4)));
        world.Step();
        world.Step();
        Assert.True(world.IsMoving(mate));
    }
}
