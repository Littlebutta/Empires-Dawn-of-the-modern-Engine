using System;
using Godot;
using OpenEDMW.Sim;
using OpenEDMW.Assets.Models;

namespace OpenEDMW.Client;

/// <summary>What a part of a model does on its own while the unit is drawn.</summary>
public enum MovingPart
{
    /// <summary>Moves with the body.</summary>
    Fixed,

    /// <summary>A turret ("turret_01" in the tank models): turns toward what the unit shoots at.</summary>
    Turret,

    /// <summary>A road wheel ("wheel"): rolls as the unit drives.</summary>
    Wheel,

    /// <summary>
    /// A part that turns on its own upright axis without end ("orbital_cw_350_1", "orbital_ccw_700_02"):
    /// a propeller, a windmill's sails, a clock's hands; it turns in the object shader (see <see cref="TerrainView.OrbitalSpin"/>).
    /// </summary>
    Orbital,

    /// <summary>A tank's tracks ("tread_0.90"): the texture rolls on as the unit drives (see <see cref="TerrainView.TreadSpeed"/>).</summary>
    Tread,
}

/// <summary>
/// Tanks and other turreted models: the game's models carry the turret and the road wheels as
/// child models of their own, each pivoting on its own origin. The hull of a tank that stands
/// and fights stays put while the turret swings onto the target, and the wheels roll as it drives.
/// </summary>
public partial class TerrainView
{
    /// <summary>How fast a turret swings, in radians per second (my choice: a half turn in under 1.3 s).</summary>
    private const float TurretTurnRate = 2.5f;

    private static MovingPart PartKindOf(string name)
    {
        if (name.StartsWith("turret", StringComparison.OrdinalIgnoreCase))
        {
            return MovingPart.Turret;
        }

        if (name.StartsWith("orbital", StringComparison.OrdinalIgnoreCase))
        {
            return MovingPart.Orbital;
        }

        if (name.StartsWith("tread_", StringComparison.OrdinalIgnoreCase))
        {
            return MovingPart.Tread;
        }

        return name.StartsWith("wheel", StringComparison.OrdinalIgnoreCase)
            ? MovingPart.Wheel
            : MovingPart.Fixed;
    }

    /// <summary>
    /// A wheel placed by a mirroring transform. The game's files hold exactly one: the Panzer IV's
    /// "wheel02", a left sprocket mirrored onto the right side just behind the real right sprocket,
    /// so two toothed discs showed through each other there. A mirror turns the faces of a part
    /// inside out; Godot turns them back, which is what brought this one into view. My reading is
    /// that the original never showed it from outside, so it is left out.
    /// </summary>
    private static bool IsMirroredWheel(CemModel model)
    {
        if (PartKindOf(model.Name) != MovingPart.Wheel || model.Frames.Count == 0)
        {
            return false;
        }

        System.Numerics.Matrix4x4 m = model.Frames[0].Transform;
        float turn = (m.M11 * ((m.M22 * m.M33) - (m.M23 * m.M32)))
            - (m.M12 * ((m.M21 * m.M33) - (m.M23 * m.M31)))
            + (m.M13 * ((m.M21 * m.M32) - (m.M22 * m.M31)));
        return turn < 0f;
    }

    /// <summary>
    /// The turn to give one turret part so that it points where the unit aims. The models set
    /// some turrets facing aft (a battleship's rear guns have their part turned half round), so
    /// the part's own resting heading is taken off.
    /// </summary>
    private static Basis TurretTurn(PlayUnit unit, Basis partRest)
    {
        Vector3 ahead = partRest * Vector3.Forward;
        float rest = MathF.Atan2(-ahead.X, -ahead.Z);
        return new Basis(Vector3.Up, Mathf.Wrap(unit.TurretYaw - rest, -Mathf.Pi, Mathf.Pi));
    }

