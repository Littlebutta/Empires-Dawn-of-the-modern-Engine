using System;
using System.Collections.Generic;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players train soldiers against the enemy army they have seen. Each kind a building can
/// train is weighed by how many of those enemy soldiers one of it would bring down before it falls
/// (attack, reload, hit points, the family damage table and armour on both sides), for its price.
/// Only soldiers the player has seen count, remembered for a few minutes, as a person would; with
/// none seen yet, the building trains as before.
/// </summary>
public partial class TerrainView
{
    /// <summary>How long a computer player remembers an enemy soldier it saw, in seconds.</summary>
    private const int EnemySeenMemorySeconds = 240;

    /// <summary>Enemy soldiers a computer player must have seen before it trains against them.</summary>
    private const int CounterLeastSeen = 3;

    /// <summary>The lowest difficulty whose computer players train against what they have seen (the two easiest do not, which is kinder to a beginner).</summary>
    private const int CounterLeastDifficulty = 2;

    /// <summary>Longest a soldier is counted on to stand, in seconds (against an army that cannot hurt it at all).</summary>
    private const double CounterLongestStand = 600.0;

    /// <summary>For each computer player, the enemy soldiers it has seen: unit, its type and the tick it was last seen.</summary>
    private readonly Dictionary<int, Dictionary<int, (int Type, int Tick)>> _enemiesSeen = new();

    private readonly List<int> _enemiesForgotten = new();
    private readonly Dictionary<int, int> _counterArmy = new();

    /// <summary>Notes the enemy soldiers the player sees now and forgets those not seen for a while.</summary>
    private void NoteEnemySoldiers(int player)
    {
        if (_world is null)
        {
            return;
        }

        if (!_enemiesSeen.TryGetValue(player, out Dictionary<int, (int Type, int Tick)>? seen))
        {
            seen = new Dictionary<int, (int Type, int Tick)>();
            _enemiesSeen[player] = seen;
        }

        int now = _world.Tick;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.Building || unit.Gone || !_world.IsAlive(id) || _world.IsGatherer(id) || _world.IsShip(id)
                || _world.GetAttackDamage(id) <= 0 || !IsKnownEnemy(player, id))
            {
                continue;
            }

            seen[id] = (_world.GetTypeId(id), now);
        }

        int forget = now - (EnemySeenMemorySeconds * SimWorld.TicksPerSecond);
        _enemiesForgotten.Clear();
        foreach ((int id, (int _, int tick)) in seen)
        {
            if (tick < forget)
            {
                _enemiesForgotten.Add(id);
            }
        }

        foreach (int id in _enemiesForgotten)
        {
            seen.Remove(id);
        }
    }

    /// <summary>
    /// The soldier of those a building trains that does most against the enemy army the player has
    /// seen, for its price, among those it can pay for while keeping <paramref name="keep"/>; null
    /// when it has seen too few enemy soldiers or none of the kinds can fight.
    /// </summary>
    private Production? CounterSoldier(int player, List<Production> makes, TrainCost keep)
    {
        if (_world is null || ComputerDifficulty < CounterLeastDifficulty
            || !_enemiesSeen.TryGetValue(player, out Dictionary<int, (int Type, int Tick)>? seen) || seen.Count < CounterLeastSeen)
        {
            return null;
        }

        _counterArmy.Clear();
        foreach ((int _, (int type, int _)) in seen)
        {
            _counterArmy[type] = _counterArmy.GetValueOrDefault(type) + 1;
        }

        Production? best = null;
        double bestValue = 0.0;
        foreach (Production item in makes)
        {
            if (!_world.IsTypeAvailable(player, item.TypeId) || !CanPayKeeping(player, item.Cost, keep)
                || _resolveScenery?.Invoke(item.TypeId) is not { Attack: > 0, HitPoints: > 0 } model)
            {
                continue;
            }

            double value = CounterStrength(item.TypeId, model, _counterArmy) / Math.Max(1, Total(item.Cost));
            if (value > bestValue)
            {
                bestValue = value;
                best = item;
            }
        }

        return best;
    }

    /// <summary>
    /// About how many soldiers of the army one soldier of the type brings down before it falls:
    /// what it takes from them a second (each kind by its share of the army) times how long it
    /// stands against what they deal it. A shot from afar counts for up to half as much again.
    /// </summary>
    private double CounterStrength(int typeId, SceneryModel model, Dictionary<int, int> army)
    {
        double downs = 0.0;
        double hurt = 0.0;
        int counted = 0;
        double reload = Math.Max(0.5, model.ReloadSeconds);
        foreach ((int enemyType, int count) in army)
        {
            if (_resolveScenery?.Invoke(enemyType) is not { HitPoints: > 0 } enemy)
            {
                continue;
            }

            downs += count * (TypeBlow(typeId, enemyType, model.Attack) / reload) / enemy.HitPoints;
            hurt += count * TypeBlow(enemyType, typeId, enemy.Attack) / Math.Max(0.5, enemy.ReloadSeconds);
            counted += count;
        }

        if (counted == 0)
        {
            return 0.0;
        }

        downs /= counted;
        hurt /= counted;
        double stands = Math.Min(CounterLongestStand, model.HitPoints / Math.Max(hurt, 1e-6));
        double reach = 1.0 + (Math.Clamp(model.AttackRange, 0f, 8f) / 16.0);
        return downs * stands * reach;
    }

    /// <summary>One blow of a soldier of one type on one of another: its attack, the family table's share, less armour.</summary>
    private int TypeBlow(int attackerType, int targetType, int attack)
    {
        int share = attack * _world!.TypeDamagePercent(attackerType, targetType) / 100;
        return share <= 0 ? 0 : _world.AfterArmour(attackerType, targetType, share);
    }
}
