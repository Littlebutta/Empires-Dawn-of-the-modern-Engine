using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players and the University's classified projects: they buy them when they have
/// money to spare and use them as a person would, only on what they can see.
/// </summary>
public partial class TerrainView
{
    /// <summary>Known enemies that must stand together before a computer player spends a project on them.</summary>
    private const int ProjectCrowd = 4;

    /// <summary>How far around a unit its neighbours count as one crowd, in tiles.</summary>
    private const float CrowdRadius = 4f;

    /// <summary>
    /// Buys one classified project at an idle University when the player could pay for it twice
    /// over and still keep its savings for the next age, then uses the projects it holds where
    /// they do the most good.
    /// </summary>
    private void ComputerProjects(int player, bool threatened, TrainCost reserve)
    {
        if (_world is null)
        {
            return;
        }

        var held = new List<Research>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player
                || !_researchAt.TryGetValue(_world.GetTypeId(id), out List<Research>? researches))
            {
                continue;
            }

            foreach (Research item in researches)
            {
                if (item.Effect is { Kind: ResearchEffectKind.Project } && _world.GetInnovationsHeld(player, item.Id) > 0 && !held.Contains(item))
                {
                    held.Add(item);
                }
            }

            if (_world.IsUnderConstruction(id) || _world.GetTrainQueueLength(id) > 0)
            {
                continue;
            }

