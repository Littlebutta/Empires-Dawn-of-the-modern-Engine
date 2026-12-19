using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The computer playing a herd: the Ox grazes by itself and gestates animals as food comes in,
/// cheap ones early for a rush and heavier ones later; a second Ox comes when the herd is
/// nearly out of room. Half the grazers stay home to breed; the rest swarm the nearest enemy
/// once enough have gathered. Like every computer player it sees only what its animals see.
/// </summary>
public partial class TerrainView
{
    /// <summary>Animals gestated in the opening, round and round: wolves and chickens for an early rush.</summary>
    private static readonly string[] HerdOpening = { "Domestic Wolf", "Res - Chicken", "Res - Sheep", "Domestic Wolf", "Res - Deer" };

    /// <summary>Animals gestated after the first minutes.</summary>
    private static readonly string[] HerdLater =
    {
        "Domestic Wolf", "Res - Wild Pig", "Res - Elk", "Res - Sheep", "Res - Bear", "XSP - Geoffreys Horse",
        "Res - Bighorn Sheep", "Domestic Wolf", "Res - Eagle", "Res - Deer",
    };

    /// <summary>Minutes of the opening, before heavier animals come.</summary>
    private const int HerdOpeningMinutes = 6;

    /// <summary>The most Oxen a computer herd keeps.</summary>
    private const int HerdMostOxen = 6;

    /// <summary>Minute from which a computer herd saves for upgrades (one every two minutes at most).</summary>
    private const int HerdUpgradeMinutes = 4;

    /// <summary>Minute from which a computer herd saves for a Stampede.</summary>
    private const int HerdStampedeMinutes = 8;

    private readonly Dictionary<int, int> _herdPick = new();

    private void RunHerdComputer(int player)
    {
        if (_world is null)
        {
            return;
        }

        var oxen = new List<int>();
        var raiders = new List<int>();
        var idleRaiders = new List<int>();
        var wantAuto = new List<int>();
        int animals = 0;
        Vector2 home = Vector2.Zero;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            animals++;
            int type = _world.GetTypeId(id);
            if (type == _oxTypeId)
            {
                if (oxen.Count == 0)
                {
                    home = _playUnits[id].Current;
                }

                oxen.Add(id);
                continue;
            }

            // Breeders stay home: chickens (they never fight), birds (they guard the sky), sea
            // animals, and every other grazer by number. Every animal but the Ox breeds by itself.
            HerdAnimal? animal = _world.GetHerdAnimal(type);
            if (!_world.IsAutoBreeding(id))
            {
                wantAuto.Add(id);
            }

            bool breeder = animal is { Role: HerdRole.Layer or HerdRole.Swimmer or HerdRole.Nester }
                || (animal is not null && (animal.Traits & HerdTrait.Forager) != 0)
                || (animal is { Role: HerdRole.Grazer } && id % 2 == 0);
            if (breeder)
            {
                continue;
            }

            raiders.Add(id);
            if (_world.GetTarget(id) < 0 && !_world.IsMoving(id))
            {
                idleRaiders.Add(id);
            }
        }

        if (oxen.Count == 0)
        {
            return;
        }

