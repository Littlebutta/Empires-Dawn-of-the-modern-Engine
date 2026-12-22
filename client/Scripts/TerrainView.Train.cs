using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>What a unit costs to train, from the game's technology table.</summary>
public readonly record struct TrainCost(int Wood, int Stone, int Food, int Gold, int Milliseconds);

/// <summary>
/// Buildings that train units: the simulation knows them as units that never move, the view lets
/// the person select one and queue training, and units that come out get their own drawing nodes.
/// </summary>
public partial class TerrainView
{
    private const string TrainerName = "Town Center";
    private const int BuildingHitPoints = 1500;

    /// <summary>Seconds between payments from a building that makes resources by itself, when the table gives it no work time.</summary>
    private const int IncomeIntervalSeconds = 10;
    private const float BuildingRadius = 2f;
    private const int MaxTrainedUnits = 1000;

    // Used only when the technology table has no entry for the unit.
    private static readonly TrainCost FallbackCost = new(0, 0, 50, 0, 20000);

    private readonly List<(PlacedGroup Group, int Count)> _itemCounts = new();

    /// <summary>True when a group's count of items before the match is noted (a loop, not a lambda: one per unit per frame made a quarter of all garbage).</summary>
    private bool HasItemCount(PlacedGroup group)
    {
        foreach ((PlacedGroup noted, _) in _itemCounts)
        {
            if (ReferenceEquals(noted, group))
            {
                return true;
            }
        }

        return false;
    }
    private PanelContainer? _trainPanel;
    private Label? _trainLabel;
    private Button? _trainButton;
    private int _trainerTypeId = -1;
    private int _trainableTypeId = -1;
    private string _trainableName = string.Empty;
    private TrainCost _trainableCost;

    /// <summary>Looks up what an object type costs to train; set by the owner of the view.</summary>
    public Func<int, TrainCost?>? TrainCostLookup { get; set; }

