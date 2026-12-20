using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Some computer players fortify: towers beside the buildings that train their army and an arc
/// of wall in front of their town, facing the middle of the map, with an opening to go out by.
/// The Turtle always does; the other styles sometimes, by the player and where its town stands,
/// so it is a habit of some opponents and not a rule for all (Devin: "have this be a behavior
/// that is sometimes exhibited").
/// </summary>
public partial class TerrainView
{
    /// <summary>How far from the town's first building the wall arc runs, in tiles.</summary>
    private const int ComputerWallRadius = 13;

    /// <summary>The most wall sections a computer player has paid for and not finished.</summary>
    private const int WallSectionsAtOnce = 6;

    /// <summary>Half the arc the wall covers, in degrees, round the line to the middle of the map.</summary>
    private const float ComputerWallHalfArc = 65f;

    /// <summary>Half the opening left in the middle of the arc, in degrees.</summary>
    private const float ComputerWallGateHalfArc = 9f;

    /// <summary>The computer players that have laid their wall this match.</summary>
    private readonly HashSet<int> _computerWalled = new();

    /// <summary>The tick of the last wall thought; a smaller tick means a new match.</summary>
    private int _computerWallTick;

    /// <summary>Whether a computer player fortifies its base: always as a Turtle, else about two in five.</summary>
    private bool Fortifies(int player, Vector2 home)
    {
        if (StyleOf(player) == ComputerStyle.Turtle)
        {
            return true;
        }

        int mix = ((int)home.X * 31) + ((int)home.Y * 17) + (player * 7);
        return ((mix % 5) + 5) % 5 < 2;
    }

    /// <summary>Adds the fortifications to a fortifying computer player's build order, once its army can be trained.</summary>
    private void AddFortifications(int player, Vector2 home, List<(string Name, int Count)> plan)
    {
        if (!Fortifies(player, home))
        {
            return;
        }

        if (StyleOf(player) == ComputerStyle.Turtle)
        {
            int towers = plan.FindIndex(entry => entry is ("Tower", 3));
            plan.Insert(towers >= 0 ? towers + 1 : plan.Count, ("Wall", 1));
            return;
        }

        // After the first two buildings that train soldiers.
        int trainers = 0;
        int after = plan.Count;
        for (int i = 0; i < plan.Count; i++)
        {
            if (plan[i].Name is "Barracks" or "Stable" or "Archery" && ++trainers == 2)
            {
                after = i + 1;
                break;
            }
        }

        plan.Insert(Math.Min(after, plan.Count), ("Tower", 2));
        plan.Insert(Math.Min(after + 1, plan.Count), ("Wall", 1));
    }

