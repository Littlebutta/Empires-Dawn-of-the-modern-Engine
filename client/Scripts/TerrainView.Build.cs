using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>Something a unit or building can make, from the game's technology and button tables.</summary>
/// <param name="TypeId">Object type that is made.</param>
/// <param name="Name">Name people see.</param>
/// <param name="Icon">Texture name of its button picture, or null.</param>
/// <param name="Slot">Place of its button on the in-game bar, from 1; 0 or less when the table gives none.</param>
/// <param name="Cost">What it costs and how long it takes.</param>
/// <param name="FirstEpoch">First epoch in which it is on offer.</param>
/// <param name="LastEpoch">Last epoch in which it is on offer.</param>
public sealed record Production(int TypeId, string Name, string? Icon, int Slot, TrainCost Cost, int FirstEpoch = 0, int LastEpoch = int.MaxValue)
{
    /// <summary>The game's help text for its button, with the game's text codes; empty when none.</summary>
    public string Help { get; init; } = string.Empty;

    /// <summary>True for a wall section (the technology table's wall entries), which is put down as a line.</summary>
    public bool IsWall { get; init; }

    /// <summary>
    /// The building type that must stand before this can be made (the technology table's
    /// prerequisite, +148): a Barracks for a Tank Factory, an Armory for special units. 0 for none.
    /// </summary>
    public int RequiredTypeId { get; init; }

    /// <summary>The key of its button, as a DirectInput code (the technology table's +200: B for a Barracks); 0 for none.</summary>
    public int Key { get; init; }

    /// <summary>
    /// The number of its technology entry, 0 for none. The button's key is looked up by it when
    /// the bar is drawn, so a key changed on the Customize Hotkeys screen counts at once.
    /// </summary>
    public int TechId { get; init; }

    /// <summary>The key of its button now: the player's key for its entry, or <see cref="Key"/> without an entry.</summary>
    public int KeyNow(Func<int, int> techKey) => TechId > 0 ? techKey(TechId) : Key;
}

/// <summary>An advance to the next epoch that a building can research, from the game's technology table.</summary>
/// <param name="Id">Number of the entry in the technology table.</param>
/// <param name="Name">Name people see.</param>
/// <param name="Icon">Texture name of its button picture, or null.</param>
/// <param name="Slot">Place of its button on the in-game bar, from 1; 0 or less when the table gives none.</param>
/// <param name="Cost">What it costs and how long it takes.</param>
/// <param name="FromEpoch">The epoch in which it is on offer; it leads to the next one.</param>
/// <param name="Makers">Types of the buildings that can research it.</param>
public sealed record Research(int Id, string Name, string? Icon, int Slot, TrainCost Cost, int FromEpoch, IReadOnlyList<int> Makers)
{
    /// <summary>The nation the player becomes with this advance; null for an advance within a nation.</summary>
    public Nation? Becomes { get; init; }

    /// <summary>For a nation choice: the picture and name of the one advance button they share, which opens the choice.</summary>
    public string? ChoiceIcon { get; init; }

    /// <summary>For a nation choice: the name of the shared advance button.</summary>
    public string ChoiceName { get; init; } = string.Empty;

    /// <summary>For such an advance: what each type of the old nations turns into, and the new nation's town centre.</summary>
    public IReadOnlyDictionary<int, int>? Conversions { get; init; }

    /// <summary>The town centre type of the new nation, or -1.</summary>
    public int NewTownCenter { get; init; } = -1;

    /// <summary>The game's help text for its button, with the game's text codes; empty when none.</summary>
    public string Help { get; init; } = string.Empty;

    /// <summary>For a technology or innovation, what it does; null for an advance to the next epoch.</summary>
    public ResearchEffect? Effect { get; init; }

    /// <summary>For a technology that makes a class of units better: what gets better, by how much and for which of the game's unit groups.</summary>
    public IReadOnlyList<ResearchBoost>? Boosts { get; init; }

    /// <summary>For an upgrade, the types that wait for it.</summary>
    public IReadOnlyList<int>? Unlocks { get; init; }
}

/// <summary>
/// Citizens put up buildings and buildings train units: what each can make comes from the
/// game's technology table, the person picks from the in-game bar, and the simulation does the
/// rest. New buildings and units get bodies in the view as the simulation creates them.
/// </summary>
public partial class TerrainView
{
    private static readonly string[] HammerSounds = { "cit-hammer 1", "cit-hammer 2" };

    private readonly Dictionary<int, List<Production>> _makes = new();

    /// <summary>Unit types a citizen makes by hand (China's Siege Craft) rather than a building.</summary>
    private readonly List<int> _handMade = new();
    /// <summary>The game's own name of each type that can be built or trained, as its button says ("Food Warehouse").</summary>
    private readonly Dictionary<int, string> _typeNames = new();

    /// <summary>Cells each building type covers, across and deep.</summary>
    private readonly Dictionary<int, (int Wide, int Deep)> _buildingFootprints = new();

    /// <summary>
    /// Cells a building covers: the object table's ground size (+520/+524, in tiles), or the
    /// model's own outline where that is bigger (the airport's runway).
    /// </summary>
    private static (int Wide, int Deep) FootprintCells(SceneryModel model)
    {
        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        System.Numerics.Vector3 min = model.Model.Frames.Count > 0 ? model.Model.Frames[0].BoundsMin * scale : default;
        System.Numerics.Vector3 max = model.Model.Frames.Count > 0 ? model.Model.Frames[0].BoundsMax * scale : default;
        static int Cells(float table, float outline)
        {
            float size = MathF.Max(float.IsFinite(table) ? table : 0f, outline - 0.15f);
            return Math.Clamp((int)MathF.Round(size, MidpointRounding.AwayFromZero), 1, 16);
        }

        return (Cells(model.FootprintX, max.X - min.X), Cells(model.FootprintY, max.Y - min.Y));
    }
    private readonly List<PlacedGroup> _runtimeGroups = new();
    private readonly List<Node> _runtimeNodes = new();
    private readonly List<(char Kind, int TypeId)> _hudActions = new();
    private const string ReplantActionName = "ACTION - Replant Farms";
    private readonly Dictionary<int, List<Research>> _researchAt = new();

    // The unit groups (rows of the game's unit set table) that the technologies on offer are for.
    private readonly SortedSet<int> _boostScopes = new();
    private int _shownEpoch = -1;

    /// <summary>Lists the epoch advances a building type can research; set by the owner of the view.</summary>
    public Func<int, IReadOnlyList<Research>>? ResearchLookup { get; set; }

    /// <summary>Raised when the human player reaches another epoch, with its number.</summary>
    public event Action<int>? EpochChanged;

    /// <summary>The epoch every player starts in: the first medieval one.</summary>
    public const int FirstEpoch = 5;

    /// <summary>Tells the owner when the human player has become another nation.</summary>
    public event Action<Nation>? NationChanged;

    /// <summary>The advance the human player ordered last; it tells which nation they become.</summary>
    private Research? _humanAdvance;

    /// <summary>Old looks that were replaced when their owner became another nation.</summary>
    private readonly HashSet<(PlacedGroup Group, int Index)> _retired = new();

    private Nation? _humanNation;

    /// <summary>The nation each nation-changing advance joins, by research id.</summary>
    private readonly Dictionary<int, Nation> _advanceNations = new();

    /// <summary>The nation-changing advance last seen for each player (see <see cref="WatchNations"/>).</summary>
    private readonly Dictionary<int, int> _nationAdvanceSeen = new();

    /// <summary>
    /// Keeps <see cref="PlayerNations"/> up to date after an advance in the match made a player a
    /// new nation (Korea joining France at World War I), for the diplomacy list, the herald and
    /// the computer players' choices.
    /// </summary>
    private void WatchNations()
    {
        if (_world is null || PlayerNations is null || _advanceNations.Count == 0)
        {
            return;
        }

        Dictionary<int, Nation>? changed = null;
        foreach ((int player, Nation old) in PlayerNations)
        {
            int advance = _world.GetNationAdvance(player);
            if (advance < 0 || (_nationAdvanceSeen.TryGetValue(player, out int seen) && seen == advance))
            {
                continue;
            }

            _nationAdvanceSeen[player] = advance;
            if (_advanceNations.TryGetValue(advance, out Nation? joined) && joined != old)
            {
                changed ??= new Dictionary<int, Nation>(PlayerNations);
                changed[player] = joined;
                GD.Print($"Player {player} is now {joined.Name} (was {old.Name}).");
            }
        }

        if (changed is not null)
        {
            PlayerNations = changed;
        }
    }

    /// <summary>The wave file of a nation's epoch-up announcement (the game's "Q Epoch Up (...)" sounds).</summary>
    private static string AdvancedAnnouncement(Nation? nation) => HeraldPrefix(nation) + "_civadvanced.wav";

