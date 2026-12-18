using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Models;

namespace OpenEDMW.Client;

/// <summary>
/// Gunfire that has no shot model in the tables (tanks, field guns, rifles, machine guns,
/// aircraft guns): a flash and a puff of smoke at the muzzle, the game's "weapon_mount" tag
/// point of the model (on the turret for tanks), and sparks with a burst of fire where it hits.
/// The pictures are the game's own sfx textures that its "Tank Flash", "machine Gun" and
/// "Impact Sparks" effects use; sizes and timings are my guesses, the effect files are not
/// decoded yet.
/// </summary>
public partial class TerrainView
{
    private const int MaxFlashes = 160;

    private sealed class Flash
    {
        public required MeshInstance3D Node { get; init; }

        public required StandardMaterial3D Material { get; init; }

        public Vector3 Drift { get; set; }

        public float Age { get; set; }

        public float Life { get; set; }

        public float StartSize { get; set; }

        public float EndSize { get; set; }

        public float Alpha { get; set; }

        public Color Tint { get; set; } = Colors.White;

        public Color EndTint { get; set; } = Colors.White;

        public float Spin { get; set; }
    }

    /// <summary>Where the muzzle of a model is: the part that carries it, the point in that part, and whether that part is the turret.</summary>
    private sealed record Muzzle(Transform3D PartLocal, Vector3 Point, bool OnTurret, bool Found);

    private readonly List<Flash> _flashes = new();
    private readonly Dictionary<SceneryModel, Muzzle> _muzzles = new();
    private readonly Dictionary<SceneryModel, (int Windup, bool Gun)> _gunfire = new();
    private Node3D? _flashRoot;

    /// <summary>The wind-up of a model's attack and whether it fires a gun with no shot model.</summary>
    private (int Windup, bool Gun) GunfireOf(SceneryModel model)
    {
        if (!_gunfire.TryGetValue(model, out (int Windup, bool Gun) found))
        {
            var stats = StatsFor(model);
            found = (stats.AttackWindupTicks, model.AttackRange > 2.5f && model.Attack > 0 && (stats.ProjectileType == 0 || IsCannon(model)));
            _gunfire[model] = found;
        }

        return found;
    }

    /// <summary>Once the shot of a swing leaves, shows the muzzle flash and the hit. Called each frame for units that fight.</summary>
    private void ShowGunfire(PlayUnit unit, int id, Vector2 position, float height)
    {
        if (_world is null)
        {
            return;
        }

        (int windup, bool gun) = GunfireOf(unit.Group.Model);
        int started = _world.GetLastAttackTick(id);
        if (!gun || started < 0 || started == unit.FlashTick || _world.Tick < started + windup)
        {
            return;
        }

        unit.FlashTick = started;
        if (_world.Tick > started + windup + 6)
        {
            // Long past (the unit was out of sight or the game was paused): nothing to show.
            return;
        }

        if (HasFireEffects(unit.Group.Model))
        {
            // The unit file's own firing effect plays (see StepUnitEffects); a cannon still kicks back.
            if (StatsFor(unit.Group.Model).ProjectileType > 0)
            {
                unit.RecoilTime = 0.0;
            }

            return;
        }

        bool big = unit.Group.HasTurret || unit.Group.Model.TextureName.StartsWith("gun_", StringComparison.OrdinalIgnoreCase);
        Vector3 muzzle = MuzzlePoint(unit, position, height);
        AddFlash("sfx_fire", muzzle, Vector3.Zero, 0.09f, big ? 0.55f : 0.25f, big ? 0.7f : 0.3f, 1f);
        AddFlash("sfx_smoke2", muzzle, new Vector3(0f, 0.35f, 0f), big ? 1.1f : 0.6f, big ? 0.3f : 0.12f, big ? 0.9f : 0.4f, 0.5f);
        bool shell = StatsFor(unit.Group.Model).ProjectileType > 0;
        if (shell)
        {
            // A cannon kicks back as it fires (no gun model has a firing animation of its own),
            // and its shell flies to the target and bursts there.
            unit.RecoilTime = 0.0;
            AddFlash("sfx_smokewhite", muzzle, new Vector3(0f, 0.25f, 0f), 1.6f, 0.4f, 1.6f, 0.55f, Colors.White, new Color(0.7f, 0.7f, 0.7f), false, false, 0.05f);
            return;
        }

        int target = _world.GetTarget(id);
        if (target >= 0 && target < _playUnits.Count && _world.IsAlive(target))
        {
            Vector2 at = _playUnits[target].Current;
            float jitter = ((id * 7919) + started) % 100 / 100f;
            var hit = ToWorld(at.X + ((jitter - 0.5f) * 0.4f), at.Y + ((0.5f - jitter) * 0.3f), GroundHeight(at.X, at.Y) + 0.25f);
            AddFlash("sfx_spark3", hit, Vector3.Zero, 0.2f, big ? 0.5f : 0.2f, big ? 0.8f : 0.3f, 1f);
            if (big)
            {
                AddFlash("sfx_firecloud2", hit, new Vector3(0f, 0.4f, 0f), 0.6f, 0.4f, 1.2f, 0.9f);
            }
        }
    }

