using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The herd's buttons and pictures: the Ox's food upgrades and Stampede, the auto-breed switch
/// of every other animal, a picture for each animal (the game's own button art where it has one,
/// otherwise a portrait drawn from the animal's model) and the carcasses other nations gather.
/// </summary>
public partial class TerrainView
{
    /// <summary>Herd action: turn auto-breeding on or off for the selected animals.</summary>
    private const char AutoBreedAction = 'A';

    /// <summary>Herd action: call a Stampede at the selected Ox.</summary>
    private const char StampedeAction = 'H';

    /// <summary>Herd action: turn the Ox's bar to its other page.</summary>
    private const char OxPageAction = 'P';

    /// <summary>Bar place of the button that turns the Ox's page.</summary>
    private const int OxPagePlace = 14;

    /// <summary>
    /// The Ox's bar has two pages, since its 14 places cannot hold every animal and the upgrades:
    /// the land animals and birds first; the sea animals, the upgrades and the Stampede second.
    /// </summary>
    private bool _oxSecondPage;

    /// <summary>Pixels of a drawn animal portrait.</summary>
    private const int PortraitSize = 96;

    private readonly Dictionary<int, string> _herdIcons = new();
    private readonly List<SubViewport> _portraits = new();

    /// <summary>The button picture of a type: the herd's own for its animals, else the game's.</summary>
    private string? IconOfType(int typeId) =>
        _herdIcons.TryGetValue(typeId, out string? icon) ? icon : ButtonLookup?.Invoke(typeId).Icon;

    /// <summary>The name of a resource node as people see it: a herd animal's body is "Carcass of ...".</summary>
    private string NodeName(int node)
    {
        if (_world is not null && _world.GetCarcassUnit(node) is int dead and >= 0)
        {
            return $"Carcass ({_typeNames.GetValueOrDefault(_world.GetTypeId(dead), "animal")})";
        }

        return DisplayName(_nodeObjects[node].Group.Model.Name);
    }

    /// <summary>The nodes that are carcasses, lowest first.</summary>
    private List<int> CarcassNodes()
    {
        var nodes = new List<int>();
        if (_world is not null && _herdTypes.Count > 0)
        {
            foreach ((int node, int _) in _world.Carcasses())
            {
                nodes.Add(node);
            }
        }

        return nodes;
    }

    /// <summary>True while a dead herd animal still holds food: its body stays on the ground.</summary>
    private bool HasCarcassLeft(int unitId) => _world is not null && _herdTypes.Count > 0 && _world.HasCarcassLeft(unitId);

    /// <summary>
    /// The herd's upgrades and Stampede for the simulation, and a picture for every animal: the
    /// roster's game button where it names one, otherwise a portrait drawn from the model.
    /// </summary>
    private void SetUpHerdExtras()
    {
        if (_world is null || _oxTypeId < 0)
        {
            return;
        }

        foreach (HerdUpgrade upgrade in HerdRoster.Upgrades)
        {
            _world.DefineResearch(upgrade.ToResearch(_oxTypeId));
        }

        var stampede = new List<int>();
        foreach (string name in HerdRoster.StampedeAnimals)
        {
            int type = ExactObjectLookup?.Invoke(name) ?? -1;
            if (type >= 0 && _herdTypes.ContainsKey(type))
            {
                stampede.Add(type);
            }
        }

        _world.DefineStampede(stampede);
        int drawn = 0;
        foreach ((int typeId, HerdRosterEntry entry) in _herdTypes)
        {
            string? icon = entry.Icon ?? ButtonLookup?.Invoke(typeId).Icon;
            if (icon is null && DrawPortrait(typeId) is { } portrait)
            {
                icon = portrait;
                drawn++;
            }

            if (icon is not null)
            {
                _herdIcons[typeId] = icon;
            }
        }

        GD.Print($"Herd: {HerdRoster.Upgrades.Count} upgrades, Stampede of {stampede.Count}, {_herdIcons.Count} animal pictures ({drawn} drawn from models).");
    }

    /// <summary>
    /// Draws an animal's model once into a small picture of its own (lit, on a see-through
    /// ground) and makes it known to the bar by name; null when the model is missing.
    /// </summary>
    private string? DrawPortrait(int typeId)
    {
        if (_resolveScenery?.Invoke(typeId) is not { } model || model.Model.Frames.Count == 0 || _textureLoader is null)
        {
            return null;
        }

        var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
        int frame = model.Idle.IsValid ? Math.Clamp(model.Idle.FirstFrame, 0, model.Model.Frames.Count - 1) : 0;
        CollectParts(model.Model, frame, model.TextureName, LoaderFor(model, _textureLoader), null, Colors.White, parts);
        if (parts.Count == 0)
        {
            return null;
        }

        var viewport = new SubViewport
        {
            Size = new Vector2I(PortraitSize, PortraitSize),
            TransparentBg = true,
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Godot.Viewport.Msaa.Msaa4X,
        };
        var root = new Node3D();
        viewport.AddChild(root);
        Aabb? box = null;
        foreach ((ArrayMesh mesh, Transform3D local) in parts)
        {
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                // The map's material hides what lies under the fog; a portrait has no fog.
                var texture = mesh.SurfaceGetMaterial(surface) is ShaderMaterial shader
                    ? shader.GetShaderParameter("albedo_texture").As<Texture2D>()
                    : null;
                mesh.SurfaceSetMaterial(surface, new StandardMaterial3D
                {
                    AlbedoTexture = texture,
                    Transparency = texture is not null && texture.HasAlpha() ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.Disabled,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                    Roughness = 1f,
                });
            }

            root.AddChild(new MeshInstance3D { Mesh = mesh, Transform = local });
            Aabb placed = local * mesh.GetAabb();
            box = box is { } known ? known.Merge(placed) : placed;
        }

