using System;
using System.Collections.Generic;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players and innovations (High-Quality Armor, Leadership, Radio...): bought at the
/// armoury once the player has a kind of soldier worth one, then given to the kind it has most
/// of, as a person would. Before, computer players never bought or gave one.
/// </summary>
public partial class TerrainView
{
    /// <summary>A kind of soldier is worth an innovation once the player has this many of it (my choice).</summary>
    private const int InnovationWorthUnits = 5;

    /// <summary>Attack range, in tiles, above which a kind of unit counts as shooting (for longer range).</summary>
    private const float ShootingRange = 2f;

    /// <summary>Gives an innovation the player holds to the kind of its units it suits best; one a turn.</summary>
    private void ComputerInnovations(int player)
    {
        if (_world is null)
        {
            return;
        }

        foreach ((int research, int count) in _world.GetHeldInnovations(player))
        {
            // Classified projects are held the same way; they are used elsewhere.
            if (count <= 0 || FindKnownResearch(research)?.Effect is not { Kind: ResearchEffectKind.Innovation } effect)
            {
                continue;
            }

            int unit = InnovationTarget(player, (InnovationKind)effect.Group, 1);
            if (unit >= 0)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.GiveInnovation, new[] { unit }, FixVector2.Zero, research));
                return;
            }
        }
    }

    /// <summary>
    /// The innovation an idle armoury should research now: none while one is held unused or no
    /// kind of soldier is worth one; else the one that does the most for the kind the player has
    /// most of, when there is enough to spare for twice its price.
    /// </summary>
    private Research? InnovationToBuy(int player, List<Research> offered, int epoch, TrainCost reserve)
    {
        if (_world is null || !offered.Exists(item => item.FromEpoch == epoch && item.Effect is { Kind: ResearchEffectKind.Innovation }))
        {
            return null;
        }

        foreach ((int research, int count) in _world.GetHeldInnovations(player))
        {
            if (count > 0 && FindKnownResearch(research)?.Effect is { Kind: ResearchEffectKind.Innovation })
            {
                return null;
            }
        }

        Research? best = null;
        int bestValue = 0;
        foreach (Research item in offered)
        {
            if (item.FromEpoch != epoch || item.Effect is not { Kind: ResearchEffectKind.Innovation } effect
                || _world.HasResearched(player, item.Id) || _world.IsResearching(player, item.Id))
            {
                continue;
            }

            var kind = (InnovationKind)effect.Group;
            int value = InnovationValue(kind);
            if (value > bestValue && InnovationTarget(player, kind, InnovationWorthUnits) >= 0
                && CanPayKeeping(player, item.Cost with { Wood = item.Cost.Wood * 2, Stone = item.Cost.Stone * 2, Food = item.Cost.Food * 2, Gold = item.Cost.Gold * 2 }, reserve))
            {
                best = item;
                bestValue = value;
            }
        }

        return best;
    }

    /// <summary>How much an innovation is worth to a computer player (my choice): a fight is won by blows and hit points first.</summary>
    private static int InnovationValue(InnovationKind kind) => kind switch
    {
        InnovationKind.Attack or InnovationKind.HitPoints => 3,
        InnovationKind.Range or InnovationKind.FlightTime => 2,
        InnovationKind.Speed or InnovationKind.CostReduction => 1,
        // A wider burst needs knowing which weapons burst: left to people.
        _ => 0,
    };

    /// <summary>
    /// A unit of the player's most numerous kind of soldier (at least <paramref name="least"/> of
    /// them) that has no innovation yet and that the innovation suits; -1 when there is none.
    /// </summary>
    private int InnovationTarget(int player, InnovationKind kind, int least)
    {
        if (_world is null)
        {
            return -1;
        }

        int scoutType = ExactObjectLookup?.Invoke("Domestic Wolf") ?? -1;
        var counts = new Dictionary<int, (int Count, int Unit)>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player || _world.IsGatherer(id))
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            if (type == scoutType || _world.GetInnovation(player, type) is not null)
            {
                continue;
            }

            if (counts.TryGetValue(type, out (int Count, int Unit) seen))
            {
                counts[type] = (seen.Count + 1, seen.Unit);
            }
            else if (Suits(kind, id, type))
            {
                counts[type] = (1, id);
            }
        }

        int unit = -1;
        int most = least - 1;
        foreach ((int type, (int count, int first)) in counts)
        {
            if (count > most || (count == most && unit >= 0 && type < _world.GetTypeId(unit)))
            {
                most = count;
                unit = first;
            }
        }

        return unit;
    }

    /// <summary>True when an innovation makes a difference to a kind of unit.</summary>
    private bool Suits(InnovationKind kind, int unit, int type)
    {
        SceneryModel? model = _resolveScenery?.Invoke(type);
        return kind switch
        {
            InnovationKind.Attack => model is { Attack: > 0 },
            InnovationKind.Range => model is not null && model.Attack > 0 && model.AttackRange > ShootingRange,
            InnovationKind.FlightTime => _world!.NeedsFuel(unit),
            InnovationKind.BlastRadius => false,
            _ => true,
        };
    }
}
