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

    private const int Hall = 100;
    private const int Healer = 8;

    /// <summary>A world with a hall for each of two players, and soldiers and healers to train there.</summary>
    private static (SimWorld World, int First, int Second) TrainingWorld()
    {
        SimWorld world = OpenWorld(40);
        var hallStats = new UnitStats(500, 0, Fix64.Zero, Fix64.Zero, 1);
        int first = world.SpawnUnit(1, Hall, NavGrid.CellCenter(5, 5), Fix64.Zero, hallStats);
        int second = world.SpawnUnit(2, Hall, NavGrid.CellCenter(30, 30), Fix64.Zero, hallStats);
        world.DefineUnitType(new UnitType(Soldier, Rifle, Fix64.FromInt(3), 0, 0, Hall, 0, 0, 10, 0, 5));
        world.DefineUnitType(new UnitType(Healer, Rifle, Fix64.FromInt(3), 0, 0, Hall, 0, 0, 10, 0, 5));
        world.AddToStockpile(1, ResourceKind.Food, 500);
        world.AddToStockpile(2, ResourceKind.Food, 500);
        return (world, first, second);
    }

    /// <summary>Trains one unit of a type at a hall and returns it.</summary>
    private static int TrainOne(SimWorld world, int hall, int typeId)
    {
        int before = world.UnitCount;
        world.Enqueue(new PlayerCommand(world.Tick, world.GetOwner(hall), CommandType.Train, new[] { hall }, FixVector2.Zero, typeId));
        for (int tick = 0; tick < 40 && world.UnitCount == before; tick++)
        {
            world.Step();
        }

        Assert.Equal(before + 1, world.UnitCount);
        return world.UnitCount - 1;
    }

    [Fact]
    public void New_soldiers_start_in_their_players_default_behaviour()
    {
        (SimWorld world, int hall, int computerHall) = TrainingWorld();
        world.DefineTakesDefaultStance(Soldier);
        world.DefineDefaultStance(Soldier, UnitStance.StandGround);
        world.DefineDefaultStance(Healer, UnitStance.StandGround);

        // Before the player's setting arrives, a soldier starts in its type's own behaviour.
        int early = TrainOne(world, hall, Soldier);
        Assert.Equal(UnitStance.StandGround, world.GetStance(early));
        Assert.Null(world.GetDefaultStance(1));

        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.SetDefaultStance, Array.Empty<int>(), FixVector2.Zero, (int)UnitStance.Scout));
        world.Step();
        Assert.Equal(UnitStance.Scout, world.GetDefaultStance(1));
        int soldier = TrainOne(world, hall, Soldier);
        Assert.Equal(UnitStance.Scout, world.GetStance(soldier));
        Assert.Equal(UnitStance.StandGround, world.GetStance(early));

        // Aggressive overrides a type that stands its ground, as in the original.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.SetDefaultStance, Array.Empty<int>(), FixVector2.Zero, (int)UnitStance.Aggressive));
        world.Step();
        Assert.Equal(UnitStance.Aggressive, world.GetStance(TrainOne(world, hall, Soldier)));

        // A type outside the rule (citizens, priests, transports) keeps its own.
        Assert.Equal(UnitStance.StandGround, world.GetStance(TrainOne(world, hall, Healer)));

        // A player who sent no setting (a computer) keeps the type's own.
        Assert.Equal(UnitStance.StandGround, world.GetStance(TrainOne(world, computerHall, Soldier)));

        // The list holds four behaviours; No Fight No Flee is not one of them.
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.SetDefaultStance, Array.Empty<int>(), FixVector2.Zero, (int)UnitStance.Passive));
        world.Step();
        Assert.Equal(UnitStance.Aggressive, world.GetDefaultStance(1));
    }

    [Fact]
    public void A_guard_sent_somewhere_guards_the_place_it_stops_at()
    {
        SimWorld world = OpenWorld();
        int guard = world.SpawnUnit(1, Soldier, NavGrid.CellCenter(5, 5), Fix64.FromInt(3), Rifle);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetStance, new[] { guard }, FixVector2.Zero, (int)UnitStance.Guard));
        world.Step();
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { guard }, NavGrid.CellCenter(25, 5)));
        Run(world, 20 * SimWorld.TicksPerSecond);
        Assert.Equal(25, world.GetPosition(guard).X.FloorToInt());

        // It stays at its new post instead of walking back to where it was told to guard.
        Run(world, 10 * SimWorld.TicksPerSecond);
        Assert.Equal(25, world.GetPosition(guard).X.FloorToInt());
        Assert.Equal(UnitStance.Guard, world.GetStance(guard));
    }

    [Fact]
    public void A_new_guard_guards_its_rally_point()
    {
        (SimWorld world, int hall, _) = TrainingWorld();
        world.DefineTakesDefaultStance(Soldier);
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetDefaultStance, Array.Empty<int>(), FixVector2.Zero, (int)UnitStance.Guard));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.SetRally, new[] { hall }, NavGrid.CellCenter(20, 5)));
        world.Step();
        int soldier = TrainOne(world, hall, Soldier);
        Assert.Equal(UnitStance.Guard, world.GetStance(soldier));
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(20, world.GetPosition(soldier).X.FloorToInt());
        Assert.Equal(5, world.GetPosition(soldier).Y.FloorToInt());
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
