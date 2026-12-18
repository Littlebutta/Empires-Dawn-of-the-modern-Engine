using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class AimTests
{
    private const int Tank = 40;
    private const int Rifleman = 41;
    private const int Shell = 289;

    private static readonly UnitStats TankGun = new(500, 50, Fix64.FromInt(6), Fix64.FromInt(8), 40, 0, Fix64.FromRatio(1, 2), Shell);
    private static readonly UnitStats Rifle = new(100, 5, Fix64.FromInt(3), Fix64.FromInt(8), 20);

    private static SimWorld OpenWorld()
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(40, 40, walkable));
    }

    [Fact]
    public void In_an_Action_game_a_turret_swings_eight_times_faster()
    {
        SimWorld world = OpenWorld();
        world.ApplyRules(new MatchRules(Variant: GameVariant.Action), 3);
        world.DefineAimingGun(Tank, radiansPerSecond: 1f, toleranceRadians: 0.05f);
        int aiming = world.SpawnUnit(1, Tank, NavGrid.CellCenter(20, 10), Fix64.Zero, TankGun);
        int target = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(16, 10), Fix64.Zero, Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { aiming }, default, target));

        int firstShot = -1;
        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond && firstShot < 0; tick++)
        {
            world.Step();
            if (world.GetLastAttackTick(aiming) >= 0)
            {
                firstShot = world.Tick;
            }
        }

        // The quarter turn that takes about a second and a half in Empire Builder takes a fifth of a second.
        Assert.True(firstShot >= 1 && firstShot <= 8, $"fired at tick {firstShot}");
    }

    [Fact]
    public void A_tank_fires_only_once_its_turret_has_swung_onto_the_target()
    {
        // The tank faces +Y as it starts; the target stands off to its -X side, a quarter turn away.
        SimWorld world = OpenWorld();
        world.DefineAimingGun(Tank, radiansPerSecond: 1f, toleranceRadians: 0.05f);
        int aiming = world.SpawnUnit(1, Tank, NavGrid.CellCenter(20, 10), Fix64.Zero, TankGun);
        int target = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(16, 10), Fix64.Zero, Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { aiming }, default, target));

        int firstShot = -1;
        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond && firstShot < 0; tick++)
        {
            world.Step();
            if (world.GetLastAttackTick(aiming) >= 0)
            {
                firstShot = world.Tick;
            }
        }

        // A quarter turn at one radian a second takes about a second and a half.
        Assert.True(firstShot >= 28 && firstShot <= 40, $"fired at tick {firstShot}");
        FixVector2 aim = world.GetAim(aiming);
        Assert.True(aim.X < Fix64.FromRatio(-9, 10), $"aim {aim.X.ToFloat()},{aim.Y.ToFloat()}");
    }

    [Fact]
    public void A_broadside_ship_turns_side_on_to_its_target_before_firing()
    {
        // The ship faces +Y; the target lies straight ahead, so it must swing a quarter turn either way.
        SimWorld world = OpenWorld();
        world.DefineBroadside(Tank, radiansPerSecond: 1f, toleranceRadians: 0.05f);
        int ship = world.SpawnUnit(1, Tank, NavGrid.CellCenter(10, 10), Fix64.Zero, TankGun);
        int target = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(10, 14), Fix64.Zero, Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { ship }, default, target));

        int firstShot = -1;
        for (int tick = 0; tick < 10 * SimWorld.TicksPerSecond && firstShot < 0; tick++)
        {
            world.Step();
            if (world.GetLastAttackTick(ship) >= 0)
            {
                firstShot = world.Tick;
            }
        }

        Assert.True(world.FiresBroadside(ship));
        Assert.True(firstShot >= 28, $"fired at tick {firstShot}");
        FixVector2 aim = world.GetAim(ship);
        Assert.True(Fix64.Abs(aim.Y) < Fix64.FromRatio(1, 10) && Fix64.Abs(aim.X) > Fix64.FromRatio(9, 10), $"aim {aim.X.ToFloat()},{aim.Y.ToFloat()}");
    }

    [Fact]
    public void A_shell_that_misses_a_moving_target_still_hurts_it_when_it_lands_close()
    {
        SimWorld world = OpenWorld();
        world.DefineBurstingShot(Shell);
        var slowShell = TankGun with { ProjectileSpeedPerTick = Fix64.FromRatio(1, 20) };
        int tank = world.SpawnUnit(1, Tank, NavGrid.CellCenter(10, 10), Fix64.Zero, slowShell);
        int runner = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(15, 10), Fix64.FromRatio(1, 1), Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { tank }, default, runner));
        world.Step();
        world.Step();
        Assert.Single(world.Projectiles);

        // The runner steps a little aside while the shell is in the air: missed, but in the blast.
        world.Enqueue(new PlayerCommand(world.Tick, 2, CommandType.Move, new[] { runner }, NavGrid.CellCenter(15, 12)));
        for (int tick = 0; tick < 200 && world.Projectiles.Count > 0; tick++)
        {
            world.Step();
        }

        Assert.True(world.GetHitPoints(runner) < 100);
    }

    [Fact]
    public void A_tank_sent_behind_it_turns_on_the_spot_before_it_drives()
    {
        // The tank faces +Y; it is sent straight back along -Y, half a turn away.
        SimWorld world = OpenWorld();
        world.DefineTurnsInPlace(Tank, radiansPerSecond: 2f);
        int tank = world.SpawnUnit(1, Tank, NavGrid.CellCenter(20, 20), Fix64.FromInt(3), TankGun);
        FixVector2 start = world.GetPosition(tank);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { tank }, NavGrid.CellCenter(20, 10), -1));

        // Half a turn at two radians a second, less the last 60 degrees it may take on the move: about a second.
        for (int tick = 0; tick < SimWorld.TicksPerSecond / 2; tick++)
        {
            world.Step();
        }

        Assert.Equal(start, world.GetPosition(tank));
        for (int tick = 0; tick < 3 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        FixVector2 facing = world.GetFacing(tank);
        Assert.True(world.GetPosition(tank).Y < start.Y - Fix64.FromInt(2), $"at {world.GetPosition(tank).Y.ToFloat()}");
        Assert.True(facing.Y < Fix64.Zero, $"facing {facing.X.ToFloat()},{facing.Y.ToFloat()}");
    }

    [Fact]
    public void A_turret_with_nothing_to_shoot_swings_back_over_the_front()
    {
        SimWorld world = OpenWorld();
        world.DefineAimingGun(Tank, radiansPerSecond: 1f, toleranceRadians: 0.05f);
        int tank = world.SpawnUnit(1, Tank, NavGrid.CellCenter(20, 10), Fix64.Zero, TankGun);
        int target = world.SpawnUnit(2, Rifleman, NavGrid.CellCenter(16, 10), Fix64.Zero, Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { tank }, default, target));
        for (int tick = 0; tick < 3 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        Assert.True(world.GetAim(tank).X < Fix64.FromRatio(-9, 10));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { tank }, default, -1));
        for (int tick = 0; tick < 3 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
        }

        // Back over the front, the gun simply follows the hull again.
        Assert.Equal(world.GetFacing(tank), world.GetAim(tank));
    }
}
