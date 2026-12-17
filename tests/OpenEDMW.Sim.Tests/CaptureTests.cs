using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class CaptureTests
{
    private const int Cannon = 900;
    private const int Soldier = 901;
    private const int Guard = 902;

    private static readonly UnitStats Gun = new(300, 0, Fix64.One, Fix64.FromInt(3), 20);
    private static readonly UnitStats Quiet = new(400, 0, Fix64.One, Fix64.FromInt(3), 20);
    private static readonly UnitStats Armed = new(400, 1, Fix64.One, Fix64.FromInt(3), 20);

    private static SimWorld World()
    {
        var land = new bool[64 * 64];
        Array.Fill(land, true);
        var world = new SimWorld(new NavGrid(64, 64, land));
        world.SetCivPowers(1, CivPowers.CaptureEquipment);
        world.SetCivPowers(2, CivPowers.MasonsGuild);
        world.SetCivPowers(3, CivPowers.MasonsGuild);
        world.DefineCapturableType(Cannon);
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
    public void A_battered_cannon_with_no_guard_near_goes_over_to_the_english_soldier_beside_it()
    {
        SimWorld world = World();
        int cannon = world.SpawnUnit(2, Cannon, NavGrid.CellCenter(20, 20), Fix64.Zero, Gun);
        int other = world.SpawnUnit(2, Cannon, NavGrid.CellCenter(21, 21), Fix64.Zero, Gun);
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(22, 20), Fix64.Zero, Quiet);
        Assert.True(world.IsCapturable(cannon));

        // Whole, and then at exactly half: it stays where it is.
        Run(world, 30);
        Assert.Equal(2, world.GetOwner(cannon));
        world.SetHitPoints(cannon, 150);
        Run(world, 30);
        Assert.Equal(2, world.GetOwner(cannon));

        // Below half it changes sides, damage and all; the whole gun next to it was no guard and stays.
        world.SetHitPoints(cannon, 149);
        Run(world, 30);
        Assert.Equal(1, world.GetOwner(cannon));
        Assert.Equal(149, world.GetHitPoints(cannon));
        Assert.Equal(2, world.GetOwner(other));
    }

    [Fact]
    public void A_guarded_cannon_is_kept_and_a_nation_without_the_power_takes_nothing()
    {
        SimWorld world = World();
        int guarded = world.SpawnUnit(2, Cannon, NavGrid.CellCenter(20, 20), Fix64.Zero, Gun);
        world.SpawnUnit(2, Guard, NavGrid.CellCenter(20, 24), Fix64.Zero, Armed);
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(20, 17), Fix64.Zero, Quiet);

        int alone = world.SpawnUnit(2, Cannon, NavGrid.CellCenter(50, 50), Fix64.Zero, Gun);
        world.SpawnUnit(3, Soldier, NavGrid.CellCenter(51, 50), Fix64.Zero, Quiet);

        int farOff = world.SpawnUnit(2, Cannon, NavGrid.CellCenter(50, 10), Fix64.Zero, Gun);
        world.SpawnUnit(1, Soldier, NavGrid.CellCenter(57, 10), Fix64.Zero, Quiet);

        world.SetHitPoints(guarded, 100);
        world.SetHitPoints(alone, 100);
        world.SetHitPoints(farOff, 100);
        Run(world, 60);

        // A fighter of its own side stands within five tiles.
        Assert.Equal(2, world.GetOwner(guarded));
        // The unit beside it belongs to a nation that cannot capture.
        Assert.Equal(2, world.GetOwner(alone));
        // The English soldier is seven tiles away.
        Assert.Equal(2, world.GetOwner(farOff));
    }

    [Fact]
    public void Two_worlds_capture_alike()
    {
        ulong Play()
        {
            SimWorld world = World();
            int cannon = world.SpawnUnit(2, Cannon, NavGrid.CellCenter(20, 20), Fix64.Zero, Gun);
            world.SpawnUnit(1, Soldier, NavGrid.CellCenter(22, 20), Fix64.Zero, Quiet);
            world.SpawnUnit(1, Soldier, NavGrid.CellCenter(18, 21), Fix64.Zero, Quiet);
            world.SetHitPoints(cannon, 10);
            Run(world, 40);
            Assert.Equal(1, world.GetOwner(cannon));
            return world.ComputeChecksum();
        }

        Assert.Equal(Play(), Play());
    }
}
