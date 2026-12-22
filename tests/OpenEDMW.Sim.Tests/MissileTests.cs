using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class MissileTests
{
    private const int Base = 507;
    private const int V2 = 508;
    private const int Soldier = 10;

    private static SimWorld World(out int rocketBase)
    {
        var walkable = new bool[48 * 48];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(48, 48, walkable));
        world.AddToStockpile(1, ResourceKind.Gold, 5000);
        world.DefineBuildingType(new BuildingType(Base, 3000, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineUnitType(new UnitType(V2, new UnitStats(150, 500, Fix64.Zero, Fix64.One, 20), Fix64.FromInt(2), 0, 0, Base, 0, 0, 0, 100, 10));
        world.DefineMissile(V2);
        world.DefineMissileBase(Base);
        rocketBase = world.SpawnUnit(1, Base, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(3000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        return world;
    }

    [Fact]
    public void Missiles_wait_at_the_base_then_fly_to_the_spot_and_burst()
    {
        SimWorld world = World(out int rocketBase);
        int enemy = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(30, 30), Fix64.Zero, new UnitStats(400, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        int units = world.UnitCount;
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { rocketBase }, FixVector2.Zero, V2));
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        // Made, but kept: nothing new walks out.
        Assert.Equal(units, world.UnitCount);
        Assert.Equal(1, world.GetStoredMissiles(rocketBase)[V2]);

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.LaunchMissile, new[] { rocketBase }, NavGrid.CellCenter(30, 30), V2));
        world.Step();
        int missile = world.UnitCount - 1;
        Assert.True(world.IsMissile(missile));
        Assert.Empty(world.GetStoredMissiles(rocketBase));

        // It takes no orders.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { missile }, NavGrid.CellCenter(5, 40)));
        for (int i = 0; i < 600 && world.IsAlive(missile); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(missile));
        Assert.True(world.GetHitPoints(enemy) < 400);
        Assert.Single(world.TakeMissileBursts());
    }

    [Fact]
    public void A_missile_picks_up_speed_at_the_tables_pace_in_either_game_type()
    {
        // Action's sixteen-times-quicker pick-up leaves the V-1 and V-2 out (their family is the
        // ICBM family, 0x713122), so both game types launch alike.
        int Launched(GameVariant variant)
        {
            SimWorld world = World(out int rocketBase);
            world.ApplyRules(new MatchRules(Variant: variant), 2);
            world.DefineAcceleration(V2, 74);
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { rocketBase }, FixVector2.Zero, V2));
            for (int i = 0; i < 20; i++)
            {
                world.Step();
            }

            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.LaunchMissile, new[] { rocketBase }, NavGrid.CellCenter(40, 40), V2));
            world.Step();
            int missile = world.UnitCount - 1;
            for (int i = 0; i < 5; i++)
            {
                world.Step();
            }

            return world.GetPacePermille(missile);
        }

        int builder = Launched(GameVariant.EmpireBuilder);
        Assert.InRange(builder, 1, 200);
        Assert.Equal(builder, Launched(GameVariant.Action));
    }

    [Fact]
    public void A_missile_can_be_shot_down_on_the_way()
    {
        SimWorld world = World(out int rocketBase);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { rocketBase }, FixVector2.Zero, V2));
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        int gun = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(20, 20), Fix64.Zero, new UnitStats(400, 400, Fix64.FromInt(6), Fix64.FromInt(8), 1));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.LaunchMissile, new[] { rocketBase }, NavGrid.CellCenter(40, 40), -1));
        world.Step();
        int missile = world.UnitCount - 1;
        for (int i = 0; i < 600 && world.IsAlive(missile); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(missile));
        Assert.Empty(world.TakeMissileBursts());
        Assert.Equal(400, world.GetHitPoints(gun));
    }
}
