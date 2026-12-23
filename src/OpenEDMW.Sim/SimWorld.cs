namespace OpenEDMW.Sim;

/// <summary>
/// The game state and the rules that advance it. It runs at a fixed 20 ticks per second, uses
/// only fixed-point maths and changes only through <see cref="PlayerCommand"/>s, so two computers
/// given the same commands stay in exactly the same state.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Simulation steps per second.</summary>
    public const int TicksPerSecond = 20;

    /// <summary>The player that owns scenery and wildlife. Its units never pick fights and are never picked on.</summary>
    public const int NeutralPlayer = 0;

    private const int TargetSearchRadius = 12;
    private const int ChaseRepathTicks = 10;

    /// <summary>Units on one piece of ground from which a move order measures the way back from its goal once (<see cref="NavGrid.RouteGuide"/>).</summary>
    private const int GuidedGroup = 8;

    /// <summary>Ticks a unit stands before its first swing after closing in (0.2 s).</summary>
    private const int EngageDelayTicks = 4;

    /// <summary>How far past its reach a target may step while a swing is under way, in tiles.</summary>
    private static readonly Fix64 SwingSlack = Fix64.FromRatio(1, 2);
    private const int AcquireIntervalTicks = 4;

    internal const int ResourceKindCount = 5;
    /// <summary>How far, in tiles, a builder looks for another unfinished building when its own is done.</summary>
    private static readonly Fix64 NextSiteRange = Fix64.FromInt(20);

    /// <summary>How far an idle citizen runs from an attacker, in tiles (my choice).</summary>
    private static readonly Fix64 FleeDistance = Fix64.FromInt(7);

    private const int GatherIdle = 0;
    private const int GatherWalkToNode = 1;
    private const int GatherHarvest = 2;
    private const int GatherWalkToDrop = 3;
    private static readonly Fix64 MeleeReach = Fix64.FromRatio(3, 2);
    private static readonly Fix64 NodeSearchRange = Fix64.FromInt(12);

    private readonly List<bool> _alive = new();
    private readonly List<int> _owner = new();
    private readonly List<int> _typeId = new();
    private readonly List<Fix64> _x = new();
    private readonly List<Fix64> _y = new();
    private readonly List<Fix64> _facingX = new();
    private readonly List<Fix64> _facingY = new();
    private readonly List<Fix64> _speedPerTick = new();
    private readonly List<List<FixVector2>> _waypoints = new();
    private readonly List<int> _waypointIndex = new();
    private readonly List<int> _hitPoints = new();
    private readonly List<int> _maxHitPoints = new();
    private readonly List<int> _attackDamage = new();
    private readonly List<Fix64> _attackRange = new();
    private readonly List<Fix64> _sightRange = new();
    private readonly List<int> _cooldownTicks = new();
    private readonly List<int> _cooldownLeft = new();
    private readonly List<int> _target = new();
    private readonly List<int> _repathLeft = new();
    private readonly List<int> _lastAttackTick = new();
    private readonly List<int> _windupTicks = new();
    private readonly List<int> _swingLeft = new();
    private readonly List<int> _engageWait = new();
    private readonly List<Fix64> _projectileSpeed = new();
    private readonly List<int> _projectileType = new();
    private readonly List<Projectile> _projectiles = new();
    private readonly List<int> _carryCapacity = new();
    private readonly List<int> _ticksPerResource = new();
    private readonly List<int> _gatherPhase = new();
    private readonly List<int> _gatherNode = new();
    private readonly List<int> _gatherProgress = new();
    private readonly List<int> _carryAmount = new();
    private readonly List<int> _carryKind = new();
    private readonly List<bool> _walkTried = new();
    private readonly List<int> _nodeKind = new();
    private readonly List<Fix64> _nodeX = new();
    private readonly List<Fix64> _nodeY = new();
    private readonly List<Fix64> _nodeReach = new();
    private readonly List<int> _nodeAmount = new();

    /// <summary>Gold mines worked out and left as poor ground (see <see cref="UseUpNode"/>).</summary>
    private readonly List<bool> _nodeSpent = new();
    private readonly List<int> _nodeOwner = new();
    private readonly List<int> _nodeLimit = new();
    private readonly List<int> _nodeClaim = new();
    private readonly List<int> _nodeHome = new();
    private readonly SortedDictionary<int, FarmLayout> _farmLayouts = new();
    private readonly List<FarmPlot> _farmPlots = new();

    /// <summary>Work a farm plot still needs before it can be harvested, in ticks of one citizen, by node.</summary>
    private readonly SortedDictionary<int, int> _plotBuildLeft = new();

    /// <summary>How long one citizen takes to lay out a farm plot. My guess; the game's plots have no build time of their own.</summary>
    public const int PlotBuildTicks = 6 * TicksPerSecond;
    private readonly List<int> _siteKind = new();

    /// <summary>Per unit: the drop-off site it was told to take its load to, or -1 for the nearest.</summary>
    private readonly List<int> _dropAt = new();
    private readonly List<int> _siteBuilding = new();
    private readonly List<int> _siteOwner = new();
    private readonly List<Fix64> _siteX = new();
    private readonly List<Fix64> _siteY = new();
    private readonly List<Fix64> _siteReach = new();
    private readonly List<int[]> _stockpiles = new();
    private readonly List<Fix64> _radius = new();
    private readonly List<List<int>> _trainQueue = new();
    private readonly List<bool> _hasRally = new();
    private readonly List<FixVector2> _rally = new();
    private readonly List<int> _trainProgress = new();
    private readonly List<int> _trainedCount = new();
    private readonly List<int> _buildLeft = new();
    private readonly List<int> _buildTotal = new();
    private readonly List<int> _buildJob = new();
    private readonly SortedDictionary<int, UnitType> _unitTypes = new();
    private readonly SortedDictionary<int, BuildingType> _buildingTypes = new();
    private readonly SortedDictionary<int, BuildingIncome> _incomes = new();
    private readonly SortedDictionary<int, ResearchType> _researches = new();
    private readonly SortedDictionary<int, (int First, int Last)> _typeEpochs = new();
    private readonly List<int> _epochs = new();
    private readonly List<(PlayerCommand Command, long Sequence)> _pending = new();
    private long _nextSequence;

    /// <summary>Creates an empty world on a map.</summary>
    public SimWorld(NavGrid grid)
    {
        Grid = grid;
    }

    /// <summary>The walkable cells of the map.</summary>
    public NavGrid Grid { get; }

    /// <summary>Number of ticks simulated so far.</summary>
    public int Tick { get; private set; }

    /// <summary>Number of unit slots, including dead units. Unit ids run from 0 to this minus 1.</summary>
    public int UnitCount => _alive.Count;

    /// <summary>Adds a unit and returns its id.</summary>
    /// <param name="owner">Owning player.</param>
    /// <param name="typeId">Object type from the game's object table.</param>
    /// <param name="position">Starting point in tiles.</param>
    /// <param name="speedPerSecond">Walking speed in tiles per second; 0 for things that never move.</param>
    /// <param name="stats">Fighting values; the default is a harmless unit with 1 hit point.</param>
    public int SpawnUnit(int owner, int typeId, FixVector2 position, Fix64 speedPerSecond, UnitStats stats = default)
    {
        int hitPoints = Math.Max(1, stats.HitPoints);
        _hitPoints.Add(hitPoints);
        _maxHitPoints.Add(hitPoints);
        _attackDamage.Add(Math.Max(0, stats.AttackDamage));
        _attackRange.Add(Fix64.Max(MeleeReach, stats.AttackRange));
        _sightRange.Add(Fix64.Max(Fix64.Zero, stats.SightRange));
        _cooldownTicks.Add(Math.Max(1, stats.AttackCooldownTicks));
        _cooldownLeft.Add(0);
        _target.Add(-1);
        _repathLeft.Add(0);
        _lastAttackTick.Add(-1);
        _windupTicks.Add(Math.Max(0, stats.AttackWindupTicks));
        _swingLeft.Add(0);
        _engageWait.Add(0);
        _projectileSpeed.Add(Fix64.Max(Fix64.Zero, stats.ProjectileSpeedPerTick));
        _projectileType.Add(stats.ProjectileType);
        _carryCapacity.Add(0);
        _ticksPerResource.Add(0);
        _gatherPhase.Add(GatherIdle);
        _dropAt.Add(-1);
        _gatherNode.Add(-1);
        _gatherProgress.Add(0);
        _carryAmount.Add(0);
        _carryKind.Add(0);
        _walkTried.Add(false);
        _radius.Add(Fix64.Zero);
        _trainQueue.Add(new List<int>());
        _hasRally.Add(false);
        _rally.Add(FixVector2.Zero);
        _trainProgress.Add(0);
        _trainedCount.Add(0);
        _buildLeft.Add(0);
        _buildTotal.Add(0);
        _buildJob.Add(-1);
        _alive.Add(true);
        _owner.Add(owner);
        _typeId.Add(typeId);
        position = WrapPoint(position);
        _x.Add(position.X);
        _y.Add(position.Y);
        _facingX.Add(Fix64.Zero);
        _facingY.Add(Fix64.One);
        _speedPerTick.Add(Fix64.Max(Fix64.Zero, speedPerSecond) / Fix64.FromInt(TicksPerSecond));
        _waypoints.Add(new List<FixVector2>());
        _waypointIndex.Add(0);
        return _alive.Count - 1;
    }

    /// <summary>
    /// Sets how far a unit's body reaches from its centre, in tiles. Attackers only need to get
    /// within their range of the body, which matters for buildings.
    /// </summary>
    public void SetRadius(int unitId, Fix64 radius) => _radius[unitId] = Fix64.Max(Fix64.Zero, radius);

    /// <summary>Tells the simulation how to train a kind of unit. A later definition of the same type replaces the earlier one.</summary>
    public void DefineUnitType(UnitType type) => _unitTypes[type.TypeId] = type;

    /// <summary>Tells the world about a kind of building that units can put up.</summary>
    public void DefineBuildingType(BuildingType type)
    {
        _buildingTypes[type.TypeId] = type;
        if (type.TypeId >= 0)
        {
            if (type.TypeId >= _isBuildingType.Length)
            {
                Array.Resize(ref _isBuildingType, type.TypeId + 1);
            }

            _isBuildingType[type.TypeId] = true;
        }
    }

    /// <summary>Whether a type is a building (<see cref="_buildingTypes"/> by type number, for checks made for every unit in every tick).</summary>
    private bool IsBuildingType(int typeId) =>
        (uint)typeId < (uint)_isBuildingType.Length ? _isBuildingType[typeId] : typeId < 0 && _buildingTypes.ContainsKey(typeId);

    private bool[] _isBuildingType = Array.Empty<bool>();

    /// <summary>Other unit types (besides the one the building type names) that may put it up, by building type.</summary>
    private readonly SortedDictionary<int, SortedSet<int>> _otherBuilders = new();

    /// <summary>Lets one more unit type put up a building type (the game lists some buildings under several nations' citizens).</summary>
    public void AllowBuilder(int buildingTypeId, int builderTypeId)
    {
        if (!_otherBuilders.TryGetValue(buildingTypeId, out SortedSet<int>? builders))
        {
            _otherBuilders[buildingTypeId] = builders = new SortedSet<int>();
        }

        builders.Add(builderTypeId);
    }

    private bool MayBuild(int unitTypeId, BuildingType type) =>
        unitTypeId == type.BuiltByTypeId || (_otherBuilders.TryGetValue(type.TypeId, out SortedSet<int>? builders) && builders.Contains(unitTypeId));

    /// <summary>
    /// Makes every finished building of a type add to its owner's stockpile on its own, for example
    /// England's food warehouse. A later definition for the same type replaces the earlier one.
    /// </summary>
    public void DefineIncome(BuildingIncome income)
    {
        if ((income.IntervalTicks > 0 || income.MillisecondsPerUnit > 0) && income.Amount > 0)
        {
            _incomes[income.TypeId] = income;
        }
        else
        {
            _incomes.Remove(income.TypeId);
        }
    }

    /// <summary>Tells the world about an advance to a later epoch.</summary>
    public void DefineResearch(ResearchType research)
    {
        if (research.Id > 0)
        {
            _researches[research.Id] = research;
            LockUnlocks(research);
        }
    }

    /// <summary>
    /// Limits a unit or building type to the epochs from <paramref name="first"/> to
    /// <paramref name="last"/>: players in another epoch cannot train or build it.
    /// </summary>
    public void SetTypeEpochs(int typeId, int first, int last) => _typeEpochs[typeId] = (first, last);

    /// <summary>The epoch a player is in; 0 until it is set.</summary>
    public int GetEpoch(int player) => (uint)player < (uint)_epochs.Count ? _epochs[player] : 0;

    /// <summary>Puts a player in an epoch.</summary>
    public void SetEpoch(int player, int epoch)
    {
        if (player < 0)
        {
            return;
        }

        while (_epochs.Count <= player)
        {
            _epochs.Add(0);
        }

        _epochs[player] = epoch;
        NoteEpoch(player, epoch);
    }

    /// <summary>The research a building is working on (the head of its queue), or 0.</summary>
    public int GetResearchInProgress(int unitId) => _trainQueue[unitId].Count > 0 && _trainQueue[unitId][0] < 0 ? -_trainQueue[unitId][0] : 0;

    /// <summary>True when a player may train or build a type in their present epoch.</summary>
    public bool IsTypeAvailable(int player, int typeId) => IsTypeOnOffer(player, typeId) && HasRequiredBuilding(player, typeId);

    /// <summary>
    /// True when a type belongs to the player's present epoch and no upgrade keeps it back;
    /// it may still wait for a building (<see cref="HasRequiredBuilding"/>).
    /// </summary>
    public bool IsTypeOnOffer(int player, int typeId) =>
        (!_typeEpochs.TryGetValue(typeId, out (int First, int Last) epochs) || (GetEpoch(player) >= epochs.First && GetEpoch(player) <= epochs.Last))
        && IsTypeUnlocked(player, typeId);

    /// <summary>True when any advance waits or runs in a building of a player; only one may at a time.</summary>
    public bool IsAdvancing(int player)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] != player)
            {
                continue;
            }

            foreach (int queued in _trainQueue[unit])
            {
                if (queued < 0 && _researches.TryGetValue(-queued, out ResearchType? queuedResearch) && queuedResearch.Effect is null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// How far a player's age advance is, in thousandths: 0 while it waits its turn in a queue,
    /// -1 when no advance is under way.
    /// </summary>
    public int GetAdvanceProgressPermille(int player)
    {
        int found = -1;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] != player)
            {
                continue;
            }

            List<int> queue = _trainQueue[unit];
            for (int place = 0; place < queue.Count; place++)
            {
                if (queue[place] < 0 && _researches.TryGetValue(-queue[place], out ResearchType? research) && research.Effect is null)
                {
                    found = Math.Max(found, place == 0 ? GetTrainProgressPermille(unit) : 0);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Makes a player's units and buildings of the listed types into other types, as when a
    /// nation becomes another one. Hit points keep their share of the new full value.
    /// </summary>
    private void Convert(int player, IReadOnlyDictionary<int, int> conversions)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] != player)
            {
                continue;
            }

            List<int> queue = _trainQueue[unit];
            for (int i = 0; i < queue.Count; i++)
            {
                if (queue[i] > 0 && conversions.TryGetValue(queue[i], out int trained) && _unitTypes.ContainsKey(trained))
                {
                    queue[i] = trained;
                }
            }

            if (!conversions.TryGetValue(_typeId[unit], out int to))
            {
                continue;
            }

            _typeId[unit] = to;
            int full = _maxHitPoints[unit];
            bool isUnit = _unitTypes.TryGetValue(to, out UnitType type);
            if (isUnit)
            {
                // The new type's weapon as well as its strength: an upgraded archer shoots as the new one does.
                full = Math.Max(1, type.Stats.HitPoints);
                _speedPerTick[unit] = Fix64.Max(Fix64.Zero, type.SpeedPerSecond) / Fix64.FromInt(TicksPerSecond);
                _attackDamage[unit] = Math.Max(0, type.Stats.AttackDamage);
                _attackRange[unit] = Fix64.Max(MeleeReach, type.Stats.AttackRange);
                _sightRange[unit] = Fix64.Max(Fix64.Zero, type.Stats.SightRange);
                _cooldownTicks[unit] = Math.Max(1, type.Stats.AttackCooldownTicks);
                _cooldownLeft[unit] = Math.Min(_cooldownLeft[unit], _cooldownTicks[unit]);
                _windupTicks[unit] = Math.Max(0, type.Stats.AttackWindupTicks);
                _projectileSpeed[unit] = Fix64.Max(Fix64.Zero, type.Stats.ProjectileSpeedPerTick);
                _projectileType[unit] = type.Stats.ProjectileType;
                if (_typeRadius.TryGetValue(to, out Fix64 radius))
                {
                    _radius[unit] = radius;
                }
                if (_carryCapacity[unit] > 0 && type.CarryCapacity > 0)
                {
                    _carryCapacity[unit] = type.CarryCapacity;
                    _ticksPerResource[unit] = Math.Max(1, type.TicksPerResource);
                    _carryAmount[unit] = Math.Min(_carryAmount[unit], type.CarryCapacity);
                }
            }
            else if (_buildingTypes.TryGetValue(to, out BuildingType building))
            {
                full = Math.Max(1, building.HitPoints);
            }

            _hitPoints[unit] = Math.Max(1, (int)((long)_hitPoints[unit] * full / Math.Max(1, _maxHitPoints[unit])));
            _maxHitPoints[unit] = full;
            if (isUnit)
            {
                ApplyInnovation(unit);
            }
        }
    }

    /// <summary>True when a research waits or runs in any building of a player.</summary>
    public bool IsResearching(int player, int researchId)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _trainQueue[unit].Contains(-researchId))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True while a building is not finished yet.</summary>
    public bool IsUnderConstruction(int unitId) => _buildLeft[unitId] > 0;

    /// <summary>How far a building is, from 0 to 1000; 1000 for anything finished.</summary>
    public int GetBuildProgressPermille(int unitId) =>
        _buildLeft[unitId] <= 0 || _buildTotal[unitId] <= 0 ? 1000 : (int)((_buildTotal[unitId] - _buildLeft[unitId]) * 1000L / _buildTotal[unitId]);

    /// <summary>True when a finished building has lost hit points that builders can restore.</summary>
    public bool NeedsRepair(int unitId) =>
        IsAlive(unitId) && _buildLeft[unitId] == 0 && _hitPoints[unitId] < _maxHitPoints[unitId] && _buildingTypes.ContainsKey(_typeId[unitId]);

    /// <summary>
    /// True when a unit can walk to the side of a building of a type put down at a point: the
    /// ground the unit moves on joins at least one cell around the footprint. (A site up a cliff
    /// or across a river from its builders could never be started.)
    /// </summary>
    public bool CanReachSite(int unit, int buildingType, FixVector2 at)
    {
        NavGrid grid = GridOf(unit);
        int fromX = _x[unit].FloorToInt();
        int fromY = _y[unit].FloorToInt();
        if (!grid.IsWalkable(fromX, fromY) && !grid.TryFindNearestWalkable(fromX, fromY, 2, out fromX, out fromY))
        {
            return false;
        }

        int region = grid.GetRegion(fromX, fromY);
        int wide = 1;
        int deep = 1;
        if (_buildingTypes.TryGetValue(buildingType, out BuildingType type))
        {
            wide = type.CellsWide;
            deep = type.CellsDeep;
        }

        int left = (at.X - Fix64.FromRatio(wide, 2) + Fix64.Half).FloorToInt();
        int top = (at.Y - Fix64.FromRatio(deep, 2) + Fix64.Half).FloorToInt();
        for (int y = top - 1; y <= top + deep; y++)
        {
            for (int x = left - 1; x <= left + wide; x++)
            {
                bool edge = y == top - 1 || y == top + deep || x == left - 1 || x == left + wide;
                if (edge && grid.GetRegion(x, y) == region)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The building a unit is on its way to or working on (building or repairing it), or -1.</summary>
    public int GetBuildJob(int unitId) => _buildJob[unitId];

    /// <summary>True while a unit stands at its building site and works on it.</summary>
    public bool IsConstructing(int unitId)
    {
        int job = _buildJob[unitId];
        return job >= 0 && _alive[job] && (_buildLeft[job] > 0 || NeedsRepair(job)) && !IsMoving(unitId)
            && (AtBuildSite(unitId, job) || (_walkTried[unitId] && GapToFootprint(unitId, job) <= BuildStandOffAfterWalk));
    }

    /// <summary>
    /// Whether a building of a type may stand at a place: the ground under it is open and no
    /// other building is in the way.
    /// </summary>
    public bool CanPlaceBuilding(int typeId, FixVector2 position)
    {
        if (!_buildingTypes.TryGetValue(typeId, out BuildingType type))
        {
            return false;
        }

        (int left, int top) = FootprintCorner(type, position);
        if (_shoreTypes.Contains(typeId))
        {
            // A dock stands with a foot on land and a foot in the water.
            return FitsOnShore(type, left, top);
        }

        if (_trapTypes.ContainsKey(typeId) && TrapAlreadyThere(left, top, type.CellsWide, type.CellsDeep))
        {
            return false;
        }

        for (int y = top; y < top + type.CellsDeep; y++)
        {
            for (int x = left; x < left + type.CellsWide; x++)
            {
                if (!Grid.IsWalkable(x, y) && !(_miningCampTypes.Contains(typeId) && IsMineCell(x, y)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a cell is closed only by a gold or stone mine with something left in it: a mining
    /// camp stands on top of its mine (Devin: "mining camps aren't able to be built on top of
    /// gold or stone").
    /// </summary>
    private bool IsMineCell(int x, int y)
    {
        FixVector2 middle = NavGrid.CellCenter(x, y);
        for (int node = 0; node < _nodeKind.Count; node++)
        {
            if (_nodeAmount[node] <= 0 || _nodeWater[node] || (ResourceKind)_nodeKind[node] is not (ResourceKind.Gold or ResourceKind.Stone))
            {
                continue;
            }

            Fix64 cover = Fix64.Max(Fix64.One, _nodeReach[node] - Fix64.One);
            Fix64 dx = DeltaX(middle.X, _nodeX[node]);
            Fix64 dy = DeltaY(middle.Y, _nodeY[node]);
            if ((dx * dx) + (dy * dy) <= cover * cover)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The first cell of the footprint a building of the type covers when placed as near to a
    /// spot as its size allows: an odd size is centred on a cell, an even one on a cell corner.
    /// </summary>
    private static (int Left, int Top) FootprintCorner(BuildingType type, FixVector2 position) =>
        ((position.X - Fix64.FromRatio(type.CellsWide, 2) + Fix64.Half).FloorToInt(),
         (position.Y - Fix64.FromRatio(type.CellsDeep, 2) + Fix64.Half).FloorToInt());

    /// <summary>Where a building of the type stands when it is placed as near to a spot as its size allows.</summary>
    public FixVector2 SnapBuildingPosition(int typeId, FixVector2 position)
    {
        if (!_buildingTypes.TryGetValue(typeId, out BuildingType type))
        {
            return position;
        }

        (int left, int top) = FootprintCorner(type, position);
        return new FixVector2(Fix64.FromInt(left) + Fix64.FromRatio(type.CellsWide, 2), Fix64.FromInt(top) + Fix64.FromRatio(type.CellsDeep, 2));
    }

    /// <summary>Cells a building type covers, across and deep; (0, 0) for an unknown type.</summary>
    public (int Wide, int Deep) GetBuildingCells(int typeId) =>
        _buildingTypes.TryGetValue(typeId, out BuildingType type) ? (type.CellsWide, type.CellsDeep) : (0, 0);

    /// <summary>How many units a building has waiting to be trained, counting the one in progress.</summary>
    public int GetTrainQueueLength(int unitId) => _trainQueue[unitId].Count;

    /// <summary>True when the building has a rally point for the units it trains.</summary>
    public bool HasRallyPoint(int unitId) => _hasRally[unitId];

    /// <summary>The building's rally point in tiles; meaningful when <see cref="HasRallyPoint"/> is true.</summary>
    public FixVector2 GetRallyPoint(int unitId) => _rally[unitId];

    /// <summary>The object type at a place in a building's training queue; place 0 is in progress.</summary>
    public int GetTrainQueueType(int unitId, int place) => _trainQueue[unitId][place];

    /// <summary>How far the unit in progress is, in thousandths; 0 when nothing is being trained.</summary>
    public int GetTrainProgressPermille(int unitId)
    {
        List<int> queue = _trainQueue[unitId];
        if (queue.Count == 0)
        {
            return 0;
        }

        int total = Math.Max(1, queue[0] < 0 ? _researches[-queue[0]].Ticks : TrainTicksFor(_owner[unitId], _unitTypes[queue[0]]));
        return (int)Math.Min(1000L, _trainProgress[unitId] * 1000L / total);
    }

    /// <summary>Number of resource nodes ever added. Node ids run from 0 to this minus 1.</summary>
    public int ResourceNodeCount => _nodeKind.Count;

    /// <summary>Lets a unit gather resources.</summary>
    /// <param name="unitId">The unit.</param>
    /// <param name="carryCapacity">How much it carries before walking to a drop-off.</param>
    /// <param name="ticksPerResource">Ticks of work for one unit of a resource.</param>
    public void MakeGatherer(int unitId, int carryCapacity, int ticksPerResource)
    {
        _carryCapacity[unitId] = Math.Max(0, carryCapacity);
        _ticksPerResource[unitId] = Math.Max(1, ticksPerResource);
    }

    /// <summary>Adds a tree, mine or other source of a resource and returns its id.</summary>
    /// <param name="kind">What it yields.</param>
    /// <param name="position">Its centre in tiles.</param>
    /// <param name="reach">How close a gatherer has to stand to work it, in tiles.</param>
    /// <param name="amount">How much it holds.</param>
    public int AddResourceNode(ResourceKind kind, FixVector2 position, Fix64 reach, int amount)
    {
        _nodeKind.Add((int)kind);
        position = WrapPoint(position);
        _nodeX.Add(position.X);
        _nodeY.Add(position.Y);
        _nodeReach.Add(Fix64.Max(MeleeReach, reach));
        _nodeAmount.Add(Math.Max(0, amount));
        _nodeSpent.Add(false);
        _nodeOwner.Add(-1);
        _nodeLimit.Add(0);
        _nodeClaim.Add(-1);
        _nodeHome.Add(-1);
        _nodeWater.Add(false);
        return _nodeKind.Count - 1;
    }

    /// <summary>
    /// Tells the world which farm plots a type of granary plants when it is finished, and makes
    /// that granary a place to hand in food.
    /// </summary>
    public void DefineFarms(FarmLayout layout)
    {
        if (layout.PlotTypeIds.Count == layout.Offsets.Count && layout.Offsets.Count > 0)
        {
            _farmLayouts[layout.GranaryTypeId] = layout;
        }
    }

    /// <summary>Every granary type that plants plots.</summary>
    public IReadOnlyCollection<int> FarmGranaryTypes => _farmLayouts.Keys;

    /// <summary>The plots a granary type plants, or null when it plants none.</summary>
    public FarmLayout? GetFarmLayout(int granaryTypeId) => _farmLayouts.TryGetValue(granaryTypeId, out FarmLayout? layout) ? layout : null;

    /// <summary>
    /// Whether a plot of a granary type would be planted at a place now, for showing the plots
    /// while the player places a granary.
    /// </summary>
    public bool CanPlantPlotAt(int granaryTypeId, FixVector2 position) =>
        _farmLayouts.TryGetValue(granaryTypeId, out FarmLayout? layout) && CanPlantPlot(layout, position.X, position.Y);

    /// <summary>Every farm plot planted so far, used up or not.</summary>
    public IReadOnlyList<FarmPlot> FarmPlots => _farmPlots;

    /// <summary>Whether a unit may take up work at a node now: it holds something, belongs to nobody or the unit's player, and is not another farmer's.</summary>
    public bool MayGather(int unitId, int nodeId) =>
        (uint)nodeId < (uint)_nodeKind.Count && IsAlive(unitId) && MayWork(unitId, nodeId) && SiteHasRoom(nodeId, unitId);

    /// <summary>True when a node is a farm plot planted by a granary.</summary>
    public bool IsFarmPlot(int nodeId) => _nodeHome[nodeId] >= 0;

    /// <summary>How far a farm plot is built, in thousandths; 1000 for a finished plot and for any other node.</summary>
    public int GetPlotBuildPermille(int nodeId) =>
        _plotBuildLeft.TryGetValue(nodeId, out int left) ? 1000 - (int)(left * 1000L / PlotBuildTicks) : 1000;

    /// <summary>The player whose citizens alone may work a node; -1 when anyone may.</summary>
    public int GetNodeOwner(int nodeId) => _nodeOwner[nodeId];

    /// <summary>True when a node takes one farmer at a time and has one.</summary>
    public bool IsNodeFull(int nodeId) => _nodeLimit[nodeId] > 0 && HasValidClaim(nodeId, -1);

    private bool HasValidClaim(int node, int except)
    {
        int claim = _nodeClaim[node];
        return claim >= 0 && claim != except && _alive[claim] && _gatherNode[claim] == node && _gatherPhase[claim] != GatherIdle;
    }

    /// <summary>Whether a unit may take up work at a node: its owner's, and not another farmer's.</summary>
    private bool MayWork(int unit, int node) =>
        _nodeAmount[node] > 0
        && (_nodeHome[node] < 0 || _alive[_nodeHome[node]])
        && (_nodeOwner[node] < 0 || _nodeOwner[node] == _owner[unit])
        && (_nodeLimit[node] == 0 || !HasValidClaim(node, unit))
        && !IsNodeBlocked(node)
        && _nodeWater[node] == IsShip(unit);

    /// <summary>
    /// Plants the plots of a finished granary that are missing or used up. The first planting
    /// comes with the granary; replanting costs each plot's wood, as far as the owner can pay.
    /// Plots that would lie on blocked or unwalkable ground are left out.
    /// </summary>
    private void PlantFarms(int granary, bool replant)
    {
        if (!_farmLayouts.TryGetValue(_typeId[granary], out FarmLayout? layout) || !_alive[granary] || _buildLeft[granary] > 0)
        {
            return;
        }

        int owner = _owner[granary];
        for (int slot = 0; slot < layout.Offsets.Count; slot++)
        {
            int existing = -1;
            foreach (FarmPlot plot in _farmPlots)
            {
                if (plot.Granary == granary && plot.Slot == slot)
                {
                    existing = plot.Node;
                    break;
                }
            }

            if (existing >= 0 && _nodeAmount[existing] > 0)
            {
                continue;
            }

            Fix64 x = _x[granary] + layout.Offsets[slot].X;
            Fix64 y = _y[granary] + layout.Offsets[slot].Y;
            if (existing < 0 && !CanPlantPlot(layout, x, y))
            {
                continue;
            }

            if (replant && layout.Wood > 0)
            {
                if (GetStockpile(owner, ResourceKind.Wood) < layout.Wood)
                {
                    continue;
                }

                _stockpiles[owner][(int)ResourceKind.Wood] -= layout.Wood;
            }

            // The plots of a granary are finished along with it; a replanted plot is laid out
            // again by the first citizen who comes to work it.
            if (existing >= 0)
            {
                _nodeAmount[existing] = layout.Food;
                _plotBuildLeft[existing] = PlotBuildTicks;
                continue;
            }

            int node = AddResourceNode(ResourceKind.Food, new FixVector2(x, y), layout.Reach, layout.Food);
            _nodeOwner[node] = owner;
            _nodeLimit[node] = 1;
            _nodeHome[node] = granary;
            if (replant)
            {
                _plotBuildLeft[node] = PlotBuildTicks;
            }

            _farmPlots.Add(new FarmPlot(node, granary, slot, layout.PlotTypeIds[slot]));
        }
    }

    /// <summary>
    /// Whether a new plot fits at a place: every cell under its square is open ground (no
    /// building, water or map edge) and it does not overlap a plot that is already there.
    /// </summary>
    private bool CanPlantPlot(FarmLayout layout, Fix64 x, Fix64 y)
    {
        // A small margin keeps plots that only touch a building or another plot allowed.
        Fix64 margin = Fix64.FromRatio(1, 8);
        Fix64 half = layout.PlotHalf > margin ? layout.PlotHalf - margin : Fix64.Zero;
        int minX = (x - half).FloorToInt();
        int maxX = (x + half).FloorToInt();
        int minY = (y - half).FloorToInt();
        int maxY = (y + half).FloorToInt();
        for (int cellY = minY; cellY <= maxY; cellY++)
        {
            for (int cellX = minX; cellX <= maxX; cellX++)
            {
                if (!Grid.IsWalkable(cellX, cellY))
                {
                    return false;
                }
            }
        }

        Fix64 apart = half + half;
        foreach (FarmPlot plot in _farmPlots)
        {
            if (!_alive[plot.Granary])
            {
                continue;
            }

            FixVector2 other = GetNodePosition(plot.Node);
            if (Fix64.Abs(DeltaX(x, other.X)) < apart && Fix64.Abs(DeltaY(y, other.Y)) < apart)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Adds a place where a player's gatherers hand in what they carry.</summary>
    /// <param name="owner">The player it belongs to.</param>
    /// <param name="position">Its centre in tiles.</param>
    /// <param name="reach">How close a gatherer has to come, in tiles.</param>
    public void AddDropSite(int owner, FixVector2 position, Fix64 reach)
    {
        AddDropSite(owner, position, reach, -1, -1);

        // Put down where a building from the map's start stands: it is that building's.
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == owner && !_mobileTypes.ContainsKey(_typeId[unit]) && HoldsGround(unit)
                && new FixVector2(DeltaX(_x[unit], _siteX[^1]), DeltaY(_y[unit], _siteY[^1])).Length < Fix64.One)
            {
                _siteBuilding[^1] = unit;
                break;
            }
        }
    }

    private void AddDropSite(int owner, FixVector2 position, Fix64 reach, int onlyKind, int building)
    {
        _siteKind.Add(onlyKind);
        _siteBuilding.Add(building);
        _siteWater.Add(false);
        _siteOwner.Add(owner);
        position = WrapPoint(position);
        _siteX.Add(position.X);
        _siteY.Add(position.Y);
        _siteReach.Add(Fix64.Max(MeleeReach, reach));
    }

    /// <summary>Gives a player resources, for example the stock a match starts with.</summary>
    public void AddToStockpile(int player, ResourceKind kind, int amount)
    {
        if (player < 0 || amount <= 0)
        {
            return;
        }

        while (_stockpiles.Count <= player)
        {
            _stockpiles.Add(new int[ResourceKindCount]);
        }

        _stockpiles[player][(int)kind] += amount;
    }

    /// <summary>How much of a resource a player has stockpiled.</summary>
    public int GetStockpile(int player, ResourceKind kind) =>
        (uint)player < (uint)_stockpiles.Count ? _stockpiles[player][(int)kind] : 0;

    /// <summary>How much a resource node still holds.</summary>
    public int GetNodeAmount(int nodeId) => _nodeAmount[nodeId];

    /// <summary>What a resource node yields.</summary>
    public ResourceKind GetNodeKind(int nodeId) => (ResourceKind)_nodeKind[nodeId];

    /// <summary>How close a gatherer stands to work a resource, from its middle.</summary>
    public Fix64 GetNodeReach(int nodeId) => _nodeReach[nodeId];

    /// <summary>Where a resource node is, in tiles.</summary>
    public FixVector2 GetNodePosition(int nodeId) => new(_nodeX[nodeId], _nodeY[nodeId]);

    /// <summary>True when the unit can gather resources.</summary>
    public bool IsGatherer(int unitId) => _carryCapacity[unitId] > 0;

    /// <summary>True while the unit is on a gathering job.</summary>
    public bool IsGathering(int unitId) => _gatherPhase[unitId] != GatherIdle;

    /// <summary>True while the unit stands at a resource node and works it.</summary>
    public bool IsHarvesting(int unitId) => _gatherPhase[unitId] == GatherHarvest;

    /// <summary>The resource node the unit is working or walking to, or -1.</summary>
    public int GetGatherNode(int unitId) => _gatherPhase[unitId] != GatherIdle ? _gatherNode[unitId] : -1;

    /// <summary>How much the unit carries right now.</summary>
    public int GetCarriedAmount(int unitId) => _carryAmount[unitId];

    /// <summary>The kind of resource a gatherer is carrying; meaningful while the amount is above zero.</summary>
    public ResourceKind GetCarriedKind(int unitId) => (ResourceKind)_carryKind[unitId];

    /// <summary>True when the unit exists and has not been removed.</summary>
    public bool IsAlive(int unitId) => (uint)unitId < (uint)_alive.Count && _alive[unitId];

    /// <summary>The player who owns a unit.</summary>
    public int GetOwner(int unitId) => _owner[unitId];

    /// <summary>The object type of a unit.</summary>
    public int GetTypeId(int unitId) => _typeId[unitId];

    /// <summary>Where a unit is, in tiles.</summary>
    public FixVector2 GetPosition(int unitId) => new(_x[unitId], _y[unitId]);

    /// <summary>The direction a unit last moved in (not normalized to any particular length).</summary>
    public FixVector2 GetFacing(int unitId) => new(_facingX[unitId], _facingY[unitId]);

    /// <summary>True while a unit still has somewhere to walk to.</summary>
    public bool IsMoving(int unitId) => _waypointIndex[unitId] < _waypoints[unitId].Count;

    /// <summary>
    /// Sets how many hit points a living unit has left, between 1 and its full strength: for
    /// maps and scenarios that begin with wounded units or damaged buildings.
    /// </summary>
    public void SetHitPoints(int unitId, int hitPoints)
    {
        if (IsAlive(unitId))
        {
            _hitPoints[unitId] = Math.Clamp(hitPoints, 1, _maxHitPoints[unitId]);
        }
    }

    /// <summary>Hit points a unit has left; 0 once it is dead.</summary>
    public int GetHitPoints(int unitId) => _hitPoints[unitId];

    /// <summary>Hit points of a unit when unharmed.</summary>
    public int GetMaxHitPoints(int unitId) => _maxHitPoints[unitId];

    /// <summary>The unit this unit is fighting or chasing, or -1.</summary>
    public int GetTarget(int unitId) => _target[unitId];

    /// <summary>The tick of a unit's latest attack, or -1 when it has never attacked.</summary>
    public int GetLastAttackTick(int unitId) => _lastAttackTick[unitId];

    /// <summary>A unit's blow as it stands now (rages included); 0 for units that do not fight.</summary>
    public int GetAttackDamage(int unitId) => AttackOf(unitId);

    /// <summary>True while a unit is in the middle of a swing or aiming a shot.</summary>
    public bool IsSwinging(int unitId) => _swingLeft[unitId] > 0;

    /// <summary>The shots in flight, oldest first.</summary>
    public IReadOnlyList<Projectile> Projectiles => _projectiles;

    /// <summary>
    /// Queues a command. Commands for the same tick run ordered by player, then by the order
    /// they were queued in. A command for a tick that has already passed is rejected.
    /// </summary>
    public bool Enqueue(PlayerCommand command)
    {
        if (command.ExecuteTick < Tick)
        {
            return false;
        }

        _pending.Add((command, _nextSequence++));
        return true;
    }

    /// <summary>Advances the game by one tick.</summary>
    public void Step()
    {
        NoteStartingStock();
        TopUpCheaters();
        StepPrerequisites();
        StepSiteCounts();
        RunCommands();
        StepAircraft();
        StepQueuedOrders();
        StepStandingOrders();
        StepModeChanges();
        StepHerds();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit])
            {
                Fight(unit);
                Gather(unit);
                Train(unit);
                Construct(unit);
                MoveUnit(unit);
            }
        }

        SeparateUnits();
        StepNaval();

        StepMissiles();
        StepBombRuns();
        StepTroopDrops();
        LandProjectiles();
        StepStorms();
        StepAbilities();
        StepBuildingFires();
        StepAutoAbilities();
        StepFormationMoves();
        StepUnitPower();
        StepAreaEffects();
        StepPowers();
        StepCaptures();
        StepWonders();
        StepWonderFlight();
        StepGunRest();
        PayIncomes();
        StepGates();
        SettleArrivedBuildings();
        JudgeMatch();
        StepStatistics();
        Tick++;
    }

    /// <summary>
    /// What each of the hashes <see cref="ComputeChecksum(ulong[], ulong[])"/> gives for parts of the game
    /// covers, in order: when two computers' games drift apart, the parts that differ say where
    /// to look.
    /// </summary>
    public static readonly IReadOnlyList<string> ChecksumPartNames = new[]
    {
        "clock and ages",
        "shots in flight",
        "classified projects",
        "walls and gates",
        "nation powers",
        "cheats, teams and rules",
        "aircraft",
        "stances and aim",
        "order queues",
        "missiles",
        "herds",
        "weapons",
        "paratroopers, healers and wonders",
        "units: places and facing",
        "units: health and weapons",
        "units: targets and paths",
        "units: training and building",
        "units: gathering",
        "resources on the map",
        "research",
        "moving buildings, traps and submarines",
        "momentum, ships and abilities",
        "formations and ground",
        "fires",
        "stockpiles",
    };

    /// <summary>
    /// A hash of the whole game state. Two computers compare it to notice at once when their
    /// games have drifted apart.
    /// </summary>
    public ulong ComputeChecksum() => ComputeChecksum(null);

    /// <summary>
    /// As <see cref="ComputeChecksum()"/> (the same value), and when <paramref name="parts"/> is
    /// given (as long as <see cref="ChecksumPartNames"/>), the hash of each part of the game state
    /// on its own, which the whole is made from; when <paramref name="units"/> is given too (at
    /// least <see cref="UnitCount"/> long), a hash of each unit's own state (its place, health,
    /// target, path, training and gathering).
    /// </summary>
    /// <remarks>
    /// Each value goes in whole, through a step that never maps two hashes to one: a single value
    /// that differs always gives another checksum.
    /// </remarks>
    public ulong ComputeChecksum(ulong[]? parts, ulong[]? units = null)
    {
        const ulong Start = 14695981039346656037UL;
        if (parts is not null && parts.Length != ChecksumPartNames.Count)
        {
            throw new ArgumentException($"The parts take {ChecksumPartNames.Count} hashes.", nameof(parts));
        }

        if (units is not null && units.Length < _alive.Count)
        {
            throw new ArgumentException($"The units take {_alive.Count} hashes.", nameof(units));
        }

        parts ??= new ulong[ChecksumPartNames.Count];
        Array.Fill(parts, Start);
        int part = 0;
        ulong running = Start;
        bool inUnit = false;
        ulong unitHash = Start;

        // Moves on to another part of the game state: its hash goes on from where it was left.
        void Part(int next)
        {
            parts[part] = running;
            part = next;
            running = parts[next];
        }

        void Mix(long value)
        {
            running = Blend(running, value);
            if (inUnit)
            {
                unitHash = Blend(unitHash, value);
            }
        }

        Mix(Tick);
        foreach (int epoch in _epochs)
        {
            Mix(epoch);
        }

        Part(1);
        foreach (Projectile shot in _projectiles)
        {
            Mix(shot.Target);
            Mix(shot.ArriveTick);
            Mix(shot.Damage);
            Mix(shot.Fused ? 1 : 0);
        }

        Part(2);
        MixProjectState(Mix);
        Part(3);
        MixWallState(Mix);
        Part(4);
        MixPowerState(Mix);
        Part(5);
        MixCheatState(Mix);
        MixTeamState(Mix);
        MixRuleState(Mix);
        Part(6);
        MixAirState(Mix);
        Part(7);
        MixStanceState(Mix);
        MixAimState(Mix);
        Part(8);
        MixQueueState(Mix);
        Part(9);
        MixMissileState(Mix);
        Part(10);
        MixHerdState(Mix);
        Part(11);
        MixWeaponState(Mix);
        Part(12);
        MixParatrooperState(Mix);
        MixHealerState(Mix);
        MixWonderState(Mix);
        Part(13);
        Mix(_alive.Count);
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            Part(13);
            if (units is not null)
            {
                inUnit = true;
                unitHash = Start;
            }

            Mix(_alive[unit] ? 1 : 0);
            Mix(_owner[unit]);
            Mix(_typeId[unit]);
            Mix(_x[unit].Raw);
            Mix(_y[unit].Raw);
            Mix(_facingX[unit].Raw);
            Mix(_facingY[unit].Raw);
            Mix(_speedPerTick[unit].Raw);
            Part(14);
            Mix(_hitPoints[unit]);
            Mix(_maxHitPoints[unit]);
            Mix(_attackDamage[unit]);
            Mix(_attackRange[unit].Raw);
            Mix(_sightRange[unit].Raw);
            Mix(_cooldownTicks[unit]);
            Mix(_cooldownLeft[unit]);
            Mix(_shotsLeft.TryGetValue(unit, out int shotsLeft) ? shotsLeft : 0);
            Part(15);
            Mix(_target[unit]);
            Mix(_repathLeft[unit]);
            Part(14);
            Mix(_lastAttackTick[unit]);
            Mix(_swingLeft[unit]);
            Mix(_engageWait[unit]);
            Mix(_radius[unit].Raw);
            Part(16);
            Mix(_trainProgress[unit]);
            Mix(_trainedCount[unit]);
            Mix(_buildLeft[unit]);
            Mix(_buildTotal[unit]);
            Mix(_buildJob[unit]);
            Mix(_hasRally[unit] ? 1 : 0);
            Mix(_rally[unit].X.Raw);
            Mix(_rally[unit].Y.Raw);
            Mix(_trainQueue[unit].Count);
            foreach (int queued in _trainQueue[unit])
            {
                Mix(queued);
            }

            Part(17);
            Mix(_carryCapacity[unit]);
            Mix(_ticksPerResource[unit]);
            Mix(_gatherPhase[unit]);
            Mix(_dropAt[unit]);
            Mix(_gatherNode[unit]);
            Mix(_gatherProgress[unit]);
            Mix(_carryAmount[unit]);
            Mix(_carryKind[unit]);
            Part(15);
            Mix(_walkTried[unit] ? 1 : 0);
            Mix(_waypointIndex[unit]);
            Mix(_waypoints[unit].Count);
            foreach (FixVector2 point in _waypoints[unit])
            {
                Mix(point.X.Raw);
                Mix(point.Y.Raw);
            }

            if (units is not null)
            {
                units[unit] = unitHash;
                inUnit = false;
            }
        }

        Part(18);
        Mix(_nodeKind.Count);
        for (int node = 0; node < _nodeKind.Count; node++)
        {
            Mix(_nodeKind[node]);
            Mix(_nodeX[node].Raw);
            Mix(_nodeY[node].Raw);
            Mix(_nodeAmount[node]);
            Mix(_nodeSpent[node] ? 1 : 0);
            Mix(_nodeOwner[node]);
            Mix(_nodeLimit[node]);
            Mix(_nodeClaim[node]);
        }

        Mix(_farmPlots.Count);
        Mix(_plotBuildLeft.Count);
        foreach ((int node, int left) in _plotBuildLeft)
        {
            Mix(node);
            Mix(left);
        }
        Part(19);
        MixResearchState(Mix);
        Part(20);
        MixMobileState(Mix);
        MixTraps(Mix);
        MixSubmarines(Mix);
        Part(21);
        MixMomentumState(Mix);
        MixNavalState(Mix);
        MixAbilityState(Mix);
        MixGroundAttackState(Mix);
        MixSpecialState(Mix);
        MixAutoAbilities(Mix);
        Part(22);
        MixFormations(Mix);
        MixSwimmers(Mix);
        MixGround(Mix);
        MixNoFight(Mix);
        Part(23);
        MixBuildingFires(Mix);

        Part(24);
        Mix(_siteOwner.Count);
        Mix(_stockpiles.Count);
        foreach (int[] stockpile in _stockpiles)
        {
            foreach (int amount in stockpile)
            {
                Mix(amount);
            }
        }

        parts[part] = running;
        ulong hash = Start;
        foreach (ulong partHash in parts)
        {
            hash = Blend(hash, (long)partHash);
        }

        return hash;
    }

    /// <summary>
    /// One value into a hash (<see cref="ComputeChecksum(ulong[], ulong[])"/>): for any value the
    /// step maps each hash to another of its own (an odd multiplier and a rotation both undo).
    /// </summary>
    private static ulong Blend(ulong hash, long value) =>
        System.Numerics.BitOperations.RotateLeft((hash ^ (ulong)value) * 0x9E3779B97F4A7C15UL, 29);

    private void RunCommands()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var due = new List<(PlayerCommand Command, long Sequence)>();
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Command.ExecuteTick <= Tick)
            {
                due.Add(_pending[i]);
                _pending.RemoveAt(i);
            }
        }

        due.Sort((a, b) =>
        {
            int byPlayer = a.Command.PlayerId.CompareTo(b.Command.PlayerId);
            return byPlayer != 0 ? byPlayer : a.Sequence.CompareTo(b.Sequence);
        });

        foreach ((PlayerCommand given, _) in due)
        {
            if (_defeated.Contains(given.PlayerId))
            {
                // A player who is out (beaten or resigned) gives no more orders; what is left of
                // theirs only stands up for itself.
                continue;
            }

            // Missiles in flight take no orders.
            PlayerCommand command = _missileTargets.Count > 0 && given.Type != CommandType.LaunchMissile
                ? given with { UnitIds = given.UnitIds.Where(unit => !_missileTargets.ContainsKey(unit)).ToArray() }
                : given;
            if (command.Type is CommandType.Move or CommandType.MoveFacing or CommandType.Stop or CommandType.Attack or CommandType.Gather
                or CommandType.Build or CommandType.Assist or CommandType.AttackMove or CommandType.Patrol or CommandType.Explore)
            {
                // An order given without Shift throws away the waiting ones.
                foreach (int unit in command.UnitIds)
                {
                    if (IsAlive(unit) && _owner[unit] == command.PlayerId)
                    {
                        ForgetQueuedOrders(unit);
                    }
                }
            }

            if (command.Type is CommandType.Move or CommandType.MoveFacing or CommandType.Stop or CommandType.Attack or CommandType.Gather)
            {
                // Any other order takes a builder off its building site.
                foreach (int unit in command.UnitIds)
                {
                    if (IsAlive(unit) && _owner[unit] == command.PlayerId)
                    {
                        _buildJob[unit] = -1;
                        _dropAt[unit] = -1;
                        ForgetStandingOrders(unit);
                        if (command.Type is CommandType.Move or CommandType.MoveFacing)
                        {
                            GuardWhereStopped(unit);
                        }
                    }
                }
            }

            ForgetBoarding(command);
            ForgetCasts(command);
            ForgetGroundTargets(command);
            ForgetFormationMove(command);
            switch (command.Type)
            {
                case CommandType.Board:
                    RunBoard(command);
                    break;
                case CommandType.Unload:
                    RunUnload(command);
                    break;
                case CommandType.TownBell:
                    RunTownBell(command);
                    break;
                case CommandType.DropTroops:
                    RunDropTroops(command);
                    break;
                case CommandType.DropOff:
                    OrderDropOff(command);
                    break;
                case CommandType.SetDiplomacy:
                    SetDiplomacy(command);
                    break;
                case CommandType.Resign:
                    Resign(command.PlayerId);
                    break;
                case CommandType.DeleteUnits:
                    DeleteUnits(command);
                    break;
                case CommandType.SetDefaultStance:
                    SetDefaultStance(command.PlayerId, command.TargetUnitId);
                    break;
                case CommandType.Tribute:
                    SendTribute(command);
                    break;
                case CommandType.GiveUnits:
                    GiveUnits(command);
                    break;
                case CommandType.Flare:
                    FireFlare(command);
                    break;
                case CommandType.LaunchMissile:
                    LaunchMissile(command);
                    break;
                case CommandType.QueueMove:
                    RunQueuedMove(command);
                    break;
                case CommandType.QueueBuild:
                    RunQueuedBuild(command);
                    break;
                case CommandType.LaunchAircraft or CommandType.LandAircraft or CommandType.KeepAircraft:
                    RunAirOrder(command);
                    break;
                case CommandType.AttackMove or CommandType.Patrol or CommandType.SetStance or CommandType.ChangeMode or CommandType.Explore:
                    RunStandingOrder(command);
                    break;
                case CommandType.Move:
                    PackForMove(command);
                    RunMove(command with { TargetUnitId = -1 }, together: command.TargetUnitId == MoveAtGroupSpeed);
                    break;
                case CommandType.MoveFacing:
                    PackForMove(command);
                    RunMove(command with { TargetUnitId = -1 }, UnpackFacing(command.TargetUnitId));
                    break;
                case CommandType.SetFormation:
                    RunSetFormation(command);
                    break;
                case CommandType.Stop:
                    foreach (int unit in command.UnitIds)
                    {
                        if (IsAlive(unit) && _owner[unit] == command.PlayerId)
                        {
                            _waypoints[unit].Clear();
                            _waypointIndex[unit] = 0;
                            _target[unit] = -1;
                            _gatherPhase[unit] = GatherIdle;
                        }
                    }

                    break;
                case CommandType.Attack:
                    List<int>? attackers = null;
                    foreach (int unit in command.UnitIds)
                    {
                        if (IsAlive(unit) && _owner[unit] == command.PlayerId && unit != command.TargetUnitId && IsAlive(command.TargetUnitId)
                            && (_converterTypes.Contains(_typeId[unit]) || _healerTypes.ContainsKey(_typeId[unit])) && _attackDamage[unit] <= 0)
                        {
                            // A priest sent at an enemy preaches to it; a healer sent to a friend tends it.
                            OrderPriest(unit, command.TargetUnitId);
                        }
                        else if (IsAlive(unit)
                            && _owner[unit] == command.PlayerId
                            && _attackDamage[unit] > 0
                            && unit != command.TargetUnitId
                            && IsAlive(command.TargetUnitId)
                            && CanHarm(unit, command.TargetUnitId))
                        {
                            _toldToAttack.Add(unit);
                            _target[unit] = command.TargetUnitId;
                            _gatherPhase[unit] = GatherIdle;
                            _repathLeft[unit] = 0;
                            _waypoints[unit].Clear();
                            _waypointIndex[unit] = 0;
                            if (command.UnitIds.Count >= GuidedGroup)
                            {
                                (attackers ??= new List<int>()).Add(unit);
                            }
                        }
                    }

                    if (attackers is not null)
                    {
                        PlanAttackRoutes(attackers, command.TargetUnitId);
                    }

                    break;
                case CommandType.SetRally:
                    foreach (int unit in command.UnitIds)
                    {
                        // Only things that stand still and belong to the player take a rally point.
                        if (IsAlive(unit) && _owner[unit] == command.PlayerId && _speedPerTick[unit] <= Fix64.Zero)
                        {
                            _hasRally[unit] = true;
                            _rally[unit] = WrapPoint(command.Target);
                        }
                    }

                    break;
                case CommandType.Train:
                    foreach (int unit in command.UnitIds)
                    {
                        if (!IsAlive(unit)
                            || _owner[unit] != command.PlayerId
                            || !_unitTypes.TryGetValue(command.TargetUnitId, out UnitType type)
                            || type.TrainedAtTypeId != _typeId[unit]
                            || _buildLeft[unit] > 0
                            || !IsTypeAvailable(command.PlayerId, type.TypeId)
                            || !CanGestate(unit, type.TypeId)
                            || !TryPay(command.PlayerId, CostFor(command.PlayerId, type)))
                        {
                            continue;
                        }

                        _trainQueue[unit].Add(type.TypeId);
                        if (_carryCapacity[unit] > 0)
                        {
                            // A commoner sets down its work to make the weapon.
                            _waypoints[unit].Clear();
                            _waypointIndex[unit] = 0;
                            _gatherPhase[unit] = GatherIdle;
                            _buildJob[unit] = -1;
                            _target[unit] = -1;
                        }
                    }

                    break;
                case CommandType.Build:
                    RunBuild(command);
                    break;
                case CommandType.Research:
                    foreach (int unit in command.UnitIds)
                    {
                        if (IsAlive(unit)
                            && _owner[unit] == command.PlayerId
                            && _buildLeft[unit] == 0
                            && _researches.TryGetValue(command.TargetUnitId, out ResearchType? research)
                            && (research.FromEpoch == GetEpoch(command.PlayerId) || (research.FromEpoch < 0 && _herdPlayers.Contains(command.PlayerId)))
                            && (research.Effect is not null || !IsBeyondLastEpoch(research.ToEpoch))
                            && research.AtTypeIds.Contains(_typeId[unit])
                            && (research.Effect is null ? !IsAdvancing(command.PlayerId) : !HasResearched(command.PlayerId, research.Id) && !IsResearching(command.PlayerId, research.Id))
                            && TryPay(command.PlayerId, ResearchPrice(command.PlayerId, research)))
                        {
                            _trainQueue[unit].Add(-research.Id);
                            break;
                        }
                    }

                    break;
                case CommandType.Assist:
                    if (IsAlive(command.TargetUnitId) && (_buildLeft[command.TargetUnitId] > 0 || NeedsRepair(command.TargetUnitId))
                        && _owner[command.TargetUnitId] == command.PlayerId)
                    {
                        SendBuilders(command, command.TargetUnitId);
                    }
                    else if (IsAlive(command.TargetUnitId) && _owner[command.TargetUnitId] == command.PlayerId && HasFarmPlots(command.TargetUnitId))
                    {
                        SendFarmers(command, command.TargetUnitId);
                    }

                    break;
                case CommandType.GiveInnovation:
                    if (command.UnitIds.Count > 0)
                    {
                        GiveInnovation(command.PlayerId, command.TargetUnitId, command.UnitIds[0]);
                    }

                    break;
                case CommandType.HerdAutoBreed:
                    SetAutoBreed(command);
                    break;
                case CommandType.HerdStampede:
                    StartStampede(command);
                    break;
                case CommandType.Cheat:
                    UseCheat(command);
                    break;
                case CommandType.MakeGate:
                    RunMakeGate(command);
                    break;
                case CommandType.CancelQueued:
                    if (command.UnitIds.Count > 0)
                    {
                        CancelQueued(command.PlayerId, command.UnitIds[0], command.TargetUnitId);
                    }

                    break;
                case CommandType.UsePower:
                    UsePower(command);
                    break;
                case CommandType.UseProject:
                    UseProject(command);
                    break;
                case CommandType.UseAbility:
                    RunAbility(command);
                    break;
                case CommandType.AttackGround:
                    RunAttackGround(command);
                    break;
                case CommandType.Shield:
                    RunShield(command);
                    break;
                case CommandType.SelfDestruct:
                    RunSelfDestruct(command);
                    break;
                case CommandType.AutoAbility:
                    RunAutoAbility(command);
                    break;
                case CommandType.Replant:
                    if (IsAlive(command.TargetUnitId) && _owner[command.TargetUnitId] == command.PlayerId)
                    {
                        PlantFarms(command.TargetUnitId, replant: true);
                    }

                    break;

                case CommandType.Gather:
                    foreach (int unit in command.UnitIds)
                    {
                        if (IsAlive(unit)
                            && _owner[unit] == command.PlayerId
                            && _carryCapacity[unit] > 0
                            && (uint)command.TargetUnitId < (uint)_nodeKind.Count)
                        {
                            // A site with all the gatherers the variant allows sends the rest to
                            // the nearest one like it; with none near, they keep to what they did.
                            int site = command.TargetUnitId;
                            if (!SiteHasRoom(site, unit))
                            {
                                site = FindNodeLike(unit, site);
                                if (site < 0)
                                {
                                    continue;
                                }
                            }

                            NoteSiteJoined(unit, site);
                            _target[unit] = -1;
                            _waypoints[unit].Clear();
                            _waypointIndex[unit] = 0;
                            _gatherNode[unit] = site;
                            _walkTried[unit] = false;

                            // A load of something else is dropped when the unit switches resource.
                            if (_carryKind[unit] != _nodeKind[site])
                            {
                                _carryAmount[unit] = 0;
                            }

                            _gatherPhase[unit] = _carryAmount[unit] >= _carryCapacity[unit] ? GatherWalkToDrop : GatherWalkToNode;
                        }
                    }

                    break;
            }
        }
    }

    private void RunMove(PlayerCommand command, FixVector2? facing = null, bool together = false)
    {
        if (Wraps)
        {
            command = command with { Target = WrapPoint(command.Target) };
        }

        int targetX = command.Target.X.FloorToInt();
        int targetY = command.Target.Y.FloorToInt();
        var taken = new HashSet<(int, int)>();
        var anchors = new Dictionary<int, (int X, int Y)>();
        int flown = 0;
        bool first = true;

        // The group on the ground: it may line up in a formation, face a given way once there,
        // and (sent with a facing, or with "Use Group Speed") keep to the pace of its slowest.
        var marchers = new List<int>();
        Fix64 slowest = Fix64.Zero;
        foreach (int unit in command.UnitIds)
        {
            if (IsAlive(unit) && _owner[unit] == command.PlayerId && _speedPerTick[unit] > Fix64.Zero && !IsAircraft(unit))
            {
                marchers.Add(unit);
                slowest = marchers.Count == 1 ? _speedPerTick[unit] : Fix64.Min(slowest, _speedPerTick[unit]);
            }
        }

        bool faced = facing is { } given && (given.X != Fix64.Zero || given.Y != Fix64.Zero);
        together |= faced;
        FixVector2 heading = faced ? UnitVector(facing!.Value) : HeadingOf(marchers, command.Target);
        Dictionary<int, (int X, int Y, FixVector2 Face)>? formation = _formations.Count > 0 ? PlanFormation(marchers, command.Target, heading) : null;

        // A big group measures the way back from its goal once for each piece of ground it stands
        // on, and each unit's own search goes by that: searching alone, every unit of a group sent
        // across a big map looked at thousands of cells (0.6-1 ms each on a 240-cell map).
        GroupRoutes? group = marchers.Count >= GuidedGroup ? new GroupRoutes(GroupStarts(marchers)) : null;
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || _speedPerTick[unit] <= Fix64.Zero)
            {
                continue;
            }

            if (IsAircraft(unit))
            {
                // Aircraft fly straight to the spot, a little apart from each other.
                int order = flown++;
                Fix64 spread = Fix64.FromRatio(3, 4);
                int[] side = { 0, 1, -1 };
                FlyStraightTo(unit, command.Target.X + (spread * Fix64.FromInt(side[order % 3])), command.Target.Y + (spread * Fix64.FromInt(side[(order / 3) % 3])));
                _target[unit] = -1;
                _circling.Remove(unit);
                _flyingHome.Remove(unit);
                continue;
            }

            var waypoints = new List<FixVector2>();
            if (!TryMoveStart(unit, out NavGrid grid, out int passMask, out int startX, out int startY, out bool offGround))
            {
                continue;
            }

            if (offGround)
            {
                waypoints.Add(NavGrid.CellCenter(startX, startY));
            }

            // A target the unit cannot walk to (across water, inside walls) is replaced by the
            // nearest spot it can reach. This is worked out once per piece of connected ground
            // (sea animals and amphibious ones have ground of their own, kept apart by the grid's hash).
            // Own and allied gates open for the unit; players see different ground through gates.
            int gridRegion = grid.GetRegion(startX, startY, passMask);
            int region = (gridRegion * 8) + GroundIndex(grid);
            if (!anchors.TryGetValue(region, out (int X, int Y) anchor))
            {
                if (!grid.TryFindNearestInRegion(targetX, targetY, gridRegion, passMask, out int anchorX, out int anchorY))
                {
                    continue;
                }

                anchor = (anchorX, anchorY);
                anchors[region] = anchor;
            }

            // Each unit of a group gets its own cell near the target, so they do not pile up;
            // one in a formation gets the cell nearest its place in it.
            bool placed = formation is not null && formation.ContainsKey(unit);
            (int X, int Y) aim = placed ? (grid.WrapX(formation![unit].X), grid.WrapY(formation[unit].Y)) : anchor;
            if (!TryFindFreeCell(grid, aim.X, aim.Y, gridRegion, taken, out int goalX, out int goalY, passMask))
            {
                continue;
            }

            NavGrid.RouteGuide? guide = group?.GuideFor(region, grid, passMask, anchor.X, anchor.Y);
            List<(int X, int Y)>? path = guide is not null
                ? guide.FindPath(startX, startY, goalX, goalY)
                : grid.FindPath(startX, startY, goalX, goalY, passMask);
            if (path is null)
            {
                continue;
            }

            // Straight across open ground, not in steps of 0 and 45 degrees.
            grid.Smooth(startX, startY, path, passMask);
            taken.Add((goalX, goalY));
            foreach ((int x, int y) in path)
            {
                waypoints.Add(NavGrid.CellCenter(x, y));
            }

            // The first unit walks to the exact point that was clicked when that point is reachable.
            if (first && !placed && goalX == targetX && goalY == targetY)
            {
                if (waypoints.Count > 0 && path.Count > 0)
                {
                    waypoints[^1] = command.Target;
                }
                else
                {
                    waypoints.Add(command.Target);
                }
            }

            first = false;
            _target[unit] = -1;
            _gatherPhase[unit] = GatherIdle;
            _waypoints[unit] = waypoints;
            _waypointIndex[unit] = 0;
            _arriveFacing.Remove(unit);
            _pace.Remove(unit);
            _formationSpot.Remove(unit);
            if (placed)
            {
                _arriveFacing[unit] = formation![unit].Face;
                if (goalX == aim.X && goalY == aim.Y)
                {
                    // Its own place in the formation: it comes back to it when others push it off.
                    _formationSpot[unit] = (NavGrid.CellCenter(goalX, goalY), formation[unit].Face, FormationReturns);
                }
            }
            else if (faced)
            {
                _arriveFacing[unit] = heading;
            }

            if (together && marchers.Count > 1)
            {
                // "Move to the destination at the same speed, so they won't get separated en route."
                _pace[unit] = slowest;
            }
        }

        group?.Release();
    }

    /// <summary>
    /// Where a unit given a move order starts its way from: its own cell, or the nearest open one
    /// when it stands on closed ground (<paramref name="offGround"/>). False when there is none near.
    /// </summary>
    private bool TryMoveStart(int unit, out NavGrid grid, out int passMask, out int startX, out int startY, out bool offGround)
    {
        startX = _x[unit].FloorToInt();
        startY = _y[unit].FloorToInt();
        grid = GridOf(unit);
        passMask = grid != _waterGrid ? GatePassMask(_owner[unit]) : 0;
        offGround = !grid.CanEnter(startX, startY, passMask);
        return !offGround || grid.TryFindNearestWalkable(startX, startY, TargetSearchRadius, out startX, out startY);
    }

    /// <summary>
    /// The start cells (y * width + x) of a group given one order, by piece of ground as
    /// <see cref="RunMove"/> numbers them (region * 8 + kind of ground).
    /// </summary>
    private Dictionary<int, List<int>> GroupStarts(List<int> marchers)
    {
        var starts = new Dictionary<int, List<int>>();
        foreach (int unit in marchers)
        {
            if (!TryMoveStart(unit, out NavGrid grid, out int passMask, out int startX, out int startY, out _))
            {
                continue;
            }

            int region = (grid.GetRegion(startX, startY, passMask) * 8) + GroundIndex(grid);
            if (!starts.TryGetValue(region, out List<int>? cells))
            {
                cells = new List<int>();
                starts[region] = cells;
            }

            cells.Add((grid.WrapY(startY) * grid.Width) + grid.WrapX(startX));
        }

        return starts;
    }

    /// <summary>
    /// The start cells of a group given one order, by piece of ground, and the route guides
    /// measured for it (<see cref="NavGrid.RouteGuide"/>).
    /// </summary>
    private sealed class GroupRoutes
    {
        private readonly Dictionary<int, List<int>> _starts;
        private Dictionary<int, NavGrid.RouteGuide?>? _guides;

        public GroupRoutes(Dictionary<int, List<int>> starts)
        {
            _starts = starts;
        }

        /// <summary>
        /// The guide for the group's units on one piece of ground (numbered as <see cref="GroupStarts"/>
        /// does), measured back from the goal the first time it is asked for; null when fewer than
        /// <see cref="GuidedGroup"/> of them stand there.
        /// </summary>
        public NavGrid.RouteGuide? GuideFor(int region, NavGrid grid, int passMask, int goalX, int goalY)
        {
            if (!_starts.TryGetValue(region, out List<int>? starts) || starts.Count < GuidedGroup)
            {
                return null;
            }

            _guides ??= new Dictionary<int, NavGrid.RouteGuide?>();
            if (!_guides.TryGetValue(region, out NavGrid.RouteGuide? guide))
            {
                guide = grid.MeasureRoutes(goalX, goalY, passMask, starts);
                _guides[region] = guide;
            }

            return guide;
        }

        /// <summary>Gives the guides back to their grids for the next order.</summary>
        public void Release()
        {
            if (_guides is null)
            {
                return;
            }

            foreach (NavGrid.RouteGuide? guide in _guides.Values)
            {
                guide?.Grid.ReturnGuide(guide);
            }

            _guides = null;
        }
    }

    /// <summary>
    /// Ticks a chasing unit follows its way before it searches again: about every
    /// <see cref="ChaseRepathTicks"/> + 1 ticks, at the place in that cycle its own number gives it
    /// (never sooner than half a cycle). Units sent after one target together all searched in
    /// the same tick, every 11 ticks: 28-36 searches, 7-9 ms, with almost none in between.
    /// </summary>
    private int ChaseRepathWait(int unit)
    {
        const int Cycle = ChaseRepathTicks + 1;
        const int Soonest = (Cycle / 2) + 1;
        return Soonest - 1 + ((Cycle - ((Tick + Soonest + unit) % Cycle)) % Cycle);
    }

    private bool TryFindFreeCell(NavGrid grid, int x, int y, int region, HashSet<(int, int)> taken, out int foundX, out int foundY, int passMask = 0)
    {
        for (int radius = 0; radius <= TargetSearchRadius; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == radius
                        && grid.GetRegion(x + dx, y + dy, passMask) == region
                        && !grid.IsGateCell(x + dx, y + dy)
                        && !taken.Contains((grid.WrapX(x + dx), grid.WrapY(y + dy))))
                    {
                        foundX = Grid.WrapX(x + dx);
                        foundY = Grid.WrapY(y + dy);
                        return true;
                    }
                }
            }
        }

        foundX = x;
        foundY = y;
        return false;
    }

    /// <summary>One tick of fighting for a unit: find a target, close in, strike.</summary>
    private void Fight(int unit)
    {
        if (_cooldownLeft[unit] > 0)
        {
            _cooldownLeft[unit] = Math.Max(0, _cooldownLeft[unit] - CooldownStep(unit));
        }

        if (_healerTypes.ContainsKey(_typeId[unit]) && HealStep(unit))
        {
            // Priests and medics tend the wounded first.
            return;
        }

        if (_converterTypes.Contains(_typeId[unit]))
        {
            // Monks preach instead of fighting.
            ConvertStep(unit);
            return;
        }

        if (_healerTypes.ContainsKey(_typeId[unit]))
        {
            return;
        }

        if (_trapTypes.ContainsKey(_typeId[unit]))
        {
            // Traps wait for an enemy to step on them.
            TrapStep(unit);
            return;
        }

        if (_buildLeft[unit] > 0 && _buildingTypes.ContainsKey(_typeId[unit]))
        {
            // A tower shoots once it is finished.
            return;
        }

        if (_attackDamage[unit] <= 0 || _missileTargets.ContainsKey(unit) || _landedAt.ContainsKey(unit) || _rolling.ContainsKey(unit) || _flyingHome.ContainsKey(unit))
        {
            // Aircraft in a hangar or on a runway look for nothing; those going home for fuel fight no more.
            return;
        }

        if (GroundAttackStep(unit))
        {
            // Told to fire at a place, it looks for no other target.
            return;
        }

        int target = _target[unit];
        if (target >= 0 && !_alive[target])
        {
            target = -1;
            _target[unit] = -1;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
        }

        // Citizens fight only when told to, and an idle one waits for an order: it does not
        // start work on its own.
        if (_carryCapacity[unit] > 0 && target < 0)
        {
            _swingLeft[unit] = 0;
            return;
        }

        // Units standing around look for trouble now and then; units on the move or at work do not.
        if (target < 0 && MayAcquire(unit) && _gatherPhase[unit] == GatherIdle && (Tick + unit) % AcquireIntervalTicks == 0)
        {
            target = FindEnemyInSight(unit);
            if (target >= 0 && IsMoving(unit) && !IsPlane(unit))
            {
                // A marching unit stops to fight what it meets.
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
            }

            _target[unit] = target;
            _repathLeft[unit] = 0;
        }

        if (target >= 0 && HiddenFrom(target, _owner[unit]))
        {
            // It slipped out of sight (a submarine dived away, a trap hid again).
            target = -1;
            _target[unit] = -1;
        }

        if (target >= 0 && !CanHarm(unit, target))
        {
            // The tables say this weapon cannot hurt that kind of unit (a tank against a plane).
            target = -1;
            _target[unit] = -1;
        }

        if (target < 0 || IsPanicked(unit))
        {
            _swingLeft[unit] = 0;
            return;
        }

        var delta = new FixVector2(DeltaX(_x[unit], _x[target]), DeltaY(_y[unit], _y[target]));
        Fix64 gap = HoldsGround(target) ? GapToBuilding(unit, target) : delta.Length - _radius[target];
        if (TooClose(unit, gap))
        {
            // Inside the gun's shortest range: it cannot fire; it backs off if it can, else it looks elsewhere.
            _swingLeft[unit] = 0;
            if (!BackOff(unit, target, delta))
            {
                _target[unit] = -1;
            }

            return;
        }

        // A swimmer afloat or a gunman among the trees cannot fight from where it is: it goes on
        // towards ground it can fight from.
        bool unarmed = IsUnarmedHere(unit);
        if (unarmed)
        {
            _swingLeft[unit] = 0;
        }

        if (_swingLeft[unit] > 0)
        {
            // A swing under way goes on while the target stays roughly within reach; a target that got
            // clear away is chased again.
            if (gap <= RangeOf(unit) + SwingSlack)
            {
                Face(unit, delta);
                _swingLeft[unit]--;
                if (_swingLeft[unit] == 0)
                {
                    Strike(unit, target, gap);
                }

                return;
            }

            _swingLeft[unit] = 0;
        }

        // Against a target on the move, close in until it cannot step out of reach before the blow lands.
        Fix64 engage = RangeOf(unit);
        if (IsMoving(target))
        {
            Fix64 drift = _speedPerTick[target] * Fix64.FromInt(_windupTicks[unit] + EngageDelayTicks);
            engage = Fix64.Max(engage / Fix64.FromInt(2), engage - drift);
        }

        if (IsPlane(unit) && gap <= (IsBomber(unit) ? Fix64.Max(_attackRange[unit], BombLead(unit)) : _attackRange[unit]))
        {
            StrafeRun(unit, target, delta, gap);
            return;
        }

        if (!unarmed && (gap <= engage || (gap <= RangeOf(unit) && !IsMoving(target))))
        {
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            // A tank's turret or a gun's barrel swings onto the target before it may fire (starting
            // from where the unit faced before it turned to the target).
            bool aimed = AimAt(unit, delta);
            Face(unit, delta);
            if (_engageWait[unit] > 0)
            {
                // A moment to set the feet after the chase, before the first swing.
                _engageWait[unit]--;
                return;
            }

            if (_cooldownLeft[unit] == 0 && aimed && HasShotReady(unit))
            {
                _lastAttackTick[unit] = Tick;
                if (_windupTicks[unit] == 0)
                {
                    Strike(unit, target, gap);
                }
                else
                {
                    _swingLeft[unit] = _windupTicks[unit];
                }
            }

            return;
        }

        _engageWait[unit] = EngageDelayTicks;
        if (_speedPerTick[unit] <= Fix64.Zero || IsBombarding(unit) || (GetStance(unit) == UnitStance.StandGround && !_toldToAttack.Contains(unit)))
        {
            // Things that cannot move give up on targets that are out of reach.
            _target[unit] = -1;
            return;
        }

        if (_repathLeft[unit] > 0 && IsMoving(unit))
        {
            _repathLeft[unit]--;
            return;
        }

        _repathLeft[unit] = ChaseRepathWait(unit);
        int chaseX = _x[target].FloorToInt();
        int chaseY = _y[target].FloorToInt();
        if ((ShunsSomeGround(unit) && !TryFindFightCell(unit, target, out chaseX, out chaseY)) || !TryPathTo(unit, chaseX, chaseY))
        {
            _target[unit] = -1;
        }
    }

    private void Face(int unit, FixVector2 delta)
    {
        if (delta.X != Fix64.Zero || delta.Y != Fix64.Zero)
        {
            _facingX[unit] = delta.X;
            _facingY[unit] = delta.Y;
        }
    }

    /// <summary>The blow lands, or the shot leaves; either way the unit then rests before its next swing.</summary>
    private void Strike(int unit, int target, Fix64 gap)
    {
        _cooldownLeft[unit] = _cooldownTicks[unit];
        if (_exploderTypes.Count > 0 && Explode(unit, target))
        {
            // A walking bomb's only blow is its own end.
            return;
        }

        UseMagazine(unit);
        OnSubmarineFired(unit);
        OnCloakedFired(unit);
        WeaponInfo? weapon = GetWeapon(_typeId[unit]);
        if (weapon is { Bomber: true } && IsAircraft(unit))
        {
            // Bombers let go of a stick of bombs that fall on whatever lies below.
            if (!_bombRuns.ContainsKey(unit) && !_outOfBombs.Contains(unit) && MayStartBombPass(unit))
            {
                StartBombRun(unit, target);
            }

            return;
        }

        Fix64 blast = weapon?.BlastRadius ?? Fix64.Zero;
        if (_projectileSpeed[unit] <= Fix64.Zero)
        {
            _hitter = unit;
            int blow = Scaled(HerdBlow(unit, target, AttackOf(unit)), TramplePercent(unit)) + SpecialShotBonus(unit, target);
            if (_trampling.Count > 0)
            {
                TrampleAround(unit, target, blow);
            }

            if (blast > Fix64.Zero)
            {
                // A weapon with a blast but no shot (flames, a charge) hurts all around the target.
                Blast(BlastOf(unit, target, blow, weapon!.Value), new FixVector2(_x[target], _y[target]));
            }
            else
            {
                int before = _hitPoints[target];
                Damage(target, FinishesOff(unit, target) ? _hitPoints[target] * 20 : StruckBy(target, blow, DamagePercent(unit, target)));
                AfterSpecialBlow(unit, target, before);
            }

            AfterHerdBlow(unit, target, blow);
            _hitter = -1;
            return;
        }

        int flight = ShotFlightTicks(unit, gap, new FixVector2(_x[unit], _y[unit]), new FixVector2(_x[target], _y[target]));
        int shotDamage = AttackOf(unit) + SpecialShotBonus(unit, target);
        if (IsBombarding(unit))
        {
            // England's Bombardment: a high arc, stronger munitions over a wider area.
            shotDamage = shotDamage * BombardDamagePercent / 100;
            blast = Fix64.Max(blast, BombardBlast);
            flight += flight / 2;
        }

        _projectiles.Add(new Projectile(unit, target, _projectileType[unit], new FixVector2(_x[unit], _y[unit]), Tick, Tick + flight, shotDamage)
        {
            TargetAt = new FixVector2(_x[target], _y[target]),
            WeaponClass = weapon?.WeaponClass ?? -1,
            BlastRadius = blast,
            BlastEdgePercent = weapon?.BlastEdgePercent ?? 100,
            Owner = _owner[unit],
        });
    }

    private readonly SortedSet<int> _burstingShots = new();

    /// <summary>How close to where a shell lands its target must still be to take half its damage, in tiles.</summary>
    private static readonly Fix64 BurstReach = Fix64.FromRatio(5, 4);

    /// <summary>Marks a shot type as a shell that bursts: one that misses its moving target still hurts it if it lands close by.</summary>
    public void DefineBurstingShot(int shotType) => _burstingShots.Add(shotType);

    /// <summary>Shots that reach their target this tick hit it, if it still lives.</summary>
    private void LandProjectiles()
    {
        int kept = 0;
        List<Projectile>? lying = null;
        for (int i = 0; i < _projectiles.Count; i++)
        {
            Projectile shot = _projectiles[i];
            if (shot.ArriveTick <= Tick)
            {
                if (!shot.Fused && shot.TroopType == 0 && shot.Ability == 0 && _fusedShots.TryGetValue(shot.Type, out TimedFuse fuse))
                {
                    // A grenade with a timed fuse lies where it came down until it goes off.
                    (lying ??= new List<Projectile>()).Add(LayFusedBomb(shot, fuse));
                }
                else if (shot.TroopType > 0)
                {
                    // A paratrooper touches down.
                    LandTrooper(shot);
                }
                else if (shot.Ability > 0)
                {
                    LandAbilityShot(shot);
                }
                else if (shot.Dropped || shot.BlastRadius > Fix64.Zero)
                {
                    // Bombs burst where they fall; shells with a blast burst on their target, or where it stood.
                    bool hit = !shot.Dropped && !shot.AtGround && _alive[shot.Target] && !Misses(shot);
                    Blast(shot, hit ? new FixVector2(_x[shot.Target], _y[shot.Target]) : shot.TargetAt);
                }
                else if (_alive[shot.Target] && !Misses(shot))
                {
                    _hitter = shot.Shooter;
                    _strikeFrom = shot.From;
                    Damage(shot.Target, StruckBy(shot.Target, shot.Damage, PercentAgainst(shot.WeaponClass, shot.Target)));
                    _strikeFrom = null;
                    _hitter = -1;
                    AfterSpecialShot(shot, shot.Damage);
                }
                else if (_alive[shot.Target] && _burstingShots.Contains(shot.Type)
                    && new FixVector2(DeltaX(shot.TargetAt.X, _x[shot.Target]), DeltaY(shot.TargetAt.Y, _y[shot.Target])).Length <= BurstReach + _radius[shot.Target])
                {
                    // A shell that lands beside its target still hurts it with its blast.
                    _hitter = shot.Shooter;
                    Damage(shot.Target, Math.Max(1, Scaled(shot.Damage, PercentAgainst(shot.WeaponClass, shot.Target)) / 2));
                    _hitter = -1;
                }

                continue;
            }

            _projectiles[kept++] = shot;
        }

        _projectiles.RemoveRange(kept, _projectiles.Count - kept);
        if (lying is not null)
        {
            _projectiles.AddRange(lying);
        }
    }

    private int FindEnemyInSight(int unit)
    {
        int owner = _owner[unit];
        if (owner == NeutralPlayer)
        {
            return -1;
        }

        Fix64 sight = SightOf(unit);
        Fix64 best = sight * sight;
        Fix64 reach = _attackRange[unit] * _attackRange[unit];
        bool confused = IsConfused(unit);
        bool canWalk = _speedPerTick[unit] > Fix64.Zero;
        NavGrid grid = GridOf(unit);
        int region = grid.GetRegion(_x[unit].FloorToInt(), _y[unit].FloorToInt());
        int found = -1;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || other == unit || _owner[other] == NeutralPlayer || (AreAllies(_owner[other], owner) && !confused))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[unit], _x[other]);
            Fix64 dy = DeltaY(_y[unit], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared > best)
            {
                // Out of sight, or no nearer than one found already: the dearer checks below
                // cannot make it the choice (most of the map, every tick, for every soldier).
                continue;
            }

            if (_landedAt.ContainsKey(other) || !CanHarm(unit, other) || HiddenFrom(other, owner))
            {
                continue;
            }

            if (!canWalk && TooClose(unit, new FixVector2(dx, dy).Length - _radius[other]))
            {
                continue;
            }

            // Skip enemies that can be seen but neither hit from here nor walked to.
            Fix64 bodyReach = _attackRange[unit] + _radius[other];
            if (squared > reach
                && squared > bodyReach * bodyReach
                && (!canWalk || grid.GetRegion(_x[other].FloorToInt(), _y[other].FloorToInt()) != region))
            {
                continue;
            }

            if (squared < best || (found < 0 && squared == best))
            {
                best = squared;
                found = other;
            }
        }

        return found;
    }

    private void Damage(int unit, int amount)
    {
        bool armourCounted = _armourCounted;
        _armourCounted = false;
        if (_landedAt.ContainsKey(unit))
        {
            // Aircraft in a hangar cannot be hurt; they die only with it.
            return;
        }

        if (_hitter >= 0 && _hitter < _typeId.Count)
        {
            if (!armourCounted)
            {
                amount = AfterArmour(_typeId[_hitter], _typeId[unit], amount);
            }

            if (_coverPercent.Count > 0 && amount > 0 && _coverPercent.TryGetValue(_typeId[unit], out int cover) && _projectileSpeed[_hitter] > Fix64.Zero)
            {
                // Dug in or behind a pavise: shots from afar lose part of their force.
                amount = Math.Max(1, amount * (100 - cover) / 100);
            }

            if (_shieldUp.Count > 0)
            {
                amount = ShieldedDamage(unit, amount, _projectileSpeed[_hitter] > Fix64.Zero);
            }
        }

        amount = HerdDamageTaken(unit, DamageTaken(unit, amount));
        _hitPoints[unit] = Math.Max(0, _hitPoints[unit] - amount);
        if (_hitPoints[unit] > 0 && _hitter >= 0 && _carryCapacity[unit] > 0 && IsIdleWorker(unit))
        {
            RunFrom(unit, _hitter);
        }
        else if (_hitPoints[unit] > 0 && _hitter >= 0 && GetStance(unit) == UnitStance.Scout && !IsMoving(unit))
        {
            // Scouts run from whatever hits them instead of fighting back.
            RunFrom(unit, _hitter);
        }

        if (_hitPoints[unit] == 0)
        {
            Die(unit);
        }
    }

    /// <summary>The unit is gone: it stops what it was doing, and what follows a death happens.</summary>
    private void Die(int unit)
    {
        _alive[unit] = false;
        _target[unit] = -1;
        _trainQueue[unit].Clear();
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        OnKilled(unit);
    }

    private bool TryPay(int player, UnitType type)
    {
        if (GetStockpile(player, ResourceKind.Wood) < type.Wood
            || GetStockpile(player, ResourceKind.Stone) < type.Stone
            || GetStockpile(player, ResourceKind.Food) < type.Food
            || GetStockpile(player, ResourceKind.Gold) < type.Gold)
        {
            return false;
        }

        if ((uint)player < (uint)_stockpiles.Count)
        {
            int[] stock = _stockpiles[player];
            stock[(int)ResourceKind.Wood] -= type.Wood;
            stock[(int)ResourceKind.Stone] -= type.Stone;
            stock[(int)ResourceKind.Food] -= type.Food;
            stock[(int)ResourceKind.Gold] -= type.Gold;
        }

        return true;
    }

    /// <summary>Takes an item out of a building's queue and gives its price back.</summary>
    private void CancelQueued(int player, int building, int place)
    {
        if (!IsAlive(building) || _owner[building] != player || place < 0 || place >= _trainQueue[building].Count)
        {
            return;
        }

        int item = _trainQueue[building][place];
        UnitType price;
        if (item < 0)
        {
            if (!_researches.TryGetValue(-item, out ResearchType? research))
            {
                return;
            }

            price = ResearchPrice(player, research);
        }
        else if (_unitTypes.TryGetValue(item, out UnitType type))
        {
            price = CostFor(player, type);
        }
        else
        {
            return;
        }

        _trainQueue[building].RemoveAt(place);
        if (place == 0)
        {
            _trainProgress[building] = 0;
        }

        AddToStockpile(player, ResourceKind.Wood, price.Wood);
        AddToStockpile(player, ResourceKind.Stone, price.Stone);
        AddToStockpile(player, ResourceKind.Food, price.Food);
        AddToStockpile(player, ResourceKind.Gold, price.Gold);
    }

    /// <summary>Starts a building where the command says, if the place is free and the player can pay.</summary>
    private void RunBuild(PlayerCommand command, bool sendBuilders = true)
    {
        if (!_buildingTypes.TryGetValue(command.TargetUnitId, out BuildingType type))
        {
            return;
        }

        bool hasBuilder = false;
        foreach (int unit in command.UnitIds)
        {
            hasBuilder |= IsAlive(unit) && _owner[unit] == command.PlayerId && MayBuild(_typeId[unit], type);
        }

        FixVector2 position = SnapBuildingPosition(type.TypeId, command.Target);
        (int left, int top) = FootprintCorner(type, position);
        int percent = GetBuildingPricePercent(command.PlayerId, type.TypeId);
        var price = new UnitType(
            type.TypeId, default, Fix64.Zero, 0, 0, 0, type.Wood * percent / 100, type.Stone * percent / 100, type.Food * percent / 100, type.Gold * percent / 100, 0);
        if (!hasBuilder || !IsTypeAvailable(command.PlayerId, type.TypeId) || !CanPlaceBuilding(type.TypeId, position) || !TryPay(command.PlayerId, price))
        {
            return;
        }

        UnitStats stats = type.Weapon is { } weapon
            ? weapon with { HitPoints = type.HitPoints, SightRange = type.SightRange }
            : new UnitStats(type.HitPoints, 0, Fix64.Zero, type.SightRange, 1);
        int building = SpawnUnit(command.PlayerId, type.TypeId, WrapPoint(position), Fix64.Zero, stats);
        _radius[building] = type.Radius;
        _buildTotal[building] = Math.Max(1, type.BuildTicks);
        _buildLeft[building] = _buildTotal[building];
        _maxHitPoints[building] = _maxHitPoints[building] * (100 + BuildingPercent(command.PlayerId, type.TypeId)) / 100;
        _hitPoints[building] = Math.Max(1, _maxHitPoints[building] / 20);

        var cells = new List<(int, int)>();
        for (int y = top; y < top + type.CellsDeep; y++)
        {
            for (int x = left; x < left + type.CellsWide; x++)
            {
                cells.Add((x, y));
            }
        }

        if (!_trapTypes.ContainsKey(type.TypeId))
        {
            // A trap lies flat on the ground: people walk over it (that is the point).
            _heldCells[building] = BlockLand(cells);
            HoldWaterCells(building, cells);
            StepAside(building, left, top, type.CellsWide, type.CellsDeep);
        }
        if (sendBuilders)
        {
            SendBuilders(command, building);
        }
    }

    /// <summary>Whoever stands where the walls of a building go steps out of the way.</summary>
    private void StepAside(int building, int left, int top, int wide, int deep)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (unit == building || !_alive[unit] || _speedPerTick[unit] == Fix64.Zero)
            {
                continue;
            }

            int x = _x[unit].FloorToInt();
            int y = _y[unit].FloorToInt();
            int intoX = Grid.StepX(left, x);
            int intoY = Grid.StepY(top, y);
            if (intoX >= 0 && intoX < wide && intoY >= 0 && intoY < deep
                && Grid.TryFindNearestWalkable(x, y, TargetSearchRadius, out int freeX, out int freeY))
            {
                FixVector2 free = NavGrid.CellCenter(freeX, freeY);
                _x[unit] = free.X;
                _y[unit] = free.Y;
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
            }
        }
    }

    /// <summary>Puts the command's units to work on a building.</summary>
    private void SendBuilders(PlayerCommand command, int building)
    {
        if (!_buildingTypes.TryGetValue(_typeId[building], out BuildingType type))
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            if (IsAlive(unit) && _owner[unit] == command.PlayerId && MayBuild(_typeId[unit], type))
            {
                _target[unit] = -1;
                _gatherPhase[unit] = GatherIdle;
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _walkTried[unit] = false;
                _buildJob[unit] = building;
            }
        }
    }

    /// <summary>How far from the edge of a footprint a builder's middle may be and still work on it (a cell beside it, corners too).</summary>
    private static readonly Fix64 BuildStandOff = Fix64.FromRatio(9, 10);

    /// <summary>
    /// How far from the footprint a builder may still work once its walk there has ended. A
    /// site by the shore or among other buildings has its nearest open cell a step off, and
    /// its builders stopped about 1.0 to 1.2 tiles out and gave up: the site stayed at
    /// nothing done for good (seen on island maps). When the whole ring of cells around it is
    /// taken (other buildings, a crowd), the walk ends in the next ring out, whose cell centres
    /// lie 1.5 (straight) to 2.12 (corner) tiles from the footprint, and pushing in a crowd
    /// moves a builder a little further: the reach covers that ring.
    /// </summary>
    private static readonly Fix64 BuildStandOffAfterWalk = Fix64.FromRatio(9, 4);

    /// <summary>How far a unit's middle is from the nearest edge of a building's footprint (0 inside it).</summary>
    private Fix64 GapToFootprint(int unit, int building)
    {
        if (TryGroundBox(building, out int left, out int top, out int wide, out int deep))
        {
            // The ground it really closes (a building from the map's start has its model's outline).
            Fix64 middleX = Fix64.FromInt(left) + Fix64.FromRatio(wide, 2);
            Fix64 middleY = Fix64.FromInt(top) + Fix64.FromRatio(deep, 2);
            Fix64 boxX = Fix64.Max(Fix64.Zero, Fix64.Abs(DeltaX(_x[unit], middleX)) - Fix64.FromRatio(wide, 2));
            Fix64 boxY = Fix64.Max(Fix64.Zero, Fix64.Abs(DeltaY(_y[unit], middleY)) - Fix64.FromRatio(deep, 2));
            return new FixVector2(boxX, boxY).Length;
        }

        Fix64 halfWide = _radius[building];
        Fix64 halfDeep = _radius[building];
        if (_buildingTypes.TryGetValue(_typeId[building], out BuildingType type))
        {
            halfWide = Fix64.FromRatio(type.CellsWide, 2);
            halfDeep = Fix64.FromRatio(type.CellsDeep, 2);
        }

        Fix64 gapX = Fix64.Max(Fix64.Zero, Fix64.Abs(DeltaX(_x[unit], _x[building])) - halfWide);
        Fix64 gapY = Fix64.Max(Fix64.Zero, Fix64.Abs(DeltaY(_y[unit], _y[building])) - halfDeep);
        return new FixVector2(gapX, gapY).Length;
    }

    /// <summary>
    /// The box of cells a building closes, from the cells it holds; false when it holds none or
    /// they straddle a wrapping map's edge (then its type's size is used).
    /// </summary>
    private bool TryGroundBox(int building, out int left, out int top, out int wide, out int deep)
    {
        left = top = wide = deep = 0;
        if (!_heldCells.TryGetValue(building, out List<(int X, int Y)>? cells) || cells.Count == 0)
        {
            return false;
        }

        int right = int.MinValue;
        int bottom = int.MinValue;
        left = int.MaxValue;
        top = int.MaxValue;
        foreach ((int x, int y) in cells)
        {
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        wide = right - left + 1;
        deep = bottom - top + 1;
        return wide <= 16 && deep <= 16;
    }

    /// <summary>
    /// How far an attacker is from a building it strikes: from the building's edge. A fighter
    /// at arm's length must stand right beside it, in a cell next to the wall (Devin: attackers
    /// reached the HQ from too far away); a gun measures its range to the wall.
    /// </summary>
    private Fix64 GapToBuilding(int unit, int building)
    {
        Fix64 gap = GapToFootprint(unit, building);
        return _attackRange[unit] <= MeleeReach ? gap + (MeleeReach - BuildStandOff) : gap;
    }

    /// <summary>True when a unit is a building that closes ground (its edge is what others reach for).</summary>
    private bool HoldsGround(int unit) => _heldCells.TryGetValue(unit, out List<(int X, int Y)>? cells) && cells.Count > 0;

    /// <summary>True when a builder stands right beside a building site, anywhere along its edge.</summary>
    private bool AtBuildSite(int unit, int building) => GapToFootprint(unit, building) <= BuildStandOff;

    /// <summary>
    /// Brings a builder to the side of its site: it stops as soon as it is beside the footprint,
    /// wherever along the edge that is, and otherwise walks to the open cell beside the footprint
    /// nearest to it. Returns true once it is there.
    /// </summary>
    private bool WalkToBuildSite(int unit, int job)
    {
        if (AtBuildSite(unit, job))
        {
            if (IsMoving(unit))
            {
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
            }

            return true;
        }

        if (IsMoving(unit))
        {
            return false;
        }

        if (_walkTried[unit])
        {
            if (GapToFootprint(unit, job) <= BuildStandOffAfterWalk)
            {
                // The walk ended a little short (the cell beside it was taken, or water or
                // a cliff edge kept the builder a step away): close enough to work.
                return true;
            }

            // The walk ended out of reach of the site.
            _gatherPhase[unit] = GatherIdle;
            return false;
        }

        if (TryFindCellBeside(unit, job, out int cellX, out int cellY) && TryPathTo(unit, cellX, cellY))
        {
            _walkTried[unit] = true;
            return false;
        }

        if (GapToFootprint(unit, job) <= BuildStandOffAfterWalk)
        {
            // No open cell beside the footprint, and already as near as the ground lets it.
            _walkTried[unit] = true;
            return true;
        }

        // WalkWithin only walks for a unit that has not tried yet (it once came here already
        // marked as tried, so every builder without an open cell beside its site gave up at once).
        bool there = WalkWithin(unit, _x[job], _y[job], BuildReach(job));
        _walkTried[unit] = true;
        return there;
    }

    /// <summary>The open cell around a building's footprint nearest to a unit, that the unit can walk to.</summary>
    private bool TryFindCellBeside(int unit, int building, out int cellX, out int cellY)
    {
        cellX = 0;
        cellY = 0;
        int wide = 1;
        int deep = 1;
        if (_buildingTypes.TryGetValue(_typeId[building], out BuildingType type))
        {
            wide = type.CellsWide;
            deep = type.CellsDeep;
        }

        (int left, int top) = ((_x[building] - Fix64.FromRatio(wide, 2) + Fix64.Half).FloorToInt(), (_y[building] - Fix64.FromRatio(deep, 2) + Fix64.Half).FloorToInt());
        if (TryGroundBox(building, out int boxLeft, out int boxTop, out int boxWide, out int boxDeep))
        {
            (left, top, wide, deep) = (boxLeft, boxTop, boxWide, boxDeep);
        }
        int region = Grid.GetRegion(Grid.WrapX(_x[unit].FloorToInt()), Grid.WrapY(_y[unit].FloorToInt()));
        bool found = false;
        Fix64 best = Fix64.Zero;
        for (int y = top - 1; y <= top + deep; y++)
        {
            for (int x = left - 1; x <= left + wide; x++)
            {
                bool edge = y == top - 1 || y == top + deep || x == left - 1 || x == left + wide;
                int wx = Grid.WrapX(x);
                int wy = Grid.WrapY(y);
                if (!edge || !Grid.IsWalkable(wx, wy) || Grid.GetRegion(wx, wy) != region)
                {
                    continue;
                }

                FixVector2 centre = NavGrid.CellCenter(wx, wy);
                Fix64 length = new FixVector2(DeltaX(_x[unit], centre.X), DeltaY(_y[unit], centre.Y)).Length;
                if (!found || length < best)
                {
                    found = true;
                    best = length;
                    cellX = wx;
                    cellY = wy;
                }
            }
        }

        return found;
    }

    /// <summary>How close to a building's centre a builder has to stand to work on it.</summary>
    private Fix64 BuildReach(int building)
    {
        Fix64 reach = _radius[building] + MeleeReach;
        if (_buildingTypes.TryGetValue(_typeId[building], out BuildingType type))
        {
            // Far enough to work from the open cell at a corner of the footprint.
            // Half the wider side plus a cell, as far again diagonally.
            int across = Math.Max(type.CellsWide, type.CellsDeep) + 2;
            reach = Fix64.Max(reach, Fix64.FromRatio((across * 3) + 2, 4));
        }

        return reach;
    }

    /// <summary>Ticks between two payments of a building's income.</summary>
    private int IncomeTicks(BuildingIncome income) => income.MillisecondsPerUnit > 0
        ? BuildingWorkTicks(income.MillisecondsPerUnit, income.Kind, income.Amount)
        : income.IntervalTicks;

    /// <summary>Pays every finished income building whose time has come.</summary>
    private void PayIncomes()
    {
        if (_incomes.Count == 0)
        {
            return;
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _buildLeft[unit] == 0 && _owner[unit] >= 0
                && _incomes.TryGetValue(_typeId[unit], out BuildingIncome income)
                && (Tick + 1) % IncomeTicks(income) == 0)
            {
                AddToStockpile(_owner[unit], income.Kind, income.Amount * (100 + IncomeBonus(_owner[unit])) / 100);
            }
        }
    }

    private void Construct(int unit)
    {
        int job = _buildJob[unit];
        if (job < 0)
        {
            return;
        }

        if (!_alive[job] || (_buildLeft[job] <= 0 && !NeedsRepair(job)))
        {
            // The work here is over: a builder goes on to the nearest unfinished building of
            // its player close by, and stops when there is none.
            int next = HasQueuedOrders(unit) ? -1 : FindSiteNear(unit, job);
            _buildJob[unit] = next;
            if (next >= 0)
            {
                _walkTried[unit] = false;
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
            }
            else if (!HasQueuedOrders(unit) && _alive[job] && _carryCapacity[unit] > 0 && FreePlotOf(job, unit) is int plot and >= 0)
            {
                // The builders of a granary go on to farm its plots.
                _waypoints[unit].Clear();
                _waypointIndex[unit] = 0;
                _gatherNode[unit] = plot;
                _walkTried[unit] = false;
                if (_carryKind[unit] != _nodeKind[plot])
                {
                    _carryAmount[unit] = 0;
                }

                _gatherPhase[unit] = GatherWalkToNode;
            }

            return;
        }

        if (!WalkToBuildSite(unit, job))
        {
            if (!IsMoving(unit) && _walkTried[unit])
            {
                // No way to the site.
                _buildJob[unit] = -1;
            }

            return;
        }

        Fix64 dx = DeltaX(_x[unit], _x[job]);
        Fix64 dy = DeltaY(_y[unit], _y[job]);
        Fix64 length = new FixVector2(dx, dy).Length;
        if (length > Fix64.Zero)
        {
            _facingX[unit] = dx / length;
            _facingY[unit] = dy / length;
        }

        if (_buildLeft[job] <= 0)
        {
            // Repair: hit points come back at the rate at which the building went up.
            int total = _buildingTypes.TryGetValue(_typeId[job], out BuildingType repaired) ? Math.Max(1, repaired.BuildTicks) : 1;
            int max = _maxHitPoints[job];
            int gain = WorksAtOnce(_owner[job]) ? max : max >= total ? max / total : (Tick % Math.Max(1, total / max) == 0 ? 1 : 0);
            _hitPoints[job] = Math.Min(max, _hitPoints[job] + gain);
            return;
        }

        if (HasPower(_owner[job], CivPowers.MasonsGuild) && _buildLeft[job] < _buildTotal[job])
        {
            // Masons Guild: an English worker only starts the work; the guild finishes it, and the
            // worker goes on to the next building nobody has started yet, or stops.
            int next = HasQueuedOrders(unit) ? -1 : FindSiteNear(unit, job);
            _buildJob[unit] = next;
            _walkTried[unit] = false;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            return;
        }

        AdvanceBuild(job);
    }

    /// <summary>The nearest plot of a granary that is still to be laid out and that no other citizen has taken up; -1 when none.</summary>
    /// <summary>True for a finished granary that has farm plots around it.</summary>
    public bool HasFarmPlots(int building)
    {
        if (building < 0 || building >= _alive.Count || _buildLeft[building] > 0)
        {
            return false;
        }

        foreach (FarmPlot plot in _farmPlots)
        {
            if (plot.Granary == building)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Workers sent to a granary each go to work a plot of it nobody else works, nearest first.</summary>
    private void SendFarmers(PlayerCommand command, int granary)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || _carryCapacity[unit] <= 0)
            {
                continue;
            }

            int plot = FreePlotOf(granary, unit);
            if (plot < 0)
            {
                continue;
            }

            _buildJob[unit] = -1;
            _target[unit] = -1;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            _gatherNode[unit] = plot;
            _walkTried[unit] = false;
            if (_carryKind[unit] != _nodeKind[plot])
            {
                _carryAmount[unit] = 0;
            }

            _gatherPhase[unit] = GatherWalkToNode;
        }
    }

    /// <summary>The nearest plot of a granary that no other worker is working (built or not); -1 when all are taken.</summary>
    private int FreePlotOf(int granary, int unit)
    {
        int found = -1;
        Fix64 best = Fix64.Zero;
        foreach (FarmPlot plot in _farmPlots)
        {
            if (plot.Granary != granary || _nodeAmount[plot.Node] <= 0)
            {
                continue;
            }

            bool taken = false;
            for (int other = 0; other < _alive.Count && !taken; other++)
            {
                taken = other != unit && _alive[other] && _gatherNode[other] == plot.Node && _gatherPhase[other] != GatherIdle;
            }

            Fix64 distance = new FixVector2(_nodeX[plot.Node] - _x[unit], _nodeY[plot.Node] - _y[unit]).Length;
            if (!taken && (found < 0 || distance < best))
            {
                found = plot.Node;
                best = distance;
            }
        }

        return found;
    }

    /// <summary>One tick of work on a building; it opens for use when the last one is done.</summary>
    private void AdvanceBuild(int job)
    {
        if (WorksAtOnce(_owner[job]))
        {
            _buildLeft[job] = Math.Min(_buildLeft[job], 1);
        }

        _buildLeft[job]--;
        int done = _buildTotal[job] - _buildLeft[job];
        int earned = (int)((long)_maxHitPoints[job] * done / _buildTotal[job]);
        _hitPoints[job] = Math.Min(_maxHitPoints[job], Math.Max(_hitPoints[job], earned));
        if (_buildLeft[job] == 0 && _buildingTypes.TryGetValue(_typeId[job], out BuildingType type) && type.DropSite)
        {
            AddDropSite(_owner[job], new FixVector2(_x[job], _y[job]), BuildReach(job), -1, job);
        }

        if (_buildLeft[job] == 0 && _farmLayouts.ContainsKey(_typeId[job]))
        {
            // Farmers hand in their harvest at the granary.
            AddDropSite(_owner[job], new FixVector2(_x[job], _y[job]), BuildReach(job), (int)ResourceKind.Food, job);
            PlantFarms(job, replant: false);
        }

        if (_buildLeft[job] == 0 && _siteBecomes.Count > 0)
        {
            FinishSite(job);
        }
    }

    /// <summary>True for a citizen with nothing to do: no order, no work, not walking anywhere.</summary>
    private bool IsIdleWorker(int unit) =>
        !IsMoving(unit) && _gatherPhase[unit] == GatherIdle && _buildJob[unit] < 0 && _target[unit] < 0 && _trainQueue[unit].Count == 0;

    /// <summary>An idle citizen that is hit runs a few tiles straight away from whoever hit it.</summary>
    private void RunFrom(int unit, int attacker)
    {
        var away = new FixVector2(DeltaX(_x[attacker], _x[unit]), DeltaY(_y[attacker], _y[unit]));
        Fix64 length = away.Length;
        if (length <= Fix64.FromRatio(1, 100))
        {
            away = new FixVector2(Fix64.One, Fix64.Zero);
            length = Fix64.One;
        }

        FixVector2 goal = new(
            _x[unit] + (away.X * FleeDistance / length),
            _y[unit] + (away.Y * FleeDistance / length));
        goal = Wraps ? WrapPoint(goal) : new FixVector2(
            Fix64.Max(Fix64.Zero, Fix64.Min(Fix64.FromInt(Grid.Width - 1), goal.X)),
            Fix64.Max(Fix64.Zero, Fix64.Min(Fix64.FromInt(Grid.Height - 1), goal.Y)));
        RunMove(new PlayerCommand(Tick, _owner[unit], CommandType.Move, new[] { unit }, goal, -1));
    }

    private int FindSiteNear(int unit, int finished)
    {
        Fix64 best = NextSiteRange * NextSiteRange;
        int found = -1;
        bool guild = HasPower(_owner[unit], CivPowers.MasonsGuild);
        for (int other = 0; other < _alive.Count; other++)
        {
            if (other == finished || !_alive[other] || _buildLeft[other] <= 0 || _owner[other] != _owner[unit]
                || (guild && _buildLeft[other] < _buildTotal[other]))
            {
                // The Masons Guild finishes what English workers have started.
                continue;
            }

            Fix64 dx = DeltaX(_x[finished], _x[other]);
            Fix64 dy = DeltaY(_y[finished], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared < best)
            {
                best = squared;
                found = other;
            }
        }

        return found;
    }

    /// <summary>One tick of a building's training queue; a finished unit appears beside the building.</summary>
    private void Train(int unit)
    {
        List<int> queue = _trainQueue[unit];
        if (queue.Count == 0 || _packed.Contains(unit))
        {
            return;
        }

        if (queue[0] < 0)
        {
            // A research: when its time is up, the owner moves on to the next epoch.
            ResearchType research = _researches[-queue[0]];
            _trainProgress[unit] = WorksAtOnce(_owner[unit]) ? research.Ticks : _trainProgress[unit] + 1;
            if (_trainProgress[unit] >= research.Ticks)
            {
                _trainProgress[unit] = 0;
                queue.RemoveAt(0);
                NoteResearch(_owner[unit]);
                if (research.Effect is not null)
                {
                    FinishTechnology(_owner[unit], research);
                    return;
                }

                SetEpoch(_owner[unit], Math.Max(GetEpoch(_owner[unit]), research.ToEpoch));
                if (research.Conversions is { Count: > 0 })
                {
                    Convert(_owner[unit], research.Conversions);
                }

                TakeAdvancePowers(_owner[unit], research.Id);
            }

            return;
        }

        if (IsEmbargoed(_owner[unit]))
        {
            return;
        }

        if (_carryCapacity[unit] > 0 && (IsMoving(unit) || _gatherPhase[unit] != GatherIdle || _buildJob[unit] >= 0))
        {
            // A commoner making a siege weapon by hand (China's Siege Craft) works only while it stands by it.
            return;
        }

        UnitType type = _unitTypes[queue[0]];
        int trainTicks = TrainTicksFor(_owner[unit], type);
        _trainProgress[unit] = WorksAtOnce(_owner[unit]) ? trainTicks : _trainProgress[unit] + 1 + TrainingBoost(_owner[unit]);
        if (_trainProgress[unit] < trainTicks)
        {
            return;
        }

        if (!HasRoomFor(_owner[unit], type.TypeId) && !IsHerdLeaderType(type.TypeId))
        {
            // Finished, but waiting for room: a house, or a unit lost.
            _trainProgress[unit] = trainTicks;
            return;
        }

        _trainProgress[unit] = 0;
        queue.RemoveAt(0);
        if (StoreMissile(unit, type.TypeId))
        {
            return;
        }

        // New units come out on the open cells around the building, a different one each time.
        int skip = _trainedCount[unit]++ % 8;
        int cellX = _x[unit].FloorToInt();
        int cellY = _y[unit].FloorToInt();
        bool found = false;
        int spotX = cellX;
        int spotY = cellY;
        for (int radius = 0; radius <= TargetSearchRadius && (!found || skip >= 0); radius++)
        {
            for (int dy = -radius; dy <= radius && skip >= 0; dy++)
            {
                for (int dx = -radius; dx <= radius && skip >= 0; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == radius && Grid.IsWalkable(cellX + dx, cellY + dy))
                    {
                        spotX = cellX + dx;
                        spotY = cellY + dy;
                        found = true;
                        skip--;
                    }
                }
            }
        }

        FixVector2 position = found ? NavGrid.CellCenter(spotX, spotY) : new FixVector2(_x[unit], _y[unit]);
        int spawned = SpawnUnit(_owner[unit], type.TypeId, position, type.SpeedPerSecond, type.Stats);
        OnAircraftMade(spawned, unit);
        OnHerdBorn(spawned, unit);
        OnShipLaunched(spawned, unit);
        ApplyInnovation(spawned);
        TakeDefaultStance(spawned);
        if (type.CarryCapacity > 0)
        {
            MakeGatherer(spawned, type.CarryCapacity, type.TicksPerResource);
        }

        if (_hasRally[unit])
        {
            int node = type.CarryCapacity > 0 ? FindNodeAt(_rally[unit]) : -1;
            if (node >= 0)
            {
                // A rally point set on a resource puts new gatherers to work on it; when that
                // one is used up they take the nearest of its kind.
                _gatherNode[spawned] = node;
                _walkTried[spawned] = false;
                _gatherPhase[spawned] = GatherWalkToNode;
            }
            else
            {
                RunMove(new PlayerCommand(Tick, _owner[unit], CommandType.Move, new[] { spawned }, _rally[unit]));
                GuardWhereStopped(spawned);
            }
        }
    }

    /// <summary>The resource node a point lies on (within its reach, used up or not), nearest first; -1 when none.</summary>
    private int FindNodeAt(FixVector2 point)
    {
        int found = -1;
        Fix64 best = Fix64.Zero;
        for (int node = 0; node < _nodeKind.Count; node++)
        {
            Fix64 dx = DeltaX(point.X, _nodeX[node]);
            Fix64 dy = DeltaY(point.Y, _nodeY[node]);
            Fix64 squared = (dx * dx) + (dy * dy);
            Fix64 reach = _nodeReach[node] + Fix64.One;
            if (squared <= reach * reach && (found < 0 || squared < best))
            {
                best = squared;
                found = node;
            }
        }

        return found;
    }

    /// <summary>One tick of a gathering job: walk to the node, work it, carry the load home, repeat.</summary>
    private void Gather(int unit)
    {
        switch (_gatherPhase[unit])
        {
            case GatherWalkToNode:
            {
                int node = _gatherNode[unit];
                if (!MayWork(unit, node))
                {
                    node = FindNodeLike(unit, node);
                    if (node < 0)
                    {
                        // Nothing left nearby: hand in what is carried, then stop.
                        _gatherPhase[unit] = _carryAmount[unit] > 0 ? GatherWalkToDrop : GatherIdle;
                        _walkTried[unit] = false;
                        return;
                    }

                    NoteSiteJoined(unit, node);
                    _gatherNode[unit] = node;
                    _walkTried[unit] = false;
                    _waypoints[unit].Clear();
                    _waypointIndex[unit] = 0;
                }

                if (_nodeLimit[node] > 0)
                {
                    _nodeClaim[node] = unit;
                }

                if (WalkToWorkSpot(unit, node))
                {
                    _carryKind[unit] = _nodeKind[node];
                    _gatherProgress[unit] = 0;
                    _gatherPhase[unit] = GatherHarvest;
                }

                break;
            }

            case GatherHarvest:
            {
                int node = _gatherNode[unit];
                if (_nodeAmount[node] > 0 && _plotBuildLeft.TryGetValue(node, out int plotLeft))
                {
                    // An unbuilt farm plot is laid out first; nothing grows on it until then.
                    _facingX[unit] = DeltaX(_x[unit], _nodeX[node]);
                    _facingY[unit] = DeltaY(_y[unit], _nodeY[node]);
                    if (plotLeft <= 1)
                    {
                        _plotBuildLeft.Remove(node);
                    }
                    else
                    {
                        _plotBuildLeft[node] = plotLeft - 1;
                    }
                }
                else if (_nodeAmount[node] > 0 && _carryAmount[unit] < _carryCapacity[unit])
                {
                    _facingX[unit] = DeltaX(_x[unit], _nodeX[node]);
                    _facingY[unit] = DeltaY(_y[unit], _nodeY[node]);
                    // Progress counts hundredths of a millisecond of work; one unit needs the
                    // type's work time for this resource (English citizens: 2.7 s a unit of wood)
                    // times the variant's factor (Empire Builder 2.5 for wood).
                    _gatherProgress[unit] += MillisecondsPerTick * (100 + GatherBonus(_owner[unit], node));
                    int needed = GetWorkMilliseconds(unit, node) * VariantWorkPercent((ResourceKind)_nodeKind[node]);
                    if (_gatherProgress[unit] >= needed)
                    {
                        _gatherProgress[unit] -= needed;
                        UseUpNode(node, 1);
                        _carryAmount[unit]++;
                    }
                }
                else
                {
                    _walkTried[unit] = false;
                    _gatherPhase[unit] = _carryAmount[unit] > 0 ? GatherWalkToDrop : GatherWalkToNode;
                }

                break;
            }

            case GatherWalkToDrop:
            {
                int site = _dropAt[unit] >= 0 && IsOpenDropSite(_dropAt[unit], unit) ? _dropAt[unit] : FindDropSite(unit);
                if (site < 0)
                {
                    _gatherPhase[unit] = GatherIdle;
                    return;
                }

                if (WalkToDropSite(unit, site))
                {
                    int owner = _owner[unit];
                    while (_stockpiles.Count <= owner)
                    {
                        _stockpiles.Add(new int[ResourceKindCount]);
                    }

                    _stockpiles[owner][_carryKind[unit]] += _carryAmount[unit];
                    NoteGathered(owner, _carryKind[unit], _carryAmount[unit]);
                    _carryAmount[unit] = 0;
                    _walkTried[unit] = false;
                    // Sent here only to drop off: wait beside the building afterwards.
                    _gatherPhase[unit] = _dropAt[unit] >= 0 ? GatherIdle : GatherWalkToNode;
                    _dropAt[unit] = -1;
                }

                break;
            }
        }
    }

    // Eight places around a resource, in thousandths, so that workers stand apart instead of
    // all stopping at the first spot within reach.
    private static readonly (int X, int Y)[] WorkSpotDirections =
    {
        (1000, 0), (-707, 707), (0, -1000), (707, 707), (-1000, 0), (707, -707), (0, 1000), (-707, -707),
    };

    /// <summary>
    /// Brings a gatherer to its own place beside a resource: one of eight spots around it, picked
    /// by the unit's number, three quarters of the reach out (a third on a farm plot, where the
    /// farmer works among the crops). When that spot cannot be stood on,
    /// the unit stops as soon as it is within reach instead. Returns true once it is in place.
    /// </summary>
    private bool WalkToWorkSpot(int unit, int node) =>
        WalkToSpotAround(unit, _nodeX[node], _nodeY[node], _nodeReach[node], _nodeReach[node] * (_nodeHome[node] >= 0 ? Fix64.FromRatio(1, 3) : Fix64.FromRatio(3, 4)));

    /// <summary>
    /// Brings a unit to its own place around a point: one of eight spots, picked by the unit's
    /// number, <paramref name="distance"/> out. When that spot cannot be stood on, the unit stops
    /// as soon as it is within <paramref name="reach"/> instead. Returns true once it is in place.
    /// </summary>
    private bool WalkToSpotAround(int unit, Fix64 x, Fix64 y, Fix64 reach, Fix64 distance)
    {
        (int dx, int dy) = WorkSpotDirections[unit % WorkSpotDirections.Length];
        Fix64 spotX = x + (distance * Fix64.FromRatio(dx, 1000));
        Fix64 spotY = y + (distance * Fix64.FromRatio(dy, 1000));
        int cellX = Grid.WrapX(spotX.FloorToInt());
        int cellY = Grid.WrapY(spotY.FloorToInt());
        FixVector2 centre = NavGrid.CellCenter(cellX, cellY);
        NavGrid grid = GridOf(unit);
        bool spotUsable = grid.IsWalkable(cellX, cellY)
            && new FixVector2(DeltaX(x, centre.X), DeltaY(y, centre.Y)).Length <= reach
            && grid.GetRegion(cellX, cellY) == grid.GetRegion(_x[unit].FloorToInt(), _y[unit].FloorToInt());
        if (!spotUsable)
        {
            return WalkWithin(unit, x, y, reach);
        }

        if (_x[unit].FloorToInt() == cellX && _y[unit].FloorToInt() == cellY && !IsMoving(unit))
        {
            return true;
        }

        if (IsMoving(unit))
        {
            return false;
        }

        if (_walkTried[unit])
        {
            // The walk ended somewhere else: good enough when the point is within reach.
            if (new FixVector2(DeltaX(_x[unit], x), DeltaY(_y[unit], y)).Length <= reach)
            {
                return true;
            }

            _gatherPhase[unit] = GatherIdle;
            return false;
        }

        if (!TryPathTo(unit, cellX, cellY))
        {
            _gatherPhase[unit] = GatherIdle;
            return false;
        }

        _walkTried[unit] = true;
        return false;
    }

    /// <summary>
    /// Brings a unit within reach of a point. Returns true once it is there. When the walk ends
    /// out of reach, or there is no way, the unit's job is cancelled.
    /// </summary>
    private bool WalkWithin(int unit, Fix64 x, Fix64 y, Fix64 reach)
    {
        if (new FixVector2(DeltaX(_x[unit], x), DeltaY(_y[unit], y)).Length <= reach)
        {
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            return true;
        }

        if (IsMoving(unit))
        {
            return false;
        }

        if (_walkTried[unit] || !TryPathTo(unit, x.FloorToInt(), y.FloorToInt()))
        {
            _gatherPhase[unit] = GatherIdle;
            return false;
        }

        _walkTried[unit] = true;
        return false;
    }

    /// <summary>
    /// Brings a carrier to a drop-off. At a building it must come right up to the wall, as a
    /// builder does (Devin: workers dropped off from too far away); a drop-off with no building
    /// (or a dock, where boats moor off the shore) keeps its reach round the middle.
    /// </summary>
    private bool WalkToDropSite(int unit, int site)
    {
        int building = _siteBuilding[site];
        if (building >= 0 && _alive[building] && HoldsGround(building) && !_heldWaterCells.ContainsKey(building))
        {
            return WalkToBuildSite(unit, building);
        }

        return WalkWithin(unit, _siteX[site], _siteY[site], _siteReach[site]);
    }

    /// <summary>The nearest node with something left of the same kind, close to an exhausted node; -1 when none.</summary>
    private int FindNodeLike(int unit, int exhausted)
    {
        Fix64 best = NodeSearchRange * NodeSearchRange;
        int found = -1;
        for (int node = 0; node < _nodeKind.Count; node++)
        {
            if (_nodeAmount[node] <= 0 || _nodeKind[node] != _nodeKind[exhausted]
                || (_nodeLimit[node] > 0) != (_nodeLimit[exhausted] > 0) || !MayWork(unit, node) || !SiteHasRoom(node, unit))
            {
                continue;
            }

            Fix64 dx = DeltaX(_nodeX[exhausted], _nodeX[node]);
            Fix64 dy = DeltaY(_nodeY[exhausted], _nodeY[node]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared < best)
            {
                best = squared;
                found = node;
            }
        }

        return found;
    }

    /// <summary>The nearest drop-off of the unit's owner; -1 when the player has none.</summary>
    /// <summary>True when a drop-off site belongs to the unit's owner, takes what it carries and still stands.</summary>
    private bool IsOpenDropSite(int site, int unit) =>
        _siteOwner[site] == _owner[unit]
        && _siteWater[site] == IsShip(unit)
        && (_siteKind[site] < 0 || _siteKind[site] == _carryKind[unit])
        && (_siteBuilding[site] < 0 || (_alive[_siteBuilding[site]] && _buildLeft[_siteBuilding[site]] == 0));

    /// <summary>Sends units that carry something to a drop-off building of their own to leave it there.</summary>
    private void OrderDropOff(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || _carryAmount[unit] <= 0)
            {
                continue;
            }

            if (IsShip(unit))
            {
                OpenDocks(_owner[unit]);
            }

            for (int site = 0; site < _siteOwner.Count; site++)
            {
                if (_siteBuilding[site] == command.TargetUnitId && IsOpenDropSite(site, unit))
                {
                    _buildJob[unit] = -1;
                    _target[unit] = -1;
                    _waypoints[unit].Clear();
                    _waypointIndex[unit] = 0;
                    _walkTried[unit] = false;
                    _dropAt[unit] = site;
                    _gatherPhase[unit] = GatherWalkToDrop;
                    break;
                }
            }
        }
    }

    /// <summary>True when a unit carries something and the building is one of its owner's drop-off places for it.</summary>
    public bool CanDropOffAt(int unit, int building)
    {
        if (!IsAlive(unit) || _carryAmount[unit] <= 0)
        {
            return false;
        }

        for (int site = 0; site < _siteOwner.Count; site++)
        {
            if (_siteBuilding[site] == building && IsOpenDropSite(site, unit))
            {
                return true;
            }
        }

        return false;
    }

    private int FindDropSite(int unit)
    {
        if (IsShip(unit))
        {
            OpenDocks(_owner[unit]);
        }

        Fix64 best = Fix64.Zero;
        int found = -1;
        for (int site = 0; site < _siteOwner.Count; site++)
        {
            if (_siteOwner[site] != _owner[unit]
                || _siteWater[site] != IsShip(unit)
                || (_siteKind[site] >= 0 && _siteKind[site] != _carryKind[unit])
                || (_siteBuilding[site] >= 0 && !_alive[_siteBuilding[site]]))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[unit], _siteX[site]);
            Fix64 dy = DeltaY(_y[unit], _siteY[site]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (found < 0 || squared < best)
            {
                best = squared;
                found = site;
            }
        }

        return found;
    }

    /// <summary>
    /// Works out at once the ways of a big group told to attack one target, with one measuring
    /// back from it (as a big move order does). Each unit would otherwise search its own way in
    /// its first chasing step, all in the same tick. Units that cannot walk there, fly, or look
    /// for ground to fight from are left to that first step.
    /// </summary>
    private void PlanAttackRoutes(List<int> attackers, int target)
    {
        var walkers = new List<int>();
        foreach (int unit in attackers)
        {
            if (_speedPerTick[unit] > Fix64.Zero && !IsFlying(unit) && !IsAircraft(unit) && !IsBombarding(unit) && !ShunsSomeGround(unit))
            {
                walkers.Add(unit);
            }
        }

        if (walkers.Count < GuidedGroup)
        {
            return;
        }

        var group = new GroupRoutes(GroupStarts(walkers));
        int cellX = _x[target].FloorToInt();
        int cellY = _y[target].FloorToInt();
        foreach (int unit in walkers)
        {
            if (TryPathTo(unit, cellX, cellY, group))
            {
                // Chasing goes on from this way, searching again at the unit's own time.
                _repathLeft[unit] = ChaseRepathWait(unit);
            }
        }

        group.Release();
    }

    /// <summary>
    /// Sends a unit toward a cell, or the nearest open cell beside it. False when there is no way.
    /// A unit of a big group sent there together (<paramref name="group"/>) goes by the group's guide.
    /// </summary>
    private bool TryPathTo(int unit, int cellX, int cellY, GroupRoutes? group = null)
    {
        if (IsFlying(unit))
        {
            FlyStraightTo(unit, NavGrid.CellCenter(cellX, cellY).X, NavGrid.CellCenter(cellX, cellY).Y);
            return true;
        }

        if (!TryMoveStart(unit, out NavGrid grid, out int passMask, out int startX, out int startY, out bool offGround))
        {
            return false;
        }

        int region = grid.GetRegion(startX, startY, passMask);
        if (!grid.TryFindNearestInRegion(cellX, cellY, region, passMask, out int goalX, out int goalY, TargetSearchRadius))
        {
            return false;
        }

        // A unit already on its way to that cell keeps it while nothing new stands on the rest of
        // it. Chasers search again every half second, and after a still target (a building)
        // across a big map each search found the same way again: 112 soldiers on a 240-cell map
        // spent 4-5 ms on it in every tick of their walk.
        List<FixVector2> current = _waypoints[unit];
        if (group is null && !offGround && _waypointIndex[unit] < current.Count
            && current[^1] == NavGrid.CellCenter(goalX, goalY)
            && grid.IsWayOpen(_x[unit].FloorToInt(), _y[unit].FloorToInt(), current, _waypointIndex[unit], passMask))
        {
            return true;
        }

        NavGrid.RouteGuide? guide = group?.GuideFor((region * 8) + GroundIndex(grid), grid, passMask, goalX, goalY);
        List<(int X, int Y)>? path = guide is not null
            ? guide.FindPath(startX, startY, goalX, goalY)
            : grid.FindPath(startX, startY, goalX, goalY, passMask);
        if (path is null)
        {
            return false;
        }

        grid.Smooth(startX, startY, path, passMask);

        // Made at its full size (grown a step at a time, it was a sixteenth of all garbage).
        var waypoints = new List<FixVector2>(path.Count + 1);
        if (offGround)
        {
            waypoints.Add(NavGrid.CellCenter(startX, startY));
        }

        foreach ((int x, int y) in path)
        {
            waypoints.Add(NavGrid.CellCenter(x, y));
        }

        _waypoints[unit] = waypoints;
        _waypointIndex[unit] = 0;
        return true;
    }

    private void MoveUnit(int unit)
    {
        if (_landedAt.ContainsKey(unit) || _rolling.ContainsKey(unit))
        {
            // In a hangar, or on a runway where the airport moves it.
            return;
        }

        if (IsPlane(unit))
        {
            FlyPlane(unit);
            return;
        }

        List<FixVector2> waypoints = _waypoints[unit];
        if (_waypointIndex[unit] >= waypoints.Count)
        {
            return;
        }

        // Slopes slow a unit down; the ground under it at the start of the tick decides by how much.
        int groundSpeed = IsFlying(unit) || _missileTargets.ContainsKey(unit) || IgnoresSlope(unit) ? NavGrid.FullSpeed : (IsSwimmer(unit) ? Grid : GridOf(unit)).GetSpeedPermille(_x[unit].FloorToInt(), _y[unit].FloorToInt());
        Fix64 remaining = SwimStep(unit, StepOf(unit) * Fix64.FromRatio(groundSpeed, NavGrid.FullSpeed));
        if (!IsFlying(unit) && !_missileTargets.ContainsKey(unit))
        {
            FixVector2 next = waypoints[_waypointIndex[unit]];
            var toward = new FixVector2(DeltaX(_x[unit], next.X), DeltaY(_y[unit], next.Y));
            if (TurnHullFirst(unit, toward))
            {
                // A vehicle swings round to its path before it drives.
                return;
            }

            remaining = PaceStep(unit, remaining);
        }
        else if (_missileTargets.ContainsKey(unit))
        {
            // A V-1 or V-2 leaves the base at rest and speeds up by its table acceleration
            // (0x5c0b6d: v = min(top, v + accel x dt)).
            remaining = PaceStep(unit, remaining);
        }
        while (remaining > Fix64.Zero && _waypointIndex[unit] < waypoints.Count)
        {
            FixVector2 target = waypoints[_waypointIndex[unit]];
            var delta = new FixVector2(DeltaX(_x[unit], target.X), DeltaY(_y[unit], target.Y));
            Fix64 distance = delta.Length;
            if (distance > Fix64.Zero)
            {
                _facingX[unit] = delta.X;
                _facingY[unit] = delta.Y;
            }

            if (distance <= remaining)
            {
                _x[unit] = target.X;
                _y[unit] = target.Y;
                remaining -= distance;
                _waypointIndex[unit]++;
            }
            else
            {
                Fix64 share = remaining / distance;
                _x[unit] += delta.X * share;
                _y[unit] += delta.Y * share;
                WrapUnit(unit);
                remaining = Fix64.Zero;
            }
        }

        if (_waypointIndex[unit] >= waypoints.Count && waypoints.Count > 0)
        {
            waypoints.Clear();
            _waypointIndex[unit] = 0;
        }
    }
}
