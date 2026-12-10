using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Scenarios;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>What is selected, as the in-game bar shows it.</summary>
public sealed record HudSelection(string Name, int HitPoints, int MaxHitPoints, string? Icon, int Count);

/// <summary>One button of the in-game bar: something the selection can make.</summary>
/// <param name="Slot">Place on the bar, from 1, as the game's button table gives it.</param>
/// <param name="Icon">Texture name of the picture, or null when the game has none.</param>
/// <param name="Name">Name shown when the picture is missing.</param>
/// <param name="Tip">Text shown while the pointer rests on the button.</param>
/// <param name="Enabled">False when it cannot be paid for.</param>
/// <param name="Queued">How many are waiting; shown as a number on the button.</param>
public sealed record HudButton(int Slot, string? Icon, string Name, string Tip, bool Enabled, int Queued);

/// <summary>What the in-game bar needs to know about the match it is drawn over.</summary>
public interface IHudSource
{
    /// <summary>True while a match with a human player is on.</summary>
    bool HudActive { get; }

    /// <summary>The human player's stock of a resource.</summary>
    int HudStock(ResourceKind kind);

    /// <summary>How many units the human player has.</summary>
    int HudPopulation { get; }

    /// <summary>Seconds of game time since the match began.</summary>
    double HudSeconds { get; }

    /// <summary>The first selected unit or building, or null.</summary>
    HudSelection? HudSelection { get; }

    /// <summary>The buttons for what is selected.</summary>
    IReadOnlyList<HudButton> HudButtons { get; }

    /// <summary>The person clicked one of <see cref="HudButtons"/>.</summary>
    void HudPress(int index);

    /// <summary>The picture of the land for the small map, one pixel per tile; null before a map is shown.</summary>
    Texture2D? HudMapPicture { get; }

    /// <summary>Side of the map in tiles.</summary>
    float HudMapTiles { get; }

    /// <summary>The direction the camera looks from, in radians.</summary>
    float HudCameraYaw { get; }

    /// <summary>The tile the camera looks at.</summary>
    Vector2 HudCameraTile { get; }

    /// <summary>Collects every unit and building as a tile position and a player colour.</summary>
    void HudDots(List<(Vector2 Tile, Color Color, bool Building)> into);

    /// <summary>Moves the camera to look at a tile.</summary>
    void HudLookAt(Vector2 tile);

    /// <summary>Selects the next citizen of the human player that has nothing to do. False when all are busy.</summary>
    bool HudSelectIdleCitizen();
}

/// <summary>The match as the in-game bar sees it.</summary>
public partial class TerrainView : IHudSource
{
    private readonly List<HudButton> _hudButtons = new();
    private ImageTexture? _hudMapPicture;
    private ScenarioTerrain? _hudMapTerrain;
    private int _lastIdleCitizen = -1;

    /// <summary>
    /// Finds the picture and the place on the bar of an object type's button in the game's
    /// tables; set by the owner of the view.
    /// </summary>
    public Func<int, (string? Icon, int Slot)>? ButtonLookup { get; set; }

    /// <summary>True when an in-game bar is drawn over the view, so the plain panels stay away.</summary>
    public bool HasHud { get; private set; }

    /// <summary>Puts the in-game bar over the view. It shows itself only during a match.</summary>
    public void AttachHud(Control hud)
    {
        hud.SetAnchorsPreset(LayoutPreset.FullRect);
        _container.AddChild(hud);
        HasHud = true;
    }

    /// <inheritdoc />
    public bool HudActive => _world is not null && _humanPlayer >= 0;

    /// <inheritdoc />
    public int HudStock(ResourceKind kind) => _world is null || _humanPlayer < 0 ? 0 : _world.GetStockpile(_humanPlayer, kind);

    /// <inheritdoc />
    public int HudPopulation
    {
        get
        {
            int count = 0;
            if (_world is not null)
            {
                for (int id = 0; id < _playUnits.Count; id++)
                {
                    count += !_playUnits[id].Building && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer ? 1 : 0;
                }
            }

            return count;
        }
    }

    /// <inheritdoc />
    public double HudSeconds => _world is null ? 0.0 : _world.Tick / (double)SimWorld.TicksPerSecond;

