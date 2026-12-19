namespace OpenEDMW.Sim;

/// <summary>Numbers of the herd's own upgrades, kept well clear of the game's technology table.</summary>
public static class HerdResearch
{
    /// <summary>More hit points for every animal.</summary>
    public const int ThickHides = 90001;

    /// <summary>Harder blows for every animal.</summary>
    public const int HornsAndClaws = 90002;

    /// <summary>Every animal runs faster.</summary>
    public const int SwiftHooves = 90003;

    /// <summary>A quarter off every animal's time to its next young.</summary>
    public const int FertileHerds = 90004;

    /// <summary>The herd's grazing grounds grow back twice as fast, and each Ox eats an extra food a second.</summary>
    public const int RichPastures = 90005;

    /// <summary>The Ox carries its young a quarter less long.</summary>
    public const int ShortGestation = 90006;

    /// <summary>Every animal sees farther.</summary>
    public const int KeenSenses = 90007;
}

/// <summary>
/// The herd's daily life beyond grazing: auto-breeding (animals go to a mate by themselves,
/// hunters go after small animals to feed their young), chickens pecking food out of the grass,
/// birds that fight only what flies, carcasses that other nations gather for food, and the
/// Ox's Stampede. All numbers are my guesses.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Food a Stampede costs.</summary>
    public const int StampedeFood = 1000;

    /// <summary>Seconds before a herd can call another Stampede.</summary>
    public const int StampedeCooldownSeconds = 240;

    /// <summary>Seconds of pecking a chicken needs for one food.</summary>
    public const int ForageSecondsPerFood = 2;

    /// <summary>How far, in tiles, an auto-breeding animal looks for a mate.</summary>
    private static readonly Fix64 MateSearchReach = Fix64.FromInt(15);

    /// <summary>How far, in tiles, a hunter goes for one of its own herd's small animals.</summary>
    private static readonly Fix64 OwnPreyReach = Fix64.FromInt(10);

    /// <summary>How far, in tiles, birds find a mate.</summary>
    private static readonly Fix64 NestPartnerReach = Fix64.FromInt(4);

    /// <summary>Close enough, in tiles, for a hunter to eat one of its own herd.</summary>
    private static readonly Fix64 EatReach = Fix64.FromRatio(8, 5);

    /// <summary>A hunter leaves a kind of its own herd alone once fewer than this many are left.</summary>
    private const int OwnPreyKeep = 4;

    private const int SeekIntervalTicks = 20;

    private readonly SortedSet<int> _autoBreed = new();
    private readonly SortedDictionary<int, int> _eating = new();
    private readonly SortedDictionary<int, int> _forageTicks = new();
    private readonly SortedDictionary<int, int> _carcasses = new();
    private readonly SortedDictionary<int, int> _stampedeReady = new();
    private readonly List<int> _stampedeTypes = new();

    /// <summary>True when an animal breeds by itself.</summary>
    public bool IsAutoBreeding(int unitId) => _autoBreed.Contains(unitId);

    /// <summary>The kinds of animals, one entry each, that a Stampede brings; a kind listed twice comes twice.</summary>
    public void DefineStampede(IEnumerable<int> typeIds)
    {
        _stampedeTypes.Clear();
        _stampedeTypes.AddRange(typeIds);
    }

    /// <summary>How many animals a Stampede brings.</summary>
    public int StampedeSize => _stampedeTypes.Count;

    /// <summary>The tick from which a herd may call its next Stampede.</summary>
    public int GetStampedeReadyTick(int player) => _stampedeReady.GetValueOrDefault(player);

    /// <summary>The animal whose carcass a food node is, or -1 for any other node.</summary>
    public int GetCarcassUnit(int nodeId) => _carcasses.TryGetValue(nodeId, out int unit) ? unit : -1;

    /// <summary>Every carcass still on the ground: its node and the animal it was.</summary>
    public IEnumerable<(int Node, int Unit)> Carcasses()
    {
        foreach ((int node, int unit) in _carcasses)
        {
            yield return (node, unit);
        }
    }

    /// <summary>True when an animal's carcass still holds food.</summary>
    public bool HasCarcassLeft(int unitId)
    {
        foreach ((int node, int unit) in _carcasses)
        {
            if (unit == unitId)
            {
                return _nodeAmount[node] > 0;
            }
        }

        return false;
    }

    /// <summary>True for the small, timid animals that hunters must eat to have young.</summary>
    public bool IsPreyType(int typeId) =>
        _herdAnimals.TryGetValue(typeId, out HerdAnimal? animal) && (animal.Traits & HerdTrait.Prey) != 0;

    /// <summary>Birds of a herd go only for what flies; chickens fight nothing.</summary>
    private bool RefusesTarget(int attacker, int target) =>
        _herdAnimals.Count > 0 && _herdPlayers.Contains(_owner[attacker])
        && (HasTrait(attacker, HerdTrait.Forager) || (HasTrait(attacker, HerdTrait.AntiAir) && !IsFlying(target)));

    /// <summary>A bird with nothing to do: resting, or circling where it was left.</summary>
    private bool IsRestingBird(int unit) =>
        _target[unit] < 0 && _swingLeft[unit] == 0 && (!IsMoving(unit) || _circling.ContainsKey(unit));

    private void SetAutoBreed(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || !_herdAnimals.TryGetValue(_typeId[unit], out HerdAnimal? animal)
                || animal.Role == HerdRole.Leader)
            {
                continue;
            }

            if (command.TargetUnitId != 0)
            {
                _autoBreed.Add(unit);
            }
            else
            {
                _autoBreed.Remove(unit);
                _eating.Remove(unit);
            }
        }
    }

    /// <summary>
    /// An auto-breeding animal at rest goes to a mate of its kind when none is close; a hunter
    /// that still needs food for its young goes after a small animal.
    /// </summary>
    private void SeekMate(int unit, HerdAnimal animal)
    {
        if (animal.Role == HerdRole.Predator)
        {
            Hunt(unit, animal);
            return;
        }

        bool bird = animal.Role == HerdRole.Nester;
        if ((Tick + unit) % SeekIntervalTicks != 0 || animal.BreedSeconds <= 0 || !(bird ? IsRestingBird(unit) : IsQuietAnimal(unit)))
        {
            return;
        }

        bool grazer = animal.Role is HerdRole.Grazer or HerdRole.Layer;
        if (grazer && !IsGrass(_x[unit].FloorToInt(), _y[unit].FloorToInt()))
        {
            // Off the grass it wanders back first (see GrazeToBreed).
            return;
        }

        Fix64 reach = bird ? NestPartnerReach : animal.Role == HerdRole.Swimmer ? SwimPartnerReach : PartnerReach;
        if (animal.Role == HerdRole.Layer || FindPartner(unit, reach, needOnGrass: grazer) >= 0)
        {
            return;
        }

        int mate = FindPartner(unit, MateSearchReach, needOnGrass: grazer);
        if (mate < 0)
        {
            return;
        }

        // The one with the higher number walks, so two lone animals do not walk past each other.
        if (mate > unit && _autoBreed.Contains(mate))
        {
            return;
        }

        TryPathTo(unit, _x[mate].FloorToInt(), _y[mate].FloorToInt());
    }

    /// <summary>
    /// A hunter feeding its young: an enemy's small animal in sight is attacked; otherwise one of
    /// its own herd's small animals close by is eaten, as long as a few of that kind are left.
    /// </summary>
    private void Hunt(int unit, HerdAnimal animal)
    {
        if (animal.KillsToBreed <= 0 || _kills.GetValueOrDefault(unit) >= animal.KillsToBreed)
        {
            _eating.Remove(unit);
            return;
        }

        if (_eating.TryGetValue(unit, out int meal))
        {
            if (!_alive[meal] || _owner[meal] != _owner[unit] || _target[unit] >= 0)
            {
                _eating.Remove(unit);
                return;
            }

            Fix64 dx = DeltaX(_x[unit], _x[meal]);
            Fix64 dy = DeltaY(_y[unit], _y[meal]);
            if ((dx * dx) + (dy * dy) <= EatReach * EatReach)
            {
                Face(unit, new FixVector2(dx, dy));
                _eating.Remove(unit);
                _hitter = unit;
                Damage(meal, Math.Max(1, _hitPoints[meal]) * 10);
                _hitter = -1;
                return;
            }

            if (!IsMoving(unit) && (Tick + unit) % SeekIntervalTicks == 0)
            {
                TryPathTo(unit, _x[meal].FloorToInt(), _y[meal].FloorToInt());
            }

            return;
        }

        if ((Tick + unit) % SeekIntervalTicks != 0 || !IsQuietAnimal(unit))
        {
            return;
        }

        int enemy = -1;
        int own = -1;
        Fix64 sight = SightOf(unit);
        Fix64 bestEnemy = sight * sight;
        Fix64 bestOwn = OwnPreyReach * OwnPreyReach;
        for (int other = 0; other < _alive.Count; other++)
        {
            if (other == unit || !_alive[other] || !IsPreyType(_typeId[other]))
            {
                continue;
            }

            Fix64 dx = DeltaX(_x[unit], _x[other]);
            Fix64 dy = DeltaY(_y[unit], _y[other]);
            Fix64 squared = (dx * dx) + (dy * dy);
            if (_owner[other] == _owner[unit])
            {
                if (squared < bestOwn && IsQuietAnimal(other) && CountOfKind(_owner[unit], _typeId[other]) > OwnPreyKeep)
                {
                    bestOwn = squared;
                    own = other;
                }
            }
            else if (_owner[other] != NeutralPlayer && !AreAllies(_owner[other], _owner[unit]) && squared < bestEnemy && CanHarm(unit, other))
            {
                bestEnemy = squared;
                enemy = other;
            }
        }

        if (enemy >= 0)
        {
            _target[unit] = enemy;
            _repathLeft[unit] = 0;
            return;
        }

        if (own >= 0)
        {
            _eating[unit] = own;
            TryPathTo(unit, _x[own].FloorToInt(), _y[own].FloorToInt());
        }
    }

    private int CountOfKind(int player, int typeId)
    {
        int count = 0;
        for (int other = 0; other < _alive.Count; other++)
        {
            count += _alive[other] && _owner[other] == player && _typeId[other] == typeId ? 1 : 0;
        }

        return count;
    }

    /// <summary>
    /// A chicken grazing pecks out a food now and then. It nibbles the tile at half an Ox's pace,
    /// so a pair has its chick before the ground under it goes bare.
    /// </summary>
    private void Forage(int unit, int x, int y)
    {
        int ticks = _forageTicks.GetValueOrDefault(unit) + 1;
        int perFood = ForageSecondsPerFood * TicksPerSecond;
        if (ticks % perFood == 0)
        {
            AddToStockpile(_owner[unit], ResourceKind.Food, 1);
        }

        if (ticks < 2 * TicksPerSecond * 2)
        {
            _forageTicks[unit] = ticks;
            return;
        }

        // Every four seconds it has eaten as much of the tile as an Ox does in one.
        _forageTicks[unit] = 0;
        int cell = (y * Grid.Width) + x;
        _tileEaten![cell]++;
        if (_tileEaten[cell] >= OxSecondsPerTile)
        {
            MakeBarren(x, y, _owner[unit]);
        }
    }

    /// <summary>A herd animal that dies on land leaves a carcass that other nations' citizens can gather for food.</summary>
    private void LeaveCarcass(int victim)
    {
        if (victim < 0 || victim >= _alive.Count || !_herdPlayers.Contains(_owner[victim])
            || !_herdAnimals.TryGetValue(_typeId[victim], out HerdAnimal? animal) || animal.CarcassFood <= 0
            || (animal.Traits & HerdTrait.Aquatic) != 0 || !Grid.IsWalkable(_x[victim].FloorToInt(), _y[victim].FloorToInt()))
        {
            return;
        }

        int node = AddResourceNode(ResourceKind.Food, new FixVector2(_x[victim], _y[victim]), Fix64.One, animal.CarcassFood);
        _carcasses[node] = victim;
    }

    /// <summary>The Stampede: paid for and started at an Ox, its animals appear around that Ox at once.</summary>
    private void StartStampede(PlayerCommand command)
    {
        int player = command.PlayerId;
        if (command.UnitIds.Count == 0 || _stampedeTypes.Count == 0)
        {
            return;
        }

        int ox = command.UnitIds[0];
        if (!IsAlive(ox) || _owner[ox] != player || !IsHerdLeaderType(_typeId[ox]) || !_herdPlayers.Contains(player)
            || Tick < GetStampedeReadyTick(player) || GetStockpile(player, ResourceKind.Food) < StampedeFood)
        {
            return;
        }

        _stockpiles[player][(int)ResourceKind.Food] -= StampedeFood;
        _stampedeReady[player] = Tick + (StampedeCooldownSeconds * TicksPerSecond);
        foreach (int typeId in _stampedeTypes)
        {
            // They come even into a full herd: the Stampede is paid for.
            int born = Bear(ox, typeId);
            if (born >= 0)
            {
                _births--;
                OnHerdBorn(born, ox);
            }
        }
    }

    private void MixHerdLife(Action<long> mix)
    {
        mix(_autoBreed.Count);
        foreach (int unit in _autoBreed)
        {
            mix(unit);
        }

        foreach (SortedDictionary<int, int> table in new[] { _eating, _forageTicks, _carcasses, _stampedeReady })
        {
            mix(table.Count);
            foreach ((int key, int value) in table)
            {
                mix(key);
                mix(value);
            }
        }
    }
}
