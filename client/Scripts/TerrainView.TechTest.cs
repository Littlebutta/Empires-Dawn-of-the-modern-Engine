using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check of technologies and innovations: the human player's citizens put up a
/// building by name, it researches everything it offers in the present epoch, and every
/// innovation is given to the first type of soldier or citizen that can take one.
/// </summary>
public partial class TerrainView
{
    private string? _techTestBuilding;
    private int _techTestBuilt = -1;
    private readonly HashSet<int> _techTestOrdered = new();
    private readonly List<string> _techTestLog = new();
    private readonly HashSet<int> _techTestUsed = new();

    /// <summary>Starts the check; the building is ordered on the next tick. Returns a one-line summary.</summary>
    public string RunTechTest(string building, int epoch = 0)
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Tech test: no match is running";
        }

        if (epoch > 0)
        {
            _world.SetEpoch(_humanPlayer, epoch);
        }

        foreach (ResourceKind kind in new[] { ResourceKind.Wood, ResourceKind.Stone, ResourceKind.Food, ResourceKind.Gold })
        {
            _world.AddToStockpile(_humanPlayer, kind, 5000);
        }

        _techTestBuilding = building;
        string started = RunBuildTest(_humanPlayer, building);
        return $"Tech test: {started}";
    }

    /// <summary>One tick of the check.</summary>
    private void StepTechTest()
    {
        if (_world is null || _techTestBuilding is null)
        {
            return;
        }

        if (_techTestBuilt < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_world.IsUnderConstruction(id)
                    && _playUnits[id].Group.Model.Name.Contains(_techTestBuilding, StringComparison.OrdinalIgnoreCase))
                {
                    _techTestBuilt = id;
                    _techTestLog.Add($"{_playUnits[id].Group.Model.Name.Trim()} finished at tick {_world.Tick}");
                    break;
                }
            }

            if (_techTestBuilt < 0)
            {
                return;
            }
        }

        if (_researchAt.TryGetValue(_world.GetTypeId(_techTestBuilt), out List<Research>? offered))
        {
            foreach (Research research in offered)
            {
                if (research.Effect is not null && research.FromEpoch == _world.GetEpoch(_humanPlayer) && _techTestOrdered.Add(research.Id))
                {
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Research, new[] { _techTestBuilt }, FixVector2.Zero, research.Id));
                    string gives = research.Boosts is { Count: > 0 } boosts
                        ? string.Join(", ", boosts.Select(boost => $"{boost.Kind} {boost.Percent}% for group {boost.Scope}"))
                        : $"{research.Effect.Kind} {research.Effect.Group} +{research.Effect.Percent}%";
                    _techTestLog.Add($"ordered '{research.Name}' ({gives}, icon {research.Icon ?? "none"}, place {research.Slot})");
                }
            }
        }

        foreach ((int research, _) in _world.GetHeldInnovations(_humanPlayer))
        {
            if (FindKnownResearch(research)?.Effect is { Kind: ResearchEffectKind.Project } project)
            {
                if (_techTestUsed.Add(research))
                {
                    UseTestProject(research, (ProjectKind)project.Group);
                }

                continue;
            }

            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (!_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer
                    && _world.GetInnovation(_humanPlayer, _world.GetTypeId(id)) is null)
                {
                    int before = _world.GetMaxHitPoints(id);
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.GiveInnovation, new[] { id }, FixVector2.Zero, research));
                    _techTestLog.Add($"gave innovation {research} to {_playUnits[id].Group.Model.Name.Trim()} (unit {id}, {before} hp) at tick {_world.Tick}");
                    _selected.Clear();
                    _selected.Add(id);
                    return;
                }
            }
        }
    }

    /// <summary>What the check did so far, for the summary at the end.</summary>
    private string TechTestText()
    {
        if (_world is null || _techTestBuilding is null)
        {
            return string.Empty;
        }

        var bonuses = new List<string>();
        foreach (GatherGroup group in Enum.GetValues<GatherGroup>())
        {
            int bonus = _world.GetGatherBonus(_humanPlayer, group);
            if (bonus != 0)
            {
                bonuses.Add($"{group} +{bonus}%");
            }
        }

        string selected = _selected.Count > 0 && _world.IsAlive(_selected[0])
            ? $"; selected unit {_selected[0]} has {_world.GetMaxHitPoints(_selected[0])} hp, innovation {_world.GetInnovation(_humanPlayer, _world.GetTypeId(_selected[0]))?.ToString() ?? "none"}"
            : string.Empty;
        int researched = 0;
        foreach (int id in _techTestOrdered)
        {
            researched += _world.HasResearched(_humanPlayer, id) ? 1 : 0;
        }

        var stillHeld = new List<string>();
        foreach ((int research, int count) in _world.GetHeldInnovations(_humanPlayer))
        {
            stillHeld.Add($"{FindKnownResearch(research)?.Name ?? research.ToString(System.Globalization.CultureInfo.InvariantCulture)} x{count}");
        }

        foreach (int used in _techTestUsed)
        {
            researched += _world.GetInnovationsHeld(_humanPlayer, used) == 0 ? 1 : 0;
        }

        return $"Tech test: {string.Join("; ", _techTestLog)}; {researched} of {_techTestOrdered.Count} finished or used; still stored: {(stillHeld.Count > 0 ? string.Join(", ", stillHeld) : "none")}; {_world.UnitCount} units, {_world.ResourceNodeCount} nodes; gather bonuses: {(bonuses.Count > 0 ? string.Join(", ", bonuses) : "none")}{selected}";
    }

    /// <summary>Uses a stored project on the nearest enemy, or beside the test building for those aimed at the ground.</summary>
    private void UseTestProject(int research, ProjectKind kind)
    {
        if (_world is null)
        {
            return;
        }

        FixVector2 home = _world.GetPosition(_techTestBuilt);
        int enemy = -1;
        int enemyBuilding = -1;
        Fix64 best = Fix64.FromInt(1_000_000);
        for (int id = 0; id < _world.UnitCount; id++)
        {
            int owner = _world.GetOwner(id);
            if (!_world.IsAlive(id) || owner == _humanPlayer || owner == SimWorld.NeutralPlayer)
            {
                continue;
            }

            if (_playUnits.Count > id && _playUnits[id].Building)
            {
                enemyBuilding = enemyBuilding < 0 ? id : enemyBuilding;
                continue;
            }

            FixVector2 at = _world.GetPosition(id);
            Fix64 distance = new FixVector2(at.X - home.X, at.Y - home.Y).Length;
            if (distance < best)
            {
                best = distance;
                enemy = id;
            }
        }

        int target = ProjectAim(kind) switch
        {
            Aim.EnemyUnit => enemy,
            Aim.EnemyBuilding => enemyBuilding,
            _ => -1,
        };
        FixVector2 place = kind switch
        {
            ProjectKind.Prospecting or ProjectKind.Rage or ProjectKind.Heroism => new FixVector2(home.X + Fix64.FromInt(4), home.Y),
            ProjectKind.NewForest => new FixVector2(home.X + Fix64.FromInt(8), home.Y + Fix64.FromInt(3)),
            ProjectKind.SlashAndBurn or ProjectKind.CollapseMine or ProjectKind.SpecializedTools => NearestNode(home, kind == ProjectKind.SlashAndBurn ? ResourceKind.Wood : ResourceKind.Gold),
            _ => target >= 0 ? _world.GetPosition(target) : enemy >= 0 ? _world.GetPosition(enemy) : home,
        };
        int units = _world.UnitCount;
        int nodes = _world.ResourceNodeCount;
        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UseProject, target >= 0 ? new[] { target } : Array.Empty<int>(), place, research));
        _techTestLog.Add($"used project {FindKnownResearch(research)?.Name} ({kind}) at {place.X.ToFloat():0.#},{place.Y.ToFloat():0.#} target {target}, tick {_world.Tick}, {units} units, {nodes} nodes");
    }

    private FixVector2 NearestNode(FixVector2 from, ResourceKind kind)
    {
        FixVector2 found = from;
        Fix64 best = Fix64.FromInt(1_000_000);
        for (int node = 0; node < _world!.ResourceNodeCount; node++)
        {
            if (_world.GetNodeKind(node) != kind || _world.GetNodeAmount(node) <= 0)
            {
                continue;
            }

            FixVector2 at = _world.GetNodePosition(node);
            Fix64 distance = new FixVector2(at.X - from.X, at.Y - from.Y).Length;
            if (distance < best)
            {
                best = distance;
                found = at;
            }
        }

        return found;
    }
}
