using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Garrisons, from the object table's capacity field and the game's unit sets: houses take
/// citizens when the Town Bell rings, fortresses hide troops and take them off the population
/// count, French towers and pillboxes fire with those inside, the APC and the Zeppelin carry
/// infantry, and a settlement filled with citizens becomes a town centre.
/// </summary>
public partial class TerrainView
{
    /// <summary>Unit set "Q All Humans": who may go into a French tower, an APC or a Zeppelin.</summary>
    private const int HumanUnitSet = 346;

    /// <summary>Unit set "Q Pillbox (Ranged Attack Units allowed inside)".</summary>
    private const int PillboxUnitSet = 407;

    private const string TownBellActionName = "CivAct-Home Defense On (All Civs)";
    private const string ReturnToWorkActionName = "CivAct-Home Defense Off (All Civs)";

    /// <summary>True for the pillbox: a building with a reach but no weapon of its own, which fires with its garrison.</summary>
    private static bool FiresWithGarrison(SceneryModel model) =>
        model.Capacity > 0 && model.AttackRange > 0f && model.Name.Contains("Pillbox", StringComparison.OrdinalIgnoreCase);

    /// <summary>Tells the simulation which types take units in, and who may go into each.</summary>
    private void DefineGarrisons(SimWorld world, SortedDictionary<int, SceneryModel> models)
    {
        List<int> SetMembers(int set)
        {
            var members = new List<int>();
            foreach ((int type, SceneryModel model) in models)
            {
                if (model.Speed > 0f && !model.Flies && !IsShipModel(model) && model.FamilyId != BuildingFamily
                    && (_unitSetTable is null || _unitSetTable.Contains(set, model.FamilyId, type)))
                {
                    members.Add(type);
                }
            }

            return members;
        }

        List<int>? humans = null;
        List<int>? shooters = null;
        int holders = 0;
        int settlements = 0;
        foreach ((int type, SceneryModel model) in models)
        {
            bool building = _buildingFootprints.ContainsKey(type);
            if (building && model.Name.Contains("Settlement", StringComparison.OrdinalIgnoreCase) && TownCentreFor(model, models) is int centre and >= 0)
            {
                world.DefineSettlement(type, centre);
                settlements++;
                continue;
            }

            if (model.Capacity <= 0 || IsShipModel(model))
            {
                continue;
            }

            if (building && model.Name.Contains("House", StringComparison.OrdinalIgnoreCase))
            {
                world.DefineGarrison(type, model.Capacity, GarrisonRiders.Citizens);
                holders++;
            }
            else if (building && model.Name.Contains("Fortress", StringComparison.OrdinalIgnoreCase))
            {
                world.DefineGarrison(type, model.Capacity, GarrisonRiders.Any, freesRoom: true);
                holders++;
            }
            else if (building && FiresWithGarrison(model))
            {
                world.DefineGarrison(type, model.Capacity, GarrisonRiders.Listed, shooters ??= SetMembers(PillboxUnitSet), addsFire: true);
                holders++;
            }
            else if (building && model.Name.Contains("Garrison", StringComparison.OrdinalIgnoreCase) && model.Attack > 0)
            {
                world.DefineGarrison(type, model.Capacity, GarrisonRiders.Listed, humans ??= SetMembers(HumanUnitSet), addsFire: true);
                holders++;
            }
            else if (!building && model.Speed > 0f && model.FamilyId != BuildingFamily && !IsParatrooperPlane(model))
            {
                // The APC and the Zeppelin: "Able to transport Infantry".
                world.DefineGarrison(type, model.Capacity, GarrisonRiders.Listed, humans ??= SetMembers(HumanUnitSet));
                holders++;
            }
        }

        GD.Print($"Garrisons: {holders} types take units in, {settlements} settlements grow into town centres");
    }

    /// <summary>The town centre of a settlement's own nation: the one whose table name ends with the same "(Nation)".</summary>
    private int TownCentreFor(SceneryModel settlement, SortedDictionary<int, SceneryModel> models)
    {
        int open = settlement.Name.LastIndexOf('(');
        if (open < 0)
        {
            return -1;
        }

        string nation = settlement.Name[open..];
        foreach ((int type, SceneryModel model) in models)
        {
            if (_buildingFootprints.ContainsKey(type) && model.Name.Contains("Town Center", StringComparison.OrdinalIgnoreCase)
                && model.Name.EndsWith(nation, StringComparison.OrdinalIgnoreCase))
            {
                return type;
            }
        }

        return -1;
    }

    /// <summary>
    /// One selected building's garrison actions: Unload for anything with units inside, and on
    /// a house the Town Bell, or Return to Work once it has rung.
    /// </summary>
    private void AddGarrisonButtons()
    {
        if (_world is null || _selected.Count != 1 || !_world.IsAlive(_selected[0]) || _world.GetOwner(_selected[0]) != _humanPlayer)
        {
            return;
        }

        int building = _selected[0];
        if (_world.IsBellHouse(building) && !_world.IsUnderConstruction(building))
        {
            bool rung = _world.HasRungBell(_humanPlayer);
            AddActionButton(1, 'B', rung ? 0 : 1, rung ? ReturnToWorkActionName : TownBellActionName,
                rung ? "Return to work: citizens leave the houses for their previous jobs" : "Town Bell: citizens take shelter in the houses", 0, -1f);
            return;
        }

        if (_world.GetTransportCapacity(building) > 0 && _world.GetPassengers(building).Count > 0)
        {
            AddActionButton(6, 'U', building, "ACTION - Unload Transport",
                $"Unload ({_world.GetPassengers(building).Count}/{_world.GetTransportCapacity(building)} inside)", 0, -1f);
        }
    }

    /// <summary>What a selected garrison shows under its name.</summary>
    private string? GarrisonText(int id)
    {
        if (_world is null || _world.GetTransportCapacity(id) is not (int room and > 0))
        {
            return null;
        }

        if (_world.IsSettlement(id))
        {
            return $"Citizens settled {_world.GetSettlers(id)}/{room}";
        }

        return $"{(_playUnits[id].Building ? "Garrison" : "Carrying")} {_world.GetPassengers(id).Count}/{room}";
    }
}
