using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Two things a town does that computer players did not: ring the Town Bell when an enemy army
/// is at the door and its own soldiers are too few (and send everyone back to work once the
/// danger is gone), and spread out: a Settlement by good gold, stone or wood away from home,
/// filled with six citizens so that it becomes a Town Centre, as the manual describes.
/// </summary>
public partial class TerrainView
{
    /// <summary>Enemy soldiers near home that make a computer player ring the bell when its own are fewer.</summary>
    private const int BellThreat = 4;

    /// <summary>
    /// The fewest citizens counted as an even match for one raider: as many as die together with
    /// it when they fight (their count squared times hit points times blow after armour equals the
    /// raider's hit points times its blow, as a melee goes).
    /// </summary>
    private const int MilitiaPerRaider = 3;

    /// <summary>Halves of an even match a town with houses to hide in must have at hand before its citizens fight instead of ringing the bell (twice: two or three of them die).</summary>
    private const int MilitiaHalvesWithHouses = 4;

    /// <summary>The same for a town with no houses (the Franks): 1.5 times wins, dearly, where standing at work they would only be cut down one by one.</summary>
    private const int MilitiaHalvesWithoutHouses = 3;

    /// <summary>Times an even match sent at each raider when there are hands to spare.</summary>
    private const int MilitiaSurplus = 3;

    /// <summary>Citizens a computer player has before it founds a first new town, and for each one after.</summary>
    private const int CitizensPerTown = 20;

    /// <summary>The most towns (Town Centres, Settlements and Capitols) a computer player keeps.</summary>
    private const int MostComputerTowns = 4;

    /// <summary>How near and how far from home a new town may be, and how far from any building already standing, in tiles.</summary>
    private const float NearestTown = 16f;
    private const float FarthestTown = 48f;
    private const float TownGap = 14f;

    /// <summary>
    /// How far from a Town Centre, Settlement or Capitol a mine counts as near, in tiles. Citizens
    /// carry 10 at a time, so a miner who walks further spends more time on the road than at work.
    /// </summary>
    private const float NearMine = 12f;

    /// <summary>How far from home a town may go for gold when its mines are full.</summary>
    private const float FarthestOreTown = 64f;

    /// <summary>The longest a computer player's citizens shelter before they go back to work, and how long it then waits before it rings again.</summary>
    private const int BellTicks = 60 * SimWorld.TicksPerSecond;

    /// <summary>When each computer player last rang the bell.</summary>
    private readonly Dictionary<int, int> _bellRungAt = new();

    /// <summary>When and by what each computer player last founded a town.</summary>
    private readonly Dictionary<int, (int Tick, Vector2 At)> _lastFounded = new();

    /// <summary>How long before a town is founded again by the spot of the last one (when that one did not stand).</summary>
    private const int FoundAgainTicks = 5 * 60 * SimWorld.TicksPerSecond;

    /// <summary>For each settlement a computer player is filling, the citizens sent into it.</summary>
    private readonly Dictionary<int, List<int>> _settlersSent = new();

    /// <summary>The match clock, minutes and seconds, for the log.</summary>
    private string ClockText()
    {
        int seconds = (_world?.Tick ?? 0) / SimWorld.TicksPerSecond;
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>A new match: no settlements are being filled.</summary>
    private void ResetComputerTowns()
    {
        _settlersSent.Clear();
        _lastFounded.Clear();
        _herdHome.Clear();
        _herdPick.Clear();
        _herdUpgradeTick.Clear();
        _computerEpochs.Clear();
        _computerMonsoonTick.Clear();
        _computerSaving.Clear();
        _computerSavingFor.Clear();
        _dockSearchAfter.Clear();
        _siteSends.Clear();
        _scoutAfter.Clear();
        _crossings.Clear();
        _wantsDock.Clear();
        _wantsFarms.Clear();
        _bellRungAt.Clear();
        _enemiesSeen.Clear();
        _counterWaitSince.Clear();
        _ownSoldierKinds.Clear();
        _noRoomUntil.Clear();
    }

    /// <summary>The finished buildings a computer player's bell watches over (reused between thinks).</summary>
    private readonly List<Vector2> _bellPlaces = new();

    /// <summary>
    /// Rings the Town Bell when known enemy soldiers at one of the player's towns outnumber its own
    /// soldiers there and are cutting down its citizens, or come in force (<see cref="BellThreat"/>
    /// or more) where at least as many citizens work, unless the citizens there can beat them (then
    /// they fight). Sends the citizens back to work when no enemy is near any building of the
    /// player's or its soldiers there are as many as the enemy's, or after a minute at most (a town
    /// under siege that hid for good would starve), not ringing again for another minute.
    /// </summary>
    /// <remarks>
    /// Every finished building counts, not only the first: six English knights killed 25 Korean
    /// citizens at a gold settlement 28 tiles from home while the bell stayed silent, and a raid
    /// smaller than <see cref="BellThreat"/> was never answered at all.
    /// </remarks>
    private void ComputerBell(int player)
    {
        if (_world is null)
        {
            return;
        }

        _bellPlaces.Clear();
        bool houses = false;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == player && _playUnits[id].Building && !_world.IsUnderConstruction(id)
                && !_world.IsWallType(_world.GetTypeId(id)))
            {
                _bellPlaces.Add(_playUnits[id].Current);
                houses |= _world.IsBellHouse(id);
            }
        }

