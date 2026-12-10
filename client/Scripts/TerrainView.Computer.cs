using System;
using System.Collections.Generic;
using Godot;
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

    /// <summary>The most citizens a computer player ever keeps, whatever its needs.</summary>
    private const int ComputerCitizenLimit = 80;

    /// <summary>How many soldiers a computer player gathers before it marches on the nearest enemy.</summary>
    private const int ComputerArmySize = 8;

    /// <summary>
    /// What a computer player builds, in order, by words in the building's name, with how many of each it wants.
    /// The first entry its citizens can build and it does not have enough of is started next.
    /// </summary>
    private static readonly (string Name, int Count)[] ComputerBuildOrder =
    {
        ("House", 1),
        ("Barracks", 1),
        ("Granary", 1),
        ("House", 2),
        ("Stable", 1),
        ("House", 3),
        ("Archery", 1),
        ("Siege", 1),
        ("House", 5),
        ("Barracks", 2),
    };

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

        ComputerBuild(player, idle.Count > 0 ? idle : null);
        ComputerArmy(player);

        bool advancing = _world.IsAdvancing(player);
        int wanted = WantedCitizens(player, advancing);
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
                List<Research> open = researches.FindAll(item => item.FromEpoch == _world.GetEpoch(player) && item.Effect is null
                    && (item.Becomes is null || PlayerNations is null || !PlayerNations.TryGetValue(player, out Nation? own) || item.Becomes.Side == own.Side));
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

            if (_researchAt.TryGetValue(type, out List<Research>? technologies))
            {
                // Economy technologies, when there is enough to spare for twice their price.
                Research? tech = technologies.Find(item => item.FromEpoch == _world.GetEpoch(player)
                    && item.Effect is { Kind: ResearchEffectKind.GatherRate or ResearchEffectKind.IncomeRate }
                    && !_world.HasResearched(player, item.Id) && !_world.IsResearching(player, item.Id)
                    && CanPay(player, item.Cost with { Wood = item.Cost.Wood * 2, Stone = item.Cost.Stone * 2, Food = item.Cost.Food * 2, Gold = item.Cost.Gold * 2 }));
                if (tech is not null)
                {
                    _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { id }, FixVector2.Zero, tech.Id));
                    continue;
                }
            }

            if (!_makes.TryGetValue(type, out List<Production>? makes))
            {
                continue;
            }

            Production? citizen = makes.Find(item => citizenTypes.Contains(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId));
            if (citizen is not null)
            {
                if (citizens < wanted && CanPay(player, citizen.Cost))
                {
                    _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, citizen.TypeId));
                    citizens++;
                }

                continue;
            }

            // A military building: train the dearest soldier it can pay for while keeping enough for the next advance.
            Production? soldier = null;
            foreach (Production item in makes)
            {
                if (_world.IsTypeAvailable(player, item.TypeId) && CanPay(player, item.Cost)
                    && (soldier is null || Total(item.Cost) > Total(soldier.Cost)))
                {
                    soldier = item;
                }
            }

            if (soldier is not null)
            {
                _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, soldier.TypeId));
            }
        }
    }

    /// <summary>
    /// How many citizens a computer player wants now. It starts from enough hands to keep every resource
    /// worked (12), then adds what its spending needs: 4 for each building that trains soldiers, 1 for
    /// every 2 soldiers it keeps, 6 while it saves up for the next age, and 3 for each resource it is
    /// nearly out of. It never wants more than there are resources left to work, nor more than 80.
    /// </summary>
    private int WantedCitizens(int player, bool advancing)
    {
        if (_world is null)
        {
            return 0;
        }

        int wanted = 12;
        int soldiers = 0;
        bool canAdvance = false;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            if (_playUnits[id].Building)
            {
                if (_world.IsUnderConstruction(id))
                {
                    continue;
                }

                if (_makes.TryGetValue(type, out List<Production>? makes) && makes.Count > 0
                    && !makes.Exists(item => _world.IsTypeAvailable(player, item.TypeId) && IsCitizenType(item.TypeId)))
                {
                    wanted += 4;
                }

                if (_researchAt.TryGetValue(type, out List<Research>? researches)
                    && researches.Exists(item => item.FromEpoch == _world.GetEpoch(player) && item.Effect is null))
                {
                    canAdvance = true;
                }
            }
            else if (!_world.IsGatherer(id))
            {
                soldiers++;
            }
        }

        wanted += soldiers / 2;
        if (canAdvance || advancing)
        {
            wanted += 6;
        }

        foreach ((ResourceKind kind, _) in ComputerWants)
        {
            if (_world.GetStockpile(player, kind) < 200)
            {
                wanted += 3;
            }
        }

        int nodesLeft = 0;
        for (int node = 0; node < _world.ResourceNodeCount; node++)
        {
            nodesLeft += _world.GetNodeAmount(node) > 0 ? 1 : 0;
        }

        return Math.Min(Math.Min(wanted, ComputerCitizenLimit), Math.Max(4, nodesLeft * 2));
    }

    /// <summary>True for the citizen types of any nation (they gather).</summary>
    private bool IsCitizenType(int typeId) => _resolveScenery?.Invoke(typeId) is { FamilyId: CitizenFamily };

    private static int Total(TrainCost cost) => cost.Wood + cost.Stone + cost.Food + cost.Gold;

    /// <summary>Starts the next building of the build order when nothing of the player's is being built.</summary>
    private void ComputerBuild(int player, List<int>? idle)
    {
        if (_world is null)
        {
            return;
        }

        var have = new Dictionary<int, int>();
        Vector2 home = Vector2.Zero;
        bool homeFound = false;
        List<Production>? can = null;
        var builders = new List<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            if (_playUnits[id].Building)
            {
                if (_world.IsUnderConstruction(id))
                {
                    return;
                }

                have[type] = have.GetValueOrDefault(type) + 1;
                if (!homeFound)
                {
                    home = _playUnits[id].Current;
                    homeFound = true;
                }
            }
            else if (_makes.TryGetValue(type, out List<Production>? makes) && makes.Count > 0)
            {
                can = makes;
                if (_world.IsConstructing(id))
                {
                    return;
                }

                if (builders.Count < 2 && (idle is null || idle.Contains(id) || builders.Count == 0))
                {
                    builders.Add(id);
                }
            }
        }

        if (can is null || builders.Count == 0 || !homeFound)
        {
            return;
        }

        foreach ((string name, int count) in ComputerBuildOrder)
        {
            Production? choice = can.Find(item => item.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
                && _world.IsTypeAvailable(player, item.TypeId)
                && (item.Cost.Wood + item.Cost.Stone > 0 || name == "Granary"));
            if (choice is null || have.GetValueOrDefault(choice.TypeId) >= count)
            {
                continue;
            }

            if (!CanPay(player, choice.Cost))
            {
                return;
            }

            // Rings around the first building, starting at a different turn for each building already standing.
            int standing = 0;
            foreach (int n in have.Values)
            {
                standing += n;
            }

            for (int ring = 6; ring < 18; ring += 2)
            {
                for (int step = 0; step < 12; step++)
                {
                    float angle = ((step + (standing * 5)) % 12) * Mathf.Tau / 12f;
                    var spot = new FixVector2(
                        Fix64.FromInt((int)MathF.Floor(home.X + (MathF.Cos(angle) * ring))) + Fix64.FromRatio(1, 2),
                        Fix64.FromInt((int)MathF.Floor(home.Y + (MathF.Sin(angle) * ring))) + Fix64.FromRatio(1, 2));
                    if (_world.CanPlaceBuilding(choice.TypeId, spot))
                    {
                        _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, builders.ToArray(), spot, choice.TypeId));
                        return;
                    }
                }
            }

            return;
        }
    }

    /// <summary>Sends the player's idle soldiers at the nearest enemy once there are enough of them.</summary>
    private void ComputerArmy(int player)
    {
        if (_world is null)
        {
            return;
        }

        var idle = new List<int>();
        int army = 0;
        Vector2 centre = Vector2.Zero;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player || _playUnits[id].Building || _world.IsGatherer(id))
            {
                continue;
            }

            army++;
            centre += _playUnits[id].Current;
            if (_world.GetTarget(id) < 0 && !_world.IsMoving(id))
            {
                idle.Add(id);
            }
        }

        if (army < ComputerArmySize || idle.Count == 0)
        {
            return;
        }

        centre /= army;
        int target = -1;
        float best = float.MaxValue;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int owner = _world.IsAlive(id) ? _world.GetOwner(id) : SimWorld.NeutralPlayer;
            if (owner == SimWorld.NeutralPlayer || owner == player)
            {
                continue;
            }

            float distance = _playUnits[id].Current.DistanceSquaredTo(centre);
            if (distance < best)
            {
                best = distance;
                target = id;
            }
        }

        if (target >= 0)
        {
            _world.Enqueue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, idle.ToArray(), FixVector2.Zero, target));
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
            if (_world.GetNodeKind(node) != kind || !_world.MayGather(unitId, node))
            {
                continue;
            }

            FixVector2 at = _world.GetNodePosition(node);
            Fix64 dx = at.X - from.X;
            Fix64 dy = at.Y - from.Y;
            Fix64 distance = (dx * dx) + (dy * dy);
            if (_world.IsFarmPlot(node))
            {
                // A free plot of its own is worth walking further for than a bush.
                distance /= Fix64.FromInt(16);
            }

            if (nearest < 0 || distance < best)
            {
                nearest = node;
                best = distance;
            }
        }

        return nearest;
    }
}
