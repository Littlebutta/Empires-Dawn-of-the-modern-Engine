using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Granaries and their farm plots. The game's help says "Granaries are required in order to
/// plant farm plots, which are adjacent to the building. Farmers deposit their harvests in the
/// Granary", and the manual says one citizen works each plot. A finished granary plants a plot
/// on each of its four sides (my reading; the count is not in the tables); "Farm 1" to "Farm 4"
/// of the nation's style are the crops drawn on them.
/// </summary>
public partial class TerrainView
{
    private const int FarmSides = 4;

    /// <summary>Food in a plot when the game's table gives none.</summary>
    private const int FallbackPlotFood = 90000;

    /// <summary>Gap between the granary's edge and its plots, in tiles.</summary>
    private const float PlotGap = 0.05f;

    /// <summary>Finds an object type by the end of its name (for example "Farm 1 (CHI)"); -1 when none.</summary>
    public Func<string, int>? ObjectIdLookup { get; set; }

    private int _farmPlotsShown;
    private int _prospectsShown;
    private PlacedGroup? _prospectGroup;

    /// <summary>
    /// Tells the simulation which plots a granary type plants. Chinese and Korean granaries
    /// plant rice paddies; the others corn and lettuce. Free granaries (the Franks') plant free
    /// plots, as the Franks' "Land Owners" ability says.
    /// </summary>
    private void DefineFarmsFor(SimWorld world, Production granary, SceneryModel granaryModel)
    {
        if (!granaryModel.Name.Contains("Granary", StringComparison.OrdinalIgnoreCase) || ObjectIdLookup is null || _resolveScenery is null)
        {
            return;
        }

        string style = granaryModel.Name.Contains("(CHI)", StringComparison.OrdinalIgnoreCase)
            || granaryModel.Name.Contains("(KOR)", StringComparison.OrdinalIgnoreCase) ? "CHI" : "ENG";
        var plotTypes = new List<int>();
        SceneryModel? plotModel = null;
        for (int side = 1; side <= FarmSides; side++)
        {
            int type = ObjectIdLookup($"Farm {side} ({style})");
            if (type < 0 || _resolveScenery(type) is not { } model)
            {
                return;
            }

            plotTypes.Add(type);
            plotModel ??= model;
        }

        float granaryHalf = HalfSize(granaryModel);
        float plotHalf = HalfSize(plotModel!);
        Fix64 distance = Fix64.FromFloatData(granaryHalf + plotHalf + PlotGap);
        var offsets = new[]
        {
            new FixVector2(distance, Fix64.Zero),
            new FixVector2(Fix64.Zero, distance),
            new FixVector2(-distance, Fix64.Zero),
            new FixVector2(Fix64.Zero, -distance),
        };

        int food = plotModel!.YieldKind == 2 && plotModel.YieldAmount >= 1f && float.IsFinite(plotModel.YieldAmount)
            ? (int)plotModel.YieldAmount
            : FallbackPlotFood;
        TrainCost plotCost = TrainCostLookup?.Invoke(plotTypes[0]) ?? new TrainCost(50, 0, 0, 0, 0);
        bool free = granary.Cost.Wood + granary.Cost.Stone + granary.Cost.Food + granary.Cost.Gold == 0;
        world.DefineFarms(new FarmLayout(granary.TypeId, plotTypes, offsets, Fix64.FromFloatData(plotHalf + 0.3f), food, free ? 0 : plotCost.Wood));
    }

    private static float HalfSize(SceneryModel model)
    {
        if (model.Model.Frames.Count == 0)
        {
            return 1f;
        }

        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        System.Numerics.Vector3 min = model.Model.Frames[0].BoundsMin * scale;
        System.Numerics.Vector3 max = model.Model.Frames[0].BoundsMax * scale;
        return MathF.Max(max.X - min.X, max.Y - min.Y) / 2f;
    }

    /// <summary>
    /// Gives plots the simulation has planted a body on the map, and shows again plots that were
    /// replanted. Plots of a granary that is gone are taken off.
    /// </summary>
    private void ShowFarmPlots()
    {
        if (_world is null)
        {
            return;
        }

        // Farm plots and prospected mines are nodes made during play; they are drawn in the order the
        // simulation made them, so that node numbers and drawn objects stay in step.
        IReadOnlyList<FarmPlot> plots = _world.FarmPlots;
        IReadOnlyList<int> mines = _world.ProspectedMines;
        int nextPlot = _farmPlotsShown;
        int nextMine = _prospectsShown;
        while (nextPlot < plots.Count || nextMine < mines.Count)
        {
            bool plotFirst = nextMine >= mines.Count || (nextPlot < plots.Count && plots[nextPlot].Node < mines[nextMine]);
            int node = plotFirst ? plots[nextPlot].Node : mines[nextMine];
            if (node != _nodeObjects.Count)
            {
                // Nodes made some other way would break the order; stop drawing new ones.
                break;
            }

            PlacedGroup? group;
            ScenarioObject item;
            Vector2 at = ToVector(_world.GetNodePosition(node));
            if (plotFirst)
            {
                FarmPlot plot = plots[nextPlot++];
                group = GroupFor(plot.TypeId, _world.GetOwner(plot.Granary));
                item = new ScenarioObject(plot.TypeId, 2_000_000 + node, at.X, at.Y, GroundHeight(at.X, at.Y), 0f, true, _world.GetOwner(plot.Granary));
            }
            else
            {
                nextMine++;
                group = _prospectGroup;
                ScenarioObject sample = group?.Items[0] ?? default;
                item = sample with { InstanceId = 2_000_000 + node, X = at.X, Y = at.Y, Z = GroundHeight(at.X, at.Y) };
            }

            if (group is null)
            {
                break;
            }

            if (!_runtimeGroups.Contains(group) && !_itemCounts.Exists(entry => ReferenceEquals(entry.Group, group)))
            {
                _itemCounts.Add((group, group.Items.Count));
            }

            group.Items.Add(item);
            ResizeInstances(group);
            _nodeObjects.Add((group, group.Items.Count - 1));
            _nodeShown.Add(true);
        }

        _prospectsShown = nextMine;
        _farmPlotsShown = nextPlot;
        foreach (FarmPlot plot in plots)
        {
            if (plot.Node >= _nodeObjects.Count)
            {
                continue;
            }

            bool wanted = _world.GetNodeAmount(plot.Node) > 0 && _world.IsAlive(plot.Granary);
            if (wanted == _nodeShown[plot.Node])
            {
                continue;
            }

            _nodeShown[plot.Node] = wanted;
            (PlacedGroup group, int index) = _nodeObjects[plot.Node];
            ScenarioObject item = group.Items[index];
            Transform3D placement = wanted
                ? Placement(group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle)
                : new Transform3D(Basis.Identity.Scaled(Vector3.Zero), new Vector3(0f, -1000f, 0f));
            foreach ((MultiMesh instances, Transform3D local) in group.Parts)
            {
                instances.SetInstanceTransform(index, wanted ? placement * local : placement);
            }
        }
    }

    /// <summary>True when the selected building is a finished granary of the human player.</summary>
    private bool IsOwnGranarySelected() =>
        _world is not null && _selected.Count == 1 && _world.IsAlive(_selected[0]) && _world.GetOwner(_selected[0]) == _humanPlayer
        && !_world.IsUnderConstruction(_selected[0]) && _playUnits[_selected[0]].Building
        && _playUnits[_selected[0]].Group.Model.Name.Contains("Granary", StringComparison.OrdinalIgnoreCase);
}
