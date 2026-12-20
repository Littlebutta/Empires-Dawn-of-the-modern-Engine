namespace OpenEDMW.Sim;

/// <summary>How long each kind of unit takes to gather one unit of each resource (from the object table).</summary>
public sealed partial class SimWorld
{
    /// <summary>Milliseconds one tick stands for.</summary>
    public const int MillisecondsPerTick = 1000 / TicksPerSecond;

    private readonly Dictionary<int, int[]> _workMilliseconds = new();

    // Everything each player's gatherers have handed in, by resource; for statistics only (it
    // decides nothing in the match).
    private readonly List<long[]> _gathered = new();

    private void NoteGathered(int player, int kind, int amount)
    {
        while (_gathered.Count <= player)
        {
            _gathered.Add(new long[ResourceKindCount]);
        }

        if ((uint)kind < (uint)ResourceKindCount)
        {
            _gathered[player][kind] += amount;
        }
    }

    /// <summary>All of a resource the player's gatherers have handed in since the match began.</summary>
    public long GetGathered(int player, ResourceKind kind) =>
        (uint)player < (uint)_gathered.Count && (uint)kind < (uint)ResourceKindCount ? _gathered[player][(int)kind] : 0;

    /// <summary>
    /// Sets how many milliseconds of work a unit of a type needs for one unit of each resource,
    /// indexed by <see cref="GatherGroup"/>. A zero entry falls back to the unit's own ticks per resource.
    /// </summary>
    public void DefineWorkTimes(int typeId, IReadOnlyList<int> millisecondsByGroup)
    {
        var times = new int[GatherGroupCount];
        for (int i = 0; i < times.Length && i < millisecondsByGroup.Count; i++)
        {
            times[i] = Math.Max(0, millisecondsByGroup[i]);
        }

        _workMilliseconds[typeId] = times;
    }

    /// <summary>Milliseconds the unit needs for one unit from the node, before bonuses.</summary>
    public int GetWorkMilliseconds(int unit, int node)
    {
        int slower = _nodeSpent[node] ? 100 / SpentMinePercent : 1;
        if (_workMilliseconds.TryGetValue(_typeId[unit], out int[]? times))
        {
            int ms = times[(int)GetGatherGroup(node)];
            if (ms > 0)
            {
                return ms * slower;
            }
        }

        return Math.Max(1, _ticksPerResource[unit]) * MillisecondsPerTick * slower;
    }

    /// <summary>
    /// How much a worked-out gold mine still gives, in percent of a full mine's pace: miners take
    /// four times as long for each unit and a mining camp pays a quarter.
    /// </summary>
    public const int SpentMinePercent = 25;

    /// <summary>What a worked-out gold mine shows as left; it is never taken from again.</summary>
    public const int SpentMineHolds = 1;

    /// <summary>
    /// Whether a gold mine is worked out: it stays on the map, darkened, and gives gold slowly
    /// for ever, so a long game can go on with farms and old mines (Devin: "when gold mines run
    /// out they turn partially black and give less gold but don't go away").
    /// </summary>
    public bool IsMineSpent(int node) => node >= 0 && node < _nodeSpent.Count && _nodeSpent[node];

    /// <summary>
    /// Takes an amount out of a tree, bush or mine. A land gold mine that runs dry is worked out
    /// and stays (see <see cref="IsMineSpent"/>); anything else that runs dry is gone.
    /// </summary>
    private void UseUpNode(int node, int amount)
    {
        if (_nodeSpent[node] || amount <= 0)
        {
            return;
        }

        _nodeAmount[node] = Math.Max(0, _nodeAmount[node] - amount);
        if (_nodeAmount[node] > 0)
        {
            return;
        }

        if ((ResourceKind)_nodeKind[node] == ResourceKind.Gold && !_nodeWater[node] && _nodeHome[node] < 0)
        {
            _nodeSpent[node] = true;
            _nodeAmount[node] = SpentMineHolds;
            return;
        }

        OnNodeEmptied(node);
    }
}
