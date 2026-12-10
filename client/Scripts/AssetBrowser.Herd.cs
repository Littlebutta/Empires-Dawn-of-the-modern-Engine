using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>The herd nation's start: an Ox and a few animals where a town centre would stand.</summary>
public partial class AssetBrowser
{
    /// <summary>
    /// Puts each herd player's Ox on their start and the starting animals in a ring around it.
    /// Ids for the new objects count up from <paramref name="firstId"/>.
    /// </summary>
    private void PlaceHerds(List<ScenarioObject> placed, List<(int Player, float X, float Y)> starts, float[] heights, int side, int firstId)
    {
        if (starts.Count == 0)
        {
            return;
        }

        int ox = FindExactObject(HerdRoster.Ox.ObjectName);
        if (ox < 0)
        {
            GD.Print("Herd: the install has no Ox object; the herd players start with nothing.");
            return;
        }

        int nextId = firstId;
        foreach ((int player, float x, float y) in starts)
        {
            placed.Add(new ScenarioObject(ox, nextId++, x, y, GroundHeight(heights, side, x, y), 0f, true, player));
            IReadOnlyList<string> animals = HerdRoster.StartingAnimals;
            for (int i = 0; i < animals.Count; i++)
            {
                int type = FindExactObject(animals[i]);
                if (type < 0)
                {
                    continue;
                }

                // A loose ring, two and a half tiles out, the pairs side by side so they can breed at once.
                float angle = (i * Mathf.Tau / animals.Count) + 0.4f;
                float ax = Math.Clamp(x + (MathF.Cos(angle) * 2.5f), 1f, side - 2f);
                float ay = Math.Clamp(y + (MathF.Sin(angle) * 2.5f), 1f, side - 2f);
                placed.Add(new ScenarioObject(type, nextId++, ax, ay, GroundHeight(heights, side, ax, ay), angle, true, player));
            }
        }
    }

    /// <summary>The id of the object with exactly this name whose model loads, the lowest if several; -1 when none.</summary>
    private int FindExactObject(string name)
    {
        List<int> found = FindObjects(item => item.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase), 1);
        return found.Count > 0 ? found[0] : -1;
    }

    /// <summary>
    /// The speed an object is drawn and walks with: the herd's own number for its animals (the
    /// object table has wild animals barely moving and fish not at all), the table's otherwise.
    /// </summary>
    private static float HerdSpeed(GameObject item)
    {
        string name = item.Name.Trim();
        foreach (HerdRosterEntry entry in HerdRoster.All)
        {
            if (entry.ObjectName.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return entry.SpeedTenths / 10f;
            }
        }

        return item.Speed;
    }
}
