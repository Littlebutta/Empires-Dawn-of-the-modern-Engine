using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-leftovers): lays, in a row beside the first player's first building,
/// each kind of leftover the map's buildings, trees and mines would leave (rubble of each size,
/// a stump, a mine's rubble), and turns the camera on them for a screenshot.
/// </summary>
public partial class TerrainView
{
    public string RunLeftoverTest()
    {
        if (_world is null || _humanPlayer < 0 || LeftoverLookup is null || _resolveScenery is null)
        {
            return "Leftover test: no match is running";
        }

        int home = -1;
        for (int id = 0; id < _playUnits.Count && home < 0; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && _playUnits[id].Building)
            {
                home = id;
            }
        }

        if (home < 0)
        {
            return "Leftover test: the player has no building";
        }

        // One object of each kind that leaves something different.
        var kinds = new SortedDictionary<int, int>();
        foreach (int type in _buildingFootprints.Keys.OrderBy(type => type))
        {
            if (LeftoverLookup(type) is > 0 and int left)
            {
                kinds.TryAdd(left, type);
            }
        }

        foreach ((PlacedGroup group, int index) in _nodeObjects)
        {
            if (index >= 0 && index < group.Items.Count && LeftoverLookup(group.Items[index].TypeId) is > 0 and int left)
            {
                kinds.TryAdd(left, group.Items[index].TypeId);
            }
        }

        Vector2 start = _playUnits[home].Current + new Vector2(6f, 4f);
        var laid = new List<string>();
        int place = 0;
        foreach ((int left, int from) in kinds)
        {
            int before = _leftovers.Count;
            Vector2 at = start + new Vector2(place * 4f, 0f);
            LayLeftover(from, at, 0f);
            string fromName = _resolveScenery(from)?.Name ?? from.ToString();
            string leftName = _resolveScenery(left)?.Name ?? left.ToString();
            laid.Add($"{fromName} -> {leftName}{(_leftovers.Count > before ? string.Empty : " (not drawn)")}");
            place++;
        }

        FocusOn(start.X + (place * 2f), start.Y, Math.Max(16f, place * 3f));
        return $"Leftover test: {laid.Count} kinds laid: {string.Join("; ", laid)}";
    }
}