    /// <summary>The muzzle in the world: the model's weapon mount tag, turned with the turret; the front of the unit when the model has none.</summary>
    private Vector3 MuzzlePoint(PlayUnit unit, Vector2 position, float height)
    {
        SceneryModel model = unit.Group.Model;
        if (!_muzzles.TryGetValue(model, out Muzzle? muzzle))
        {
            muzzle = FindMuzzle(model.Model, Transform3D.Identity) ?? new Muzzle(Transform3D.Identity, Vector3.Zero, false, false);
            _muzzles[model] = muzzle;
        }

        Transform3D placement = Placement(unit.Group.Scale, position.X, position.Y, height, unit.Yaw);
        if (!muzzle.Found)
        {
            // In front of the unit at chest height; units face their own +Y, which is -Z here.
            return placement * new Vector3(0f, 0.45f, -0.5f);
        }

        Transform3D local = muzzle.PartLocal;
        if (muzzle.OnTurret)
        {
            local *= new Transform3D(TurretTurn(unit, muzzle.PartLocal.Basis), Vector3.Zero);
        }

        return placement * local * muzzle.Point;
    }

    /// <summary>Looks through a model and its parts for the "weapon_mount" tag point.</summary>
    private static Muzzle? FindMuzzle(CemModel model, Transform3D parent)
    {
        if (model.Frames.Count == 0)
        {
            return null;
        }

        Transform3D local = parent * GodotAssetConverter.ToGodot(model.Frames[0].Transform);
        for (int i = 0; i < model.TagPointNames.Count && i < model.Frames[0].TagPoints.Count; i++)
        {
            if (model.TagPointNames[i].StartsWith("weapon_mount", StringComparison.OrdinalIgnoreCase))
            {
                return new Muzzle(local, GodotAssetConverter.ToGodot(model.Frames[0].TagPoints[i]), PartKindOf(model.Name) == MovingPart.Turret, true);
            }
        }

        foreach (CemModel child in model.Children)
        {
            if (FindMuzzle(child, local) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void AddFlash(string texture, Vector3 at, Vector3 drift, float life, float startSize, float endSize, float alpha) =>
        AddFlash(texture, at, drift, life, startSize, endSize, alpha, Colors.White, Colors.White, null, false, 0f);

    /// <summary>
    /// Starts one flash, puff or ring. <paramref name="additive"/> null picks by the picture (smoke
    /// is laid over, fire is added); <paramref name="flat"/> lays it on the ground instead of
    /// turning it to the camera; it shows after <paramref name="delay"/> seconds.
    /// </summary>
    private void AddFlash(string texture, Vector3 at, Vector3 drift, float life, float startSize, float endSize, float alpha,
        Color tint, Color endTint, bool? additive, bool flat, float delay)
    {
        Texture2D? picture = _textureLoader?.Invoke(texture);
        if (picture is null)
        {
            return;
        }

        if (_flashRoot is null)
        {
            _flashRoot = new Node3D();
            _scenery.AddChild(_flashRoot);
        }

        Flash? flash = null;
        foreach (Flash old in _flashes)
        {
            if (!old.Node.Visible)
            {
                flash = old;
                break;
            }
        }

        if (flash is null)
        {
            if (_flashes.Count >= MaxFlashes)
            {
                return;
            }

            var material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                NoDepthTest = false,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                TextureRepeat = false,
            };
            var node = new MeshInstance3D { Mesh = new QuadMesh { Size = Vector2.One }, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            _flashRoot.AddChild(node);
            flash = new Flash { Node = node, Material = material };
            _flashes.Add(flash);
        }

        bool add = additive ?? !texture.Contains("smoke", StringComparison.Ordinal);
        bool seeThrough = !add && HasAlpha(texture, picture);
        bool marks = !add && !seeThrough && IsOnWhiteGround(picture);
        // Laid-over pictures get the same faded edges as the effects' (no square round a puff).
        flash.Material.AlbedoTexture = add ? picture : EffectPicture(picture, seeThrough, marks);
        flash.Material.BlendMode = add ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix;
        flash.Material.BillboardMode = flat ? BaseMaterial3D.BillboardModeEnum.Disabled : BaseMaterial3D.BillboardModeEnum.Enabled;
        flash.Material.AlbedoColor = new Color(tint.R, tint.G, tint.B, delay > 0f ? 0f : alpha);
        if (flat)
        {
            // On the slope, clear of every bump under it (seated for its largest size).
            flash.Node.Transform = GroundPicture(at, Math.Max(startSize, endSize), (at.X * 13.7f) % Mathf.Tau, 0.04f);
        }
        else
        {
            flash.Node.Position = at;
            flash.Node.Rotation = Vector3.Zero;
        }

        flash.Node.Scale = Vector3.One * startSize;
        flash.Node.Visible = true;
        flash.Drift = drift;
        flash.Tint = tint;
        flash.EndTint = endTint;
        flash.Age = -Math.Max(0f, delay);
        flash.Life = life;
        flash.StartSize = startSize;
        flash.EndSize = endSize;
        flash.Alpha = alpha;
    }

    /// <summary>Grows, drifts and fades the flashes, smoke and sparks; hides those that are over.</summary>
    private void StepFlashes(float delta)
    {
        foreach (Flash flash in _flashes)
        {
            if (!flash.Node.Visible)
            {
                continue;
            }

            flash.Age += delta;
            if (flash.Age < 0f)
            {
                continue;
            }

            float share = flash.Age / Math.Max(0.01f, flash.Life);
            if (share >= 1f)
            {
                flash.Node.Visible = false;
                continue;
            }

            flash.Node.Position += flash.Drift * delta;
            // Puffs grow fast at first and slow down, as a burst does.
            float grown = 1f - ((1f - share) * (1f - share));
            flash.Node.Scale = Vector3.One * Mathf.Lerp(flash.StartSize, flash.EndSize, grown);
            Color tint = flash.Tint.Lerp(flash.EndTint, share);
            flash.Material.AlbedoColor = new Color(tint.R, tint.G, tint.B, flash.Alpha * (1f - (share * share)));
        }
    }

    /// <summary>How far a cannon kicks back as it fires, in tiles, and how long it takes to roll forward again.</summary>
    private const float RecoilDistance = 0.18f;

    private const double RecoilSeconds = 0.45;

    /// <summary>The kick of a cannon that just fired, along the way its gun points; zero when it is at rest.</summary>
    private Vector2 RecoilOffset(PlayUnit unit, int id, double delta)
    {
        if (unit.RecoilTime < 0.0 || _world is null)
        {
            return Vector2.Zero;
        }

        unit.RecoilTime += delta;
        if (unit.RecoilTime >= RecoilSeconds)
        {
            unit.RecoilTime = -1.0;
            return Vector2.Zero;
        }

        // Back at once, then forward again slowly.
        float share = (float)(unit.RecoilTime / RecoilSeconds);
        float kick = share < 0.12f ? share / 0.12f : 1f - ((share - 0.12f) / 0.88f);
        Vector2 aim = ToVector(_world.GetAim(id));
        return aim.LengthSquared() > 1e-8f && !unit.Group.HasTurret ? -aim.Normalized() * RecoilDistance * kick : Vector2.Zero;
    }

    /// <summary>
    /// Share of their full time that the smoke and marks of a burst last, by its size: a rifle
    /// grenade's or a small shell's are gone in a moment, a big bomb's stay longer (only the atomic
    /// bomb's cloud is left at full length).
    /// </summary>
    private static float ImpactLifeShare(float size) => Math.Clamp(0.3f + (0.1f * Math.Max(0f, size)), 0.3f, 0.8f);

    /// <summary>
    /// A shell or cannon ball bursting: a white-hot flash, a ball of fire that rolls up into
    /// dark smoke, a blast ring racing over the ground, sparks and a scorched crater left behind.
    /// The pictures are those the game's own impact effects ("Projectile Impact Grass", "Bomb
    /// Impact") name; sizes and timings are mine, as the effect files are not decoded yet.
    /// </summary>
    private void ShowExplosion(Vector3 at, float size)
    {
        float share = ImpactLifeShare(size);
        float ground = GroundHeight(at.X / GridSpacing, -at.Z / GridSpacing);
        var floor = new Vector3(at.X, ground + 0.03f, at.Z);
        var burst = new Vector3(at.X, Math.Max(at.Y, ground + (0.25f * size)), at.Z);
        AddFlash("sfx_xhalfglow", burst, Vector3.Zero, 0.18f, 0.4f * size, 1.6f * size, 1f, new Color(1f, 0.95f, 0.8f), new Color(1f, 0.6f, 0.2f), true, false, 0f);
        AddFlash("sfx_xblastwave2", floor, Vector3.Zero, 0.4f, 0.3f * size, 2.6f * size, 0.8f, Colors.White, new Color(0.9f, 0.8f, 0.6f), false, true, 0f);
        for (int i = 0; i < 3; i++)
        {
            float side = (i - 1) * 0.18f * size;
            var offset = new Vector3(side, 0.05f * i * size, -side * 0.5f);
            AddFlash("sfx_xsmoke6", burst + offset, new Vector3(side * 0.6f, 0.5f * size, 0f), 0.75f * Math.Max(0.6f, share), 0.35f * size, 1.3f * size, 0.95f,
                new Color(1f, 0.75f, 0.35f), new Color(0.6f, 0.2f, 0.05f), true, false, i * 0.05f);
            AddFlash("sfx_xsmoke4", burst + offset, new Vector3(side * 0.4f, 0.7f * size, 0f), 2.2f * share, 0.5f * size, 2.0f * size, 0.75f,
                new Color(0.35f, 0.32f, 0.3f), new Color(0.55f, 0.53f, 0.5f), false, false, 0.2f + (i * 0.08f));
        }

        AddFlash("sfx_spark3", burst, Vector3.Zero, 0.25f, 0.3f * size, 1.1f * size, 1f);
        HdExplosion(floor, size);
        AddFlash("sfx_xcratergrass", floor, Vector3.Zero, 9f * share, 0.9f * size, 1.0f * size, 0.85f, Colors.White, Colors.White, false, true, 0.1f);
    }
}
