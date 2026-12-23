using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer air forces. From the first age with aircraft every build order has an airport, and
/// the airport trains a few planes: fighters (kinds that can hurt aircraft) against the enemy
/// aircraft the player has seen, bombers for the rest. The player's airports keep the planes that
/// come home, and the player sends them out itself: all of them at enemies near its buildings,
/// otherwise bombers together on the enemy building nearest home that it knows of, with the
/// fighters after enemy aircraft or along on the raid. A plane whose target is gone comes home,
/// and a badly hurt one lands to be mended. Before, a computer player's planes stayed in the
/// hangar all match (the army only sends soldiers standing idle, and a stored or circling plane
/// never is), and only a town with a large stock built an airport at all.
/// </summary>
public partial class TerrainView
{
    /// <summary>Planes ready in the hangars before a raid sets out (or all the player has, when fewer).</summary>
    private const int AirRaidLeast = 3;

    /// <summary>Share of its hit points under which a plane in the air comes home to be mended.</summary>
    private const float AirMendShare = 0.35f;

    /// <summary>Farthest from home, in tiles, fighters go after enemy aircraft (about half of what a tank of fuel flies).</summary>
    private const float AirReach = 60f;

    /// <summary>How far from a raid's target, in tiles, fighters with no aircraft to chase look for something of the enemy's to strafe.</summary>
    private const float AirEscortReach = 15f;

    /// <summary>
    /// Attack from which an aircraft counts as an atom bomber (the B-29's is 20,000, other bombers'
    /// 135-215): computer players do not train it.
    /// </summary>
    private const int DoomsdayAttack = 5000;

    private readonly List<int> _airReady = new();
    private readonly List<int> _airIdle = new();
    private readonly Dictionary<int, List<int>> _airOrders = new();

    /// <summary>Armed aircraft a computer player keeps: half the army it wants, at least two.</summary>
    private int AirForceWanted(int player) => Math.Max(2, ComputerArmySize(player) / 2);

    /// <summary>True for a kind of aircraft that can hurt aircraft of its own kind: a fighter, not a bomber or airship.</summary>
    private bool IsFighterType(int typeId) => _world!.TypeDamagePercent(typeId, typeId) > 0;

    /// <summary>
    /// The plane an airport trains next, or null: up to <see cref="AirForceWanted"/> armed aircraft
    /// of the kinds it makes; a fighter while there are fewer than the enemy aircraft seen (at most
    /// half the force, and one with two or more bombers), else a bomber. Of a class, the strongest
    /// (attack times hit points) it can pay for while keeping <paramref name="keep"/>.
    /// </summary>
    private Production? PlaneToTrain(int player, List<Production> makes, TrainCost keep)
    {
        if (_world is null)
        {
            return null;
        }

        int fighters = 0;
        int bombers = 0;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player || !_world.IsAircraft(id) || _world.GetAttackDamage(id) <= 0
                || !Makes(makes, _world.GetTypeId(id)))
            {
                continue;
            }

