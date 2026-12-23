using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players across the water: when the enemy they would march on stands on other land
/// (an island map), they get a transport at their dock, put their idle soldiers aboard, and
/// unload them by the enemy. Before, computer players on separate islands never met.
/// </summary>
public partial class TerrainView
{
    /// <summary>The longest a half-full transport waits for more soldiers before it sails (my choice).</summary>
    private const int InvasionWaitTicks = 60 * SimWorld.TicksPerSecond;

    /// <summary>How far around a building the land it stands on is looked for, in tiles.</summary>
    private const int LandSearch = 6;

    /// <summary>How far (tiles) an empty transport may lie from the waiting soldiers before it is called back to them.</summary>
    private const float ShipFetchRange = 12f;

    /// <summary>One computer player's crossing: its transport and whether it is under way.</summary>
    private sealed class Crossing
    {
        public int Transport { get; set; } = -1;

        public int Since { get; set; }

        public bool Sailing { get; set; }
    }

    private readonly Dictionary<int, Crossing> _crossings = new();

    /// <summary>The piece of land a place is on (or the nearest open ground to it), or -1.</summary>
    private int LandOf(Vector2 at)
    {
        int x = Mathf.FloorToInt(at.X);
        int y = Mathf.FloorToInt(at.Y);
        return _world!.Grid.TryFindNearestWalkable(x, y, LandSearch, out int openX, out int openY) ? _world.Grid.GetRegion(openX, openY) : -1;
    }

