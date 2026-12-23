using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Computer players and their nation's powers: they use them as a person would, through the
/// same orders, and only on what they can see. Nothing here gives them resources or vision a
/// person would not have (Devin, 2026-12-10).
/// </summary>
public partial class TerrainView
{
    /// <summary>How near a known enemy must be for a computer player's guns to dig in, in tiles.</summary>
    private const float BombardReach = 10f;

    /// <summary>Most peasants a threatened computer player sends to the militia at one go.</summary>
    private const int MilitiaCallUp = 4;

    /// <summary>Hand-made siege weapons (China's Siege Craft) a computer player keeps.</summary>
    private const int HandMadeWanted = 2;

    private readonly Dictionary<int, int> _computerEpochs = new();

    /// <summary>The tick each computer player last called a Monsoon.</summary>
    private readonly Dictionary<int, int> _computerMonsoonTick = new();

    /// <summary>
    /// A computer player calls at most one Monsoon in this long, and never over its own rain:
    /// every Chinese citizen holds the Power for one, so a big town rained on every fight (Devin:
    /// "there also shouldn't be so many").
    /// </summary>
    private const int ComputerMonsoonGapSeconds = 60;

    private bool OwnStormNear(int player, Vector2 at)
    {
        float reach = SimWorld.MonsoonRadius.ToFloat() * 2f;
        foreach (SimWorld.Storm storm in _world!.Storms)
        {
            if (storm.Owner == player && MapDistance(ToVector(storm.Centre), at) < reach)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One turn of a computer player's powers.</summary>
    private void ComputerPowers(int player, bool threatened, TrainCost reserve)
    {
        if (_world is null || _world.GetCivPowers(player) == CivPowers.None)
        {
            return;
        }

        (int crowd, int crowdSize) = BiggestKnownCrowd(player, buildings: false, enemies: true);
        (int own, int ownSize) = BiggestKnownCrowd(player, buildings: false, enemies: false);
        bool fighting = threatened || (crowd >= 0 && own >= 0 && MapDistance(_playUnits[crowd].Current, _playUnits[own].Current) < CrowdRadius * 3f);

        // Casters with Power of their own are checked one by one where they are picked (CanUsePower).
        bool Ready(PowerKind power, CivPowers flag) => _world.HasPower(player, flag) && _world.GetPowerRest(player, power) == 0;
        void Use(PowerKind power, int[] units, FixVector2 place) =>
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.UsePower, units, place, (int)power));

        if (fighting && own >= 0 && ownSize >= ProjectCrowd && Ready(PowerKind.MartialArts, CivPowers.MartialArts))
        {
            // The soldiers in the thick of it.
            int[] soldiers = OwnSoldiersNear(player, _playUnits[own].Current, CrowdRadius * 2f, gatherers: false);
            if (soldiers.Length >= ProjectCrowd)
            {
                Use(PowerKind.MartialArts, soldiers, FixVector2.Zero);
            }
        }

        if (fighting && Ready(PowerKind.ZenMaster, CivPowers.ZenMaster))
        {
            int temple = OwnBuildingNamed(player, "Temple");
            if (temple >= 0 && _world.CanUsePower(temple, PowerKind.ZenMaster)
                && OwnSoldiersNear(player, _playUnits[temple].Current, 6f, gatherers: false).Length >= ProjectCrowd)
            {
                Use(PowerKind.ZenMaster, new[] { temple }, FixVector2.Zero);
            }
        }

        if (fighting && crowd >= 0 && crowdSize >= ProjectCrowd && Ready(PowerKind.Monsoon, CivPowers.Monsoon)
            && (!_computerMonsoonTick.TryGetValue(player, out int lastMonsoon) || lastMonsoon > _world.Tick || _world.Tick - lastMonsoon >= ComputerMonsoonGapSeconds * SimWorld.TicksPerSecond)
            && !OwnStormNear(player, _playUnits[crowd].Current))
        {
            // The citizen nearest the enemy calls the rain, and only when the enemy is within its reach.
            Vector2 enemyAt = _playUnits[crowd].Current;
            int commoner = -1;
            float nearest = SimWorld.MonsoonRadius.ToFloat() * 2f;
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_world.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && _world.IsGatherer(id)
                    && _world.CanUsePower(id, PowerKind.Monsoon) && MapDistance(_playUnits[id].Current, enemyAt) < nearest)
                {
                    nearest = MapDistance(_playUnits[id].Current, enemyAt);
                    commoner = id;
                }
            }