    /// <summary>Swings the turret toward where it should point: the target while fighting, straight ahead on the move.</summary>
    private void TurnTurret(PlayUnit unit, int id, bool moving, float delta)
    {
        if (!unit.Group.HasTurret || _world is null)
        {
            return;
        }

        float rate = TurretTurnRate;
        if (_world.AimsGun(id))
        {
            // The simulation turns the gun and fires only once it is on target; the turret shows its aim.
            Vector2 aim = ToVector(_world.GetAim(id));
            if (aim.LengthSquared() > 1e-8f)
            {
                unit.TurretWanted = Mathf.Wrap(MathF.Atan2(-aim.X, aim.Y) - unit.Yaw, -Mathf.Pi, Mathf.Pi);
            }

            rate = TurretTurnRate * 3f;
        }
        else if (moving || _world.GetTarget(id) < 0)
        {
            unit.TurretWanted = moving ? 0f : unit.TurretWanted;
        }

        float gap = Mathf.Wrap(unit.TurretWanted - unit.TurretYaw, -Mathf.Pi, Mathf.Pi);
        float most = rate * delta;
        unit.TurretYaw = Mathf.Wrap(unit.TurretYaw + Math.Clamp(gap, -most, most), -Mathf.Pi, Mathf.Pi);
    }

    /// <summary>How quickly a drawn vehicle catches up with its simulated place, per second.</summary>
    private const float VehicleFollowRate = 10f;

    /// <summary>How fast a vehicle's hull turns, in radians per second.</summary>
    private const float VehicleTurnRate = 3f;

    /// <summary>
    /// How fast a vehicle's hull is drawn turning: at least <see cref="VehicleTurnRate"/>, and as
    /// fast as the simulation swings it round (an Action game turns 8 times faster), so the drawn
    /// hull does not lag behind a tank that has already turned and driven off.
    /// </summary>
    private float HullTurnRate(SceneryModel model) =>
        MathF.Max(VehicleTurnRate, model.TurnRate * (Rules.Variant == GameVariant.Action ? SimWorld.ActionTurnFactor : 1));

    /// <summary>Tanks, guns and other wheeled or turreted units.</summary>
    private static bool IsHeavyVehicle(PlacedGroup group) =>
        group.HasTurret || (group.PartKinds is { } kinds && Array.IndexOf(kinds, MovingPart.Wheel) >= 0);

    /// <summary>Shot type of an aimed shell for direct fire ("PROJ - Artillery Shell - High Velocity").</summary>
    private const int DirectShellType = 289;

    /// <summary>Shot type of a lobbed shell ("PROJ - Artillery Shell").</summary>
    private const int LobbedShellType = 100;

    /// <summary>How fast a tank's turret is aimed by the simulation, in radians per second (my choice).</summary>
    private const float TurretAimRate = 1.6f;

    /// <summary>How fast a field gun is swung round onto a target, in radians per second (my choice).</summary>
    private const float GunAimRate = 0.9f;

    /// <summary>How far off the target a gun may point and still fire, in radians.</summary>
    private const float AimTolerance = 0.08f;