    /// <summary>A building of the player that trains its army (where towers go), or the town's first building.</summary>
    private Vector2 ProductionSpot(int player, Vector2 home, int towersStanding)
    {
        var trainers = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world!.IsAlive(id) && _world.GetOwner(id) == player && !_world.IsUnderConstruction(id)
                && _typeNames.TryGetValue(_world.GetTypeId(id), out string? name)
                && (name.Contains("Barracks", StringComparison.OrdinalIgnoreCase) || name.Contains("Stable", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Archery", StringComparison.OrdinalIgnoreCase) || name.Contains("War Camp", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Tank Factory", StringComparison.OrdinalIgnoreCase)))
            {
                trainers.Add(_playUnits[id].Current);
            }
        }

        // Each new tower by the next building in turn.
        return trainers.Count == 0 ? home : trainers[towersStanding % trainers.Count];
    }

    /// <summary>
    /// Lays the wall arc of a fortifying computer player. True when the turn is used up (orders
    /// given, or saving up for the stone); false when there is nothing to do and the plan goes on.
    /// </summary>
    private bool ComputerWall(int player, Vector2 home, List<Production> can, List<int> builders)
    {
        if (_world is null)
        {
            return false;
        }

        if (_world.Tick < _computerWallTick)
        {
            _computerWalled.Clear();
            _computerWallStarted.Clear();
        }

        _computerWallTick = _world.Tick;
        if (_computerWalled.Contains(player))
        {
            return false;
        }

        Production? wall = can.Find(item => item.IsWall && _world.IsTypeAvailable(player, item.TypeId));
        if (wall is null)
        {
            _computerWalled.Add(player);
            return false;
        }

        // Faces the middle of the map, where enemies come from on most maps.
        float middle = _world.Grid.Width / 2f;
        Vector2 toward = new Vector2(middle, middle) - home;
        float facing = toward.LengthSquared() < 4f ? 0f : MathF.Atan2(toward.Y, toward.X);
        var cells = new List<Vector2I>();
        var seen = new HashSet<Vector2I>();
        float step = 0.5f / ComputerWallRadius;
        for (float off = -Mathf.DegToRad(ComputerWallHalfArc); off <= Mathf.DegToRad(ComputerWallHalfArc); off += step)
        {
            if (MathF.Abs(off) < Mathf.DegToRad(ComputerWallGateHalfArc))
            {
                continue;
            }

            float angle = facing + off;
            var cell = new Vector2I((int)MathF.Floor(home.X + (MathF.Cos(angle) * ComputerWallRadius)), (int)MathF.Floor(home.Y + (MathF.Sin(angle) * ComputerWallRadius)));
            if (seen.Add(cell))
            {
                cells.Add(cell);
            }
        }

        var free = new List<FixVector2>();
        foreach (Vector2I cell in cells)
        {
            FixVector2 spot = _world.SnapBuildingPosition(wall.TypeId, new FixVector2(Fix64.FromFloatData(cell.X + 0.5f), Fix64.FromFloatData(cell.Y + 0.5f)));
            if (_world.CanPlaceBuilding(wall.TypeId, spot))
            {
                free.Add(spot);
            }
        }

        if (free.Count == 0 || (free.Count < cells.Count / 3 && !_computerWallStarted.Contains(player)))
        {
            // Finished, or too much in the way (water, cliffs, forest) to start one here.
            _computerWalled.Add(player);
            return false;
        }

        // Not while sections already paid for stand unfinished: a Turtle had 21 sections at
        // 10% after 26 minutes, its stone spent on them.
        int unfinished = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == player
                && _world.IsUnderConstruction(id) && _world.IsWallType(_world.GetTypeId(id)))
            {
                unfinished++;
            }
        }

        if (unfinished >= WallSectionsAtOnce)
        {
            return false;
        }

        // As many sections as the stockpile pays for; the rest on a later turn. A wall that cannot
        // be paid for yet does not hold up the rest of the plan.
        int afford = free.Count;
        afford = Math.Min(afford, Affordable(player, ResourceKind.Wood, wall.Cost.Wood));
        afford = Math.Min(afford, Affordable(player, ResourceKind.Stone, wall.Cost.Stone));
        afford = Math.Min(afford, Affordable(player, ResourceKind.Food, wall.Cost.Food));
        afford = Math.Min(afford, Affordable(player, ResourceKind.Gold, wall.Cost.Gold));
        afford = Math.Min(afford, WallSectionsAtOnce - unfinished);
        if (afford < Math.Min(WallSectionsAtOnce - unfinished, free.Count))
        {
            return false;
        }

        _computerWallStarted.Add(player);
        int[] hands = builders.ToArray();
        // Nearest the opening first, so the wall grows out from both sides of it.
        free.Sort((a, b) => GateDistance(a).CompareTo(GateDistance(b)));
        for (int n = afford - 1; n >= 0; n--)
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, hands, free[n], wall.TypeId));
        }

        return true;

        float GateDistance(FixVector2 spot)
        {
            float angle = MathF.Atan2(spot.Y.ToFloat() - home.Y, spot.X.ToFloat() - home.X) - facing;
            return MathF.Abs(Mathf.Wrap(angle, -MathF.PI, MathF.PI));
        }
    }

    /// <summary>The players whose wall is under way (it is finished even where little room is left).</summary>
    private readonly HashSet<int> _computerWallStarted = new();

    /// <summary>How many of something costing this much a player's stock of a resource pays for.</summary>
    private int Affordable(int player, ResourceKind kind, int each) =>
        each <= 0 ? int.MaxValue : _world!.GetStockpile(player, kind) / each;

    /// <summary>The fortifying computer players and how far their walls got, for the automated checks.</summary>
    public string FortifySummary()
    {
        if (_world is null)
        {
            return "Fortify: no match";
        }

        var lines = new List<string>();
        var players = new SortedDictionary<int, (int Towers, int Walls)>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world.IsAlive(id) || !_typeNames.TryGetValue(_world.GetTypeId(id), out string? name))
            {
                continue;
            }

            int owner = _world.GetOwner(id);
            (int towers, int walls) = players.GetValueOrDefault(owner);
            if (name.Contains("Wall", StringComparison.OrdinalIgnoreCase))
            {
                walls++;
            }
            else if (name.Contains("Tower", StringComparison.OrdinalIgnoreCase))
            {
                towers++;
            }

            players[owner] = (towers, walls);
        }

        foreach ((int player, (int towers, int walls)) in players)
        {
            lines.Add($"player {player} ({StyleOf(player)}): {towers} towers, {walls} wall sections");
        }

        return "Fortify: " + string.Join("; ", lines);
    }
}
