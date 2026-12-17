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

    /// <summary>The most wall sections one gate takes.</summary>
    public const int MostGateSections = 4;

    // The sections that make one wide gate together, by section: the gate's first section.
    private readonly SortedDictionary<int, int> _gateRun = new();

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

    /// <summary>What one building of a type costs a player now, after their technologies and powers.</summary>
    public (int Wood, int Stone, int Food, int Gold) GetBuildingPrice(int player, int typeId)
    {
        if (!_buildingTypes.TryGetValue(typeId, out BuildingType type))
        {
            return (0, 0, 0, 0);
        }

        int percent = GetBuildingPricePercent(player, typeId);
        return (type.Wood * percent / 100, type.Stone * percent / 100, type.Food * percent / 100, type.Gold * percent / 100);
    }

    /// <summary>How many buildings of a type a player can pay for now (int.MaxValue when they cost nothing).</summary>
    public int BuildingsAffordable(int player, int typeId)
    {
        (int wood, int stone, int food, int gold) = GetBuildingPrice(player, typeId);
        int most = int.MaxValue;
        foreach ((ResourceKind kind, int price) in new[] { (ResourceKind.Wood, wood), (ResourceKind.Stone, stone), (ResourceKind.Food, food), (ResourceKind.Gold, gold) })
        {
            if (price > 0)
            {
                most = Math.Min(most, GetStockpile(player, kind) / price);
            }
        }

        return most;
    }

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

    /// <summary>
    /// Turns finished wall sections of the player into a gate that puts itself up. One section
    /// makes a one-cell gate; a straight run of sections (each beside the one before, in one
    /// direction) makes one wide gate: pillars at its two ends and the doors between, paid for once.
    /// A run with any section that cannot become the gate is refused whole.
    /// </summary>
    private void RunMakeGate(PlayerCommand command)
    {
        int gateType = command.TargetUnitId;
        if (!_buildingTypes.TryGetValue(gateType, out BuildingType gate) || !_gateTypes.Contains(gateType))
        {
            return;
        }

        var sections = new List<int>();
        foreach (int unit in command.UnitIds)
        {
            if (sections.Contains(unit) || !IsAlive(unit) || _owner[unit] != command.PlayerId || _buildLeft[unit] > 0
                || !_gateOfWall.TryGetValue(_typeId[unit], out int made) || made != gateType)
            {
                return;
            }

            sections.Add(unit);
        }

        if (sections.Count == 0 || sections.Count > MostGateSections || !IsStraightRun(sections))
        {
            return;
        }

        var price = new UnitType(gate.TypeId, default, Fix64.Zero, 0, 0, 0, gate.Wood, gate.Stone, gate.Food, gate.Gold, 0);
        if (!TryPay(command.PlayerId, price))
        {
            return;
        }

        int full = Math.Max(1, gate.HitPoints) * (100 + BuildingPercent(command.PlayerId, gateType)) / 100;
        foreach (int unit in sections)
        {
            _typeId[unit] = gateType;
            _hitPoints[unit] = Math.Max(1, (int)((long)_hitPoints[unit] * full / Math.Max(1, _maxHitPoints[unit])));
            _maxHitPoints[unit] = full;
            _buildTotal[unit] = Math.Max(1, gate.BuildTicks);
            _buildLeft[unit] = _buildTotal[unit];
            _risingGates.Add(unit);
            if (sections.Count > 1)
            {
                _gateRun[unit] = sections[0];
            }
        }
    }

    /// <summary>True when each section stands one cell on from the one before, all in one direction.</summary>
    private bool IsStraightRun(List<int> sections)
    {
        (int X, int Y) step = (0, 0);
        for (int i = 1; i < sections.Count; i++)
        {
            int dx = _x[sections[i]].FloorToInt() - _x[sections[i - 1]].FloorToInt();
            int dy = _y[sections[i]].FloorToInt() - _y[sections[i - 1]].FloorToInt();
            if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1 || (dx == 0 && dy == 0) || (i > 1 && (dx, dy) != step))
            {
                return false;
            }

            step = (dx, dy);
        }

        return true;
    }

    /// <summary>
    /// The sections of the wide gate a section belongs to, in order from one end to the other;
    /// just the section itself when it is a one-cell gate or no gate.
    /// </summary>
    public IReadOnlyList<int> GetGateSections(int unit)
    {
        if (!_gateRun.TryGetValue(unit, out int lead))
        {
            return new[] { unit };
        }

        var sections = new List<int>();
        foreach ((int section, int first) in _gateRun)
        {
            if (first == lead)
            {
                sections.Add(section);
            }
        }

        // In line order: by distance from the first section.
        sections.Sort((a, b) => CellDistance(lead, a).CompareTo(CellDistance(lead, b)));
        return sections;
    }

    private int CellDistance(int from, int to) =>
        Math.Max(Math.Abs(_x[to].FloorToInt() - _x[from].FloorToInt()), Math.Abs(_y[to].FloorToInt() - _y[from].FloorToInt()));

    /// <summary>A wide gate falls whole: when one of its sections is destroyed, the others go with it.</summary>
    private void FellGate(int unit)
    {
        if (!_gateRun.Remove(unit, out int lead))
        {
            return;
        }

        var partners = new List<int>();
        foreach ((int section, int first) in _gateRun)
        {
            if (first == lead)
            {
                partners.Add(section);
            }
        }

        foreach (int partner in partners)
        {
            _gateRun.Remove(partner);
        }

        foreach (int partner in partners)
        {
            if (!_alive[partner])
            {
                continue;
            }

            _hitPoints[partner] = 0;
            _alive[partner] = false;
            _target[partner] = -1;
            _waypoints[partner].Clear();
            _waypointIndex[partner] = 0;
            OnKilled(partner);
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
        FellGate(unit);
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

        mix(_gateRun.Count);
        foreach ((int section, int lead) in _gateRun)
        {
            mix((section * 65_537L) + lead);
        }
    }
}
