using System;
using System.Linq;
using OpenEDMW.Sim;
using Xunit;

namespace OpenEDMW.Sim.Tests;

/// <summary>Time in the air of arcing shots, from Empires_DMW.exe 0x729afe, 0x72993d and 0x6e0aa2.</summary>
public sealed class ShotFlightTests
{
    private const int Archer = 1;
    private const int Dummy = 2;

    private static (SimWorld World, int Archer) Open(int targetColumn)
    {
        var walkable = new bool[40 * 40];
        Array.Fill(walkable, true);
        var world = new SimWorld(new NavGrid(40, 40, walkable));
        // An arrow: table +152 = 3 (dbobjects 98 "PROJ - Arrow").
        world.DefineArcingShot(Archer, Fix64.FromInt(3));
        int archer = world.SpawnUnit(1, Archer, NavGrid.CellCenter(10, 10), Fix64.Zero, new UnitStats(100, 10, Fix64.FromInt(8), Fix64.FromInt(10), 20, 0, Fix64.FromInt(1), 98));
        int target = world.SpawnUnit(2, Dummy, NavGrid.CellCenter(targetColumn, 10), Fix64.Zero, new UnitStats(1000, 0, Fix64.Zero, Fix64.FromInt(1), 20));
        world.Enqueue(new PlayerCommand(0, 1, CommandType.Attack, new[] { archer }, FixVector2.Zero, target));
        return (world, archer);
    }

    private static int FirstFlight(int targetColumn, bool rocket = false)
    {
        (SimWorld world, _) = Open(targetColumn);
        if (rocket)
        {
            // A Katyusha rocket: table speed 2.5, acceleration 25 (dbobjects 1373).
            world.DefineRocketShot(Archer, Fix64.FromRatio(5, 2), Fix64.FromInt(25));
        }

        for (int tick = 0; tick < 60; tick++)
        {
            world.Step();
            if (world.Projectiles.Count > 0)
            {
                Projectile shot = world.Projectiles.First();
                return shot.ArriveTick - shot.LaunchTick;
            }
        }

        throw new InvalidOperationException("no shot");
    }

    [Fact]
    public void An_arrow_at_full_reach_flies_at_45_degrees_and_a_close_one_flies_low_and_fast()
    {
        // v = sqrt(3 x 8) = 4.90 tiles/s. At 8 tiles the angle is 45 degrees: 8 / (4.90 x 0.707) = 2.31 s.
        int far = FirstFlight(18);
        // At 4 tiles the low angle is 15 degrees: 4 / (4.90 x 0.966) = 0.85 s.
        int near = FirstFlight(14);
        Assert.Equal((int)Math.Floor(2.3094 * SimWorld.TicksPerSecond) + 1, far);
        Assert.Equal((int)Math.Floor(0.8453 * SimWorld.TicksPerSecond) + 1, near);
    }

    [Fact]
    public void A_rocket_leaves_at_rest_and_speeds_up_to_its_table_speed()
    {
        // 2.5 tiles/s reached after 0.1 s and 0.125 tiles; the other 7.875 tiles take 3.15 s: 3.25 s.
        Assert.InRange(FirstFlight(18, rocket: true), (int)(3.25 * SimWorld.TicksPerSecond), (int)(3.25 * SimWorld.TicksPerSecond) + 1);
    }
}
