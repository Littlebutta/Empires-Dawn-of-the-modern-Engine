using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Fighting as the player sees it: the pace of attacks from the game's tables, one swing of the attack
/// animation per blow, and the shots of ranged units flying to their targets.
/// </summary>
public partial class TerrainView
{
    /// <summary>
    /// How fast ability shots fly: the object table's speed of the shot times this, in tiles per
    /// second. Not proven: a guess. Arcing shots, rockets, torpedoes and bombs do not use it for
    /// their time in the air.
    /// </summary>
    private const float ProjectileSpeedScale = 5f;

    /// <summary>Object kind (+292) of shots thrown in an arc: arrows, cannon balls, shells.</summary>
    private const int ArcingShotKind = 9;

    /// <summary>Object kind (+292) of bombs and charges, which fly at their own table speed.</summary>
    private const int BombShotKind = 11;

    /// <summary>
    /// The object a unit type fires, or 0. A cannon with no shot of its own in the tables (tanks,
    /// field guns) fires a shell that flies. Every unit that has a shot in the tables fires it,
    /// however short its reach: bombs fall from bombers right over their target, axes and flames fly
    /// two tiles. Citizens are the exception: the table names an arrow for them, but they fight with
    /// their tools.
    /// </summary>
    private int ShotObjectFor(SceneryModel model)
    {
        int projectile = model.ProjectileId > 0 ? model.ProjectileId : IsCannon(model) ? ShellFor(model) : 0;
        return projectile > 0 && (model.AttackRange > 2.5f || model.Flies || model.FamilyId != CitizenFamily) ? projectile : 0;
    }

    /// <summary>Object kind (+292) of rockets: missiles, Katyusha rockets, Panzerfausts, tracers.</summary>
    private const int RocketShotKind = 12;

    /// <summary>
    /// Object kind (+292) of the torpedo. The class table (0x708a15, case 20 -> 0x710852) gives it
    /// the same flight model as rockets (EEPMMissile, global 0x9a01ac).
    /// </summary>
    private const int TorpedoShotKind = 20;

    /// <summary>Tells the simulation how a unit type's shot flies: thrown in an arc, or a rocket that speeds up.</summary>
    private void DefineShotArc(SimWorld world, int typeId, SceneryModel model)
    {
        int projectile = ShotObjectFor(model);
        if (projectile <= 0 || _resolveScenery?.Invoke(projectile) is not { } shot || !float.IsFinite(shot.Acceleration) || !float.IsFinite(shot.Speed))
        {
            return;
        }

        if (shot.ObjectKind == ArcingShotKind)
        {
            world.DefineArcingShot(typeId, Fix64.FromFloatData(shot.Acceleration));
        }
        else if (shot.ObjectKind is RocketShotKind or TorpedoShotKind)
        {
            world.DefineRocketShot(typeId, Fix64.FromFloatData(shot.Speed), Fix64.FromFloatData(shot.Acceleration));
        }
    }

    /// <summary>How high a shot arcs, as a share of the distance it flies.</summary>
    private const float ShotArc = 0.12f;

    private readonly Dictionary<int, List<(ArrayMesh Mesh, Transform3D Local)>?> _shotMeshes = new();
    private readonly List<Node3D> _shotNodes = new();
    private Node3D? _shotRoot;
    private readonly List<int> _fighters = new();
    private int[,]? _damageTable;
    private int[,]? _toHitTable;
    private Func<int, WeaponInfo?>? _weaponLookup;

    /// <summary>
    /// The game's combat tables: the family damage table (percent of each weapon class's damage each
    /// family takes) and how each object type fights. Every match started later uses them.
    /// </summary>
    public void SetCombatTables(int[,]? damagePercent, Func<int, WeaponInfo?>? weaponLookup, int[,]? toHitPercent = null)
    {
        _toHitTable = toHitPercent;
        _damageTable = damagePercent;
        _weaponLookup = weaponLookup;
    }

    private IReadOnlyDictionary<int, AreaEffect>? _areaEffectTable;
    private UnitSetTable? _unitSetTable;
    private IReadOnlyDictionary<int, SpecialUnit>? _specialUnitTable;