        Aabb bounds = box!.Value;
        Vector3 centre = bounds.GetCenter();
        float size = Math.Max(0.01f, bounds.Size.Length());
        var camera = new Camera3D { Fov = 30f, Current = true, Near = size * 0.05f, Far = size * 10f };
        root.AddChild(camera);
        camera.Position = centre + (new Vector3(0.9f, 0.55f, 0.9f).Normalized() * size * 1.75f);
        camera.LookAtFromPosition(camera.Position, centre, Vector3.Up);
        var light = new DirectionalLight3D { LightEnergy = 1.1f };
        root.AddChild(light);
        light.LookAtFromPosition(centre + new Vector3(1f, 2f, 1.5f), centre, Vector3.Up);
        root.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor,
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = Colors.White,
                AmbientLightEnergy = 0.55f,
            },
        });

        AddChild(viewport);
        _portraits.Add(viewport);
        string name = $"herd_portrait_{typeId}";
        GameHud.MadeTextures[name] = viewport.GetTexture();

        // Drawn for a few frames (textures settle), then left still.
        GetTree().CreateTimer(1.0).Timeout += () =>
        {
            if (IsInstanceValid(viewport))
            {
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
        };
        return name;
    }

    /// <summary>
    /// Buttons of a selected herd animal: the Ox gets its upgrades and the Stampede on the order
    /// buttons; any other animal an auto-breed switch on the first button place.
    /// </summary>
    private void AddHerdButtons(int first, HashSet<int> used)
    {
        if (_world is null || _herdTypes.Count == 0 || !_world.IsHerdPlayer(_humanPlayer) || _world.GetOwner(first) != _humanPlayer)
        {
            return;
        }

        if (IsGestator(first))
        {
            AddOxPageButtons(first, used);
            return;
        }

        int[] breeders = SelectedBreeders();
        if (breeders.Length == 0)
        {
            return;
        }

        int place = 1;
        while (!used.Add(place))
        {
            place++;
        }

        bool allOn = Array.TrueForAll(breeders, _world.IsAutoBreeding);
        _hudButtons.Add(new HudButton(place, HerdRoster.AutoBreedIcon, "Auto Breed",
            allOn ? "Auto Breed is on: click to turn it off" : "Auto Breed: find a mate (or prey) nearby by itself", true, 0, -1f)
        {
            Auto = allOn,
            Help = "Grazers walk to a mate of their kind within 15 tiles. Wolves and bears go after small, timid animals "
                + "(chickens, sheep, goats, deer), an enemy's first, else a few of their own herd's when there are more than four.",
        });
        _hudActions.Add((AutoBreedAction, allOn ? 0 : 1));
    }

    /// <summary>True when an animal's gestate button shows on the Ox's page now; sets its place there.</summary>
    private bool OxPageShows(int typeId, ref int slot)
    {
        bool sea = _herdTypes.TryGetValue(typeId, out HerdRosterEntry? entry) && entry.Role == HerdRole.Swimmer;
        if (sea != _oxSecondPage)
        {
            return false;
        }

        if (sea)
        {
            // The sea animals open the second page, in roster order.
            slot = 1;
            foreach (HerdRosterEntry other in HerdRoster.All)
            {
                if (other == entry)
                {
                    break;
                }

                slot += other.Role == HerdRole.Swimmer ? 1 : 0;
            }
        }

        return true;
    }

    /// <summary>The Ox's page button, and on its second page the upgrades and the Stampede after the sea animals.</summary>
    private void AddOxPageButtons(int first, HashSet<int> used)
    {
        used.Add(OxPagePlace);
        _hudButtons.Add(new HudButton(OxPagePlace, _oxSecondPage ? HerdRoster.Ox.Icon : HerdRoster.StampedeIcon,
            _oxSecondPage ? "Animals" : "Upgrades",
            _oxSecondPage ? "Back to the land animals and birds" : "Sea animals, upgrades and the Stampede", true, 0, -1f)
        {
            Help = _oxSecondPage ? "Shows the land animals and birds the Ox gestates." : "Shows the fish and dolphins, the herd's food upgrades and the Stampede.",
        });
        _hudActions.Add((OxPageAction, 0));
        if (!_oxSecondPage)
        {
            return;
        }

        int place = 1;
        foreach (HerdRosterEntry entry in HerdRoster.All)
        {
            place += entry.Role == HerdRole.Swimmer ? 1 : 0;
        }

        foreach (HerdUpgrade upgrade in HerdRoster.Upgrades)
        {
            int slot = place++;
            if (_world!.HasResearched(_humanPlayer, upgrade.Id))
            {
                continue;
            }

            used.Add(slot);
            bool running = _world.IsResearching(_humanPlayer, upgrade.Id);
            var cost = new TrainCost(0, 0, upgrade.Food, 0, upgrade.Seconds * 1000);
            _hudButtons.Add(new HudButton(slot, upgrade.Icon, upgrade.Name, $"{upgrade.Name} ({CostText(cost)})", !running && CanAfford(_humanPlayer, cost), running ? 1 : 0,
                _world.GetResearchInProgress(first) == upgrade.Id ? _world.GetTrainProgressPermille(first) / 1000f : -1f)
            {
                Help = upgrade.Help + " Researched at the Ox.",
            });
            _hudActions.Add(('r', upgrade.Id));
        }

        int wait = _world!.GetStampedeReadyTick(_humanPlayer) - _world.Tick;
        int rest = SimWorld.StampedeCooldownSeconds * SimWorld.TicksPerSecond;
        string tip = wait > 0
            ? $"Stampede: the herd is resting ({(wait + SimWorld.TicksPerSecond - 1) / SimWorld.TicksPerSecond} s)"
            : $"Stampede ({CostText(new TrainCost(0, 0, SimWorld.StampedeFood, 0, 0))}): {_world.StampedeSize} animals charge out of this Ox";
        used.Add(place);
        _hudButtons.Add(new HudButton(place, HerdRoster.StampedeIcon, "Stampede", tip,
            wait <= 0 && _world.StampedeSize > 0 && _world.GetStockpile(_humanPlayer, ResourceKind.Food) >= SimWorld.StampedeFood, 0,
            wait > 0 ? 1f - (wait / (float)rest) : -1f)
        {
            Help = $"Calls a small army of wild animals (wolves, pigs, elk, horses and a bear) to this Ox at once. "
                + $"Costs {SimWorld.StampedeFood} food; the herd rests {SimWorld.StampedeCooldownSeconds / 60} minutes before the next.",
        });
        _hudActions.Add((StampedeAction, first));
    }

    /// <summary>The selected animals of the human herd that can breed by themselves (not the Ox).</summary>
    private int[] SelectedBreeders()
    {
        var found = new List<int>();
        foreach (int id in _selected)
        {
            if (_world!.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && _herdTypes.TryGetValue(_world.GetTypeId(id), out HerdRosterEntry? entry)
                && entry.Role != HerdRole.Leader)
            {
                found.Add(id);
            }
        }

        return found.ToArray();
    }

    /// <summary>Carries out a herd button; false for any other button.</summary>
    private bool PressHerdButton(char kind, int value)
    {
        if (_world is null)
        {
            return false;
        }

        switch (kind)
        {
            case AutoBreedAction:
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.HerdAutoBreed, SelectedBreeders(), FixVector2.Zero, value));
                PlayOrderSound();
                return true;
            case OxPageAction:
                _oxSecondPage = !_oxSecondPage;
                Sounds?.Play("game-select building");
                return true;
            case StampedeAction:
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.HerdStampede, new[] { value }, FixVector2.Zero));
                Sounds?.Play("game-select building");
                return true;
            default:
                return false;
        }
    }

    /// <summary>Lets go of the drawn portraits when the match ends.</summary>
    private void ClearHerdExtras()
    {
        foreach (SubViewport viewport in _portraits)
        {
            if (IsInstanceValid(viewport))
            {
                viewport.QueueFree();
            }
        }

        _portraits.Clear();
        foreach (int typeId in _herdIcons.Keys)
        {
            GameHud.MadeTextures.Remove($"herd_portrait_{typeId}");
        }

        _herdIcons.Clear();
        _oxSecondPage = false;
    }

    /// <summary>For automated checks: presses the human's bar button of that name, as a click would.</summary>
    public string PressHudButtonNamed(string name)
    {
        CollectHudButtons();
        int index = _hudButtons.FindIndex(button => string.Equals(button.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && _hudActions.FindIndex(action => action.Kind == OxPageAction) is var page and >= 0)
        {
            // On the Ox the button may be on the other page.
            PressHudButton(page);
            CollectHudButtons();
            index = _hudButtons.FindIndex(button => string.Equals(button.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        if (index < 0)
        {
            var names = _hudButtons.ConvertAll(button => button.Name);
            return $"Herd press: no '{name}' button; the bar has: {string.Join(", ", names)}";
        }

        bool enabled = _hudButtons[index].Enabled;
        PressHudButton(index);
        return $"Herd press: '{name}' pressed (enabled {enabled}, tip '{_hudButtons[index].Tip}'), icon {_hudButtons[index].Icon ?? "none"}";
    }
}
