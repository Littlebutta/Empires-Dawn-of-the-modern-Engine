using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>The checksum's parts say which part of two games differs; the whole stays the same value.</summary>
public class ChecksumPartTests
{
    private const int Citizen = 833;

    [Fact]
    public void The_whole_checksum_is_the_same_with_or_without_its_parts()
    {
        SimWorld world = World(out _);
        var parts = new ulong[SimWorld.ChecksumPartNames.Count];
        Assert.Equal(world.ComputeChecksum(), world.ComputeChecksum(parts));
        Assert.DoesNotContain(0UL, parts);
    }

    [Fact]
    public void Only_the_part_that_changed_differs()
    {
        SimWorld world = World(out _);
        SimWorld other = World(out _);
        Assert.Equal(Parts(world), Parts(other));

        other.AddToStockpile(2, ResourceKind.Gold, 1);
        Assert.Equal(new[] { "stockpiles" }, Differing(Parts(world), Parts(other)));
    }

    [Fact]
    public void A_unit_that_walked_elsewhere_shows_in_the_units_parts_only()
    {
        SimWorld world = World(out int walker);
        SimWorld other = World(out int otherWalker);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { walker }, NavGrid.CellCenter(20, 20)));
        other.Enqueue(new PlayerCommand(other.Tick, 1, CommandType.Move, new[] { otherWalker }, NavGrid.CellCenter(4, 20)));
        for (int i = 0; i < 10; i++)
        {
            world.Step();
            other.Step();
        }

        string[] differing = Differing(Parts(world), Parts(other));
        Assert.Contains("units: places and facing", differing);
        Assert.All(differing, name => Assert.StartsWith("units: ", name));
    }

    [Fact]
    public void Each_unit_has_a_hash_of_its_own()
    {
        SimWorld world = World(out int walker);
        SimWorld other = World(out int otherWalker);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Move, new[] { walker }, NavGrid.CellCenter(20, 20)));
        other.Enqueue(new PlayerCommand(other.Tick, 1, CommandType.Move, new[] { otherWalker }, NavGrid.CellCenter(4, 20)));
        for (int i = 0; i < 10; i++)
        {
            world.Step();
            other.Step();
        }

        var units = new ulong[world.UnitCount];
        var otherUnits = new ulong[other.UnitCount];
        Assert.Equal(world.ComputeChecksum(), world.ComputeChecksum(new ulong[SimWorld.ChecksumPartNames.Count], units));
        other.ComputeChecksum(new ulong[SimWorld.ChecksumPartNames.Count], otherUnits);
        Assert.NotEqual(units[walker], otherUnits[otherWalker]);
        Assert.Equal(units[1 - walker], otherUnits[1 - otherWalker]);
        Assert.Throws<ArgumentException>(() => world.ComputeChecksum(new ulong[SimWorld.ChecksumPartNames.Count], new ulong[1]));
    }

    [Fact]
    public void Which_player_gave_up_counts_not_only_how_many()
    {
        // Two computers that each dropped the other's player out of the match: the same number
        // of players out on each, but not the same game.
        SimWorld world = World(out _);
        SimWorld other = World(out _);
        world.Enqueue(new PlayerCommand(world.Tick, 1, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero));
        other.Enqueue(new PlayerCommand(other.Tick, 2, CommandType.Resign, Array.Empty<int>(), FixVector2.Zero));
        world.Step();
        other.Step();
        Assert.True(world.HasResigned(1) && other.HasResigned(2));
        Assert.NotEqual(world.ComputeChecksum(), other.ComputeChecksum());
        Assert.Contains("cheats, teams and rules", Differing(Parts(world), Parts(other)));
    }

    private static string[] Differing(ulong[] first, ulong[] second) =>
        Enumerable.Range(0, first.Length).Where(i => first[i] != second[i]).Select(i => SimWorld.ChecksumPartNames[i]).ToArray();

    private static ulong[] Parts(SimWorld world)
    {
        var parts = new ulong[SimWorld.ChecksumPartNames.Count];
        world.ComputeChecksum(parts);
        return parts;
    }

    private static SimWorld World(out int walker)
    {
        var walkable = new bool[32 * 32];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(32, 32, walkable));
        walker = world.SpawnUnit(1, Citizen, NavGrid.CellCenter(4, 4), Fix64.FromInt(3));
        world.SpawnUnit(2, Citizen, NavGrid.CellCenter(28, 28), Fix64.FromInt(3));
        return world;
    }
}