    /// <summary>
    /// The game's tables of area effects (healing and speed around a building or unit), of the
    /// unit sets that say whom an effect works on, and of the special forms of units (dug in,
    /// behind a pavise). Null for a table the install does not have.
    /// </summary>
    public void SetEffectTables(IReadOnlyDictionary<int, AreaEffect>? areaEffects, UnitSetTable? unitSets, IReadOnlyDictionary<int, SpecialUnit>? specialUnits)
    {
        _areaEffectTable = areaEffects;
        _unitSetTable = unitSets;
        _specialUnitTable = specialUnits;
    }

    /// <summary>Hands a new world the combat tables.</summary>
    private void DefineCombat(SimWorld world)
    {
        if (_damageTable is not null)
        {
            world.DefineDamageTable(_damageTable);
        }

        if (_toHitTable is not null)
        {
            world.DefineToHitTable(_toHitTable);
        }

        if (_weaponLookup is not null)
        {
            world.DefineWeaponLookup(_weaponLookup);
        }
    }

    /// <summary>
    /// The fighting values of a unit type for the simulation. One attack takes the table's reload time,
    /// counted from the start of one swing to the start of the next: the game starts the reload as the
    /// swing begins and swings again once it is over (the Reloaded condition, 0x6fc953, waits on
    /// nothing else), cutting a longer swing short (the Cho-ku-nu's 0.35 s swing every 0.2 s). The
    /// blow lands, or the shot leaves, when the swing reaches the frame of the unit's weapon sound
    /// (<see cref="SceneryModel.AttackBlowFrame"/>); with no such frame, as the swing begins.
    /// </summary>
    private UnitStats StatsFor(SceneryModel model)
    {
        int animationTicks = 0;
        int windup = 0;
        AnimationRange swing = model.AttackAnimation;
        if (swing.IsValid)
        {
            animationTicks = (int)Math.Ceiling(swing.FrameCount * swing.MillisecondsPerFrame * SimWorld.TicksPerSecond / 1000.0);
            if (model.AttackBlowFrame > swing.FirstFrame && model.AttackBlowFrame <= swing.LastFrame)
            {
                windup = (int)Math.Round((model.AttackBlowFrame - swing.FirstFrame) * swing.MillisecondsPerFrame * SimWorld.TicksPerSecond / 1000.0);
            }
        }

        int reloadTicks = model.ReloadSeconds > 0f ? (int)Math.Round(model.ReloadSeconds * SimWorld.TicksPerSecond) : Math.Max(AttackCooldownTicks, animationTicks);
        int cooldown = Math.Max(1, reloadTicks - windup);

        Fix64 shotSpeed = Fix64.Zero;
        int shotType = 0;
        int projectile = ShotObjectFor(model);
        if (projectile > 0)
        {
            float tilesPerSecond = 10f;
            if (_resolveScenery?.Invoke(projectile) is { Speed: > 0.01f } shot && float.IsFinite(shot.Speed))
            {
                // A bomb (kind 11) falls at its own table speed (0x729afe returns +0xfc for kind 11).
                // Arcing shots (kind 9), rockets (kind 12) and torpedoes (kind 20) get their time in
                // the air from SimWorld.DefineArcingShot / DefineRocketShot; this speed then only
                // marks the unit as a shooter.
                tilesPerSecond = shot.ObjectKind == BombShotKind ? shot.Speed : shot.Speed * ProjectileSpeedScale;
            }

            shotSpeed = Fix64.FromFloatData(tilesPerSecond / SimWorld.TicksPerSecond);
            shotType = projectile;
        }

        return new UnitStats(
            model.HitPoints,
            model.Attack,
            Fix64.FromFloatData(model.AttackRange),
            Fix64.FromFloatData(model.LineOfSight),
            cooldown,
            windup,
            shotSpeed,
            shotType);
    }

