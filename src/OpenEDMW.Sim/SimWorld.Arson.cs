namespace OpenEDMW.Sim;

/// <summary>
/// What an Arson fire does, from the game's ability table (the rows "Q Arson (1 shot)"): the
/// harm it does each time, how often, for how long, and how it spreads.
/// </summary>
/// <param name="Damage">Hit points the fire takes each time (+188: 250).</param>
/// <param name="EveryTicks">Ticks between two such times (+192: 2000 ms).</param>
/// <param name="DurationTicks">How long a building burns (+140: 45000 ms).</param>
/// <param name="SpreadReach">How far the fire jumps, centre to centre, in tiles (+100: 5).</param>
/// <param name="SpreadPercent">The chance it jumps each time it does harm (+104: 0.1).</param>
/// <param name="MostSpreads">How many more buildings one Arson can set alight (+184: 5).</param>
public readonly record struct ArsonFire(int Damage, int EveryTicks, int DurationTicks, Fix64 SpreadReach, int SpreadPercent, int MostSpreads);

/// <summary>
/// Arson: "Clandestinely set fire to a building you choose. The fire spreads to adjacent
/// buildings." The chosen building burns for the table's 45 seconds, losing 250 hit points
/// every two seconds, and each time the fire may jump to the nearest building of the same
/// player within reach that is not burning yet. Which number is the reach, the chance and the
/// most buildings is a reading of the row; the numbers themselves are the table's.
/// </summary>
public sealed partial class SimWorld
{
    private readonly record struct BuildingFire(int From, int Until, int Arson);

    private ArsonFire _arson = new(250, 2 * TicksPerSecond, 45 * TicksPerSecond, Fix64.FromInt(5), 10, 5);
    private readonly SortedDictionary<int, BuildingFire> _buildingFires = new();
    private readonly SortedDictionary<int, int> _arsonSpreadsLeft = new();
    private int _nextArson;

    /// <summary>Sets what an Arson fire does (the client reads it from the game's ability table).</summary>
    public void DefineArson(ArsonFire fire)
    {
        _arson = fire with
        {
            Damage = Math.Max(0, fire.Damage),
            EveryTicks = Math.Max(1, fire.EveryTicks),
            DurationTicks = Math.Max(1, fire.DurationTicks),
            SpreadPercent = Math.Clamp(fire.SpreadPercent, 0, 100),
            MostSpreads = Math.Max(0, fire.MostSpreads),
        };
    }

    /// <summary>True while a building burns from an Arson.</summary>
    public bool IsOnFire(int unitId) => _buildingFires.ContainsKey(unitId);

    /// <summary>Sets a building alight; false when it is no enemy building of the player's.</summary>
    private bool StartArson(int player, int target)
    {
        if (!IsAlive(target) || _owner[target] == player || _owner[target] == NeutralPlayer || !_buildingTypes.ContainsKey(_typeId[target]))
        {
            return false;
        }

        int arson = _nextArson++;
        _arsonSpreadsLeft[arson] = _arson.MostSpreads;
        _buildingFires[target] = new BuildingFire(Tick, Tick + _arson.DurationTicks, arson);
        return true;
    }

    private void StepBuildingFires()
    {
        if (_buildingFires.Count == 0)
        {
            return;
        }

        foreach (int building in new List<int>(_buildingFires.Keys))
        {
            BuildingFire fire = _buildingFires[building];
            if (!_alive[building] || fire.Until <= Tick)
            {
                _buildingFires.Remove(building);
                continue;
            }

            if (Tick == fire.From || (Tick - fire.From) % _arson.EveryTicks != 0)
            {
                continue;
            }

            if (_arson.SpreadPercent > 0 && _arsonSpreadsLeft.TryGetValue(fire.Arson, out int left) && left > 0
                && Jumble(Tick, building) % 100 < (uint)_arson.SpreadPercent)
            {
                int next = -1;
                Fix64 nearest = Fix64.Zero;
                foreach (int other in UnitsNear(new FixVector2(_x[building], _y[building]), _arson.SpreadReach))
                {
                    if (other == building || _owner[other] != _owner[building] || !_buildingTypes.ContainsKey(_typeId[other]) || _buildingFires.ContainsKey(other))
                    {
                        continue;
                    }

                    Fix64 gap = new FixVector2(DeltaX(_x[building], _x[other]), DeltaY(_y[building], _y[other])).Length;
                    if (next < 0 || gap < nearest)
                    {
                        next = other;
                        nearest = gap;
                    }
                }

                if (next >= 0)
                {
                    // The new fire burns its own full time.
                    _arsonSpreadsLeft[fire.Arson] = left - 1;
                    _buildingFires[next] = new BuildingFire(Tick, Tick + _arson.DurationTicks, fire.Arson);
                }
            }

            // Fire goes past armour.
            _hitter = -1;
            Damage(building, _arson.Damage);
        }

        if (_arsonSpreadsLeft.Count > 0 && Tick % TicksPerSecond == 0)
        {
            // Forget the Arsons whose last fire is out.
            var burning = new SortedSet<int>();
            foreach (BuildingFire fire in _buildingFires.Values)
            {
                burning.Add(fire.Arson);
            }

            foreach (int arson in new List<int>(_arsonSpreadsLeft.Keys))
            {
                if (!burning.Contains(arson))
                {
                    _arsonSpreadsLeft.Remove(arson);
                }
            }
        }
    }

    private void MixBuildingFires(Action<long> mix)
    {
        mix(_arson.Damage);
        mix(_arson.EveryTicks);
        mix(_arson.DurationTicks);
        mix(_arson.SpreadReach.Raw);
        mix(_arson.SpreadPercent);
        mix(_arson.MostSpreads);
        mix(_nextArson);
        mix(_buildingFires.Count);
        foreach ((int building, BuildingFire fire) in _buildingFires)
        {
            mix(building);
            mix(fire.From);
            mix(fire.Until);
            mix(fire.Arson);
        }

        foreach ((int arson, int left) in _arsonSpreadsLeft)
        {
            mix(arson);
            mix(left);
        }
    }
}
