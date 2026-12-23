namespace OpenEDMW.Sim;

/// <summary>
/// Classified projects and the passing states they cause: storms, rage, panic and the like.
/// Durations, radii and strengths not given by the game's tables are guesses, named below.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How long most passing effects last, in ticks (30 s).</summary>
    public const int EffectTicks = 30 * TicksPerSecond;

    private const int LongEffectTicks = 60 * TicksPerSecond;

    /// <summary>How long Army Recon and City Reconnaissance show the enemy (from the game's tables).</summary>
    public const int ReconTicks = 120 * TicksPerSecond;

    private const int HeroismTicks = 45 * TicksPerSecond;
    private const int RebellionPercent = 30;
    private static readonly Fix64 KiHapRadius = Fix64.FromInt(6);
    private static readonly Fix64 FireworksRadius = Fix64.FromInt(10);
    private const int ShortEffectTicks = 10 * TicksPerSecond;
    private const int MercenaryCount = 5;
    private static readonly Fix64 AreaRadius = Fix64.FromInt(5);
    private static readonly Fix64 LightningRadius = Fix64.FromRatio(5, 2);
    private static readonly Fix64 StormRadius = Fix64.FromInt(4);
    private const int StormDamagePerSecond = 6;

    /// <summary>How far a Monsoon's rain reaches, and how far from the citizen it can be called (both from the game's tables).</summary>
    public static readonly Fix64 MonsoonRadius = Fix64.FromInt(6);

    private static readonly Fix64 MonsoonCastRange = Fix64.FromInt(6);

    private readonly SortedDictionary<int, int> _vulnerableUntil = new();
    private readonly SortedDictionary<int, int> _rageUntil = new();
    private readonly SortedDictionary<int, int> _panicUntil = new();
    private readonly SortedDictionary<int, int> _confusedUntil = new();
    private readonly SortedDictionary<int, int> _toughUntil = new();
    private readonly SortedDictionary<int, int> _embargoUntil = new();
    private readonly SortedDictionary<int, int> _nightUntil = new();
    private readonly SortedDictionary<int, int> _nodeBlockedUntil = new();
    private readonly SortedSet<int> _ballistics = new();
    private readonly SortedDictionary<int, int> _buildingBonus = new();
    private readonly SortedDictionary<int, int> _halfPriceEpoch = new();
    private readonly List<Storm> _storms = new();
    private readonly List<int> _prospected = new();
    private readonly List<int> _planted = new();
    private readonly List<FogLight> _fogLights = new();
    private readonly SortedDictionary<int, int> _unitSpyUntil = new();
    private readonly SortedDictionary<int, int> _buildingSpyUntil = new();
    private readonly SortedDictionary<int, int> _heroUntil = new();
    private int _treeAmount = 200;
    private Fix64 _treeReach = Fix64.FromRatio(8, 5);

    /// <summary>How far a Minister's Report lifts the fog, in tiles. My guess; the game gives no number.</summary>
    private static readonly Fix64 InfiltrationRadius = Fix64.FromInt(7);

    /// <summary>How far a New Forest spreads, in tiles. My guess.</summary>
    private const int ForestRadius = 3;

    /// <summary>A place where the fog stays lifted for a player for good.</summary>
    private readonly record struct FogLight(int Player, FixVector2 Centre, Fix64 Radius, int Until = int.MaxValue);
    private int _prospectAmount = 1500;
    private Fix64 _prospectReach = Fix64.FromInt(2);

    /// <summary>A storm raised by a project.</summary>
    /// <param name="Owner">The player who raised it; it spares their units.</param>
    /// <param name="Centre">Where it rages.</param>
    /// <param name="Until">The tick it ends.</param>
    /// <param name="Naval">True when it hurts only units on water.</param>
    /// <param name="Rain">True for China's Monsoon: it slows what is under it and hurts only aircraft.</param>
    /// <param name="Reach">How far it reaches; 0 for the usual (<see cref="MonsoonRadius"/> for rain).</param>
    public readonly record struct Storm(int Owner, FixVector2 Centre, int Until, bool Naval, bool Rain = false, Fix64 Reach = default)
    {
        /// <summary>How far from its centre the storm reaches.</summary>
        public Fix64 Radius => Reach > Fix64.Zero ? Reach : Rain ? MonsoonRadius : StormRadius;
    }

    /// <summary>A project that was carried out, for the view to show and sound.</summary>
    /// <param name="Player">Who used it.</param>
    /// <param name="Kind">What it did.</param>
    /// <param name="At">Where it was aimed (zero when it needs no place).</param>
    /// <param name="Tick">When.</param>
    /// <param name="Research">The research the player bought it as (its button and name); -1 when not known.</param>
    public readonly record struct ProjectUse(int Player, ProjectKind Kind, FixVector2 At, int Tick, int Research = -1);

    private readonly List<ProjectUse> _projectsUsed = new();

    /// <summary>Every project carried out so far, in order.</summary>
    public IReadOnlyList<ProjectUse> ProjectsUsed => _projectsUsed;

    /// <summary>The storms raging now.</summary>
    public IReadOnlyList<Storm> Storms => _storms;

    /// <summary>Gold mines that projects have made, by node, in the order they appeared.</summary>
    public IReadOnlyList<int> ProspectedMines => _prospected;

    /// <summary>Trees that projects have planted, by node, in the order they grew.</summary>
    public IReadOnlyList<int> PlantedTrees => _planted;

    /// <summary>How much wood a tree planted by a project holds, and how close its woodcutters stand.</summary>
    public void DefineForest(int amount, Fix64 reach)
    {
        _treeAmount = Math.Max(1, amount);
        _treeReach = Fix64.Max(MeleeReach, reach);
    }

    /// <summary>True while a unit takes half damage (Heroism: the original's Fanaticism, dbcalamity rows 34/82).</summary>
    public bool IsHeroic(int unitId) => Until(_heroUntil, unitId) > Tick;

    /// <summary>True while a player sees every enemy unit through the fog.</summary>
    public bool IsSpyingOnUnits(int player) => Until(_unitSpyUntil, player) > Tick;

    /// <summary>True while a player sees every enemy building through the fog.</summary>
    public bool IsSpyingOnBuildings(int player) => Until(_buildingSpyUntil, player) > Tick;

    /// <summary>How much a gold mine found by a project holds, and how close its miners stand.</summary>
    public void DefineProspecting(int amount, Fix64 reach)
    {
        _prospectAmount = Math.Max(1, amount);
        _prospectReach = Fix64.Max(MeleeReach, reach);
    }

    /// <summary>Lets a player's shots hit moving targets.</summary>
    public void GrantBallistics(int player) => _ballistics.Add(player);

    /// <summary>True when a player's shots hit moving targets.</summary>
    public bool HasBallistics(int player) => _ballistics.Contains(player) || HasPower(player, CivPowers.Ballistics);

    /// <summary>True while a unit hits twice as hard.</summary>
    public bool IsRaging(int unitId) => Until(_rageUntil, unitId) > Tick;

    /// <summary>True while a unit is too frightened to fight.</summary>
    public bool IsPanicked(int unitId) => Until(_panicUntil, unitId) > Tick;

    /// <summary>True while a unit attacks friend and foe alike.</summary>
    public bool IsConfused(int unitId) => Until(_confusedUntil, unitId) > Tick;

    /// <summary>True while a unit takes more damage.</summary>
    public bool IsVulnerable(int unitId) => Until(_vulnerableUntil, unitId) > Tick;

    /// <summary>True while a unit takes less damage.</summary>
    public bool IsTough(int unitId) => Until(_toughUntil, unitId) > Tick;

    /// <summary>True while a player can train nothing.</summary>
    public bool IsEmbargoed(int player) => Until(_embargoUntil, player) > Tick;

    /// <summary>True while a player sees half as far.</summary>
    public bool IsInDarkness(int player) => Until(_nightUntil, player) > Tick;

    /// <summary>True while a resource cannot be worked.</summary>
    public bool IsNodeBlocked(int nodeId) => Until(_nodeBlockedUntil, nodeId) > Tick;

    /// <summary>The extra building hit points of a player, in percent.</summary>
    public int GetBuildingBonus(int player) => _buildingBonus.TryGetValue(player, out int bonus) ? bonus : 0;

    private static int Until(SortedDictionary<int, int> table, int key) => table.TryGetValue(key, out int until) ? until : 0;

    /// <summary>A unit makes others take more or less damage, or less, while a project or power is on it.</summary>
    private int DamageTaken(int unit, int amount)
    {
        // In the exe's order (FUN_006f4043): the strongest morale zone first (FUN_0078aee7),
        // then FUN_006b8e64 on what is left: Encouragement takes floor(x * 0.1 + 0.5) off and
        // Battlecry adds floor(x * 0.6 + 0.5), both of the same blow, and Fanaticism halves the
        // result (floor(x * 0.5 + 0.5), 0.5 from dbcivpowers row 68 "Fanaticism" +0x24).
        int blow = MoraleDamageTaken(unit, amount);
        int taken = AbilityDamageTaken(unit, blow);
        if (IsVulnerable(unit))
        {
            taken += ((blow * 6) + 5) / 10;
        }

        if (IsHeroic(unit))
        {
            taken = (taken + 1) / 2;
        }

        if (IsTough(unit))
        {
            taken /= 2;
        }

        return taken;
    }

    /// <summary>A unit's blow, doubled while it rages.</summary>
    private int AttackOf(int unit) => SpecialAttack(unit, AbilityAttack(unit, IsRaging(unit) ? _attackDamage[unit] * 2 : _attackDamage[unit]));

    /// <summary>A unit's step this tick, a little shorter while it rages.</summary>
    private Fix64 StepOf(int unit) => GroupPace(unit, HerdStep(unit, PowerStep(unit, IsRaging(unit) ? _speedPerTick[unit] * Fix64.FromRatio(3, 4) : _speedPerTick[unit])));

    private void UseProject(PlayerCommand command)
    {
        int player = command.PlayerId;
        int researchId = command.TargetUnitId;
        if (GetInnovationsHeld(player, researchId) <= 0
            || !_researches.TryGetValue(researchId, out ResearchType? research)
            || research.Effect is not { Kind: ResearchEffectKind.Project } effect)
        {
            return;
        }

        int target = command.UnitIds.Count > 0 ? command.UnitIds[0] : -1;
        if (!RunProject(player, (ProjectKind)effect.Group, command.Target, target, effect))
        {
            return;
        }

        _innovationsHeld[(player, researchId)]--;
        _projectsUsed.Add(new ProjectUse(player, (ProjectKind)effect.Group, command.Target, Tick, researchId));
    }

    /// <summary>
    /// Carries out a project. False when it had nothing to work on, so that it stays stored.
    /// How long it lasts and how far it reaches come from the game's ability table where the
    /// project's entry has a row there (<paramref name="effect"/>), else from the numbers above.
    /// </summary>
    private bool RunProject(int player, ProjectKind kind, FixVector2 at, int target, ResearchEffect? effect = null)
    {
        int Lasting(int ours) => effect is { Ticks: > 0 } ? effect.Ticks : ours;
        Fix64 Reach(Fix64 ours) => effect is not null && effect.Radius > Fix64.Zero ? effect.Radius : ours;

        switch (kind)
        {
            case ProjectKind.HealAll:
                for (int unit = 0; unit < _alive.Count; unit++)
                {
                    if (_alive[unit] && _owner[unit] == player && !_buildingTypes.ContainsKey(_typeId[unit]))
                    {
                        _hitPoints[unit] = _maxHitPoints[unit];
                    }
                }

                return true;
            case ProjectKind.Mercenaries:
                return HireMercenaries(player);
            case ProjectKind.FinishQueues:
                FinishQueues(player);
                return true;
            case ProjectKind.Embargo:
                foreach (int enemy in Enemies(player))
                {
                    _embargoUntil[enemy] = Tick + Lasting(LongEffectTicks);
                }

                return true;
            case ProjectKind.NightOperations:
                foreach (int enemy in Enemies(player))
                {
                    _nightUntil[enemy] = Tick + Lasting(LongEffectTicks);
                }

                return true;
            case ProjectKind.BlackMarket:
            {
                var kinds = new[] { ResourceKind.Wood, ResourceKind.Stone, ResourceKind.Food, ResourceKind.Gold };
                long total = 0;
                foreach (ResourceKind resource in kinds)
                {
                    total += GetStockpile(player, resource);
                }

                AddToStockpile(player, ResourceKind.Wood, 0);
                int average = (int)(total / kinds.Length);
                foreach (ResourceKind resource in kinds)
                {
                    _stockpiles[player][(int)resource] = average;
                }

                return true;
            }

            case ProjectKind.CollapseMine:
            {
                int node = FindNodeAt(at);
                if (node < 0 || (ResourceKind)_nodeKind[node] is not (ResourceKind.Gold or ResourceKind.Stone or ResourceKind.Iron))
                {
                    return false;
                }

                _nodeBlockedUntil[node] = Tick + (LongEffectTicks * 3 / 2);
                return true;
            }

            case ProjectKind.SpecializedTools:
            {
                int node = FindNodeAt(at);
                if (node < 0 || _nodeHome[node] >= 0)
                {
                    return false;
                }

                _nodeAmount[node] += Math.Max(200, _nodeAmount[node] / 2);
                return true;
            }

            case ProjectKind.Rebellion:
                return Rebel(player, target);
            case ProjectKind.Plunder:
                return Plunder(player, target);
            case ProjectKind.Arson:
                return StartArson(player, target);
            case ProjectKind.SlashAndBurn:
            {
                int felled = 0;
                for (int node = 0; node < _nodeKind.Count; node++)
                {
                    if ((ResourceKind)_nodeKind[node] == ResourceKind.Wood && _nodeAmount[node] > 0 && _nodeHome[node] < 0
                        && new FixVector2(DeltaX(at.X, _nodeX[node]), DeltaY(at.Y, _nodeY[node])).Length <= StormRadius)
                    {
                        _nodeAmount[node] = 0;
                        OnNodeEmptied(node);
                        felled++;
                    }
                }

                return felled > 0;
            }

            case ProjectKind.Lightning:
                foreach (int other in UnitsNear(at, LightningRadius))
                {
                    if (_owner[other] != player && _owner[other] != NeutralPlayer)
                    {
                        Damage(other, _hitPoints[other]);
                    }
                }

                return true;
            case ProjectKind.KiHap:
                Mark(_vulnerableUntil, at, enemyOf: player, Lasting(EffectTicks), Reach(KiHapRadius));
                return true;
            case ProjectKind.Fireworks:
                foreach (int other in Mark(_confusedUntil, at, enemyOf: player, Lasting(ShortEffectTicks * 2), Reach(FireworksRadius)))
                {
                    _target[other] = -1;
                }

                return true;
            case ProjectKind.WarDrums:
                // The drums frighten the enemy for a moment and empty the Power of its casters.
                foreach (int other in Mark(_panicUntil, at, enemyOf: player, ShortEffectTicks, AreaRadius))
                {
                    DrainPower(other);
                }

                return true;
            case ProjectKind.Rage:
                foreach (int other in UnitsNear(at, AreaRadius))
                {
                    if (_owner[other] == player && !_buildingTypes.ContainsKey(_typeId[other]))
                    {
                        _rageUntil[other] = Tick + Lasting(LongEffectTicks);
                    }
                }

                return true;
            case ProjectKind.Typhoon:
            case ProjectKind.ChannelStorm:
                _storms.Add(new Storm(player, at, Tick + Lasting(EffectTicks), kind == ProjectKind.ChannelStorm, Reach: Reach(StormRadius)));
                return true;
            case ProjectKind.Prospecting:
            {
                int cellX = at.X.FloorToInt();
                int cellY = at.Y.FloorToInt();
                if (!Grid.IsWalkable(cellX, cellY))
                {
                    return false;
                }

                int node = AddResourceNode(ResourceKind.Gold, NavGrid.CellCenter(cellX, cellY), _prospectReach, _prospectAmount);
                _prospected.Add(node);
                BlockLand(new[] { (cellX, cellY) });
                return true;
            }

            case ProjectKind.Infiltration:
                _fogLights.Add(new FogLight(player, at, InfiltrationRadius));
                _fogTick = -1;
                return true;
            case ProjectKind.UnitEspionage:
                _unitSpyUntil[player] = Tick + Lasting(ReconTicks);
                return true;
            case ProjectKind.BuildingEspionage:
                _buildingSpyUntil[player] = Tick + Lasting(ReconTicks);
                return true;
            case ProjectKind.Resupply:
                for (int unit = 0; unit < _alive.Count; unit++)
                {
                    if (_alive[unit] && _owner[unit] == player)
                    {
                        _cooldownLeft[unit] = 0;
                        RestorePower(unit);
                        if (IsAircraft(unit))
                        {
                            _fuelLeft[unit] = FullTank(unit);
                        }
                    }
                }

                return true;
            case ProjectKind.Heroism:
            {
                bool any = false;
                foreach (int other in UnitsNear(at, AreaRadius))
                {
                    if (_owner[other] == player && !_buildingTypes.ContainsKey(_typeId[other]))
                    {
                        _heroUntil[other] = Tick + Lasting(HeroismTicks);
                        any = true;
                    }
                }

                return any;
            }

            case ProjectKind.NewForest:
                return PlantForest(at);
            case ProjectKind.Buddhism:
                _buddhismUntil[player] = Tick + Lasting(EffectTicks);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Grows trees on the open ground around a place, on every other tile like a chequer board so
    /// that woodcutters can still reach them all.
    /// </summary>
    private bool PlantForest(FixVector2 at)
    {
        int centreX = at.X.FloorToInt();
        int centreY = at.Y.FloorToInt();
        var cells = new List<(int X, int Y)>();
        for (int y = centreY - ForestRadius; y <= centreY + ForestRadius; y++)
        {
            for (int x = centreX - ForestRadius; x <= centreX + ForestRadius; x++)
            {
                int dx = x - centreX;
                int dy = y - centreY;
                if (((x + y) & 1) != 0 || (dx * dx) + (dy * dy) > ForestRadius * ForestRadius || !Grid.IsWalkable(x, y) || IsCellTaken(Grid.WrapX(x), Grid.WrapY(y)))
                {
                    continue;
                }

                cells.Add((Grid.WrapX(x), Grid.WrapY(y)));
            }
        }

        foreach ((int x, int y) in cells)
        {
            _planted.Add(AddResourceNode(ResourceKind.Wood, NavGrid.CellCenter(x, y), _treeReach, _treeAmount));
        }

        BlockLand(cells, trees: true);
        return cells.Count > 0;
    }

    /// <summary>True when a unit or building stands on a cell, so nothing may grow there.</summary>
    private bool IsCellTaken(int x, int y)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _x[unit].FloorToInt() == x && _y[unit].FloorToInt() == y)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Marks what a player's Minister's Reports lift, after the units have marked what they see.</summary>
    private void ShineFogLights()
    {
        Fix64 half = Fix64.FromRatio(1, 2);
        foreach (FogLight light in _fogLights)
        {
            if (light.Until <= Tick)
            {
                // A Secret Service report that has run out (StepPowers clears it away).
                continue;
            }

            if (!_fog.TryGetValue(light.Player, out byte[]? map))
            {
                map = new byte[Grid.Width * Grid.Height];
                _fog[light.Player] = map;
            }

            int reach = light.Radius.FloorToInt() + 1;
            int centreX = light.Centre.X.FloorToInt();
            int centreY = light.Centre.Y.FloorToInt();
            Fix64 squared = light.Radius * light.Radius;
            int firstY = Wraps ? centreY - reach : Math.Max(0, centreY - reach);
            int lastY = Wraps ? centreY + reach : Math.Min(Grid.Height - 1, centreY + reach);
            int firstX = Wraps ? centreX - reach : Math.Max(0, centreX - reach);
            int lastX = Wraps ? centreX + reach : Math.Min(Grid.Width - 1, centreX + reach);
            for (int y = firstY; y <= lastY; y++)
            {
                for (int x = firstX; x <= lastX; x++)
                {
                    Fix64 offsetX = Fix64.FromInt(x) + half - light.Centre.X;
                    Fix64 offsetY = Fix64.FromInt(y) + half - light.Centre.Y;
                    if ((offsetX * offsetX) + (offsetY * offsetY) <= squared)
                    {
                        map[(Grid.WrapY(y) * Grid.Width) + Grid.WrapX(x)] = FogVisible;
                    }
                }
            }
        }
    }

    /// <summary>The other players that have anything on the map.</summary>
    private List<int> Enemies(int player)
    {
        var enemies = new SortedSet<int>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] != player && _owner[unit] != NeutralPlayer)
            {
                enemies.Add(_owner[unit]);
            }
        }

        return new List<int>(enemies);
    }

    private List<int> UnitsNear(FixVector2 at, Fix64 radius)
    {
        var found = new List<int>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && IsWithin(at, radius, unit))
            {
                found.Add(unit);
            }
        }

        return found;
    }

    /// <summary>True when a unit's edge is within a distance of a place.</summary>
    private bool IsWithin(FixVector2 at, Fix64 radius, int unit)
    {
        // A unit more than a tile past the reach on either axis is out of it whatever the root
        // gives (the root is never short by more than a hair), so most are passed over unrooted.
        Fix64 reach = radius + _radius[unit];
        Fix64 offX = DeltaX(at.X, _x[unit]);
        Fix64 offY = DeltaY(at.Y, _y[unit]);
        Fix64 box = reach + Fix64.One;
        if (Fix64.Abs(offX) > box || Fix64.Abs(offY) > box)
        {
            return false;
        }

        return new FixVector2(offX, offY).Length <= reach;
    }

    /// <summary>Puts a passing state on the enemy units (not buildings) around a place; returns them.</summary>
    private List<int> Mark(SortedDictionary<int, int> table, FixVector2 at, int enemyOf, int ticks, Fix64 radius)
    {
        var marked = new List<int>();
        foreach (int unit in UnitsNear(at, radius))
        {
            if (_owner[unit] != enemyOf && _owner[unit] != NeutralPlayer && !_buildingTypes.ContainsKey(_typeId[unit]))
            {
                table[unit] = Tick + ticks;
                marked.Add(unit);
            }
        }

        return marked;
    }

    /// <summary>The player's finished building that trains citizens (the town centre), or -1.</summary>
    private int TownCentreOf(int player)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] != player || _buildLeft[unit] > 0)
            {
                continue;
            }

            foreach (UnitType type in _unitTypes.Values)
            {
                if (type.CarryCapacity > 0 && type.TrainedAtTypeId == _typeId[unit])
                {
                    return unit;
                }
            }
        }

        return -1;
    }

    private bool HireMercenaries(int player)
    {
        int centre = TownCentreOf(player);
        if (centre < 0)
        {
            return false;
        }

        // The dearest land soldier the player could train now: of its own nation (made in a
        // building its own citizens can put up, or its town centre) and of its present epoch.
        // No ships or aircraft, which could not stand beside the town centre anyway.
        SortedSet<int> ownMakers = OwnMakerTypes(player, centre);
        UnitType? best = null;
        int bestPrice = -1;
        foreach (UnitType type in _unitTypes.Values)
        {
            int price = type.Wood + type.Stone + type.Food + type.Gold;
            if (type.CarryCapacity == 0 && type.Stats.AttackDamage > 0 && IsTypeAvailable(player, type.TypeId) && price > bestPrice
                && ownMakers.Contains(type.TrainedAtTypeId) && !_shipTypes.Contains(type.TypeId) && !_aircraftFuel.ContainsKey(type.TypeId))
            {
                best = type;
                bestPrice = price;
            }
        }

        if (best is not { } soldier)
        {
            return false;
        }

        for (int i = 0; i < MercenaryCount; i++)
        {
            int spawned = SpawnBeside(centre, soldier);
            ApplyInnovation(spawned);
        }

        return true;
    }

    /// <summary>
    /// The building types a player's own people make units in: its town centre's type and every
    /// building type its citizens may put up.
    /// </summary>
    private SortedSet<int> OwnMakerTypes(int player, int centre)
    {
        var citizens = new SortedSet<int>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _carryCapacity[unit] > 0 && !_shipTypes.Contains(_typeId[unit]))
            {
                citizens.Add(_typeId[unit]);
            }
        }

        foreach (UnitType type in _unitTypes.Values)
        {
            if (type.CarryCapacity > 0 && type.TrainedAtTypeId == _typeId[centre] && !_shipTypes.Contains(type.TypeId))
            {
                citizens.Add(type.TypeId);
            }
        }

        var makers = new SortedSet<int> { _typeId[centre] };
        foreach (BuildingType building in _buildingTypes.Values)
        {
            foreach (int citizen in citizens)
            {
                if (MayBuild(citizen, building))
                {
                    makers.Add(building.TypeId);
                    break;
                }
            }
        }

        return makers;
    }

    /// <summary>Puts a new unit of a type on an open cell beside a building.</summary>
    private int SpawnBeside(int building, UnitType type)
    {
        int cellX = _x[building].FloorToInt();
        int cellY = _y[building].FloorToInt();
        int skip = _trainedCount[building]++ % 8;
        for (int radius = 1; radius <= TargetSearchRadius; radius++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if ((Math.Abs(dx) != radius && Math.Abs(dy) != radius) || !Grid.IsWalkable(cellX + dx, cellY + dy) || skip-- > 0)
                    {
                        continue;
                    }

                    int spawned = SpawnUnit(_owner[building], type.TypeId, NavGrid.CellCenter(cellX + dx, cellY + dy), type.SpeedPerSecond, type.Stats);
                    if (type.CarryCapacity > 0)
                    {
                        MakeGatherer(spawned, type.CarryCapacity, type.TicksPerResource);
                    }

                    return spawned;
                }
            }
        }

        return SpawnUnit(_owner[building], type.TypeId, new FixVector2(_x[building], _y[building]), type.SpeedPerSecond, type.Stats);
    }

    private void FinishQueues(int player)
    {
        for (int building = 0; building < _alive.Count; building++)
        {
            if (!_alive[building] || _owner[building] != player)
            {
                continue;
            }

            List<int> queue = _trainQueue[building];
            while (queue.Count > 0 && queue[0] > 0 && _unitTypes.TryGetValue(queue[0], out UnitType type))
            {
                queue.RemoveAt(0);
                _trainProgress[building] = 0;
                int spawned = SpawnBeside(building, type);
                ApplyInnovation(spawned);
                TakeDefaultStance(spawned);
            }
        }
    }

    /// <summary>A quarter (at least one) of the target owner's units of the target's type join the player, the target first.</summary>
    private bool Rebel(int player, int target)
    {
        if (!IsAlive(target) || _owner[target] == player || _owner[target] == NeutralPlayer || _buildingTypes.ContainsKey(_typeId[target]))
        {
            return false;
        }

        int owner = _owner[target];
        var same = new List<int> { target };
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (unit != target && _alive[unit] && _owner[unit] == owner && _typeId[unit] == _typeId[target])
            {
                same.Add(unit);
            }
        }

        int count = Math.Max(1, ((same.Count * RebellionPercent) + 50) / 100);
        for (int i = 0; i < count; i++)
        {
            int unit = same[i];
            _owner[unit] = player;
            _target[unit] = -1;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            _gatherPhase[unit] = GatherIdle;
            _carryAmount[unit] = 0;
            NoteConversion(player);
        }

        // Nobody keeps fighting the units that just changed sides by mistake of old orders.
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_target[unit] >= 0 && _owner[_target[unit]] == _owner[unit])
            {
                _target[unit] = -1;
            }
        }

        return true;
    }

    private bool Plunder(int player, int target)
    {
        if (!IsAlive(target) || _owner[target] == player || GetInnovation(_owner[target], _typeId[target]) is not { } kind)
        {
            return false;
        }

        foreach (ResearchType research in _researches.Values)
        {
            if (research.Effect is { Kind: ResearchEffectKind.Innovation } effect && effect.Group == (int)kind)
            {
                _innovationsHeld[(player, research.Id)] = GetInnovationsHeld(player, research.Id) + 1;
                return true;
            }
        }

        return false;
    }

    /// <summary>One tick of the storms: once a second each hurts the units of other players under it.</summary>
    private void StepStorms()
    {
        if (_storms.Count == 0)
        {
            return;
        }

        _storms.RemoveAll(storm => storm.Until <= Tick);
        if (Tick % TicksPerSecond != 0)
        {
            return;
        }

        foreach (Storm storm in _storms)
        {
            if (storm.Rain)
            {
                foreach (int unit in UnitsNear(storm.Centre, storm.Radius))
                {
                    if (_owner[unit] != storm.Owner && _owner[unit] != NeutralPlayer && IsAircraft(unit) && !_landedAt.ContainsKey(unit))
                    {
                        Damage(unit, StormDamagePerSecond);
                    }
                }

                continue;
            }

            foreach (int unit in UnitsNear(storm.Centre, storm.Radius))
            {
                bool onWater = !Grid.IsWalkable(_x[unit].FloorToInt(), _y[unit].FloorToInt()) && _speedPerTick[unit] > Fix64.Zero;
                if (_owner[unit] != storm.Owner && _owner[unit] != NeutralPlayer && !_buildingTypes.ContainsKey(_typeId[unit]) && onWater == storm.Naval)
                {
                    Damage(unit, StormDamagePerSecond);
                }
            }
        }
    }

    private void MixProjectState(Action<long> mix)
    {
        foreach (SortedDictionary<int, int> table in new[] { _vulnerableUntil, _rageUntil, _panicUntil, _confusedUntil, _toughUntil, _embargoUntil, _nightUntil, _nodeBlockedUntil, _buildingBonus, _halfPriceEpoch, _unitSpyUntil, _buildingSpyUntil, _heroUntil })
        {
            mix(table.Count);
            foreach ((int key, int value) in table)
            {
                mix(key);
                mix(value);
            }
        }

        mix(_ballistics.Count);
        foreach (int player in _ballistics)
        {
            mix(player);
        }

        mix(_storms.Count);
        foreach (Storm storm in _storms)
        {
            mix(storm.Owner);
            mix(storm.Centre.X.Raw);
            mix(storm.Centre.Y.Raw);
            mix(storm.Until);
            mix(storm.Naval ? 1 : 0);
            mix(storm.Rain ? 1 : 0);
            mix(storm.Reach.Raw);
        }

        mix(_prospected.Count);
        foreach (int node in _prospected)
        {
            mix(node);
        }

        mix(_planted.Count);
        foreach (int node in _planted)
        {
            mix(node);
        }

        mix(_fogLights.Count);
        foreach (FogLight light in _fogLights)
        {
            mix(light.Player);
            mix(light.Centre.X.Raw);
            mix(light.Centre.Y.Raw);
            mix(light.Radius.Raw);
            mix(light.Until);
        }
    }

    /// <summary>A shot misses a target that has walked more than a tile from where it stood, unless the shooter's player has Ballistics.</summary>
    private bool Misses(Projectile shot)
    {
        int shooterOwner = shot.Shooter >= 0 && shot.Shooter < _owner.Count ? _owner[shot.Shooter] : NeutralPlayer;
        if (HasBallistics(shooterOwner) || !IsMoving(shot.Target) || _buildingTypes.ContainsKey(_typeId[shot.Target]))
        {
            return false;
        }

        Fix64 dx = DeltaX(shot.TargetAt.X, _x[shot.Target]);
        Fix64 dy = DeltaY(shot.TargetAt.Y, _y[shot.Target]);
        return (dx * dx) + (dy * dy) > Fix64.One;
    }

    /// <summary>
    /// What a research or age advance costs the player now (wood, stone, food, gold), as the
    /// sim will charge it: age advances by the variant's factors, half while Natural Philosophy
    /// holds; all zero for an unknown research.
    /// </summary>
    public (int Wood, int Stone, int Food, int Gold) GetResearchPrice(int player, int researchId)
    {
        if (!_researches.TryGetValue(researchId, out ResearchType? research))
        {
            return default;
        }

        UnitType price = ResearchPrice(player, research);
        return (price.Wood, price.Stone, price.Food, price.Gold);
    }

    /// <summary>What a research costs the player: half while Natural Philosophy holds for this epoch.</summary>
    private UnitType ResearchPrice(int player, ResearchType research)
    {
        bool half = _halfPriceEpoch.TryGetValue(player, out int epoch) && epoch == GetEpoch(player);
        int variant = research.Effect is null ? VariantAdvancePercent(player) : 100;
        int Cut(int amount) => (half ? amount / 2 : amount) * variant / 100;
        return new UnitType(0, default, Fix64.Zero, 0, 0, 0, Cut(research.Wood), Cut(research.Stone), Cut(research.Food), Cut(research.Gold), 0);
    }

    /// <summary>The player's buildings get more hit points, those standing now and those placed later.</summary>
    private void StrengthenBuildings(int player, int percent)
    {
        int before = GetBuildingBonus(player);
        _buildingBonus[player] = before + percent;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _buildingTypes.ContainsKey(_typeId[unit]))
            {
                int max = _maxHitPoints[unit] * (100 + before + percent) / (100 + before);
                _hitPoints[unit] += max - _maxHitPoints[unit];
                _maxHitPoints[unit] = max;
            }
        }
    }
}
