using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Innovations, as the game's manual tells it: researched at the armoury, they are "stored for
/// later use as icons at the top left of the screen. When you want to give an Innovation to a
/// type of unit, click on its icon and then click on a unit. All units of that type immediately
/// receive the advantage". A right click gives up the choice.
/// </summary>
public partial class TerrainView
{
    private readonly List<HudButton> _storedButtons = new();
    private readonly List<int> _storedIds = new();
    private int _givingInnovation = -1;

    /// <inheritdoc />
    public IReadOnlyList<HudButton> HudStored
    {
        get
        {
            _storedButtons.Clear();
            _storedIds.Clear();
            if (_world is null || _humanPlayer < 0)
            {
                return _storedButtons;
            }

            foreach ((int research, int count) in _world.GetHeldInnovations(_humanPlayer))
            {
                Research? known = FindKnownResearch(research);
                string name = known?.Name ?? "Innovation";
                string tip = known?.Effect is { Kind: ResearchEffectKind.Project } project
                    ? ProjectTip(name, (ProjectKind)project.Group, _givingInnovation == research)
                    : _givingInnovation == research
                        ? $"{name}: now click on a unit of yours to give it to its whole type (right click to cancel)"
                        : $"{name}: click, then click on a unit to give it to all units of that type";
                _storedButtons.Add(new HudButton(0, known?.Icon, name, tip, true, count, _givingInnovation == research ? 1f : -1f));
                _storedIds.Add(research);
            }

            if (_givingInnovation >= 0 && !_storedIds.Contains(_givingInnovation))
            {
                _givingInnovation = -1;
            }

            return _storedButtons;
        }
    }

    /// <inheritdoc />
    public void HudUseStored(int index)
    {
        if (index >= 0 && index < _storedIds.Count)
        {
            if (FindKnownResearch(_storedIds[index])?.Effect is { Kind: ResearchEffectKind.Project } project
                && ProjectAim((ProjectKind)project.Group) == Aim.None && _world is not null)
            {
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UseProject, Array.Empty<int>(), FixVector2.Zero, _storedIds[index]));
                _givingInnovation = -1;
                Sounds?.Play("game-rally point");
                return;
            }

