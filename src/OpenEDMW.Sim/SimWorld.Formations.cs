namespace OpenEDMW.Sim;

/// <summary>The formations of the game's "Set Formation" button: how a group lines up where it is sent.</summary>
public enum Formation
{
    /// <summary>None: each unit takes the free spot nearest the place.</summary>
    None = 0,

    /// <summary>A block about as deep as it is wide.</summary>
    ShortLine = 1,

    /// <summary>One long rank, shoulder to shoulder.</summary>
    LongLine = 2,

    /// <summary>One rank with a gap between each unit and the next.</summary>
    LooseLine = 3,

    /// <summary>Two ranks with gaps, the second standing behind the gaps of the first.</summary>
    StaggeredLine = 4,

    /// <summary>A narrow arrowhead: each pair stands two tiles behind the one before.</summary>
    DeepWedge = 5,

    /// <summary>A wide arrowhead: each pair stands half a tile behind the one before.</summary>
    ShallowWedge = 6,

    /// <summary>A ring whose units all face the way the group came ("Circle Formation - Facing Forwards").</summary>
    InwardCircle = 7,

    /// <summary>A ring whose units face outward ("Circle Formation - Facing Out").</summary>
    OutwardCircle = 8,
}

/// <summary>
/// Formations, facing and keeping together. The game's bar has eight formation buttons ("Assigns
/// short line formation to selected units" and so on); a formation is a standing order, and a
/// group sent somewhere lines up in it there, fronting the way it came. The manual's "Unit
/// Facing and Movement Speed": dragging the right mouse button draws an arrow that "tells the
/// units which way to face once they've reached their destination" and "to move to the
/// destination at the same speed, so they won't get separated en route". The game's tables hold
/// no spacings for the formations, so the shapes here are mine, drawn after their names and
/// button pictures.
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedDictionary<int, Formation> _formations = new();
    private readonly SortedDictionary<int, FixVector2> _arriveFacing = new();
    private readonly SortedDictionary<int, Fix64> _pace = new();
    private readonly SortedDictionary<int, (FixVector2 At, FixVector2 Face, int Returns)> _formationSpot = new();

    /// <summary>How far a unit may be shouldered off its place in a formation before it steps back, in tiles.</summary>
    private static readonly Fix64 FormationSlack = Fix64.FromRatio(1, 10);

    /// <summary>
    /// How often a unit steps back into its place after one move: later arrivals walk through
    /// the places of earlier ones, but units too big for their places must not jostle for ever.
    /// </summary>
    private const int FormationReturns = 4;

    /// <summary>The formation a unit has been told to keep.</summary>
    public Formation GetFormation(int unitId) => _formations.TryGetValue(unitId, out Formation formation) ? formation : Formation.None;

    /// <summary>True for units that can be put in a formation: those that move over land or water under their own power.</summary>
    public bool MayKeepFormation(int unitId) =>
        IsAlive(unitId) && !_buildingTypes.ContainsKey(_typeId[unitId]) && _speedPerTick[unitId] > Fix64.Zero && !IsAircraft(unitId);

    /// <summary>True while a unit holds its step to that of the slowest in its group.</summary>
    public bool KeepsPace(int unitId) => _pace.ContainsKey(unitId);

    /// <summary>
    /// The <see cref="PlayerCommand.TargetUnitId"/> of a <see cref="CommandType.Move"/> whose group
    /// walks at the pace of its slowest: the Interface tab's "Use Group Speed" (off at first).
    /// </summary>
    public const int MoveAtGroupSpeed = 1;

    /// <summary>
    /// Packs a direction for <see cref="CommandType.MoveFacing"/>: each part in thousandths,
    /// from -1000 to 1000.
    /// </summary>
    public static int PackFacing(int xThousandths, int yThousandths) =>
        ((Math.Clamp(xThousandths, -1000, 1000) + 2048) << 12) | (Math.Clamp(yThousandths, -1000, 1000) + 2048);

    private static FixVector2 UnpackFacing(int packed)
    {
        if (packed < 0)
        {
            return FixVector2.Zero;
        }

        int x = Math.Clamp(((packed >> 12) & 4095) - 2048, -1000, 1000);
        int y = Math.Clamp((packed & 4095) - 2048, -1000, 1000);
        return new FixVector2(Fix64.FromRatio(x, 1000), Fix64.FromRatio(y, 1000));
    }

    /// <summary>Carries out <see cref="CommandType.SetFormation"/>: <c>TargetUnitId</c> is the <see cref="Formation"/>.</summary>
    private void RunSetFormation(PlayerCommand command)
    {
        int wanted = command.TargetUnitId;
        if (wanted < (int)Formation.None || wanted > (int)Formation.OutwardCircle)
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            if (!MayKeepFormation(unit) || _owner[unit] != command.PlayerId)
            {
                continue;
            }

            if (wanted == (int)Formation.None)
            {
                _formations.Remove(unit);
            }
            else
            {
                _formations[unit] = (Formation)wanted;
            }
        }
    }

    /// <summary>A new order ends the facing and the shared pace of the last move.</summary>
    private void ForgetFormationMove(PlayerCommand command)
    {
        if ((_arriveFacing.Count == 0 && _pace.Count == 0 && _formationSpot.Count == 0)
            || command.Type is CommandType.SetFormation or CommandType.Shield or CommandType.AutoAbility or CommandType.SetStance or CommandType.Cheat)
        {
            return;
        }

        foreach (int unit in command.UnitIds)
        {
            _arriveFacing.Remove(unit);
            _pace.Remove(unit);
            _formationSpot.Remove(unit);
        }
    }

    /// <summary>Units that have reached the place of a formation move turn the way they were told and take their own pace again.</summary>
    private void StepFormationMoves()
    {
        if (_formationSpot.Count > 0)
        {
            StepFormationSpots();
        }

        if (_arriveFacing.Count == 0 && _pace.Count == 0)
        {
            return;
        }

        List<int>? done = null;
        foreach ((int unit, FixVector2 facing) in _arriveFacing)
        {
            if (!_alive[unit])
            {
                (done ??= new List<int>()).Add(unit);
            }
            else if (!IsMoving(unit))
            {
                Face(unit, facing);
                (done ??= new List<int>()).Add(unit);
            }
        }

        foreach ((int unit, _) in _pace)
        {
            if (!_alive[unit] || !IsMoving(unit))
            {
                (done ??= new List<int>()).Add(unit);
            }
        }

        if (done is not null)
        {
            foreach (int unit in done)
            {
                _arriveFacing.Remove(unit);
                _pace.Remove(unit);
            }
        }
    }

    /// <summary>
    /// Units of a formation that stand off their place, shouldered aside by the ones that came
    /// after them, step back into it and front the same way again. One that has gone to fight
    /// has left the formation.
    /// </summary>
    private void StepFormationSpots()
    {
        List<int>? gone = null;
        List<(int Unit, FixVector2 At, FixVector2 Face, int Returns)>? back = null;
        foreach ((int unit, (FixVector2 at, FixVector2 face, int returns)) in _formationSpot)
        {
            if (!_alive[unit] || _target[unit] >= 0)
            {
                (gone ??= new List<int>()).Add(unit);
            }
            else if (!IsMoving(unit) && !_arriveFacing.ContainsKey(unit)
                && new FixVector2(DeltaX(_x[unit], at.X), DeltaY(_y[unit], at.Y)).Length > FormationSlack)
            {
                (back ??= new List<(int, FixVector2, FixVector2, int)>()).Add((unit, at, face, returns));
            }
        }

        if (gone is not null)
        {
            foreach (int unit in gone)
            {
                _formationSpot.Remove(unit);
            }
        }

        if (back is null)
        {
            return;
        }

        foreach ((int unit, FixVector2 at, FixVector2 face, int returns) in back)
        {
            _waypoints[unit].Clear();
            _waypoints[unit].Add(at);
            _waypointIndex[unit] = 0;
            _arriveFacing[unit] = face;
            if (returns <= 1)
            {
                _formationSpot.Remove(unit);
            }
            else
            {
                _formationSpot[unit] = (at, face, returns - 1);
            }
        }
    }

    /// <summary>A unit's step while it keeps pace with a slower one of its group.</summary>
    private Fix64 GroupPace(int unit, Fix64 step) =>
        _pace.Count > 0 && _pace.TryGetValue(unit, out Fix64 pace) ? Fix64.Min(step, pace) : step;

    /// <summary>
    /// Where each unit of a formation stands, in the formation's own terms: tiles to the right
    /// of its front unit and tiles behind it. Circles are in whole tiles around their middle.
    /// </summary>
    private static List<(Fix64 Right, Fix64 Back)> FormationPlaces(Formation formation, int count)
    {
        var places = new List<(Fix64 Right, Fix64 Back)>(count);
        Fix64 half = Fix64.FromRatio(1, 2);
        void Ranks(int width, Fix64 gap, Fix64 depth, bool stagger)
        {
            width = Math.Max(1, width);
            for (int i = 0; i < count; i++)
            {
                int rank = i / width;
                int file = i % width;
                int inRank = Math.Min(width, count - (rank * width));
                // Each rank is centred on the line of march.
                Fix64 right = (Fix64.FromInt((2 * file) - (inRank - 1)) * gap * half) + (stagger && rank % 2 == 1 ? gap * half : Fix64.Zero);
                places.Add((right, Fix64.FromInt(rank) * depth));
            }
        }

        switch (formation)
        {
            case Formation.ShortLine:
            {
                int width = 1;
                while (width * width < count)
                {
                    width++;
                }

                Ranks(Math.Max(2, width), Fix64.One, Fix64.One, false);
                break;
            }

            case Formation.LongLine:
                Ranks(16, Fix64.One, Fix64.One, false);
                break;
            case Formation.LooseLine:
                Ranks(10, Fix64.FromInt(2), Fix64.FromInt(2), false);
                break;
            case Formation.StaggeredLine:
                Ranks(Math.Max(2, Math.Min(10, (count + 1) / 2)), Fix64.FromInt(2), Fix64.One, true);
                break;
            case Formation.DeepWedge:
            case Formation.ShallowWedge:
            {
                bool deep = formation == Formation.DeepWedge;
                places.Add((Fix64.Zero, Fix64.Zero));
                for (int i = 1; i < count; i++)
                {
                    int step = (i + 1) / 2;
                    int side = i % 2 == 1 ? 1 : -1;
                    places.Add(deep
                        ? (Fix64.FromInt(side * step), Fix64.FromInt(2 * step))
                        : (Fix64.FromInt(2 * side * step), Fix64.FromInt(step) * half));
                }

                break;
            }

            default:
            {
                // A ring of whole tiles, wide enough for everyone with a tile between neighbours when it can.
                int radius = 2;
                List<(int X, int Y)> ring = RingCells(radius);
                while (ring.Count < count * 2 && radius < 40)
                {
                    radius++;
                    ring = RingCells(radius);
                }

                for (int i = 0; i < count; i++)
                {
                    (int x, int y) = ring[(int)((long)i * ring.Count / count) % ring.Count];
                    places.Add((Fix64.FromInt(x), Fix64.FromInt(y)));
                }

                break;
            }
        }

        return places;
    }

    /// <summary>The tiles of a ring around a middle, in order round it.</summary>
    private static List<(int X, int Y)> RingCells(int radius)
    {
        var cells = new List<(int X, int Y)>();
        int low = (radius * radius) - radius;
        int high = (radius * radius) + radius;
        for (int y = -radius - 1; y <= radius + 1; y++)
        {
            for (int x = -radius - 1; x <= radius + 1; x++)
            {
                int squared = (x * x) + (y * y);
                if (squared > low && squared <= high)
                {
                    cells.Add((x, y));
                }
            }
        }

        // Round the ring: by half-plane first, then by the turn from one tile to the next.
        static int Half((int X, int Y) cell) => cell.Y > 0 || (cell.Y == 0 && cell.X > 0) ? 0 : 1;
        cells.Sort((a, b) =>
        {
            int halves = Half(a).CompareTo(Half(b));
            if (halves != 0)
            {
                return halves;
            }

            int cross = (a.X * b.Y) - (a.Y * b.X);
            return cross != 0 ? -cross.CompareTo(0) : ((a.X * a.X) + (a.Y * a.Y)).CompareTo((b.X * b.X) + (b.Y * b.Y));
        });
        return cells;
    }

    /// <summary>
    /// The tile each unit of a group in formation makes for, and the way it faces there. The
    /// formation is that of the first unit that has one; units without one are left out and go
    /// as they always did. Null when fewer than two units are in formation.
    /// </summary>
    private Dictionary<int, (int X, int Y, FixVector2 Face)>? PlanFormation(IReadOnlyList<int> units, FixVector2 target, FixVector2 heading)
    {
        var members = new List<int>();
        Formation formation = Formation.None;
        foreach (int unit in units)
        {
            if (_formations.TryGetValue(unit, out Formation own))
            {
                if (formation == Formation.None)
                {
                    formation = own;
                }

                members.Add(unit);
            }
        }

        if (members.Count < 2)
        {
            return null;
        }

        bool circle = formation is Formation.InwardCircle or Formation.OutwardCircle;
        List<(Fix64 Right, Fix64 Back)> places = FormationPlaces(formation, members.Count);
        // To the right of the way the group faces, with the map's y running down the screen.
        var right = new FixVector2(-heading.Y, heading.X);
        var spots = new List<(FixVector2 At, FixVector2 Face)>(places.Count);
        foreach ((Fix64 across, Fix64 back) in places)
        {
            if (circle)
            {
                var offset = new FixVector2(across, back);
                spots.Add((new FixVector2(target.X + across, target.Y + back), formation == Formation.OutwardCircle ? offset : heading));
            }
            else
            {
                spots.Add((new FixVector2(target.X + (right.X * across) - (heading.X * back), target.Y + (right.Y * across) - (heading.Y * back)), heading));
            }
        }

        // Each place in turn takes the nearest unit still without one, so that paths cross little.
        var plan = new Dictionary<int, (int X, int Y, FixVector2 Face)>();
        var free = new List<int>(members);
        foreach ((FixVector2 at, FixVector2 face) in spots)
        {
            int best = -1;
            Fix64 bestGap = Fix64.Zero;
            for (int i = 0; i < free.Count; i++)
            {
                Fix64 dx = DeltaX(_x[free[i]], at.X);
                Fix64 dy = DeltaY(_y[free[i]], at.Y);
                Fix64 gap = (dx * dx) + (dy * dy);
                if (best < 0 || gap < bestGap)
                {
                    best = i;
                    bestGap = gap;
                }
            }

            if (best < 0)
            {
                break;
            }

            plan[free[best]] = (at.X.FloorToInt(), at.Y.FloorToInt(), face);
            free.RemoveAt(best);
        }

        return plan;
    }

    /// <summary>The way a group heads for a place: from its middle to the place, as a vector one tile long.</summary>
    private FixVector2 HeadingOf(IReadOnlyList<int> units, FixVector2 target)
    {
        Fix64 sumX = Fix64.Zero;
        Fix64 sumY = Fix64.Zero;
        int count = 0;
        foreach (int unit in units)
        {
            // Measured from the place, so that a wrapping map gives the short way round.
            sumX += DeltaX(_x[unit], target.X);
            sumY += DeltaY(_y[unit], target.Y);
            count++;
        }

        if (count == 0)
        {
            return new FixVector2(Fix64.Zero, Fix64.One);
        }

        return UnitVector(new FixVector2(sumX / Fix64.FromInt(count), sumY / Fix64.FromInt(count)));
    }

    private static FixVector2 UnitVector(FixVector2 vector)
    {
        Fix64 length = vector.Length;
        return length > Fix64.FromRatio(1, 100)
            ? new FixVector2(vector.X / length, vector.Y / length)
            : new FixVector2(Fix64.Zero, Fix64.One);
    }

    private void MixFormations(Action<long> mix)
    {
        mix(_formations.Count);
        foreach ((int unit, Formation formation) in _formations)
        {
            mix(unit);
            mix((int)formation);
        }

        mix(_arriveFacing.Count);
        foreach ((int unit, FixVector2 facing) in _arriveFacing)
        {
            mix(unit);
            mix(facing.X.Raw);
            mix(facing.Y.Raw);
        }

        mix(_pace.Count);
        foreach ((int unit, Fix64 pace) in _pace)
        {
            mix(unit);
            mix(pace.Raw);
        }

        mix(_formationSpot.Count);
        foreach ((int unit, (FixVector2 at, FixVector2 face, int returns)) in _formationSpot)
        {
            mix(unit);
            mix(at.X.Raw);
            mix(at.Y.Raw);
            mix(face.X.Raw);
            mix(face.Y.Raw);
            mix(returns);
        }
    }
}
