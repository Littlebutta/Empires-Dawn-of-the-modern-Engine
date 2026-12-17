using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

public class GroundTests
{
    private const int Soldier = 5;
    private const int Ranger = 749;
    private const int Commando = 1560;
    private const int Tank = 777;
    private const int Width = 30;
    private const int Height = 20;

    /// <summary>
    /// Three fields side by side: column 10 is forest and column 15 a cliff face. The units
    /// start in the middle field (columns 11 to 14).
    /// </summary>
    private static SimWorld World()
    {
        bool[] Cells(bool cliffs, bool forests)
        {
            var cells = new bool[Width * Height];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    cells[(y * Width) + x] = x == 15 ? cliffs : x != 10 || forests;
                }
            }

            return cells;
        }

        var world = new SimWorld(new NavGrid(Width, Height, Cells(false, false)));
        world.SetRoughGrid(GroundPass.Cliffs, new NavGrid(Width, Height, Cells(true, false)));
        world.SetRoughGrid(GroundPass.Forests, new NavGrid(Width, Height, Cells(false, true)));
        world.SetRoughGrid(GroundPass.Cliffs | GroundPass.Forests, new NavGrid(Width, Height, Cells(true, true)));
        world.DefineGroundPass(Ranger, GroundPass.Cliffs);
        world.DefineGroundPass(Commando, GroundPass.Cliffs | GroundPass.Forests);
        world.DefineHumanType(Soldier);
        world.DefineHumanType(Ranger);
        return world;
    }

    private static int Spawn(SimWorld world, int type, int row, int owner = 1) =>
        world.SpawnUnit(owner, type, NavGrid.CellCenter(12, row), Fix64.FromInt(2), new UnitStats(100, 0, Fix64.Zero, Fix64.FromInt(6), 10));

    private static int SendTo(SimWorld world, int unit, int column, int row)
    {
        world.Enqueue(new PlayerCommand(world.Tick, world.GetOwner(unit), CommandType.Move, new[] { unit }, NavGrid.CellCenter(column, row)));
        for (int i = 0; i < 15 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
        }

        Assert.False(world.IsMoving(unit));
        return world.GetPosition(unit).X.FloorToInt();
    }

    [Fact]
    public void A_soldier_is_stopped_by_cliff_and_forest_alike()
    {
        SimWorld world = World();
        int soldier = Spawn(world, Soldier, 4);
        Assert.Equal(GroundPass.None, world.GetGroundPass(soldier));
        Assert.Equal(14, SendTo(world, soldier, 20, 4));
        Assert.Equal(11, SendTo(world, soldier, 5, 4));
    }

    [Fact]
    public void A_Ranger_scales_the_cliff_but_goes_round_no_forest()
    {
        SimWorld world = World();
        int ranger = Spawn(world, Ranger, 6);
        Assert.Equal(GroundPass.Cliffs, world.GetGroundPass(ranger));
        Assert.Equal(20, SendTo(world, ranger, 20, 6));
        // On the cliff face itself, too.
        Assert.Equal(15, SendTo(world, ranger, 15, 6));
        Assert.Equal(11, SendTo(world, ranger, 5, 6));
    }

    [Fact]
    public void A_Commando_climbs_cliffs_and_crosses_forests()
    {
        SimWorld world = World();
        int commando = Spawn(world, Commando, 8);
        Assert.Equal(20, SendTo(world, commando, 20, 8));
        Assert.Equal(5, SendTo(world, commando, 5, 8));
        Assert.Equal(10, SendTo(world, commando, 10, 8));
    }

    [Fact]
    public void Partisans_lets_a_players_people_through_forests_but_not_its_machines_or_anyone_elses_people()
    {
        SimWorld world = World();
        world.SetCivPowers(1, CivPowers.Partisans);
        int soldier = Spawn(world, Soldier, 4);
        int tank = Spawn(world, Tank, 6);
        int ranger = Spawn(world, Ranger, 8);
        int stranger = Spawn(world, Soldier, 10, owner: 2);
        Assert.Equal(GroundPass.Forests, world.GetGroundPass(soldier));
        Assert.Equal(GroundPass.None, world.GetGroundPass(tank));
        Assert.Equal(GroundPass.Cliffs | GroundPass.Forests, world.GetGroundPass(ranger));
        Assert.Equal(GroundPass.None, world.GetGroundPass(stranger));

        Assert.Equal(5, SendTo(world, soldier, 5, 4));
        Assert.Equal(14, SendTo(world, soldier, 20, 4));
        Assert.Equal(11, SendTo(world, tank, 5, 6));
        Assert.Equal(5, SendTo(world, ranger, 5, 8));
        Assert.Equal(11, SendTo(world, stranger, 5, 10));
    }

    [Fact]
    public void A_wall_stops_a_climber_like_anyone_else()
    {
        const int Citizen = 833;
        const int House = 1485;
        SimWorld world = World();
        world.AddToStockpile(1, ResourceKind.Wood, 1000);
        world.DefineBuildingType(new BuildingType(House, 400, Fix64.FromInt(1), Fix64.FromInt(4), Citizen, 25, 0, 0, 0, 40, 1, 1, false));
        int builder = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(12, 3), Fix64.FromInt(3));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Build, new[] { builder }, NavGrid.CellCenter(13, 12), House));
        world.Step();
        Assert.False(world.Grid.IsWalkable(13, 12));

        int commando = Spawn(world, Commando, 8);
        int reached = SendTo(world, commando, 13, 12);
        FixVector2 at = world.GetPosition(commando);
        Assert.NotEqual((13, 12), (reached, at.Y.FloorToInt()));
    }
}