    /// <summary>
    /// The attack animation plays once from the start of each swing, and between swings the unit holds
    /// its last frame: the game pauses an attack animation on its end until the next swing (an attack
    /// record's pause is 50 seconds, cut short by the reload: 0x70d441) rather than letting the unit
    /// stand idle. Returns false when the unit has no swing to show.
    /// </summary>
    private bool ShowSwing(PlayUnit unit, int id, float blend)
    {
        if (_world is null)
        {
            return false;
        }

        AnimationRange attack = unit.Group.Model.AttackAnimation;
        int started = _world.GetLastAttackTick(id);
        if (!IsUsable(attack, unit.Group.Model) || started < 0)
        {
            return false;
        }

        double seconds = (_world.Tick - started + blend) * TickSeconds;
        if (seconds < 0)
        {
            return false;
        }

        if (seconds * 1000.0 / attack.MillisecondsPerFrame >= attack.FrameCount - 1)
        {
            // The end of the swing, held without easing back toward its first frame.
            ShowFrame(unit, attack.LastFrame);
        }
        else
        {
            ShowAnimation(unit, attack, seconds);
        }

        return true;
    }

    /// <summary>Draws every shot in flight along a low arc from the shooter to where its target is now.</summary>
    private void DrawShots(float blend)
    {
        if (_world is null)
        {
            return;
        }

        if (_shotRoot is null)
        {
            _shotRoot = new Node3D();
            _scenery.AddChild(_shotRoot);
        }

        IReadOnlyList<Projectile> shots = _world.Projectiles;
        int shown = 0;
        _shotsNow.Clear();
        foreach (Projectile shot in shots)
        {
            if (shot.Shooter >= 0 && shot.Shooter < _playUnits.Count && !shot.Dropped && !shot.Fused)
            {
                // Every shot is heard as it leaves: towers and ships included, which have no
                // fighting animation of their own to carry the sound.
                PlayShotSound(_playUnits[shot.Shooter], shot);
            }

            List<(ArrayMesh Mesh, Transform3D Local)>? parts = ShotMeshes(shot.Type);
            if (parts is null && !_shotMeshes.ContainsKey(-shot.Type))
            {
                _shotMeshes[-shot.Type] = null;
                GD.Print($"Shots: no model for shot type {shot.Type} ({_resolveScenery?.Invoke(shot.Type)?.Name ?? "not in the install"})");
            }

            if (parts is null || shot.Target >= _playUnits.Count)
            {
                continue;
            }

            Node3D node;
            if (shown < _shotNodes.Count)
            {
                node = _shotNodes[shown];
            }
            else
            {
                node = new Node3D();
                _shotRoot.AddChild(node);
                _shotNodes.Add(node);
            }

            if (node.GetChildCount() == 0 || (int)node.GetMeta("type", -1) != shot.Type)
            {
                foreach (Node child in node.GetChildren())
                {
                    child.QueueFree();
                }

                foreach ((ArrayMesh mesh, Transform3D local) in parts)
                {
                    node.AddChild(new MeshInstance3D { Mesh = mesh, Transform = local, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
                }

                node.SetMeta("type", shot.Type);
            }

            shown++;
            float total = Math.Max(1, shot.ArriveTick - shot.LaunchTick);
            float part = Mathf.Clamp((_world.Tick - shot.LaunchTick + blend) / total, 0f, 1f);
            Vector2 from = ToVector(shot.From);
            if (shot.TroopType > 0)
            {
                // A paratrooper drifts down under his canopy, swaying a little, upright.
                if (shot.Shooter >= 0 && shot.Shooter < _playUnits.Count && shot.LaunchTick > _playUnits[shot.Shooter].AttackSoundTick)
                {
                    _playUnits[shot.Shooter].AttackSoundTick = shot.LaunchTick;
                    if (Loudness(from) > 0.01f)
                    {
                        Sounds?.Play("game-parachute", 1f, from);
                    }
                }

                Vector2 down = NearTile(ToVector(shot.TargetAt), from);
                float high = GroundHeight(from.X, from.Y) + (FlightHeightTiles * GridSpacing) - 0.3f;
                float ground = GroundHeight(down.X, down.Y);
                float sway = MathF.Sin((shot.LaunchTick * 0.7f) + (part * 9f)) * 0.15f;
                node.Visible = true;
                node.Position = ToWorld(down.X + sway, down.Y, Mathf.Lerp(high, ground, part));
                node.Basis = new Basis(Vector3.Forward, sway * 0.6f) * Basis.FromScale(Vector3.One * ShotScale(shot.Type));
                // Landed soldiers do not burst (a size below zero marks them).
                _shotsNow[(shot.Shooter, shot.LaunchTick * 64)] = (node.Position, node.Position, shot.Type, shot.Target, -1f);
                continue;
            }

            if (shot.Fused)
            {
                // A grenade with a timed fuse lies still where it came down; it bursts when it is gone.
                Vector2 lies = ToVector(shot.From);
                Vector3 spot = ToWorld(lies.X, lies.Y, GroundHeight(lies.X, lies.Y) + 0.05f);
                node.Visible = true;
                node.Position = spot;
                node.Basis = new Basis(Vector3.Up, shot.LaunchTick * 0.37f) * new Basis(Vector3.Right, Mathf.Pi / 2f) * Basis.FromScale(Vector3.One * ShotScale(shot.Type));
                _shotsNow[(shot.Shooter, shot.LaunchTick * 64)] = (spot, spot, shot.Type, -1, Math.Max(0.75f, BlastSize(shot)));
                continue;
            }

            if (shot.Dropped)
            {
                // A bomb falls from the plane, keeping its forward speed and dropping ever faster, nose turning down.
                Vector2 down = NearTile(ToVector(shot.TargetAt), from);
                float high = GroundHeight(from.X, from.Y) + (FlightHeightTiles * GridSpacing) - 0.15f;
                Vector3 release = ToWorld(from.X, from.Y, high);
                Vector3 impact = ToWorld(down.X, down.Y, GroundHeight(down.X, down.Y));
                Vector3 Fall(float t) => new Vector3(Mathf.Lerp(release.X, impact.X, t), Mathf.Lerp(release.Y, impact.Y, t * t), Mathf.Lerp(release.Z, impact.Z, t));
                Vector3 at = Fall(part);
                _shotsNow[(shot.Shooter, shot.LaunchTick * 64)] = (impact, impact, shot.Type, shot.Target, BlastSize(shot));
                Vector3 onward = Fall(Math.Min(1f, part + 0.05f)) - at;
                node.Visible = true;
                node.Position = at;
                if (onward.LengthSquared() > 1e-8f)
                {
                    node.Basis = Basis.LookingAt(onward.Normalized(), Mathf.Abs(onward.Normalized().Y) > 0.98f ? Vector3.Forward : Vector3.Up)
                        * new Basis(Vector3.Up, Mathf.Pi) * Basis.FromScale(Vector3.One * ShotScale(shot.Type));
                }

                continue;
            }

            PlayUnit target = _playUnits[shot.Target];
            // A shot aimed at a place flies there; one aimed at a unit follows it.
            Vector2 to = shot.AtGround ? NearTile(ToVector(shot.TargetAt), from) : NearTile(target.Previous.Lerp(target.Current, blend), from);
            float lift = 0.9f;
            Vector3 start = ToWorld(from.X, from.Y, GroundHeight(from.X, from.Y) + lift);
            Vector3 end = ToWorld(to.X, to.Y, GroundHeight(to.X, to.Y) + (lift * 0.7f));
            float arc = start.DistanceTo(end) * ShotArc;
            Vector3 Along(float t) => start.Lerp(end, t) + (Vector3.Up * arc * 4f * t * (1f - t));
            Vector3 here = Along(part);
            // Where it will come down if it misses: where the target stood when it was fired.
            Vector2 aimed = NearTile(ToVector(shot.TargetAt), from);
            // A grenade with a timed fuse does not burst as it lands (a size below zero): it lies there first.
            _shotsNow[(shot.Shooter, shot.LaunchTick * 64)] = (end, ToWorld(aimed.X, aimed.Y, GroundHeight(aimed.X, aimed.Y)), shot.Type, shot.Target, _world.IsFusedShotType(shot.Type) ? -1f : BlastSize(shot));
            Vector3 ahead = Along(Math.Min(1f, part + 0.02f)) - here;
            node.Visible = true;
            node.Position = here;
            if (ahead.LengthSquared() > 1e-8f)
            {
                // Shot models point along their own +Y, which the model conversion turns to world -Z.
                node.Basis = Basis.LookingAt(ahead.Normalized(), Vector3.Up) * new Basis(Vector3.Up, Mathf.Pi) * Basis.FromScale(Vector3.One * ShotScale(shot.Type));
            }
        }

        for (int i = shown; i < _shotNodes.Count; i++)
        {
            _shotNodes[i].Visible = false;
        }

        // Shots that were in the air last frame and are gone now have landed: shells burst.
        foreach (((int Shooter, int Launch) key, (Vector3 End, Vector3 Aimed, int Type, int Target, float Size) landed) in _shotsBefore)
        {
            if (_shotsNow.ContainsKey(key))
            {
                continue;
            }

            if (landed.Size < 0f)
            {
                continue;
            }

            bool missed = landed.Target < _playUnits.Count && landed.End.DistanceTo(landed.Aimed) > 1.2f * GridSpacing;
            Vector3 at = missed ? landed.Aimed : landed.End;
            // A shot that strikes a ship bursts on its deck, not as a splash.
            bool onDeck = !missed && landed.Target >= 0 && landed.Target < _playUnits.Count && _world.IsShip(landed.Target);
            // The shot's own impact effects from its unit file (an arrow's puff of dust, a bomb's
            // blast, the atomic bomb's mushroom cloud); the hand-made burst for shells without any.
            // Arrows, bolts and bullets never burst, even from a tower whose table row gives it a
            // little blast (the towers' 0.2, China's 1.0): they only strike (Devin).
            if (!PlayImpactEffects(landed.Type, at, landed.Size, onDeck) && (IsBurstingShot(landed.Type) || (landed.Size > 0f && !IsLightShot(landed.Type))))
            {
                float size = landed.Size > 0f ? landed.Size : landed.Type is DirectShellType or LobbedShellType ? 1f : 0.75f;
                ShowExplosion(at, size);
            }
        }

        (_shotsBefore, _shotsNow) = (_shotsNow, _shotsBefore);
    }

    private Dictionary<(int Shooter, int Launch), (Vector3 End, Vector3 Aimed, int Type, int Target, float Size)> _shotsNow = new();
    private Dictionary<(int Shooter, int Launch), (Vector3 End, Vector3 Aimed, int Type, int Target, float Size)> _shotsBefore = new();

    /// <summary>
    /// How big the burst of a shot is drawn: from the blast radius in the tables (a B-17's bomb, 1.4
    /// tiles, bursts nearly twice as big as a tank shell; the B-29's atomic bomb fills the screen);
    /// 0 for shots without a blast, which use the size for their kind.
    /// </summary>
    private static float BlastSize(Projectile shot)
    {
        float radius = shot.BlastRadius.ToFloat();
        return radius <= 0f ? 0f : Math.Clamp(radius * 1.25f, 0.75f, 6f);
    }

    private float ShotScale(int type)
    {
        if (_shotScales.TryGetValue(type, out float known))
        {
            return known;
        }

        SceneryModel? model = _resolveScenery?.Invoke(type);
        string shotName = model?.Name ?? "Shell";
        List<(ArrayMesh Mesh, Transform3D Local)>? parts = ShotMeshes(type);
        if (type != StandInShellType && (model is null || model.Model.Frames.Count == 0) && parts is not null)
        {
            // A shot with no model of its own flies as the stand-in cannon ball, at that ball's
            // scale (at scale 1 it was drawn the size of a building).
            model = _resolveScenery?.Invoke(StandInShellType);
        }

        float scale = model is { Scale: > 0f } ? model.Scale : 1f;
        if (model is not null && parts is not null)
        {
            Aabb box = default;
            bool first = true;
            foreach ((ArrayMesh mesh, Transform3D local) in parts)
            {
                Aabb placed = local * mesh.GetAabb();
                box = first ? placed : box.Merge(placed);
                first = false;
            }

            float across = Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z)) * scale;
            if (across > 1e-5f)
            {
                // Cannon balls and trebuchet stones are drawn true to size in the tables, a few
                // pixels from where the game is played: they are drawn at least a fifth of a tile
                // across, so a shot can be followed from the gun to where it lands.
                if (IsBall(shotName) && across < MinBallAcross)
                {
                    scale *= MinBallAcross / across;
                }

                // Some shot models (the tank and battleship shells) come out the size of a
                // building at their table scale: each kind of shot is held to a sensible size.
                float most = LargestShotAcross(shotName);
                if (across > most)
                {
                    scale *= most / across;
                }
            }
        }

        _shotScales[type] = scale;
        return scale;
    }