            if (commoner >= 0)
            {
                Use(PowerKind.Monsoon, new[] { commoner }, new FixVector2(Fix64.FromFloatData(enemyAt.X), Fix64.FromFloatData(enemyAt.Y)));
                _computerMonsoonTick[player] = _world.Tick;
            }
        }

        if (!fighting && Ready(PowerKind.SecretService, CivPowers.SecretService))
        {
            // The agent looks where the player has not been, toward the enemy.
            int centre = OwnBuildingNamed(player, "Town Center");
            if (centre >= 0 && _world.CanUsePower(centre, PowerKind.SecretService)
                && _world.GetStockpile(player, ResourceKind.Gold) >= SimWorld.SecretServiceGold + 50
                && FindUnexplored(player, _playUnits[centre].Current) is { } dark)
            {
                Use(PowerKind.SecretService, new[] { centre }, NavGrid.CellCenter((int)dark.X, (int)dark.Y));
            }
        }

        ComputerSetUp(player);

        if (threatened && _world.HasPower(player, CivPowers.Militia) && CountSoldiers(player) < ComputerArmySize(player) / 2)
        {
            TrainPrice price = _world.MilitiaPrice(player);
            var cost = new TrainCost(price.Wood, price.Stone, price.Food, price.Gold, 0);
            var called = new List<int>();
            TrainCost total = default;
            FixVector2 home = ComputerHome(player);
            foreach (int peasant in OwnSoldiersNear(player, ToVector(home), DefenceRange, gatherers: true))
            {
                if (called.Count >= MilitiaCallUp || !CanPay(player, Add(total, cost)))
                {
                    break;
                }

                called.Add(peasant);
                total = Add(total, cost);
            }

            if (called.Count > 0)
            {
                Use(PowerKind.Militia, called.ToArray(), FixVector2.Zero);
            }
        }

        if (!threatened && _handMade.Count > 0)
        {
            ComputerSiegeCraft(player, reserve);
        }

        NoteComputerEpoch(player);
    }

    /// <summary>
    /// Units with a set-up mode (field guns that fire high, machine gun teams that dig in) take it
    /// when a known enemy is close and they stand still, and pack up again when none is left near.
    /// </summary>
    private void ComputerSetUp(int player)
    {
        var changing = new List<int>();
        bool flagged = false;
        int flagless = -1;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world!.IsAlive(id) || _world.GetOwner(id) != player || _playUnits[id].Building || _world.IsChangingMode(id))
            {
                continue;
            }

            if (_world.IsShip(id))
            {
                // A fleet with battleships has one of them carry the flag.
                flagged |= _world.IsFlagship(id);
                if (flagless < 0 && !_world.IsFlagship(id) && _world.GetOtherMode(_world.GetTypeId(id)) >= 0 && !_world.IsMoving(id))
                {
                    flagless = id;
                }

                continue;
            }

            if (_world.IsSetUp(id))
            {
                if (NearestKnownEnemy(player, _playUnits[id].Current, BombardReach * 1.4f) < 0)
                {
                    changing.Add(id);
                }
            }
            else if (_world.CanSetUp(id) && !_world.IsMoving(id) && NearestKnownEnemy(player, _playUnits[id].Current, BombardReach) >= 0)
            {
                changing.Add(id);
            }
        }

        if (!flagged && flagless >= 0)
        {
            changing.Add(flagless);
        }

        if (changing.Count > 0)
        {
            Issue(new PlayerCommand(_world!.Tick + 1, player, CommandType.ChangeMode, changing.ToArray(), FixVector2.Zero));
        }
    }

    /// <summary>China's commoners make a siege weapon or two by hand once the town can spare the price.</summary>
    private void ComputerSiegeCraft(int player, TrainCost reserve)
    {
        int have = 0;
        int maker = -1;
        Production? weapon = null;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world!.IsAlive(id) || _world.GetOwner(id) != player || _playUnits[id].Building)
            {
                continue;
            }

            int type = _world.GetTypeId(id);
            if (_handMade.Contains(type))
            {
                have++;
                continue;
            }

            if (_world.GetTrainQueueLength(id) > 0)
            {
                // One is being made already.
                return;
            }

            if (maker < 0 && _world.IsGatherer(id) && _makes.TryGetValue(type, out List<Production>? makes))
            {
                weapon = makes.Find(item => _handMade.Contains(item.TypeId) && _world.IsTypeAvailable(player, item.TypeId));
                maker = weapon is null ? -1 : id;
            }
        }

        if (weapon is not null && have < HandMadeWanted && CountSoldiers(player) >= ComputerArmySize(player) / 2
            && CanPayKeeping(player, weapon.Cost with { Milliseconds = 0 }, reserve))
        {
            Issue(new PlayerCommand(_world!.Tick + 1, player, CommandType.Train, new[] { maker }, FixVector2.Zero, weapon.TypeId));
        }
    }

    /// <summary>Prints when a computer player reaches a new epoch, so a test run shows how fast it ages.</summary>
    private void NoteComputerEpoch(int player)
    {
        int epoch = _world!.GetEpoch(player);
        if (_computerEpochs.TryGetValue(player, out int known) && known == epoch)
        {
            return;
        }

        if (_computerEpochs.ContainsKey(player))
        {
            int seconds = _world.Tick / SimWorld.TicksPerSecond;
            GD.Print($"Computer player {player} ({StyleOf(player)}) reached epoch {epoch} at {seconds / 60}:{seconds % 60:00}");
        }

        _computerEpochs[player] = epoch;
    }

    /// <summary>The player's own units within a distance of a point: soldiers, or citizens.</summary>
    private int[] OwnSoldiersNear(int player, Vector2 at, float distance, bool gatherers)
    {
        var found = new List<int>();
        float reach = distance * distance;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && _world.IsGatherer(id) == gatherers
                && (gatherers || _world.GetAttackDamage(id) > 0)
                && MapDistanceSquared(_playUnits[id].Current, at) <= reach)
            {
                found.Add(id);
            }
        }

        return found.ToArray();
    }

    /// <summary>The player's first finished building whose model name holds the words; -1 when none.</summary>
    private int OwnBuildingNamed(int player, string words)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world!.IsAlive(id) && _world.GetOwner(id) == player && !_world.IsUnderConstruction(id)
                && _playUnits[id].Group.Model.Name.Contains(words, StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }

        return -1;
    }

    /// <summary>The player's first unit that gathers (or does not); -1 when none.</summary>
    private int FirstOwn(int player, bool gatherers)
    {
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_world!.IsAlive(id) && _world.GetOwner(id) == player && !_playUnits[id].Building && _world.IsGatherer(id) == gatherers)
            {
                return id;
            }
        }

        return -1;
    }

    /// <summary>The nearest enemy the player knows of within a distance of a point; -1 when none.</summary>
    private int NearestKnownEnemy(int player, Vector2 at, float distance)
    {
        int found = -1;
        float best = distance * distance;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!IsKnownEnemy(player, id))
            {
                continue;
            }

            float squared = MapDistanceSquared(_playUnits[id].Current, at);
            if (squared <= best)
            {
                best = squared;
                found = id;
            }
        }

        return found;
    }
}
