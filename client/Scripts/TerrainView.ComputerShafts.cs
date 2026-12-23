using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// England's and the United Kingdom's Mine Shaft works the mine it stands on by itself: ten gold
/// every 8.7 seconds (the table's payment and gold work time), about what four citizens bring in
/// with their loads of ten, for 250 wood, and citizens can still mine there beside it. Computer
/// players of those nations put one on each gold mine near their towns, early in their plans.
/// Before, they never built one, and gold held back every long match.
/// </summary>
public partial class TerrainView
{
    /// <summary>The name of the Mine Shaft's build plan entry.</summary>
    private const string MineShaftName = "Mine Shaft";

    /// <summary>The Mine Shaft types (the game shows them as "Mining Camp"), noted as the productions are read.</summary>
    private readonly HashSet<int> _mineShaftTypes = new();

    /// <summary>The Mine Shaft the player's citizens can build now, or null.</summary>
    private Production? MineShaftOf(int player, List<Production> can) =>
        can.Find(item => _mineShaftTypes.Contains(item.TypeId) && _world!.IsTypeAvailable(player, item.TypeId));

    /// <summary>
    /// When the player can build a Mine Shaft, has a building that trains soldiers standing, and a
    /// gold mine near one of its towns has none: one more shaft early in the plan (after its first
    /// two entries). Before the first soldier building, the 250 wood a shaft costs held back the
    /// rest of the plan: a United Kingdom town put up four shafts and no barracks in nine minutes.
    /// </summary>
    private void AddMineShafts(int player, List<Production> can, Dictionary<int, int> have, List<(string Name, int Count)> plan)
    {
        Production? shaft = MineShaftOf(player, can);
        if (shaft is null || !HasSoldierMaker(player) || ShaftMine(player, shaft.TypeId) < 0)
        {
            return;
        }

        plan.Insert(Math.Min(2, plan.Count), (MineShaftName, have.GetValueOrDefault(shaft.TypeId) + 1));
    }

    /// <summary>
    /// A gold mine with gold left, within <see cref="FarthestWork"/> of one of the player's towns,
    /// with no shaft of the player's on it: the one nearest a town; -1 for none.
    /// </summary>
    private int ShaftMine(int player, int shaftType)
    {
        if (_world is null)
        {
            return -1;
        }

        List<Vector2> towns = DropOffsOf(player, ResourceKind.Gold);
        int best = -1;
        float bestDistance = FarthestWork;
        for (int node = 0; node < _world.ResourceNodeCount; node++)
        {
            if (_world.GetNodeKind(node) != ResourceKind.Gold || _world.GetNodeAmount(node) <= 0 || _world.IsWaterNode(node))
            {
                continue;
            }

            FixVector2 at = _world.GetNodePosition(node);
            var spot = new Vector2(at.X.ToFloat(), at.Y.ToFloat());
            float distance = float.MaxValue;
            foreach (Vector2 town in towns)
            {
                distance = MathF.Min(distance, MapDistance(town, spot));
            }

            if (distance > bestDistance || HasShaft(player, shaftType, spot, _world.GetNodeReach(node).ToFloat() + 1f))
            {
                continue;
            }

            bestDistance = distance;
            best = node;
        }

        return best;
    }

    /// <summary>True when the player has a finished building that trains soldiers.</summary>
    private bool HasSoldierMaker(int player)
    {
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == player && !_world.IsUnderConstruction(id)
                && _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? makes) && TrainsSoldiers(player, makes))
            {
                return true;
            }
        }

        return false;
    }

    private bool TrainsSoldiers(int player, List<Production> makes)
    {
        foreach (Production item in makes)
        {
            if (_world!.IsTypeAvailable(player, item.TypeId) && !IsCitizenType(item.TypeId)
                && _resolveScenery?.Invoke(item.TypeId) is { Attack: > 0 } model && !IsFishingBoat(model))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the player has a shaft (standing or begun) within a reach of a point.</summary>
    private bool HasShaft(int player, int shaftType, Vector2 at, float reach)
    {
        for (int id = 0; id < _playUnits.Count && id < _world!.UnitCount; id++)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == player && _world.GetTypeId(id) == shaftType
                && MapDistance(_playUnits[id].Current, at) <= reach)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Where a shaft goes on a gold mine that has none: the cell of the mine nearest the town (the
    /// cells within the mine's reach less one, as the simulation counts them) where it fits and a
    /// builder can reach it; null for none.
    /// </summary>
    private FixVector2? ShaftSpot(int player, int shaftType, int builder, Vector2 home)
    {
        int node = ShaftMine(player, shaftType);
        if (node < 0 || _world is null)
        {
            return null;
        }

        FixVector2 at = _world.GetNodePosition(node);
        float cover = MathF.Max(1f, _world.GetNodeReach(node).ToFloat() - 1f);
        int reach = (int)MathF.Ceiling(cover);
        int cx = (int)MathF.Floor(at.X.ToFloat());
        int cy = (int)MathF.Floor(at.Y.ToFloat());
        FixVector2? found = null;
        float best = float.MaxValue;
        for (int dy = -reach; dy <= reach; dy++)
        {
            for (int dx = -reach; dx <= reach; dx++)
            {
                var cell = new Vector2(cx + dx + 0.5f, cy + dy + 0.5f);
                if (MapDistance(cell, new Vector2(at.X.ToFloat(), at.Y.ToFloat())) > cover)
                {
                    continue;
                }

                float distance = MapDistance(cell, home);
                if (distance >= best)
                {
                    continue;
                }

                var spot = _world.SnapBuildingPosition(shaftType, new FixVector2(
                    Fix64.FromInt(cx + dx) + Fix64.FromRatio(1, 2), Fix64.FromInt(cy + dy) + Fix64.FromRatio(1, 2)));
                if (_world.CanPlaceBuilding(shaftType, spot) && _world.CanReachSite(builder, shaftType, spot))
                {
                    best = distance;
                    found = spot;
                }
            }
        }

        return found;
    }
}
