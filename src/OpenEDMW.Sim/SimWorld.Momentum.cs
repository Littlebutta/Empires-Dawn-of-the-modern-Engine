namespace OpenEDMW.Sim;

/// <summary>
/// Units on the ground do not start at full speed: they pick up pace at the object table's
/// acceleration, as the original program does. Each physics step adds acceleration x step time
/// to the velocity and caps it at the top speed (0x5b8357). The acceleration is the table's
/// "Base Accel" (dbobjects +152) times the game variant's factor (0x7130e2), which is
/// dbgamevariant +248: 1 for Standard (Empire Builder) and 16 for Tournament (Action).
/// How the original slows a unit down before it stops or turns is not traced, so neither is modelled.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Ticks from standing to full speed in an Empire Builder game for a type the table gives no
    /// acceleration (half a second). Every moving object in the original's table has one, so
    /// this only covers types made up here.
    /// </summary>
    public const int AccelerationTicks = TicksPerSecond / 2;

    /// <summary>How many times faster units pick up pace in an Action game: dbgamevariant +248 of the Tournament row.</summary>
    public const int ActionAccelerationFactor = 16;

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
    /// The share of this tick's step a walking unit covers, after it picks up pace: from standing,
    /// each tick adds an even share until it reaches full speed.
    /// </summary>
    private Fix64 PaceStep(int unit, Fix64 step)
    {
        int ticks = _accelerationTicks.TryGetValue(_typeId[unit], out int own) ? own : AccelerationTicks;
        // The game leaves fliers and its ICBM family (the V-1 and V-2) out of Action's quicker
        // pick-up: their acceleration keeps the table's (0x713119..0x713136).
        bool quicker = Rules.Variant == GameVariant.Action && !_missileTypes.Contains(_typeId[unit]);
        int gain = Math.Max(1, 1000 * (quicker ? ActionAccelerationFactor : 1) / Math.Max(1, ticks));
        // A unit that walked last tick (or the one before, between two paths) keeps its pace.
        int was = _pacePermille.TryGetValue(unit, out (int Pace, long Tick) entry) && Tick - entry.Tick <= 2 ? entry.Pace : 0;
        int pace = Math.Min(1000, was + gain);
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