        if (wantAuto.Count > 0)
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.HerdAutoBreed, wantAuto.ToArray(), FixVector2.Zero, 1));
        }

        HerdUpgrade(player, oxen);
        if (_world.Tick >= HerdStampedeMinutes * 60 * SimWorld.TicksPerSecond)
        {
            // Saved up and rested: the army comes out at home and joins the next swarm.
            HerdStampede(player, oxen, home);
        }

        HerdGestate(player, oxen, animals);
        HerdFight(player, home, raiders, idleRaiders, oxen);
    }

    /// <summary>
    /// After the opening, an idle Ox researches the next upgrade in the roster's order every
    /// couple of minutes from minute 4; gestation waits (see <see cref="HerdSaving"/>) until it is paid for.
    /// </summary>
    private void HerdUpgrade(int player, List<int> oxen)
    {
        if (NextHerdUpgrade(player) is not { } upgrade || _world!.GetStockpile(player, ResourceKind.Food) < upgrade.Food
            || _world.Tick < HerdUpgradeMinutes * 60 * SimWorld.TicksPerSecond)
        {
            return;
        }

        for (int i = oxen.Count - 1; i >= 0; i--)
        {
            if (_world.GetTrainQueueLength(oxen[i]) == 0)
            {
                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { oxen[i] }, FixVector2.Zero, upgrade.Id));
                _herdUpgradeTick[player] = _world.Tick;
                return;
            }
        }
    }

    private readonly Dictionary<int, int> _herdUpgradeTick = new();

    /// <summary>The next upgrade a herd has neither researched nor started, or null.</summary>
    private HerdUpgrade? NextHerdUpgrade(int player)
    {
        foreach (HerdUpgrade upgrade in HerdRoster.Upgrades)
        {
            if (!_world!.HasResearched(player, upgrade.Id) && !_world.IsResearching(player, upgrade.Id))
            {
                return upgrade;
            }
        }

        return null;
    }

    /// <summary>
    /// True while a computer herd saves its food: for the next upgrade (two minutes after the
    /// last one, from minute 4), or for a Stampede once it is rested (from minute 8).
    /// </summary>
    private bool HerdSaving(int player)
    {
        int tick = _world!.Tick;
        int minute = 60 * SimWorld.TicksPerSecond;
        if (tick >= HerdUpgradeMinutes * minute && NextHerdUpgrade(player) is not null
            && tick - _herdUpgradeTick.GetValueOrDefault(player) >= 2 * minute)
        {
            return true;
        }

        return tick >= HerdStampedeMinutes * minute && tick >= _world.GetStampedeReadyTick(player) && _world.StampedeSize > 0;
    }

    /// <summary>A Stampede at the Ox nearest the fight (or at home), when the herd can pay for it and is rested.</summary>
    private void HerdStampede(int player, List<int> oxen, Vector2 at)
    {
        if (oxen.Count == 0 || _world!.Tick < _world.GetStampedeReadyTick(player)
            || _world.GetStockpile(player, ResourceKind.Food) < SimWorld.StampedeFood)
        {
            return;
        }

        int best = oxen[0];
        foreach (int ox in oxen)
        {
            if (_playUnits[ox].Current.DistanceSquaredTo(at) < _playUnits[best].Current.DistanceSquaredTo(at))
            {
                best = ox;
            }
        }

        Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.HerdStampede, new[] { best }, FixVector2.Zero));
    }

    /// <summary>Each Ox with nothing in its belly starts the next animal it can pay for, or another Ox when room runs short.</summary>
    private void HerdGestate(int player, List<int> oxen, int animals)
    {
        int room = _world!.GetPopulationCapacity(player);
        int carried = 0;
        foreach (int ox in oxen)
        {
            carried += _world.GetTrainQueueLength(ox);
        }

        foreach (int ox in oxen)
        {
            if (_world.GetTrainQueueLength(ox) > 0)
            {
                continue;
            }

            int food = _world.GetStockpile(player, ResourceKind.Food);
            bool needRoom = animals + carried >= room - 3 && oxen.Count < HerdMostOxen;
            if (needRoom)
            {
                // Saves up for the next Ox rather than spending on small animals it has no room for.
                if (food >= HerdRoster.Ox.Food)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { ox }, FixVector2.Zero, _oxTypeId));
                    carried++;
                }

                return;
            }

            if (animals + carried >= room)
            {
                return;
            }

            if (HerdSaving(player))
            {
                // Food goes to the next upgrade or the Stampede first.
                return;
            }

            bool opening = _world.Tick < HerdOpeningMinutes * 60 * SimWorld.TicksPerSecond;
            string[] order = opening ? HerdOpening : HerdLater;
            int pick = _herdPick.GetValueOrDefault(player);
            for (int tries = 0; tries < order.Length; tries++)
            {
                string name = order[(pick + tries) % order.Length];
                int type = ExactObjectLookup?.Invoke(name) ?? -1;
                if (type < 0 || !_herdTypes.TryGetValue(type, out HerdRosterEntry? entry))
                {
                    continue;
                }

                if (food < entry.Food)
                {
                    // Waits for this one rather than skipping to a cheaper one, so the mix stays.
                    return;
                }

                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { ox }, FixVector2.Zero, type));
                _herdPick[player] = pick + tries + 1;
                carried++;
                break;
            }
        }
    }

    /// <summary>Defends the Oxen, then swarms the nearest known enemy when enough raiders stand ready.</summary>
    private void HerdFight(int player, Vector2 home, List<int> raiders, List<int> idle, List<int> oxen)
    {
        if (idle.Count == 0)
        {
            return;
        }

        int intruder = -1;
        float nearest = DefenceRange * DefenceRange;
        Vector2 centre = Vector2.Zero;
        foreach (int id in raiders)
        {
            centre += _playUnits[id].Current;
        }

        centre = raiders.Count > 0 ? centre / raiders.Count : home;
        int target = -1;
        float best = float.MaxValue;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!IsKnownEnemy(player, id))
            {
                continue;
            }

            float distance = _playUnits[id].Current.DistanceSquaredTo(home);
            if (distance < nearest)
            {
                nearest = distance;
                intruder = id;
            }

            float fromArmy = _playUnits[id].Current.DistanceSquaredTo(centre);
            if (fromArmy < best)
            {
                best = fromArmy;
                target = id;
            }
        }

        if (intruder >= 0)
        {
            HerdStampede(player, oxen, _playUnits[intruder].Current);
            Issue(new PlayerCommand(_world!.Tick + 1, player, CommandType.Attack, idle.ToArray(), FixVector2.Zero, intruder));
            return;
        }

        // A swarm: a handful early (the rush), more later.
        int swarm = Math.Max(4, (int)MathF.Round((_world!.Tick < HerdOpeningMinutes * 60 * SimWorld.TicksPerSecond ? 6 : 14) * ArmyScaleByDifficulty[Math.Clamp(ComputerDifficulty, 0, 4)]));
        if (raiders.Count < swarm)
        {
            return;
        }

        if (target >= 0)
        {
            HerdStampede(player, oxen, _playUnits[target].Current);
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Attack, idle.ToArray(), FixVector2.Zero, target));
        }
        else if (FindUnexplored(player, centre) is { } look)
        {
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Move, idle.ToArray(),
                new FixVector2(Fix64.FromInt((int)look.X) + Fix64.FromRatio(1, 2), Fix64.FromInt((int)look.Y) + Fix64.FromRatio(1, 2)), -1));
        }
    }
}