    private readonly Dictionary<int, float> _shotScales = new();

    /// <summary>The smallest a cannon ball or stone is drawn across, in tiles.</summary>
    private const float MinBallAcross = 0.2f;

    /// <summary>
    /// The largest a shot is drawn, in tiles: balls and stones a third of a tile, shells, bullets
    /// and grenades a seventh (a streak, as in the original), arrows and bolts half a tile; bombs,
    /// rockets, missiles and the rest a tile and a half.
    /// </summary>
    private static float LargestShotAcross(string name)
    {
        if (IsBall(name))
        {
            return 0.35f;
        }

        if (name.Contains("Shell", StringComparison.OrdinalIgnoreCase) || name.Contains("Bullet", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Tracer", StringComparison.OrdinalIgnoreCase) || name.Contains("Grenade", StringComparison.OrdinalIgnoreCase))
        {
            return 0.15f;
        }

        return name.Contains("Arrow", StringComparison.OrdinalIgnoreCase) || name.Contains("Bolt", StringComparison.OrdinalIgnoreCase)
            ? 0.5f
            : 1.5f;
    }

    private static bool IsBall(string name) =>
        name.Contains("Cannon Ball", StringComparison.OrdinalIgnoreCase) || name.Contains("Stone Ball", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Cannonball", StringComparison.OrdinalIgnoreCase);

    /// <summary>The meshes of a shot's model, built once per type; null when the install has no model for it.</summary>
    /// <summary>"Cannon Ball Small", drawn for shells that have no model of their own.</summary>
    private const int StandInShellType = 323;

    private List<(ArrayMesh Mesh, Transform3D Local)>? ShotMeshes(int type)
    {
        if (_shotMeshes.TryGetValue(type, out List<(ArrayMesh Mesh, Transform3D Local)>? cached))
        {
            return cached;
        }

        List<(ArrayMesh Mesh, Transform3D Local)>? parts = null;
        if (_resolveScenery?.Invoke(type) is { } model && model.Model.Frames.Count > 0 && _textureLoader is not null)
        {
            parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            CollectParts(model.Model, 0, model.TextureName, _textureLoader, _textureLoader(model.TextureName), Colors.White, parts);
            if (parts.Count == 0)
            {
                parts = null;
            }
        }

        // Shots the install has no model for (the artillery's "Artillery Shell - Area Effect" among them)
        // fly as the game's small cannon ball, so they can be seen and burst where they land.
        if (parts is null && type != StandInShellType && (IsBurstingShot(type) || _resolveScenery?.Invoke(type) is null))
        {
            parts = ShotMeshes(StandInShellType);
        }

        _shotMeshes[type] = parts;
        return parts;
    }

    /// <summary>
    /// Automated check: puts a few units of one type for player 1 and of another for player 2 a short way
    /// from player 1's first building, and sends them at each other. Returns a one-line summary.
    /// With <paramref name="order"/> "mode" the first side changes mode instead; "patrol" or
    /// "attackmove" sends it past the other side that way; "stand" makes it hold its ground with
    /// the behaviour buttons open. The first side is selected.
    /// </summary>
    public string RunFightTest(int firstType, int secondType, int count, string order = "")
    {
        if (_world is null || _resolveScenery is null)
        {
            return "Fight test: no match is running";
        }

        SceneryModel? first = _resolveScenery(firstType);
        SceneryModel? second = _resolveScenery(secondType);
        if (first is null || second is null)
        {
            return $"Fight test: the install has no model for type {firstType} or {secondType}";
        }

        Vector2 home = Vector2.Zero;
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == 1)
            {
                home = _playUnits[id].Current;
                break;
            }
        }

        var mine = new List<int>();
        var theirs = new List<int>();
        if (order == "sea")
        {
            // Ships: the nearest stretch of open water about twenty tiles long, both sides afloat.
            Vector2 start = home;
            float best = float.MaxValue;
            for (int row = 4; row < _world.Grid.Height - 8; row += 2)
            {
                for (int column = 0; column < _world.Grid.Width - 26; column += 2)
                {
                    float far = new Vector2(column, row).DistanceSquaredTo(start);
                    if (far >= best)
                    {
                        continue;
                    }

                    bool open = true;
                    for (int x = 2; x <= 24 && open; x += 2)
                    {
                        open = IsWaterCell(column + x, row) && IsWaterCell(column + x, row + 4);
                    }

                    if (open)
                    {
                        best = far;
                        home = new Vector2(column, row);
                    }
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            var near = new FixVector2(Fix64.FromFloatData(home.X + 6f + (i % 4)), Fix64.FromFloatData(home.Y + 2f + (i / 4)));
            var far = new FixVector2(Fix64.FromFloatData(home.X + 16f + (i % 4)), Fix64.FromFloatData(home.Y + 2f + (i / 4)));
            mine.Add(_world.SpawnUnit(1, firstType, near, Fix64.FromFloatData(first.Speed * SpeedScale), StatsFor(first)));
            theirs.Add(_world.SpawnUnit(2, secondType, far, Fix64.FromFloatData(second.Speed * SpeedScale), StatsFor(second)));
        }

        DefineGunHandling(_world, firstType, first);
        DefineGunHandling(_world, secondType, second);
        foreach ((int type, SceneryModel model) in new[] { (firstType, first), (secondType, second) })
        {
            if (model.Flies)
            {
                _world.DefineAircraft(type, model.FuelSeconds is > 0 and < 10000 ? model.FuelSeconds : 0, FuelPercentForVariant(type, model.FamilyId));
                if (IsFalconModel(model))
                {
                    _world.DefineTirelessFlyer(type);
                }
            }
        }
        AddTrainedUnits();
        _fighters.Clear();
        _fighters.Add(mine[0]);
        _fighters.Add(theirs[0]);
        _selected.Clear();
        _selected.AddRange(mine);
        if (order == "mode")
        {
            // Check of the Change Mode button: the first side changes instead of attacking.
            Issue(new PlayerCommand(_world.Tick + 1, 1, CommandType.ChangeMode, mine.ToArray(), FixVector2.Zero));
        }
        else if (order == "patrol" || order == "attackmove")
        {
            var end = new FixVector2(Fix64.FromFloatData(home.X + 26f), Fix64.FromFloatData(home.Y + 3f));
            Issue(new PlayerCommand(_world.Tick + 1, 1, order == "patrol" ? CommandType.Patrol : CommandType.AttackMove, mine.ToArray(), end));
        }
        else if (order == "stand")
        {
            // Check of the behaviour buttons: the first side holds its ground with the buttons open.
            Issue(new PlayerCommand(_world.Tick + 1, 1, CommandType.SetStance, mine.ToArray(), FixVector2.Zero, (int)UnitStance.StandGround));
            _behaviourOpen = true;
        }
        else
        {
            Issue(new PlayerCommand(_world.Tick + 1, 1, CommandType.Attack, mine.ToArray(), FixVector2.Zero, theirs[0]));
        }

        Issue(new PlayerCommand(_world.Tick + 1, 2, CommandType.Attack, theirs.ToArray(), FixVector2.Zero, mine[0]));
        FocusOn(home.X + 11f, home.Y + 3f, 22f);
        UnitStats a = StatsFor(first);
        AnimationRange swing = first.AttackAnimation;
        return $"Fight test: {count} x '{first.Name}' (wind-up {a.AttackWindupTicks}, rest {a.AttackCooldownTicks} ticks, shot {a.ProjectileType}, "
            + $"attack frames {(swing.IsValid ? $"{swing.FirstFrame}-{swing.LastFrame}" : "none")} of {first.Model.Frames.Count}) "
            + $"against {count} x '{second.Name}'";
    }
}
