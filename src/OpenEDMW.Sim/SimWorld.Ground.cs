namespace OpenEDMW.Sim;

/// <summary>Ground that stops most land units but not all of them.</summary>
[Flags]
public enum GroundPass
{
    /// <summary>Open land only.</summary>
    None = 0,

    /// <summary>Cliff faces ("Most land units cannot scale sheer cliffs").</summary>
    Cliffs = 1,

    /// <summary>Forests ("forests are impassible to most land units").</summary>
    Forests = 2,
}

/// <summary>
/// Units that go where others cannot. The manual: Commandos "climb cliffs and cross forests",
/// the Army Ranger is "capable of scaling cliffs", and with France's Partisans "all human units
/// can walk through forests". Each kind of such ground has a walk grid of its own (open land
/// plus the cliffs, plus the forests, or plus both), kept in step with buildings, walls and
/// gates like the land itself.
/// </summary>
public sealed partial class SimWorld
{
    private readonly NavGrid?[] _roughGrids = new NavGrid?[4];
    private readonly SortedDictionary<int, GroundPass> _typePass = new();
    private readonly SortedSet<int> _humanTypes = new();

    /// <summary>Gives the ground for units that cross cliffs, forests or both: open land plus what they cross.</summary>
    public void SetRoughGrid(GroundPass pass, NavGrid grid)
    {
        if (pass == GroundPass.None || (int)pass >= _roughGrids.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(pass));
        }

        if (grid.Width != Grid.Width || grid.Height != Grid.Height)
        {
            throw new ArgumentException("The grid must be as large as the land's.", nameof(grid));
        }

        _roughGrids[(int)pass] = grid;
    }

    /// <summary>Makes a unit type cross cliffs, forests or both.</summary>
    public void DefineGroundPass(int typeId, GroundPass pass)
    {
        if (pass == GroundPass.None)
        {
            _typePass.Remove(typeId);
        }
        else
        {
            _typePass[typeId] = pass & (GroundPass.Cliffs | GroundPass.Forests);
        }
    }

    /// <summary>Marks a unit type as people (not machines, beasts or ships): the ones Partisans lets through forests.</summary>
    public void DefineHumanType(int typeId) => _humanTypes.Add(typeId);

    /// <summary>What a unit crosses that stops others: its type's, and forests for the people of a player with Partisans.</summary>
    public GroundPass GetGroundPass(int unitId)
    {
        if ((_typePass.Count == 0 && _humanTypes.Count == 0) || (uint)unitId >= (uint)_typeId.Count)
        {
            return GroundPass.None;
        }

        int type = _typeId[unitId];
        GroundPass pass = _typePass.TryGetValue(type, out GroundPass own) ? own : GroundPass.None;
        if ((pass & GroundPass.Forests) == 0 && _humanTypes.Contains(type) && HasPower(_owner[unitId], CivPowers.Partisans))
        {
            pass |= GroundPass.Forests;
        }

        return pass;
    }

    /// <summary>True when a cell is open to units that cross the given kinds of ground (to everyone, for none).</summary>
    public bool IsOpenFor(GroundPass pass, int x, int y) =>
        (pass == GroundPass.None || (int)pass >= _roughGrids.Length ? Grid : _roughGrids[(int)pass] ?? Grid).IsWalkable(x, y);

    /// <summary>The ground of a unit that crosses cliffs or forests; null for everyone else, or when no such ground was given.</summary>
    private NavGrid? RoughGridOf(int unit)
    {
        GroundPass pass = GetGroundPass(unit);
        return pass == GroundPass.None ? null : _roughGrids[(int)pass];
    }

    /// <summary>A number for each kind of ground, to tell their connected pieces apart.</summary>
    private int GroundIndex(NavGrid grid)
    {
        if (grid == Grid)
        {
            return 0;
        }

        if (grid == _waterGrid)
        {
            return 1;
        }

        if (grid == _shoreGrid)
        {
            return 2;
        }

        int rough = Array.IndexOf(_roughGrids, grid);
        return rough > 0 ? rough + 2 : 6;
    }

    private void MixGround(Action<long> mix)
    {
        mix(_typePass.Count);
        foreach ((int type, GroundPass pass) in _typePass)
        {
            mix(type);
            mix((int)pass);
        }

        mix(_humanTypes.Count);
        foreach (int type in _humanTypes)
        {
            mix(type);
        }
    }
}
