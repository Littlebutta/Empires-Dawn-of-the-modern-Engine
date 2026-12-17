namespace OpenEDMW.Sim;

/// <summary>
/// Walls and gates. A wall is a line of one-cell sections, each its own building that citizens
/// put up; a finished section can be turned into a gate, as in the game, where the gate is an
/// entry that the wall itself makes. A finished gate lets its owner's and allies' units through
/// and stays shut to everyone else. Broken sections free their cell.
/// </summary>
public partial class SimWorld
{
    private readonly SortedDictionary<int, int> _gateOfWall = new();
    private readonly SortedSet<int> _wallTypes = new();
    private readonly SortedSet<int> _gateTypes = new();

    // Gates that are going up on their own, as the wall makes them.
    private readonly SortedSet<int> _risingGates = new();

    /// <summary>
    /// Marks a building type as a wall section, and the type of the gate it can become (-1 for
    /// none). Both must be defined building types of one cell.
    /// </summary>
    public void DefineWallType(int wallTypeId, int gateTypeId)
    {
        _wallTypes.Add(wallTypeId);
        if (gateTypeId >= 0)
        {
            _gateOfWall[wallTypeId] = gateTypeId;
            _gateTypes.Add(gateTypeId);
        }
    }

    /// <summary>True for a wall section type.</summary>
    public bool IsWallType(int typeId) => _wallTypes.Contains(typeId);

    /// <summary>True for a gate type.</summary>
    public bool IsGateType(int typeId) => _gateTypes.Contains(typeId);

    /// <summary>The gate a wall section type can become, or -1.</summary>
    public int GetGateFor(int wallTypeId) => _gateOfWall.TryGetValue(wallTypeId, out int gate) ? gate : -1;

    /// <summary>True when a unit is a finished gate, open to its friends.</summary>
    public bool IsOpenGate(int unitId) => IsAlive(unitId) && _gateTypes.Contains(_typeId[unitId]) && _buildLeft[unitId] == 0;

    /// <summary>
    /// The players whose gates a player's units may pass, as a bit mask (bit n for player n): the
    /// player itself and its allies.
    /// </summary>
    public int GatePassMask(int player)
    {
        if (!Grid.HasGates || player < 0 || player >= 32)
        {
            return 0;
        }

        int mask = 1 << player;
        for (int other = 1; other < Math.Min(32, _stockpiles.Count); other++)
        {
            if (other != player && AreAllies(player, other))
            {
                mask |= 1 << other;
            }
        }

        return mask;
    }

    /// <summary>Turns finished wall sections of the player into gates that put themselves up.</summary>
    private void RunMakeGate(PlayerCommand command)
    {
        int gateType = command.TargetUnitId;
        if (!_buildingTypes.TryGetValue(gateType, out BuildingType gate) || !_gateTypes.Contains(gateType))
        {
            return;
        }

        var price = new UnitType(gate.TypeId, default, Fix64.Zero, 0, 0, 0, gate.Wood, gate.Stone, gate.Food, gate.Gold, 0);
        foreach (int unit in command.UnitIds)
        {
            if (!IsAlive(unit) || _owner[unit] != command.PlayerId || _buildLeft[unit] > 0
                || !_gateOfWall.TryGetValue(_typeId[unit], out int made) || made != gateType
                || !TryPay(command.PlayerId, price))
            {
                continue;
            }

            int full = Math.Max(1, gate.HitPoints) * (100 + BuildingPercent(command.PlayerId, gateType)) / 100;
            _typeId[unit] = gateType;
            _hitPoints[unit] = Math.Max(1, (int)((long)_hitPoints[unit] * full / Math.Max(1, _maxHitPoints[unit])));
            _maxHitPoints[unit] = full;
            _buildTotal[unit] = Math.Max(1, gate.BuildTicks);
            _buildLeft[unit] = _buildTotal[unit];
            _risingGates.Add(unit);
        }
    }

    /// <summary>
    /// One tick of the gates: those going up get a tick of work from the wall, and every finished
    /// gate holds its cell open for its owner's side.
    /// </summary>
    private void StepGates()
    {
        if (_risingGates.Count == 0)
        {
            return;
        }

        var done = new List<int>();
        foreach (int unit in _risingGates)
        {
            if (!_alive[unit] || !_gateTypes.Contains(_typeId[unit]))
            {
                done.Add(unit);
                continue;
            }

            if (_buildLeft[unit] > 0)
            {
                AdvanceBuild(unit);
            }

            if (_buildLeft[unit] == 0)
            {
                OpenGate(unit);
                done.Add(unit);
            }
        }

        foreach (int unit in done)
        {
            _risingGates.Remove(unit);
        }
    }

    /// <summary>Makes the cells under a finished gate passable for its owner's side.</summary>
    private void OpenGate(int unit)
    {
        if (!_heldCells.TryGetValue(unit, out List<(int X, int Y)>? cells))
        {
            return;
        }

        foreach ((int x, int y) in cells)
        {
            SetLandGate(x, y, _owner[unit]);
        }
    }

    /// <summary>
    /// A building that is destroyed frees its ground: a wall section or gate at once, and any
    /// other building too, so that people can walk and build where it stood; a dock frees the
    /// water under it for ships.
    /// </summary>
    private void ReleaseHeldCells(int unit)
    {
        _risingGates.Remove(unit);
        if (_heldCells.Remove(unit, out List<(int X, int Y)>? cells))
        {
            if (_gateTypes.Contains(_typeId[unit]))
            {
                foreach ((int x, int y) in cells)
                {
                    SetLandGate(x, y, -1);
                }
            }

            OpenLand(cells);
        }

        if (_heldWaterCells.Remove(unit, out List<(int X, int Y)>? wet) && _waterGrid is not null)
        {
            _waterGrid.OpenCells(wet);
            _shoreGrid?.OpenCells(wet);
        }
    }

    /// <summary>Adds the walls' state to the checksum.</summary>
    private void MixWallState(Action<long> mix)
    {
        mix(_risingGates.Count);
        foreach (int unit in _risingGates)
        {
            mix(unit);
        }
    }
}
