namespace OpenEDMW.Sim;

/// <summary>What part an animal plays in a herd nation.</summary>
public enum HerdRole
{
    /// <summary>The Ox: the herd's home. It grazes for food and gestates every other animal, another Ox too.</summary>
    Leader = 0,

    /// <summary>Grass eaters: two of a kind grazing side by side make a young one and leave the ground bare.</summary>
    Grazer = 1,

    /// <summary>A grazer that lays alone (the chicken): slower than a pair, but needs no partner.</summary>
    Layer = 2,

    /// <summary>Meat eaters: they do not graze; every few kills a young one is born beside the hunter.</summary>
    Predator = 3,

    /// <summary>Sea animals: two of a kind idle in the water multiply, slowly, and the grass is left alone.</summary>
    Swimmer = 4,

    /// <summary>Dogs: they neither graze nor hunt for young, but grazers near them breed faster.</summary>
    Guardian = 5,

    /// <summary>Birds: two of a kind resting or circling side by side have young, slowly; no grass is used.</summary>
    Nester = 6,
}

/// <summary>What sets one animal apart in a fight or on the move. Several can be combined.</summary>
[Flags]
public enum HerdTrait
{
    /// <summary>Nothing special.</summary>
    None = 0,

    /// <summary>Takes less harm for every other animal of its kind close by (sheep).</summary>
    Flock = 1 << 0,

    /// <summary>Bites harder for every other animal of its kind close by (wolves).</summary>
    Pack = 1 << 1,

    /// <summary>The first blow after a run of a few tiles lands with triple force (elk).</summary>
    Charge = 1 << 2,

    /// <summary>Bounds at a target a few tiles off at three times its speed; the first blow is doubled (tigers).</summary>
    Pounce = 1 << 3,

    /// <summary>Heals slowly when it has not fought for a while (bears).</summary>
    Regenerate = 1 << 4,

    /// <summary>Its blow also hits every other enemy right beside the target, at half strength (horses).</summary>
    Kick = 1 << 5,

    /// <summary>Its blow also hits up to two more enemies beside the target, at two thirds (bears).</summary>
    Swipe = 1 << 6,

    /// <summary>Its blow throws the target a tile back and spoils the target's swing (goats).</summary>
    Headbutt = 1 << 7,

    /// <summary>Hits harder the more it is hurt, up to double (wild pigs).</summary>
    Rage = 1 << 8,

    /// <summary>Bolts when badly hurt, now and then (deer).</summary>
    Skittish = 1 << 9,

    /// <summary>Slopes do not slow it (goats).</summary>
    SureFooted = 1 << 10,

    /// <summary>Goes on land and in water alike (walruses).</summary>
    Amphibious = 1 << 11,

    /// <summary>Grazers close by breed half as fast again (dogs).</summary>
    Herding = 1 << 12,

    /// <summary>Double damage to buildings (wild pigs root under them).</summary>
    Wrecker = 1 << 13,

    /// <summary>Lives in water only.</summary>
    Aquatic = 1 << 14,

    /// <summary>Small, timid animals that wolves and bears must eat to have young (chickens, sheep, goats, deer).</summary>
    Prey = 1 << 15,

    /// <summary>Pecks grass for food while it grazes, a little at a time (chickens).</summary>
    Forager = 1 << 16,

    /// <summary>Fights only what flies: planes, kites, balloons and other birds (eagles, falcons).</summary>
    AntiAir = 1 << 17,
}

/// <summary>How one kind of animal of a herd nation lives.</summary>
/// <param name="TypeId">Object type of the animal; its stats, food price and gestation time are its <see cref="UnitType"/>.</param>
/// <param name="Role">What it does for the herd.</param>
/// <param name="Traits">What sets it apart.</param>
/// <param name="BreedSeconds">Seconds of grazing (or idling in water) until it can have young; 0 for never.</param>
/// <param name="KillsToBreed">For predators: kills until a young one is born; 0 for never.</param>
/// <param name="CarcassFood">Food its carcass holds for other nations' citizens to gather when it dies on land; 0 for none.</param>
public sealed record HerdAnimal(int TypeId, HerdRole Role, HerdTrait Traits, int BreedSeconds, int KillsToBreed = 0, int CarcassFood = 0);