    /// <summary>
    /// Automated check: queues <paramref name="count"/> citizens at the first town centre of a
    /// player. Returns a one-line summary.
    /// </summary>
    public string RunTrainTest(int player, int count, string? building = null)
    {
        if (_world is null)
        {
            return "Train test: no match is running";
        }

        if (!string.IsNullOrWhiteSpace(building))
        {
            // At a building that is not there yet (built by --play-build): ordered once it stands.
            _trainTestBuilding = building.Trim();
            _trainTestCount = count;
            _trainTestPlayer = player;
            return $"Train test: {count} to train at the first finished {_trainTestBuilding} of player {player}";
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == player)
            {
                _selected.Clear();
                _selected.Add(id);
                int typeId = _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? can) && can.Count > 0 ? can[0].TypeId : _trainableTypeId;
                for (int i = 0; i < count; i++)
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Train, new[] { id }, FixVector2.Zero, typeId));
                }

                return $"Train test: {count} of type {typeId} ordered at building {id} of player {player}";
            }
        }

        return $"Train test: player {player} has no building that trains";
    }

    private string? _trainTestBuilding;
    private int _trainTestCount;
    private int _trainTestPlayer;
    private int _trainTestAt = -1;

    /// <summary>
    /// One tick of a train check at a named building: orders the units once the player has a
    /// finished one, then every ten seconds prints the behaviour each of the player's units is in
    /// (checks of the Default Unit Behavior setting).
    /// </summary>
    private void StepTrainTest()
    {
        if (_world is null || _trainTestBuilding is null)
        {
            return;
        }

        if (_trainTestAt < 0)
        {
            for (int id = 0; id < _playUnits.Count; id++)
            {
                if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _trainTestPlayer && !_world.IsUnderConstruction(id)
                    && _playUnits[id].Group.Model.Name.Contains(_trainTestBuilding, StringComparison.OrdinalIgnoreCase)
                    && _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? can) && can.Count > 0)
                {
                    for (int i = 0; i < _trainTestCount; i++)
                    {
                        Issue(new PlayerCommand(_world.Tick + 1, _trainTestPlayer, CommandType.Train, new[] { id }, FixVector2.Zero, can[0].TypeId));
                    }

                    _trainTestAt = _world.Tick;
                    GD.Print($"Train test: {_trainTestCount} of type {can[0].TypeId} ordered at {_playUnits[id].Group.Model.Name.Trim()} ({id}) at tick {_world.Tick}");
                    break;
                }
            }

            return;
        }

        if ((_world.Tick - _trainTestAt) % (10 * SimWorld.TicksPerSecond) != 0)
        {
            return;
        }

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _trainTestPlayer)
            {
                string line = $"{_playUnits[id].Group.Model.Name.Trim()}: {_world.GetStance(id)}";
                counts[line] = counts.TryGetValue(line, out int had) ? had + 1 : 1;
            }
        }

        GD.Print($"Stances at tick {_world.Tick} (default {_world.GetDefaultStance(_trainTestPlayer)?.ToString() ?? "none"}): {string.Join("; ", System.Linq.Enumerable.Select(counts, pair => $"{pair.Value} x {pair.Key}"))}");
    }

    /// <summary>Makes every town centre a unit of the simulation and tells it what citizens are.</summary>
    private void AddTrainers(SimWorld world)
    {
        _trainerTypeId = -1;
        _trainableTypeId = -1;
        foreach (PlacedGroup group in _placedGroups)
        {
            // Town centres, and the other buildings players start with (England's food warehouse).
            bool trainer = group.Model.Name.Contains(TrainerName, StringComparison.OrdinalIgnoreCase);
            if (IsMobile(group) || group.Model.FamilyId != BuildingFamily || group.Items.Count == 0
                || (!trainer && (!group.Items[0].IsUnit || group.Items[0].PlayerIndex < 1)))
            {
                continue;
            }

            for (int i = 0; i < group.Items.Count; i++)
            {
                ScenarioObject item = group.Items[i];
                var position = new FixVector2(Fix64.FromFloatData(item.X), Fix64.FromFloatData(item.Y));
                var stats = new UnitStats(
                    group.Model.HitPoints > 0 ? group.Model.HitPoints : BuildingHitPoints,
                    0,
                    Fix64.Zero,
                    Fix64.FromFloatData(group.Model.LineOfSight),
                    AttackCooldownTicks);
                if (group.Model.Attack > 0 && group.Model.AttackRange > 0f)
                {
                    // Towers on the map shoot as the table says.
                    stats = StatsFor(group.Model) with { HitPoints = stats.HitPoints, SightRange = stats.SightRange };
                }

                int id = world.SpawnUnit(item.PlayerIndex, item.TypeId, position, Fix64.Zero, stats);
                world.SetRadius(id, Fix64.FromFloatData(BuildingRadius));
                if (IsMobileBuildingModel(group.Model))
                {
                    DefineMobileBuildingType(world, item.TypeId, group.Model);
                    world.HoldGround(id);
                }
                else
                {
                    // The ground under a building that was on the map from the start opens again
                    // when it is destroyed (Devin: units could not walk over the wreckage).
                    world.HoldStartGround(id, FootprintCells(group, item));
                }

                Vector2 at = ToVector(position);
                _playUnits.Add(new PlayUnit { Group = group, Index = i, Previous = at, Current = at, Yaw = item.Angle, Building = true });
                if (_trainerTypeId < 0 && trainer)
                {
                    _trainerTypeId = item.TypeId;
                }
            }
        }

        if (_trainerTypeId < 0)
        {
            return;
        }

        foreach (PlacedGroup group in _placedGroups)
        {
            if (!IsMobile(group) || group.Model.FamilyId != CitizenFamily || group.Items.Count == 0 || _trainableTypeId >= 0)
            {
                continue;
            }

            SceneryModel model = group.Model;
            _trainableTypeId = group.Items[0].TypeId;
            _trainableName = model.Name;
            _trainableCost = TrainCostLookup?.Invoke(_trainableTypeId) ?? FallbackCost;
            if (ProductionLookup is not null)
            {
                // The game's tables say who trains what, for every nation on the map.
                continue;
            }

            world.DefineUnitType(new UnitType(
                _trainableTypeId,
                StatsFor(model),
                Fix64.FromFloatData(model.Speed * SpeedScale),
                CarryFor(model),
                TicksPerResource,
                _trainerTypeId,
                _trainableCost.Wood,
                _trainableCost.Stone,
                _trainableCost.Food,
                _trainableCost.Gold,
                Math.Max(1, _trainableCost.Milliseconds * SimWorld.TicksPerSecond / 1000)));
            DefineWorkTimes(world, _trainableTypeId, model);
        }

        DefineProductions(world);
    }

    /// <summary>Gives units that the simulation has just trained a body in the view.</summary>
    private void AddTrainedUnits()
    {
        if (_world is null)
        {
            return;
        }

        while (_playUnits.Count < _world.UnitCount)
        {
            int id = _playUnits.Count;
            int typeId = _world.GetTypeId(id);
            int owner = _world.GetOwner(id);
            Vector2 at = ToVector(_world.GetPosition(id));
            PlacedGroup? group = GroupFor(typeId, owner);
            if (group is not null && _buildingFootprints.ContainsKey(typeId))
            {
                AddBuiltBuilding(id, group, at);
                continue;
            }

            if (group is null || _placedGroups.Count == 0)
            {
                // Nothing on the map shows what it looks like; it plays on unseen.
                _playUnits.Add(new PlayUnit
                {
                    Group = group ?? _placedGroups[0], Index = 0, Previous = at, Current = at, Dead = true, Gone = true, Trained = true,
                });
                continue;
            }

            if (!_runtimeGroups.Contains(group) && !HasItemCount(group))
            {
                _itemCounts.Add((group, group.Items.Count));
            }

            group.Items.Add(new ScenarioObject(typeId, 1_000_000 + id, at.X, at.Y, 0f, 0f, true, owner));
            var unit = new PlayUnit { Group = group, Index = group.Items.Count - 1, Previous = at, Current = at, Trained = true };
            _playUnits.Add(unit);
            unit.AnimationTime = (id * 37 % 1000) / 1000.0;
            ShowFrame(unit, IdleFrame(unit));
            PlaceUnit(unit, at.X, at.Y, GroundHeight(at.X, at.Y), 0f);
            PlayTrainedSound(owner, group.Model);
        }
    }

    /// <summary>Forgets the units trained during play when the match ends.</summary>
    private void RemoveTrainedUnits()
    {
        _retired.Clear();
        foreach ((PlacedGroup group, int count) in _itemCounts)
        {
            if (group.Items.Count > count)
            {
                group.Items.RemoveRange(count, group.Items.Count - count);
                if (!IsMobile(group))
                {
                    ResizeInstances(group);
                }
            }
        }

        _itemCounts.Clear();
        RemoveRuntimeGroups();
        _trainPanel?.QueueFree();
        _trainPanel = null;
        _trainLabel = null;
        _trainButton = null;
    }

    /// <summary>A destroyed building disappears from the map.</summary>
    private void RemoveBuilding(PlayUnit unit, int id)
    {
        if (_world is not null && !_world.HasLeftMap(id))
        {
            // Its rubble stays where it stood.
            LayLeftover(_world.GetTypeId(id), unit.Current, unit.Yaw);
        }

        var hidden = new Transform3D(Basis.Identity.Scaled(Vector3.Zero), new Vector3(0f, -1000f, 0f));
        foreach ((InstanceSet instances, _) in unit.Group.Parts)
        {
            instances.SetInstanceTransform(unit.Index, hidden);
        }

        if (unit.Rolling)
        {
            unit.Rolling = false;
            FreeRollingNodes(unit);
        }

        unit.Dead = true;
        unit.Gone = true;
        _selected.Remove(id);
    }

    /// <summary>Shows what the selected building can train, its queue and how far the first unit is.</summary>
    private void UpdateTrainPanel()
    {
        int building = -1;
        if (_world is not null && _selected.Count == 1 && _playUnits[_selected[0]].Building && _world.IsAlive(_selected[0])
            && _trainableTypeId >= 0 && _world.GetTypeId(_selected[0]) == _trainerTypeId)
        {
            building = _selected[0];
        }

        if (building < 0 || (HasHud && _humanPlayer >= 0))
        {
            if (_trainPanel is not null)
            {
                _trainPanel.Visible = false;
            }

            return;
        }

        if (_trainPanel is null)
        {
            _trainPanel = new PanelContainer();
            _trainPanel.SetAnchorsPreset(LayoutPreset.BottomLeft);
            _trainPanel.GrowVertical = GrowDirection.Begin;
            _trainPanel.Position = new Vector2(12f, -12f);
            var column = new VBoxContainer();
            _trainPanel.AddChild(column);
            _trainLabel = new Label();
            column.AddChild(_trainLabel);
            _trainButton = new Button { CustomMinimumSize = new Vector2(260f, 40f) };
            _trainButton.Pressed += TrainAtSelected;
            column.AddChild(_trainButton);
            _container.AddChild(_trainPanel);
        }

        _trainPanel.Visible = true;
        int queued = _world!.GetTrainQueueLength(building);
        string progress = queued > 0 ? $", first one {_world.GetTrainProgressPermille(building) / 10}% done" : string.Empty;
        _trainLabel!.Text = $"{DisplayName(_playUnits[building].Group.Model.Name)}\nIn training: {queued}{progress}";
        _trainButton!.Text = $"Train {DisplayName(_trainableName)} ({CostText(_trainableCost)})";
        int owner = _world.GetOwner(building);
        _trainButton.Disabled = _world.GetStockpile(owner, ResourceKind.Wood) < _trainableCost.Wood
            || _world.GetStockpile(owner, ResourceKind.Stone) < _trainableCost.Stone
            || _world.GetStockpile(owner, ResourceKind.Food) < _trainableCost.Food
            || _world.GetStockpile(owner, ResourceKind.Gold) < _trainableCost.Gold;
    }

    private void TrainAtSelected()
    {
        if (_world is null || _selected.Count != 1 || !_playUnits[_selected[0]].Building || _trainableTypeId < 0)
        {
            return;
        }

        int building = _selected[0];
        Issue(new PlayerCommand(
            _world.Tick + 1, _world.GetOwner(building), CommandType.Train, new[] { building }, FixVector2.Zero, _trainableTypeId));
    }

    /// <summary>The object table marks entries with a letter or kind code in front ("b  Town Center (English)", "Res - Gold Mine"); people see the rest.</summary>
    private static string DisplayName(string name)
    {
        int space = name.IndexOf(' ');
        string text = space is 1 or 2 ? name[(space + 1)..].TrimStart() : name;
        // Short kind codes in front ("Res - Gold Mine", "Inf09 - Rifleman") are the editor's, not the player's.
        int dash = text.IndexOf(" - ", StringComparison.Ordinal);
        if (dash is > 0 and <= 6 && !text[..dash].Contains(' '))
        {
            text = text[(dash + 3)..].TrimStart();
        }

        int bracket = text.IndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 ? text[..bracket] : text;
    }

    private static string CostText(TrainCost cost)
    {
        var parts = new List<string>();
        if (cost.Food > 0)
        {
            parts.Add($"{cost.Food} food");
        }

        if (cost.Wood > 0)
        {
            parts.Add($"{cost.Wood} wood");
        }

        if (cost.Gold > 0)
        {
            parts.Add($"{cost.Gold} gold");
        }

        if (cost.Stone > 0)
        {
            parts.Add($"{cost.Stone} stone");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "free";
    }
}
