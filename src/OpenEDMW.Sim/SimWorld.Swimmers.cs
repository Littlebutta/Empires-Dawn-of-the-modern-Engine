namespace OpenEDMW.Sim;

/// <summary>
/// Land units that cross water under their own power: the United Kingdom's SAS Operative
/// ("Swims and plants explosives on buildings") and Amphibious Tank ("traverses both land and
/// water"). They find their way over land and water alike and go slower afloat; the special
/// unit table gives 0.6 for both, read here as the share of their speed they keep in the water.
/// The ground they use is the same land-and-water ground amphibious animals have, which is kept
/// in step with buildings, walls and gates so that nothing walks through them.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, int> _swimmerTypes = new();

    /// <summary>Makes a unit type cross water, at the given percent of its speed while afloat.</summary>
    public void DefineSwimmer(int typeId, int waterSpeedPercent)
    {
        _swimmerTypes[typeId] = Math.Clamp(waterSpeedPercent, 1, 100);
    }

    /// <summary>True for units of a type that crosses water.</summary>
    public bool IsSwimmer(int unitId) =>
        _swimmerTypes.Count > 0 && (uint)unitId < (uint)_typeId.Count && _swimmerTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True while a unit that crosses water is in it: on a water cell that is no ground to walk on.</summary>
    public bool IsSwimming(int unitId)
    {
        if (!IsSwimmer(unitId) || _waterGrid is null || !_alive[unitId])
        {
            return false;
        }

        int x = _x[unitId].FloorToInt();
        int y = _y[unitId].FloorToInt();
        return _waterGrid.IsWalkable(x, y) && !Grid.IsWalkable(x, y);
    }

    /// <summary>A swimmer's step this tick: its own on land, the table's share of it afloat.</summary>
    private Fix64 SwimStep(int unit, Fix64 step) =>
        _swimmerTypes.Count > 0 && _swimmerTypes.TryGetValue(_typeId[unit], out int percent) && IsSwimming(unit)
            ? step * Fix64.FromRatio(percent, 100)
            : step;

    /// <summary>
    /// Closes land cells (under a building, a wall, a new mine) on every ground that has them.
    /// Planted trees stay open on the grounds of units that cross forests.
    /// </summary>
    private List<(int X, int Y)> BlockLand(IEnumerable<(int X, int Y)> cells, bool trees = false)
    {
        List<(int X, int Y)> held = Grid.BlockCells(cells);
        if (held.Count > 0)
        {
            _shoreGrid?.BlockCells(held);
            for (int pass = 1; pass < _roughGrids.Length; pass++)
            {
                if (!trees || ((GroundPass)pass & GroundPass.Forests) == 0)
                {
                    _roughGrids[pass]?.BlockCells(held);
                }
            }
        }

        return held;
    }

    /// <summary>Opens land cells again on every ground that has them.</summary>
    private void OpenLand(IReadOnlyCollection<(int X, int Y)> cells)
    {
        Grid.OpenCells(cells);
        if (cells.Count > 0)
        {
            _shoreGrid?.OpenCells(cells);
            foreach (NavGrid? rough in _roughGrids)
            {
                rough?.OpenCells(cells);
            }
        }
    }

    /// <summary>Makes a closed cell a player's gate, or takes the gate away, on every ground that has it.</summary>
    private void SetLandGate(int x, int y, int owner)
    {
        Grid.SetGate(x, y, owner);
        _shoreGrid?.SetGate(x, y, owner);
        foreach (NavGrid? rough in _roughGrids)
        {
            rough?.SetGate(x, y, owner);
        }
    }

    /// <summary>
    /// A tree felled to its last log, or a mine or bush used up, is gone from the map: the
    /// ground it stood on is open again, once nothing else is left on that cell. Farm plots
    /// and fish never closed any ground.
    /// </summary>
    private void OnNodeEmptied(int node)
    {
        if (_nodeHome[node] >= 0 || _nodeWater[node])
        {
            return;
        }

        int x = Grid.WrapX(_nodeX[node].FloorToInt());
        int y = Grid.WrapY(_nodeY[node].FloorToInt());
        if (Grid.IsWalkable(x, y))
        {
            return;
        }

        for (int other = 0; other < _nodeAmount.Count; other++)
        {
            if (other != node && _nodeAmount[other] > 0 && _nodeHome[other] < 0 && !_nodeWater[other]
                && Grid.WrapX(_nodeX[other].FloorToInt()) == x && Grid.WrapY(_nodeY[other].FloorToInt()) == y)
            {
                // Another tree shares the cell.
                return;
            }
        }

        if ((ResourceKind)_nodeKind[node] == ResourceKind.Wood)
        {
            // A tree at the foot of a cliff or beside a rock: the ground of those who cross forests
            // tells whether anything but the tree closed the cell.
            NavGrid? withForests = _roughGrids[(int)GroundPass.Forests];
            if (withForests is not null && !withForests.IsWalkable(x, y))
            {
                return;
            }
        }
        else if (_waterGrid is not null && _waterGrid.IsWalkable(x, y))
        {
            return;
        }

        foreach (List<(int X, int Y)> held in _heldCells.Values)
        {
            if (held.Contains((x, y)))
            {
                // A building stands there.
                return;
            }
        }

        OpenLand(new[] { (x, y) });
    }

    private void MixSwimmers(Action<long> mix)
    {
        mix(_swimmerTypes.Count);
        foreach ((int type, int percent) in _swimmerTypes)
        {
            mix(type);
            mix(percent);
        }
    }
}
