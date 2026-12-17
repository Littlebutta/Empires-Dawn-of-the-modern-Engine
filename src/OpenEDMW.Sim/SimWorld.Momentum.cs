namespace OpenEDMW.Sim;

/// <summary>
/// Units on the ground do not start at full speed: they pick up pace over a moment and lose
/// some of it on a sharp turn. The original's manual says units "turn and accelerate up to full
/// speed faster in Action games", so Action halves the time. The time comes from the object
/// table where it gives an acceleration, and is my guess where it gives none.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks from standing to full speed in an Empire Builder game (half a second).</summary>
    public const int AccelerationTicks = TicksPerSecond / 2;

    /// <summary>The share of full speed, in thousandths, a unit has on its first step.</summary>
    private const int StartingPacePermille = 200;

    /// <summary>The share of its pace a unit keeps through a turn of more than a right angle.</summary>
    private const int SharpTurnPacePermille = 500;

    private readonly SortedDictionary<int, (int Pace, long Tick)> _pacePermille = new();
    private readonly SortedDictionary<int, int> _accelerationTicks = new();

    /// <summary>
    /// Ticks a type takes from standing to full speed in an Empire Builder game, from the game's
    /// object table (its speed over its acceleration). Types without one take
    /// <see cref="AccelerationTicks"/>.
    /// </summary>
    public void DefineAcceleration(int typeId, int ticks) => _accelerationTicks[typeId] = Math.Max(1, ticks);

    /// <summary>A unit's speed as a share of its full speed, in thousandths; 0 when it stands.</summary>
    public int GetPacePermille(int unitId) =>
        _pacePermille.TryGetValue(unitId, out (int Pace, long Tick) entry) && Tick - entry.Tick <= 1 ? entry.Pace : 0;

    /// <summary>
    /// The share of this tick's step a walking unit covers, after it picks up pace; a turn of
    /// more than a right angle from its last heading costs it some.
    /// </summary>
    private Fix64 PaceStep(int unit, Fix64 step, FixVector2 heading)
    {
        int ticks = _accelerationTicks.TryGetValue(_typeId[unit], out int own) ? own : AccelerationTicks;
        int gain = Math.Max(1, (1000 - StartingPacePermille) / Math.Max(1, Rules.Variant == GameVariant.Action ? ticks / 2 : ticks));
        // A unit that walked last tick (or the one before, between two paths) keeps its pace.
        int was = _pacePermille.TryGetValue(unit, out (int Pace, long Tick) entry) && Tick - entry.Tick <= 2 ? entry.Pace : 0;
        int pace = was > 0 ? Math.Min(1000, was + gain) : StartingPacePermille;
        if (was > 0 && (heading.X * _facingX[unit]) + (heading.Y * _facingY[unit]) < Fix64.Zero)
        {
            pace = Math.Max(StartingPacePermille, pace * SharpTurnPacePermille / 1000);
        }

        _pacePermille[unit] = (pace, Tick);
        return step * Fix64.FromRatio(pace, 1000);
    }

    private void MixMomentumState(Action<long> mix)
    {
        mix(_pacePermille.Count);
        foreach ((int unit, (int pace, long tick)) in _pacePermille)
        {
            mix(unit);
            mix(pace);
            mix(tick);
        }
    }
}
