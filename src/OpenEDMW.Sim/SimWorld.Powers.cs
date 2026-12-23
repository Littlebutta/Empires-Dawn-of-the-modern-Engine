namespace OpenEDMW.Sim;

/// <summary>
/// The nations' own powers, as the game's manual describes them. The numbers (how much faster,
/// how long, how often) are not in the manual and are guesses.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks an ability rests after use before it can be used again.</summary>
    public const int PowerRestTicks = 90 * TicksPerSecond;

    /// <summary>
    /// Ticks between steps of work the Masons Guild puts into an English building once a worker
    /// has started it: one worker's pace, since English workers do not help (Devin, 2026-12-17).
    /// </summary>
    private const int MasonsGuildEvery = 1;
    /// <summary>Korean citizens build in 640 ms a step against 750: about one step in six more.</summary>
    private const int PlannedCitiesEvery = 6;
    private const int MedicalHealEvery = 2 * TicksPerSecond;
    private const int MiningCampEvery = 5 * TicksPerSecond;
    private const int MiningCampAmount = 3;
    private const int DrillTicks = 15 * TicksPerSecond;
    private const int TiredTicks = 10 * TicksPerSecond;
    private const int ZenTicks = 45 * TicksPerSecond;
    private const int MonsoonTicks = 30 * TicksPerSecond;
    private const int ButtressPercent = 25;
    private static readonly Fix64 ZenRadius = Fix64.FromInt(6);
    private static readonly Fix64 MiningCampReach = Fix64.FromInt(3);

    private readonly SortedDictionary<int, CivPowers> _civPowers = new();
    private readonly SortedDictionary<(int Player, int Power), int> _powerReadyAt = new();
    private readonly SortedDictionary<int, int> _drillUntil = new();
    private readonly SortedDictionary<int, int> _tiredUntil = new();
    private readonly SortedSet<int> _defensiveTypes = new();
    private readonly SortedSet<int> _miningCampTypes = new();
    private int _hitter = -1;

    /// <summary>
    /// The powers a player takes on with an advance that makes it a new nation (Korea joining the
    /// USA at World War I leaves Korea's powers behind and takes the USA's).
    /// </summary>
    public void DefineAdvancePowers(int researchId, CivPowers powers) => _advancePowers[researchId] = powers;

    private readonly SortedDictionary<int, CivPowers> _advancePowers = new();

    /// <summary>
    /// Whether the nation an advance joins needs no houses (France and Germany): England becoming
    /// Germany, or Korea becoming France, then has room up to the limit; its old houses, turned
    /// into the new nation's, give none.
    /// </summary>
    public void DefineAdvanceHousing(int researchId, bool noHouses) => _advanceNoHouses[researchId] = noHouses;

    private readonly SortedDictionary<int, bool> _advanceNoHouses = new();

    /// <summary>The last advance that made each player a new nation.</summary>
    private readonly SortedDictionary<int, int> _joinedBy = new();

    /// <summary>The last advance that made a player a new nation, or -1 while it is still its starting nation.</summary>
    public int GetNationAdvance(int player) => _joinedBy.TryGetValue(player, out int researchId) ? researchId : -1;

    private void TakeAdvancePowers(int player, int researchId)
    {
        if (_advancePowers.TryGetValue(researchId, out CivPowers powers))
        {
            SetCivPowers(player, powers);
            _joinedBy[player] = researchId;
        }

        if (_advanceNoHouses.TryGetValue(researchId, out bool noHouses))
        {
            SetNoHousesNeeded(player, noHouses);
        }
    }

    /// <summary>
    /// Gives a player its nation's powers; call before the player's starting units are placed.
    /// The gathering powers (Ancient Dynasties, Provincial Markets, Mining Guild) and Watchmen change
    /// nothing here: the game's own table already gives those nations' citizens and fishing boats
    /// shorter work times and a longer view, so adding them again would count them twice.
    /// </summary>
    public void SetCivPowers(int player, CivPowers powers)
    {
        _civPowers[player] = powers;
        if (player >= 0)
        {
            if (player >= _civPowersByPlayer.Length)
            {
                Array.Resize(ref _civPowersByPlayer, player + 1);
            }

            _civPowersByPlayer[player] = powers;
        }
    }

    /// <summary>The powers a player's nation has.</summary>
    public CivPowers GetCivPowers(int player) =>
        (uint)player < (uint)_civPowersByPlayer.Length ? _civPowersByPlayer[player]
        : player < 0 && _civPowers.TryGetValue(player, out CivPowers powers) ? powers : CivPowers.None;

    /// <summary>
    /// <see cref="_civPowers"/> by player number, read for every unit in every tick (looking each
    /// one up in the sorted table was most of the powers step).
    /// </summary>
    private CivPowers[] _civPowersByPlayer = Array.Empty<CivPowers>();

    /// <summary>Whether a player's nation has a power.</summary>
    public bool HasPower(int player, CivPowers power) => (GetCivPowers(player) & power) != 0;

    /// <summary>Marks a building type as a wall or tower, for Buttressed Defenses.</summary>
    public void DefineDefensiveType(int typeId) => _defensiveTypes.Add(typeId);

    /// <summary>Marks a building type as a mining camp, for Welsh Mining Camps.</summary>
    public void DefineMiningCampType(int typeId) => MarkMiningCampType(typeId);

    /// <summary>
    /// Marks a building type as a mining camp that pays <paramref name="amount"/> at a time:
    /// gold every <paramref name="goldEveryTicks"/> and stone every <paramref name="stoneEveryTicks"/>
    /// (the object table's payment and its work times for gold and stone).
    /// </summary>
    public void DefineMiningCampType(int typeId, int amount, int goldEveryTicks, int stoneEveryTicks)
    {
        MarkMiningCampType(typeId);
        if (amount > 0 && goldEveryTicks > 0 && stoneEveryTicks > 0)
        {
            _miningCampRates[typeId] = (amount, goldEveryTicks, stoneEveryTicks);
        }
    }

    /// <summary>
    /// Marks a building type as a mine shaft that works as the game's program has it: one unit of
    /// gold every <paramref name="goldMillisecondsPerUnit"/> of work, or of stone every
    /// <paramref name="stoneMillisecondsPerUnit"/> (the object table's work times), handed in
    /// <paramref name="amount"/> at a time (<see cref="BuildingWorkTicks"/>).
    /// </summary>
    public void DefineMineShaftWork(int typeId, int amount, int goldMillisecondsPerUnit, int stoneMillisecondsPerUnit)
    {
        MarkMiningCampType(typeId);
        if (amount > 0 && goldMillisecondsPerUnit > 0 && stoneMillisecondsPerUnit > 0)
        {
            _miningCampRates[typeId] = (amount, 0, 0);
            _mineShaftWork[typeId] = (goldMillisecondsPerUnit, stoneMillisecondsPerUnit);
        }
    }

    private void MarkMiningCampType(int typeId)
    {
        _miningCampTypes.Add(typeId);
        if (typeId >= 0)
        {
            if (typeId >= _miningCampTypeFlags.Length)
            {
                Array.Resize(ref _miningCampTypeFlags, typeId + 1);
            }

            _miningCampTypeFlags[typeId] = true;
        }
    }

    /// <summary>Whether a type is a mining camp (<see cref="_miningCampTypes"/> by type number, read for every unit in every tick).</summary>
    private bool IsMiningCampType(int typeId) =>
        (uint)typeId < (uint)_miningCampTypeFlags.Length ? _miningCampTypeFlags[typeId] : typeId < 0 && _miningCampTypes.Contains(typeId);

    private bool[] _miningCampTypeFlags = Array.Empty<bool>();

    private readonly SortedDictionary<int, (int Amount, int GoldEvery, int StoneEvery)> _miningCampRates = new();
    private readonly SortedDictionary<int, (int GoldMs, int StoneMs)> _mineShaftWork = new();

    /// <summary>Ticks until an ability can be used again; 0 when ready.</summary>
    public int GetPowerRest(int player, PowerKind power) =>
        Math.Max(0, (_powerReadyAt.TryGetValue((player, (int)power), out int ready) ? ready : 0) - Tick);

    /// <summary>Whether a unit is under Martial Arts (faster) or tired after it.</summary>
    public bool IsDrilled(int unitId) => Until(_drillUntil, unitId) > Tick;

    /// <summary>Whether a unit is tired after Martial Arts.</summary>
    public bool IsTired(int unitId) => Until(_tiredUntil, unitId) > Tick;

    /// <summary>Whether a unit is under another player's Monsoon, which slows it to a quarter of its speed.</summary>
    public bool IsRainedOn(int unitId)
    {
        if (unitId < 0 || unitId >= _alive.Count || _owner[unitId] == NeutralPlayer || IsAircraft(unitId))
        {
            return false;
        }

        foreach (Storm storm in _storms)
        {
            if (storm.Rain && storm.Owner != _owner[unitId])
            {
                Fix64 dx = DeltaX(storm.Centre.X, _x[unitId]);
                Fix64 dy = DeltaY(storm.Centre.Y, _y[unitId]);
                if ((dx * dx) + (dy * dy) <= storm.Radius * storm.Radius)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The ability's own power flag.</summary>
    private static CivPowers PowerFlag(PowerKind power) => power switch
    {
        PowerKind.MartialArts => CivPowers.MartialArts,
        PowerKind.ZenMaster => CivPowers.ZenMaster,
        PowerKind.SecretService => CivPowers.SecretService,
        PowerKind.Bombardment => CivPowers.Bombardment,
        PowerKind.Colonialism => CivPowers.Colonialism,
        PowerKind.Militia => CivPowers.Militia,
        _ => CivPowers.Monsoon,
    };

    /// <summary>Whether an ability rests after use (the others are limited by their price or are switched on and off).</summary>
    public static bool PowerRests(PowerKind power) => power is PowerKind.MartialArts or PowerKind.ZenMaster or PowerKind.Monsoon or PowerKind.SecretService;

    /// <summary>A nation power used from a button that did something, for the notice every player gets.</summary>
    public readonly record struct PowerUse(int Player, PowerKind Kind, int Tick);

    private readonly List<PowerUse> _powerUses = new();

    /// <summary>Every nation power used from a button so far that did something, oldest first.</summary>
    public IReadOnlyList<PowerUse> PowerUses => _powerUses;

    private void UsePower(PlayerCommand command)
    {
        int player = command.PlayerId;
        var power = (PowerKind)command.TargetUnitId;
        if (power == PowerKind.WonderDrop)
        {
            UseWonderDrop(command);
            return;
        }

        if (!Enum.IsDefined(power) || !HasPower(player, PowerFlag(power)))
        {
            return;
        }

        // Each caster pays from its own Power; one with none shares the player's rest (rested).
        bool rested = false;
        bool used = false;
        if (UseMorePowers(command, power, ref rested, ref used))
        {
        }
        else
        {
        switch (power)
        {
            case PowerKind.MartialArts:
                foreach (int unit in command.UnitIds)
                {
                    if (IsAlive(unit) && _owner[unit] == player && _attackDamage[unit] > 0 && _carryCapacity[unit] == 0 && !_buildingTypes.ContainsKey(_typeId[unit])
                        && !IsDrilled(unit) && PayPower(unit, power, ref rested))
                    {
                        _drillUntil[unit] = Tick + DrillTicks;
                        _tiredUntil[unit] = Tick + DrillTicks + TiredTicks;
                        used = true;
                    }
                }

                break;
            case PowerKind.ZenMaster:
                foreach (int temple in command.UnitIds)
                {
                    if (IsAlive(temple) && _owner[temple] == player && _buildLeft[temple] == 0)
                    {
                        var near = UnitsNear(new FixVector2(_x[temple], _y[temple]), ZenRadius);
                        near.RemoveAll(other => _owner[other] != player || _buildingTypes.ContainsKey(_typeId[other]));
                        if (near.Count == 0 || !PayPower(temple, power, ref rested))
                        {
                            continue;
                        }

                        foreach (int other in near)
                        {
                            _toughUntil[other] = Tick + ZenTicks;
                        }

                        used = true;
                        break;
                    }
                }

                break;
            case PowerKind.Monsoon:
                // A citizen calls the rain down on a place within its reach; a place farther off
                // gets it at the edge of that reach, on the way there.
                foreach (int citizen in command.UnitIds)
                {
                    if (IsAlive(citizen) && _owner[citizen] == player && _carryCapacity[citizen] > 0 && PayPower(citizen, power, ref rested))
                    {
                        var from = new FixVector2(_x[citizen], _y[citizen]);
                        var gap = new FixVector2(DeltaX(from.X, command.Target.X), DeltaY(from.Y, command.Target.Y));
                        Fix64 length = gap.Length;
                        FixVector2 at = length <= MonsoonCastRange
                            ? command.Target
                            : new FixVector2(from.X + (gap.X * MonsoonCastRange / length), from.Y + (gap.Y * MonsoonCastRange / length));
                        _storms.Add(new Storm(player, at, Tick + MonsoonTicks, Naval: false, Rain: true));
                        used = true;
                        break;
                    }
                }

                break;
        }
        }

        if (rested && PowerRests(power))
        {
            _powerReadyAt[(player, (int)power)] = Tick + RestTicks(player, PowerRestTicks);
        }

        if (used)
        {
            _powerUses.Add(new PowerUse(player, power, Tick));
        }
    }

    /// <summary>A unit's step this tick: slowed by rages, tiredness and monsoons, quickened by Martial Arts.</summary>
    private Fix64 PowerStep(int unit, Fix64 step)
    {
        step = AbilityStep(unit, step);
        if (IsDrilled(unit))
        {
            step = step * Fix64.FromRatio(13, 10);
        }
        else if (IsTired(unit))
        {
            step = step * Fix64.FromRatio(8, 10);
        }

        if (_storms.Count > 0 && IsRainedOn(unit))
        {
            step = step * Fix64.FromRatio(1, 4);
        }

        if (_hastened.Count > 0 && GetAreaSpeedPercent(unit) is var percent and not 100)
        {
            step = step * Fix64.FromRatio(percent, 100);
        }

        return step;
    }

    /// <summary>How many ticks of rest after a blow pass this tick: two under Martial Arts, now and then none when tired.</summary>
    private int CooldownStep(int unit)
    {
        int haste = AbilityHaste(unit);
        if (IsDrilled(unit))
        {
            return 2 + haste;
        }

        return (IsTired(unit) && Tick % 4 == 0 ? 0 : 1) + haste;
    }

    /// <summary>
    /// Tiles of sight each worker inside adds to a Frankish or French town centre: "Workers
    /// inside Town Centres provide the building with an extended line of sight." The manual gives
    /// the rule and no number; half a tile a worker is my guess.
    /// </summary>
    public static readonly Fix64 WatchmenSightPerWorker = Fix64.FromRatio(1, 2);

    /// <summary>What the workers sheltering in a town centre add to how far it sees (Watchmen, French Underground).</summary>
    private Fix64 WatchmenSight(int unit)
    {
        if (_landedAt.Count == 0 || !_buildingTypes.ContainsKey(_typeId[unit]) || !HasPower(_owner[unit], CivPowers.Watchmen) || !IsTownCentre(unit))
        {
            return Fix64.Zero;
        }

        int inside = 0;
        foreach ((int other, int at) in _landedAt)
        {
            if (at == unit && _alive[other] && _carryCapacity[other] > 0)
            {
                inside++;
            }
        }

        return WatchmenSightPerWorker * Fix64.FromInt(inside);
    }

    /// <summary>How far a unit sees now, in tiles: its own view, less by night or in a smokescreen, more for a town centre with watchmen inside.</summary>
    public Fix64 GetSight(int unitId) => IsAlive(unitId) ? SightOf(unitId) : Fix64.Zero;

    /// <summary>How far a unit sees (the table already gives Frankish citizens their Watchmen view).</summary>
    private Fix64 SightOf(int unit)
    {
        if (_buildLeft[unit] > 0)
        {
            // A building site sees only its own ground until it is finished (a surveillance post
            // or tower gives its full view once built).
            return Fix64.Zero;
        }

        Fix64 sight = _sightRange[unit] + WatchmenSight(unit);
        int farther = GetBoost(_owner[unit], BoostKind.Sight, _typeId[unit]);
        if (farther > 0)
        {
            sight = sight * Fix64.FromRatio(100 + farther, 100);
        }

        if (IsNight)
        {
            // Everyone sees a tenth less by night.
            sight = sight * NightSightFactor;
        }

        sight = AbilitySight(unit, sight);
        return IsInDarkness(_owner[unit]) ? sight / Fix64.FromInt(2) : sight;
    }

    /// <summary>Extra hit points a new building of a type gets from its player's powers and technologies, in percent.</summary>
    private int BuildingPercent(int player, int typeId) =>
        GetBuildingBonus(player) + (_defensiveTypes.Contains(typeId) && HasPower(player, CivPowers.ButtressedDefenses) ? ButtressPercent : 0);

    /// <summary>The once-a-tick work of the powers that act on their own.</summary>
    private void StepPowers()
    {
        StepMorePowers();
        if (_civPowers.Count == 0 && _miningCampTypes.Count == 0)
        {
            return;
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit])
            {
                continue;
            }

            int owner = _owner[unit];
            CivPowers powers = GetCivPowers(owner);
            if (powers == CivPowers.None && !IsMiningCampType(_typeId[unit]))
            {
                continue;
            }

            bool building = IsBuildingType(_typeId[unit]);
            if (building && _buildLeft[unit] > 0)
            {
                // English buildings go up on their own once a worker has started them (Devin: like the
                // Protoss); the workers do not help. Planners speed up the work in hand.
                bool started = _buildLeft[unit] < _buildTotal[unit];
                if ((powers & CivPowers.MasonsGuild) != 0 && started && (Tick + unit) % MasonsGuildEvery == 0 && !_risingGates.Contains(unit))
                {
                    AdvanceBuild(unit);
                }

                if ((powers & CivPowers.PlannedCities) != 0 && started && (Tick + unit) % PlannedCitiesEvery == 0 && _buildLeft[unit] > 0 && HasBuilderAt(unit))
                {
                    AdvanceBuild(unit);
                }

                continue;
            }

            // A mine shaft works for whoever owns one: only the citizens the game's table allows can
            // build it (England's, and the United Kingdom's own kind), and it stays at work when
            // England becomes another nation.
            if (building && IsMiningCampType(_typeId[unit]))
            {
                if (_miningCampRates.TryGetValue(_typeId[unit], out (int Amount, int GoldEvery, int StoneEvery) rate))
                {
                    // The camp works the mine it stands on: at the gold pace on gold, at the stone pace on stone.
                    int node = MineOf(unit);
                    bool onGold = node >= 0 && (ResourceKind)_nodeKind[node] == ResourceKind.Gold;
                    int every = _mineShaftWork.TryGetValue(_typeId[unit], out (int GoldMs, int StoneMs) work)
                        ? BuildingWorkTicks(onGold ? work.GoldMs : work.StoneMs, onGold ? ResourceKind.Gold : ResourceKind.Stone, rate.Amount)
                        : onGold ? rate.GoldEvery : rate.StoneEvery;
                    if (onGold)
                    {
                        every = Math.Max(1, every * 100 / (100 + GetBoost(owner, BoostKind.CampGold, _typeId[unit])));
                    }

                    if (node >= 0 && (Tick + 1) % every == 0)
                    {
                        TakeFromMine(unit, node, rate.Amount);
                    }
                }
                else if ((Tick + 1) % MiningCampEvery == 0)
                {
                    MineBeneath(unit);
                }

                continue;
            }

            if (!building && (powers & CivPowers.MedicalSchool) != 0
                && (Tick + unit) % Math.Max(1, MedicalHealEvery * 100 / (100 + GetBoost(owner, BoostKind.SelfHeal, _typeId[unit]))) == 0
                && _hitPoints[unit] < _maxHitPoints[unit] && !IsMoving(unit) && _target[unit] < 0 && _gatherPhase[unit] == GatherIdle && _buildJob[unit] < 0)
            {
                _hitPoints[unit]++;
            }
        }
    }

    /// <summary>Whether anyone is working on a building at the moment.</summary>
    private bool HasBuilderAt(int building)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _buildJob[unit] == building && !IsMoving(unit))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A Welsh mining camp takes gold or stone from the mine under or beside it.</summary>
    private void MineBeneath(int camp)
    {
        int found = MineOf(camp);
        if (found >= 0)
        {
            TakeFromMine(camp, found, MiningCampAmount);
        }
    }

    private void TakeFromMine(int camp, int node, int most)
    {
        int amount = _nodeSpent[node] ? Math.Max(1, most * SpentMinePercent / 100) : Math.Min(_nodeAmount[node], most);
        AddToStockpile(_owner[camp], (ResourceKind)_nodeKind[node], amount);
        UseUpNode(node, amount);
    }

    /// <summary>The nearest gold or stone mine with something left under or beside a camp; -1 for none.</summary>
    /// <remarks>
    /// Every mine shaft asks this in every tick, so it looks only at the gold and stone spots (in
    /// id order, as before): going through all of a big map's 4,000 spots for each shaft was most
    /// of the powers step late in a match.
    /// </remarks>
    private int MineOf(int camp)
    {
        for (; _mineNodesSeen < _nodeKind.Count; _mineNodesSeen++)
        {
            if ((ResourceKind)_nodeKind[_mineNodesSeen] is ResourceKind.Gold or ResourceKind.Stone)
            {
                _mineNodes.Add(_mineNodesSeen);
            }
        }

        int found = -1;
        Fix64 best = (MiningCampReach + _radius[camp]) * (MiningCampReach + _radius[camp]);
        foreach (int node in _mineNodes)
        {
            if (_nodeAmount[node] <= 0)
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[camp], _nodeX[node]);
            Fix64 dy = DeltaY(_y[camp], _nodeY[node]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared <= best && !IsNodeBlocked(node))
            {
                best = squared;
                found = node;
            }
        }

        return found;
    }

    /// <summary>The gold and stone spots in id order (spots never change kind), and how many spots have been looked at for it.</summary>
    private readonly List<int> _mineNodes = new();
    private int _mineNodesSeen;

    /// <summary>What follows a death: Bondservants, Reissue Equipment, crews and the Garde Nationale.</summary>
    private void OnKilled(int unit)
    {
        ReleaseHeldCells(unit);
        RememberFallen(unit);
        OnWonderOwnerLost(unit);
        int killer = _hitter;
        int victimOwner = _owner[unit];
        NoteDeath(unit, killer);
        OnHerdKill(killer, unit);
        if (killer >= 0 && killer < _owner.Count && _carryCapacity[unit] > 0 && HasPower(_owner[killer], CivPowers.Bondservants))
        {
            int centre = TownCentreOf(_owner[killer]);
            if (centre >= 0 && CitizenTypeFor(centre) is { } citizen)
            {
                int spawned = SpawnBeside(centre, citizen);
                ApplyInnovation(spawned);
            }
        }

        ReissueEquipment(unit, victimOwner);
        if (!SpawnSurvivors(unit, victimOwner) && _survivorTypes.Count == 0
            && _buildingTypes.ContainsKey(_typeId[unit]) && _buildLeft[unit] == 0 && HasPower(victimOwner, CivPowers.GardeNationale) && (unit + Tick) % 2 == 0)
        {
            UnitType? cheapest = null;
            int cheapestPrice = int.MaxValue;
            foreach (UnitType type in _unitTypes.Values)
            {
                int price = type.Wood + type.Stone + type.Food + type.Gold;
                if (type.CarryCapacity == 0 && type.Stats.AttackDamage > 0 && type.SpeedPerSecond > Fix64.Zero
                    && IsTypeAvailable(victimOwner, type.TypeId) && price < cheapestPrice)
                {
                    cheapest = type;
                    cheapestPrice = price;
                }
            }

            if (cheapest is { } guard)
            {
                int spawned = SpawnBeside(unit, guard);
                ApplyInnovation(spawned);
            }
        }
    }

    /// <summary>The citizen type a town centre trains, if any.</summary>
    private UnitType? CitizenTypeFor(int centre)
    {
        foreach (UnitType type in _unitTypes.Values)
        {
            if (type.CarryCapacity > 0 && type.TrainedAtTypeId == _typeId[centre])
            {
                return type;
            }
        }

        return null;
    }

    private void MixPowerState(Action<long> mix)
    {
        MixMorePowerState(mix);
        foreach ((int player, CivPowers powers) in _civPowers)
        {
            mix(player);
            mix((long)powers);
        }

        foreach (((int player, int power), int ready) in _powerReadyAt)
        {
            mix(player);
            mix(power);
            mix(ready);
        }

        foreach (SortedDictionary<int, int> table in new[] { _drillUntil, _tiredUntil })
        {
            mix(table.Count);
            foreach ((int key, int until) in table)
            {
                mix(key);
                mix(until);
            }
        }
    }
}
