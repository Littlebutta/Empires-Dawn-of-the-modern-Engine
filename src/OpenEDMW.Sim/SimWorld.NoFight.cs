namespace OpenEDMW.Sim;

/// <summary>
/// Places a unit cannot fight from. The game's unit sets name them: "Swimming units that can
/// attack from water" holds the Amphibious Tank alone, so the other swimmer (the SAS Operative)
/// carries no weapon while it swims; "Units That Cant Attack In Deep Forests" holds France's
/// riflemen and gunners, who walk through forests with the Partisans but cannot fire among the
/// trees. Such a unit looks for no enemy while it is there, and one told to attack keeps on
/// towards its target until it stands on ground it can fight from.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedSet<int> _waterFighterTypes = new();
    private readonly SortedSet<int> _forestShyTypes = new();

    /// <summary>Lets a unit type that crosses water fight while it is afloat.</summary>
    public void DefineWaterFighter(int typeId) => _waterFighterTypes.Add(typeId);

    /// <summary>Makes a unit type unable to fight while it stands in a forest.</summary>
    public void DefineForestShy(int typeId) => _forestShyTypes.Add(typeId);

    /// <summary>True while a unit stands where it cannot fight: a swimmer afloat, or a gunman among the trees.</summary>
    public bool IsUnarmedHere(int unitId)
    {
        if ((_swimmerTypes.Count == 0 && _forestShyTypes.Count == 0) || (uint)unitId >= (uint)_typeId.Count || !_alive[unitId])
        {
            return false;
        }

        int type = _typeId[unitId];
        if (_swimmerTypes.ContainsKey(type))
        {
            return !_waterFighterTypes.Contains(type) && IsSwimming(unitId);
        }

        return _forestShyTypes.Contains(type) && IsForestCell(_x[unitId].FloorToInt(), _y[unitId].FloorToInt());
    }

    /// <summary>True for a cell of forest: closed to most, open to those who walk among the trees.</summary>
    private bool IsForestCell(int x, int y)
    {
        NavGrid? forests = _roughGrids[(int)GroundPass.Forests];
        if (forests is null)
        {
            return false;
        }

        x = Grid.WrapX(x);
        y = Grid.WrapY(y);
        return !Grid.IsWalkable(x, y) && forests.IsWalkable(x, y);
    }

    /// <summary>True for a unit that, as things stand, has ground it can walk on but not fight from.</summary>
    private bool ShunsSomeGround(int unit)
    {
        if (_swimmerTypes.Count == 0 && _forestShyTypes.Count == 0)
        {
            return false;
        }

        int type = _typeId[unit];
        if (_swimmerTypes.ContainsKey(type))
        {
            return !_waterFighterTypes.Contains(type);
        }

        return _forestShyTypes.Contains(type) && (GetGroundPass(unit) & GroundPass.Forests) != 0;
    }

    /// <summary>
    /// Where such a unit goes to get at a target: the open land nearest the target (the shore
    /// beside a building at the water's edge, the clearing beside an enemy among the trees),
    /// and of two as near, the one nearer itself. False when there is none close by: a ship
    /// out at sea is no target for a swimmer.
    /// </summary>
    private bool TryFindFightCell(int unit, int target, out int cellX, out int cellY)
    {
        int targetX = _x[target].FloorToInt();
        int targetY = _y[target].FloorToInt();
        int unitX = _x[unit].FloorToInt();
        int unitY = _y[unit].FloorToInt();
        int reach = FightCellSearch + _radius[target].FloorToInt();
        long best = long.MaxValue;
        cellX = targetX;
        cellY = targetY;
        for (int dy = -reach; dy <= reach; dy++)
        {
            for (int dx = -reach; dx <= reach; dx++)
            {
                int x = targetX + dx;
                int y = targetY + dy;
                if (!Grid.IsWalkable(x, y))
                {
                    continue;
                }

                long toTarget = ((long)dx * dx) + ((long)dy * dy);
                long toUnit = ((long)(x - unitX) * (x - unitX)) + ((long)(y - unitY) * (y - unitY));
                long score = (toTarget << 32) + Math.Min(toUnit, uint.MaxValue);
                if (score < best)
                {
                    best = score;
                    cellX = x;
                    cellY = y;
                }
            }
        }

        return best != long.MaxValue;
    }

    /// <summary>How many cells around a target such a unit looks for ground to fight from.</summary>
    private const int FightCellSearch = 6;

    private void MixNoFight(Action<long> mix)
    {
        mix(_waterFighterTypes.Count);
        foreach (int type in _waterFighterTypes)
        {
            mix(type);
        }

        mix(_forestShyTypes.Count);
        foreach (int type in _forestShyTypes)
        {
            mix(type);
        }
    }
}
