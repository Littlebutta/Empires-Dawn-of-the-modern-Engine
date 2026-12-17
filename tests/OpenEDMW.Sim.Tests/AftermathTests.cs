using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>What a shot leaves where it lands: the Korean grenade's timed fuse, the V-2's look at the place it struck.</summary>
public class AftermathTests
{
    private const int Infantry = 0;

    // The bomb's weapon class hurts infantry; the slinger's own (as in the table, class 9) hurts nothing.
    private const int BombClass = 0;
    private const int SlingerClass = 1;
    private const int Slinger = 1385;
    private const int GrenadeShot = 1533;
    private const int Soldier = 10;
    private const int FuseTicks = 5 * SimWorld.TicksPerSecond;

    private static SimWorld World()
    {
        var walkable = new bool[48 * 48];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(48, 48, walkable));
        world.DefineDamageTable(new int[,] { { 100, 0 } });
        world.DefineWeaponLookup(type => type switch
        {
            Slinger => new WeaponInfo(Infantry, SlingerClass, Fix64.One, 0),
            Soldier => new WeaponInfo(Infantry, -1),
            _ => null,
        });
        world.DefineFusedShot(GrenadeShot, FuseTicks, 150, Fix64.One, 0, BombClass);
        return world;
    }

    private static int Throw(SimWorld world, out int target, bool ordered = true)
    {
        // A long wait between throws, so that only the first grenade counts here.
        var stats = new UnitStats(100, 150, Fix64.FromInt(5), Fix64.FromInt(8), 400, 0, Fix64.FromRatio(1, 2), GrenadeShot);
        int slinger = world.SpawnUnit(1, Slinger, NavGrid.CellCenter(10, 10), Fix64.Zero, stats);
        target = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(14, 10), Fix64.FromInt(4), new UnitStats(1000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        if (ordered)
        {
            world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { slinger }, FixVector2.Zero, target));
        }

        for (int i = 0; i < 200; i++)
        {
            world.Step();
            if (world.Projectiles.Any(shot => shot.Fused))
            {
                return slinger;
            }
        }

        Assert.Fail("the grenade never came down");
        return slinger;
    }

    [Fact]
    public void A_grenade_lies_where_it_lands_and_bursts_when_its_fuse_runs_out()
    {
        SimWorld world = World();
        Throw(world, out int target);
        Projectile lying = world.Projectiles.Single(shot => shot.Fused);
        Assert.Equal(world.Tick + FuseTicks - 1, lying.ArriveTick);
        Assert.Equal(lying.From, lying.TargetAt);

        // Landing does no harm by itself.
        Assert.Equal(1000, world.GetHitPoints(target));
        for (int i = 0; i < FuseTicks - 5; i++)
        {
            world.Step();
        }

        Assert.Equal(1000, world.GetHitPoints(target));
        for (int i = 0; i < 10; i++)
        {
            world.Step();
        }

        Assert.Equal(850, world.GetHitPoints(target));
        Assert.DoesNotContain(world.Projectiles, shot => shot.Fused);
    }

    [Fact]
    public void A_slinger_whose_own_weapon_hurts_nothing_still_picks_targets_for_its_bomb()
    {
        SimWorld world = World();
        int slinger = Throw(world, out int target, ordered: false);
        Assert.True(world.CanHarm(slinger, target));
        Assert.Equal(target, world.GetTarget(slinger));
        for (int i = 0; i < FuseTicks + 5; i++)
        {
            world.Step();
        }

        Assert.Equal(850, world.GetHitPoints(target));
    }

    [Fact]
    public void A_unit_that_walks_off_before_the_fuse_runs_out_is_spared()
    {
        SimWorld world = World();
        Throw(world, out int target);
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { target }, NavGrid.CellCenter(30, 10)));
        for (int i = 0; i < FuseTicks + 5; i++)
        {
            world.Step();
        }

        Assert.Equal(1000, world.GetHitPoints(target));
    }

    [Fact]
    public void A_missile_lets_its_side_see_where_it_struck_for_a_while()
    {
        const int Base = 507;
        const int V2 = 508;
        var walkable = new bool[48 * 48];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(48, 48, walkable));
        world.AddToStockpile(1, ResourceKind.Gold, 5000);
        world.DefineBuildingType(new BuildingType(Base, 3000, Fix64.FromInt(1), Fix64.FromInt(4), 7, 0, 0, 0, 0, 10, 1, 1, false));
        world.DefineUnitType(new UnitType(V2, new UnitStats(150, 500, Fix64.Zero, Fix64.One, 20), Fix64.FromInt(2), 0, 0, Base, 0, 0, 0, 100, 10));
        world.DefineMissile(V2);
        world.DefineMissileBase(Base);
        int sightTicks = 20 * SimWorld.TicksPerSecond;
        world.DefineLandingSight(V2, Fix64.FromInt(6), sightTicks);
        int rocketBase = world.SpawnUnit(1, Base, NavGrid.CellCenter(5, 5), Fix64.Zero, new UnitStats(3000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(40, 40), Fix64.Zero, new UnitStats(5000, 0, Fix64.Zero, Fix64.FromInt(4), 1));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Train, new[] { rocketBase }, FixVector2.Zero, V2));
        for (int i = 0; i < 20; i++)
        {
            world.Step();
        }

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.LaunchMissile, new[] { rocketBase }, NavGrid.CellCenter(30, 30), V2));
        world.Step();
        int missile = world.UnitCount - 1;
        for (int i = 0; i < 600 && world.IsAlive(missile); i++)
        {
            world.Step();
        }

        Assert.False(world.IsAlive(missile));
        int burst = world.Tick;
        for (int i = 0; i < 10; i++)
        {
            world.Step();
        }

        // The missile is gone, yet its side still sees around the crater, five tiles out too.
        Assert.True(world.IsTileVisible(1, 29, 29));
        Assert.True(world.IsTileVisible(1, 34, 29));
        Assert.False(world.IsTileVisible(1, 38, 29));
        while (world.Tick < burst + sightTicks + 10)
        {
            world.Step();
        }

        Assert.False(world.IsTileVisible(1, 29, 29));
        Assert.True(world.IsTileExplored(1, 29, 29));
    }
}
