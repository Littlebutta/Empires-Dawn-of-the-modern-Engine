namespace OpenEDMW.Sim;

/// <summary>
/// Buildings that pack up and move, like China's town centre and War Camp. A finished one
/// ordered to move frees its ground, travels like a slow unit, and settles where it stops: it
/// closes the ground under it again and its drop-off moves with it. It trains nothing while
/// it travels.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, List<(int X, int Y)>> _heldCells = new();
    private readonly SortedDictionary<int, (Fix64 Speed, int HalfWidth, int HalfDepth)> _mobileTypes = new();
    private readonly SortedSet<int> _packed = new();

    /// <summary>Lets the buildings of a type move.</summary>
    /// <param name="typeId">The building type.</param>
    /// <param name="speedPerSecond">How fast it travels, in tiles per second.</param>
    /// <param name="halfWidth">Half its footprint along X, in whole cells.</param>
    /// <param name="halfDepth">Half its footprint along Y, in whole cells.</param>
    public void DefineMobileBuilding(int typeId, Fix64 speedPerSecond, int halfWidth, int halfDepth)
    {
        _mobileTypes[typeId] = (Fix64.Max(Fix64.Zero, speedPerSecond), Math.Max(0, halfWidth), Math.Max(0, halfDepth));
    }

    /// <summary>True when a unit is a finished building of a type that can move.</summary>
    public bool IsMobileBuilding(int unitId) =>
        IsAlive(unitId) && _buildLeft[unitId] == 0 && _mobileTypes.ContainsKey(_typeId[unitId]);

    /// <summary>True while a building is packed up and travelling.</summary>
    public bool IsPacked(int unitId) => _packed.Contains(unitId);

    /// <summary>
    /// Makes a mobile building that was placed on the map at the start close the ground under it,
    /// so that the simulation knows which cells to open when it moves.
    /// </summary>
    public void HoldGround(int unitId)
    {
        if (!_mobileTypes.TryGetValue(_typeId[unitId], out (Fix64 Speed, int HalfWidth, int HalfDepth) mobile) || _heldCells.ContainsKey(unitId))
        {
            return;
        }

        Settle(unitId, mobile.HalfWidth, mobile.HalfDepth);
    }

    /// <summary>
    /// Tells the world which closed cells a building placed on the map at the start stands on,
    /// so that they open again when it is destroyed, as a building built in play does. Cells
    /// that are open (or off the map) are left out: the building does not close new ground.
    /// </summary>
    public void HoldStartGround(int unitId, IEnumerable<(int X, int Y)> cells)
    {
        if (_heldCells.ContainsKey(unitId))
        {
            return;
        }

        var held = new List<(int X, int Y)>();
        foreach ((int x, int y) in cells)
        {
            int column = Grid.WrapX(x);
            int row = Grid.WrapY(y);
            if (column >= 0 && row >= 0 && column < Grid.Width && row < Grid.Height && !Grid.IsWalkable(column, row) && !held.Contains((column, row)))
            {
                held.Add((column, row));
            }
        }

        _heldCells[unitId] = held;

        // A drop-off put down with the building belongs to it: carriers come up to its walls,
        // and it is gone with the building.
        LinkStartDropSites(unitId);
    }

    /// <summary>Ties drop-offs put down at a building's place (and with no building yet) to that building.</summary>
    private void LinkStartDropSites(int building)
    {
        for (int site = 0; site < _siteBuilding.Count; site++)
        {
            if (_siteBuilding[site] < 0 && _siteOwner[site] == _owner[building]
                && new FixVector2(DeltaX(_x[building], _siteX[site]), DeltaY(_y[building], _siteY[site])).Length < Fix64.One)
            {
                _siteBuilding[site] = building;
            }
        }
    }

    /// <summary>Packs up the finished mobile buildings among a move order's units, so that the move takes them along.</summary>
    private void PackForMove(PlayerCommand command)
    {
        foreach (int unit in command.UnitIds)
        {
            if (!IsMobileBuilding(unit) || _owner[unit] != command.PlayerId || _packed.Contains(unit))
            {
                continue;
            }

            if (_heldCells.TryGetValue(unit, out List<(int X, int Y)>? cells))
            {
                OpenLand(cells);
                _heldCells.Remove(unit);
            }

            // A drop-off put down with the building at the start of the match goes along with it.
            for (int site = 0; site < _siteBuilding.Count; site++)
            {
                if (_siteBuilding[site] < 0 && _siteOwner[site] == _owner[unit]
                    && new FixVector2(DeltaX(_x[unit], _siteX[site]), DeltaY(_y[unit], _siteY[site])).Length < Fix64.One)
                {
                    _siteBuilding[site] = unit;
                }
            }

            _packed.Add(unit);
            _speedPerTick[unit] = _mobileTypes[_typeId[unit]].Speed / Fix64.FromInt(TicksPerSecond);
        }
    }

    /// <summary>Puts down the packed buildings that have arrived.</summary>
    private void SettleArrivedBuildings()
    {
        if (_packed.Count == 0)
        {
            return;
        }

        foreach (int unit in _packed.ToArray())
        {
            if (!_alive[unit])
            {
                _packed.Remove(unit);
                continue;
            }

            if (IsMoving(unit))
            {
                continue;
            }

            _packed.Remove(unit);
            _speedPerTick[unit] = Fix64.Zero;
            (Fix64 _, int halfWidth, int halfDepth) = _mobileTypes[_typeId[unit]];
            Settle(unit, halfWidth, halfDepth);
        }
    }

    private void Settle(int unit, int halfWidth, int halfDepth)
    {
        int cellX = _x[unit].FloorToInt();
        int cellY = _y[unit].FloorToInt();
        FixVector2 centre = NavGrid.CellCenter(cellX, cellY);
        _x[unit] = centre.X;
        _y[unit] = centre.Y;
        var cells = new List<(int X, int Y)>();
        for (int y = cellY - halfDepth; y <= cellY + halfDepth; y++)
        {
            for (int x = cellX - halfWidth; x <= cellX + halfWidth; x++)
            {
                cells.Add((x, y));
            }
        }

        _heldCells[unit] = BlockLand(cells);
        StepAside(unit, cellX - halfWidth, cellY - halfDepth, (2 * halfWidth) + 1, (2 * halfDepth) + 1);
        for (int site = 0; site < _siteBuilding.Count; site++)
        {
            if (_siteBuilding[site] == unit)
            {
                _siteX[site] = centre.X;
                _siteY[site] = centre.Y;
            }
        }
    }

    private void MixMobileState(Action<long> mix)
    {
        mix(_packed.Count);
        foreach (int unit in _packed)
        {
            mix(unit);
        }

        mix(_heldCells.Count);
        foreach ((int unit, List<(int X, int Y)> cells) in _heldCells)
        {
            mix(unit);
            mix(cells.Count);
            foreach ((int x, int y) in cells)
            {
                mix(x);
                mix(y);
            }
        }
    }
}