    /// <inheritdoc />
    public HudSelection? HudSelection
    {
        get
        {
            if (_world is null || _selected.Count == 0)
            {
                return null;
            }

            int id = _selected[0];
            PlayUnit unit = _playUnits[id];
            string? icon = ButtonLookup?.Invoke(_world.GetTypeId(id)).Icon;
            return new HudSelection(
                DisplayName(unit.Group.Model.Name), Math.Max(0, _world.GetHitPoints(id)), _world.GetMaxHitPoints(id), icon, _selected.Count);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HudButton> HudButtons
    {
        get
        {
            _hudButtons.Clear();
            int building = SelectedTrainer();
            if (building >= 0)
            {
                (string? icon, int slot) = ButtonLookup?.Invoke(_trainableTypeId) ?? (null, 1);
                string name = DisplayName(_trainableName);
                _hudButtons.Add(new HudButton(
                    Math.Max(1, slot), icon, name, $"Train {name} ({CostText(_trainableCost)})", CanAfford(_world!.GetOwner(building), _trainableCost),
                    _world.GetTrainQueueLength(building)));
            }

            return _hudButtons;
        }
    }

    /// <inheritdoc />
    public void HudPress(int index)
    {
        if (index == 0 && SelectedTrainer() >= 0)
        {
            TrainAtSelected();
        }
    }

    /// <inheritdoc />
    public Texture2D? HudMapPicture
    {
        get
        {
            if (_terrain is null)
            {
                return null;
            }

            if (_hudMapPicture is null || !ReferenceEquals(_hudMapTerrain, _terrain))
            {
                _hudMapTerrain = _terrain;
                _hudMapPicture = ImageTexture.CreateFromImage(DrawMapPicture(_terrain));
            }

            return _hudMapPicture;
        }
    }

    /// <inheritdoc />
    public float HudMapTiles => _terrain is null ? 1f : Math.Max(1, _terrain.Width);

    /// <inheritdoc />
    public float HudCameraYaw => _yaw;

    /// <inheritdoc />
    public Vector2 HudCameraTile => new(_target.X / GridSpacing, -_target.Z / GridSpacing);

    /// <inheritdoc />
    public void HudDots(List<(Vector2 Tile, Color Color, bool Building)> into)
    {
        if (_world is null)
        {
            return;
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (!unit.Dead && !unit.Gone && _world.IsAlive(id))
            {
                into.Add((unit.Current, unit.Group.TeamColor, unit.Building));
            }
        }
    }

    /// <inheritdoc />
    public void HudLookAt(Vector2 tile)
    {
        if (_terrain is null)
        {
            return;
        }

        float column = Math.Clamp(tile.X, 0f, _terrain.Width);
        float row = Math.Clamp(tile.Y, 0f, _terrain.Height);
        _target = ToWorld(column, row, GroundHeight(column, row));
        UpdateCamera();
    }

    /// <inheritdoc />
    public bool HudSelectIdleCitizen()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return false;
        }

        for (int step = 1; step <= _playUnits.Count; step++)
        {
            int id = (_lastIdleCitizen + step) % _playUnits.Count;
            if (_playUnits[id].Building || !_world.IsAlive(id) || _world.GetOwner(id) != _humanPlayer
                || !_world.IsGatherer(id) || _world.IsGathering(id) || _world.IsMoving(id))
            {
                continue;
            }

            _lastIdleCitizen = id;
            _selected.Clear();
            _selected.Add(id);
            PlaySelectionSound();
            HudLookAt(_playUnits[id].Current);
            return true;
        }

        return false;
    }

    /// <summary>The selected building when it is one that trains, or -1.</summary>
    private int SelectedTrainer() =>
        _world is not null && _selected.Count == 1 && _playUnits[_selected[0]].Building && _world.IsAlive(_selected[0])
        && _trainableTypeId >= 0 && _world.GetTypeId(_selected[0]) == _trainerTypeId
        && _world.GetOwner(_selected[0]) == _humanPlayer
            ? _selected[0]
            : -1;

    private bool CanAfford(int owner, TrainCost cost) =>
        _world is not null
        && _world.GetStockpile(owner, ResourceKind.Wood) >= cost.Wood
        && _world.GetStockpile(owner, ResourceKind.Stone) >= cost.Stone
        && _world.GetStockpile(owner, ResourceKind.Food) >= cost.Food
        && _world.GetStockpile(owner, ResourceKind.Gold) >= cost.Gold;

    /// <summary>The land seen from above, one pixel per tile: water, cliffs and ground shaded by height.</summary>
    private Image DrawMapPicture(ScenarioTerrain terrain)
    {
        int side = Math.Max(1, terrain.Width);
        int rows = Math.Max(1, terrain.Height);
        float highest = 0.01f;
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < side; column++)
            {
                highest = Math.Max(highest, terrain.GetHeight(column, row));
            }
        }

        var image = Image.CreateEmpty(side, rows, false, Image.Format.Rgb8);
        var water = new Color(0.16f, 0.3f, 0.5f);
        var cliff = new Color(0.45f, 0.42f, 0.38f);
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < side; column++)
            {
                float height = terrain.GetHeight(column, row);
                Color color;
                if (height < 0f)
                {
                    color = water.Darkened(Math.Clamp(-height * 0.15f, 0f, 0.4f));
                }
                else if (!IsLandCell(terrain, column, row))
                {
                    color = cliff;
                }
                else
                {
                    float shade = 0.75f + (0.35f * height / highest);
                    color = new Color(0.27f * shade, 0.42f * shade, 0.2f * shade);
                }

                // Rows run away from the viewer; the picture's first line is the far edge.
                image.SetPixel(column, rows - 1 - row, color);
            }
        }

        return image;
    }
}