/// <summary>
/// Herd nations: players whose people are animals. They never advance an epoch and gather
/// nothing. The Ox grazes for food and gestates the other animals with it; grazers breed in
/// pairs, which leaves the grass bare until it grows back; predators breed by killing; sea
/// animals multiply slowly in the water. All numbers here are my guesses.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Food an Ox puts in the stockpile for each second it grazes: 60 a minute, about what two
    /// citizens bring in. It was 3 (180 a minute from the first second, with nobody at work),
    /// and a computer herd had 17 animals at two minutes against a nation's 7 to 9 citizens.
    /// </summary>
    public const int OxFoodPerSecond = 1;

    /// <summary>Seconds an Ox grazes one tile before it is bare.</summary>
    public const int OxSecondsPerTile = 10;

    /// <summary>Seconds until bare ground is grass again.</summary>
    public const int RegrowSeconds = 45;

    /// <summary>Room for animals that each Ox gives its player.</summary>
    public const int HerdRoomPerOx = 20;

    /// <summary>How far, in tiles, a partner may graze to breed.</summary>
    private static readonly Fix64 PartnerReach = Fix64.FromInt(2);

    /// <summary>How far, in tiles, sea animals find a partner.</summary>
    private static readonly Fix64 SwimPartnerReach = Fix64.FromInt(3);

    /// <summary>How far, in tiles, a dog's herding reaches.</summary>
    private static readonly Fix64 HerdingReach = Fix64.FromInt(5);

    /// <summary>How far, in tiles, flock and pack count their kind.</summary>
    private static readonly Fix64 KinReach = Fix64.FromInt(3);

    /// <summary>Tiles of running before a charge.</summary>
    private static readonly Fix64 ChargeRun = Fix64.FromInt(3);

    /// <summary>Farthest a pounce starts from, in tiles.</summary>
    private static readonly Fix64 PounceReach = Fix64.FromInt(6);

    private const int PounceTicks = 15;
    private const int PounceCooldownTicks = 12 * TicksPerSecond;
    private const int BoltCooldownTicks = 8 * TicksPerSecond;
    private const int RegenerateQuietTicks = 5 * TicksPerSecond;
    private const int WanderIntervalTicks = 20;
    private const int WanderRadius = 6;
    private const int SeaSearchRadius = 12;

    private readonly SortedSet<int> _herdPlayers = new();
    private readonly SortedDictionary<int, HerdAnimal> _herdAnimals = new();
    private readonly SortedDictionary<int, int> _breedProgress = new();
    private readonly SortedDictionary<int, int> _grazeTicks = new();
    private readonly SortedDictionary<int, int> _kills = new();
    private readonly SortedDictionary<int, Fix64> _runLength = new();
    private readonly SortedDictionary<int, int> _pounceUntil = new();
    private readonly SortedDictionary<int, int> _pounceReady = new();
    private readonly SortedDictionary<int, int> _boltReady = new();
    private readonly SortedDictionary<int, int> _lastHurt = new();
    private readonly SortedSet<int> _firstBlowBonus = new();
    private int[]? _barrenUntil;
    private int[]? _tileEaten;
    private bool[]? _grassAllowed;
    private NavGrid? _waterGrid;
    private NavGrid? _shoreGrid;
    private int _births;

    /// <summary>Animals born so far, by breeding, laying or a hunter's kills (not by the Ox).</summary>
    public int HerdBirths => _births;

    /// <summary>Makes a player a herd nation. Their animals take the stats of their <see cref="UnitType"/>s.</summary>
    public void SetHerdPlayer(int player)
    {
        _herdPlayers.Add(player);
        while (_epochs.Count <= player)
        {
            _epochs.Add(0);
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _unitTypes.TryGetValue(_typeId[unit], out UnitType type) && _herdAnimals.ContainsKey(type.TypeId))
            {
                // The animals on the map at the start take the herd's numbers, not the object table's.
                Restat(unit, type);
            }
        }
    }

    /// <summary>Takes resources out of a player's stockpile, as far as there are any; for the herd's start, which is food only.</summary>
    public void TakeFromStockpile(int player, ResourceKind kind, int amount)
    {
        if ((uint)player < (uint)_stockpiles.Count && amount > 0)
        {
            _stockpiles[player][(int)kind] = Math.Max(0, _stockpiles[player][(int)kind] - amount);
        }
    }

    /// <summary>True for a herd nation.</summary>
    public bool IsHerdPlayer(int player) => _herdPlayers.Contains(player);

    /// <summary>Tells the world how one kind of animal of the herd nations lives.</summary>
    public void DefineHerdAnimal(HerdAnimal animal) => _herdAnimals[animal.TypeId] = animal;

    /// <summary>How a kind of animal lives, or null when it is not a herd animal.</summary>
    public HerdAnimal? GetHerdAnimal(int typeId) => _herdAnimals.TryGetValue(typeId, out HerdAnimal? animal) ? animal : null;

    /// <summary>
    /// Which cells can grow grass (row by row, the size of <see cref="Grid"/>). Without this every
    /// cell that land units can walk on is grass.
    /// </summary>
    public void SetGrass(bool[] grassy)
    {
        if (grassy.Length != Grid.Width * Grid.Height)
        {
            throw new ArgumentException("The grass map must have one value per cell of the grid.", nameof(grassy));
        }

        _grassAllowed = (bool[])grassy.Clone();
    }

    /// <summary>The cells sea animals swim in, and those that amphibious animals use (land and water).</summary>
    public void SetWaterGrids(NavGrid water, NavGrid landAndWater)
    {
        _waterGrid = water;
        _shoreGrid = landAndWater;
    }

    /// <summary>True when a cell has grass on it now.</summary>
    public bool IsGrass(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Grid.Width || y >= Grid.Height)
        {
            return false;
        }

        int cell = (y * Grid.Width) + x;
        bool allowed = _grassAllowed is null ? Grid.IsWalkable(x, y) : _grassAllowed[cell];
        return allowed && (_barrenUntil is null || _barrenUntil[cell] <= Tick);
    }

    /// <summary>True when a cell was grazed bare and has not grown back yet.</summary>
    public bool IsBarren(int x, int y) =>
        _barrenUntil is not null && x >= 0 && y >= 0 && x < Grid.Width && y < Grid.Height && _barrenUntil[(y * Grid.Width) + x] > Tick;

    /// <summary>Every bare cell with the tick it grows back, row by row.</summary>
    public IEnumerable<(int X, int Y, int RegrowTick)> BarrenCells()
    {
        if (_barrenUntil is null)
        {
            yield break;
        }

        for (int cell = 0; cell < _barrenUntil.Length; cell++)
        {
            if (_barrenUntil[cell] > Tick)
            {
                yield return (cell % Grid.Width, cell / Grid.Width, _barrenUntil[cell]);
            }
        }
    }

    /// <summary>How far an animal is towards its next young, in thousandths; 0 for others.</summary>
    public int GetBreedProgressPermille(int unitId)
    {
        if (!IsAlive(unitId) || !_herdAnimals.TryGetValue(_typeId[unitId], out HerdAnimal? animal))
        {
            return 0;
        }

        if (animal.Role == HerdRole.Predator || animal.KillsToBreed > 0 && animal.BreedSeconds <= 0)
        {
            return animal.KillsToBreed <= 0 ? 0 : Math.Min(1000, _kills.GetValueOrDefault(unitId) * 1000 / animal.KillsToBreed);
        }

        int needed = BreedTicksFor(unitId, animal);
        return needed <= 0 ? 0 : Math.Min(1000, (int)(_breedProgress.GetValueOrDefault(unitId) * 1000L / needed));
    }

    /// <summary>True while an animal stands grazing on grass.</summary>
    public bool IsGrazing(int unitId) =>
        IsAlive(unitId) && _herdAnimals.TryGetValue(_typeId[unitId], out HerdAnimal? animal)
        && animal.Role is HerdRole.Leader or HerdRole.Grazer or HerdRole.Layer
        && IsQuietAnimal(unitId) && IsGrass(_x[unitId].FloorToInt(), _y[unitId].FloorToInt());

    /// <summary>
    /// Whether the animal leader <paramref name="maker"/> can gestate a type now: sea animals need
    /// water close by.
    /// </summary>
    public bool CanGestate(int maker, int typeId)
    {
        if (!_herdAnimals.TryGetValue(typeId, out HerdAnimal? animal) || !IsAlive(maker))
        {
            return true;
        }

        return (animal.Traits & HerdTrait.Aquatic) == 0 || _waterGrid is null
            || _waterGrid.TryFindNearestWalkable(_x[maker].FloorToInt(), _y[maker].FloorToInt(), SeaSearchRadius, out _, out _);
    }

    /// <summary>Room for animals: <see cref="HerdRoomPerOx"/> for each living Ox.</summary>
    private int HerdCapacity(int player)
    {
        int room = 0;
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal) && animal.Role == HerdRole.Leader)
            {
                room += HerdRoomPerOx;
            }
        }

        return room;
    }

    /// <summary>The ground a unit moves on: water for sea animals, both for amphibious ones, land for everyone else.</summary>
    private NavGrid GridOf(int unit)
    {
        if (_shipTypes.Count > 0 && _waterGrid is not null && _shipTypes.Contains(_typeId[unit]))
        {
            // Ships sail on the water only.
            return _waterGrid;
        }

        if (_swimmerTypes.Count > 0 && _shoreGrid is not null && _swimmerTypes.ContainsKey(_typeId[unit]))
        {
            // Swimmers and amphibious vehicles: land and water alike.
            return _shoreGrid;
        }

        if ((_typePass.Count > 0 || _humanTypes.Count > 0) && RoughGridOf(unit) is { } rough)
        {
            // Climbers and those who cross forests.
            return rough;
        }

        if (_herdAnimals.Count == 0 || !_herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal))
        {
            return Grid;
        }

        if ((animal.Traits & HerdTrait.Aquatic) != 0 && _waterGrid is not null)
        {
            return _waterGrid;
        }

        return (animal.Traits & HerdTrait.Amphibious) != 0 && _shoreGrid is not null ? _shoreGrid : Grid;
    }

    /// <summary>Most of a herd's room, in percent, one kind fills by breeding; the Ox can still gestate more.</summary>
    public const int BreedSharePercent = 40;

    /// <summary>
    /// True when an animal's kind already fills <see cref="BreedSharePercent"/> of its herd's room:
    /// then it has no more young, so one fast breeder cannot crowd out the rest of the herd.
    /// </summary>
    private bool IsKindCrowded(int unit)
    {
        int kind = 0;
        for (int other = 0; other < _alive.Count; other++)
        {
            kind += _alive[other] && _owner[other] == _owner[unit] && _typeId[other] == _typeId[unit] ? 1 : 0;
        }

        return kind * 100 >= HerdCapacity(_owner[unit]) * BreedSharePercent;
    }

    /// <summary>True for the Ox: a new one is born even when the herd is full, since it brings the room with it.</summary>
    private bool IsHerdLeaderType(int typeId) =>
        _herdAnimals.Count > 0 && _herdAnimals.TryGetValue(typeId, out HerdAnimal? animal) && animal.Role == HerdRole.Leader;

    /// <summary>True for animals that slopes do not slow.</summary>
    private bool IgnoresSlope(int unit) => HasTrait(unit, HerdTrait.SureFooted) || HasTrait(unit, HerdTrait.Aquatic);

    private bool HasTrait(int unit, HerdTrait trait) =>
        _herdAnimals.Count > 0 && _herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal) && (animal.Traits & trait) != 0;

    private static int BreedTicksOf(HerdAnimal animal) => animal.BreedSeconds * TicksPerSecond;

    /// <summary>
    /// Animals of a herd that make its young come slower by their own number of breeding times
    /// (my choice). Without it every pair bred on its own clock and a herd doubled about every
    /// minute: a computer herd had 19 animals at two minutes and had wiped out two nations by
    /// ten, while a Town Centre trains a citizen in 45 seconds. With it a herd tops out near
    /// three young a minute, however large it grows.
    /// </summary>
    public const int HerdCrowding = 3;

    /// <summary>Each herd player's animals, counted at the start of the tick's herd step.</summary>
    private readonly Dictionary<int, int> _herdSize = new();

    /// <summary>Ticks to an animal's next young: slower as the herd grows; Fertile Herds takes a quarter off.</summary>
    private int BreedTicksFor(int unit, HerdAnimal animal)
    {
        int ticks = BreedTicksOf(animal) * (HerdCrowding + _herdSize.GetValueOrDefault(_owner[unit])) / HerdCrowding;
        return HasResearched(_owner[unit], HerdResearch.FertileHerds) ? ticks * 3 / 4 : ticks;
    }

    /// <summary>Counts each herd player's animals for <see cref="BreedTicksFor"/>.</summary>
    private void CountHerds()
    {
        _herdSize.Clear();
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _herdPlayers.Contains(_owner[unit]) && _herdAnimals.ContainsKey(_typeId[unit]))
            {
                _herdSize[_owner[unit]] = _herdSize.GetValueOrDefault(_owner[unit]) + 1;
            }
        }
    }

    private void Restat(int unit, UnitType type)
    {
        UnitStats stats = type.Stats;
        int hitPoints = Math.Max(1, stats.HitPoints);
        _hitPoints[unit] = hitPoints;
        _maxHitPoints[unit] = hitPoints;
        _attackDamage[unit] = Math.Max(0, stats.AttackDamage);
        _attackRange[unit] = Fix64.Max(MeleeReach, stats.AttackRange);
        _sightRange[unit] = Fix64.Max(Fix64.Zero, stats.SightRange);
        _cooldownTicks[unit] = Math.Max(1, stats.AttackCooldownTicks);
        _windupTicks[unit] = Math.Max(0, stats.AttackWindupTicks);
        _speedPerTick[unit] = Fix64.Max(Fix64.Zero, type.SpeedPerSecond) / Fix64.FromInt(TicksPerSecond);
    }

    /// <summary>An animal stands still with nothing to do: no walk, no fight.</summary>
    private bool IsQuietAnimal(int unit) =>
        !IsMoving(unit) && _target[unit] < 0 && _swingLeft[unit] == 0 && !IsFlying(unit);

    /// <summary>One tick of herd life: grazing, breeding, wandering to fresh grass and the animals' fighting habits.</summary>
    private void StepHerds()
    {
        if (_herdPlayers.Count == 0)
        {
            return;
        }

        if (_barrenUntil is null)
        {
            _barrenUntil = new int[Grid.Width * Grid.Height];
            _tileEaten = new int[Grid.Width * Grid.Height];
        }

        CountHerds();
        int count = _alive.Count;
        for (int unit = 0; unit < count; unit++)
        {
            if (!_alive[unit] || !_herdPlayers.Contains(_owner[unit]) || !_herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal))
            {
                continue;
            }

            StepHabits(unit, animal);
            switch (animal.Role)
            {
                case HerdRole.Leader:
                    GrazeForFood(unit);
                    break;
                case HerdRole.Grazer:
                case HerdRole.Layer:
                    GrazeToBreed(unit, animal);
                    break;
                case HerdRole.Swimmer:
                case HerdRole.Nester:
                    SwimToBreed(unit, animal);
                    break;
            }

            if (_alive[unit] && _autoBreed.Contains(unit))
            {
                SeekMate(unit, animal);
            }
        }
    }

    /// <summary>Charges, pounces, bolting and healing.</summary>
    private void StepHabits(int unit, HerdAnimal animal)
    {
        HerdTrait traits = animal.Traits;
        if ((traits & HerdTrait.Charge) != 0)
        {
            if (IsMoving(unit))
            {
                _runLength[unit] = _runLength.GetValueOrDefault(unit) + StepOf(unit);
            }
            else if (_target[unit] < 0)
            {
                _runLength.Remove(unit);
            }
        }

        if ((traits & HerdTrait.Pounce) != 0)
        {
            int target = _target[unit];
            if (target >= 0 && _alive[target] && _swingLeft[unit] == 0 && Tick >= _pounceReady.GetValueOrDefault(unit))
            {
                Fix64 gap = new FixVector2(DeltaX(_x[unit], _x[target]), DeltaY(_y[unit], _y[target])).Length - _radius[target];
                if (gap > _attackRange[unit] + Fix64.One && gap <= PounceReach)
                {
                    _pounceUntil[unit] = Tick + PounceTicks;
                    _pounceReady[unit] = Tick + PounceCooldownTicks;
                    _firstBlowBonus.Add(unit);
                }
            }
        }

        if ((traits & HerdTrait.Skittish) != 0 && _target[unit] >= 0 && _alive[_target[unit]]
            && _hitPoints[unit] * 2 < _maxHitPoints[unit] && Tick >= _boltReady.GetValueOrDefault(unit))
        {
            // Badly hurt, a deer bolts from what it was fighting.
            _boltReady[unit] = Tick + BoltCooldownTicks;
            int from = _target[unit];
            _target[unit] = -1;
            _swingLeft[unit] = 0;
            RunFrom(unit, from);
        }

        if ((traits & HerdTrait.Regenerate) != 0 && (Tick + unit) % TicksPerSecond == 0
            && Tick - _lastHurt.GetValueOrDefault(unit, -RegenerateQuietTicks) >= RegenerateQuietTicks
            && Tick - _lastAttackTick[unit] >= RegenerateQuietTicks)
        {
            _hitPoints[unit] = Math.Min(_maxHitPoints[unit], _hitPoints[unit] + Math.Max(1, _maxHitPoints[unit] / 100));
        }
    }

    /// <summary>The Ox: food while it grazes; the tile goes bare after a while and it moves on.</summary>
    private void GrazeForFood(int unit)
    {
        if (!IsQuietAnimal(unit))
        {
            return;
        }

        int x = _x[unit].FloorToInt();
        int y = _y[unit].FloorToInt();
        if (!IsGrass(x, y))
        {
            WanderToGrass(unit);
            return;
        }

        int ticks = _grazeTicks.GetValueOrDefault(unit) + 1;
        if (ticks < TicksPerSecond)
        {
            _grazeTicks[unit] = ticks;
            return;
        }

        _grazeTicks[unit] = 0;
        AddToStockpile(_owner[unit], ResourceKind.Food, OxFoodPerSecond + (HasResearched(_owner[unit], HerdResearch.RichPastures) ? 1 : 0));
        int cell = (y * Grid.Width) + x;
        _tileEaten![cell]++;
        if (_tileEaten[cell] >= OxSecondsPerTile)
        {
            MakeBarren(x, y, _owner[unit]);
        }
    }

    /// <summary>Grazers: time on grass brings young, from a pair (or alone for layers); the ground they stand on goes bare.</summary>
    private void GrazeToBreed(int unit, HerdAnimal animal)
    {
        if (!IsQuietAnimal(unit))
        {
            return;
        }

        int x = _x[unit].FloorToInt();
        int y = _y[unit].FloorToInt();
        if (!IsGrass(x, y))
        {
            WanderToGrass(unit);
            return;
        }

        if ((animal.Traits & HerdTrait.Forager) != 0)
        {
            Forage(unit, x, y);
        }

        int needed = BreedTicksFor(unit, animal);
        if (needed <= 0)
        {
            return;
        }

        // Two ticks of progress a tick, three with a dog close by: herding makes breeding half as fast again.
        int progress = _breedProgress.GetValueOrDefault(unit) + (IsHerded(unit) ? 3 : 2);
        if (progress < needed * 2)
        {
            _breedProgress[unit] = progress;
            return;
        }

        _breedProgress[unit] = needed * 2;
        if (!HasRoomForOneMore(_owner[unit]) || IsKindCrowded(unit))
        {
            return;
        }

        if (animal.Role == HerdRole.Layer)
        {
            _breedProgress[unit] = 0;
            MakeBarren(x, y, _owner[unit]);
            Bear(unit, animal.TypeId);
            return;
        }

        int partner = FindPartner(unit, PartnerReach, needOnGrass: true);
        if (partner < 0)
        {
            return;
        }

        _breedProgress[unit] = 0;
        _breedProgress[partner] = 0;
        MakeBarren(x, y, _owner[unit]);
        MakeBarren(_x[partner].FloorToInt(), _y[partner].FloorToInt(), _owner[unit]);
        Bear(unit, animal.TypeId);
    }

    /// <summary>Sea animals: two of a kind idling in the water multiply, slowly; no grass is used.</summary>
    private void SwimToBreed(int unit, HerdAnimal animal)
    {
        if (!(animal.Role == HerdRole.Nester ? IsRestingBird(unit) : IsQuietAnimal(unit)) || animal.BreedSeconds <= 0)
        {
            return;
        }

        int progress = _breedProgress.GetValueOrDefault(unit) + 1;
        int needed = BreedTicksFor(unit, animal);
        if (progress < needed)
        {
            _breedProgress[unit] = progress;
            return;
        }

        _breedProgress[unit] = needed;
        if (!HasRoomForOneMore(_owner[unit]) || IsKindCrowded(unit))
        {
            return;
        }

        int partner = FindPartner(unit, animal.Role == HerdRole.Nester ? NestPartnerReach : SwimPartnerReach, needOnGrass: false);
        if (partner < 0)
        {
            return;
        }

        _breedProgress[unit] = 0;
        _breedProgress[partner] = 0;
        Bear(unit, animal.TypeId);
    }

    /// <summary>A quiet animal of the same kind and player close by, nearest first (lowest id on a tie); -1 when none.</summary>
    private int FindPartner(int unit, Fix64 reach, bool needOnGrass)
    {
        int found = -1;
        Fix64 best = reach * reach;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (other == unit || !_alive[other] || _owner[other] != _owner[unit] || _typeId[other] != _typeId[unit] || !(IsQuietAnimal(other) || IsRestingBird(other)))
            {
                continue;
            }

            if (needOnGrass && !IsGrass(_x[other].FloorToInt(), _y[other].FloorToInt()))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[unit], _x[other]);
            Fix64 dy = DeltaY(_y[unit], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (squared <= best && (found < 0 || squared < best))
            {
                best = squared;
                found = other;
            }
        }

        return found;
    }

    /// <summary>True when a dog of the animal's player is close by.</summary>
    private bool IsHerded(int unit) => CountNear(unit, HerdingReach, other => HasTrait(other, HerdTrait.Herding)) > 0;

    /// <summary>Living units of the same player within reach that match, the unit itself left out.</summary>
    private int CountNear(int unit, Fix64 reach, Func<int, bool> matches)
    {
        int count = 0;
        Fix64 limit = reach * reach;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (other == unit || !_alive[other] || _owner[other] != _owner[unit])
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[unit], _x[other]);
            Fix64 dy = DeltaY(_y[unit], _y[other]);
            if ((dx * dx) + (dy * dy) <= limit && matches(other))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>A grazer on bare ground walks to the nearest grass now and then.</summary>
    private void WanderToGrass(int unit)
    {
        if ((Tick + unit) % WanderIntervalTicks != 0)
        {
            return;
        }

        int x = _x[unit].FloorToInt();
        int y = _y[unit].FloorToInt();
        int region = Grid.GetRegion(x, y);
        for (int radius = 1; radius <= WanderRadius; radius++)
        {
            // Start each ring on a different side for each animal, so a herd spreads out.
            int start = (unit * 3) % (radius * 8);
            for (int step = 0; step < radius * 8; step++)
            {
                (int dx, int dy) = RingCell(radius, (start + step) % (radius * 8));
                int cx = x + dx;
                int cy = y + dy;
                if (IsGrass(cx, cy) && Grid.IsWalkable(cx, cy) && (region < 0 || Grid.GetRegion(cx, cy) == region))
                {
                    TryPathTo(unit, cx, cy);
                    return;
                }
            }
        }
    }

    /// <summary>The cell at a place along the square ring of a radius, going round from the top left corner.</summary>
    private static (int X, int Y) RingCell(int radius, int place)
    {
        int side = radius * 2;
        int edge = place / side;
        int along = place % side;
        return edge switch
        {
            0 => (-radius + along, -radius),
            1 => (radius, -radius + along),
            2 => (radius - along, radius),
            _ => (-radius, radius - along),
        };
    }

    private void MakeBarren(int x, int y, int grazer)
    {
        if (_barrenUntil is null || x < 0 || y < 0 || x >= Grid.Width || y >= Grid.Height)
        {
            return;
        }

        // Rich Pastures: the herd's grazing grounds grow back twice as fast.
        int cell = (y * Grid.Width) + x;
        int regrow = RegrowSeconds * TicksPerSecond;
        _barrenUntil[cell] = Tick + (HasResearched(grazer, HerdResearch.RichPastures) ? regrow / 2 : regrow);
        _tileEaten![cell] = 0;
    }

    /// <summary>A young one of a kind is born beside a parent.</summary>
    private int Bear(int parent, int typeId)
    {
        if (!_unitTypes.TryGetValue(typeId, out UnitType type))
        {
            return -1;
        }

        NavGrid grid = GridOf(parent);
        int cellX = _x[parent].FloorToInt();
        int cellY = _y[parent].FloorToInt();
        FixVector2 at = new(_x[parent], _y[parent]);
        int skip = _births % 8;
        bool found = false;
        for (int radius = 1; radius <= 3 && !found; radius++)
        {
            for (int place = 0; place < radius * 8 && !found; place++)
            {
                (int dx, int dy) = RingCell(radius, (place + skip) % (radius * 8));
                if (grid.IsWalkable(cellX + dx, cellY + dy))
                {
                    at = NavGrid.CellCenter(cellX + dx, cellY + dy);
                    found = true;
                }
            }
        }

        _births++;
        int born = SpawnUnit(_owner[parent], typeId, at, type.SpeedPerSecond, type.Stats);
        OnAircraftMade(born, -1);
        ApplyBoosts(born);
        if (_autoBreed.Contains(parent))
        {
            // Young of an auto-breeding parent breed by themselves too.
            _autoBreed.Add(born);
        }

        return born;
    }

    /// <summary>After the Ox gestates one: sea animals are put in the nearest water.</summary>
    private void OnHerdBorn(int born, int maker)
    {
        if (!_herdAnimals.TryGetValue(_typeId[born], out HerdAnimal? animal) || (animal.Traits & HerdTrait.Aquatic) == 0 || _waterGrid is null)
        {
            return;
        }

        int fromX = maker >= 0 ? _x[maker].FloorToInt() : _x[born].FloorToInt();
        int fromY = maker >= 0 ? _y[maker].FloorToInt() : _y[born].FloorToInt();
        if (_waterGrid.TryFindNearestWalkable(fromX, fromY, SeaSearchRadius, out int waterX, out int waterY))
        {
            FixVector2 at = NavGrid.CellCenter(waterX, waterY);
            _x[born] = at.X;
            _y[born] = at.Y;
        }
    }

    /// <summary>A herd animal's blow: pack, charge, pounce, rage and wrecking make it harder.</summary>
    private int HerdBlow(int unit, int target, int blow)
    {
        if (_herdAnimals.Count == 0 || !_herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal) || !_herdPlayers.Contains(_owner[unit]))
        {
            return blow;
        }

        HerdTrait traits = animal.Traits;
        int percent = 100;
        if ((traits & HerdTrait.Pack) != 0)
        {
            int kin = CountNear(unit, KinReach, other => _typeId[other] == _typeId[unit]);
            percent += 15 * Math.Min(4, kin);
        }

        if ((traits & HerdTrait.Rage) != 0 && _maxHitPoints[unit] > 0)
        {
            percent += 100 * (_maxHitPoints[unit] - _hitPoints[unit]) / _maxHitPoints[unit];
        }

        if ((traits & HerdTrait.Wrecker) != 0 && _buildingTypes.ContainsKey(_typeId[target]))
        {
            percent *= 2;
        }

        if ((traits & HerdTrait.Charge) != 0 && _runLength.GetValueOrDefault(unit) >= ChargeRun)
        {
            percent *= 3;
        }

        _runLength.Remove(unit);
        if (_firstBlowBonus.Remove(unit))
        {
            percent *= 2;
        }

        return (int)((long)blow * percent / 100);
    }

    /// <summary>What follows a herd animal's blow: kicks and swipes hit those beside the target, a headbutt throws it back.</summary>
    private void AfterHerdBlow(int unit, int target, int blow)
    {
        if (_herdAnimals.Count == 0 || !_herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal) || !_herdPlayers.Contains(_owner[unit]))
        {
            return;
        }

        HerdTrait traits = animal.Traits;
        if ((traits & (HerdTrait.Kick | HerdTrait.Swipe)) != 0)
        {
            bool kick = (traits & HerdTrait.Kick) != 0;
            int extra = kick ? int.MaxValue : 2;
            int splash = kick ? blow / 2 : blow * 2 / 3;
            Fix64 reach = Fix64.FromRatio(6, 5);
            for (int other = 0; other < _alive.Count && extra > 0 && splash > 0; other++)
            {
                if (other == target || other == unit || !_alive[other] || _owner[other] == NeutralPlayer || AreAllies(_owner[other], _owner[unit]))
                {
                    continue;
                }

                Fix64 dx = DeltaX(_x[target], _x[other]);
                Fix64 dy = DeltaY(_y[target], _y[other]);
                Fix64 limit = reach + _radius[other];
                if ((dx * dx) + (dy * dy) <= limit * limit)
                {
                    extra--;
                    Damage(other, splash);
                }
            }
        }

        if ((traits & HerdTrait.Headbutt) != 0 && _alive[target] && !_buildingTypes.ContainsKey(_typeId[target]) && _speedPerTick[target] > Fix64.Zero && !IsFlying(target))
        {
            var away = new FixVector2(DeltaX(_x[unit], _x[target]), DeltaY(_y[unit], _y[target]));
            Fix64 length = away.Length;
            if (length > Fix64.FromRatio(1, 100))
            {
                Fix64 newX = _x[target] + (away.X / length);
                Fix64 newY = _y[target] + (away.Y / length);
                if (GridOf(target).IsWalkable(newX.FloorToInt(), newY.FloorToInt()))
                {
                    _x[target] = newX;
                    _y[target] = newY;
                }
            }

            _swingLeft[target] = 0;
            _cooldownLeft[target] = Math.Max(_cooldownLeft[target], TicksPerSecond / 2);
        }
    }

    /// <summary>A herd animal is hit: a flock shares the harm.</summary>
    private int HerdDamageTaken(int unit, int amount)
    {
        if (_herdAnimals.Count == 0 || !_herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal) || !_herdPlayers.Contains(_owner[unit]))
        {
            return amount;
        }

        _lastHurt[unit] = Tick;
        if ((animal.Traits & HerdTrait.Flock) != 0)
        {
            int kin = Math.Min(4, CountNear(unit, KinReach, other => _typeId[other] == _typeId[unit]));
            amount = amount * (100 - (10 * kin)) / 100;
        }

        return Math.Max(amount > 0 ? 1 : 0, amount);
    }

    /// <summary>A hunter of a herd fed: after enough kills a young one is born beside it.</summary>
    private void OnHerdKill(int killer, int victim)
    {
        LeaveCarcass(victim);
        _eating.Remove(killer);

        // Hunters are fed only by small, timid animals: what else they kill does not bring young.
        if (killer < 0 || killer >= _alive.Count || !_alive[killer] || !_herdPlayers.Contains(_owner[killer])
            || !_herdAnimals.TryGetValue(_typeId[killer], out HerdAnimal? animal) || animal.KillsToBreed <= 0
            || _buildingTypes.ContainsKey(_typeId[victim]) || !IsPreyType(_typeId[victim]))
        {
            return;
        }

        int kills = _kills.GetValueOrDefault(killer) + 1;
        if (kills >= animal.KillsToBreed && HasRoomForOneMore(_owner[killer]) && !IsKindCrowded(killer))
        {
            _kills[killer] = 0;
            Bear(killer, animal.TypeId);
            return;
        }

        _kills[killer] = Math.Min(kills, animal.KillsToBreed);
    }

    /// <summary>A pouncing animal runs at three times its speed.</summary>
    private Fix64 HerdStep(int unit, Fix64 step) =>
        _pounceUntil.Count > 0 && _pounceUntil.TryGetValue(unit, out int until) && Tick < until ? step * Fix64.FromInt(3) : step;

    private void MixHerdState(Action<long> mix)
    {
        mix(_herdPlayers.Count);
        foreach (int player in _herdPlayers)
        {
            mix(player);
        }

        mix(_births);
        foreach (SortedDictionary<int, int> table in new[] { _breedProgress, _grazeTicks, _kills, _pounceUntil, _pounceReady, _boltReady, _lastHurt })
        {
            mix(table.Count);
            foreach ((int key, int value) in table)
            {
                mix(key);
                mix(value);
            }
        }

        foreach ((int key, Fix64 value) in _runLength)
        {
            mix(key);
            mix(value.Raw);
        }

        foreach (int unit in _firstBlowBonus)
        {
            mix(unit);
        }

        MixHerdLife(mix);

        if (_barrenUntil is not null && _tileEaten is not null)
        {
            for (int cell = 0; cell < _barrenUntil.Length; cell++)
            {
                if (_barrenUntil[cell] > Tick || _tileEaten[cell] > 0)
                {
                    mix(cell);
                    mix(_barrenUntil[cell]);
                    mix(_tileEaten[cell]);
                }
            }
        }
    }
}
