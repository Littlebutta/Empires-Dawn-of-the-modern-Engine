namespace OpenEDMW.Sim;

/// <summary>
/// What a shot leaves where it lands, from the object table (+820 names the object that comes
/// out where the shot comes down, +648 how long that object lasts):
/// <list type="bullet">
/// <item>a bomb with a timed fuse, the Korean Grenade Slinger's ("The thrown bomb has a timed
/// fuse, going off after it lands"): the grenade lies where it fell and bursts when the bomb
/// object's time is up, so a unit that walks off in time is spared;</item>
/// <item>a look at the place it struck, the V-2's, the atomic bomb's and the walking bombs'
/// ("V2 LOS death bomb", sight 6 for 20 seconds): the side that fired sees around the spot
/// for a while.</item>
/// </list>
/// Reading +648 as the lifetime in milliseconds is mine; the numbers are the table's.
/// </summary>
public sealed partial class SimWorld
{
    private readonly record struct TimedFuse(int Ticks, int Damage, Fix64 BlastRadius, int EdgePercent, int WeaponClass);

    private readonly record struct LandingSight(Fix64 Radius, int Ticks);

    private readonly SortedDictionary<int, TimedFuse> _fusedShots = new();
    private readonly SortedDictionary<int, LandingSight> _landingSights = new();

    /// <summary>
    /// A shot type comes down as a bomb with a timed fuse: it lies where it lands and bursts after
    /// <paramref name="delayTicks"/>, with the bomb's own harm, blast and weapon class (the shot's
    /// when zero or below zero). The bomb's weapon class is also what decides whom a unit that
    /// throws such shots can hurt at all: the Grenade Slinger's own class (9) hurts nothing, its
    /// bomb's (0) nearly everything.
    /// </summary>
    public void DefineFusedShot(int shotType, int delayTicks, int damage, Fix64 blastRadius, int edgePercent = 100, int weaponClass = -1)
    {
        if (shotType > 0 && delayTicks > 0)
        {
            _fusedShots[shotType] = new TimedFuse(delayTicks, Math.Max(0, damage), Fix64.Max(Fix64.Zero, blastRadius), Math.Clamp(edgePercent, 0, 100), weaponClass);
        }
    }

    /// <summary>The weapon class of the timed bomb a unit throws, when it throws one that names a class; -1 otherwise.</summary>
    private int FusedWeaponClassOf(int unit) =>
        _fusedShots.Count > 0 && unit >= 0 && unit < _projectileType.Count && _fusedShots.TryGetValue(_projectileType[unit], out TimedFuse fuse) ? fuse.WeaponClass : -1;

    /// <summary>True for a shot type that lies on the ground for a while before it bursts.</summary>
    public bool IsFusedShotType(int shotType) => _fusedShots.ContainsKey(shotType);

    /// <summary>
    /// A shot, missile or bomb type lets the side that fired it see around the place it struck:
    /// <paramref name="radius"/> tiles for <paramref name="ticks"/>.
    /// </summary>
    public void DefineLandingSight(int typeId, Fix64 radius, int ticks)
    {
        if (typeId > 0 && radius > Fix64.Zero && ticks > 0)
        {
            _landingSights[typeId] = new LandingSight(radius, ticks);
        }
    }

    /// <summary>
    /// A fused shot touches down: it becomes a bomb lying at the spot it came down on (on its
    /// target when it struck it, else where the target stood), to burst when its fuse runs out.
    /// </summary>
    private Projectile LayFusedBomb(Projectile shot, TimedFuse fuse)
    {
        bool struck = !shot.AtGround && shot.Target >= 0 && shot.Target < _alive.Count && _alive[shot.Target] && !Misses(shot);
        FixVector2 at = struck ? new FixVector2(_x[shot.Target], _y[shot.Target]) : shot.TargetAt;
        return shot with
        {
            From = at,
            TargetAt = at,
            LaunchTick = Tick,
            ArriveTick = Tick + fuse.Ticks,
            Damage = fuse.Damage > 0 ? fuse.Damage : shot.Damage,
            BlastRadius = fuse.BlastRadius > Fix64.Zero ? fuse.BlastRadius : shot.BlastRadius,
            BlastEdgePercent = fuse.BlastRadius > Fix64.Zero ? fuse.EdgePercent : shot.BlastEdgePercent,
            WeaponClass = fuse.WeaponClass >= 0 ? fuse.WeaponClass : shot.WeaponClass,
            AtGround = true,
            Fused = true,
        };
    }

    /// <summary>The side that fired sees around the place a shot of a type with a landing sight struck.</summary>
    private void SeeWhereStruck(int typeId, int owner, FixVector2 at)
    {
        if (owner > 0 && _landingSights.TryGetValue(typeId, out LandingSight sight))
        {
            _fogLights.Add(new FogLight(owner, at, sight.Radius, Tick + sight.Ticks));
        }
    }
}
