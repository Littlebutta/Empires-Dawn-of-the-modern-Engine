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
    /// <summary>How each computer player plays. Players get a style by their number, so every computer in a game agrees.</summary>
    public enum ComputerStyle
    {
        /// <summary>A bit of everything, as before.</summary>
        Balanced,

        /// <summary>Economy first: many citizens, ages up early, attacks late with a big army.</summary>
        Boomer,

        /// <summary>Soldiers early and often: several barracks, small cheap armies sent at once.</summary>
        Rusher,

        /// <summary>Walls itself in with towers and a fortress, defends, attacks only with a large army.</summary>
        Turtle,

        /// <summary>Horsemen: stables first, fast small groups that go for the enemy's citizens.</summary>
        Raider,
    }

    /// <summary>
    /// The computer players' difficulty, 0 (easiest) to 4 (hardest), from the lobby slider. It changes
    /// how often they think, how many citizens they keep and how big their armies grow; at no level do
    /// they get free resources or see through the fog of war (Devin, 2026-12-10).
    /// </summary>
    public int ComputerDifficulty { get; set; } = 2;

    /// <summary>Style of each computer player, when set from outside; otherwise by the player's number.</summary>
    public Dictionary<int, ComputerStyle> ComputerStyles { get; } = new();

    private static readonly int[] ThinkTicksByDifficulty = { 80, 60, 40, 30, 20 };
    private static readonly int[] CitizenLimitByDifficulty = { 24, 40, 60, 80, 100 };
    private static readonly float[] ArmyScaleByDifficulty = { 0.6f, 0.8f, 1f, 1.2f, 1.4f };

    /// <summary>How often each computer player thinks, in simulation ticks.</summary>
    private int ComputerThinkTicks => ThinkTicksByDifficulty[Math.Clamp(ComputerDifficulty, 0, 4)];

    /// <summary>The most citizens a computer player ever keeps, whatever its needs.</summary>
    private int ComputerCitizenLimit => CitizenLimitByDifficulty[Math.Clamp(ComputerDifficulty, 0, 4)];

    /// <summary>The style a computer player plays.</summary>
    public ComputerStyle StyleOf(int player) =>
        ComputerStyles.TryGetValue(player, out ComputerStyle style) ? style : (ComputerStyle)(((player * 3) + 1) % 5);

    /// <summary>How many soldiers a computer player gathers before it marches out.</summary>
    private int ComputerArmySize(int player)
    {
        int size = StyleOf(player) switch
        {
            ComputerStyle.Boomer => 14,
            ComputerStyle.Rusher => 5,
            ComputerStyle.Turtle => 16,
            ComputerStyle.Raider => 6,
            _ => 8,
        };
        return Math.Max(3, (int)MathF.Round(size * ArmyScaleByDifficulty[Math.Clamp(ComputerDifficulty, 0, 4)]));
    }

    /// <summary>
    /// Soldiers a computer player trains before saving for the next age counts: half the band it
    /// marches with, or one for every five citizens in a bigger town. With half a band alone, a
    /// Chinese town of 48 citizens kept 4 to 5 soldiers for twenty minutes while it saved age
    /// after age, and any raid would have taken it.
    /// </summary>
    private int GuardSize(int player, int citizens) => Math.Max(ComputerArmySize(player) / 2, citizens / 5);

    /// <summary>What each style builds, in order, by words in the building's name, with how many of each it wants.</summary>
    private static (string Name, int Count)[] BuildOrderOf(ComputerStyle style) => style switch
    {
        ComputerStyle.Boomer => BoomerBuildOrder,
        ComputerStyle.Rusher => RusherBuildOrder,
        ComputerStyle.Turtle => TurtleBuildOrder,
        ComputerStyle.Raider => RaiderBuildOrder,
        _ => ComputerBuildOrder,
    };

    // An Armory is in every plan because the nations' special units wait for one, and a Tank
    // Factory (which waits for a Barracks) and an Airport close each plan for the nations and ages
    // that have them (an entry nobody can build yet is passed over).
    /// <summary>What a balanced computer player builds. The first entry its citizens can build and it does not have enough of is started next.</summary>
    private static readonly (string Name, int Count)[] ComputerBuildOrder =
    {
        ("House", 1), ("Barracks", 1), ("Granary", 1), ("House", 2), ("Stable", 1), ("House", 3),
        ("Archery", 1), ("Armory", 1), ("Siege", 1), ("University", 1), ("House", 5), ("Barracks", 2), ("Tank Factory", 1), ("Airport", 1),
    };

    private static readonly (string Name, int Count)[] BoomerBuildOrder =
    {
        ("House", 1), ("Granary", 1), ("House", 2), ("Barracks", 1), ("House", 3), ("Granary", 2),
        ("Stable", 1), ("House", 4), ("University", 1), ("Archery", 1), ("Armory", 1), ("Siege", 1), ("House", 6), ("Barracks", 2), ("Stable", 2),
        ("Tank Factory", 1), ("Airport", 1),
    };

    private static readonly (string Name, int Count)[] RusherBuildOrder =
    {
        ("Barracks", 1), ("House", 1), ("Barracks", 2), ("Granary", 1), ("House", 2), ("Archery", 1),
        ("House", 3), ("Barracks", 3), ("Stable", 1), ("Armory", 1), ("House", 5), ("Siege", 1), ("University", 1), ("Tank Factory", 1), ("Airport", 1),
    };

    private static readonly (string Name, int Count)[] TurtleBuildOrder =
    {
        ("House", 1), ("Barracks", 1), ("Granary", 1), ("Tower", 1), ("House", 2), ("Tower", 2), ("Archery", 1),
        ("Tower", 3), ("House", 3), ("University", 1), ("Armory", 1), ("Fortress", 1), ("Tower", 5), ("Siege", 1), ("House", 5),
        ("Tank Factory", 1), ("Airport", 1),
    };

    private static readonly (string Name, int Count)[] RaiderBuildOrder =
    {
        ("House", 1), ("Stable", 1), ("Granary", 1), ("House", 2), ("Stable", 2), ("House", 3),
        ("Barracks", 1), ("Archery", 1), ("Armory", 1), ("University", 1), ("House", 5), ("Stable", 3), ("Tank Factory", 1), ("Airport", 1),
    };

    /// <summary>Farthest from the town's first building, in tiles, a computer player lays out a building.</summary>
    private const int FarthestBuildRing = 28;

    /// <summary>Seconds before a computer player looks again for room for a kind of building that found none.</summary>
    private const int NoRoomRetrySeconds = 30;

    /// <summary>For each computer player and kind of building that found no room, when it may look again.</summary>
    private readonly Dictionary<(int Player, int Type), int> _noRoomUntil = new();

    /// <summary>When each computer player may look for a shore for a dock again.</summary>
    private readonly Dictionary<int, int> _dockSearchAfter = new();

    /// <summary>Farthest from home, in tiles, a computer player puts its dock.</summary>
    private const int FarthestDock = 30;

    /// <summary>The place nearest to home where a dock fits on the shore, or null.</summary>
    private FixVector2? ShoreSpot(int dockType, Vector2 home)
    {
        int cx = (int)MathF.Floor(home.X);
        int cy = (int)MathF.Floor(home.Y);
        for (int ring = 4; ring <= FarthestDock; ring++)
        {
            for (int dx = -ring; dx <= ring; dx++)
            {
                for (int dy = -ring; dy <= ring; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring)
                    {
                        continue;
                    }

                    // Cell middles, and cell corners for docks of an even size.
                    var spot = new FixVector2(Fix64.FromInt(cx + dx) + Fix64.FromRatio(1, 2), Fix64.FromInt(cy + dy) + Fix64.FromRatio(1, 2));
                    if (_world!.CanPlaceBuilding(dockType, spot))
                    {
                        return spot;
                    }

                    var corner = new FixVector2(Fix64.FromInt(cx + dx), Fix64.FromInt(cy + dy));
                    if (_world.CanPlaceBuilding(dockType, corner))
                    {
                        return corner;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Fishing boats a computer player keeps (my choice).</summary>
    private const int FishingBoats = 4;

    /// <summary>How many living units of a type a player has.</summary>
    private int CountOwn(int player, int typeId)
    {
        int count = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            count += _world!.IsAlive(id) && _world.GetOwner(id) == player && _world.GetTypeId(id) == typeId ? 1 : 0;
        }

        return count;
    }

    /// <summary>True while the map has fish to catch.</summary>
    private bool HasFishLeft()
    {
        for (int node = 0; node < _world!.ResourceNodeCount; node++)
        {
            if (_world.IsWaterNode(node) && _world.GetNodeAmount(node) > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Food (and half as much gold) in stock above which a computer player builds <see cref="RichBuildOrder"/>.</summary>
    private const int RichStock = 1500;

    /// <summary>More soldier buildings for a town with more than it spends.</summary>
    private static readonly (string Name, int Count)[] RichBuildOrder =
    {
        ("Barracks", 3), ("Tank Factory", 2), ("Siege", 2), ("Stable", 2), ("Airport", 2),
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
        if (_world is null || !RunsComputers)
        {
            return;
        }

        // The players think spread over four ticks of the round, not all on one: eight players
        // thinking together made one frame a second several times longer than the rest. Four, as
        // the fog is worked out every four ticks: spread wider, each player's look at the fog
        // made it be worked out again (twice the thinking time with eight players).
        int every = ComputerThinkTicks;
        SortedSet<int> players = _computerThinkers;
        players.Clear();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            int owner = _world.GetOwner(id);
            if (owner != SimWorld.NeutralPlayer && owner != _humanPlayer && (_world.Tick - ThinkOffset(owner, every)) % every == 0
                && _world.IsAlive(id) && !RemotePlayers.Contains(owner))
            {
                players.Add(owner);
            }
        }

        foreach (int player in players)
        {
            RunComputerPlayer(player);
        }
    }

    private readonly SortedSet<int> _computerThinkers = new();

    /// <summary>Ticks a player's thinking comes after the start of the round: 0 to 3, all in one fog update.</summary>
    private static int ThinkOffset(int player, int every) => player % Math.Min(4, every);

    private void RunComputerPlayer(int player)
    {
        if (_world is null)
        {
            return;
        }

        if (_world.IsDefeated(player))
        {
            // Out of the match: its orders would not be carried out.
            return;
        }

        if (_world.IsHerdPlayer(player))
        {
            RunHerdComputer(player);
            return;
        }

        // Citizens at work on each resource, so idle ones go where the fewest hands are for the need.
        var workers = new Dictionary<ResourceKind, int>();
        var workersOn = new Dictionary<ResourceKind, List<int>>();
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
            if (_world.IsStowed(id) || _world.IsSheltering(id) || _world.GetBoardingTarget(id) >= 0)
            {
                // Sheltering in a house from the Town Bell: left there until the bell is answered.
                // On its way into a new settlement: left to get there (put back to work or to
                // building on the way, the six a new town needs were called away one by one and
                // sent again every few seconds, and the town never filled).
                continue;
            }

            int node = _world.GetGatherNode(id);
            if (node >= 0)
            {
                ResourceKind kind = _world.GetNodeKind(node);
                workers[kind] = workers.GetValueOrDefault(kind) + 1;
                if (!workersOn.TryGetValue(kind, out List<int>? list))
                {
                    list = new List<int>();
                    workersOn[kind] = list;
                }

                list.Add(id);
            }
            else if (!_world.IsMoving(id) && !_world.IsConstructing(id) && _world.GetTarget(id) < 0)
            {
                // Not one fighting (a citizen sent against raiders stands still to swing).
                idle.Add(id);
            }
        }

        ComputerStyle style = StyleOf(player);
        bool advancing = _world.IsAdvancing(player);
        // What the next age costs: computer players save up for it before they spend on soldiers and
        // technologies (a rusher only once its first army is out).
        TrainCost reserve = advancing || (style == ComputerStyle.Rusher && CountSoldiers(player) < ComputerArmySize(player))
            ? default
            : NextAdvanceCost(player);

        bool growing = citizens < WantedCitizens(player, advancing);
        List<(ResourceKind Kind, long Need)> Needs()
        {
            // The neediest resource first, counting what the next age still needs. Food comes first
            // while the town still grows (citizens are paid in food); a big unused heap of anything
            // is not wanted more of.
            var order = new List<(ResourceKind Kind, long Need)>();
            foreach ((ResourceKind kind, int weight) in ComputerWants)
            {
                long stock = _world.GetStockpile(player, kind);
                long saving = _computerSaving.TryGetValue(player, out TrainCost next) ? CostOf(next, kind) : 0;
                // The building waited for counts several times over: it holds the town back now,
                // while the next age is a longer saving.
                long held = stock + (workers.GetValueOrDefault(kind) * 150L) - CostOf(reserve, kind) - (saving * SavingUrgency);
                int styleWeight = style == ComputerStyle.Turtle && kind == ResourceKind.Stone ? weight + 2 : weight;
                if (growing && kind == ResourceKind.Food)
                {
                    styleWeight *= 2;
                }

                // A heap divides by the weight and a shortfall multiplies by it, so a wanted kind
                // comes first either way (dividing a shortfall put food, doubled while growing,
                // behind gold: a duel town had 5 miners, 1 farmer and 30 food for 10 minutes).
                long need = held >= 0 ? held / styleWeight : held * styleWeight;
                if ((CostOf(reserve, kind) == 0 && saving == 0 && stock > SpareHeap)
                    || stock > HoardHeap + (2 * (CostOf(reserve, kind) + saving)))
                {
                    // More than it can spend: no more hands for it (a long match left towns
                    // with 34,000 food and half their citizens farming, short of gold).
                    need += stock;
                }

                order.Add((kind, need));
            }

            order.Sort((a, b) => a.Need != b.Need ? a.Need.CompareTo(b.Need) : a.Kind.CompareTo(b.Kind));
            return order;
        }

        // Every turn one citizen moves from the least needed resource to the neediest, when the
        // difference is large, so that a town does not keep mining stone it has no use for.
        _wantsFarms.Remove(player);
        List<(ResourceKind Kind, long Need)> needs = Needs();
        (ResourceKind neediest, long lowest) = needs[0];
        // The least needed resource that has hands to spare (a heap nobody works, such as the
        // starting stone, has none to give).
        (ResourceKind richest, long highest) = needs[^1];
        for (int i = needs.Count - 1; i > 0; i--)
        {
            if (workersOn.TryGetValue(needs[i].Kind, out List<int>? hands) && hands.Count > 1)
            {
                (richest, highest) = needs[i];
                break;
            }
        }

        if (idle.Count == 0 && richest != neediest && highest - lowest > RebalanceGap && workersOn.TryGetValue(richest, out List<int>? movable) && movable.Count > 1)
        {
            // One with empty hands (the last one was nearly always carrying, so nobody moved).
            int at = movable.FindLastIndex(id => _world.GetCarriedAmount(id) == 0);
            int mover = at >= 0 ? movable[at] : -1;
            int node = mover >= 0 ? NearestNodeOfKind(mover, neediest, nearOnly: true) : -1;
            if (node >= 0)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Gather, new[] { mover }, FixVector2.Zero, node));
                workers[richest]--;
                workers[neediest] = workers.GetValueOrDefault(neediest) + 1;
            }
            else if (mover >= 0 && neediest == ResourceKind.Food)
            {
                // Food comes first and every plot near a town has its farmer.
                _wantsFarms.Add(player);
            }
        }

        foreach (int id in idle)
        {
            // When the map has none of the neediest resource left near a town, the next one; with
            // nothing near at all, the nearest of anything.
            List<(ResourceKind Kind, long Need)> order = Needs();
            for (int pass = 0; pass < 2; pass++)
            {
                int node = -1;
                foreach ((ResourceKind kind, _) in order)
                {
                    node = NearestNodeOfKind(id, kind, nearOnly: pass == 0);
                    if (node >= 0)
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Gather, new[] { id }, FixVector2.Zero, node));
                        workers[kind] = workers.GetValueOrDefault(kind) + 1;
                        break;
                    }

                    if (pass == 0 && kind == ResourceKind.Food && kind == order[0].Kind)
                    {
                        _wantsFarms.Add(player);
                    }
                }

                if (node >= 0)
                {
                    break;
                }
            }
        }

        // (A town short of food with every plot worked puts up a granary before a new town.)
        if (_wantsFarms.Contains(player) || !ComputerExpand(player, reserve, workers))
        {
            ComputerBuild(player, idle.Count > 0 ? idle : null, reserve);
        }

        NoteEnemySoldiers(player);
        bool threatened = ComputerArmy(player);
        ComputerFleet(player);
        ComputerAir(player);
        ComputerRockets(player);
        ComputerBell(player);
        ComputerProjects(player, threatened, reserve);
        ComputerInnovations(player);
        ComputerPowers(player, threatened, reserve);
        ComputerAbilities(player);

        int wanted = WantedCitizens(player, advancing) + (style == ComputerStyle.Boomer ? 6 : 0);
        bool? guard = null;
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
                List<Research> open = researches.FindAll(item => item.FromEpoch == _world.GetEpoch(player) && item.Effect is null && !_world.IsBeyondLastEpoch(item.FromEpoch + 1)
                    && (item.Becomes is null || PlayerNations is null || !PlayerNations.TryGetValue(player, out Nation? own) || own.MayBecome(item.Becomes)));
                if (open.Count > 0)
                {
                    Research pick = open[player % open.Count];
                    if (CanPay(player, PriceNow(player, pick)))
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { id }, FixVector2.Zero, pick.Id));
                        advancing = true;
                        continue;
                    }
                }
            }

            // A building that trains soldiers trains them, not technologies, while the town has
            // fewer than its guard or is under attack: China's War Camp (its one soldier building)
            // spent the match on line upgrades, and a Chinese town of 43 citizens kept 3 soldiers.
            bool soldiersFirst = _makes.TryGetValue(type, out List<Production>? trains) && TrainsSoldiers(player, trains)
                && (threatened || (guard ??= CountSoldiers(player) < GuardSize(player, citizens)));
            if (!soldiersFirst && _researchAt.TryGetValue(type, out List<Research>? technologies))
            {
                // A unit line moving up (Regular, Grenadier, Sherman Tank, Spitfire...) as soon as it
                // can be paid for beside the saving: it is cheap, on offer only in its own age, and
                // the line's soldiers become the better ones. Before, no computer player ever bought
                // one, so its armies kept each age's first units all match.
                int epoch = _world.GetEpoch(player);
                Research? tech = technologies.Find(item => item.FromEpoch == epoch && item.Effect is { Kind: ResearchEffectKind.Upgrade }
                    && !_world.HasResearched(player, item.Id) && !_world.IsResearching(player, item.Id)
                    && CanPayKeeping(player, PriceNow(player, item), reserve));

                // Economy technologies, those that better a class of units and the other lasting ones
                // (stronger buildings, more room, shots that lead their target, cheaper buildings),
                // when there is enough to spare for twice their price.
                tech ??= technologies.Find(item => item.FromEpoch == epoch
                    && item.Effect is
                    {
                        Kind: ResearchEffectKind.GatherRate or ResearchEffectKind.IncomeRate or ResearchEffectKind.Boosts or ResearchEffectKind.BuildingStrength
                            or ResearchEffectKind.PopulationRoom or ResearchEffectKind.Ballistics or ResearchEffectKind.BuildingPrice,
                    }
                    && !_world.HasResearched(player, item.Id) && !_world.IsResearching(player, item.Id)
                    && CanPayKeeping(player, item.Cost with { Wood = item.Cost.Wood * 2, Stone = item.Cost.Stone * 2, Food = item.Cost.Food * 2, Gold = item.Cost.Gold * 2 }, reserve));

                // At the armoury: an innovation for the kind of soldier the player has most of.
                tech ??= InnovationToBuy(player, technologies, epoch, reserve);
                if (tech is not null)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { id }, FixVector2.Zero, tech.Id));
                    continue;
                }
            }

            if (!_makes.TryGetValue(type, out List<Production>? makes))
            {
                continue;
            }

            if (makes.Exists(item => _resolveScenery?.Invoke(item.TypeId) is { } boat && IsFishingBoat(boat)))
            {
                // A dock: fishing boats, up to a few, while there are fish to catch; then, for a
                // player whose enemies are across the water, a few warships to guard its crossings.
                // (Transports are ordered when soldiers are to cross.)
                Production? fisher = makes.Find(item => _world.IsTypeAvailable(player, item.TypeId) && _resolveScenery?.Invoke(item.TypeId) is { } boat && IsFishingBoat(boat));
                if (fisher is not null && CountOwn(player, fisher.TypeId) < FishingBoats && HasFishLeft() && CanPayKeeping(player, fisher.Cost, reserve))
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, fisher.TypeId));
                    continue;
                }

                if (OwnWarships(player).Count < WarshipsWanted(player))
                {
                    Production? warship = null;
                    foreach (Production item in makes)
                    {
                        if (_world.IsTypeAvailable(player, item.TypeId) && _resolveScenery?.Invoke(item.TypeId) is { } ship && IsWarshipModel(ship)
                            && CanPayKeeping(player, item.Cost, reserve) && (warship is null || Total(item.Cost) > Total(warship.Cost)))
                        {
                            warship = item;
                        }
                    }

                    if (warship is not null)
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, warship.TypeId));
                    }
                }

                continue;
            }

            Production? citizen = makes.Find(item => citizenTypes.Contains(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId));
            if (citizen is not null)
            {
                if (citizens < wanted && CanPay(player, citizen.Cost))
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, citizen.TypeId));
                    citizens++;
                }

                continue;
            }

            // A military building: the soldier that does most for its price against the enemy army the
            // player has seen (TerrainView.ComputerCounters.cs); before any is seen, the dearest it can pay
            // for while keeping enough for the next advance (a rusher the cheapest, for numbers). Under attack the savings are spent too. While the
            // town is short of citizens, a citizen's price is kept back first, except by a rusher whose first
            // army is not out yet.
            // A guard of half the army it wants comes before the saving, so that a town is not
            // left with no soldiers for the many minutes the next age takes to save for.
            guard ??= CountSoldiers(player) < GuardSize(player, citizens);
            TrainCost keep = threatened || guard.Value ? default : reserve;
            if (!threatened && citizens < wanted && !(style == ComputerStyle.Rusher && CountSoldiers(player) < ComputerArmySize(player) / 2))
            {
                keep = Add(keep, CitizenPrice(player));
            }

            if (_world.IsMissileBase(id))
            {
                // A missile base: a couple of missiles kept ready (TerrainView.ComputerRockets.cs).
                if (MissileToMake(player, id, makes, keep) is { } missile)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, missile.TypeId));
                }

                continue;
            }

            if (_world.IsAirbase(id))
            {
                // An airport: a few fighters and bombers (TerrainView.ComputerAir.cs).
                if (PlaneToTrain(player, makes, keep) is { } plane)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, plane.TypeId));
                }

                continue;
            }

            // A healer for every few soldiers (TerrainView.ComputerHealers.cs).
            if (!threatened && HealerToTrain(player, makes, keep) is { } healer)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, healer.TypeId));
                continue;
            }

            // Against an enemy army it has seen, the kind that does most against it for its price.
            // Otherwise a soldier: something with a weapon (a priest, spy or medic only by the rule above).
            if (!CounterSoldier(player, id, makes, keep, threatened, out Production? soldier))
            {
                foreach (Production item in makes)
                {
                    if (_world.IsTypeAvailable(player, item.TypeId) && CanPayKeeping(player, item.Cost, keep)
                        && _resolveScenery?.Invoke(item.TypeId) is { Attack: > 0 } && !_world.IsHealerType(item.TypeId)
                        && (soldier is null || (style == ComputerStyle.Rusher ? Total(item.Cost) < Total(soldier.Cost) : Total(item.Cost) > Total(soldier.Cost))))
                    {
                        soldier = item;
                    }
                }
            }

            if (soldier is not null)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, soldier.TypeId));
            }
        }
    }

    /// <summary>
    /// How many citizens a computer player wants now. It starts from enough hands to keep every resource
    /// worked (20), then adds what its spending needs: 4 for each building that trains soldiers, 1 for
    /// every 2 soldiers it keeps, 10 while it saves up for the next age, and 3 for each resource it is
    /// nearly out of. It never wants more than there are resources left to work, nor more than 80.
    /// </summary>
    private int WantedCitizens(int player, bool advancing)
    {
        if (_world is null)
        {
            return 0;
        }

        // With the original's slow work times (a load of 30 at about 2.5 s a unit) a town needs
        // many hands before it can save for the next age, as the original's computer players keep.
        int wanted = 20;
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
                    && researches.Exists(item => item.FromEpoch == _world.GetEpoch(player) && item.Effect is null && !_world.IsBeyondLastEpoch(item.FromEpoch + 1)))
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
            wanted += 10;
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

    /// <summary>A building under this share of its hit points is repaired before the next is started.</summary>
    private const float RepairBelow = 0.75f;

    /// <summary>No repair while an enemy soldier is this many tiles or nearer to the building.</summary>
    private const float RepairSafeRange = 14f;

    /// <summary>A building site is left alone after its builders were sent to it this many times.</summary>
    private const int SiteSendsBeforeGivingUp = 4;

    /// <summary>How many times builders were sent to each unfinished building (by unit id).</summary>
    private readonly Dictionary<int, int> _siteSends = new();

    /// <summary>True when a citizen of the player is already on its way to or at work on a building.</summary>
    private bool HasHands(int player, int building)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && _world.GetBuildJob(id) == building)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when a known armed enemy (not a building) stands within a range of a place.</summary>
    private bool EnemiesNear(int player, Vector2 place, float range)
    {
        if (_world is null)
        {
            return false;
        }

        float reach = range * range;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && !_playUnits[id].Building && !_world.IsStowed(id) && _world.GetOwner(id) != player
                && MapDistanceSquared(_playUnits[id].Current, place) <= reach && IsKnownEnemy(player, id) && _world.GetAttackDamage(id) > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Starts the next building of the build order when nothing of the player's is being built.</summary>
    private void ComputerBuild(int player, List<int>? idle, TrainCost reserve)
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
        int gatherers = 0;
        int unfinished = -1;
        int wallSite = -1;
        int wonderSite = -1;
        int damaged = -1;
        float worst = RepairBelow;
        bool constructing = false;
        bool guild = _world.HasPower(player, CivPowers.MasonsGuild);
        int guildSites = 0;
        var rising = new HashSet<int>();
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
                    // A wall line waits for its sections to be paid for and goes up on its own
                    // time; it does not hold the rest of the town back. Nor does a site its
                    // builders were sent to again and again and never reached, nor a wonder
                    // (a crew of its own works on it: TerrainView.ComputerWonders.cs).
                    if (_wonderTypes.Contains(type))
                    {
                        wonderSite = id;
                        have[type] = have.GetValueOrDefault(type) + 1;
                    }
                    else if (guild && !_world.IsWallType(type) && _world.GetBuildProgressPermille(id) > 0)
                    {
                        // England's Masons Guild raises a started building by itself at one
                        // worker's pace: several go up side by side, and the town plans on
                        // them as if standing (one at a time, an English town of 45 citizens
                        // seldom got past its houses and barracks to its food warehouses).
                        guildSites++;
                        have[type] = have.GetValueOrDefault(type) + 1;
                        rising.Add(type);
                    }
                    else if (!_world.IsWallType(type) && _siteSends.GetValueOrDefault(id) < SiteSendsBeforeGivingUp)
                    {
                        unfinished = id;
                    }
                    else if (_world.IsWallType(type))
                    {
                        wallSite = id;
                    }

                    continue;
                }

                have[type] = have.GetValueOrDefault(type) + 1;
                if (_world.NeedsRepair(id) && !_world.IsWallType(type))
                {
                    float share = _world.GetHitPoints(id) / (float)Math.Max(1, _world.GetMaxHitPoints(id));
                    if (share < worst)
                    {
                        worst = share;
                        damaged = id;
                    }
                }

                if (!homeFound)
                {
                    home = _playUnits[id].Current;
                    homeFound = true;
                }
            }
            else if (_world.IsGatherer(id) && !_world.IsShip(id) && _makes.TryGetValue(type, out List<Production>? makes) && makes.Count > 0)
            {
                // Citizens only: other units with a build list (a saboteur's mines, a scout's
                // traps) cannot put up the town's buildings, and builders sent from among them
                // left a site at nothing done for good.
                can = makes;
                gatherers++;
                if (_world.IsConstructing(id) && !_world.IsWallType(_world.GetTypeId(_world.GetBuildJob(id)))
                    && !_wonderTypes.Contains(_world.GetTypeId(_world.GetBuildJob(id))))
                {
                    // (Wall sections and a wonder go up beside the rest of the plan.)
                    constructing = true;
                }

                if (builders.Count < 2 && !_world.IsStowed(id) && !_world.IsSheltering(id) && _world.GetBoardingTarget(id) < 0
                    && (_world.GetBuildJob(id) < 0 || !_wonderTypes.Contains(_world.GetTypeId(_world.GetBuildJob(id))))
                    && (idle is null || idle.Contains(id) || builders.Count == 0))
                {
                    builders.Add(id);
                }
            }
        }

        if (wallSite >= 0 && builders.Count > 1 && !HasHands(player, wallSite))
        {
            // A paid-for wall section nobody works on (an order for a whole line gives the
            // builders only its last section): one builder goes along the line, the sim sending
            // it on to the next section close by, while the other keeps to the plan.
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Assist, new[] { builders[^1] }, FixVector2.Zero, wallSite));
            builders.RemoveAt(builders.Count - 1);
        }

        if (wonderSite >= 0)
        {
            StaffWonder(player, wonderSite);
        }

        if (constructing || guildSites >= GuildSitesAtOnce)
        {
            return;
        }

        if (unfinished >= 0)
        {
            // One thing at a time: a building left half done (its builders called away or
            // killed) gets hands again before anything new is started.
            // (For England only a site at nothing done gets here: the guild raises the started
            // ones, but this one still needs a worker to begin it.)
            if (builders.Count > 0 && !HasHands(player, unfinished))
            {
                _siteSends[unfinished] = _siteSends.GetValueOrDefault(unfinished) + 1;
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Assist, builders.ToArray(), FixVector2.Zero, unfinished));
            }

            return;
        }

        if (damaged >= 0 && builders.Count > 0 && !EnemiesNear(player, _playUnits[damaged].Current, RepairSafeRange))
        {
            // A badly hurt building is mended (free, at the rate it went up) before the next is
            // started, once the fighting near it is over: one citizen does it.
            if (!HasHands(player, damaged))
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Assist, new[] { builders[0] }, FixVector2.Zero, damaged));
            }

            return;
        }

        if (can is null || builders.Count == 0 || !homeFound)
        {
            return;
        }

        // Out of room for people: a house first, whatever the plan says (the share of the world limit aside).
        int room = _world.GetPopulationCapacity(player);
        bool cramped = room != int.MaxValue && _world.GetPopulation(player) >= room - 2
            && (_world.PopulationLimitPerPlayer == 0 || room < _world.PopulationLimitPerPlayer);
        var plan = new List<(string Name, int Count)>();
        if (cramped)
        {
            plan.Add(("House", int.MaxValue));
        }

        plan.AddRange(BuildOrderOf(StyleOf(player)));
        AddTemple(player, can, plan);
        // Food keeps a growing town going once the bushes and game near home run out: a granary
        // (eight farm plots, one farmer each) for every eight citizens, or for England, whose food
        // warehouse pays food by itself instead of planting plots (10 every 14.3 s, about what
        // two farmers bring), one for every three: at one for every five an English town of 49
        // citizens had 250 food and no farmer and never reached the next age.
        bool paysFood = can.Exists(item => item.Name.Contains("Food Mining Camp", StringComparison.OrdinalIgnoreCase) && _world.IsTypeAvailable(player, item.TypeId));
        // (Not while it already holds far more food than it spends.)
        int granaries = _world.GetStockpile(player, ResourceKind.Food) > HoardHeap ? 1 : 1 + (gatherers / (paysFood ? 3 : 8));
        plan.Insert(Math.Min(4, plan.Count), ("Granary", granaries));
        if (_wantsFarms.Contains(player) && PlanChoice(player, "Granary", can) is { } granary && !rising.Contains(granary.TypeId))
        {
            // Food comes first and every plot near a town has its farmer: one more granary (or
            // English food warehouse) before anything else, after a house when out of room. At
            // Empire Builder's pace a Chinese town of 45 citizens kept one granary, 12 farmers and
            // 1,175 gold for 15 minutes, its plan held up by the saving for a second town.
            // (Not while one is going up: the plots it plants are the farmers'.)
            plan.Insert(cramped ? 1 : 0, ("Granary", have.GetValueOrDefault(granary.TypeId) + 1));
        }

        if (_wantsDock.Remove(player))
        {
            // Its army waits for a transport across the water.
            plan.Insert(0, ("Dock", 1));
        }

        if (HasFishLeft())
        {
            // A dock for fishing boats where the sea is near home (see the training above).
            plan.Insert(Math.Min(6, plan.Count), ("Dock", 1));
        }

        // A town with more than it can spend (the last age reached, or long saved for) puts up
        // more buildings that train soldiers, so that its army grows with its stock.
        if (_world.GetStockpile(player, ResourceKind.Food) >= RichStock && _world.GetStockpile(player, ResourceKind.Gold) >= RichStock / 2)
        {
            plan.AddRange(RichBuildOrder);
        }

        AddFortifications(player, home, plan);
        AddAntiAircraft(player, plan);
        AddMineShafts(player, can, have, plan);
        CountSiteWeapons(player, have);
        AddWonder(player, can, have, plan);
        AddMissileBase(player, can, have, plan);
        int entry = 0;
        int towersStanding = 0;
        var askedFor = new Dictionary<(int Type, string Name), int>();
        foreach ((string name, int planned) in plan)
        {
            entry++;
            if (name == "Wall")
            {
                if (ComputerWall(player, home, can, builders))
                {
                    return;
                }

                continue;
            }

            Production? choice = PlanChoice(player, name, can);
            if (choice is null)
            {
                continue;
            }

            // Entries of different names that come to the same building add up: China trains its
            // whole army at the War Camp, so its barracks, stable and archery range entries are
            // three War Camps (it kept one, which trained one soldier at a time).
            askedFor[(choice.TypeId, name)] = Math.Max(askedFor.GetValueOrDefault((choice.TypeId, name)), planned);
            long count = 0;
            foreach (((int askedType, _), int asked) in askedFor)
            {
                count += askedType == choice.TypeId ? asked : 0;
            }

            if (have.GetValueOrDefault(choice.TypeId) >= count)
            {
                continue;
            }

            // The first few buildings go up at once; later ones wait while the next age is saved for.
            if (!CanPayKeeping(player, choice.Cost, entry <= 3 ? default : reserve))
            {
                if (name == MineShaftName)
                {
                    // A shaft goes up once the wood is there; it never holds the plan back (an
                    // English town under raids saved for one 250 wood shaft after another and
                    // put up no barracks and no food warehouse in 15 minutes).
                    continue;
                }

                // Saved for: the citizens' work leans toward what this building costs.
                _computerSaving[player] = choice.Cost with { Milliseconds = 0 };
                _computerSavingFor[player] = name;
                return;
            }

            _computerSaving.Remove(player);
            _computerSavingFor.Remove(player);

            // Rings around the first building, starting at a different turn for each building already standing.
            int standing = 0;
            foreach (int n in have.Values)
            {
                standing += n;
            }

            if (name == MineShaftName)
            {
                // On a gold mine near a town (TerrainView.ComputerShafts.cs).
                if (ShaftSpot(player, choice.TypeId, builders[0], home) is { } shaft)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, new[] { builders[0] }, shaft, choice.TypeId));
                    return;
                }

                continue;
            }

            if (name == "Dock")
            {
                // A dock needs a shore: the nearest one to home that fits, looked for now and
                // then (the search covers many cells).
                if (_world.Tick >= _dockSearchAfter.GetValueOrDefault(player) && ShoreSpot(choice.TypeId, home) is { } shore)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, builders.ToArray(), shore, choice.TypeId));
                    return;
                }

                _dockSearchAfter[player] = _world.Tick + (60 * SimWorld.TicksPerSecond);
                continue;
            }

            if (_world.Tick < _noRoomUntil.GetValueOrDefault((player, choice.TypeId)))
            {
                // No room was found for it a moment ago: the plan goes on without it for now.
                continue;
            }

            // A tower goes beside a building that trains the army; the rest round the town, in
            // rings out to FarthestBuildRing with more spots on the wider rings (an airport found
            // no room within 16 tiles of a town of 40 buildings, and fits between the 12 spots of
            // a wide ring more often than on one).
            bool tower = name == "Tower";
            towersStanding = tower ? have.GetValueOrDefault(choice.TypeId) : towersStanding;
            Vector2 centre = tower ? ProductionSpot(player, home, towersStanding) : home;
            for (int ring = tower ? 4 : 6; ring <= FarthestBuildRing; ring += 2)
            {
                int steps = Math.Max(12, ring * 3 / 2);
                for (int step = 0; step < steps; step++)
                {
                    float angle = ((step + (standing * 5)) % steps) * Mathf.Tau / steps;
                    var spot = new FixVector2(
                        Fix64.FromInt((int)MathF.Floor(centre.X + (MathF.Cos(angle) * ring))) + Fix64.FromRatio(1, 2),
                        Fix64.FromInt((int)MathF.Floor(centre.Y + (MathF.Sin(angle) * ring))) + Fix64.FromRatio(1, 2));
                    spot = _world.SnapBuildingPosition(choice.TypeId, spot);
                    if (_world.CanPlaceBuilding(choice.TypeId, spot) && _world.CanReachSite(builders[0], choice.TypeId, spot))
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, builders.ToArray(), spot, choice.TypeId));
                        if (name is WonderEntry or MissileBaseEntry)
                        {
                            GD.Print($"Computer player {player} begins its {choice.Name} at {ClockText()}");
                        }

                        return;
                    }
                }
            }

            // No room for it near home (a dock with no shore near): the plan goes on without it,
            // and the search (hundreds of spots) is not made again for a while.
            _noRoomUntil[(player, choice.TypeId)] = _world.Tick + (NoRoomRetrySeconds * SimWorld.TicksPerSecond);
        }
    }

    /// <summary>
    /// China's Siege Craft sites (the commoners put one up and it becomes the weapon) and the weapon
    /// each becomes, noted as the productions are read.
    /// </summary>
    private readonly Dictionary<int, int> _siteWeaponOf = new();

    /// <summary>
    /// A Siege Craft site's weapons count as standing sites of its kind: once a site became its
    /// weapon the plan saw none left and put up another, and another, for 900 a time.
    /// </summary>
    private void CountSiteWeapons(int player, Dictionary<int, int> have)
    {
        if (_siteWeaponOf.Count == 0)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            foreach ((int site, int weapon) in _siteWeaponOf)
            {
                if (weapon == type)
                {
                    have[site] = have.GetValueOrDefault(site) + 1;
                }
            }
        }
    }

    /// <summary>
    /// The building the player's citizens can put up now for a plan entry, or null. Mine Shafts and
    /// anti-aircraft towers are found by type (the game shows them under other names); the rest by
    /// name. Buildings that cost nothing count too: Germany's University is free in the table, and
    /// when such buildings were skipped no German town ever built one.
    /// </summary>
    private Production? PlanChoice(int player, string name, List<Production> can)
    {
        if (name == MineShaftName)
        {
            return MineShaftOf(player, can);
        }

        if (name == WonderEntry)
        {
            return WonderOf(player, can);
        }

        if (name == MissileBaseEntry)
        {
            return MissileBaseOf(player, can);
        }

        if (name == AntiAircraftTower)
        {
            return can.Find(item => _antiAircraftTowerTypes.Contains(item.TypeId) && _world!.IsTypeAvailable(player, item.TypeId));
        }

        foreach (string kind in BuildingNamesFor(name))
        {
            Production? choice = can.Find(item => item.Name.Contains(kind, StringComparison.OrdinalIgnoreCase)
                && _world!.IsTypeAvailable(player, item.TypeId)
                && !_antiAircraftTowerTypes.Contains(item.TypeId));
            if (choice is not null)
            {
                return choice;
            }
        }

        return null;
    }

    /// <summary>
    /// The names a kind of building in a build order goes by across the nations: China trains
    /// its whole army at the War Camp, and England stores food at a Food Warehouse.
    /// </summary>
    private static IEnumerable<string> BuildingNamesFor(string kind)
    {
        yield return kind;
        if (kind is "Barracks" or "Stable" or "Archery")
        {
            yield return "War Camp";
        }
        else if (kind == "Granary")
        {
            yield return "Warehouse";
            yield return "Food Mining Camp";
        }
        else if (kind == "Temple")
        {
            yield return "Church";
        }
    }

    /// <summary>
    /// The player's soldiers: they defend the home ground against enemies seen near it, and once there are
    /// enough of them they march on the nearest enemy the player knows of. Computer players see only what
    /// their own units see; with no enemy in sight the army goes to look for one. True when enemies are
    /// near home.
    /// </summary>
    private bool ComputerArmy(int player)
    {
        if (_world is null)
        {
            return false;
        }

        ComputerStyle style = StyleOf(player);
        var idle = new List<int>();
        int army = 0;
        Vector2 centre = Vector2.Zero;
        Vector2 home = Vector2.Zero;
        bool homeFound = false;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                if (!homeFound)
                {
                    home = _playUnits[id].Current;
                    homeFound = true;
                }

                continue;
            }

            if (_world.IsGatherer(id) || _world.IsShip(id) || _world.IsStowed(id) || _world.NeedsFuel(id))
            {
                // Ships, soldiers aboard one or in a building, and planes (TerrainView.ComputerAir.cs)
                // are not part of the field army.
                continue;
            }

            army++;
            centre += _playUnits[id].Current;
            if (_world.GetTarget(id) < 0 && !_world.IsMoving(id))
            {
                idle.Add(id);
            }
        }

        // Defence first: the nearest enemy the player can see close to any of its buildings, or to
        // an ally's not far from home (before, only its first building was watched, so a new town
        // or an ally next door could be razed while the army stood at home).
        int intruder = -1;
        float nearest = DefenceRange * DefenceRange;
        if (homeFound)
        {
            List<Vector2> guarded = GuardedPlaces(player, home);
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (!IsIntruder(player, id))
                {
                    continue;
                }

                Vector2 at = _playUnits[id].Current;
                foreach (Vector2 place in guarded)
                {
                    float distance = MapDistanceSquared(at, place);
                    if (distance < nearest)
                    {
                        nearest = distance;
                        intruder = id;
                    }
                }
            }
        }

        if (intruder >= 0)
        {
            // (A town on other land is reached by ship, as an attack is.)
            if (idle.Count > 0 && !ComputerCross(player, idle, _playUnits[intruder].Current))
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, idle.ToArray(), FixVector2.Zero, intruder));
            }

            return true;
        }

        // The starting scout (the Domestic Wolf) looks for the enemy on its own instead of
        // waiting at home as one of the band.
        int scoutType = ExactObjectLookup?.Invoke("Domestic Wolf") ?? -1;
        if (scoutType >= 0 && !_world.IsHerdPlayer(player))
        {
            foreach (int scout in idle.FindAll(id => _world.GetTypeId(id) == scoutType))
            {
                idle.Remove(scout);
                if (FindUnexplored(player, homeFound ? FarSide(home) : _playUnits[scout].Current) is { } spot)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Move, new[] { scout },
                        new FixVector2(Fix64.FromInt((int)spot.X) + Fix64.FromRatio(1, 2), Fix64.FromInt((int)spot.Y) + Fix64.FromRatio(1, 2)), -1));
                }
            }
        }

        // Soldiers out in the field go on fighting; those at home wait until there are enough
        // of them to march as one band (before, once the first band was out every new soldier
        // walked to the enemy alone as soon as it was trained, and fell alone).
        Vector2 gather = homeFound ? home : centre / Math.Max(1, army);
        float homeReach = DefenceRange * DefenceRange;
        var atHome = idle.FindAll(id => MapDistanceSquared(_playUnits[id].Current, gather) <= homeReach);
        if (atHome.Count < ComputerArmySize(player))
        {
            idle.RemoveAll(atHome.Contains);
        }

        if (idle.Count == 0)
        {
            return false;
        }

        centre /= army;
        int target = -1;
        float best = float.MaxValue;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!IsKnownEnemy(player, id))
            {
                continue;
            }

            float distance = MapDistanceSquared(_playUnits[id].Current, centre);
            if (style == ComputerStyle.Raider && _world.IsGatherer(id))
            {
                // Raiders go for citizens.
                distance *= 0.15f;
            }
            else if (IsVictoryWonder(id))
            {
                // A wonder that would win the match comes down first.
                distance *= WonderTargetPull;
            }

            if (distance < best)
            {
                best = distance;
                target = id;
            }
        }

        if (target >= 0)
        {
            if (!ComputerCross(player, idle, _playUnits[target].Current))
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, idle.ToArray(), FixVector2.Zero, target));
            }
        }
        else if (FindUnexplored(player, homeFound ? FarSide(home) : centre) is { } look && !ComputerCross(player, idle, look))
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Move, idle.ToArray(),
                new FixVector2(Fix64.FromInt((int)look.X) + Fix64.FromRatio(1, 2), Fix64.FromInt((int)look.Y) + Fix64.FromRatio(1, 2)), -1));
        }

        return false;
    }

    /// <summary>How far from home, in tiles, a computer player's army comes to an ally's buildings when they are attacked.</summary>
    private const float AllyHelpRange = 40f;

    private readonly List<Vector2> _guardedPlaces = new();

    /// <summary>
    /// The places a computer player's army defends: its own buildings (not wall sections) and its
    /// allies' within <see cref="AllyHelpRange"/> of home. The list is reused from call to call.
    /// </summary>
    private List<Vector2> GuardedPlaces(int player, Vector2 home)
    {
        _guardedPlaces.Clear();
        float allyReach = AllyHelpRange * AllyHelpRange;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (!unit.Building || !_world!.IsAlive(id) || _world.IsWallType(_world.GetTypeId(id)))
            {
                continue;
            }

            int owner = _world.GetOwner(id);
            if (owner == player || (owner != SimWorld.NeutralPlayer && _world.AreAllies(owner, player) && MapDistanceSquared(unit.Current, home) <= allyReach))
            {
                _guardedPlaces.Add(unit.Current);
            }
        }

        return _guardedPlaces;
    }

    /// <summary>What one citizen costs the player at its town centre now; nothing when it cannot make one.</summary>
    private TrainCost CitizenPrice(int player)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world!.IsAlive(id) && _world.GetOwner(id) == player && !_world.IsUnderConstruction(id)
                && _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? makes)
                && makes.Find(item => IsCitizenType(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId)) is { } citizen)
            {
                return citizen.Cost with { Milliseconds = 0 };
            }
        }

        return default;
    }

    /// <summary>How many times over the price of a building being waited for counts against what is held.</summary>
    private const long SavingUrgency = 4;

    /// <summary>Computer players whose food comes first and whose citizens found every plot near a town worked.</summary>
    private readonly HashSet<int> _wantsFarms = new();

    /// <summary>The building each computer player is saving up for, so its citizens gather what it costs.</summary>
    private readonly Dictionary<int, TrainCost> _computerSaving = new();

    /// <summary>The plan entry each computer player is saving up for (for the economy report).</summary>
    private readonly Dictionary<int, string> _computerSavingFor = new();

    /// <summary>A stock this big of a resource the next age does not ask for counts as plenty.</summary>
    private const long SpareHeap = 300;

    /// <summary>Stock of a resource, beyond twice what is saved for, that counts as a hoard (my choice).</summary>
    private const long HoardHeap = 3000;

    /// <summary>Started English buildings the Masons Guild raises side by side before a new one is begun.</summary>
    private const int GuildSitesAtOnce = 3;

    /// <summary>How much further behind the neediest resource must be before a citizen is moved to it.</summary>
    private const long RebalanceGap = 150;

    /// <summary>How close to its buildings a computer player defends, in tiles.</summary>
    private const float DefenceRange = 18f;

    /// <summary>
    /// True for an enemy unit or building the player knows of: a unit it sees now, or a building
    /// standing on ground it has explored. Nothing else is known, as for a person.
    /// </summary>
    private bool IsKnownEnemy(int player, int id)
    {
        if (_world is null || !_world.IsAlive(id))
        {
            return false;
        }

        int owner = _world.GetOwner(id);
        if (owner == SimWorld.NeutralPlayer || _world.AreAllies(owner, player))
        {
            return false;
        }

        if (_playUnits[id].Building)
        {
            Vector2 at = _playUnits[id].Current;
            return _world.IsTileExplored(player, (int)MathF.Floor(at.X), (int)MathF.Floor(at.Y));
        }

        return _world.IsUnitVisibleTo(player, id);
    }

    /// <summary>
    /// True for a known enemy that calls the army home when it comes near the player's buildings:
    /// an armed soldier or ship (or one casting a spell), citizens only while they fight the
    /// player's units, and a building only when it is armed (a tower, a fortress) and finished.
    /// Before, an enemy settlement founded next door, a passing scout dog or citizens at work
    /// nearby kept a town "under attack" all match: its soldiers went at the enemy town one by
    /// one, its soldier buildings did no research, and its savings for the next age went on soldiers.
    /// </summary>
    private bool IsIntruder(int player, int id)
    {
        if (!IsKnownEnemy(player, id))
        {
            return false;
        }

        if (_playUnits[id].Building)
        {
            return _world!.GetAttackDamage(id) > 0 && !_world.IsUnderConstruction(id);
        }

        if (_world!.IsGatherer(id))
        {
            int target = _world.GetTarget(id);
            return target >= 0 && _world.IsAlive(target) && _world.GetOwner(target) == player;
        }

        return _world.GetAttackDamage(id) > 0 || _world.IsCasting(id);
    }

    /// <summary>The unexplored tile nearest to a point, looked for on a coarse grid; null when the player has seen everything.</summary>
    private Vector2? FindUnexplored(int player, Vector2 from)
    {
        if (_world is null)
        {
            return null;
        }

        // The player's fog read once, not tile by tile: looking up each tile was most of a
        // computer player's think on the largest maps (7 ms a think on a 720 map).
        ReadOnlySpan<byte> fog = _world.GetFogMap(player);
        if (fog.IsEmpty && _world.IsTileExplored(player, 0, 0))
        {
            // Sees the whole map: nothing is left to explore.
            return null;
        }

        int width = _world.Grid.Width;
        Vector2? found = null;
        float best = float.MaxValue;
        for (int y = 2; y < _world.Grid.Height; y += 6)
        {
            for (int x = 2; x < width; x += 6)
            {
                // (No fog worked out for the player yet: all of it is unexplored.)
                bool explored = !fog.IsEmpty && fog[(y * width) + x] != SimWorld.FogUnexplored;
                if (explored || !_world.Grid.IsWalkable(x, y))
                {
                    continue;
                }

                float distance = MapDistanceSquared(from, new Vector2(x, y));
                if (distance < best)
                {
                    best = distance;
                    found = new Vector2(x, y);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The point across the middle of the map from home, where an enemy most likely started: an
    /// army looking for one goes that way rather than to the unseen ground nearest itself (a
    /// rusher's first band walked about near home for eight minutes in a duel and never found
    /// the other town).
    /// </summary>
    /// <remarks>
    /// On a Globe map, which wraps, the farthest point is half the map away each way; the mirror
    /// point could be just over the edge from home.
    /// </remarks>
    private Vector2 FarSide(Vector2 home) => _world!.Wraps
        ? new((home.X + (_world.Grid.Width / 2f)) % _world.Grid.Width, (home.Y + (_world.Grid.Height / 2f)) % _world.Grid.Height)
        : new(_world.Grid.Width - home.X, _world.Grid.Height - home.Y);

    /// <summary>
    /// How far apart two map points are for a computer player: over the edge on a Globe map,
    /// which wraps, as units walk it. Before, a computer player near the edge of a Globe map took
    /// a gold mine just over it for one across the whole map and mined no gold for 15 minutes.
    /// </summary>
    private float MapDistance(Vector2 a, Vector2 b) => MathF.Sqrt(MapDistanceSquared(a, b));

    /// <summary>The square of <see cref="MapDistance"/>, for comparing.</summary>
    private float MapDistanceSquared(Vector2 a, Vector2 b)
    {
        float dx = MathF.Abs(a.X - b.X);
        float dy = MathF.Abs(a.Y - b.Y);
        if (_world is { Wraps: true })
        {
            float width = _world.Grid.Width;
            float height = _world.Grid.Height;
            dx %= width;
            dy %= height;
            dx = MathF.Min(dx, width - dx);
            dy = MathF.Min(dy, height - dy);
        }

        return (dx * dx) + (dy * dy);
    }

    /// <summary>Soldiers (units that do not gather) a player has; not the starting scout, which goes its own way.</summary>
    private int CountSoldiers(int player)
    {
        if (_world is null)
        {
            return 0;
        }

        int scoutType = _world.IsHerdPlayer(player) ? -1 : ExactObjectLookup?.Invoke("Domestic Wolf") ?? -1;
        int soldiers = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            soldiers += _world.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && !_world.IsGatherer(id)
                && _world.GetTypeId(id) != scoutType ? 1 : 0;
        }

        return soldiers;
    }

    /// <summary>The price of the advance to the next age that the player's buildings offer now; nothing when there is none.</summary>
    private TrainCost NextAdvanceCost(int player)
    {
        if (_world is null)
        {
            return default;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player || _world.IsUnderConstruction(id)
                || !_researchAt.TryGetValue(_world.GetTypeId(id), out List<Research>? researches))
            {
                continue;
            }

            Research? advance = researches.Find(item => item.FromEpoch == _world.GetEpoch(player) && item.Effect is null);
            if (advance is not null)
            {
                return PriceNow(player, advance) with { Milliseconds = 0 };
            }
        }

        return default;
    }

    /// <summary>
    /// What a research or age advance costs the player now, as the sim will charge it (an age
    /// advance at the variant's share of the table price, half price under Natural Philosophy).
    /// </summary>
    private TrainCost PriceNow(int player, Research research)
    {
        if (_world is null)
        {
            return research.Cost;
        }

        (int wood, int stone, int food, int gold) = _world.GetResearchPrice(player, research.Id);
        return new TrainCost(wood, stone, food, gold, research.Cost.Milliseconds);
    }

    private static TrainCost Add(TrainCost a, TrainCost b) =>
        new(a.Wood + b.Wood, a.Stone + b.Stone, a.Food + b.Food, a.Gold + b.Gold, a.Milliseconds);

    private static int CostOf(TrainCost cost, ResourceKind kind) => kind switch
    {
        ResourceKind.Wood => cost.Wood,
        ResourceKind.Stone => cost.Stone,
        ResourceKind.Food => cost.Food,
        ResourceKind.Gold => cost.Gold,
        _ => 0,
    };

    /// <summary>
    /// True when the player can pay the cost and still hold what it keeps back, counting only the
    /// resources the cost asks for: a building paid in wood need not wait while gold is saved for the
    /// next age.
    /// </summary>
    private bool CanPayKeeping(int player, TrainCost cost, TrainCost keep) =>
        CanPay(player, new TrainCost(
            cost.Wood > 0 ? cost.Wood + keep.Wood : 0,
            cost.Stone > 0 ? cost.Stone + keep.Stone : 0,
            cost.Food > 0 ? cost.Food + keep.Food : 0,
            cost.Gold > 0 ? cost.Gold + keep.Gold : 0,
            0));

    private bool CanPay(int player, TrainCost cost) =>
        _world is not null
        && _world.GetStockpile(player, ResourceKind.Wood) >= cost.Wood
        && _world.GetStockpile(player, ResourceKind.Stone) >= cost.Stone
        && _world.GetStockpile(player, ResourceKind.Food) >= cost.Food
        && _world.GetStockpile(player, ResourceKind.Gold) >= cost.Gold;

    /// <summary>
    /// Farthest a computer player's citizens go to work from the nearest place they can hand the
    /// load in, in tiles. A citizen carries ten, so a mine across the map (a neighbour's home
    /// mine, when its own is full) gives a fraction of what nearer work does.
    /// </summary>
    private const float FarthestWork = 20f;

    /// <summary>The nearest resource of one kind that still holds something, or -1. Ties go to the lower number.</summary>
    /// <param name="nearOnly">Only resources within <see cref="FarthestWork"/> of one of the owner's drop-off buildings.</param>
    private int NearestNodeOfKind(int unitId, ResourceKind kind, bool nearOnly = false)
    {
        if (_world is null)
        {
            return -1;
        }

        List<Vector2>? drops = nearOnly && !_world.IsShip(unitId) ? DropOffsOf(_world.GetOwner(unitId), kind) : null;
        FixVector2 from = _world.GetPosition(unitId);
        var here = new Vector2(from.X.ToFloat(), from.Y.ToFloat());
        int nearest = -1;
        float best = 0f;
        for (int node = 0; node < _world.ResourceNodeCount; node++)
        {
            if (_world.GetNodeKind(node) != kind || !_world.MayGather(unitId, node))
            {
                continue;
            }

            FixVector2 at = _world.GetNodePosition(node);
            var spot = new Vector2(at.X.ToFloat(), at.Y.ToFloat());
            float cost = MapDistance(here, spot);
            if (drops is not null)
            {
                float drop = float.MaxValue;
                foreach (Vector2 place in drops)
                {
                    drop = MathF.Min(drop, MapDistance(place, spot));
                }

                if (drop > FarthestWork)
                {
                    continue;
                }

                // Every load is carried to the nearest drop-off and back: a tree beside the
                // town is worth more than one beside the citizen but far from any drop-off.
                cost += 2f * drop;
            }

            if (_world.IsFarmPlot(node))
            {
                // A free plot of its own is worth walking further for than a bush.
                cost /= 4f;
            }

            if (nearest < 0 || cost < best)
            {
                nearest = node;
                best = cost;
            }
        }

        return nearest;
    }

    /// <summary>Where a player's finished buildings take a load of one kind: towns take everything, granaries food.</summary>
    private List<Vector2> DropOffsOf(int player, ResourceKind kind)
    {
        var drops = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world!.IsAlive(id) || _world.GetOwner(id) != player || _world.IsUnderConstruction(id))
            {
                continue;
            }

            string name = _playUnits[id].Group.Model.Name;
            if (_world.IsSettlement(id) || name.Contains("Town Center", StringComparison.OrdinalIgnoreCase) || name.Contains("Capitol", StringComparison.OrdinalIgnoreCase)
                || (kind == ResourceKind.Food && name.Contains("Granary", StringComparison.OrdinalIgnoreCase)))
            {
                drops.Add(_playUnits[id].Current);
            }
        }

        return drops;
    }
}
