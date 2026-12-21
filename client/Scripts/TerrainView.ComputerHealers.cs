using System;
using System.Collections.Generic;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players and their healers: England's and France's priests (from the Church, which
/// waits for the Armory), the United Kingdom's medics, the USA's engineers and ambulances. A
/// player keeps one healer for every six soldiers, up to three, and they march with the army,
/// mending the wounded as they go. Before, no computer player ever put up a Church, and a
/// healer was trained only by chance, when it happened to be the dearest unit a barracks offered
/// before any enemy was seen.
/// </summary>
public partial class TerrainView
{
    /// <summary>Soldiers for each healer a computer player keeps.</summary>
    private const int SoldiersPerHealer = 6;

    /// <summary>The most healers a computer player keeps.</summary>
    private const int MostHealers = 3;

    /// <summary>
    /// A Church or Temple at the end of the build order, once the player can put one up (it waits
    /// for the Armory) and it trains healers: Korea's Temple trains Prophets, who heal nobody.
    /// </summary>
    private void AddTemple(int player, List<Production> can, List<(string Name, int Count)> plan)
    {
        if (PlanChoice(player, "Temple", can) is { } temple && _makes.TryGetValue(temple.TypeId, out List<Production>? trains)
            && trains.Exists(item => _world!.IsHealerType(item.TypeId)))
        {
            plan.Add(("Temple", 1));
        }
    }

    /// <summary>The player's healers.</summary>
    private int CountHealers(int player)
    {
        int healers = 0;
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            healers += !_playUnits[id].Building && _world.GetOwner(id) == player && _world.IsHealer(id) ? 1 : 0;
        }

        return healers;
    }

    /// <summary>
    /// A healer the building offers and the player can pay for while keeping <paramref name="keep"/>,
    /// when it has fewer than one for every <see cref="SoldiersPerHealer"/> soldiers; otherwise null.
    /// </summary>
    private Production? HealerToTrain(int player, List<Production> makes, TrainCost keep)
    {
        if (!makes.Exists(item => _world!.IsHealerType(item.TypeId)))
        {
            return null;
        }

        int healers = CountHealers(player);
        int soldiers = CountSoldiers(player) - healers;
        if (healers >= Math.Min(MostHealers, soldiers / SoldiersPerHealer))
        {
            return null;
        }

        return makes.Find(item => _world!.IsHealerType(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId) && CanPayKeeping(player, item.Cost, keep));
    }
}
