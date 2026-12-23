namespace OpenEDMW.Sim;

/// <summary>
/// The rest of the nations' powers from the game's manual: England's Secret Service, Royal
/// Geological Society and Bombardment, China's Siege Craft, the Franks' Colonialism and Militia,
/// and the monks' conversions that Korea's Buddhism project ("The Force") speeds up. The
/// manual gives no numbers; the ones here are guesses.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How long a Secret Service report keeps the fog lifted.</summary>
    public const int SecretServiceTicks = 60 * TicksPerSecond;

    /// <summary>Gold one Secret Service agent costs, beside the town centre's Power.</summary>
    public const int SecretServiceGold = 10;

    /// <summary>Ticks a monk needs to win over an enemy unit (its resistance).</summary>
    public const int ConvertTicks = 8 * TicksPerSecond;

    private static readonly Fix64 SecretServiceRadius = Fix64.FromInt(10);
    private static readonly Fix64 SurveyRadius = Fix64.FromInt(30);
    private static readonly Fix64 ConvertRange = Fix64.FromInt(6);
    private static readonly Fix64 FortressReach = Fix64.FromInt(4);
    private const int BombardDamagePercent = 150;
    private const int BombardRangePercent = 125;
    private static readonly Fix64 BombardBlast = Fix64.FromInt(2);

    /// <summary>What joining the militia costs each peasant, from the game's "CivPow-Militia" entry.</summary>
    public const int MilitiaGold = 75;

    /// <inheritdoc cref="MilitiaGold"/>
    public const int MilitiaFood = 50;

    private readonly SortedSet<int> _surveyed = new();
    private readonly SortedDictionary<int, Fix64> _bombarding = new();
    private readonly SortedSet<int> _fortressTypes = new();
    private readonly SortedSet<int> _converterTypes = new();
    private readonly SortedDictionary<int, int> _convertProgress = new();
    private readonly SortedDictionary<int, int> _buddhismUntil = new();

    private readonly SortedDictionary<int, int> _siteBecomes = new();

    /// <summary>
    /// Makes a building type a construction site that turns into a unit when it is finished, as
    /// China's commoners build their siege weapons (Siege Craft). The unit type must be defined.
    /// </summary>
    public void DefineSiteBecomes(int siteTypeId, int unitTypeId) => _siteBecomes[siteTypeId] = unitTypeId;

    /// <summary>A finished site turns into its weapon: it frees its ground and takes the unit's values.</summary>
    private void FinishSite(int site)
    {
        if (!_siteBecomes.TryGetValue(_typeId[site], out int becomes) || !_unitTypes.TryGetValue(becomes, out UnitType type))
        {
            return;
        }

        if (_heldCells.Remove(site, out List<(int X, int Y)>? cells))
        {
            OpenLand(cells);
        }

        _radius[site] = Fix64.Zero;
        BecomeType(site, type);
        _hasRally[site] = false;
    }

    /// <summary>Marks a building type as a fortress, for Colonialism.</summary>
    public void DefineFortressType(int typeId) => _fortressTypes.Add(typeId);

    /// <summary>Marks a unit type as one that converts enemies instead of fighting them (the monk).</summary>
    public void DefineConverterType(int typeId) => _converterTypes.Add(typeId);

    /// <summary>True for a unit of a type that converts enemies.</summary>
    public bool IsConverter(int unitId) => IsAlive(unitId) && _converterTypes.Contains(_typeId[unitId]);

    /// <summary>True when a unit is a fortress of a type marked with <see cref="DefineFortressType"/>.</summary>
    public bool IsFortress(int unitId) => IsAlive(unitId) && _fortressTypes.Contains(_typeId[unitId]);

    /// <summary>How far a monk is with its conversion, 0 to 1000.</summary>
    public int GetConvertProgressPermille(int unitId) =>
        _convertProgress.TryGetValue(unitId, out int progress) ? Math.Min(1000, progress * 1000 / ConvertTicks) : 0;

    /// <summary>True while a player's Buddhism project lets its monks convert at once.</summary>
    public bool HasBuddhism(int player) => Until(_buddhismUntil, player) > Tick;

    /// <summary>True while a field weapon is dug in to bombard.</summary>
    public bool IsBombarding(int unitId) => _bombarding.ContainsKey(unitId);

    /// <summary>
    /// True for a field weapon that may bombard: a land unit that fires shells that burst (a
    /// cannon or gun), not an aircraft, missile or building.
    /// </summary>
    public bool IsFieldWeapon(int unitId) =>
        IsAlive(unitId)
        && !_buildingTypes.ContainsKey(_typeId[unitId])
        && !IsAircraft(unitId)
        && !_missileTargets.ContainsKey(unitId)
        && _carryCapacity[unitId] == 0
        && _projectileSpeed[unitId] > Fix64.Zero
        && ReferenceEquals(GridOf(unitId), Grid)
        && GetWeapon(_typeId[unitId]) is { BlastRadius: var blast } && blast > Fix64.Zero;

    /// <summary>The player's finished fortresses.</summary>
    public List<int> FortressesOf(int player)
    {
        var found = new List<int>();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _buildLeft[unit] == 0 && _fortressTypes.Contains(_typeId[unit]))
            {
                found.Add(unit);
            }
        }

        return found;
    }

    /// <summary>
    /// The infantryman a peasant of a player becomes by joining the militia: the cheapest soldier
    /// on foot the player can make now; null when there is none.
    /// </summary>
    public UnitType? MilitiaTypeFor(int player)
    {
        UnitType? cheapest = null;
        int cheapestPrice = int.MaxValue;
        foreach (UnitType type in _unitTypes.Values)
        {
            int price = type.Wood + type.Stone + type.Food + type.Gold;
            if (type.CarryCapacity == 0 && type.Stats.AttackDamage > 0 && type.SpeedPerSecond > Fix64.Zero
                && _buildingTypes.ContainsKey(type.TrainedAtTypeId)
                && !_aircraftFuel.ContainsKey(type.TypeId) && !_missileTypes.Contains(type.TypeId) && !_herdAnimals.ContainsKey(type.TypeId)
                && !_shipTypes.Contains(type.TypeId)
                && IsTypeAvailable(player, type.TypeId) && price < cheapestPrice)
            {
                cheapest = type;
                cheapestPrice = price;
            }
        }

        return cheapest;
    }

    /// <summary>What one peasant pays to join the militia.</summary>
    public TrainPrice MilitiaPrice(int player) =>
        MilitiaTypeFor(player) is not null
            ? new TrainPrice(0, 0, MilitiaFood * GetBoost(player, BoostKind.MilitiaPrice, -1) / 100, MilitiaGold * GetBoost(player, BoostKind.MilitiaPrice, -1) / 100)
            : default;

    /// <summary>Uses the powers added here; false when the power is not one of them. <paramref name="used"/> tells whether it did something.</summary>
    private bool UseMorePowers(PlayerCommand command, PowerKind power, ref bool rested, ref bool used)
    {
        int player = command.PlayerId;
        switch (power)
        {
            case PowerKind.SecretService:
                // The agent is sent from a finished town centre of the player.
                foreach (int centre in command.UnitIds)
                {
                    if (IsAlive(centre) && _owner[centre] == player && _buildLeft[centre] == 0 && IsTownCentre(centre)
                        && GetStockpile(player, ResourceKind.Gold) >= SecretServiceGold && PayPower(centre, power, ref rested))
                    {
                        // The agent's pay, as the game's tables have it: Power and a little gold.
                        _stockpiles[player][(int)ResourceKind.Gold] -= SecretServiceGold;
                        _fogLights.Add(new FogLight(player, command.Target, SecretServiceRadius, Tick + SecretServiceTicks));
                        _fogTick = -1;
                        used = true;
                        break;
                    }
                }

                return true;
            case PowerKind.Bombardment:
            {
                // All the chosen guns follow the first: if it was dug in they all limber up, else they all dig in.
                bool digIn = true;
                foreach (int unit in command.UnitIds)
                {
                    if (IsAlive(unit) && _owner[unit] == player && IsFieldWeapon(unit))
                    {
                        digIn = !IsBombarding(unit);
                        break;
                    }
                }

                foreach (int unit in command.UnitIds)
                {
                    if (!IsAlive(unit) || _owner[unit] != player || !IsFieldWeapon(unit))
                    {
                        continue;
                    }

                    if (digIn && !IsBombarding(unit))
                    {
                        _bombarding[unit] = _attackRange[unit];
                        _attackRange[unit] = _attackRange[unit] * Fix64.FromRatio(BombardRangePercent, 100);
                        _waypoints[unit].Clear();
                        _waypointIndex[unit] = 0;
                        used = true;
                    }
                    else if (!digIn)
                    {
                        StopBombarding(unit);
                        used = true;
                    }
                }

                return true;
            }

            case PowerKind.Colonialism:
                used = Colonise(player, command.UnitIds, command.Target);
                return true;
            case PowerKind.Militia:
                foreach (int unit in command.UnitIds)
                {
                    if (!IsAlive(unit) || _owner[unit] != player || _carryCapacity[unit] == 0 || IsHerdPlayer(player)
                        || MilitiaTypeFor(player) is not { } soldier)
                    {
                        continue;
                    }

                    TrainPrice price = MilitiaPrice(player);
                    if (!TryPay(player, new UnitType(soldier.TypeId, default, Fix64.Zero, 0, 0, -1, price.Wood, price.Stone, price.Food, price.Gold, 1)))
                    {
                        break;
                    }

                    BecomeType(unit, soldier);
                    used = true;
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>A dug-in gun limbers up again: its old range back, free to move.</summary>
    private void StopBombarding(int unit)
    {
        if (_bombarding.Remove(unit, out Fix64 range))
        {
            _attackRange[unit] = range;
        }
    }

    /// <summary>Whether a building is a town centre (it trains the player's citizens or takes their loads).</summary>
    private bool IsTownCentre(int building) => CitizenTypeFor(building) is not null;

    /// <summary>
    /// Colonialism: the chosen units standing at one of the player's fortresses come out of the
    /// fortress nearest <paramref name="place"/> instead. Needs two fortresses.
    /// </summary>
    private bool Colonise(int player, IReadOnlyList<int> units, FixVector2 place)
    {
        List<int> forts = FortressesOf(player);
        if (forts.Count < 2)
        {
            return false;
        }

        int to = -1;
        Fix64 best = Fix64.Zero;
        foreach (int fort in forts)
        {
            Fix64 dx = DeltaX(place.X, _x[fort]);
            Fix64 dy = DeltaY(place.Y, _y[fort]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (to < 0 || squared < best)
            {
                to = fort;
                best = squared;
            }
        }

        bool moved = false;
        foreach (int unit in units)
        {
            if (!IsAlive(unit) || _owner[unit] != player || _buildingTypes.ContainsKey(_typeId[unit]) || IsAircraft(unit) || !ReferenceEquals(GridOf(unit), Grid))
            {
                continue;
            }

            int from = -1;
            foreach (int fort in forts)
            {
                Fix64 reach = FortressReach + _radius[fort];
                if (fort != to && new FixVector2(DeltaX(_x[fort], _x[unit]), DeltaY(_y[fort], _y[unit])).Length <= reach)
                {
                    from = fort;
                    break;
                }
            }

            if (from < 0)
            {
                continue;
            }

            FixVector2 spot = OpenSpotBeside(to);
            _x[unit] = spot.X;
            _y[unit] = spot.Y;
            _target[unit] = -1;
            _waypoints[unit].Clear();
            _waypointIndex[unit] = 0;
            _gatherPhase[unit] = GatherIdle;
            _buildJob[unit] = -1;
            moved = true;
        }

        return moved;
    }

    /// <summary>An open cell beside a building, a different one each time.</summary>
    private FixVector2 OpenSpotBeside(int building)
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

                    return WrapPoint(NavGrid.CellCenter(cellX + dx, cellY + dy));
                }
            }
        }

        return new FixVector2(_x[building], _y[building]);
    }

    /// <summary>Turns a unit into another type for good, with that type's fighting values and full health share.</summary>
    private void BecomeType(int unit, UnitType type)
    {
        int share = (int)((long)_hitPoints[unit] * 1000 / Math.Max(1, _maxHitPoints[unit]));
        _typeId[unit] = type.TypeId;
        _maxHitPoints[unit] = Math.Max(1, type.Stats.HitPoints);
        _hitPoints[unit] = Math.Max(1, _maxHitPoints[unit] * share / 1000);
        _attackDamage[unit] = Math.Max(0, type.Stats.AttackDamage);
        _attackRange[unit] = Fix64.Max(MeleeReach, type.Stats.AttackRange);
        _sightRange[unit] = Fix64.Max(Fix64.Zero, type.Stats.SightRange);
        _cooldownTicks[unit] = Math.Max(1, type.Stats.AttackCooldownTicks);
        _cooldownLeft[unit] = 0;
        _windupTicks[unit] = Math.Max(0, type.Stats.AttackWindupTicks);
        _swingLeft[unit] = 0;
        _projectileSpeed[unit] = Fix64.Max(Fix64.Zero, type.Stats.ProjectileSpeedPerTick);
        _projectileType[unit] = type.Stats.ProjectileType;
        _speedPerTick[unit] = Fix64.Max(Fix64.Zero, type.SpeedPerSecond) / Fix64.FromInt(TicksPerSecond);
        _carryCapacity[unit] = type.CarryCapacity;
        _ticksPerResource[unit] = type.CarryCapacity > 0 ? Math.Max(1, type.TicksPerResource) : 0;
        _carryAmount[unit] = 0;
        _gatherPhase[unit] = GatherIdle;
        _gatherNode[unit] = -1;
        _gatherProgress[unit] = 0;
        _buildJob[unit] = -1;
        _target[unit] = -1;
        _trainQueue[unit].Clear();
        _trainProgress[unit] = 0;
        if (_typeRadius.TryGetValue(type.TypeId, out Fix64 radius))
        {
            _radius[unit] = radius;
        }

        ApplyInnovation(unit);
    }

    /// <summary>A unit goes over to another player, dropping what it was doing.</summary>
    private void ChangeSides(int unit, int player)
    {
        _owner[unit] = player;
        _target[unit] = -1;
        _waypoints[unit].Clear();
        _waypointIndex[unit] = 0;
        _gatherPhase[unit] = GatherIdle;
        _carryAmount[unit] = 0;
        _buildJob[unit] = -1;
        _trainQueue[unit].Clear();
        _trainProgress[unit] = 0;
        StopBombarding(unit);
        _convertProgress.Remove(unit);
    }

    /// <summary>
    /// A monk's turn: it walks up to an enemy unit it sees (or the one it was sent at) and wins it
    /// over after <see cref="ConvertTicks"/> of preaching in reach, at once under Buddhism.
    /// Buildings are not converted.
    /// </summary>
    private void ConvertStep(int monk)
    {
        int owner = _owner[monk];
        int target = _target[monk];
        if (target >= 0 && (!_alive[target] || AreAllies(_owner[target], owner) || _owner[target] == NeutralPlayer
            || _buildingTypes.ContainsKey(_typeId[target]) || IsAircraft(target)))
        {
            target = -1;
            _target[monk] = -1;
            _convertProgress.Remove(monk);
        }

        if (target < 0 && MayAcquire(monk) && !IsMoving(monk) && (Tick + monk) % AcquireIntervalTicks == 0)
        {
            target = FindConvertible(monk);
            _target[monk] = target;
            _repathLeft[monk] = 0;
        }

        if (target < 0 || IsPanicked(monk))
        {
            _convertProgress.Remove(monk);
            return;
        }

        var delta = new FixVector2(DeltaX(_x[monk], _x[target]), DeltaY(_y[monk], _y[target]));
        if (delta.Length - _radius[target] > ConvertRange)
        {
            _convertProgress.Remove(monk);
            if (_speedPerTick[monk] <= Fix64.Zero)
            {
                _target[monk] = -1;
                return;
            }

            if (_repathLeft[monk] > 0 && IsMoving(monk))
            {
                _repathLeft[monk]--;
                return;
            }

            _repathLeft[monk] = ChaseRepathWait(monk);
            if (!TryPathTo(monk, _x[target].FloorToInt(), _y[target].FloorToInt()))
            {
                _target[monk] = -1;
            }

            return;
        }

        _waypoints[monk].Clear();
        _waypointIndex[monk] = 0;
        Face(monk, delta);
        _lastAttackTick[monk] = Tick;
        int progress = (_convertProgress.TryGetValue(monk, out int done) ? done : 0) + 1;
        if (HasBuddhism(owner) || progress >= ConvertTicks)
        {
            _convertProgress.Remove(monk);
            ChangeSides(target, owner);
            NoteConversion(owner);
            _target[monk] = -1;
            for (int unit = 0; unit < _alive.Count; unit++)
            {
                // Nobody fights on against the units that just changed sides by old orders.
                if (_target[unit] == target && AreAllies(_owner[unit], owner))
                {
                    _target[unit] = -1;
                }
            }

            return;
        }

        _convertProgress[monk] = progress;
    }

    /// <summary>The nearest enemy unit a monk sees that it may convert; -1 when none.</summary>
    private int FindConvertible(int monk)
    {
        int owner = _owner[monk];
        if (owner == NeutralPlayer)
        {
            return -1;
        }

        Fix64 sight = SightOf(monk);
        Fix64 best = sight * sight;
        int found = -1;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (!_alive[other] || _owner[other] == NeutralPlayer || AreAllies(_owner[other], owner) || _buildingTypes.ContainsKey(_typeId[other])
                || IsAircraft(other) || _landedAt.ContainsKey(other) || _missileTargets.ContainsKey(other) || _converterTypes.Contains(_typeId[other]))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[monk], _x[other]);
            Fix64 dy = DeltaY(_y[monk], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared <= best)
            {
                best = squared;
                found = other;
            }
        }

        return found;
    }

    /// <summary>Surveyors of the Royal Geological Society map the resources around each player's town centre once, at the start.</summary>
    private void Survey()
    {
        foreach ((int player, CivPowers powers) in _civPowers)
        {
            if ((powers & CivPowers.RoyalGeologicalSociety) == 0 || _surveyed.Contains(player))
            {
                continue;
            }

            int centre = TownCentreOf(player);
            if (centre < 0)
            {
                continue;
            }

            _surveyed.Add(player);
            if (!_fog.TryGetValue(player, out byte[]? map))
            {
                map = new byte[Grid.Width * Grid.Height];
                _fog[player] = map;
            }

            Fix64 reach = SurveyRadius * SurveyRadius;
            for (int node = 0; node < _nodeKind.Count; node++)
            {
                Fix64 dx = DeltaX(_x[centre], _nodeX[node]);
                Fix64 dy = DeltaY(_y[centre], _nodeY[node]);
                if (_nodeAmount[node] <= 0 || (dx * dx) + (dy * dy) > reach)
                {
                    continue;
                }

                int nodeX = _nodeX[node].FloorToInt();
                int nodeY = _nodeY[node].FloorToInt();
                for (int y = nodeY - 1; y <= nodeY + 1; y++)
                {
                    for (int x = nodeX - 1; x <= nodeX + 1; x++)
                    {
                        int wrappedX = Grid.WrapX(x);
                        int wrappedY = Grid.WrapY(y);
                        if ((uint)wrappedX < (uint)Grid.Width && (uint)wrappedY < (uint)Grid.Height
                            && map[(wrappedY * Grid.Width) + wrappedX] == FogUnexplored)
                        {
                            map[(wrappedY * Grid.Width) + wrappedX] = FogExplored;
                        }
                    }
                }
            }

            FogVersion++;
        }
    }

    /// <summary>The once-a-tick work of the powers here: reports that run out, surveys, guns that were told to move.</summary>
    private void StepMorePowers()
    {
        _fogLights.RemoveAll(light => light.Until <= Tick);
        foreach ((int player, int until) in _buddhismUntil)
        {
            if (until <= Tick)
            {
                _buddhismUntil.Remove(player);
                break;
            }
        }

        if (_surveyed.Count < _civPowers.Count)
        {
            Survey();
        }

        if (_bombarding.Count == 0)
        {
            return;
        }

        List<int>? leaving = null;
        foreach (int gun in _bombarding.Keys)
        {
            if (!_alive[gun])
            {
                (leaving ??= new List<int>()).Add(gun);
            }
            else if (IsMoving(gun))
            {
                // Told to move: a dug-in gun limbers up first (the manual: it cannot move while bombarding).
                (leaving ??= new List<int>()).Add(gun);
            }
        }

        if (leaving is not null)
        {
            foreach (int gun in leaving)
            {
                StopBombarding(gun);
            }
        }
    }

    private void MixMorePowerState(Action<long> mix)
    {
        mix(_surveyed.Count);
        foreach (int player in _surveyed)
        {
            mix(player);
        }

        foreach ((int gun, Fix64 range) in _bombarding)
        {
            mix(gun);
            mix(range.Raw);
        }

        foreach ((int monk, int progress) in _convertProgress)
        {
            mix(monk);
            mix(progress);
        }

        foreach ((int player, int until) in _buddhismUntil)
        {
            mix(player);
            mix(until);
        }
    }
}

/// <summary>A price in the four resources.</summary>
public readonly record struct TrainPrice(int Wood, int Stone, int Food, int Gold);
