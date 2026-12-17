using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class StanceTests
{
    private const int Soldier = 7;
    private const int MachineGun = 967;
    private const int Entrenched = 799;

    private static readonly UnitStats Rifle = new(100, 5, Fix64.FromInt(3), Fix64.FromInt(8), 20);

    private static SimWorld OpenWorld(int size = 50)
    {
        var walkable = new bool[size * size];
        Array.Fill(walkable, true);
        return new SimWorld(new NavGrid(size, size, walkable));
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int tick = 0; tick < ticks; tick++)
        {
            world.Step();
        }
    }

    [Fact]
    public void Patrolling_units_walk_back_and_forth_between_the_two_ends()
    {
        SimWorld world = OpenWorld();
        int guard = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(5, 5), Fix64.FromInt(3), Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Patrol, new[] { guard }, NavGrid.CellCenter(20, 5)));
        bool reachedFar = false;
        bool cameBack = false;
        for (int tick = 0; tick < 60 * SimWorld.TicksPerSecond && !cameBack; tick++)
        {
            world.Step();
            Fix64 x = world.GetPosition(guard).X;
            reachedFar |= x > Fix64.FromInt(18);
            cameBack |= reachedFar && x < Fix64.FromInt(7);
        }

        Assert.True(cameBack);
        Assert.True(world.IsPatrolling(guard));

        // Any plain order ends the patrol.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Stop, new[] { guard }, FixVector2.Zero));
        world.Step();
        Assert.False(world.IsPatrolling(guard));
    }

    [Fact]
    public void Attack_move_stops_to_fight_and_a_plain_move_walks_past()
    {
        SimWorld world = OpenWorld();
        int marcher = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(5, 10), Fix64.FromInt(3), Rifle);
        int walker = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(5, 30), Fix64.FromInt(3), Rifle);
        int enemyA = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(20, 14), Fix64.Zero, new UnitStats(30, 0, Fix64.One, Fix64.FromInt(2), 20));
        int enemyB = world.SpawnUnit(2, Soldier, NavGrid.CellCenter(20, 34), Fix64.Zero, new UnitStats(30, 0, Fix64.One, Fix64.FromInt(2), 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.AttackMove, new[] { marcher }, NavGrid.CellCenter(40, 10)));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Move, new[] { walker }, NavGrid.CellCenter(40, 30)));
        Run(world, 40 * SimWorld.TicksPerSecond);

        Assert.False(world.IsAlive(enemyA));
        Assert.True(world.IsAlive(enemyB));
        Assert.True(world.GetPosition(marcher).X > Fix64.FromInt(37), "the marcher goes on after the fight");
        Assert.False(world.IsMarching(marcher));
    }

    [Fact]
    public void A_unit_standing_its_ground_does_not_chase_and_an_aggressive_one_does()
    {
        SimWorld world = OpenWorld();
        int stander = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 10), Fix64.FromInt(3), Rifle);
        int chaser = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(10, 30), Fix64.FromInt(3), Rifle);
        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 10), Fix64.Zero, new UnitStats(30, 0, Fix64.One, Fix64.FromInt(2), 20));
        world.SpawnUnit(2, Soldier, NavGrid.CellCenter(16, 30), Fix64.Zero, new UnitStats(30, 0, Fix64.One, Fix64.FromInt(2), 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetStance, new[] { stander }, FixVector2.Zero, (int)UnitStance.StandGround));
        FixVector2 start = world.GetPosition(stander);
        Run(world, 10 * SimWorld.TicksPerSecond);

        Assert.Equal(UnitStance.StandGround, world.GetStance(stander));
        Assert.Equal(start, world.GetPosition(stander));
        Assert.True(world.GetPosition(chaser).X > Fix64.FromInt(12));
    }

    [Fact]
    public void Change_mode_turns_a_machine_gun_team_into_its_dug_in_form_and_back()
    {
        SimWorld world = OpenWorld();
        world.DefineUnitType(new UnitType(MachineGun, new UnitStats(80, 4, Fix64.FromInt(4), Fix64.FromInt(8), 20), Fix64.FromInt(2), 0, 0, 0, 0, 0, 0, 0, 1));
        world.DefineUnitType(new UnitType(Entrenched, new UnitStats(160, 9, Fix64.FromInt(6), Fix64.FromInt(9), 10), Fix64.Zero, 0, 0, 0, 0, 0, 0, 0, 1));
        world.DefineModeChange(MachineGun, Entrenched);
        world.DefineModeChange(Entrenched, MachineGun);
        int team = world.SpawnUnit(1, MachineGun, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), new UnitStats(80, 4, Fix64.FromInt(4), Fix64.FromInt(8), 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.ChangeMode, new[] { team }, FixVector2.Zero));
        world.Step();

        Assert.Equal(Entrenched, world.GetTypeId(team));
        Assert.Equal(160, world.GetMaxHitPoints(team));
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { team }, NavGrid.CellCenter(20, 10)));
        Run(world, 60);
        Assert.Equal(NavGrid.CellCenter(10, 10), world.GetPosition(team));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.ChangeMode, new[] { team }, FixVector2.Zero));
        world.Step();
        Assert.Equal(MachineGun, world.GetTypeId(team));
    }

    [Fact]
    public void Digging_in_takes_time_and_gives_cover_from_shots()
    {
        SimWorld world = OpenWorld();
        var walking = new UnitStats(80, 4, Fix64.FromInt(4), Fix64.FromInt(8), 20);
        world.DefineUnitType(new UnitType(MachineGun, walking, Fix64.FromInt(2), 0, 0, 0, 0, 0, 0, 0, 1));
        world.DefineUnitType(new UnitType(Entrenched, new UnitStats(80, 9, Fix64.FromInt(6), Fix64.FromInt(9), 10), Fix64.Zero, 0, 0, 0, 0, 0, 0, 0, 1));
        world.DefineModeChange(MachineGun, Entrenched, 5 * SimWorld.TicksPerSecond);
        world.DefineModeChange(Entrenched, MachineGun, 5 * SimWorld.TicksPerSecond);
        world.DefineCover(Entrenched, 25);
        int team = world.SpawnUnit(1, MachineGun, NavGrid.CellCenter(10, 10), Fix64.FromInt(2), walking);
        int moved = world.SpawnUnit(1, MachineGun, NavGrid.CellCenter(10, 14), Fix64.FromInt(2), walking);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.ChangeMode, new[] { team, moved }, FixVector2.Zero));
        Run(world, 2 * SimWorld.TicksPerSecond);

        Assert.True(world.IsChangingMode(team));
        Assert.Equal(MachineGun, world.GetTypeId(team));
        Assert.InRange(world.GetModeChangePermille(team), 300, 500);

        // A new order calls the change off.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { moved }, NavGrid.CellCenter(14, 14)));
        Run(world, 4 * SimWorld.TicksPerSecond);
        Assert.Equal(Entrenched, world.GetTypeId(team));
        Assert.False(world.IsChangingMode(team));
        Assert.Equal(MachineGun, world.GetTypeId(moved));
        Assert.Equal(25, world.GetCoverPercent(team));
        Assert.Equal(0, world.GetCoverPercent(moved));
    }
}