    /// <summary>
    /// Takes the idle soldiers in hand when where they are sent (an enemy, or land nobody has
    /// seen yet) is across the water: true when it did, false when they can walk there.
    /// </summary>
    private bool ComputerCross(int player, List<int> idle, Vector2 destination)
    {
        int here = LandOf(_playUnits[idle[0]].Current);
        int there = LandOf(destination);
        if (here < 0 || there < 0 || here == there)
        {
            return false;
        }

        if (!_crossings.TryGetValue(player, out Crossing? crossing))
        {
            crossing = new Crossing();
            _crossings[player] = crossing;
        }

        int transport = crossing.Transport;
        if (transport < 0 || !_world!.IsAlive(transport) || _world.GetOwner(transport) != player)
        {
            crossing.Transport = OwnTransport(player);
            crossing.Since = _world!.Tick;
            crossing.Sailing = false;
            if (crossing.Transport < 0)
            {
                if (!TrainTransport(player))
                {
                    // No dock yet: the next building it puts up.
                    _wantsDock.Add(player);
                }

                return true;
            }

            transport = crossing.Transport;
        }

        int aboard = _world.GetPassengers(transport).Count;
        if (crossing.Sailing)
        {
            // Back for more once everyone is ashore.
            if (aboard == 0 && !_world.IsMoving(transport))
            {
                crossing.Sailing = false;
                crossing.Since = _world.Tick;
            }

            return true;
        }

        Vector2 waiting = _playUnits[idle[0]].Current;
        if (aboard == 0 && !_world.IsMoving(transport) && MapDistance(_playUnits[transport].Current, waiting) > ShipFetchRange)
        {
            // The transport is still off the shore where it put the last band down: it comes
            // back for the next one (soldiers only walk to the shore by it, and that shore was
            // across the water, so no second band ever boarded).
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Unload, new[] { transport }, new FixVector2(Fix64.FromFloatData(waiting.X), Fix64.FromFloatData(waiting.Y))));
            crossing.Since = _world.Tick;
            return true;
        }

        int room = _world.GetTransportCapacity(transport) - aboard;
        var going = new List<int>();
        foreach (int unit in idle)
        {
            if (going.Count < room && !_world.IsShip(unit) && _world.MayRide(unit, transport))
            {
                going.Add(unit);
            }
        }

        if (aboard == 0 && going.Count < ComputerArmySize(player))
        {
            // Too few to land on their own (two stragglers back from the field): they wait for
            // the next band from home, and cross with it.
            return true;
        }

        if (going.Count > 0)
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Board, going.ToArray(), FixVector2.Zero, transport));
        }

        if (aboard > 0 && (room == 0 || _world.Tick - crossing.Since > InvasionWaitTicks))
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Unload, new[] { transport }, new FixVector2(Fix64.FromFloatData(destination.X), Fix64.FromFloatData(destination.Y))));
            crossing.Sailing = true;
            GD.Print($"Computer player {player} sails {aboard} soldiers across the water at {ClockText()}");
        }

        return true;
    }

    /// <summary>The player's first transport ship that is not busy elsewhere, or -1.</summary>
    private int OwnTransport(int player)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsAlive(id) && _world.GetOwner(id) == player && _world.IsShip(id) && !_playUnits[id].Building
                && _world.GetTransportCapacity(id) > 0 && !_world.IsUnderConstruction(id))
            {
                return id;
            }
        }

        return -1;
    }

    /// <summary>Computer players that need a dock to cross the water.</summary>
    private readonly HashSet<int> _wantsDock = new();

    /// <summary>Orders a transport ship at one of the player's docks, when it can pay; false when it has no dock that makes one.</summary>
    private bool TrainTransport(int player)
    {
        bool dock = false;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world!.IsAlive(id) || _world.GetOwner(id) != player || _world.IsUnderConstruction(id)
                || _world.GetTrainQueueLength(id) > 0 || !_makes.TryGetValue(_world.GetTypeId(id), out List<Production>? makes))
            {
                continue;
            }

            Production? ship = makes.Find(item => _world.IsTypeAvailable(player, item.TypeId)
                && _resolveScenery?.Invoke(item.TypeId) is { Capacity: > 0 } model && IsShipModel(model));
            dock |= ship is not null;
            if (ship is not null && CanPay(player, ship.Cost))
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, ship.TypeId));
                return true;
            }
        }

        return dock;
    }
    /// <summary>How near (in tiles) a known enemy ship must come before the warships go for it.</summary>
    private const float FleetReach = 40f;

    /// <summary>Whether a unit model is a warship: a ship that fights and carries nobody (not a fishing boat).</summary>
    private static bool IsWarshipModel(SceneryModel model) =>
        IsShipModel(model) && model.Attack > 0 && model.Capacity == 0 && !IsFishingBoat(model);

    /// <summary>How many warships a computer player that crosses the water keeps.</summary>
    private int WarshipsWanted(int player) => _crossings.ContainsKey(player) ? Math.Max(2, ComputerArmySize(player) / 4) : 0;

    /// <summary>The player's warships at sea (built, not aboard anything).</summary>
    private List<int> OwnWarships(int player)
    {
        var ships = new List<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && _world.IsShip(id)
                && !_world.IsStowed(id) && _world.GetAttackDamage(id) > 0 && _world.GetTransportCapacity(id) == 0
                && _resolveScenery?.Invoke(_world.GetTypeId(id)) is { } model && !IsFishingBoat(model))
            {
                ships.Add(id);
            }
        }

        return ships;
    }

    /// <summary>
    /// Sends the warships of a computer player that crosses the water: beside its transport
    /// while soldiers are on the way, after a known enemy ship that comes near, and otherwise
    /// they wait by their dock (they fight back where they stand).
    /// </summary>
    private void ComputerFleet(int player)
    {
        if (_world is null || !_crossings.TryGetValue(player, out Crossing? crossing))
        {
            return;
        }

        List<int> ships = OwnWarships(player);
        if (ships.Count == 0)
        {
            return;
        }

        var free = ships.FindAll(id => !_world.IsMoving(id) && _world.GetTarget(id) < 0);
        if (free.Count == 0)
        {
            return;
        }

        int transport = crossing.Transport;
        if (crossing.Sailing && transport >= 0 && _world.IsAlive(transport) && _world.GetOwner(transport) == player)
        {
            Vector2 at = _playUnits[transport].Current;
            var near = free.FindAll(id => MapDistance(_playUnits[id].Current, at) > 6f);
            if (near.Count > 0)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.AttackMove, near.ToArray(), new FixVector2(Fix64.FromFloatData(at.X), Fix64.FromFloatData(at.Y))));
            }

            return;
        }

        Vector2 from = _playUnits[free[0]].Current;
        int prey = -1;
        float best = FleetReach * FleetReach;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _world.IsShip(id) && !_world.IsStowed(id) && _world.GetOwner(id) != player && IsKnownEnemy(player, id))
            {
                float distance = MapDistanceSquared(_playUnits[id].Current, from);
                if (distance < best)
                {
                    best = distance;
                    prey = id;
                }
            }
        }

        if (prey >= 0)
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, free.ToArray(), FixVector2.Zero, prey));
        }
    }
}