    /// <summary>
    /// Tells the owner when the human player has moved on to another epoch, and rings the bell for
    /// their other finished researches (<see cref="WatchResearch"/>).
    /// </summary>
    private void WatchEpoch()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return;
        }

        int epoch = _world.GetEpoch(_humanPlayer);
        WatchResearch(epoch != _shownEpoch);
        if (epoch != _shownEpoch)
        {
            bool first = _shownEpoch < 0;
            _shownEpoch = epoch;
            if (!first)
            {
                Nation? now = PlayerNations is not null && PlayerNations.TryGetValue(_humanPlayer, out Nation? begun) ? begun : null;
                if (_humanAdvance is { Becomes: { } nation } advance && advance.FromEpoch + 1 == epoch)
                {
                    NationChanged?.Invoke(nation);
                    _humanNation = nation;
                }
                else if (_startNation is { } started)
                {
                    NationChanged?.Invoke(started);
                    _humanNation = started;
                }

                _startNation = null;

                _humanAdvance = null;
                EpochChanged?.Invoke(epoch);

                // The nation's own herald: "We have advanced to a new epoch!" (dbsounds "Q Epoch Up").
                Sounds?.PlayWave(AdvancedAnnouncement(_humanNation ?? now));
            }
        }
    }
    private Func<int, SceneryModel?>? _resolveScenery;
    private int _placingType = -1;

    /// <summary>How many sites were laid with Shift held since this placing began.</summary>
    private int _queuedPlacements;
    private MeshInstance3D? _ghost;
    private StandardMaterial3D? _ghostMaterial;
    private Node3D? _ghostModel;
    private int _ghostModelType = -1;

    /// <summary>
    /// Lists what an object type can make (a citizen's buildings, a building's units), from the
    /// game's tables; set by the owner of the view.
    /// </summary>
    public Func<int, IReadOnlyList<Production>>? ProductionLookup { get; set; }

    /// <summary>True while the person is choosing where a building goes.</summary>
    public bool PlacingBuilding => _placingType >= 0;

    /// <summary>
    /// Automated check: the citizens of a player start the first building they can make (a house
    /// when there is one) on free ground near their town centre. Returns a one-line summary.
    /// </summary>
    public string RunBuildTest(int player, string? buildingName = null)
    {
        if (_world is null)
        {
            return "Build test: no match is running";
        }

        var builders = new List<int>();
        List<Production>? buildings = null;
        Vector2 home = Vector2.Zero;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player)
            {
                continue;
            }

            if (_playUnits[id].Building)
            {
                home = _playUnits[id].Current;
            }
            else if (_makes.TryGetValue(_world.GetTypeId(id), out List<Production>? can) && can.Count > 0)
            {
                buildings = can;
                builders.Add(id);
            }
        }

        if (buildings is null)
        {
            return $"Build test: the citizens of player {player} have nothing to build";
        }

        Production choice = buildings.Find(item => item.Name.Contains(buildingName ?? "House", StringComparison.OrdinalIgnoreCase)
            && _world.IsTypeAvailable(player, item.TypeId)) ?? buildings[0];
        for (int ring = 5; ring < 30 && builders.Count > 0; ring++)
        {
            for (int step = 0; step < 8; step++)
            {
                float angle = step * Mathf.Tau / 8f;
                var spot = new FixVector2(
                    Fix64.FromInt((int)MathF.Floor(home.X + (MathF.Cos(angle) * ring))) + Fix64.FromRatio(1, 2),
                    Fix64.FromInt((int)MathF.Floor(home.Y + (MathF.Sin(angle) * ring))) + Fix64.FromRatio(1, 2));
                if (_world.CanPlaceBuilding(choice.TypeId, spot))
                {
                    // A check, not a game: the price is put in the stockpile so the building always starts.
                    _world.AddToStockpile(player, ResourceKind.Wood, choice.Cost.Wood);
                    _world.AddToStockpile(player, ResourceKind.Stone, choice.Cost.Stone);
                    _world.AddToStockpile(player, ResourceKind.Food, choice.Cost.Food);
                    _world.AddToStockpile(player, ResourceKind.Gold, choice.Cost.Gold);
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Build, builders.ToArray(), spot, choice.TypeId));
                    _selected.Clear();
                    _selected.AddRange(builders);
                    return $"Build test: {builders.Count} citizens of player {player} start '{choice.Name}' (type {choice.TypeId}, "
                        + $"{CostText(choice.Cost)}) at {spot.X.ToFloat():0.0}, {spot.Y.ToFloat():0.0}; citizens can build {buildings.Count} kinds: "
                        + string.Join(", ", buildings.ConvertAll(item => item.Name));
                }
            }
        }

        return $"Build test: no free ground found for '{choice.Name}'";
    }

    /// <summary>
    /// Automated check: gives a player plenty of food and gold and orders the advance to the next
    /// epoch at their first building that offers one. Returns a one-line summary.
    /// </summary>
    public string RunResearchTest(int player, int startEpoch = 0, string? nation = null)
    {
        if (_world is null)
        {
            return "Research test: no match is running";
        }

        if (startEpoch > 0)
        {
            _world.SetEpoch(player, startEpoch);
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != player
                || !_researchAt.TryGetValue(_world.GetTypeId(id), out List<Research>? researches))
            {
                continue;
            }

            Research? research = researches.Find(item => item.FromEpoch == _world.GetEpoch(player) && item.Effect is null
                && (nation is null || item.Becomes is null || item.Becomes.AdvanceName.Equals(nation, StringComparison.OrdinalIgnoreCase)));
            if (research is null)
            {
                continue;
            }

            _world.AddToStockpile(player, ResourceKind.Food, 5000);
            _world.AddToStockpile(player, ResourceKind.Gold, 5000);
            Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Research, new[] { id }, FixVector2.Zero, research.Id));
            if (player == _humanPlayer)
            {
                _humanAdvance = research;
            }
            _selected.Clear();
            _selected.Add(id);
            return $"Research test: player {player} in epoch {_world.GetEpoch(player)} orders '{research.Name}' ({CostText(research.Cost)}, "
                + $"{research.Cost.Milliseconds / 1000} s) at building {id}; icon {research.Icon ?? "none"}, place {research.Slot}";
        }

        return $"Research test: no building of player {player} offers an advance";
    }

    /// <summary>One line on the buildings of a player, for automated checks.</summary>
    public string BuildSummary(int player)
    {
        if (_world is null)
        {
            return "Buildings: no match";
        }

        int finished = 0;
        int unfinished = 0;
        int progress = 0;
        var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == player)
            {
                string kind = DisplayName(_playUnits[id].Group.Model.Name);
                kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
                if (_world.IsUnderConstruction(id))
                {
                    unfinished++;
                    progress = _world.GetBuildProgressPermille(id) / 10;
                }
                else
                {
                    finished++;
                }
            }
        }

        // Citizens that have stood still for a minute and a half without building anything.
        int standing = 0;
        int standingWithNode = 0;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (!_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == player && _world.IsGatherer(id)
                && _playUnits[id].StillTicks > 90 * SimWorld.TicksPerSecond && !_world.IsConstructing(id))
            {
                standing++;
                if (_world.GetGatherNode(id) >= 0)
                {
                    standingWithNode++;
                }
            }
        }

        return $"Buildings of player {player}: {finished} finished, {unfinished} under construction" + (unfinished > 0 ? $" ({progress}% done)" : string.Empty)
            + $"; {standing} citizens standing ({standingWithNode} with a resource)"
            + $"; epoch {_world.GetEpoch(player)}; people {_world.GetPopulation(player)}/{(_world.GetPopulationCapacity(player) == int.MaxValue ? "no limit" : _world.GetPopulationCapacity(player).ToString())}"
            + $"; {string.Join(", ", System.Linq.Enumerable.Select(kinds, pair => $"{pair.Value} {pair.Key}"))}";
    }

    /// <summary>Stops choosing a place for a building. True when a choice was under way.</summary>
    public bool CancelPlacing()
    {
        bool was = _placingType >= 0;
        _placingType = -1;
        _queuedPlacements = 0;
        if (_ghost is not null && IsInstanceValid(_ghost))
        {
            _ghost.QueueFree();
        }

        _ghost = null;
        if (_ghostModel is not null && IsInstanceValid(_ghostModel))
        {
            _ghostModel.QueueFree();
        }

        _ghostModel = null;
        _ghostModelType = -1;
        ClearPlotGhosts();
        ClearWallGhost();
        return was;
    }

    /// <summary>
    /// Tells the simulation what everything on the map can make, nation by nation: each town
    /// centre's units, each citizen's buildings, each of those buildings' units, and so on, as
    /// far as the game's technology table leads.
    /// </summary>
    private void DefineProductions(SimWorld world)
    {
        // Names are per match too: kept from an earlier match, their types joined this one's
        // technology groups, so a loaded game (or a computer that had played before) drifted.
        _typeNames.Clear();
        _mineShaftTypes.Clear();
        _antiAircraftTowerTypes.Clear();
        _siteWeaponOf.Clear();
        _wonderTypes.Clear();
        _missileBaseTypes.Clear();
        _advanceNations.Clear();
        _nationAdvanceSeen.Clear();
        _makes.Clear();
        _buildingFootprints.Clear();
        _researchAt.Clear();
        _boostScopes.Clear();
        _wallSets.Clear();
        _wallSetOfGate.Clear();
        _shownEpoch = -1;
        _researchesHeard = -1;
        _humanNation = null;
        ResetEnigma();
        _humanAdvance = null;
        if (ProductionLookup is null || _resolveScenery is null)
        {
            return;
        }

        var waiting = new Queue<(int TypeId, bool Mobile)>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building)
            {
                waiting.Enqueue((world.GetTypeId(id), false));
            }
        }

        var seen = new HashSet<int>();
        var unitTypes = new HashSet<int>();
        var handMade = new List<(int Maker, Production Item, SceneryModel Model)>();
        void DefineMovingUnit(Production item, SceneryModel model, int maker, bool gathers)
        {
            world.DefineUnitType(new UnitType(
                item.TypeId,
                StatsFor(model),
                Fix64.FromFloatData(WalkSpeed(model)),
                gathers ? CarryFor(model) : 0,
                gathers ? TicksPerResource : 0,
                maker,
                item.Cost.Wood,
                item.Cost.Stone,
                item.Cost.Food,
                item.Cost.Gold,
                Math.Max(1, item.Cost.Milliseconds * SimWorld.TicksPerSecond / 1000)));
            world.SetTypeEpochs(item.TypeId, item.FirstEpoch, item.LastEpoch);
            DefineGunHandling(world, item.TypeId, model);
            if (gathers)
            {
                DefineWorkTimes(world, item.TypeId, model);
            }

            // Room on the ground from the object table (a citizen 0.3 tiles, a tank 1.75 by 1).
            if (model.FootprintX > 0f && model.FootprintY > 0f && model.FootprintX < 8f)
            {
                world.DefineUnitRadius(item.TypeId, Fix64.FromFloatData((model.FootprintX + model.FootprintY) / 4f));
            }

            if (IsMissileModel(model))
            {
                // Germany's V-1 and V-2: kept at the rocket base and launched at a spot.
                world.DefineMissile(item.TypeId);
                if (model.Speed > 0f && model.Acceleration > 0.01f)
                {
                    // They leave at rest and pick up speed by the table's acceleration (V-2: 2.2 / 0.6 = 3.7 s).
                    world.DefineAcceleration(item.TypeId, Math.Clamp((int)MathF.Round(WalkSpeed(model) / model.Acceleration * SimWorld.TicksPerSecond), 1, 30 * SimWorld.TicksPerSecond));
                }
            }
            else if (model.Flies)
            {
                world.DefineAircraft(item.TypeId, model.FuelSeconds is > 0 and < 10000 ? model.FuelSeconds : 0, FuelPercentForVariant(item.TypeId, model.FamilyId));
                if (IsFalconModel(model))
                {
                    // The Korean Falcon flies like a plane but never tires or lands.
                    world.DefineTirelessFlyer(item.TypeId);
                }

                if (IsParatrooperPlane(model))
                {
                    world.DefineParatroopers(item.TypeId, model.ShotsPerAttack, ParatrooperOf(model));
                }
            }

            if (IsShipModel(model))
            {
                // Ships sail only on water; transports carry land units and carriers take planes.
                world.DefineShipType(item.TypeId);
                if (model.FamilyId == SubmarineFamily)
                {
                    // Submarines run under water, heard only by ships and aircraft close by.
                    world.DefineSubmarine(item.TypeId);
                }

                if (model.FamilyId != CarrierFamily && (model.Capacity > 0 || model.Name.Contains("Transport", StringComparison.OrdinalIgnoreCase)))
                {
                    // The table's own capacity: 14 on the transports, and on China's and Korea's
                    // battleships, which carry troops as well as fight.
                    world.DefineTransport(item.TypeId, model.Capacity > 0 ? model.Capacity : TransportCapacity);
                }
                else if (model.FamilyId == CarrierFamily)
                {
                    world.DefineAirbase(item.TypeId);
                }

                DefineFlagship(world, item, model, unitTypes);
            }

            DefineOtherMode(world, item, model, unitTypes);
            DefineHealing(world, item.TypeId, model);
        }

        var standsFor = new Dictionary<int, int>();
        while (waiting.Count > 0)
        {
            (int maker, bool makerMoves) = waiting.Dequeue();
            if (!seen.Add(maker))
            {
                continue;
            }

            if (!makerMoves && ResearchLookup is not null)
            {
                var researches = new List<Research>(ResearchLookup(maker));
                foreach (Research research in researches)
                {
                    world.DefineResearch(new ResearchType(
                        research.Id, research.Makers, research.FromEpoch, research.Effect is null ? research.FromEpoch + 1 : research.FromEpoch,
                        research.Cost.Wood, research.Cost.Stone, research.Cost.Food, research.Cost.Gold,
                        Math.Max(1, research.Cost.Milliseconds * SimWorld.TicksPerSecond / 1000),
                        research.Conversions) { Effect = research.Effect, Unlocks = research.Unlocks, Boosts = research.Boosts });
                    foreach (ResearchBoost boost in research.Boosts ?? Array.Empty<ResearchBoost>())
                    {
                        if (boost.Scope > 0)
                        {
                            _boostScopes.Add(boost.Scope);
                        }
                    }
                    if (research.Becomes is { } nation)
                    {
                        // Joining a new nation trades the old nation's powers for the new one's,
                        // and its rule on houses.
                        world.DefineAdvancePowers(research.Id, nation.Powers);
                        world.DefineAdvanceHousing(research.Id, NeedsNoHouses(nation));
                        _advanceNations[research.Id] = nation;
                    }

                    if (research.NewTownCenter >= 0)
                    {
                        // What the new nation can make has to be known before anyone becomes it.
                        waiting.Enqueue((research.NewTownCenter, false));
                    }
                }

                if (researches.Count > 0)
                {
                    _researchAt[maker] = researches;
                }
            }

            var items = new List<Production>();
            foreach (Production listed in ProductionLookup(standsFor.TryGetValue(maker, out int real) ? real : maker))
            {
                Production item = listed;
                SceneryModel? model = _resolveScenery(item.TypeId);
                if (model is null && !makerMoves && maker == _trainerTypeId && _trainableTypeId >= 0 && !standsFor.ContainsKey(_trainableTypeId))
                {
                    // An install without this nation's citizen model: the citizen that is on the
                    // map takes its place, and puts up the buildings the table gives the real one.
                    standsFor[_trainableTypeId] = item.TypeId;
                    item = item with { TypeId = _trainableTypeId };
                    model = _resolveScenery(item.TypeId);
                }
                if (model is null || model.Model.Frames.Count == 0)
                {
                    continue;
                }

                item = PricedForVariant(item, model);
                bool moves = model.Speed > 0.01f && float.IsFinite(model.Speed) && model.FamilyId != BuildingFamily;
                if (!makerMoves && !moves && _wallSets.ContainsKey(maker))
                {
                    // What a wall section makes is the gate it can become.
                    DefineGate(world, maker, item, model);
                    continue;
                }

                if (moves && makerMoves)
                {
                    // A unit the table has a citizen make (China's Siege Craft: commoners make siege
                    // weapons by hand). Kept for the end, so that a building that trains it stays its home.
                    if (model.FamilyId != CitizenFamily)
                    {
                        handMade.Add((maker, item, model));
                    }

                    continue;
                }

                if (moves == makerMoves)
                {
                    // Buildings train units and citizens put up buildings, never the other way round.
                    continue;
                }

                if (moves && model.Flies && _resolveScenery(maker) is { FamilyId: CarrierFamily })
                {
                    // A carrier is an airbase only for the planes it launches.
                    world.DefineAirbaseServes(maker, item.TypeId);
                }

                if (moves)
                {
                    // A unit type has one home: the first building that lists it.
                    if (!unitTypes.Add(item.TypeId))
                    {
                        continue;
                    }

                    bool gathers = model.FamilyId == CitizenFamily || IsFishingBoat(model);
                    DefineMovingUnit(item, model, maker, gathers);

                    items.Add(item);
                    _typeNames.TryAdd(item.TypeId, item.Name);
                    if (gathers || model.FamilyId == CarrierFamily)
                    {
                        // Citizens put up buildings; a carrier builds its own planes (Devin: it
                        // had no buttons, so nothing could be bought or sent out from it).
                        waiting.Enqueue((item.TypeId, true));
                    }

                    continue;
                }

                if (ForeignBuilding(model.Name, maker))
                {
                    // The game lists some nations' buildings under every citizen (Russia's airport);
                    // each nation builds only its own.
                    continue;
                }

                if (_buildingFootprints.ContainsKey(item.TypeId))
                {
                    // Already defined for another citizen: this one may build it too.
                    world.AllowBuilder(item.TypeId, maker);
                    items.Add(item);
                    continue;
                }

                bool trap = model.Name.Contains("Booby Trap", StringComparison.OrdinalIgnoreCase);
                SceneryModel armed = model;
                if (trap && model.Attack <= 0 && _resolveScenery(ArmedEnglishTrap) is { Attack: > 0 } spikes)
                {
                    // The button builds "Booby Trap Building (ENG)", which has no weapon of its own;
                    // the finished pit strikes as the table's "Booby Trap (ENG)" does.
                    armed = spikes;
                }

                (int wide, int deep) = item.IsWall ? (1, 1) : FootprintCells(model);
                bool dropSite = model.Name.Contains("Town Center", StringComparison.OrdinalIgnoreCase)
                    || model.Name.Contains("Settlement", StringComparison.OrdinalIgnoreCase);
                world.DefineBuildingType(new BuildingType(
                    item.TypeId,
                    HitPointsForVariant(model.HitPoints > 0 ? model.HitPoints : BuildingHitPoints, item.TypeId, model.FamilyId),
                    Fix64.FromFloatData(Math.Max(wide, deep) / 2f),
                    Fix64.FromFloatData(model.LineOfSight),
                    maker,
                    item.Cost.Wood,
                    item.Cost.Stone,
                    item.Cost.Food,
                    item.Cost.Gold,
                    Math.Max(1, item.Cost.Milliseconds * SimWorld.TicksPerSecond / 1000),
                    (wide - 1) / 2,
                    (deep - 1) / 2,
                    dropSite)
                {
                    Width = wide,
                    Depth = deep,
                    // A pillbox has a reach and a rate of fire but no weapon: those inside are its weapon.
                    Weapon = (armed.Attack > 0 || FiresWithGarrison(armed)) && armed.AttackRange > 0f
                        ? StatsFor(armed) with { AttackDamage = AttackForVariant(armed.Attack, item.TypeId, model.FamilyId) }
                        : null,
                });
                _buildingFootprints[item.TypeId] = (wide, deep);
                _typeNames.TryAdd(item.TypeId, item.Name);
                if (trap)
                {
                    // Every trap is spent when it springs: the spike pit too (Devin, 2026-12-17: it
                    // should trigger and destroy itself), although its table row has a 50 s reload.
                    world.DefineTrapType(item.TypeId, oneShot: true);
                }

                if (item.IsWall)
                {
                    DefineWall(world, item, model);
                }

                if (model.Name.Contains("Dock", StringComparison.OrdinalIgnoreCase))
                {
                    // Docks stand on the water's edge: part on land, part on water.
                    world.DefineShoreBuildingType(item.TypeId);
                }

                DefineFarmsFor(world, item, model);
                DefineMobileBuildingType(world, item.TypeId, model);
                if (model.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) || model.Name.Contains("Tower", StringComparison.OrdinalIgnoreCase)
                    || model.Name.Contains("Gate", StringComparison.OrdinalIgnoreCase))
                {
                    world.DefineDefensiveType(item.TypeId);
                }

                if (model.Name.Contains("Missile Base", StringComparison.OrdinalIgnoreCase) || model.Name.Contains("Rocket Base", StringComparison.OrdinalIgnoreCase))
                {
                    world.DefineMissileBase(item.TypeId);
                    _missileBaseTypes.Add(item.TypeId);
                }

                if (SiteUnitLookup?.Invoke(item.TypeId) is int becomes and > 0 && _resolveScenery(becomes) is { } weapon
                    && weapon.Model.Frames.Count > 0 && weapon.Speed > 0.01f && float.IsFinite(weapon.Speed) && weapon.FamilyId != BuildingFamily)
                {
                    // China's Siege Craft: the commoner puts up a site that becomes the weapon.
                    if (unitTypes.Add(becomes))
                    {
                        DefineMovingUnit(item with { TypeId = becomes, Name = weapon.Name, Cost = default }, weapon, item.TypeId, gathers: false);
                        _typeNames.TryAdd(becomes, weapon.Name);
                    }

                    world.DefineSiteBecomes(item.TypeId, becomes);
                    _siteWeaponOf[item.TypeId] = becomes;
                    GD.Print($"Siege Craft: {item.Name} becomes {weapon.Name}");
                }

                if (model.Name.Contains("Fortress", StringComparison.OrdinalIgnoreCase))
                {
                    world.DefineFortressType(item.TypeId);
                }

                if (model.Name.Contains(AntiAircraftTower, StringComparison.OrdinalIgnoreCase))
                {
                    // (Shown as "AA Flak Cannon".)
                    _antiAircraftTowerTypes.Add(item.TypeId);
                }

                if (model.Name.Contains("Mine Shaft", StringComparison.OrdinalIgnoreCase))
                {
                    // (Shown as "Mining Camp".)
                    _mineShaftTypes.Add(item.TypeId);
                    // The game's program (0x6dd89c, types 264 and 1511) makes a unit of gold each time
                    // the gold work time (+320: 872 ms) runs out, or of stone (+324: 1250 ms), takes it
                    // from the mine and hands in the table's payment (+416: 10) at once.
                    IReadOnlyList<float> pace = model.WorkMilliseconds;
                    if (model.YieldAmount >= 1f && float.IsFinite(model.YieldAmount) && pace.Count > 4 && pace[3] >= 1f && pace[4] >= 1f)
                    {
                        world.DefineMineShaftWork(item.TypeId, (int)model.YieldAmount, Mathf.RoundToInt(pace[3]), Mathf.RoundToInt(pace[4]));
                    }
                    else
                    {
                        world.DefineMiningCampType(item.TypeId);
                    }
                }

                if (model.Name.Contains("Airport", StringComparison.OrdinalIgnoreCase) || model.Name.Contains("Carrier", StringComparison.OrdinalIgnoreCase))
                {
                    DefineRunway(world, item.TypeId, model);
                }

                if (model.Name.Contains("Airport", StringComparison.OrdinalIgnoreCase))
                {
                    _levelledTypes.Add(item.TypeId);
                }

                // Room for people from the game's table (houses 10); a wonder can win the match.
                world.DefineHousing(item.TypeId, model.Housing);
                if (model.KeepsOwnerIn)
                {
                    // While a player has one of these finished, they are not defeated (dbobjects +594).
                    world.DefineKeepsOwnerIn(item.TypeId);
                }

                if (model.Name.Contains("Wonder", StringComparison.OrdinalIgnoreCase))
                {
                    world.DefineWonder(item.TypeId);
                    _wonderTypes.Add(item.TypeId);
                    DefineWonderPower(world, item.TypeId, model);
                }

                if (IsFoodWarehouse(item.TypeId) && model.YieldAmount >= 1f && float.IsFinite(model.YieldAmount))
                {
                    // England's food warehouse: the game's program (0x6dd82e) makes a unit of food each
                    // time its work time runs out, the third one in the table (+316: 1430 ms), and hands
                    // in the table's payment (+416: 10) at once. With no such time, 10 every 10 s.
                    IReadOnlyList<float> pace = model.WorkMilliseconds;
                    int unitTime = pace.Count > 2 && pace[2] >= 1f && float.IsFinite(pace[2]) ? Mathf.RoundToInt(pace[2]) : 0;
                    world.DefineIncome(new BuildingIncome(item.TypeId, ResourceKind.Food, (int)model.YieldAmount, IncomeIntervalSeconds * SimWorld.TicksPerSecond, unitTime));
                }

                world.SetTypeEpochs(item.TypeId, item.FirstEpoch, item.LastEpoch);
                items.Add(item);
                waiting.Enqueue((item.TypeId, false));
            }

            if (items.Count > 0)
            {
                _makes[maker] = items;
            }

        }

        _handMade.Clear();
        foreach ((int maker, Production item, SceneryModel model) in handMade)
        {
            if (!unitTypes.Add(item.TypeId))
            {
                continue;
            }

            DefineMovingUnit(item, model, maker, gathers: false);
            _typeNames.TryAdd(item.TypeId, item.Name);
            _handMade.Add(item.TypeId);
            if (model.Flies && _resolveScenery(maker) is { FamilyId: CarrierFamily })
            {
                // A carrier builds its own planes, keeps them in its hangar until they are sent
                // out, and is an airbase only for them (Devin: other planes cannot land on it).
                world.DefineAirbaseServes(maker, item.TypeId);
            }
            if (!_makes.TryGetValue(maker, out List<Production>? list))
            {
                list = new List<Production>();
                _makes[maker] = list;
            }

            list.Add(item);
        }

        // Prerequisites last, once every type is known: one that names a building nobody can
        // put up would lock its unit for good, so those are left out.
        int gated = 0;
        foreach (List<Production> list in _makes.Values)
        {
            foreach (Production item in list)
            {
                if (item.RequiredTypeId > 0 && item.RequiredTypeId != item.TypeId && _buildingFootprints.ContainsKey(item.RequiredTypeId))
                {
                    world.DefineRequiredBuilding(item.TypeId, item.RequiredTypeId);
                    gated++;
                }
            }
        }

        GD.Print($"Prerequisites: {gated} types wait for a building");
        DefineTableEffects(world, unitTypes);
        DefineArsonFire(world);
        if (_handMade.Count > 0)
        {
            GD.Print($"Siege Craft: citizens make {string.Join(", ", _handMade.ConvertAll(id => _typeNames.GetValueOrDefault(id, id.ToString())))}");
        }
    }

    /// <summary>
    /// The drawing group for an object type of a player; made on the spot for kinds that were
    /// not on the map when the match began. Null when the game has no model for the type.
    /// </summary>
    private PlacedGroup? GroupFor(int typeId, int owner)
    {
        foreach (PlacedGroup group in _placedGroups)
        {
            if (group.Items.Count > 0 && group.Items[0].IsUnit && group.Items[0].TypeId == typeId && group.Items[0].PlayerIndex == owner
                && !_wallPieceGroups.Contains(group))
            {
                return group;
            }
        }

        SceneryModel? model = _resolveScenery?.Invoke(typeId);
        if (model is null || _textureLoader is null)
        {
            return null;
        }

        Color teamColor = owner >= 0 && owner < _objects.Players.Count
            ? new Color(_objects.Players[owner].Red, _objects.Players[owner].Green, _objects.Players[owner].Blue)
            : new Color(0.75f, 0.75f, 0.75f);
        float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
        var groupParts = new List<(InstanceSet Instances, Transform3D Local)>();
        bool mobile = model.Speed > 0.01f && float.IsFinite(model.Speed) && model.FamilyId != BuildingFamily;
        if (!mobile)
        {
            // Buildings are drawn by shared instanced meshes, like the ones the map began with.
            var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            CollectParts(model.Model, 0, model.TextureName, _textureLoader, null, teamColor, parts);
            if (parts.Count == 0)
            {
                return null;
            }

            foreach ((ArrayMesh mesh, Transform3D local) in parts)
            {
                var multiMesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = 0 };
                var node = new MultiMeshInstance3D { Multimesh = multiMesh };
                _scenery.AddChild(node);
                _runtimeNodes.Add(node);
                groupParts.Add((new InstanceSet(multiMesh), local));
            }
        }

        var made = new PlacedGroup(model, new List<ScenarioObject>(), groupParts, scale, teamColor);
        _placedGroups.Add(made);
        _runtimeGroups.Add(made);
        return made;
    }

    /// <summary>Gives a building that the simulation has just started a body in the view.</summary>
    private void AddBuiltBuilding(int id, PlacedGroup group, Vector2 at)
    {
        if (_world is not null && _buildingFootprints.TryGetValue(_world.GetTypeId(id), out (int Wide, int Deep) ground))
        {
            // Rubble and stumps on its ground are cleared away.
            ClearLeftoversUnder(at, (Math.Max(ground.Wide, ground.Deep) * 0.5f) + 0.5f);
        }

        if (!_runtimeGroups.Contains(group) && !HasItemCount(group))
        {
            _itemCounts.Add((group, group.Items.Count));
        }

        int owner = _world!.GetOwner(id);
        if (_levelledTypes.Contains(_world.GetTypeId(id)))
        {
            // The airport's model runs off one way along its strip: it is drawn so that the
            // middle of hangar and strip together sits on the building's ground plan.
            at += ModelCentreOffset(group.Model);
            LevelGroundUnder(at, group.Model.Model, group.Scale);
        }

        group.Items.Add(new ScenarioObject(_world.GetTypeId(id), 1_000_000 + id, at.X, at.Y, GroundHeight(at.X, at.Y), 0f, true, owner));
        ResizeInstances(group);
        _playUnits.Add(new PlayUnit { Group = group, Index = group.Items.Count - 1, Previous = at, Current = at, Building = true, Trained = true });
    }

    /// <summary>Makes a group's instanced meshes match its list of items again.</summary>
    private void ResizeInstances(PlacedGroup group)
    {
        var hidden = new Transform3D(Basis.Identity.Scaled(Vector3.Zero), new Vector3(0f, -1000f, 0f));
        foreach ((InstanceSet instances, Transform3D local) in group.Parts)
        {
            instances.InstanceCount = group.Items.Count;
            for (int i = 0; i < group.Items.Count; i++)
            {
                ScenarioObject item = group.Items[i];
                instances.SetInstanceTransform(i, Placement(group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle) * local);
            }

            foreach (PlayUnit unit in _playUnits)
            {
                if (unit.Building && unit.Gone && ReferenceEquals(unit.Group, group) && unit.Index < group.Items.Count)
                {
                    instances.SetInstanceTransform(unit.Index, hidden);
                }
            }

            foreach ((PlacedGroup old, int index) in _retired)
            {
                if (ReferenceEquals(old, group) && index < group.Items.Count)
                {
                    instances.SetInstanceTransform(index, hidden);
                }
            }
        }

        foreach (PlayUnit unit in _playUnits)
        {
            if (ReferenceEquals(unit.Group, group))
            {
                unit.BuildShown = -1;
            }
        }
    }

    /// <summary>A building under construction rises out of the ground as the work goes on.</summary>
    private void UpdateConstruction()
    {
        if (_world is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.Building && !unit.Gone && (unit.FogHidden || unit.FogFrozen || (!_world.IsAlive(id) && RememberedInFog(unit))))
            {
                // Out of sight a building stays as the player last saw it.
                continue;
            }

            if (unit.Building && unit.Trained && !unit.Gone && _world.IsAlive(id) && _world.IsTrap(id))
            {
                // Traps lie flat: their spikes come up only when they spring.
                ShowTrap(id, unit);
                continue;
            }

            if (!unit.Building || !unit.Trained || unit.Gone || !_world.IsAlive(id))
            {
                if (_scaffolds.ContainsKey(id))
                {
                    ShowScaffold(id, unit, default, false);
                }

                continue;
            }

            int progress = _world.GetBuildProgressPermille(id);
            if (progress < 1000)
            {
                unit.SeenUnfinished = true;
            }
            else if (unit.SeenUnfinished)
            {
                // Finished: "Armory complete!" and the like, from the building's unit file.
                unit.SeenUnfinished = false;
                PlayTrainedSound(_world.GetOwner(id), unit.Group.Model);
            }

            if (progress == unit.BuildShown)
            {
                continue;
            }

            unit.BuildShown = progress;
            ScenarioObject item = unit.Group.Items[unit.Index];
            Transform3D placement = Placement(unit.Group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
            float height = TryGroundBox(unit, out _, out Vector3 top) ? Math.Max(0.5f, top.Y) : 2f;
            // While it is being built the game shows a wooden scaffold of the building's size; the
            // finished building takes its place. Without a scaffold model the building comes up out
            // of the ground instead.
            // Walls and gates rise without a scaffold.
            ShowScaffold(id, unit, item, progress < 1000 && !IsWallOrGateType(_world.GetTypeId(id)));
            // The building rises out of the ground inside its scaffold as the work goes on.
            float sunk = height * 0.98f * (1f - (progress / 1000f));
            var shown = new Transform3D(placement.Basis, placement.Origin - new Vector3(0f, sunk, 0f));
            foreach ((InstanceSet instances, Transform3D local) in unit.Group.Parts)
            {
                instances.SetInstanceTransform(unit.Index, shown * local);
            }
        }
    }

    /// <summary>Scaffolds on the map, by building.</summary>
    private readonly Dictionary<int, Node3D> _scaffolds = new();

    /// <summary>
    /// Puts up or takes down the scaffold of a building under construction: the game's "Scaffolding
    /// 1x1/2x2/3x3" object that fits the building's ground, or the dock's own. True when the building
    /// has a scaffold to show.
    /// </summary>
    private bool ShowScaffold(int id, PlayUnit unit, ScenarioObject item, bool wanted)
    {
        if (!wanted || _world is null || !_world.IsAlive(id))
        {
            if (_scaffolds.Remove(id, out Node3D? old) && IsInstanceValid(old))
            {
                old.QueueFree();
            }

            return false;
        }

        if (_scaffolds.ContainsKey(id))
        {
            return true;
        }

        // The game's scaffolds are named by their posts: one-tile buildings get the 1x1, anything
        // bigger the 3x3 (Devin: the two-tile storehouse uses the 3x3), the dock its own.
        int tiles = _buildingFootprints.TryGetValue(_world.GetTypeId(id), out (int Wide, int Deep) cells)
            ? Math.Max(cells.Wide, cells.Deep)
            : 2;
        int scaffoldType = unit.Group.Model.Name.Contains("Dock", StringComparison.OrdinalIgnoreCase) ? ScaffoldDock
            : tiles <= 1 ? Scaffold1x1
            : Scaffold3x3;
        if (_resolveScenery?.Invoke(scaffoldType) is not { } model || _textureLoader is null || model.Model.Frames.Count == 0)
        {
            return false;
        }

        var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
        CollectParts(model.Model, 0, model.TextureName, _textureLoader, null, unit.Group.TeamColor, parts);
        if (parts.Count == 0)
        {
            return false;
        }

        // Stretched to hug the finished building: as wide, deep and tall as its model, a hair
        // outside it, and centred on it.
        System.Numerics.Vector3 low = model.Model.Frames[0].BoundsMin;
        System.Numerics.Vector3 high = model.Model.Frames[0].BoundsMax;
        OpenEDMW.Assets.Models.CemModel built = unit.Group.Model.Model;
        System.Numerics.Vector3 buildLow = built.Frames.Count > 0 ? built.Frames[0].BoundsMin * unit.Group.Scale : new System.Numerics.Vector3(-1f, -1f, 0f);
        System.Numerics.Vector3 buildHigh = built.Frames.Count > 0 ? built.Frames[0].BoundsMax * unit.Group.Scale : new System.Numerics.Vector3(1f, 1f, 2f);
        const float Hug = 1.06f;
        var stretch = new Vector3(
            (buildHigh.X - buildLow.X) * Hug / MathF.Max(0.01f, high.X - low.X),
            MathF.Max(0.3f, buildHigh.Z) * Hug / MathF.Max(0.01f, high.Z),
            (buildHigh.Y - buildLow.Y) * Hug / MathF.Max(0.01f, high.Y - low.Y));
        // Model X runs along the map's X and model Y along its -Z; the scaffold's own middle is moved onto the building's.
        var offset = new Vector3(
            ((buildLow.X + buildHigh.X) / 2f) - (((low.X + high.X) / 2f) * stretch.X),
            0f,
            -(((buildLow.Y + buildHigh.Y) / 2f) - (((low.Y + high.Y) / 2f) * stretch.Z)));
        var node = new Node3D
        {
            Position = ToWorld(item.X, item.Y, Math.Max(GroundHeight(item.X, item.Y), 0f)),
            Rotation = new Vector3(0f, item.Angle, 0f),
        };
        var body = new Node3D { Scale = stretch, Position = offset };
        node.AddChild(body);
        foreach ((ArrayMesh mesh, Transform3D local) in parts)
        {
            body.AddChild(new MeshInstance3D { Mesh = mesh, Transform = local });
        }

        if (DirtPatch(node, buildLow, buildHigh) is { } dirt)
        {
            node.AddChild(dirt);
        }

        _scenery.AddChild(node);
        _scaffolds[id] = node;
        return true;
    }

    private StandardMaterial3D? _dirtMaterial;

    /// <summary>
    /// The bare, trodden earth under a building site: the game's own "sfx_xtowergrounding_square"
    /// ground patch, a little wider than the building and laid over the ground's bumps. It goes
    /// with the scaffold when the building is finished.
    /// </summary>
    private MeshInstance3D? DirtPatch(Node3D site, System.Numerics.Vector3 buildLow, System.Numerics.Vector3 buildHigh, StandardMaterial3D? material = null)
    {
        if (material is null && _dirtMaterial is null)
        {
            if (_textureLoader?.Invoke("sfx_xtowergrounding_square") is not { } dirt)
            {
                return null;
            }

            _dirtMaterial = new StandardMaterial3D
            {
                AlbedoTexture = dirt,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                Roughness = 1f,
                RenderPriority = -1,
            };
        }

        const float Spread = 1.5f;
        const int Steps = 8;
        const float Lift = 0.04f;
        float halfX = MathF.Max(0.6f, (buildHigh.X - buildLow.X) * Spread / 2f);
        float halfZ = MathF.Max(0.6f, (buildHigh.Y - buildLow.Y) * Spread / 2f);
        var middle = new Vector3((buildLow.X + buildHigh.X) / 2f, 0f, -(buildLow.Y + buildHigh.Y) / 2f);
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        var basis = new Basis(Vector3.Up, site.Rotation.Y);
        Vector3 Corner(int i, int j)
        {
            var local = middle + new Vector3((-1f + (2f * i / Steps)) * halfX, 0f, (-1f + (2f * j / Steps)) * halfZ);
            Vector3 world = site.Position + (basis * local);
            // Map columns run along X and rows along -Z.
            local.Y = GroundHeight(world.X, -world.Z) - site.Position.Y + Lift;
            return local;
        }

        for (int j = 0; j < Steps; j++)
        {
            for (int i = 0; i < Steps; i++)
            {
                (int I, int J)[] corners = { (i, j), (i + 1, j), (i + 1, j + 1), (i, j), (i + 1, j + 1), (i, j + 1) };
                foreach ((int ci, int cj) in corners)
                {
                    tool.SetNormal(Vector3.Up);
                    tool.SetUV(new Vector2((float)ci / Steps, (float)cj / Steps));
                    tool.AddVertex(Corner(ci, cj));
                }
            }
        }

        return new MeshInstance3D
        {
            Mesh = tool.Commit(),
            MaterialOverride = material ?? _dirtMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    // dbobjects "Scaffolding 1x1/2x2/3x3" and "Scaffolding - Dock".
    private const int Scaffold1x1 = 56;
    private const int Scaffold2x2 = 184;
    private const int Scaffold3x3 = 200;
    private const int ScaffoldDock = 1969;

    /// <summary>Takes away the groups made during the match.</summary>
    private void RemoveRuntimeGroups()
    {
        CancelPlacing();
        foreach (Node3D scaffold in _scaffolds.Values)
        {
            if (IsInstanceValid(scaffold))
            {
                scaffold.QueueFree();
            }
        }

        _scaffolds.Clear();
        foreach (PlacedGroup group in _runtimeGroups)
        {
            _placedGroups.Remove(group);
        }

        _runtimeGroups.Clear();
        foreach (Node node in _runtimeNodes)
        {
            if (IsInstanceValid(node))
            {
                node.QueueFree();
            }
        }

        _runtimeNodes.Clear();
        ResetLeftovers();
        ResetComputerTowns();
        _makes.Clear();
        _buildingFootprints.Clear();
        _researchAt.Clear();
        ResetWalls();
        ResetRoads();
        ResetDecodeAhead();
        ClearHerds();
        ResetHotkeys();
    }

    /// <summary>The buttons of the bar for what is selected: a building's units or a citizen's buildings.</summary>
    private void CollectHudButtons()
    {
        _hudButtons.Clear();
        _hudActions.Clear();
        if (_world is null || _selected.Count == 0 || _humanPlayer < 0)
        {
            return;
        }

        // With several selected, the one Tab stepped to (else the first) shows its buttons.
        int first = HudSubject;
        if (!_world.IsAlive(first) || _world.GetOwner(first) != _humanPlayer)
        {
            return;
        }

        _makes.TryGetValue(_world.GetTypeId(first), out List<Production>? items);
        items ??= new List<Production>();
        bool building = _playUnits[first].Building;
        if (building && _world.IsUnderConstruction(first))
        {
            return;
        }

        var used = new HashSet<int>();
        if (building && _researchAt.TryGetValue(_world.GetTypeId(first), out List<Research>? researches))
        {
            bool choiceShown = false;
            foreach (Research research in researches)
            {
                if (research.FromEpoch != _world.GetEpoch(_humanPlayer)
                    || (research.Effect is null && _world.IsBeyondLastEpoch(research.FromEpoch + 1))
                    || (research.Effect is not null && _world.HasResearched(_humanPlayer, research.Id)))
                {
                    continue;
                }

                if (research.Becomes is not null)
                {
                    // The advance to World War I is one button; it opens the choice of nation.
                    if (!choiceShown && NationChoices(researches).Count > 0)
                    {
                        choiceShown = true;
                        AddNationChoiceButton(research, used, first);
                    }

                    continue;
                }

                int place = research.Slot > 0 ? research.Slot : 14;
                while (!used.Add(place))
                {
                    place++;
                }

                bool running = _world.IsResearching(_humanPlayer, research.Id);
                TrainCost price = PriceNow(_humanPlayer, research);
                _hudButtons.Add(new HudButton(
                    place, research.Icon, research.Name, $"{research.Name} ({CostText(price)})",
                    (research.Effect is null ? !_world.IsAdvancing(_humanPlayer) : !running) && CanAfford(_humanPlayer, price), running ? 1 : 0,
                    _world.GetResearchInProgress(first) == research.Id ? _world.GetTrainProgressPermille(first) / 1000f : -1f)
                {
                    Help = research.Help,
                    Key = TechKey(research.Id),
                });
                _hudActions.Add(('r', research.Id));
            }
        }

        if (building && SelectedMobileBuilding() >= 0)
        {
            (string? icon, int slot) = ActionButtonLookup?.Invoke(MoveActionName) ?? (null, 0);
            slot = slot > 0 ? slot : MoveButtonSlot;
            used.Add(slot);
            bool packed = _world.IsPacked(first);
            _hudButtons.Add(new HudButton(slot, icon, "Move", packed ? "On the move" : "Move: click, then click where it should go (right click to cancel)", !packed, 0, _movingBuilding == first ? 1f : -1f)
            {
                Key = ActionKey(MoveActionName),
            });
            _hudActions.Add(('v', first));
        }

        if (building)
        {
            AddGateButton(first, used);
            AddEnigmaButtons(first, used);
        }

        if (building && IsOwnGranarySelected())
        {
            (string? icon, int slot) = ActionButtonLookup?.Invoke(ReplantActionName) ?? (null, 0);
            slot = slot > 0 ? slot : 41;
            used.Add(slot);
            _hudButtons.Add(new HudButton(slot, icon, "Replant Farms", "Replant Farms that have been destroyed or removed.", true, 0, -1f)
            {
                Key = ActionKey(ReplantActionName),
            });
            _hudActions.Add(('p', first));
        }

        // A herd's Ox gestates its animals the way a building trains units.
        bool gestates = building || IsGestator(first);
        foreach (Production item in items)
        {
            // A commoner of China makes its siege weapons the way a building trains units.
            bool trains = gestates || _handMade.Contains(item.TypeId);
            if (!_world.IsTypeOnOffer(_humanPlayer, item.TypeId))
            {
                continue;
            }

            // Still waiting for a building: the button shows, greyed, and says what it needs.
            bool locked = !_world.HasRequiredBuilding(_humanPlayer, item.TypeId);
            TrainCost cost = item.Cost;
            if (!trains && _world.GetBuildingPricePercent(_humanPlayer, item.TypeId) is var share and < 100)
            {
                // War Footing: what the player really pays for a building.
                cost = new TrainCost(cost.Wood * share / 100, cost.Stone * share / 100, cost.Food * share / 100, cost.Gold * share / 100, cost.Milliseconds);
            }
            else if (trains && _world.GetTrainCost(_humanPlayer, item.TypeId) is var real && (real.Wood, real.Stone, real.Food, real.Gold) != (0, 0, 0, 0)
                && (real.Wood, real.Stone, real.Food, real.Gold) != (cost.Wood, cost.Stone, cost.Food, cost.Gold))
            {
                // A cost-reduction innovation or Lorraine Iron: what the player really pays for a unit.
                cost = new TrainCost(real.Wood, real.Stone, real.Food, real.Gold, cost.Milliseconds);
            }

            int slot = item.Slot > 0 ? item.Slot : 1;
            if (IsGestator(first) && !OxPageShows(item.TypeId, ref slot))
            {
                continue;
            }

            while (!used.Add(slot))
            {
                slot++;
            }

            int queued = 0;
            if (trains)
            {
                for (int place = 0; place < _world.GetTrainQueueLength(first); place++)
                {
                    queued += _world.GetTrainQueueType(first, place) == item.TypeId ? 1 : 0;
                }
            }

            _hudButtons.Add(new HudButton(
                slot, item.Icon, item.Name,
                locked
                    ? $"{item.Name}: requires {_typeNames.GetValueOrDefault(_world.GetRequiredBuilding(item.TypeId), "another building")}"
                    : $"{(IsGestator(first) ? "Gestate" : building ? "Train" : trains ? "Make" : "Build")} {item.Name} ({CostText(cost)})",
                !locked && CanAfford(_humanPlayer, cost) && (!IsGestator(first) || _world.CanGestate(first, item.TypeId)), queued,
                trains && queued > 0 && _world.GetTrainQueueType(first, 0) == item.TypeId ? _world.GetTrainProgressPermille(first) / 1000f : -1f)
            {
                Help = item.Help,
                Key = item.KeyNow(TechKey),
            });
            _hudActions.Add((trains ? 't' : 'b', item.TypeId));
        }

        if (!building && !IsGestator(first))
        {
            // The Ox's bar is full with its animals, which the order buttons would cover.
            AddUnitActionButtons();
            AddShipActionButtons();
        }
        else
        {
            AddAirbaseActionButtons();
            AddMissileButtons();
            AddGarrisonButtons();
        }

        AddPowerButtons(first, building, used);
        AddAbilityButtons(first, used);
        AddHerdButtons(first, used);
    }

    private void PressHudButton(int index)
    {
        if (_world is null || index < 0 || index >= _hudActions.Count || _selected.Count == 0)
        {
            return;
        }

        (char kind, int typeId) = _hudActions[index];
        if (PressHerdButton(kind, typeId) || PressActionButton(kind, typeId))
        {
            return;
        }

        if (kind == 'v')
        {
            _movingBuilding = _movingBuilding == typeId ? -1 : typeId;
            Sounds?.Play("game-select building");
            return;
        }

        if (kind == 'w')
        {
            UsePowerButton((PowerKind)typeId);
            return;
        }

        if (kind == 'y')
        {
            UseAbilityButton(typeId);
            return;
        }

        if (kind == 'g')
        {
            // Like placing a building: the gate follows the pointer, but only along a wall.
            CancelPlacing();
            _placingType = typeId;
            Sounds?.Play("game-select building");
            return;
        }

        if (kind == 'p')
        {
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Replant, Array.Empty<int>(), FixVector2.Zero, typeId));
            return;
        }

        if (kind == 'n')
        {
            OpenNationChoice(HudSubject);
            return;
        }

        if (kind == 'E')
        {
            PressEnigmaButton(typeId);
            return;
        }

        if (kind == 'r')
        {
            if (_researchAt.TryGetValue(_world.GetTypeId(HudSubject), out List<Research>? offered))
            {
                Research? chosen = offered.Find(item => item.Id == typeId);
                _humanAdvance = chosen is { Effect: null } ? chosen : _humanAdvance;
            }

            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Research, new[] { HudSubject }, FixVector2.Zero, typeId));
            return;
        }

        if (kind == 'b')
        {
            CancelPlacing();
            _placingType = typeId;
            Sounds?.Play("game-select building");
            return;
        }

        // Shift-click queues five at once. With several buildings of a kind selected, each one
        // goes to the one with the shortest queue, so they all work.
        int producer = HudSubject;
        int count = Input.IsKeyPressed(Key.Shift) ? 5 : 1;
        var queued = new Dictionary<int, int>();
        foreach (int id in _selected)
        {
            if (_playUnits[id].Building && _world.IsAlive(id) && _world.GetTypeId(id) == _world.GetTypeId(producer)
                && _world.GetOwner(id) == _world.GetOwner(producer) && !_world.IsUnderConstruction(id))
            {
                queued[id] = _world.GetTrainQueueLength(id);
            }
        }

        for (int i = 0; i < count; i++)
        {
            int to = producer;
            foreach ((int id, int length) in queued)
            {
                if (length < queued.GetValueOrDefault(to, int.MaxValue))
                {
                    to = id;
                }
            }

            queued[to] = queued.GetValueOrDefault(to) + 1;
            Issue(new PlayerCommand(_world.Tick + 1, _world.GetOwner(to), CommandType.Train, new[] { to }, FixVector2.Zero, typeId));
        }
    }

    /// <summary>The selected units of the human player that can build the type being placed.</summary>
    private int[] SelectedBuilders()
    {
        var builders = new List<int>();
        if (_world is not null)
        {
            foreach (int id in _selected)
            {
                if (_world.IsAlive(id) && !_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer && _makes.ContainsKey(_world.GetTypeId(id)))
                {
                    builders.Add(id);
                }
            }
        }

        return builders.ToArray();
    }

    /// <summary>
    /// Mouse input while a place for a building is chosen: the outline follows the pointer, a
    /// left click starts the building (Shift keeps placing more), a right click gives up.
    /// True when the input was used up.
    /// </summary>
    private bool PlacingInput(InputEvent inputEvent)
    {
        if (_world is null || _placingType < 0)
        {
            return false;
        }

        if (_wallSets.ContainsKey(_placingType))
        {
            return WallPlacingInput(inputEvent);
        }

        if (_wallSetOfGate.ContainsKey(_placingType))
        {
            return GatePlacingInput(inputEvent);
        }

        if (inputEvent is InputEventMouseMotion motion)
        {
            if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
            {
                return false;
            }

            ShowGhost(motion.Position);
            return true;
        }

        if (inputEvent is not InputEventMouseButton button || button.ButtonIndex is not (MouseButton.Left or MouseButton.Right))
        {
            return false;
        }

        if (!button.Pressed)
        {
            return true;
        }

        if (button.ButtonIndex == MouseButton.Right)
        {
            CancelPlacing();
            return true;
        }

        int[] builders = SelectedBuilders();
        if (!button.ShiftPressed && _queuedPlacements > 0)
        {
            // After a row of Shift-placed sites a plain click lays no more: the workers are let go
            // to work through their list.
            LetBuildersGo(builders);
            return true;
        }

        if (builders.Length == 0 || !TryPickGround(button.Position, out Vector2 tile))
        {
            CancelPlacing();
            return true;
        }

        FixVector2 spot = _world.SnapBuildingPosition(_placingType, new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)));
        if (!_world.CanPlaceBuilding(_placingType, spot))
        {
            return true;
        }

        // With Shift held the builders take the new site after the ones they already have.
        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, button.ShiftPressed ? CommandType.QueueBuild : CommandType.Build, builders, spot, _placingType));
        PlayOrderSound();
        if (button.ShiftPressed)
        {
            _queuedPlacements++;
        }
        else
        {
            // One site placed: the worker is left to it and the selection cleared (Devin).
            LetBuildersGo(builders);
        }

        return true;
    }

    /// <summary>Ends placing and takes the builders out of the selection, so they are left to their work.</summary>
    private void LetBuildersGo(int[] builders)
    {
        CancelPlacing();
        foreach (int builder in builders)
        {
            _selected.Remove(builder);
        }
    }

    /// <summary>
    /// Shows the building being placed under the pointer, snapped to where it would stand: the
    /// model itself, tinted red where it cannot be built.
    /// </summary>
    private void ShowGhost(Vector2 screenPoint)
    {
        if (_world is null || !TryPickGround(screenPoint, out Vector2 tile) || !_buildingFootprints.ContainsKey(_placingType))
        {
            return;
        }

        FixVector2 spot = _world.SnapBuildingPosition(_placingType, new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y)));
        float column = spot.X.ToFloat();
        float row = spot.Y.ToFloat();
        bool free = _world.CanPlaceBuilding(_placingType, spot);
        if (ShowGhostModel(column, row))
        {
            _ghostBlockedMaterial ??= new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1f, 0.1f, 0.05f, 0.45f),
            };
            foreach (Node child in _ghostModel!.GetChildren())
            {
                if (child is MeshInstance3D mesh)
                {
                    mesh.MaterialOverlay = free ? null : _ghostBlockedMaterial;
                }
            }
        }

        ShowPlotGhosts(column, row);
    }

    private StandardMaterial3D? _ghostBlockedMaterial;

    /// <summary>Puts a see-through copy of the building being placed on a tile. False when it has no model.</summary>
    private bool ShowGhostModel(float column, float row)
    {
        if (_ghostModelType != _placingType || _ghostModel is null || !IsInstanceValid(_ghostModel))
        {
            if (_ghostModel is not null && IsInstanceValid(_ghostModel))
            {
                _ghostModel.QueueFree();
            }

            _ghostModel = null;
            _ghostModelType = _placingType;
            SceneryModel? model = _resolveScenery?.Invoke(_placingType);
            if (model is null || _textureLoader is null || _objects is null)
            {
                return false;
            }

            Color teamColor = _humanPlayer >= 0 && _humanPlayer < _objects.Players.Count
                ? new Color(_objects.Players[_humanPlayer].Red, _objects.Players[_humanPlayer].Green, _objects.Players[_humanPlayer].Blue)
                : new Color(0.75f, 0.75f, 0.75f);
            var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            CollectParts(model.Model, 0, model.TextureName, _textureLoader, null, teamColor, parts);
            if (parts.Count == 0)
            {
                return false;
            }

            float scale = model.Scale > 0.01f && float.IsFinite(model.Scale) ? model.Scale : 1f;
            _ghostModel = new Node3D { Scale = Vector3.One * scale };
            foreach ((ArrayMesh mesh, Transform3D local) in parts)
            {
                // Solid, so its parts draw in the right order; see-through parts sorted badly.
                _ghostModel.AddChild(new MeshInstance3D
                {
                    Mesh = mesh,
                    Transform = local,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                });
            }

            if (_world is not null && _world.IsTrapType(_placingType))
            {
                // A trap is a patch of dug ground with the spikes in it: the preview shows both,
                // spikes up, so the player sees what the pit will be.
                float side = 1.35f * GridSpacing / scale;
                _ghostModel.AddChild(new MeshInstance3D
                {
                    Mesh = new PlaneMesh { Size = new Vector2(side, side) },
                    MaterialOverride = TrapGroundMaterial(),
                    Position = new Vector3(0f, 0.05f / scale, 0f),
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                });
            }

            _viewport.AddChild(_ghostModel);
        }

        if (_ghostModel is null)
        {
            return false;
        }

        if (_levelledTypes.Contains(_placingType) && _resolveScenery?.Invoke(_placingType) is { } placed)
        {
            Vector2 shift = ModelCentreOffset(placed);
            column += shift.X;
            row += shift.Y;
        }

        _ghostModel.Position = ToWorld(column, row, Math.Max(GroundHeight(column, row), 0f));
        return true;
    }

    /// <summary>Sends the selected citizens to help with an unfinished building or to repair a damaged one. False when none of them can.</summary>
    private bool OrderAssist(int building)
    {
        int[] builders = SelectedBuilders();
        if (_world is null || builders.Length == 0 || (!_world.IsUnderConstruction(building) && !_world.NeedsRepair(building) && !_world.HasFarmPlots(building))
            || _world.GetOwner(building) != _humanPlayer)
        {
            return false;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Assist, builders, FixVector2.Zero, building));
        return true;
    }

    /// <summary>
    /// A unit with a second mode in the object table (+964: a machine gun team and its dug-in
    /// form, a gun with two kinds of fire) gets that mode defined too, so the Change Mode button
    /// can turn it. Ships name their flagship there, which is not a mode.
    /// </summary>
    private void DefineOtherMode(SimWorld world, Production item, SceneryModel model, HashSet<int> unitTypes)
    {
        int otherId = model.ModeChangeId;
        if (otherId <= 0 || otherId == item.TypeId || IsShipModel(model) || _resolveScenery?.Invoke(otherId) is not { } other
            || other.Model.Frames.Count == 0 || IsShipModel(other))
        {
            return;
        }

        if (!unitTypes.Contains(otherId))
        {
            // Nobody trains the other mode; it only comes from changing.
            world.DefineUnitType(new UnitType(
                otherId, StatsFor(other), Fix64.FromFloatData(WalkSpeed(other)), 0, 0, -1, 0, 0, 0, 0, 1));
            DefineGunHandling(world, otherId, other);
            if (other.FootprintX > 0f && other.FootprintY > 0f && other.FootprintX < 8f)
            {
                world.DefineUnitRadius(otherId, Fix64.FromFloatData((other.FootprintX + other.FootprintY) / 4f));
            }

            _typeNames.TryAdd(otherId, item.Name);
        }

        // The special unit table times the change (digging in 5 s, sandbags 10 s, a pavise or a
        // gun's other kind of fire 1 s) and gives the dug-in forms their cover.
        SpecialUnit? own = SpecialOf(model);
        SpecialUnit? theirs = SpecialOf(other);
        world.DefineModeChange(item.TypeId, otherId, ModeTicks(own, theirs));
        world.DefineModeChange(otherId, item.TypeId, ModeTicks(theirs, own));
        DefineCoverOf(world, item.TypeId, own, theirs);
        DefineCoverOf(world, otherId, theirs, own);
    }

    /// <summary>Damage a flagship's Heated Shot or Incendiary Shell adds (dbcalamity "Torpedo Run (... Flagships)", my reading of its 1000).</summary>
    private const int FlagshipShotDamage = 1000;

    /// <summary>Power the special shot costs (the same rows, +224).</summary>
    private const int FlagshipShotPower = 100;

    /// <summary>
    /// England's and the United Kingdom's battleships: the object table pairs each with a
    /// flagship form (+964), the same ship with Power for its special ammunition.
    /// </summary>
    private void DefineFlagship(SimWorld world, Production item, SceneryModel model, HashSet<int> unitTypes)
    {
        int otherId = model.ModeChangeId;
        if (otherId <= 0 || otherId == item.TypeId || _resolveScenery?.Invoke(otherId) is not { } other || other.Model.Frames.Count == 0
            || !IsShipModel(other) || !other.Name.Contains("Flagship", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!unitTypes.Contains(otherId))
        {
            world.DefineUnitType(new UnitType(
                otherId, StatsFor(other), Fix64.FromFloatData(WalkSpeed(other)), 0, 0, -1, 0, 0, 0, 0, 1));
            world.DefineShipType(otherId);
            DefineGunHandling(world, otherId, other);
            if (other.FootprintX > 0f && other.FootprintY > 0f && other.FootprintX < 8f)
            {
                world.DefineUnitRadius(otherId, Fix64.FromFloatData((other.FootprintX + other.FootprintY) / 4f));
            }

            _typeNames.TryAdd(otherId, $"{item.Name} Flagship");
        }

        world.DefineModeChange(item.TypeId, otherId);
        world.DefineModeChange(otherId, item.TypeId);
        world.DefineFlagship(otherId, FlagshipShotDamage, FlagshipShotPower);
    }

    /// <summary>
    /// What a unit type does that others do not, from the object table and its row of the
    /// special unit table: stunning and finishing blows, health won by fighting, a slowing bolt,
    /// a shield, blows by Power, an axe that flies on, and who comes out when it is destroyed.
    /// The manual says what each does; the tables give the numbers, and how each number is read
    /// is noted here.
    /// </summary>
    private bool DefineUnitSpecials(SimWorld world, int type, SceneryModel model, SortedDictionary<int, SceneryModel> models)
    {
        var notes = new List<string>();
        static int Percent(float share) => (int)Math.Round(Math.Clamp(share, 0f, 100f) * 100f);
        static int Ticks(int milliseconds) => Math.Max(1, milliseconds * SimWorld.TicksPerSecond / 1000);
        SpecialUnit? special = SpecialOf(model);
        string row = special?.Name ?? string.Empty;
        if (special is not null && row.Contains("Stunning Blow", StringComparison.OrdinalIgnoreCase) && special.EnterMilliseconds > 0)
        {
            // "All Korean spearmen may briefly stun cavalry units they attack": 0.5 read as the
            // chance of each blow, 5000 as the milliseconds it lasts.
            var cavalry = new List<int>();
            foreach ((int other, SceneryModel otherModel) in models)
            {
                if (_unitSetTable is not null && _unitSetTable.Contains(CavalryUnitSet, otherModel.FamilyId, other))
                {
                    cavalry.Add(other);
                }
            }

            world.DefineStunningBlow(type, Percent(special.Share), Ticks(special.EnterMilliseconds), cavalry);
            notes.Add($"stun {Percent(special.Share)}% for {special.EnterMilliseconds} ms, {cavalry.Count} cavalry types");
        }
        else if (special is not null && row.Contains("Penetrating Shot", StringComparison.OrdinalIgnoreCase) && special.EnterMilliseconds > 0)
        {
            // The Crossbowman: "his regular attack fires a poisoned bolt that temporarily slows
            // down enemy targets": to 0.5 of their speed for 10000 milliseconds.
            world.DefineSlowingShot(type, Percent(special.Share), Ticks(special.EnterMilliseconds));
            notes.Add($"slow to {Percent(special.Share)}% for {special.EnterMilliseconds} ms");
        }
        else if (special is not null && row.Contains("Engage", StringComparison.OrdinalIgnoreCase))
        {
            // The Longswordsman's raised shield: 0.9 of an arrow's harm kept off, 0.25 more from blows.
            world.DefineShield(type, Percent(special.Share), Percent(special.Second));
            notes.Add($"shield {Percent(special.Share)}% off shots, {Percent(special.Second)}% more from blows");
        }
        else if (special is not null && row.Contains("Commando", StringComparison.OrdinalIgnoreCase) && model.PowerMax > 0)
        {
            // "Their melee attack inflicts damage based on the amount of Power they have in
            // reserve": 0.5 read as the share of a blow left with no Power at all.
            world.DefineUnitPower(type, model.PowerMax, Fix64.FromFloatData(model.PowerRecharge));
            world.DefinePowerBlow(type, Percent(special.Second));
            notes.Add($"blow {Percent(special.Second)}% to 100% by Power");
        }

        if (special is not null && row.Contains("Swimming", StringComparison.OrdinalIgnoreCase) && special.Share > 0f && model.Speed > 0f)
        {
            // The SAS Operative "swims"; the Amphibious Tank "traverses both land and water". Both
            // rows hold 0.6, read as the share of its speed a unit keeps in the water; the second
            // number (1 for the man, 2 for the tank) is not used.
            world.DefineSwimmer(type, Math.Clamp(Percent(special.Share), 1, 100));
            notes.Add($"crosses water at {Percent(special.Share)}% of its speed");
            if (_unitSetTable is not null && _unitSetTable.Contains(WaterFighterUnitSet, model.FamilyId, type))
            {
                // The set "Swimming units that can attack from water" holds the tank alone: the
                // SAS Operative carries no weapon while it swims.
                world.DefineWaterFighter(type);
                notes.Add("fights from the water");
            }
        }

        if (model.Speed > 0f && model.Attack > 0 && _unitSetTable is not null && _unitSetTable.Contains(ForestShyUnitSet, model.FamilyId, type))
        {
            // The set "Units That Cant Attack In Deep Forests": France's riflemen and gunners,
            // who walk among the trees with the Partisans but cannot fire there.
            world.DefineForestShy(type);
            notes.Add("cannot fire from inside a forest");
        }

        bool soldier = model.Speed > 0f && !model.Flies && model.HitPoints > 0 && model.FamilyId != BuildingFamily && !_buildingFootprints.ContainsKey(type)
            && !IsShipModel(model) && _unitSetTable is not null && _unitSetTable.Contains(HumanUnitSet, model.FamilyId, type);
        if (soldier)
        {
            // People: the ones France's Partisans lets through forests ("All human units").
            world.DefineHumanType(type);
        }

        if (soldier && model.CrossesCliffs)
        {
            // The object table marks the Commando and the Army Ranger like aircraft: ground that
            // stops others does not stop them. "Commandos climb cliffs and cross forests"; the
            // Ranger is "capable of scaling cliffs". The forests are from the manual alone.
            bool forests = row.Contains("Commando", StringComparison.OrdinalIgnoreCase);
            world.DefineGroundPass(type, forests ? GroundPass.Cliffs | GroundPass.Forests : GroundPass.Cliffs);
            notes.Add(forests ? "climbs cliffs and crosses forests" : "climbs cliffs");
        }

        if (model.FinishingShare > 0f)
        {
            // The Koryo Hwarang: "able to kill an enemy in one blow if the enemy is below 50% health".
            world.DefineFinishingBlow(type, Percent(model.FinishingShare));
            notes.Add($"finish below {Percent(model.FinishingShare)}%");
        }

        if (model.LifeStealShare > 0f)
        {
            // The Twin-Sword Cavalryman: "gains health as he inflicts damage on enemies".
            world.DefineLifeSteal(type, Percent(model.LifeStealShare));
            notes.Add($"leech {Percent(model.LifeStealShare)}%");
        }

        if (model.ProjectileId > 0 && _resolveScenery?.Invoke(model.ProjectileId) is { } shot && SpecialOf(shot) is { } shotSpecial
            && shotSpecial.Name.Contains("Axe Thrower", StringComparison.OrdinalIgnoreCase) && shotSpecial.Share > 0f)
        {
            // The Berserk: "thrown axes damage units behind the original target". 1.9 read as how
            // far behind in tiles, 4 as how many more it can hit; the row's 8 is not used.
            world.DefinePiercingShot(model.ProjectileId, Fix64.FromFloatData(shotSpecial.Share), Math.Max(1, shotSpecial.LeaveMilliseconds));
            notes.Add($"axe flies on {shotSpecial.Share:0.##} tiles into {Math.Max(1, shotSpecial.LeaveMilliseconds)} more");
        }

        if (DefineExploderOf(world, type, model))
        {
            notes.Add($"blows up for {model.ExplosionDamage} within {model.ExplosionBlast:0.##} tiles");
        }

        // What its shots, its bomb or the unit itself (a V-2) leave where they come down.
        foreach (int landing in new[] { type, model.ProjectileId, model.ExplosionId })
        {
            if (landing > 0 && AftermathLookup?.Invoke(landing) is { } left && DefineAftermathOf(world, landing, left) is { } note)
            {
                notes.Add(note);
            }
        }

        if (model.SurvivorId > 0)
        {
            // A parachute stands for the soldier under it (French aircraft name their crew that way).
            int survivor = model.SurvivorId;
            if (_resolveScenery?.Invoke(survivor) is { SurvivorId: > 0 } parachute && parachute.Name.StartsWith("PROJ", StringComparison.OrdinalIgnoreCase))
            {
                survivor = parachute.SurvivorId;
            }

            bool building = _buildingFootprints.ContainsKey(type);
            bool aircrew = special is not null && row.Contains("Crew", StringComparison.OrdinalIgnoreCase) && special.Count > 0;
            if (models.ContainsKey(survivor) && !model.Name.StartsWith("PROJ", StringComparison.OrdinalIgnoreCase))
            {
                // Buildings: the Garde Nationale. Aircraft: the row's count of airmen and its 70,
                // read as their chance in a hundred to get out. Tanks and horsemen: always.
                world.DefineSurvivors(
                    type,
                    survivor,
                    aircrew ? special!.Count : 1,
                    building ? GuardEscapePercent : aircrew && special!.Share is > 0f and <= 100f ? (int)Math.Round(special.Share) : 100);
                notes.Add($"survivors {(aircrew ? special!.Count : 1)} x {models[survivor].Name}");
            }
        }

        if (notes.Count > 0)
        {
            _specialNotes[type] = string.Join("; ", notes);
        }

        return notes.Count > 0;
    }

    /// <summary>
    /// A moving unit the object table gives a bomb of its own (+912: the Revolutionary, the Fire
    /// Ox, the Thunder Boat) blows up with its first blow or from its Self Destruct button. The
    /// blast is the bomb object's attack, radius, rim share and weapon class. Mines and booby
    /// traps name a bomb there too; they are buildings and are left as they are.
    /// </summary>
    private bool DefineExploderOf(SimWorld world, int type, SceneryModel model)
    {
        if (model.ExplosionId <= 0 || model.ExplosionDamage <= 0 || model.ExplosionBlast <= 0f || model.Speed <= 0f
            || model.FamilyId == BuildingFamily || _buildingFootprints.ContainsKey(type))
        {
            return false;
        }

        world.DefineExploder(
            type,
            model.ExplosionDamage,
            Fix64.FromFloatData(model.ExplosionBlast),
            (int)Math.Round(Math.Clamp(model.ExplosionEdgeShare, 0f, 1f) * 100f),
            model.ExplosionWeaponClass,
            model.ExplosionId);
        return true;
    }

    /// <summary>
    /// What a shot, bomb or missile leaves where it comes down, from the object it names at +820:
    /// a timed bomb (the Korean Grenade Slinger's grenade lies 5 seconds, then bursts for 150
    /// within a tile) or a look at the place it struck (the V-2's: sight 6 for 20 seconds). Null
    /// when it leaves neither.
    /// </summary>
    private static string? DefineAftermathOf(SimWorld world, int objectId, Aftermath left)
    {
        if (left.FuseMilliseconds > 0)
        {
            if (!world.IsFusedShotType(objectId))
            {
                world.DefineFusedShot(
                    objectId,
                    Math.Max(1, left.FuseMilliseconds * SimWorld.TicksPerSecond / 1000),
                    left.Damage,
                    Fix64.FromFloatData(left.Blast),
                    (int)Math.Round(Math.Clamp(left.EdgeShare, 0f, 1f) * 100f),
                    left.WeaponClass);
            }

            return $"timed bomb {left.Damage} within {left.Blast:0.##} tiles after {left.FuseMilliseconds} ms";
        }

        if (left.Sight > 0f && left.SightMilliseconds > 0)
        {
            world.DefineLandingSight(objectId, Fix64.FromFloatData(left.Sight), Math.Max(1, left.SightMilliseconds * SimWorld.TicksPerSecond / 1000));
            return $"sees {left.Sight:0.#} tiles around where it strikes for {left.SightMilliseconds} ms";
        }

        return null;
    }

    /// <summary>What each type's special is, in a few words, for the check tools.</summary>
    private readonly SortedDictionary<int, string> _specialNotes = new();


    private SpecialUnit? SpecialOf(SceneryModel model) =>
        model.SpecialUnitRow > 0 && _specialUnitTable is not null && _specialUnitTable.TryGetValue(model.SpecialUnitRow, out SpecialUnit? row) ? row : null;

    /// <summary>Ticks to go from a form to the other: the time to take the other's form, or to leave one's own.</summary>
    private static int ModeTicks(SpecialUnit? from, SpecialUnit? to)
    {
        int milliseconds = to is not null ? to.EnterMilliseconds
            : from is not null ? (from.LeaveMilliseconds > 0 ? from.LeaveMilliseconds : from.EnterMilliseconds)
            : 0;
        return milliseconds * SimWorld.TicksPerSecond / 1000;
    }

    /// <summary>Cover for the form that alone carries an entrenchment, sandbag or pavise row; the table's share is what the cover keeps off.</summary>
    private static void DefineCoverOf(SimWorld world, int typeId, SpecialUnit? own, SpecialUnit? other)
    {
        if (own is null || other is not null || own.Share <= 0f || own.Share >= 1f)
        {
            return;
        }

        if (own.Name.Contains("Entrench", StringComparison.OrdinalIgnoreCase) || own.Name.Contains("Sandbag", StringComparison.OrdinalIgnoreCase)
            || own.Name.Contains("Pavice", StringComparison.OrdinalIgnoreCase))
        {
            world.DefineCover(typeId, Mathf.RoundToInt(own.Share * 100f));
        }
    }

    /// <summary>The Korean Falcon (object family 56).</summary>
    private static bool IsFalconModel(SceneryModel model) =>
        model.FamilyId == FalconFamily || model.Name.Contains("Falcon", StringComparison.OrdinalIgnoreCase);

    /// <summary>The object table's family of falcons.</summary>
    private const int FalconFamily = 56;

    /// <summary>Land units one transport carries (the object table has no field for it; a guess).</summary>
    private const int TransportCapacity = 10;

    /// <summary>The object table's family of aircraft carriers.</summary>
    private const int CarrierFamily = 50;

    /// <summary>dbobjects "b  Booby Trap (ENG)": the armed spike pit (attack 1200, reload 50 s).</summary>
    private const int ArmedEnglishTrap = 670;

    /// <summary>dbfamily "Submarine".</summary>
    private const int SubmarineFamily = 7;

    /// <summary>Ships are named "s06 - ..." in the object table.</summary>
    /// <summary>
    /// True when a building is marked as another nation's: its name ends in "(Nation)" where the
    /// maker's name ends in a different "(Nation)" and some citizen of that other nation exists.
    /// </summary>
    private bool ForeignBuilding(string buildingName, int maker)
    {
        string? theirs = NationSuffix(buildingName);
        string? mine = _resolveScenery?.Invoke(maker) is { } builder ? NationSuffix(builder.Name) : null;
        if (theirs is null || mine is null || string.Equals(theirs, mine, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _citizenSuffixes ??= CitizenSuffixes();
        return _citizenSuffixes.Contains(theirs);
    }

    private HashSet<string>? _citizenSuffixes;

    /// <summary>The "(Nation)" endings of the citizens' names: Russia, USA, German, ...</summary>
    private HashSet<string> CitizenSuffixes()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Nation nation in new[] { Nation.Medieval, Nation.Modern }.SelectMany(list => list))
        {
            if (NationSuffix(nation.CitizenEntry) is { } suffix)
            {
                found.Add(suffix);
            }
        }

        return found;
    }

    private static string? NationSuffix(string name)
    {
        int open = name.LastIndexOf('(');
        int close = name.LastIndexOf(')');
        return open >= 0 && close > open + 1 && close == name.TrimEnd().Length - 1 ? name[(open + 1)..close].Trim() : null;
    }

    /// <summary>"Paratrooper Bomber (Wonder USA)": the plane the Lincoln Memorial calls in.</summary>
    private const int WonderPlaneType = 979;

    /// <summary>What each modern nation's wonder does, by the nation in its name ("b  Wonder (USA)").</summary>
    /// <summary>
    /// England's and the United Kingdom's food warehouse ("Food Mining Camp" in the table): the game's
    /// program picks them out by type, 1558 and 1559 (0x6dd816), to make food on their own.
    /// </summary>
    private static bool IsFoodWarehouse(int typeId) => typeId is 1558 or 1559;

    /// <summary>The unit set an Action game charges more for: the variant table's +236, set 312 "Q Mobile Town Centers (All civs)" (China's Town Center).</summary>
    private const int ActionDearSet = 312;

    /// <summary>How many times the table's price an Action game charges for that set: the variant table's +232.</summary>
    private const int ActionDearFactor = 2;

    /// <summary>
    /// What the game charges for an object in this match's variant. Pricing an object, the
    /// game's program multiplies the price by the variant's factor when the object is in the
    /// variant's unit set (0x67160e..0x671670): in an Action game China's Town Center costs twice
    /// the table's 250 wood. Empire Builder names no set.
    /// </summary>
    private Production PricedForVariant(Production item, SceneryModel model)
    {
        if (Rules.Variant != GameVariant.Action || _unitSetTable is null || !_unitSetTable.Has(ActionDearSet)
            || !_unitSetTable.Contains(ActionDearSet, model.FamilyId, item.TypeId))
        {
            return item;
        }

        TrainCost cost = item.Cost;
        return item with
        {
            Cost = cost with
            {
                Wood = cost.Wood * ActionDearFactor,
                Stone = cost.Stone * ActionDearFactor,
                Food = cost.Food * ActionDearFactor,
                Gold = cost.Gold * ActionDearFactor,
            },
        };
    }

    /// <summary>
    /// The game type's hit point rule: the variant table keeps ten pairs of a factor and a unit set
    /// from +108, and a type takes the factor of the first set that holds it (0x51d114). At the
    /// start the game gives every player's types their base hit points plus base x factor
    /// (0x593b6d -> 0x73b01e), and an upgrade to hit points counts from that same sum (0x66aaf6).
    /// Action: towers (set 141 "Tournament - Towers Only") +100%, walls (144 "Tournament - Walls
    /// Only") -40%. Empire Builder: walls and towers (42 "Q Walls &amp; Towers 1") and every other
    /// building but the wonders (335 "Q Buildings Only w/o Wonders") +150%, which the lobby sums up
    /// as "Walls &amp; Towers are stronger".
    /// </summary>
    private static readonly (int Set, int Percent)[] ActionHitPointSets = [(141, 100), (144, -40), (335, 0)];

    private static readonly (int Set, int Percent)[] EmpireBuilderHitPointSets = [(42, 150), (144, 0), (335, 150)];

    /// <summary>The towers whose attack the game type multiplies: the variant table's +280, set 402 "Q Towers w/o Mines &amp; AA Towers".</summary>
    private const int VariantTowerSet = 402;

    /// <summary>The units whose fuel tank an Action game stretches: the variant table's +288, set 7 "Q All Flying Units".</summary>
    private const int ActionFlyingSet = 7;

    /// <summary>An Action game's tank for those units, in percent of the table's (the variant table's +284: 1.5).</summary>
    private const int ActionFuelPercent = 150;

    /// <summary>A type's hit points in this match's game type (see <see cref="ActionHitPointSets"/>).</summary>
    private int HitPointsForVariant(int hitPoints, int typeId, int familyId)
    {
        if (hitPoints <= 0 || _unitSetTable is null)
        {
            return hitPoints;
        }

        foreach ((int set, int percent) in Rules.Variant == GameVariant.Action ? ActionHitPointSets : EmpireBuilderHitPointSets)
        {
            if (_unitSetTable.Has(set) && _unitSetTable.Contains(set, familyId, typeId))
            {
                // base + base x factor, rounded, at least 1 (0x73b01e).
                return Math.Max(1, (int)(((long)hitPoints * (100 + percent) + 50) / 100));
            }
        }

        return hitPoints;
    }

    /// <summary>
    /// A tower's attack in this match's game type: setting up a type's attributes, the game
    /// multiplies the table's attack by the variant's +276 when the type is in its set +280
    /// (0x71239b via 0x51d066): an Action game's towers hit half as hard again, an Empire
    /// Builder's three times as hard ("Towers ... have a stronger attack"). The game keeps the
    /// product as a fraction; our whole-number attack takes it rounded.
    /// </summary>
    private int AttackForVariant(int attack, int typeId, int familyId)
    {
        if (attack <= 0 || _unitSetTable is null || !_unitSetTable.Has(VariantTowerSet)
            || !_unitSetTable.Contains(VariantTowerSet, familyId, typeId))
        {
            return attack;
        }

        int percent = Rules.Variant == GameVariant.Action ? 150 : 300;
        return (int)(((long)attack * percent + 50) / 100);
    }

    /// <summary>How full, in percent of the table's, this match's game type fills a flying type's tank (0x7123e0 via 0x51d0bd).</summary>
    private int FuelPercentForVariant(int typeId, int familyId) =>
        Rules.Variant == GameVariant.Action && _unitSetTable is { } sets && sets.Has(ActionFlyingSet)
            && sets.Contains(ActionFlyingSet, familyId, typeId)
            ? ActionFuelPercent
            : 100;

    private void DefineWonderPower(SimWorld world, int typeId, SceneryModel model)
    {
        WonderKind kind = model.Name switch
        {
            string name when name.Contains("(USA)", StringComparison.Ordinal) => WonderKind.LincolnMemorial,
            string name when name.Contains("(UK)", StringComparison.Ordinal) => WonderKind.TrafalgarSquare,
            string name when name.Contains("(RUS)", StringComparison.Ordinal) => WonderKind.Kremlin,
            string name when name.Contains("(GER)", StringComparison.Ordinal) => WonderKind.BrandenburgGate,
            string name when name.Contains("(FRE)", StringComparison.Ordinal) => WonderKind.NotreDame,
            _ => WonderKind.None,
        };
        if (kind == WonderKind.None)
        {
            return;
        }

        world.DefineWonderPower(typeId, kind);
        if (kind == WonderKind.BrandenburgGate && model.YieldAmount >= 1f && float.IsFinite(model.YieldAmount)
            && model.WorkMilliseconds.Count > 3 && model.WorkMilliseconds[3] >= 1f && float.IsFinite(model.WorkMilliseconds[3]))
        {
            // The game's program pays it like the food warehouse (special id 33, 0x6dd777): a unit of
            // gold each time its gold work time (+320: 100 ms) runs out, handed in 10 (+416) at once.
            world.DefineIncome(new BuildingIncome(
                typeId,
                ResourceKind.Gold,
                (int)model.YieldAmount,
                SimWorld.WonderGoldTicks,
                Mathf.RoundToInt(model.WorkMilliseconds[3])));
        }

        if (kind == WonderKind.LincolnMemorial && _resolveScenery?.Invoke(WonderPlaneType) is { } plane)
        {
            world.DefineAircraft(WonderPlaneType, plane.FuelSeconds is > 0 and < 10000 ? plane.FuelSeconds : 0, FuelPercentForVariant(WonderPlaneType, plane.FamilyId));
            world.DefineParatroopers(WonderPlaneType, SimWorld.WonderDropTroopsEach, ParatrooperOf(plane));
            world.DefineWonderPlane(WonderPlaneType, StatsFor(plane), Fix64.FromFloatData(WalkSpeed(plane)));
        }
    }

    /// <summary>
    /// The soldier a paratrooper plane's parachute lands as: the parachute row's own (+the
    /// survivor field: the Tommy for Britain's, the G.I. for the Lincoln Memorial's).
    /// 0 when nothing names one.
    /// </summary>
    private int ParatrooperOf(SceneryModel plane)
    {
        if (_resolveScenery?.Invoke(plane.ProjectileId) is not { } shot)
        {
            return 0;
        }

        if (shot.SurvivorId > 0)
        {
            return shot.SurvivorId;
        }

        // America's C-47 row names none: it takes the soldier of the Lincoln Memorial's parachute.
        string? nation = NationSuffix(shot.Name)?.Split(' ')[0];
        if (nation is not null && _resolveScenery(WonderPlaneType) is { } wonderPlane
            && _resolveScenery(wonderPlane.ProjectileId) is { SurvivorId: > 0 } wonderShot
            && NationSuffix(wonderShot.Name)?.Split(' ')[0] == nation)
        {
            return wonderShot.SurvivorId;
        }

        return 0;
    }

    /// <summary>A plane whose "shot" is a soldier under a parachute: the C-47 Skytrain and its like.</summary>
    private bool IsParatrooperPlane(SceneryModel model) =>
        model.Flies && model.ProjectileId > 0 && _resolveScenery?.Invoke(model.ProjectileId) is { } shot
        && shot.Name.Contains("Parachute", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Healers and converters as the game's table marks them: a heal rate (+484) makes a unit
    /// without a weapon tend the wounded (priests and medics people, the engineer machines, the
    /// repair ship ships), and a conversion value (+796) makes it win enemies over. The Franks'
    /// priest has neither, and so does neither. The ambulance heals through an area effect the
    /// table keeps elsewhere; until those are read it tends the wounded like a medic.
    /// </summary>
    private static void DefineHealing(SimWorld world, int typeId, SceneryModel model)
    {
        if (model.FamilyId == BuildingFamily || model.Speed <= 0f || model.Attack > 0)
        {
            return;
        }

        if (model.HealRate > 0)
        {
            HealerKind kind = IsShipModel(model) ? HealerKind.Shipwright
                : model.Name.Contains("Engineer", StringComparison.OrdinalIgnoreCase) ? HealerKind.Mechanic
                : HealerKind.Medic;
            world.DefineHealerType(typeId, model.HealRate, kind);
        }
        else if (model.AreaEffects.Count == 0 && model.Name.Contains("Ambulance", StringComparison.OrdinalIgnoreCase))
        {
            world.DefineHealerType(typeId, AmbulanceHealPerSecond);
        }

        if (model.ConvertPower > 0)
        {
            world.DefineConverterType(typeId);
        }
    }

    /// <summary>The ambulance's area effect in the table gives 15 hit points every 2 seconds; used when the effect tables are missing.</summary>
    private const int AmbulanceHealPerSecond = 8;

    /// <summary>Unit set "Q All Units w/ no resource &amp; projectile 1": any unit reveals.</summary>
    private const int AnyUnitSet = 296;

    /// <summary>
    /// Percent less battle damage for each level of morale, from the exe: a morale zone takes
    /// floor(level * 0.1 * blow + 0.5) off each blow, level held to 0..10 (FUN_0078aee7,
    /// constant 0x7e8da4 = 0.1); only the strongest zone around a unit counts (FUN_006b8f19).
    /// </summary>
    private const int MoralePercentPerLevel = 10;

    /// <summary>Unit set "Q Captureable Units": the siege and field weapons Capture Equipment takes.</summary>
    private const int CapturableUnitSet = 196;

    /// <summary>The unit set "Swimming units that can attack from water".</summary>
    private const int WaterFighterUnitSet = 417;

    /// <summary>The unit set "Units That Cant Attack In Deep Forests".</summary>
    private const int ForestShyUnitSet = 450;

    /// <summary>Unit set "Q All Cavalry": the units a Korean spearman's blow may stun.</summary>
    private const int CavalryUnitSet = 317;

    /// <summary>
    /// Chance in a hundred that a French building's guard escapes it. The manual says "a
    /// chance"; the nation power table's own number for it (100) reads like a certainty, so
    /// this keeps the even chance the game had here before.
    /// </summary>
    private const int GuardEscapePercent = 50;

    /// <summary>
    /// Power and area effects from the game's tables, once every type of the match is known:
    /// each caster's store of Power (object table +916, +168), and the healing, speed and morale
    /// a building or unit spreads around it (object table +764..+792 into the area effect table),
    /// for the types its unit set names.
    /// </summary>
    private void DefineTableEffects(SimWorld world, HashSet<int> unitTypes)
    {
        var all = new SortedSet<int>(unitTypes);
        all.UnionWith(_buildingFootprints.Keys);
        all.UnionWith(_makes.Keys);
        all.UnionWith(_typeNames.Keys);
        var models = new SortedDictionary<int, SceneryModel>();
        foreach (int type in all)
        {
            if (_resolveScenery?.Invoke(type) is { } model)
            {
                models[type] = model;
            }
        }

        int powered = 0;
        int healing = 0;
        int quickening = 0;
        int supplying = 0;
        int heartening = 0;
        int stealthy = 0;
        int detecting = 0;
        int takeable = 0;
        int specials = 0;
        _specialNotes.Clear();
        foreach ((int type, SceneryModel model) in models)
        {
            if (_unitSetTable is not null && model.Speed > 0f && !_buildingFootprints.ContainsKey(type)
                && _unitSetTable.Contains(CapturableUnitSet, model.FamilyId, type))
            {
                world.DefineCapturableType(type);
                takeable++;
            }

            if (DefineUnitSpecials(world, type, model, models))
            {
                specials++;
            }

            if (model.PowerMax > 0 && model.PowerRecharge > 0f)
            {
                world.DefineUnitPower(type, model.PowerMax, Fix64.FromFloatData(model.PowerRecharge));
                powered++;
            }

            if (_areaEffectTable is null)
            {
                continue;
            }

            foreach (int row in model.AreaEffects)
            {
                if (!_areaEffectTable.TryGetValue(row, out AreaEffect? effect))
                {
                    continue;
                }

                if (effect.Kind == AreaEffectKind.Detection && effect.Radius > 0f)
                {
                    // "Detects stealthy units": towers, priests, aircraft, the Surveillance Van.
                    world.DefineDetector(type, Fix64.FromFloatData(effect.Radius));
                    detecting++;
                    continue;
                }

                if (effect.Kind == AreaEffectKind.SelfCloak
                    && !model.Name.Contains("Booby", StringComparison.OrdinalIgnoreCase) && !model.Name.Contains("Mine", StringComparison.OrdinalIgnoreCase)
                    && model.FamilyId != SubmarineFamily)
                {
                    // Stealthy: seen only by the units of its "reveal" set that come this close
                    // (any unit for the Ranger and the Saboteur; nobody for the Commando), or by detectors.
                    List<int>? revealers = null;
                    if (effect.Radius > 0f && _unitSetTable is not null && effect.UnitSet != AnyUnitSet)
                    {
                        revealers = new List<int>();
                        foreach ((int other, SceneryModel otherModel) in models)
                        {
                            if (_unitSetTable.Contains(effect.UnitSet, otherModel.FamilyId, other))
                            {
                                revealers.Add(other);
                            }
                        }
                    }

                    world.DefineCloak(type, Fix64.FromFloatData(Math.Max(0f, effect.Radius)), revealers);
                    stealthy++;
                    continue;
                }

                if (effect.Radius <= 0f || effect.Kind is not (AreaEffectKind.Heal or AreaEffectKind.Speed or AreaEffectKind.Resupply
                    or AreaEffectKind.BuildingMorale or AreaEffectKind.UnitMorale))
                {
                    continue;
                }

                var targets = new List<int>();
                foreach ((int other, SceneryModel otherModel) in models)
                {
                    if (_unitSetTable is null || _unitSetTable.Contains(effect.UnitSet, otherModel.FamilyId, other))
                    {
                        targets.Add(other);
                    }
                }

                Fix64 radius = Fix64.FromFloatData(effect.Radius);
                if (effect.Kind == AreaEffectKind.Heal && effect.Amount > 0 && effect.IntervalMilliseconds > 0)
                {
                    world.DefineAreaHeal(type, effect.Amount, Math.Max(1, effect.IntervalMilliseconds * SimWorld.TicksPerSecond / 1000), radius, targets);
                    healing++;
                }
                else if (effect.Kind == AreaEffectKind.Speed && effect.Factor > 0f)
                {
                    world.DefineAreaSpeed(type, Mathf.RoundToInt(effect.Factor * 100f), radius, targets);
                    quickening++;
                }
                else if (effect.Kind is (AreaEffectKind.BuildingMorale or AreaEffectKind.UnitMorale) && effect.Level > 0)
                {
                    // "Gives morale to nearby units, who take less battle damage": the Sergeant, the
                    // Drummer Boy, American houses. The table gives the strength in levels; the
                    // exe takes 10% a level off each blow, at most 10 levels.
                    world.DefineAreaMorale(type, Math.Clamp(effect.Level, 0, 10) * MoralePercentPerLevel, radius, targets);
                    heartening++;
                }
                else if (effect.Kind == AreaEffectKind.Resupply && effect.Amount > 0 && effect.IntervalMilliseconds > 0)
                {
                    // English houses, the supply wagon and the ambulance: Power comes back faster near them.
                    world.DefineAreaPower(type, effect.Amount, Math.Max(1, effect.IntervalMilliseconds * SimWorld.TicksPerSecond / 1000), radius, targets);
                    supplying++;
                }
            }
        }

        GD.Print($"Table effects: {powered} types hold Power, {healing} heal around them, {quickening} quicken those near, {supplying} restore Power, {heartening} give morale, {stealthy} are stealthy, {detecting} detect, {takeable} can be captured, {specials} have a special of their own");
        DefineGarrisons(world, models);
        DefineAbilities(world, models);
        DefineBoostScopes(world, models);
    }

    /// <summary>
    /// Tells the simulation which types each technology is for: the members of the unit group the
    /// technology names ("Q Advanced Training Tech", "Q Assembly Line Tech", "Q All Flying Units").
    /// </summary>
    private void DefineBoostScopes(SimWorld world, SortedDictionary<int, SceneryModel> models)
    {
        if (_unitSetTable is null)
        {
            return;
        }

        foreach (int scope in _boostScopes)
        {
            var members = new List<int>();
            foreach ((int type, SceneryModel model) in models)
            {
                if (_unitSetTable.Contains(scope, model.FamilyId, type))
                {
                    members.Add(type);
                }
            }

            world.DefineBoostScope(scope, members);
            GD.Print($"Technology group {scope}: {members.Count} types");
        }
    }

    private static bool IsShipModel(SceneryModel model) =>
        model.Name.Length > 2 && model.Name[0] == 's' && char.IsDigit(model.Name[1]) && char.IsDigit(model.Name[2]);

    /// <summary>
    /// Gives units and buildings whose type the simulation has changed (their owner became
    /// another nation) the look of the new type. What has no model in the install keeps its
    /// old look.
    /// </summary>
    private readonly HashSet<PlacedGroup> _convertResized = new();

    private void ShowConvertedUnits()
    {
        if (_world is null)
        {
            return;
        }

        HashSet<PlacedGroup> resized = _convertResized;
        resized.Clear();
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            PlayUnit old = _playUnits[id];
            int typeId = _world.GetTypeId(id);
            int owner = _world.GetOwner(id);
            if (old.TypeId < 0)
            {
                old.TypeId = typeId;
                old.Owner = owner;
            }

            if (old.TypeId == typeId && old.Owner == owner)
            {
                continue;
            }

            old.TypeId = typeId;
            old.Owner = owner;
            PlacedGroup? group = old.Gone || !_world.IsAlive(id) ? null : GroupFor(typeId, owner);
            if (group is null || ReferenceEquals(group, old.Group))
            {
                continue;
            }

            if (!_runtimeGroups.Contains(group) && !HasItemCount(group))
            {
                _itemCounts.Add((group, group.Items.Count));
            }

            ScenarioObject before = old.Group.Items[old.Index];
            Vector2 at = old.Current;
            foreach (MeshInstance3D node in old.Nodes)
            {
                node.QueueFree();
            }

            old.Nodes.Clear();
            old.NodeInstances.Clear();
            bool nowBuilding = old.Building;
            if (old.Building && _resolveScenery?.Invoke(typeId) is { } newModel && newModel.Speed > 0.01f && float.IsFinite(newModel.Speed) && newModel.FamilyId != BuildingFamily)
            {
                // A Siege Craft site finished: the building goes and the weapon stands in its place.
                nowBuilding = false;
                _retired.Add((old.Group, old.Index));
                resized.Add(old.Group);
            }

            if (nowBuilding)
            {
                _retired.Add((old.Group, old.Index));
                resized.Add(old.Group);
                // A building that rolled about as a wagon (China's) settles square to the map.
                float angle = _world.IsMobileBuilding(id) || IsMobileBuildingModel(old.Group.Model) ? 0f : before.Angle;
                group.Items.Add(new ScenarioObject(typeId, 1_000_000 + id, before.X, before.Y, before.Z, angle, true, owner));
                resized.Add(group);
                _playUnits[id] = new PlayUnit
                {
                    Group = group, Index = group.Items.Count - 1, Previous = old.Previous, Current = at, Yaw = angle, Building = true, Trained = true, TypeId = typeId, Owner = owner,
                };
                continue;
            }

            group.Items.Add(new ScenarioObject(typeId, 1_000_000 + id, at.X, at.Y, 0f, 0f, true, owner));
            var unit = new PlayUnit
            {
                Group = group, Index = group.Items.Count - 1, Previous = old.Previous, Current = at, Yaw = old.Yaw, Trained = true, TypeId = typeId, Owner = owner,
                AnimationTime = old.AnimationTime, WasMoving = old.WasMoving,
            };
            _playUnits[id] = unit;
            ShowFrame(unit, IdleFrame(unit));
            PlaceUnit(unit, at.X, at.Y, GroundHeight(at.X, at.Y), old.Yaw);
        }

        foreach (PlacedGroup group in resized)
        {
            ResizeInstances(group);
        }
    }
}
