using System;
using System.Collections.Generic;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The computer players' economy: they keep their citizens working on what they are shortest of, train more
/// citizens and advance to the next epoch when they can pay for it. They only read the simulation and give
/// the same orders a person could give, so the simulation stays the judge of what is allowed.
/// </summary>
public partial class TerrainView
{
    /// <summary>How often each computer player thinks, in simulation ticks (two seconds).</summary>
    private const int ComputerThinkTicks = 40;

    /// <summary>How many citizens a computer player trains up to.</summary>
    private const int ComputerCitizens = 14;

    /// <summary>The resources a computer player gathers, with how much of each it likes to hold against the others.</summary>
    private static readonly (ResourceKind Kind, int Weight)[] ComputerWants =
    {
        (ResourceKind.Food, 3),
        (ResourceKind.Gold, 3),
        (ResourceKind.Wood, 2),
        (ResourceKind.Stone, 1),
    };

    /// <summary>Lets every computer player take its turn; called once after each simulation tick.</summary>
    private void RunComputerPlayers()
    {
        if (_world is null || _world.Tick % ComputerThinkTicks != 0)
        {
            return;
        }

        var players = new SortedSet<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int owner = _world.GetOwner(id);
            if (_world.IsAlive(id) && owner != SimWorld.NeutralPlayer && owner != _humanPlayer)
            {
                players.Add(owner);
            }
        }

        foreach (int player in players)
        {
            RunComputerPlayer(player);
        }
    }

    private void RunComputerPlayer(int player)
    {
        if (_world is null)
        {
            return;
        }

        // Citizens at work on each resource, so idle ones go where the fewest hands are for the need.
        var workers = new Dictionary<ResourceKind, int>();
        var idle = new List<int>();
        var citizenTypes = new HashSet<int>();
        int citizens = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player || !_world.IsGatherer(id))
            {
                continue;
            }

            citizens++;
            citizenTypes.Add(_world.GetTypeId(id));
            int node = _world.GetGatherNode(id);
            if (node >= 0)
            {
                ResourceKind kind = _world.GetNodeKind(node);
                workers[kind] = workers.GetValueOrDefault(kind) + 1;
            }
            else if (!_world.IsMoving(id) && !_world.IsConstructing(id))
            {
                idle.Add(id);
            }
        }

        foreach (int id in idle)
        {
            // The neediest resource first; when the map has none of it left in reach, the next one.
            var order = new List<(ResourceKind Kind, long Need)>();
            foreach ((ResourceKind kind, int weight) in ComputerWants)
            {
                long held = _world.GetStockpile(player, kind) + (workers.GetValueOrDefault(kind) * 150L);
                order.Add((kind, held / weight));
            }

            order.Sort((a, b) => a.Need != b.Need ? a.Need.CompareTo(b.Need) : a.Kind.CompareTo(b.Kind));
            foreach ((ResourceKind kind, _) in order)
            {
                int node = NearestNodeOfKind(id, kind);
                if (node >= 0)
                {
                    _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Gather, new[] { id }, FixVector2.Zero, node));
                    workers[kind] = workers.GetValueOrDefault(kind) + 1;
                    break;
                }
            }
        }

        bool advancing = _world.IsAdvancing(player);
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player
                || _world.IsUnderConstruction(id) || _world.GetTrainQueueLength(id) > 0)
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            if (!advancing && _researchAt.TryGetValue(type, out List<Research>? researches))
            {
                // With several ways forward (the modern nations), each computer player keeps to one by its number.
                List<Research> open = researches.FindAll(item => item.FromEpoch == _world.GetEpoch(player));
                if (open.Count > 0)
                {
                    Research pick = open[player % open.Count];
                    if (CanPay(player, pick.Cost))
                    {
                        _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { id }, FixVector2.Zero, pick.Id));
                        advancing = true;
                        continue;
                    }
                }
            }

            if (citizens < ComputerCitizens && _makes.TryGetValue(type, out List<Production>? makes))
            {
                Production? citizen = makes.Find(item => citizenTypes.Contains(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId));
                if (citizen is not null && CanPay(player, citizen.Cost))
                {
                    _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, citizen.TypeId));
                    citizens++;
                }
            }
        }
    }

    private bool CanPay(int player, TrainCost cost) =>
        _world is not null
        && _world.GetStockpile(player, ResourceKind.Wood) >= cost.Wood
        && _world.GetStockpile(player, ResourceKind.Stone) >= cost.Stone
        && _world.GetStockpile(player, ResourceKind.Food) >= cost.Food
        && _world.GetStockpile(player, ResourceKind.Gold) >= cost.Gold;

    /// <summary>The nearest resource of one kind that still holds something, or -1. Ties go to the lower number.</summary>
    private int NearestNodeOfKind(int unitId, ResourceKind kind)
    {
        if (_world is null)
        {
            return -1;
        }

        FixVector2 from = _world.GetPosition(unitId);
        int nearest = -1;
        Fix64 best = Fix64.Zero;
        for (int node = 0; node < _world.ResourceNodeCount; node++)
        {
            if (_world.GetNodeAmount(node) <= 0 || _world.GetNodeKind(node) != kind)
            {
                continue;
            }

            FixVector2 at = _world.GetNodePosition(node);
            Fix64 dx = at.X - from.X;
            Fix64 dy = at.Y - from.Y;
            Fix64 distance = (dx * dx) + (dy * dy);
            if (nearest < 0 || distance < best)
            {
                nearest = node;
                best = distance;
            }
        }

        return nearest;
    }
}