            _givingInnovation = _givingInnovation == _storedIds[index] ? -1 : _storedIds[index];
            Sounds?.Play("game-select building");
        }
    }

    private Research? FindKnownResearch(int researchId)
    {
        foreach (List<Research> offered in _researchAt.Values)
        {
            Research? found = offered.Find(item => item.Id == researchId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// A left click while an innovation is chosen: gives it to the clicked unit's type. True when
    /// the click was used for that (also when it hit no unit, which gives up the choice).
    /// </summary>
    private bool GiveInnovationAt(Vector2 screenPoint)
    {
        if (_givingInnovation < 0 || _world is null)
        {
            return false;
        }

        if (FindKnownResearch(_givingInnovation)?.Effect is { Kind: ResearchEffectKind.Project } project)
        {
            UseProjectAt(screenPoint, (ProjectKind)project.Group);
            _givingInnovation = -1;
            ShowProspectGhost(screenPoint);
            return true;
        }

        int unit = PickUnit(screenPoint, ownOnly: true, othersOnly: false, buildings: false);
        if (unit >= 0)
        {
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.GiveInnovation, new[] { unit }, FixVector2.Zero, _givingInnovation));
            Sounds?.Play("game-rally point");
        }

        _givingInnovation = -1;
        return true;
    }

    private Node3D? _prospectGhost;
    private StandardMaterial3D? _prospectBlockedLook;

    /// <summary>
    /// While Prospecting (the University's free gold mine) is being aimed, a see-through gold
    /// mine follows the pointer where the mine would come up, red where it cannot (Devin: "i'd
    /// like to see the hologram of the gold mine").
    /// </summary>
    private void ShowProspectGhost(Vector2 screenPoint)
    {
        bool aiming = _givingInnovation >= 0 && _world is not null
            && FindKnownResearch(_givingInnovation)?.Effect is { Kind: ResearchEffectKind.Project } project
            && (ProjectKind)project.Group == ProjectKind.Prospecting;
        if (!aiming || !TryPickGround(screenPoint, out Vector2 tile) || _prospectGroup is null)
        {
            if (_prospectGhost is not null && IsInstanceValid(_prospectGhost))
            {
                _prospectGhost.Visible = false;
            }

            return;
        }

        if (_prospectGhost is null || !IsInstanceValid(_prospectGhost))
        {
            _prospectGhost = new Node3D { Name = "ProspectGhost", Scale = Vector3.One * _prospectGroup.Scale };
            foreach ((InstanceSet instances, Transform3D local) in _prospectGroup.Parts)
            {
                if (instances.Mesh is not null)
                {
                    _prospectGhost.AddChild(new MeshInstance3D
                    {
                        Mesh = instances.Mesh,
                        Transform = local,
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                        Transparency = 0.45f,
                    });
                }
            }

            _viewport.AddChild(_prospectGhost);
        }

        // The mine comes up in the middle of the cell clicked, on open ground only (as the sim decides).
        int column = (int)MathF.Floor(tile.X);
        int row = (int)MathF.Floor(tile.Y);
        bool open = _world!.Grid.IsWalkable(column, row);
        _prospectBlockedLook ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.1f, 0.05f, 0.45f),
        };
        foreach (Node child in _prospectGhost.GetChildren())
        {
            if (child is MeshInstance3D mesh)
            {
                mesh.MaterialOverlay = open ? null : _prospectBlockedLook;
            }
        }

        float x = column + 0.5f;
        float y = row + 0.5f;
        _prospectGhost.Position = ToWorld(x, y, Math.Max(GroundHeight(x, y), 0f));
        _prospectGhost.Visible = true;
    }

    /// <summary>
    /// Automated check (--play-prospect): aims Prospecting at the middle of the view, as if its
    /// button had been pressed, and reports whether the gold mine's preview shows there.
    /// </summary>
    public string RunProspectGhostTest()
    {
        int prospecting = -1;
        foreach (List<Research> offered in _researchAt.Values)
        {
            Research? found = offered.Find(item => item.Effect is { Kind: ResearchEffectKind.Project } effect && (ProjectKind)effect.Group == ProjectKind.Prospecting);
            if (found is not null)
            {
                prospecting = found.Id;
                break;
            }
        }

        if (prospecting < 0)
        {
            return "Prospect test: no technology makes a gold mine";
        }

        _givingInnovation = prospecting;
        ShowProspectGhost(Size / 2f);
        int parts = _prospectGhost is null ? 0 : _prospectGhost.GetChildren().Count;
        return $"Prospect test: gold mine preview {(_prospectGhost is { Visible: true } ? "shown" : "missing")} with {parts} parts";
    }

    /// <summary>The innovation a unit's type has, as a line for the unit box; empty when none.</summary>
    private string InnovationText(int unitId)
    {
        if (_world is null || _world.GetInnovation(_world.GetOwner(unitId), _world.GetTypeId(unitId)) is not { } kind)
        {
            return string.Empty;
        }

        return kind switch
        {
            InnovationKind.Attack => "+50% attack (innovation)",
            InnovationKind.HitPoints => "+50% hit points (innovation)",
            InnovationKind.Range => "+50% range (innovation)",
            InnovationKind.Speed => "+50% speed (innovation)",
            InnovationKind.FlightTime => "+50% flight time (innovation)",
            InnovationKind.BlastRadius => "+50% blast radius (innovation)",
            _ => "Half cost (innovation)",
        };
    }

    private enum Aim
    {
        None,
        Place,
        EnemyUnit,
        EnemyBuilding,
    }

    /// <summary>What a project is aimed at once chosen.</summary>
    private static Aim ProjectAim(ProjectKind kind) => kind switch
    {
        ProjectKind.HealAll or ProjectKind.Mercenaries or ProjectKind.FinishQueues or ProjectKind.Embargo
            or ProjectKind.NightOperations or ProjectKind.BlackMarket or ProjectKind.UnitEspionage
            or ProjectKind.BuildingEspionage or ProjectKind.Resupply or ProjectKind.Buddhism => Aim.None,
        ProjectKind.Rebellion or ProjectKind.Plunder => Aim.EnemyUnit,
        ProjectKind.Arson => Aim.EnemyBuilding,
        _ => Aim.Place,
    };

    private static string ProjectTip(string name, ProjectKind kind, bool chosen)
    {
        string what = kind switch
        {
            ProjectKind.HealAll => "heals all your units",
            ProjectKind.Mercenaries => "hires soldiers at your town centre",
            ProjectKind.FinishQueues => "finishes every unit waiting in your queues",
            ProjectKind.Embargo => "enemies cannot train units for a minute",
            ProjectKind.NightOperations => "enemies see half as far for a minute",
            ProjectKind.BlackMarket => "evens out your four resources",
            ProjectKind.CollapseMine => "a mine cannot be worked for a while",
            ProjectKind.Rebellion => "some of an enemy's units of one type join you",
            ProjectKind.SlashAndBurn => "burns away the trees at a place",
            ProjectKind.Lightning => "lightning destroys enemies at a place",
            ProjectKind.KiHap => "enemies at a place take more damage for a while",
            ProjectKind.Prospecting => "a new gold mine at a place",
            ProjectKind.Arson => "sets an enemy building and its neighbours on fire",
            ProjectKind.Plunder => "takes an enemy unit type's innovation for you",
            ProjectKind.SpecializedTools => "a resource holds more",
            ProjectKind.Rage => "your units at a place hit twice as hard for a while",
            ProjectKind.Typhoon => "a storm hurts enemy units at a place",
            ProjectKind.ChannelStorm => "a storm hurts enemy ships at a place",
            ProjectKind.Fireworks => "enemies at a place attack anyone near them",
            ProjectKind.Infiltration => "lifts the fog of war for good at a place",
            ProjectKind.UnitEspionage => "shows every enemy unit through the fog for a while",
            ProjectKind.BuildingEspionage => "shows every enemy building through the fog for a while",
            ProjectKind.Resupply => "refuels your aircraft and reloads your guns",
            ProjectKind.Heroism => "your units at a place take almost no damage for a while",
            ProjectKind.NewForest => "a thick wood grows at a place",
            ProjectKind.Buddhism => "for a while your monks convert enemies at once",
            _ => "enemies at a place stop fighting for a moment",
        };

        return ProjectAim(kind) switch
        {
            Aim.None => $"{name}: {what} (click to use)",
            Aim.Place when chosen => $"{name}: now click on the map (right click to cancel)",
            Aim.EnemyUnit or Aim.EnemyBuilding when chosen => $"{name}: now click on an enemy (right click to cancel)",
            _ => $"{name}: {what}",
        };
    }

    /// <summary>A left click while a project is chosen: uses it on the clicked place or enemy.</summary>
    private void UseProjectAt(Vector2 screenPoint, ProjectKind kind)
    {
        if (_world is null)
        {
            return;
        }

        Aim aim = ProjectAim(kind);
        int unit = aim is Aim.EnemyUnit or Aim.EnemyBuilding
            ? PickUnit(screenPoint, ownOnly: false, othersOnly: true, buildings: aim == Aim.EnemyBuilding)
            : -1;
        FixVector2 place = FixVector2.Zero;
        if (unit >= 0)
        {
            place = _world.GetPosition(unit);
        }
        else if (aim == Aim.Place && TryPickGround(screenPoint, out Vector2 tile))
        {
            place = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        }
        else
        {
            return;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UseProject, unit >= 0 ? new[] { unit } : Array.Empty<int>(), place, _givingInnovation));
        Sounds?.Play("game-rally point");
    }
}
