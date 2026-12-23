using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Germany's Missile Base in the hands of a computer player. Before, no computer player ever put
/// one up. Now a German town in World War II with soldier buildings standing and half the base's
/// price in wood adds one to its plan; the base keeps a couple of missiles ready (V-1 buzz bombs,
/// and a V-2 when gold allows beside the saving), and each is launched at the known enemy
/// buildings it would hurt most: the spot where the most of them stand within its burst, town
/// centres and wonders counting more. Only what the player has seen is aimed at.
/// </summary>
public partial class TerrainView
{
    /// <summary>The name of the missile base's build plan entry.</summary>
    private const string MissileBaseEntry = "Missile Base";

    /// <summary>Missiles a computer player's base keeps ready (made or being made).</summary>
    private const int MissilesReady = 2;

    /// <summary>Weight a target spot must reach before a missile is spent on it (one building counts 1, a town centre 3).</summary>
    private const float MissileWorthAtLeast = 3f;

    /// <summary>The missile base types, noted as the productions are read.</summary>
    private readonly HashSet<int> _missileBaseTypes = new();

    /// <summary>The missile base the player's citizens can put up now, or null.</summary>
    private Production? MissileBaseOf(int player, List<Production> can) =>
        can.Find(item => _missileBaseTypes.Contains(item.TypeId) && _world!.IsTypeAvailable(player, item.TypeId));

    /// <summary>
    /// A missile base at the end of the plan for a player who can put one up, has none, has
    /// buildings that train soldiers, and holds half its price in wood.
    /// </summary>
    private void AddMissileBase(int player, List<Production> can, Dictionary<int, int> have, List<(string Name, int Count)> plan)
    {
        Production? site = MissileBaseOf(player, can);
        if (site is null || have.GetValueOrDefault(site.TypeId) > 0 || !HasSoldierMaker(player)
            || _world!.GetStockpile(player, ResourceKind.Wood) * 2 < site.Cost.Wood)
        {
            return;
        }

        plan.Add((MissileBaseEntry, 1));
    }

    /// <summary>
    /// The missile a base should make next: none while it holds <see cref="MissilesReady"/>;
    /// otherwise the strongest it can pay for while keeping <paramref name="keep"/>.
    /// </summary>
    private Production? MissileToMake(int player, int missileBase, List<Production> makes, TrainCost keep)
    {
        int held = 0;
        foreach ((_, int count) in _world!.GetStoredMissiles(missileBase))
        {
            held += count;
        }

        if (held >= MissilesReady)
        {
            return null;
        }

        Production? best = null;
        foreach (Production item in makes)
        {
            if (_world.IsTypeAvailable(player, item.TypeId) && CanPayKeeping(player, item.Cost, keep)
                && _resolveScenery?.Invoke(item.TypeId) is { Attack: > 0 } missile
                && (best is null || missile.Attack > (_resolveScenery?.Invoke(best.TypeId)?.Attack ?? 0)))
            {
                best = item;
            }
        }

        return best;
    }

    /// <summary>Launches a ready missile from each of the player's bases at the best target it knows of, if any is worth one.</summary>
    private void ComputerRockets(int player)
    {
        if (_world is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            if (!_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player || !_world.IsMissileBase(id)
                || _world.IsUnderConstruction(id))
            {
                continue;
            }

            int missileType = -1;
            int strongest = -1;
            foreach ((int type, int count) in _world.GetStoredMissiles(id))
            {
                int attack = _resolveScenery?.Invoke(type)?.Attack ?? 0;
                if (count > 0 && attack > strongest)
                {
                    strongest = attack;
                    missileType = type;
                }
            }

            if (missileType < 0 || MissileTarget(player, _world.GetMissileBlastRadius(missileType).ToFloat()) is not { } target)
            {
                continue;
            }

            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.LaunchMissile, new[] { id },
                new FixVector2(Fix64.FromInt((int)MathF.Floor(target.X)) + Fix64.FromRatio(1, 2), Fix64.FromInt((int)MathF.Floor(target.Y)) + Fix64.FromRatio(1, 2)), missileType));
            GD.Print($"Computer player {player} launches a missile at {target.X:0},{target.Y:0} at {ClockText()}");
        }
    }

    /// <summary>
    /// The known enemy building whose spot, hit by a burst of the given reach, would hurt the most
    /// enemy buildings (a town centre or wonder counting three); null when none is worth <see cref="MissileWorthAtLeast"/>.
    /// </summary>
    private Vector2? MissileTarget(int player, float reach)
    {
        var known = new List<(Vector2 At, float Weight)>();
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building && !_world.IsWallType(_world.GetTypeId(id)) && IsKnownEnemy(player, id))
            {
                bool prize = _wonderTypes.Contains(_world.GetTypeId(id)) || _world.IsSettlement(id)
                    || (_typeNames.GetValueOrDefault(_world.GetTypeId(id))?.Contains("Town Center", StringComparison.OrdinalIgnoreCase) ?? false);
                known.Add((_playUnits[id].Current, prize ? 3f : 1f));
            }
        }

        Vector2? best = null;
        float bestWeight = MissileWorthAtLeast - 0.01f;
        float reachSquared = reach * reach;
        foreach ((Vector2 at, _) in known)
        {
            float weight = 0f;
            foreach ((Vector2 other, float otherWeight) in known)
            {
                weight += MapDistanceSquared(at, other) <= reachSquared ? otherWeight : 0f;
            }

            if (weight > bestWeight)
            {
                bestWeight = weight;
                best = at;
            }
        }

        return best;
    }
}
