using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class GroundAttackTests
{
    private const int Cannon = 900;
    private const int Archer = 901;
    private const int Soldier = 902;
    private const int Second = SimWorld.TicksPerSecond;

    private static readonly UnitStats Gun = new(300, 100, Fix64.FromInt(8), Fix64.FromInt(9), 2 * Second, 0, Fix64.One, 77);
    private static readonly UnitStats Bow = new(100, 20, Fix64.FromInt(6), Fix64.FromInt(9), Second, 0, Fix64.One, 78);
    private static readonly UnitStats Quiet = new(400, 0, Fix64.One, Fix64.FromInt(3), 20);

    private static SimWorld World()
    {
        var land = new bool[48 * 48];
        Array.Fill(land, true);
        var world = new SimWorld(new NavGrid(48, 48, land));
        world.DefineWeaponLookup(type => type == Cannon ? new WeaponInfo(0, -1, Fix64.FromInt(2), 50) : null);
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void A_cannon_keeps_firing_at_a_place_and_its_shells_hurt_whoever_stands_there()
    {
        SimWorld world = World();
        int cannon = world.SpawnUnit(1, Cannon, NavGrid.CellCenter(10, 10), Fix64.One, Gun);
        int archer = world.SpawnUnit(1, Archer, NavGrid.CellCenter(10, 40), Fix64.One, Bow);
        Assert.True(world.CanAttackGround(cannon));
        // An arrow does not burst: archers do not take the order.
        Assert.False(world.CanAttackGround(archer));

        FixVector2 place = NavGrid.CellCenter(16, 10);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AttackGround, new[] { cannon, archer }, place));
        Run(world, 2);
        Assert.Equal(place, world.GetGroundTarget(cannon));
        Assert.Null(world.GetGroundTarget(archer));

        // Nothing is there yet; the cannon fires all the same and does not walk off.
        Run(world, 5 * Second);
        Assert.Equal(NavGrid.CellCenter(10, 10), world.GetPosition(cannon));
        Assert.NotNull(world.GetGroundTarget(cannon));

        // Enemies that walk into the place are hit, the one at the edge as hard as the one in the middle
        // (the original program has no weakening toward the rim); a friend is spared.
        int middle = world.SpawnUnit(2, Soldier, place, Fix64.Zero, Quiet);
        int edge = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 12), Fix64.Zero, Quiet);
        int away = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 16), Fix64.Zero, Quiet);
        int friend = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(17, 10), Fix64.Zero, Quiet);
        Run(world, 5 * Second);
        Assert.True(world.GetHitPoints(middle) <= 200, $"the one in the middle has {world.GetHitPoints(middle)}");
        Assert.True(world.GetHitPoints(edge) < 400, $"middle {world.GetHitPoints(middle)}, edge {world.GetHitPoints(edge)}");
        Assert.Equal(400, world.GetHitPoints(away));
        Assert.Equal(400, world.GetHitPoints(friend));

        // Another order ends it.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { cannon }, FixVector2.Zero));
        Run(world, 2);
        Assert.Null(world.GetGroundTarget(cannon));
    }

    [Fact]
    public void A_cannon_out_of_range_rolls_up_first_and_the_order_is_part_of_the_checksum()
    {
        SimWorld one = World();
        SimWorld two = World();
        foreach (SimWorld world in new[] { one, two })
        {
            int cannon = world.SpawnUnit(1, Cannon, NavGrid.CellCenter(5, 20), Fix64.FromInt(2), Gun);
            int foe = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(30, 20), Fix64.Zero, Quiet);
            world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.AttackGround, new[] { cannon }, NavGrid.CellCenter(30, 20)));
            Run(world, 25 * Second);
            Assert.True(world.GetPosition(cannon).X > Fix64.FromInt(20), "the cannon rolled toward the place");
            Assert.True(world.GetPosition(cannon).X < Fix64.FromInt(24), "and stopped once in range");
            Assert.True(world.GetHitPoints(foe) < 400);
        }

        Assert.Equal(one.ComputeChecksum(), two.ComputeChecksum());
        two.Enqueue(new PlayerCommand(two.Tick, 1, CommandType.Stop, new[] { 0 }, FixVector2.Zero));
        one.Step();
        two.Step();
        two.Step();
        one.Step();
        Assert.NotEqual(one.ComputeChecksum(), two.ComputeChecksum());
    }
}