            Research? buy = researches.Find(item => item.Effect is { Kind: ResearchEffectKind.Project } effect
                && item.FromEpoch == _world.GetEpoch(player)
                && !_world.HasResearched(player, item.Id) && !_world.IsResearching(player, item.Id)
                && ComputerWouldUse((ProjectKind)effect.Group) && (effect.Group != (int)ProjectKind.Buddhism || HasMonks(player))
                && CanPayKeeping(player, item.Cost with { Wood = item.Cost.Wood * 2, Stone = item.Cost.Stone * 2, Food = item.Cost.Food * 2, Gold = item.Cost.Gold * 2 }, reserve));
            if (buy is not null)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { id }, FixVector2.Zero, buy.Id));
            }
        }

        foreach (Research project in held)
        {
            var kind = (ProjectKind)project.Effect!.Group;
            if (ComputerProjectAim(player, kind, threatened) is not { } aim)
            {
                continue;
            }

            Issue(new PlayerCommand(
                _world.Tick + 1, player, CommandType.UseProject, aim.Target >= 0 ? new[] { aim.Target } : Array.Empty<int>(), aim.Place, project.Id));
            // One project a turn, so that two do not go to the same crowd.
            return;
        }
    }

    /// <summary>True when the player has a unit that converts enemies.</summary>
    private bool HasMonks(int player)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsConverter(id) && _world.GetOwner(id) == player)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Projects a computer player knows how to use; it leaves the others alone.</summary>
    private static bool ComputerWouldUse(ProjectKind kind) => kind is not (ProjectKind.ChannelStorm or ProjectKind.SlashAndBurn or ProjectKind.CollapseMine);

    /// <summary>Where and on what a computer player would use a project now; null when this is not the moment.</summary>
    private (FixVector2 Place, int Target)? ComputerProjectAim(int player, ProjectKind kind, bool threatened)
    {
        if (_world is null)
        {
            return null;
        }

        (int crowd, int crowdSize) = BiggestKnownCrowd(player, buildings: false, enemies: true);
        (int own, int ownSize) = BiggestKnownCrowd(player, buildings: false, enemies: false);
        bool fighting = threatened || (crowd >= 0 && own >= 0 && MapDistance(_playUnits[crowd].Current, _playUnits[own].Current) < CrowdRadius * 3f);
        FixVector2 home = ComputerHome(player);
        switch (kind)
        {
            case ProjectKind.Lightning or ProjectKind.KiHap or ProjectKind.Fireworks or ProjectKind.WarDrums or ProjectKind.Typhoon:
                return crowd >= 0 && crowdSize >= ProjectCrowd && (fighting || kind is ProjectKind.Lightning or ProjectKind.Typhoon)
                    ? (_world.GetPosition(crowd), -1)
                    : null;
            case ProjectKind.Rage or ProjectKind.Heroism:
                return fighting && own >= 0 && ownSize >= ProjectCrowd ? (_world.GetPosition(own), -1) : null;
            case ProjectKind.HealAll or ProjectKind.Resupply or ProjectKind.FinishQueues or ProjectKind.Mercenaries:
                return threatened ? (FixVector2.Zero, -1) : null;
            case ProjectKind.Embargo or ProjectKind.NightOperations or ProjectKind.UnitEspionage:
                return fighting ? (FixVector2.Zero, -1) : null;
            case ProjectKind.BuildingEspionage:
                return CountSoldiers(player) >= ComputerArmySize(player) ? (FixVector2.Zero, -1) : null;
            case ProjectKind.BlackMarket:
            {
                long low = long.MaxValue;
                long high = 0;
                foreach ((ResourceKind resource, _) in ComputerWants)
                {
                    long stock = _world.GetStockpile(player, resource);
                    low = Math.Min(low, stock);
                    high = Math.Max(high, stock);
                }

                return high > 800 && high > low * 4 ? (FixVector2.Zero, -1) : null;
            }

            case ProjectKind.Prospecting or ProjectKind.NewForest:
            {
                // On open ground a few tiles from home, the first such spot round it.
                for (int ring = 4; ring <= 10; ring += 2)
                {
                    for (int step = 0; step < 8; step++)
                    {
                        float angle = step * MathF.Tau / 8f;
                        int x = home.X.FloorToInt() + (int)MathF.Round(MathF.Cos(angle) * ring);
                        int y = home.Y.FloorToInt() + (int)MathF.Round(MathF.Sin(angle) * ring);
                        if (_world.Grid.IsWalkable(x, y) && _world.IsTileExplored(player, x, y))
                        {
                            return (NavGrid.CellCenter(x, y), -1);
                        }
                    }
                }

                return null;
            }

            case ProjectKind.SpecializedTools:
            {
                int node = -1;
                for (int id = 0; id < _playUnits.Count && node < 0; id++)
                {
                    if (_world.IsAlive(id) && _world.GetOwner(id) == player && _world.IsGatherer(id) && _world.GetGatherNode(id) is int worked and >= 0
                        && _world.GetNodeKind(worked) is ResourceKind.Gold or ResourceKind.Stone or ResourceKind.Iron)
                    {
                        node = worked;
                    }
                }

                return node >= 0 ? (_world.GetNodePosition(node), -1) : null;
            }

            case ProjectKind.Infiltration:
                return FindUnexplored(player, ToVector(home)) is { } dark
                    ? (NavGrid.CellCenter((int)dark.X, (int)dark.Y), -1)
                    : null;
            case ProjectKind.Arson:
            {
                (int building, _) = BiggestKnownCrowd(player, buildings: true, enemies: true);
                return building >= 0 ? (_world.GetPosition(building), building) : null;
            }

            case ProjectKind.Buddhism:
            {
                // When its monks stand near enemies.
                for (int id = 0; id < _playUnits.Count; id++)
                {
                    if (_world.IsConverter(id) && _world.GetOwner(id) == player && NearestKnownEnemy(player, _playUnits[id].Current, 8f) >= 0)
                    {
                        return (FixVector2.Zero, -1);
                    }
                }

                return null;
            }

            case ProjectKind.Rebellion or ProjectKind.Plunder:
                return crowd >= 0 && crowdSize >= ProjectCrowd ? (_world.GetPosition(crowd), crowd) : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The known enemy (or own) unit or building with the most of its kind around it, and how many
    /// that is; -1 when there is none.
    /// </summary>
    private (int Id, int Count) BiggestKnownCrowd(int player, bool buildings, bool enemies)
    {
        var members = new List<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building != buildings || _world is null || !_world.IsAlive(id))
            {
                continue;
            }

            bool wanted = enemies ? IsKnownEnemy(player, id) : _world.GetOwner(id) == player && !_world.IsGatherer(id);
            if (wanted)
            {
                members.Add(id);
            }
        }

        int best = -1;
        int bestCount = 0;
        float reach = CrowdRadius * CrowdRadius;
        foreach (int id in members)
        {
            int count = 0;
            foreach (int other in members)
            {
                count += MapDistanceSquared(_playUnits[id].Current, _playUnits[other].Current) <= reach ? 1 : 0;
            }

            if (count > bestCount)
            {
                bestCount = count;
                best = id;
            }
        }

        return (best, bestCount);
    }

    /// <summary>Where a player's first building stands, or the middle of the map when it has none.</summary>
    private FixVector2 ComputerHome(int player)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world!.IsAlive(id) && _world.GetOwner(id) == player)
            {
                return _world.GetPosition(id);
            }
        }

        return new FixVector2(Fix64.FromInt(_world!.Grid.Width / 2), Fix64.FromInt(_world.Grid.Height / 2));
    }
}
