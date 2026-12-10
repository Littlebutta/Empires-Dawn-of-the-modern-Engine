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
/// on each of its four sides and its four corners, eight in all (Devin's description of the
/// original); plots whose ground is blocked are left out. "Farm 1" to "Farm 4" of the nation's
/// style are the crops drawn on them, used in turn.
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

    private readonly List<(MeshInstance3D Patch, StandardMaterial3D Material)> _plotGhosts = new();

    private int _farmPlotsShown;
    private int _prospectsShown;
    private PlacedGroup? _prospectGroup;
    private int _treesShown;
    private PlacedGroup? _forestGroup;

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
            new FixVector2(distance, distance),
            new FixVector2(-distance, distance),
            new FixVector2(-distance, -distance),
            new FixVector2(distance, -distance),
        };
        var slotTypes = new List<int>();
        for (int slot = 0; slot < offsets.Length; slot++)
        {
            slotTypes.Add(plotTypes[slot % plotTypes.Count]);
        }

        int food = plotModel!.YieldKind == 2 && plotModel.YieldAmount >= 1f && float.IsFinite(plotModel.YieldAmount)
            ? (int)plotModel.YieldAmount
            : FallbackPlotFood;
        TrainCost plotCost = TrainCostLookup?.Invoke(plotTypes[0]) ?? new TrainCost(50, 0, 0, 0, 0);
        bool free = granary.Cost.Wood + granary.Cost.Stone + granary.Cost.Food + granary.Cost.Gold == 0;
        world.DefineFarms(new FarmLayout(granary.TypeId, slotTypes, offsets, Fix64.FromFloatData(plotHalf + 0.3f), food, free ? 0 : plotCost.Wood, Fix64.FromFloatData(plotHalf)));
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

        // Farm plots, prospected mines and planted trees are nodes made during play; they are drawn in the order the
        // simulation made them, so that node numbers and drawn objects stay in step.
        IReadOnlyList<FarmPlot> plots = _world.FarmPlots;
        IReadOnlyList<int> mines = _world.ProspectedMines;
        IReadOnlyList<int> trees = _world.PlantedTrees;
        int nextPlot = _farmPlotsShown;
        int nextMine = _prospectsShown;
        int nextTree = _treesShown;
        while (true)
        {
            // The kind of the lowest node not drawn yet: 0 plot, 1 mine, 2 tree.
            int plotNode = nextPlot < plots.Count ? plots[nextPlot].Node : int.MaxValue;
            int mineNode = nextMine < mines.Count ? mines[nextMine] : int.MaxValue;
            int treeNode = nextTree < trees.Count ? trees[nextTree] : int.MaxValue;
            int node = Math.Min(plotNode, Math.Min(mineNode, treeNode));
            if (node == int.MaxValue || node != _nodeObjects.Count)
            {
                // Nodes made some other way would break the order; stop drawing new ones.
                break;
            }

            PlacedGroup? group;
            ScenarioObject item;
            Vector2 at = ToVector(_world.GetNodePosition(node));
            if (node == plotNode)
            {
                FarmPlot plot = plots[nextPlot++];
                group = GroupFor(plot.TypeId, _world.GetOwner(plot.Granary));
                item = new ScenarioObject(plot.TypeId, 2_000_000 + node, at.X, at.Y, GroundHeight(at.X, at.Y), 0f, true, _world.GetOwner(plot.Granary));
            }
            else
            {
                bool tree = node == treeNode;
                if (tree)
                {
                    nextTree++;
                }
                else
                {
                    nextMine++;
                }

                group = tree ? _forestGroup : _prospectGroup;
                ScenarioObject sample = group?.Items[0] ?? default;
                // Each new tree gets its own turn so that a wood does not look combed.
                float angle = tree ? (node * 2.39996f) % MathF.Tau : sample.Angle;
                item = sample with { InstanceId = 2_000_000 + node, X = at.X, Y = at.Y, Z = GroundHeight(at.X, at.Y), Angle = angle };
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

        _treesShown = nextTree;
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

    /// <summary>
    /// While a granary is being placed, shows a see-through patch where each of its plots would
    /// go: green where the plot would be planted, red where the ground is blocked.
    /// </summary>
    private void ShowPlotGhosts(float column, float row)
    {
        FarmLayout? layout = _world?.GetFarmLayout(_placingType);
        if (_world is null || layout is null || layout.PlotHalf <= Fix64.Zero)
        {
            ClearPlotGhosts();
            return;
        }

        while (_plotGhosts.Count < layout.Offsets.Count)
        {
            var material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                NoDepthTest = true,
            };
            var patch = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = Vector3.One },
                MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            _viewport.AddChild(patch);
            _plotGhosts.Add((patch, material));
        }

        float side = layout.PlotHalf.ToFloat() * 2f * GridSpacing;
        for (int slot = 0; slot < _plotGhosts.Count; slot++)
        {
            (MeshInstance3D patch, StandardMaterial3D material) = _plotGhosts[slot];
            if (slot >= layout.Offsets.Count)
            {
                patch.Visible = false;
                continue;
            }

            float x = column + layout.Offsets[slot].X.ToFloat();
            float y = row + layout.Offsets[slot].Y.ToFloat();
            bool usable = _world.CanPlantPlotAt(_placingType, new FixVector2(Fix64.FromFloatData(x), Fix64.FromFloatData(y)));
            material.AlbedoColor = usable ? new Color(1f, 0.9f, 0.45f, 0.45f) : new Color(1f, 0.15f, 0.1f, 0.35f);
            patch.Visible = true;
            patch.Transform = new Transform3D(Basis.FromScale(new Vector3(side * 0.94f, 0.12f, side * 0.94f)), ToWorld(x, y, Math.Max(GroundHeight(x, y), 0f) + 0.1f));
        }
    }

    /// <summary>Takes the plot previews of a granary being placed away.</summary>
    private void ClearPlotGhosts()
    {
        foreach ((MeshInstance3D patch, _) in _plotGhosts)
        {
            if (IsInstanceValid(patch))
            {
                patch.QueueFree();
            }
        }

        _plotGhosts.Clear();
    }

    /// <summary>
    /// Test of the plot previews: starts placing a granary under the middle of the view and
    /// reports how many of its plots would be planted there.
    /// </summary>
    public string RunPlotPreviewTest()
    {
        if (_world is null || _world.FarmGranaryTypes.Count == 0)
        {
            return "Plot preview test: no granary plants plots";
        }

        int granary = -1;
        foreach (int type in _world.FarmGranaryTypes)
        {
            if (_buildingFootprints.ContainsKey(type))
            {
                granary = type;
                break;
            }
        }

        if (granary < 0 || !TryPickGround(Size / 2f, out _))
        {
            return $"Plot preview test: no placeable granary ({granary}) or no ground under the view";
        }

        CancelPlacing();
        _placingType = granary;
        Vector2 middle = Size / 2f + new Vector2(Size.X * 0.2f, Size.Y * 0.02f);
        ShowGhost(middle);
        int usable = 0;
        int shown = 0;
        foreach ((MeshInstance3D patch, StandardMaterial3D material) in _plotGhosts)
        {
            if (patch.Visible)
            {
                shown++;
                usable += material.AlbedoColor.G > 0.5f ? 1 : 0;
            }
        }

        return $"Plot preview test: granary {granary}, {shown} plots shown, {usable} usable";
    }

    /// <summary>True when the selected building is a finished granary of the human player.</summary>
    private bool IsOwnGranarySelected() =>
        _world is not null && _selected.Count == 1 && _world.IsAlive(_selected[0]) && _world.GetOwner(_selected[0]) == _humanPlayer
        && !_world.IsUnderConstruction(_selected[0]) && _playUnits[_selected[0]].Building
        && _playUnits[_selected[0]].Group.Model.Name.Contains("Granary", StringComparison.OrdinalIgnoreCase);
}
