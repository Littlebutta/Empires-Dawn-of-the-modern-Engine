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

    // Each walker's pace (thousandths of full speed) and the tick it was set, by unit; read twice
    // and written once for every walker in every tick, which a sorted table made a twentieth of
    // the tick late in a match. A unit without an entry stands.
    private int[] _walkPace = Array.Empty<int>();
    private long[] _walkPaceTick = Array.Empty<long>();
    private bool[] _hasWalkPace = Array.Empty<bool>();
    private int _walkPaceCount;

    /// <summary>Ticks from standing to full speed by type (0: the type has none of its own).</summary>
    private int[] _accelerationTicks = Array.Empty<int>();

    /// <summary>
    /// Ticks a type takes from standing to full speed in an Empire Builder game, from the game's
    /// object table (its speed over its acceleration). Types without one take
    /// <see cref="AccelerationTicks"/>.
    /// </summary>
    public void DefineAcceleration(int typeId, int ticks)
    {
        if (typeId < 0)
        {
            return;
        }

        if (typeId >= _accelerationTicks.Length)
        {
            Array.Resize(ref _accelerationTicks, typeId + 1);
        }

        _accelerationTicks[typeId] = Math.Max(1, ticks);
    }

    /// <summary>A unit's speed as a share of its full speed, in thousandths; 0 when it stands.</summary>
    public int GetPacePermille(int unitId) =>
        (uint)unitId < (uint)_hasWalkPace.Length && _hasWalkPace[unitId] && Tick - _walkPaceTick[unitId] <= 1 ? _walkPace[unitId] : 0;

    /// <summary>
    /// The share of this tick's step a walking unit covers, after it picks up pace: from standing,
    /// each tick adds an even share until it reaches full speed.
    /// </summary>
    private Fix64 PaceStep(int unit, Fix64 step)
    {
        int typeId = _typeId[unit];
        int ticks = (uint)typeId < (uint)_accelerationTicks.Length && _accelerationTicks[typeId] > 0 ? _accelerationTicks[typeId] : AccelerationTicks;
        // The game leaves fliers and its ICBM family (the V-1 and V-2) out of Action's quicker
        // pick-up: their acceleration keeps the table's (0x713119..0x713136).
        bool quicker = Rules.Variant == GameVariant.Action && !_missileTypes.Contains(typeId);
        int gain = Math.Max(1, 1000 * (quicker ? ActionAccelerationFactor : 1) / Math.Max(1, ticks));
        // A unit that walked last tick (or the one before, between two paths) keeps its pace.
        int was = (uint)unit < (uint)_hasWalkPace.Length && _hasWalkPace[unit] && Tick - _walkPaceTick[unit] <= 2 ? _walkPace[unit] : 0;
        int pace = Math.Min(1000, was + gain);
        if (unit >= _hasWalkPace.Length)
        {
            int size = Math.Max(unit + 1, _hasWalkPace.Length * 2);
            Array.Resize(ref _walkPace, size);
            Array.Resize(ref _walkPaceTick, size);
            Array.Resize(ref _hasWalkPace, size);
        }

        if (!_hasWalkPace[unit])
        {
            _hasWalkPace[unit] = true;
            _walkPaceCount++;
        }

        _walkPace[unit] = pace;
        _walkPaceTick[unit] = Tick;
        return step * Fix64.FromRatio(pace, 1000);
    }

    /// <summary>The unit stands: it picks up pace again from a standstill.</summary>
    private void ForgetPace(int unit)
    {
        if ((uint)unit < (uint)_hasWalkPace.Length && _hasWalkPace[unit])
        {
            _hasWalkPace[unit] = false;
            _walkPaceCount--;
        }
    }

    private void MixMomentumState(Action<long> mix)
    {
        // As the sorted table was mixed: the count, then each unit's entry in unit order.
        mix(_walkPaceCount);
        for (int unit = 0; unit < _hasWalkPace.Length; unit++)
        {
            if (_hasWalkPace[unit])
            {
                mix(unit);
                mix(_walkPace[unit]);
                mix(_walkPaceTick[unit]);
            }
        }
    }
}