            if (IsFighterType(_world.GetTypeId(id)))
            {
                fighters++;
            }
            else
            {
                bombers++;
            }
        }

        int wanted = AirForceWanted(player);
        if (fighters + bombers >= wanted)
        {
            return null;
        }

        int enemyAircraft = EnemyAircraftSeen(player);
        bool fighter = fighters < Math.Min(enemyAircraft, (wanted / 2) + 1) || (fighters == 0 && bombers >= 2);
        Production? best = null;
        long bestStrength = 0;
        foreach (Production item in makes)
        {
            if (!_world.IsTypeAvailable(player, item.TypeId)
                || _resolveScenery?.Invoke(item.TypeId) is not { Attack: > 0 and < DoomsdayAttack, HitPoints: > 0 } model
                || IsFighterType(item.TypeId) != fighter || !CanPayKeeping(player, item.Cost, keep))
            {
                continue;
            }

            long strength = (long)model.Attack * model.HitPoints;
            if (strength > bestStrength)
            {
                bestStrength = strength;
                best = item;
            }
        }

        return best;
    }

    /// <summary>Armed enemy aircraft the player has seen in the last few minutes.</summary>
    private int EnemyAircraftSeen(int player)
    {
        int count = 0;
        if (_enemiesSeen.TryGetValue(player, out Dictionary<int, (int Type, int Tick)>? seen))
        {
            foreach ((int _, (int type, int _)) in seen)
            {
                count += _resolveScenery?.Invoke(type) is { Flies: true } ? 1 : 0;
            }
        }

        return count;
    }

    /// <summary>
    /// The plan entry for towers that shoot down aircraft (the USA, Russia and Germany build them;
    /// the others answer aircraft with the guns of the siege workshop, chosen as counters).
    /// </summary>
    private const string AntiAircraftTower = "Tower - AA";

    /// <summary>
    /// The anti-aircraft tower types ("Tower - AA" in the table), noted as the productions are
    /// read. The game shows them as "AA Flak Cannon", so the plan finds them by type: by name, no
    /// computer player ever built one.
    /// </summary>
    private readonly HashSet<int> _antiAircraftTowerTypes = new();

    /// <summary>
    /// Once the player has seen enemy aircraft: anti-aircraft towers early in its plan, one and one
    /// more for every three aircraft seen, up to four.
    /// </summary>
    private void AddAntiAircraft(int player, List<(string Name, int Count)> plan)
    {
        int seen = EnemyAircraftSeen(player);
        if (seen > 0)
        {
            plan.Insert(Math.Min(3, plan.Count), (AntiAircraftTower, Math.Min(4, 1 + (seen / 3))));
        }
    }

    /// <summary>The computer player's planes for one turn: see the class notes above.</summary>
    private void ComputerAir(int player)
    {
        if (_world is null)
        {
            return;
        }

        _airReady.Clear();
        _airIdle.Clear();
        int planes = 0;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                // Its airports keep the planes that come home: the player sends them out.
                if (_world.IsAirbase(id) && !_world.IsUnderConstruction(id) && !_world.KeepsAircraft(id))
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.KeepAircraft, new[] { id }, FixVector2.Zero, 1));
                }

                continue;
            }

            if (!_world.NeedsFuel(id) || _world.GetAttackDamage(id) <= 0)
            {
                continue;
            }

            planes++;
            if (_world.IsStowed(id))
            {
                if (!_world.IsWaitingToLaunch(id) && _world.GetFuelPermille(id) >= 1000 && !_world.IsOutOfBombs(id)
                    && _world.GetHitPoints(id) >= _world.GetMaxHitPoints(id))
                {
                    _airReady.Add(id);
                }

                continue;
            }

            if (!_world.IsFlying(id) || _world.IsFlyingHome(id))
            {
                continue;
            }

            if (_world.GetHitPoints(id) < _world.GetMaxHitPoints(id) * AirMendShare)
            {
                // Badly hurt: home to be mended.
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.LandAircraft, new[] { id }, FixVector2.Zero, -1));
                continue;
            }

            if (_world.GetTarget(id) < 0)
            {
                _airIdle.Add(id);
            }
        }

        if (_airReady.Count == 0 && _airIdle.Count == 0)
        {
            return;
        }

        FixVector2 homeAt = ComputerHome(player);
        var home = new Vector2(homeAt.X.ToFloat(), homeAt.Y.ToFloat());
        (int airThreat, int groundThreat) = AirThreats(player, home);
        bool defending = airThreat >= 0 || groundThreat >= 0;
        int raid = defending ? -1 : RaidTarget(player, home);

        // A raid sets out once enough planes are ready; planes already up join at once.
        bool launch = defending || _airReady.Count + _airIdle.Count >= Math.Min(AirRaidLeast, planes);
        _airOrders.Clear();
        foreach (int plane in _airIdle)
        {
            int target = AirTarget(player, plane, home, airThreat, groundThreat, raid);
            if (target >= 0)
            {
                OrderAir(plane, target);
            }
            else
            {
                // Nothing to do out there: back to the hangar.
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.LandAircraft, new[] { plane }, FixVector2.Zero, -1));
            }
        }

        if (launch)
        {
            foreach (int plane in _airReady)
            {
                int target = AirTarget(player, plane, home, airThreat, groundThreat, raid);
                if (target >= 0)
                {
                    OrderAir(plane, target);
                }
            }
        }

        foreach ((int target, List<int> list) in _airOrders)
        {
            if (list.Exists(_world.IsStowed))
            {
                GD.Print($"Computer player {player} sends {list.Count} plane{(list.Count == 1 ? string.Empty : "s")} {(defending ? "to defend against" : "to raid")} {_typeNames.GetValueOrDefault(_world.GetTypeId(target), "?").Trim()} of player {_world.GetOwner(target)} at {ClockText()}");
            }

            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, list.ToArray(), FixVector2.Zero, target));
        }
    }

    private void OrderAir(int plane, int target)
    {
        if (!_airOrders.TryGetValue(target, out List<int>? list))
        {
            list = new List<int>();
            _airOrders[target] = list;
        }

        list.Add(plane);
    }

    /// <summary>
    /// What one plane goes after: an enemy aircraft near home (fighters), an enemy near home it can
    /// hurt, then for a fighter an enemy aircraft within reach, then the raid's target (a fighter
    /// that cannot hurt it strafes something of the enemy's near it). -1 for nothing.
    /// </summary>
    private int AirTarget(int player, int plane, Vector2 home, int airThreat, int groundThreat, int raid)
    {
        bool fighter = IsFighterType(_world!.GetTypeId(plane));
        if (fighter && airThreat >= 0 && _world.CanHarm(plane, airThreat))
        {
            return airThreat;
        }

        if (groundThreat >= 0 && _world.CanHarm(plane, groundThreat))
        {
            return groundThreat;
        }

        if (airThreat >= 0 || groundThreat >= 0)
        {
            return -1;
        }

        int enemyPlane = fighter ? NearestKnown(player, plane, home, AirReach, aircraftOnly: true) : -1;
        if (enemyPlane >= 0)
        {
            return enemyPlane;
        }

        if (raid < 0 || _world.CanHarm(plane, raid))
        {
            return raid;
        }

        return NearestKnown(player, plane, _playUnits[raid].Current, AirEscortReach, aircraftOnly: false);
    }

    private static bool Makes(List<Production> makes, int typeId)
    {
        foreach (Production item in makes)
        {
            if (item.TypeId == typeId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The nearest enemy aircraft and the nearest other enemy unit the player sees near any of the places it guards; -1 for none.</summary>
    private (int Air, int Ground) AirThreats(int player, Vector2 home)
    {
        List<Vector2> guarded = GuardedPlaces(player, home);
        int air = -1;
        int ground = -1;
        float nearestAir = DefenceRange * DefenceRange;
        float nearestGround = nearestAir;
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building || !IsKnownEnemy(player, id))
            {
                continue;
            }

            bool flying = _world.IsAircraft(id);
            Vector2 at = _playUnits[id].Current;
            foreach (Vector2 place in guarded)
            {
                float distance = MapDistanceSquared(at, place);
                if (flying && distance < nearestAir)
                {
                    nearestAir = distance;
                    air = id;
                }
                else if (!flying && distance < nearestGround && !_world.IsGatherer(id))
                {
                    nearestGround = distance;
                    ground = id;
                }
            }
        }

        return (air, ground);
    }

    /// <summary>
    /// The enemy building a raid goes for: the one nearest home that the player knows of (not a wall
    /// section), those that train soldiers counted at two thirds of their distance. -1 for none.
    /// </summary>
    private int RaidTarget(int player, Vector2 home)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (!_playUnits[id].Building || !IsKnownEnemy(player, id) || _world.IsWallType(_world.GetTypeId(id)))
            {
                continue;
            }

            float distance = MapDistance(_playUnits[id].Current, home);
            if (_makes.TryGetValue(_world.GetTypeId(id), out List<Production>? makes) && makes.Count > 0)
            {
                distance *= 2f / 3f;
            }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = id;
            }
        }

        return best;
    }

    /// <summary>The nearest enemy unit (not a building; with <paramref name="aircraftOnly"/>, an aircraft in the air) the player sees within a reach of a point that the plane can hurt; -1 for none.</summary>
    private int NearestKnown(int player, int plane, Vector2 from, float reach, bool aircraftOnly)
    {
        int best = -1;
        float bestDistance = reach * reach;
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building || !IsKnownEnemy(player, id))
            {
                continue;
            }

            float distance = MapDistanceSquared(_playUnits[id].Current, from);
            if (distance < bestDistance && (!aircraftOnly || (_world.IsAircraft(id) && _world.IsFlying(id))) && _world.CanHarm(plane, id))
            {
                bestDistance = distance;
                best = id;
            }
        }

        return best;
    }
}
