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
            found = (stats.AttackWindupTicks, model.AttackRange > 2.5f && stats.ProjectileType == 0 && model.Attack > 0);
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

        bool big = unit.Group.HasTurret || unit.Group.Model.TextureName.StartsWith("gun_", StringComparison.OrdinalIgnoreCase);
        Vector3 muzzle = MuzzlePoint(unit, position, height);
        AddFlash("sfx_fire", muzzle, Vector3.Zero, 0.09f, big ? 0.55f : 0.25f, big ? 0.7f : 0.3f, 1f);
        AddFlash("sfx_smoke2", muzzle, new Vector3(0f, 0.35f, 0f), big ? 1.1f : 0.6f, big ? 0.3f : 0.12f, big ? 0.9f : 0.4f, 0.5f);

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
            local *= new Transform3D(new Basis(Vector3.Up, unit.TurretYaw), Vector3.Zero);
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

    private void AddFlash(string texture, Vector3 at, Vector3 drift, float life, float startSize, float endSize, float alpha)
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
            };
            var node = new MeshInstance3D { Mesh = new QuadMesh { Size = Vector2.One }, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            _flashRoot.AddChild(node);
            flash = new Flash { Node = node, Material = material };
            _flashes.Add(flash);
        }

        flash.Material.AlbedoTexture = picture;
        flash.Material.BlendMode = texture.Contains("smoke", StringComparison.Ordinal) ? BaseMaterial3D.BlendModeEnum.Mix : BaseMaterial3D.BlendModeEnum.Add;
        flash.Material.AlbedoColor = new Color(1f, 1f, 1f, alpha);
        flash.Node.Position = at;
        flash.Node.Scale = Vector3.One * startSize;
        flash.Node.Visible = true;
        flash.Drift = drift;
        flash.Age = 0f;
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
            float share = flash.Age / Math.Max(0.01f, flash.Life);
            if (share >= 1f)
            {
                flash.Node.Visible = false;
                continue;
            }

            flash.Node.Position += flash.Drift * delta;
            flash.Node.Scale = Vector3.One * Mathf.Lerp(flash.StartSize, flash.EndSize, share);
            flash.Material.AlbedoColor = new Color(1f, 1f, 1f, flash.Alpha * (1f - (share * share)));
        }
    }
}
