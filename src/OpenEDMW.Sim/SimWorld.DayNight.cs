namespace OpenEDMW.Sim;

/// <summary>
/// The day and night cycle the lobby can switch on. Time of day follows the tick count alone,
/// so every computer of a match agrees on it. Each cycle starts at dawn; the first
/// <see cref="NightStartPercent"/> percent is day, the rest night, when everyone sees less.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How far into a cycle night falls, in percent; day takes the rest before it.</summary>
    public const int NightStartPercent = 60;

    /// <summary>What sight is multiplied by at night: a tenth less.</summary>
    private static readonly Fix64 NightSightFactor = Fix64.FromRatio(9, 10);

    /// <summary>Ticks in one whole day and night; 0 when the match has no cycle.</summary>
    public int DayCycleTicks => Rules.DayCycleMinutes > 0 ? Rules.DayCycleMinutes * 60 * TicksPerSecond : 0;

    /// <summary>Ticks since the last dawn; 0 when the match has no cycle.</summary>
    public int TimeOfDayTicks => DayCycleTicks > 0 ? Tick % DayCycleTicks : 0;

    /// <summary>True while it is night; never when the match has no cycle.</summary>
    public bool IsNight
    {
        get
        {
            int cycle = DayCycleTicks;
            return cycle > 0 && (long)(Tick % cycle) * 100 >= (long)cycle * NightStartPercent;
        }
    }
}
