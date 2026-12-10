using System;
using System.Collections.Generic;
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
                    _world.Enqueue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Research, new[] { _techTestBuilt }, FixVector2.Zero, research.Id));
                    _techTestLog.Add($"ordered '{research.Name}' ({research.Effect.Kind} {research.Effect.Group} +{research.Effect.Percent}%, icon {research.Icon ?? "none"}, place {research.Slot})");
                }
            }
        }

        foreach ((int research, _) in _world.GetHeldInnovations(_humanPlayer))
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (!_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer
                    && _world.GetInnovation(_humanPlayer, _world.GetTypeId(id)) is null)
                {
                    int before = _world.GetMaxHitPoints(id);
                    _world.Enqueue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.GiveInnovation, new[] { id }, FixVector2.Zero, research));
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

        return $"Tech test: {string.Join("; ", _techTestLog)}; {researched} of {_techTestOrdered.Count} finished; gather bonuses: {(bonuses.Count > 0 ? string.Join(", ", bonuses) : "none")}{selected}";
    }
}