    /// <summary>True when a model has a turret part.</summary>
    private static bool HasTurretPart(CemModel model)
    {
        if (PartKindOf(model.Name) == MovingPart.Turret)
        {
            return true;
        }

        foreach (CemModel child in model.Children)
        {
            if (HasTurretPart(child))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A cannon of a tank or a gun crew (not a machine gun, a rifle or an aircraft): its shots
    /// are shells that fly and must hit, and it has to be aimed before it fires.
    /// </summary>
    private static bool IsCannon(SceneryModel model)
    {
        if (model.Attack <= 0 || model.AttackRange <= 2.5f || model.Flies)
        {
            return false;
        }

        string name = model.Name;
        if (name.Contains("Machine Gun", StringComparison.OrdinalIgnoreCase) || name.Contains("Gatling", StringComparison.OrdinalIgnoreCase)
            || name.Contains(" MG", StringComparison.Ordinal))
        {
            return false;
        }

        string texture = model.TextureName;
        return HasTurretPart(model.Model)
            || texture.StartsWith("gun_", StringComparison.OrdinalIgnoreCase)
            || texture.StartsWith("tnk_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>How fast a sailing warship swings round to bring its guns to bear, in radians a second.</summary>
    private const float BroadsideTurnRate = 0.7f;

    /// <summary>How far off side-on a broadside may still fire, in radians.</summary>
    private const float BroadsideTolerance = 0.2f;

    /// <summary>
    /// A warship (family 21) with no turret in its model and cannon balls for shots: the Mary
    /// Rose, the Victory, the galleons and ships of the line, which fire from their sides.
    /// </summary>
    private bool IsBroadsideShip(SceneryModel model) =>
        model.FamilyId == WarshipFamily && model.Attack > 0 && !HasTurretPart(model.Model)
        && _resolveScenery?.Invoke(StatsFor(model).ProjectileType) is { } shot
        && (shot.Name.Contains("Cannon Ball", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Stone Ball", StringComparison.OrdinalIgnoreCase));

    private const int WarshipFamily = 21;

    /// <summary>The shell a cannon with no shot of its own in the tables fires: lobbed for indirect guns, else straight.</summary>
    private static int ShellFor(SceneryModel model)
    {
        string name = model.Name;
        bool lobbed = name.Contains("INDIRECT", StringComparison.OrdinalIgnoreCase) || name.Contains("Howitzer", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mortar", StringComparison.OrdinalIgnoreCase) || name.Contains("Artillery", StringComparison.OrdinalIgnoreCase);
        return lobbed ? LobbedShellType : DirectShellType;
    }

    /// <summary>True for shot types that burst: shells and cannon balls.</summary>
    private bool IsBurstingShot(int shotType) =>
        shotType == DirectShellType || shotType == LobbedShellType
        || shotType > 0 && _resolveScenery?.Invoke(shotType) is { } shot
        && (shot.Name.Contains("Shell", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Cannon Ball", StringComparison.OrdinalIgnoreCase)
            || shot.Name.Contains("Area Effect", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Stone Ball", StringComparison.OrdinalIgnoreCase)
            || shot.Name.Contains("Bomb", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Rocket", StringComparison.OrdinalIgnoreCase)
            || shot.Name.Contains("Missile", StringComparison.OrdinalIgnoreCase));

    /// <summary>True for a shot that only strikes and never bursts: an arrow, a bolt, a spear, a javelin, a bullet.</summary>
    private bool IsLightShot(int shotType) =>
        shotType > 0 && _resolveScenery?.Invoke(shotType) is { } shot
        && (shot.Name.Contains("Arrow", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Bolt", StringComparison.OrdinalIgnoreCase)
            || shot.Name.Contains("Spear", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Javelin", StringComparison.OrdinalIgnoreCase)
            || shot.Name.Contains("Bullet", StringComparison.OrdinalIgnoreCase) || shot.Name.Contains("Dart", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when a model, or any of its child models, is a moving part of this kind.</summary>
    private static bool HasPartOfKind(CemModel model, MovingPart kind)
    {
        if (PartKindOf(model.Name) == kind)
        {
            return true;
        }

        foreach (CemModel child in model.Children)
        {
            if (HasPartOfKind(child, kind))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The unit set "Q Invalid Units For Default Unit Behavior": citizens, priests and prophets,
    /// transports, carriers, the drummer, the surgeon, the falcon and the wolf, the Katyusha and
    /// the Cho-ku-nu. Their new units keep their own behaviour.
    /// </summary>
    private const int NoDefaultBehaviourSet = 414;

    /// <summary>Power one Arrow Barrage costs (dbcalamity "Q Chokunu Arrow Barrage" +224).</summary>
    private const int ArrowBarragePower = 60;

    /// <summary>Tells the simulation that a unit type's cannon must be aimed, and that its shells burst.</summary>
    private void DefineGunHandling(SimWorld world, int typeId, SceneryModel model)
    {
        world.DefinePopulationCost(typeId, model.PopulationCost);
        world.DefineDefence(typeId, model.DamageType, model.Armour);
        world.DefineObjectKind(typeId, model.ObjectKind);
        DefineShotArc(world, typeId, model);
        if (model.FamilyId != BuildingFamily && model.Speed > 0f)
        {
            // The behaviour the table starts the unit in.
            world.DefineDefaultStance(typeId, model.DefaultBehaviour switch
            {
                1 => UnitStance.StandGround,
                2 => UnitStance.Guard,
                8 => UnitStance.Passive,
                _ => UnitStance.Aggressive,
            });

            // The player's Default Unit Behavior is for the units with the behaviour button, but
            // not those of the set "Invalid Units For Default Unit Behavior" (Empires_DMW.exe 0x702b39).
            if (model.SetsBehaviour && (_unitSetTable is null || !_unitSetTable.Has(NoDefaultBehaviourSet) || !_unitSetTable.Contains(NoDefaultBehaviourSet, model.FamilyId, typeId)))
            {
                world.DefineTakesDefaultStance(typeId);
            }
        }

        if (!model.Flies && model.Magazine > 1 && model.RefillSeconds > 0f)
        {
            world.DefineMagazine(typeId, model.Magazine, (int)MathF.Round(model.RefillSeconds * SimWorld.TicksPerSecond));
        }
        else if (!model.Flies && model.Magazine > 1 && model.PowerMax > 0 && model.PowerRecharge > 0f && model.FamilyId != BuildingFamily)
        {
            // A magazine with no reload time and Power to spend: the Cho-ku-nu's Arrow Barrage,
            // fifty bolts for sixty Power (the calamity table's "Chokunu Arrow Barrage").
            world.DefineBarrage(typeId, model.Magazine, ArrowBarragePower);
        }

        if (!model.Flies && model.Speed > 0f && model.FamilyId != WarshipFamily
            && (HasPartOfKind(model.Model, MovingPart.Turret) || HasPartOfKind(model.Model, MovingPart.Wheel)))
        {
            // Tanks, armoured cars and towed guns swing round to their path before they drive off.
            world.DefineTurnsInPlace(typeId, model.TurnRate > 0.05f ? model.TurnRate : VehicleTurnRate);
        }

        if (!model.Flies && model.Speed > 0f && model.Acceleration > 0.01f)
        {
            // Time from standing to full speed: the table's speed over its acceleration (a
            // knight a quarter of a second, a tank nearly one, a battleship two).
            world.DefineAcceleration(typeId, Math.Clamp((int)MathF.Round(model.Speed / model.Acceleration * SimWorld.TicksPerSecond), 1, 10 * SimWorld.TicksPerSecond));
        }

        int shot = StatsFor(model).ProjectileType;
        if (IsBurstingShot(shot))
        {
            world.DefineBurstingShot(shot);
        }

        if (IsBroadsideShip(model))
        {
            // A sailing warship's cannon line its sides: the hull itself turns side-on to fire.
            world.DefineBroadside(typeId, BroadsideTurnRate, BroadsideTolerance);
        }
        else if (IsCannon(model))
        {
            // A turret turns at the table's traverse (tanks 0.87 rad/s, a battleship's 3.5); a gun
            // without one is swung round whole, so it turns no faster than the piece itself can
            // (the table's "Max Ang Vel": a field cannon 1.75 rad/s, a trebuchet 0.35).
            bool turret = HasTurretPart(model.Model);
            float rate = turret && model.GunTraverse > 0.05f ? model.GunTraverse
                : !turret && model.TurnRate > 0.05f ? model.TurnRate
                : turret ? TurretAimRate : GunAimRate;
            world.DefineAimingGun(typeId, rate, AimTolerance);
        }
    }
}
