namespace OpenEDMW.Sim;

/// <summary>How long each kind of unit takes to gather one unit of each resource (from the object table).</summary>
public sealed partial class SimWorld
{
    /// <summary>Milliseconds one tick stands for.</summary>
    public const int MillisecondsPerTick = 1000 / TicksPerSecond;

    private readonly Dictionary<int, int[]> _workMilliseconds = new();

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
        if (_workMilliseconds.TryGetValue(_typeId[unit], out int[]? times))
        {
            int ms = times[(int)GetGatherGroup(node)];
            if (ms > 0)
            {
                return ms;
            }
        }

        return Math.Max(1, _ticksPerResource[unit]) * MillisecondsPerTick;
    }
}