        if (_bellPlaces.Count == 0)
        {
            return;
        }

        // Armed enemy soldiers near any of the player's buildings.
        float reach = DefenceRange * DefenceRange;
        var near = new List<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _playUnits[id].Building || _world.IsStowed(id) || _world.GetOwner(id) == player
                || _world.IsGatherer(id) || _world.GetAttackDamage(id) <= 0 || !IsKnownEnemy(player, id))
            {
                continue;
            }

            Vector2 at = _playUnits[id].Current;
            foreach (Vector2 place in _bellPlaces)
            {
                if (MapDistanceSquared(place, at) <= reach)
                {
                    near.Add(id);
                    break;
                }
            }
        }

        // Judged where most of them are: the enemy with the most others within reach of it.
        Vector2 spot = Vector2.Zero;
        int most = -1;
        foreach (int id in near)
        {
            Vector2 at = _playUnits[id].Current;
            int others = 0;
            foreach (int other in near)
            {
                if (MapDistanceSquared(_playUnits[other].Current, at) <= reach)
                {
                    others++;
                }
            }

            if (others > most || (others == most && AttacksPlayer(id, player)))
            {
                most = others;
                spot = at;
            }
        }

        int enemies = 0;
        int guards = 0;
        int workers = 0;
        var raiders = new List<int>();
        var hands = new List<int>();
        var fighting = new Dictionary<int, int>();
        if (near.Count > 0)
        {
            foreach (int id in near)
            {
                if (MapDistanceSquared(_playUnits[id].Current, spot) <= reach)
                {
                    enemies++;
                    raiders.Add(id);
                }
            }

            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (!_world.IsAlive(id) || _playUnits[id].Building || _world.IsStowed(id) || _world.GetOwner(id) != player)
                {
                    continue;
                }

                if (_world.IsGatherer(id) && _world.GetTarget(id) is int foe and >= 0)
                {
                    fighting[foe] = fighting.GetValueOrDefault(foe) + 1;
                }

                if (MapDistanceSquared(_playUnits[id].Current, spot) > reach)
                {
                    continue;
                }

                if (!_world.IsGatherer(id))
                {
                    if (_world.GetAttackDamage(id) > 0)
                    {
                        guards++;
                    }

                    continue;
                }

                if (!_world.IsShip(id))
                {
                    workers++;
                }

                if (_world.GetAttackDamage(id) > 0 && !_world.IsShip(id) && _world.GetTarget(id) < 0)
                {
                    hands.Add(id);
                }
            }
        }

        bool rung = _world.HasRungBell(player);
        bool cutting = raiders.Exists(raider => AttacksPlayer(raider, player) && _world.IsGatherer(_world.GetTarget(raider)) && !_world.IsShip(_world.GetTarget(raider)));
        if (!rung && raiders.Count > 0 && hands.Count > 0)
        {
            // Citizens fight raiders they can beat. An even match is as many citizens as die
            // together with the raider: five Korean citizens for a 595 hit point English knight
            // that kills one in eight blows, four French ones for a Chinese cavalryman, three for
            // an archer. Set against each other in the simulation, citizens walking in from their
            // work lose even matches outright (they arrive one by one); at 1.5 times they win but
            // lose about as many as an even match; at twice, two or three; at three times, one or
            // two. So a town with houses fights at twice an even match and otherwise rings the
            // bell; one without (the Franks) fights at 1.5 times, since standing at work its
            // citizens would only be cut down one by one. Up to three times go at each raider.
            // Those already at a raider count toward it (the routine runs every few seconds, and
            // sent more each time until a whole French town chased one knight).
            int sample = hands[0];
            int halves = houses ? MilitiaHalvesWithHouses : MilitiaHalvesWithoutHouses;
            var wanted = new List<(int Raider, int Count)>();
            int needed = 0;
            int engaged = 0;
            foreach (int raider in raiders)
            {
                long theirs = _world.GetHitPoints(raider) * (long)Math.Max(1, Blow(raider, sample));
                long ours = (long)Math.Max(1, _world.GetHitPoints(sample)) * Math.Max(1, Blow(sample, raider));
                int even = Math.Max(MilitiaPerRaider, (int)Math.Ceiling(Math.Sqrt(theirs / (double)ours)));
                int already = fighting.GetValueOrDefault(raider);
                needed += ((halves * even) + 1) / 2;
                engaged += already;
                wanted.Add((raider, Math.Max(0, (MilitiaSurplus * even) - already)));
            }

            if (needed <= hands.Count + engaged)
            {
                foreach ((int raider, int more) in wanted)
                {
                    if (more == 0 || hands.Count == 0 || (!AttacksPlayer(raider, player) && !fighting.ContainsKey(raider)))
                    {
                        continue;
                    }

                    Vector2 at = _playUnits[raider].Current;
                    hands.Sort((a, b) => MapDistanceSquared(_playUnits[a].Current, at).CompareTo(MapDistanceSquared(_playUnits[b].Current, at)));
                    int[] militia = hands.GetRange(0, Math.Min(more, hands.Count)).ToArray();
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, militia, FixVector2.Zero, raider));
                    hands.RemoveRange(0, militia.Length);
                }

                return;
            }
        }

        int since = _bellRungAt.TryGetValue(player, out int rangAt) ? _world.Tick - rangAt : int.MaxValue;
        // Only for a raid on citizens: soldiers at an outlying mine or wall with no one at work
        // there rang it every two minutes and kept a whole English town indoors half the match.
        // (The Franks have no houses to shelter in, so they never ring it; their citizens still fight.)
        if (!rung && houses && ((enemies >= BellThreat && workers >= BellThreat) || cutting) && enemies > guards && since > 2 * BellTicks)
        {
            _bellRungAt[player] = _world.Tick;
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, 1));
            GD.Print($"Computer player {player} rings the Town Bell at {ClockText()}: {enemies} enemy soldiers near its town against {guards}");
        }
        else if (rung && (enemies == 0 || guards >= enemies || since > BellTicks))
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, 0));
            GD.Print($"Computer player {player} sends its citizens back to work at {ClockText()}");
        }
    }

    /// <summary>What one blow of the attacker does to the target: its attack, the damage table's share, less armour.</summary>
    private int Blow(int attacker, int target) =>
        _world!.AfterArmour(_world.GetTypeId(attacker), _world.GetTypeId(target), _world.GetAttackDamage(attacker) * _world.DamagePercent(attacker, target) / 100);

    /// <summary>True when the unit is fighting something of the player's.</summary>
    private bool AttacksPlayer(int unit, int player)
    {
        int target = _world!.GetTarget(unit);
        return target >= 0 && target < _playUnits.Count && _world.IsAlive(target) && _world.GetOwner(target) == player;
    }

    /// <summary>
    /// Fills the player's unfinished settlements with citizens, or founds a new one when the town
    /// has grown enough. True when it gave a building order this turn.
    /// </summary>
    private bool ComputerExpand(int player, TrainCost reserve, Dictionary<ResourceKind, int> workers)
    {
        if (_world is null || _world.HasRungBell(player))
        {
            return false;
        }

        int towns = 0;
        var buildings = new List<Vector2>();
        var drops = new List<Vector2>();
        Vector2? home = null;
        var citizens = new List<int>();
        List<Production>? can = null;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                if (_world.IsUnderConstruction(id))
                {
                    // One thing at a time: a building going up is finished first (not a wall
                    // section, which goes up beside everything else, nor a site given up on).
                    if (_world.IsWallType(_world.GetTypeId(id)) || _siteSends.GetValueOrDefault(id) >= SiteSendsBeforeGivingUp)
                    {
                        continue;
                    }

                    return false;
                }

                buildings.Add(_playUnits[id].Current);
                home ??= _playUnits[id].Current;
                string name = _playUnits[id].Group.Model.Name;
                if (_world.IsSettlement(id) || name.Contains("Town Center", StringComparison.OrdinalIgnoreCase) || name.Contains("Capitol", StringComparison.OrdinalIgnoreCase))
                {
                    towns++;
                    drops.Add(_playUnits[id].Current);
                }

                continue;
            }

            if (_world.IsGatherer(id) && !_world.IsShip(id) && !_world.IsStowed(id) && !_world.IsConstructing(id))
            {
                citizens.Add(id);
                if (can is null && _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? makes) && makes.Count > 0)
                {
                    can = makes;
                }
            }
        }

        if (home is null)
        {
            return false;
        }

        // A settlement standing ready: six citizens go in (those nearest it), and it becomes a Town Centre.
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player || !_world.IsSettlement(id) || _world.IsUnderConstruction(id))
            {
                continue;
            }

            if (!_settlersSent.TryGetValue(id, out List<int>? sent))
            {
                sent = new List<int>();
                _settlersSent[id] = sent;
            }

            // Still counted while on the way in (the sim's boarding order): one given other work, or
            // inside, is not.
            sent.RemoveAll(unit => !_world.IsAlive(unit) || _world.IsStowed(unit) || _world.GetBoardingTarget(unit) != id);
            int wanted = SimWorld.SettlementCitizens - _world.GetSettlers(id) - sent.Count;
            Vector2 at = _playUnits[id].Current;
            citizens.RemoveAll(sent.Contains);
            citizens.Sort((a, b) => MapDistanceSquared(_playUnits[a].Current, at).CompareTo(MapDistanceSquared(_playUnits[b].Current, at)));
            var going = new List<int>();
            foreach (int unit in citizens)
            {
                if (going.Count >= wanted)
                {
                    break;
                }

                // Not one on its way into somewhere else, nor one on other land (it would walk to
                // the shore facing the settlement and stand there for good).
                if (_world.GetBoardingTarget(unit) < 0 && _world.MayRide(unit, id) && _world.CanReachSite(unit, _world.GetTypeId(id), _world.GetPosition(id)))
                {
                    going.Add(unit);
                }
            }

            if (going.Count > 0)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Board, going.ToArray(), FixVector2.Zero, id));
                sent.AddRange(going);
                GD.Print($"Computer player {player} sends {going.Count} citizens into its settlement at {ClockText()} ({_world.GetSettlers(id)} inside)");
                return true;
            }

            // Not enough citizens left to fill it: nothing new is founded meanwhile.
            return false;
        }

        // Miners beyond what the mines near a town take walk far with each load of ten: a new
        // town by a mine then comes at half the citizens.
        ResourceKind? cramped = null;
        foreach (ResourceKind mined in new[] { ResourceKind.Gold, ResourceKind.Stone })
        {
            if (workers.GetValueOrDefault(mined) > 0 && workers.GetValueOrDefault(mined) >= NearMineRoom(player, mined, drops))
            {
                cramped ??= mined;
            }
        }

        int perTown = cramped is null ? CitizensPerTown : CitizensPerTown / 2;
        if (can is null || towns >= MostComputerTowns || citizens.Count < perTown * towns)
        {
            return false;
        }

        // Nations without a Settlement (China) put up a Town Centre itself.
        Production? settlement = can.Find(item => item.Name.Contains("Settlement", StringComparison.OrdinalIgnoreCase) && _world.IsTypeAvailable(player, item.TypeId))
            ?? can.Find(item => item.Name.Contains("Town Center", StringComparison.OrdinalIgnoreCase) && _world.IsTypeAvailable(player, item.TypeId));
        if (settlement is null)
        {
            return false;
        }

        // The richest seen gold, stone or wood away from home and from every building of anyone.
        var others = new List<Vector2>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _playUnits[id].Building && _world.GetOwner(id) != player && IsKnownEnemy(player, id))
            {
                others.Add(_playUnits[id].Current);
            }
        }

        // A town short of ore goes to that ore when any is known: a mine further off beats wood
        // nearer (an Empire Builder rusher founded three towns by trees and kept 6 miners on
        // its one mine, short of gold for the next age with 4,000 food in store).
        int best = -1;
        // Early (at half the citizens a town wants), only for the ore.
        int passes = cramped is not null && citizens.Count < CitizensPerTown * towns ? 1 : 2;
        for (int pass = cramped is null ? 1 : 0; pass < passes && best < 0; pass++)
        {
            best = BestTownSpot(player, home.Value, buildings, others, pass == 0 ? cramped : null, cramped);
            if (pass == 0 && best < 0)
            {
                // None seen: a soldier goes to look meanwhile.
                ScoutForTown(player, home.Value);
            }
        }

        if (best < 0)
        {
            // Nowhere known for a town: one soldier goes to look (a Turtle's army never leaves
            // home, and its town never saw any land for a second one).
            ScoutForTown(player, home.Value);
            return false;
        }

        // Not under fire, and not again where the last one was lost: a town under attack paid
        // for five settlements on one spot in seven minutes, each torn down before it stood.
        FixVector2 bestAt = _world.GetNodePosition(best);
        var bestSpot = new Vector2(bestAt.X.ToFloat(), bestAt.Y.ToFloat());
        if (EnemiesNear(player, home.Value, DefenceRange) || EnemiesNear(player, bestSpot, TownGap)
            || (_lastFounded.TryGetValue(player, out (int Tick, Vector2 At) last)
                && _world.Tick - last.Tick < FoundAgainTicks && MapDistance(last.At, bestSpot) < TownGap))
        {
            return false;
        }

        // A town out of room at its mines does not keep the age saving back from a new town:
        // the saving waits on that mine's ore. Short of the price, the town saves for it (the
        // plan waits, as it does for its own buildings): a town that spent every load of wood
        // as it came in never had the price of a second town in 20 minutes.
        if (!CanPayKeeping(player, settlement.Cost, cramped is null ? reserve : default))
        {
            _computerSaving[player] = settlement.Cost with { Milliseconds = 0 };
            _computerSavingFor[player] = "Settlement";
            return true;
        }

        FixVector2 near = _world.GetNodePosition(best);
        var centre = new Vector2(near.X.ToFloat(), near.Y.ToFloat());
        Vector2 toward = (home.Value - centre).Normalized();
        for (int ring = 3; ring <= 6; ring++)
        {
            for (int step = 0; step < 12; step++)
            {
                // Start on the side that faces home, so that the town stands between its people and the work.
                float angle = Mathf.Atan2(toward.Y, toward.X) + ((step % 2 == 0 ? 1 : -1) * ((step + 1) / 2) * Mathf.Tau / 12f);
                var spot = new FixVector2(
                    Fix64.FromInt((int)MathF.Floor(centre.X + (MathF.Cos(angle) * ring))) + Fix64.FromRatio(1, 2),
                    Fix64.FromInt((int)MathF.Floor(centre.Y + (MathF.Sin(angle) * ring))) + Fix64.FromRatio(1, 2));
                // Checked where the order will put it: the sim snaps a building to its grid.
                spot = _world.SnapBuildingPosition(settlement.TypeId, spot);
                if (!_world.CanPlaceBuilding(settlement.TypeId, spot))
                {
                    continue;
                }

                var target = new Vector2(spot.X.ToFloat(), spot.Y.ToFloat());
                citizens.Sort((a, b) => MapDistanceSquared(_playUnits[a].Current, target).CompareTo(MapDistanceSquared(_playUnits[b].Current, target)));
                if (!_world.CanReachSite(citizens[0], settlement.TypeId, spot))
                {
                    continue;
                }

                int[] builders = citizens.GetRange(0, Math.Min(3, citizens.Count)).ToArray();
                _computerSaving.Remove(player);
                _computerSavingFor.Remove(player);
                _lastFounded[player] = (_world.Tick, bestSpot);
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, builders, spot, settlement.TypeId));
                GD.Print($"Computer player {player} founds a settlement by the {_world.GetNodeKind(best)} {MapDistance(target, home.Value):0} tiles from home at {ClockText()} ({towns} towns, {citizens.Count} citizens)");
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The richest seen gold, stone or wood for a new town: away from home and from every
    /// building of anyone, of <paramref name="only"/> when given; -1 for none.
    /// </summary>
    private int BestTownSpot(int player, Vector2 home, List<Vector2> buildings, List<Vector2> others, ResourceKind? only, ResourceKind? cramped)
    {
        int best = -1;
        float bestScore = float.MaxValue;
        for (int node = 0; node < _nodeObjects.Count; node++)
        {
            int amount = _world!.GetNodeAmount(node);
            ResourceKind kind = _world.GetNodeKind(node);
            if (amount <= 0 || _world.IsWaterNode(node) || kind is not (ResourceKind.Gold or ResourceKind.Stone or ResourceKind.Wood)
                || (only is not null && kind != only))
            {
                continue;
            }

            FixVector2 spot = _world.GetNodePosition(node);
            var at = new Vector2(spot.X.ToFloat(), spot.Y.ToFloat());
            // Gold is worth a longer way (every age and most technologies ask for it): on an
            // Empire Builder map a town's second gold mine can lie 55 tiles out.
            float fromHome = MapDistance(at, home);
            if (fromHome < NearestTown || fromHome > (only == ResourceKind.Gold ? FarthestOreTown : FarthestTown) || !_world.IsTileExplored(player, (int)MathF.Floor(at.X), (int)MathF.Floor(at.Y))
                || AnyCloser(buildings, at, TownGap) || AnyCloser(others, at, TownGap * 1.5f))
            {
                continue;
            }

            // Mines first, then the nearest.
            float score = fromHome + (kind == ResourceKind.Wood ? 20f : 0f) + (cramped is not null && kind != cramped ? 20f : 0f);
            if (score < bestScore)
            {
                bestScore = score;
                best = node;
            }
        }

        return best;
    }

    /// <summary>True when a point lies nearer than a distance to any of some places (a loop: a lambda here was made once for each node of the map).</summary>
    private bool AnyCloser(List<Vector2> places, Vector2 at, float distance)
    {
        foreach (Vector2 place in places)
        {
            if (MapDistance(place, at) < distance)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when a point lies within a distance of any of some places.</summary>
    private bool AnyWithin(List<Vector2> places, Vector2 at, float distance)
    {
        foreach (Vector2 place in places)
        {
            if (MapDistance(place, at) <= distance)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>How many of a player's citizens the mines of one kind near its towns take at a time.</summary>
    private int NearMineRoom(int player, ResourceKind kind, List<Vector2> drops)
    {
        int room = 0;
        for (int node = 0; node < _world!.ResourceNodeCount; node++)
        {
            if (_world.GetNodeKind(node) != kind || _world.GetNodeAmount(node) <= 0 || _world.IsWaterNode(node))
            {
                continue;
            }

            FixVector2 spot = _world.GetNodePosition(node);
            var at = new Vector2(spot.X.ToFloat(), spot.Y.ToFloat());
            if (AnyWithin(drops, at, NearMine))
            {
                room += _world.GatherersAllowedAt(node, player);
            }
        }

        return room;
    }

    /// <summary>When each computer player may next send a scout to look for land for a town.</summary>
    private readonly Dictionary<int, int> _scoutAfter = new();

    /// <summary>Sends one idle soldier of the player toward land it has not seen, at most once in 90 seconds.</summary>
    private void ScoutForTown(int player, Vector2 home)
    {
        if (_world is null || _scoutAfter.GetValueOrDefault(player) > _world.Tick || FindUnexplored(player, home) is not { } look)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && !_world.IsGatherer(id) && !_world.IsShip(id)
                && !_world.IsStowed(id) && !_world.IsMoving(id) && _world.GetTarget(id) < 0 && _world.GetAttackDamage(id) > 0)
            {
                _scoutAfter[player] = _world.Tick + (90 * SimWorld.TicksPerSecond);
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Move, new[] { id },
                    new FixVector2(Fix64.FromInt((int)look.X) + Fix64.FromRatio(1, 2), Fix64.FromInt((int)look.Y) + Fix64.FromRatio(1, 2)), -1));
                return;
            }
        }
    }
}
