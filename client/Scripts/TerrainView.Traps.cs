using System;
using Godot;
using OpenEDMW.Assets.Scenarios;

namespace OpenEDMW.Client;

/// <summary>
/// Booby traps on the map: a patch of disturbed ground (the game's "fx_xboobytrapground_00" picture)
/// that only their own side sees, with the spikes out of sight until the trap springs; then the
/// spikes shoot up for everyone to see and sink again before it hides once more.
/// </summary>
public partial class TerrainView
{
    private StandardMaterial3D? _trapGroundMaterial;

    /// <summary>Lays a trap's ground patch and raises its spikes as far as the trap has sprung.</summary>
    private void ShowTrap(int id, PlayUnit unit)
    {
        if (_world is null || unit.Index >= unit.Group.Items.Count)
        {
            return;
        }

        ScenarioObject item = unit.Group.Items[unit.Index];
        if (!_scaffolds.ContainsKey(id))
        {
            // The patch rides in the scaffold slot, so it goes with the trap when it dies, hides with
            // it in the fog, and is cleared with the match.
            var site = new Node3D
            {
                Position = ToWorld(item.X, item.Y, Math.Max(GroundHeight(item.X, item.Y), 0f)),
                Rotation = new Vector3(0f, item.Angle, 0f),
                Visible = !unit.FogHidden,
            };
            var half = new System.Numerics.Vector3(0.45f, 0.45f, 0f);
            if (DirtPatch(site, -half, half, TrapGroundMaterial()) is { } patch)
            {
                site.AddChild(patch);
            }

            _scenery.AddChild(site);
            _scaffolds[id] = site;
        }

        // "gun-booby trap" from the trap's unit file, as the spikes come up.
        PlayAttackSound(unit, id);
        int rise = _world.GetBuildProgressPermille(id) < 1000 ? 0 : _world.GetTrapRisePermille(id);
        if (rise == unit.BuildShown)
        {
            return;
        }

        unit.BuildShown = rise;
        if (rise <= 0)
        {
            HideInstance(unit);
            return;
        }

        Transform3D placement = Placement(unit.Group.Scale, item.X, item.Y, Math.Max(item.Z, 0f), item.Angle);
        float height = TryGroundBox(unit, out _, out Vector3 top) ? Math.Max(0.2f, top.Y) : 0.5f;
        float sunk = height * 1.05f * (1f - (rise / 1000f));
        var shown = new Transform3D(placement.Basis, placement.Origin - new Vector3(0f, sunk, 0f));
        foreach ((InstanceSet instances, Transform3D local) in unit.Group.Parts)
        {
            if (unit.Index < instances.InstanceCount)
            {
                instances.SetInstanceTransform(unit.Index, shown * local);
            }
        }
    }

    /// <summary>The trap's ground picture; the plain building-site dirt where the install lacks it.</summary>
    private StandardMaterial3D? TrapGroundMaterial()
    {
        if (_trapGroundMaterial is null && _textureLoader?.Invoke("fx_xboobytrapground_00t") is { } picture)
        {
            _trapGroundMaterial = new StandardMaterial3D
            {
                AlbedoTexture = picture,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                Roughness = 1f,
                RenderPriority = -1,
            };
        }

        return _trapGroundMaterial;
    }
}
