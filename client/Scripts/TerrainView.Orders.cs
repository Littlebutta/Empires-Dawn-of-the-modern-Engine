using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Orders beyond move, attack and gather: numbered groups of units and buildings, and the rally
/// point of a building, shown with the game's own rally flag.
/// </summary>
public partial class TerrainView
{
    /// <summary>Unit file of the game's rally flag ("Rally Flag - Normal" in dbgraphics) and the scale of its "Rally Point" object.</summary>
    private const string RallyFlagUnit = "amb_xgenrallyflag_00";
    private const float RallyFlagScale = 0.6f;

    private readonly Dictionary<int, List<int>> _groups = new();
    private readonly List<List<(ArrayMesh Mesh, Transform3D Local)>> _flagFrames = new();
    private readonly List<MeshInstance3D> _flagNodes = new();
    private Node3D? _flag;
    private SceneryModel? _flagModel;
    private bool _flagLooked;
    private double _flagTime;

    /// <summary>Finds a model by the name of its unit file and a scale; set by the owner of the view.</summary>
    public Func<string, float, SceneryModel?>? PropLookup { get; set; }

    /// <summary>
    /// Number keys: Ctrl+number makes the selection group that number, Shift+number adds the
    /// selection to the group, the number alone selects the group.
    /// </summary>
    public override void _UnhandledKeyInput(InputEvent inputEvent)
    {
        if (_world is null || !IsVisibleInTree() || inputEvent is not InputEventKey { Pressed: true, Echo: false } key)
        {
            return;
        }

        int number = key.Keycode switch
        {
            >= Key.Key0 and <= Key.Key9 => (int)(key.Keycode - Key.Key0),
            >= Key.Kp0 and <= Key.Kp9 => (int)(key.Keycode - Key.Kp0),
            _ => -1,
        };
        if (number < 0)
        {
            return;
        }

        if (key.CtrlPressed)
        {
            _groups[number] = new List<int>(_selected);
        }
        else if (key.ShiftPressed)
        {
            if (!_groups.TryGetValue(number, out List<int>? group))
            {
                group = new List<int>();
                _groups[number] = group;
            }

            foreach (int id in _selected)
            {
                if (!group.Contains(id))
                {
                    group.Add(id);
                }
            }
        }
        else if (_groups.TryGetValue(number, out List<int>? members))
        {
            _selected.Clear();
            foreach (int id in members)
            {
                if (id < _playUnits.Count && !_playUnits[id].Dead && !_playUnits[id].Gone && _world.IsAlive(id))
                {
                    _selected.Add(id);
                }
            }

            PlaySelectionSound();
        }

        GetViewport().SetInputAsHandled();
    }

    /// <summary>True when something is selected and all of it is buildings.</summary>
    private bool OnlyBuildingsSelected()
    {
        foreach (int id in _selected)
        {
            if (!_playUnits[id].Building)
            {
                return false;
            }
        }

        return _selected.Count > 0;
    }

    /// <summary>
    /// Automated check: selects the first building of a player and gives it a rally point a few
    /// tiles away. Returns a one-line summary.
    /// </summary>
    public string RunRallyTest(int player)
    {
        if (_world is null)
        {
            return "Rally test: no match is running";
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == player)
            {
                _selected.Clear();
                _selected.Add(id);
                Vector2 tile = ToVector(_world.GetPosition(id)) + new Vector2(4f, 3f);
                OrderRally(tile);
                return $"Rally test: building {id} of player {player} sends units to {tile.X:0.0}, {tile.Y:0.0}";
            }
        }

        return $"Rally test: player {player} has no building";
    }

    /// <summary>Gives the selected buildings a rally point: the units they train walk there.</summary>
    private void OrderRally(Vector2 tile)
    {
        if (_world is null)
        {
            return;
        }

        var byOwner = new SortedDictionary<int, List<int>>();
        foreach (int id in _selected)
        {
            int owner = _world.GetOwner(id);
            if (_playUnits[id].Building && (_humanPlayer < 0 || owner == _humanPlayer))
            {
                if (!byOwner.TryGetValue(owner, out List<int>? list))
                {
                    list = new List<int>();
                    byOwner[owner] = list;
                }

                list.Add(id);
            }
        }

        var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        foreach ((int owner, List<int> buildings) in byOwner)
        {
            _world.Enqueue(new PlayerCommand(_world.Tick + 1, owner, CommandType.SetRally, buildings, target));
        }

        if (byOwner.Count > 0)
        {
            Sounds?.Play("game-rally point");
        }
    }

    /// <summary>Shows the rally flag of the selected building, waving, where its units will gather.</summary>
    private void UpdateRallyFlag(double delta)
    {
        int building = -1;
        foreach (int id in _selected)
        {
            if (_world is not null && _playUnits[id].Building && _world.HasRallyPoint(id))
            {
                building = id;
                break;
            }
        }

        if (building < 0 || _world is null || !EnsureFlag())
        {
            if (_flag is not null)
            {
                _flag.Visible = false;
            }

            return;
        }

        Vector2 tile = ToVector(_world.GetRallyPoint(building));
        _flag!.Visible = true;
        _flag.Transform = Placement(RallyFlagScale, tile.X, tile.Y, GroundHeight(tile.X, tile.Y), 0f);
        _flagTime += delta;
        AnimationRange wave = _flagModel!.Walk;
        int frame = wave.IsValid ? (int)(_flagTime * 1000.0 / wave.MillisecondsPerFrame) % _flagFrames.Count : 0;
        List<(ArrayMesh Mesh, Transform3D Local)> parts = _flagFrames[frame];
        for (int i = 0; i < _flagNodes.Count; i++)
        {
            _flagNodes[i].Visible = i < parts.Count;
            if (i < parts.Count)
            {
                _flagNodes[i].Mesh = parts[i].Mesh;
                _flagNodes[i].Transform = parts[i].Local;
            }
        }
    }

    /// <summary>Loads the flag from the game's files the first time it is needed. False when the install has none.</summary>
    private bool EnsureFlag()
    {
        if (_flag is not null)
        {
            return true;
        }

        if (_flagLooked || _textureLoader is null)
        {
            return false;
        }

        _flagLooked = true;
        _flagModel = PropLookup?.Invoke(RallyFlagUnit, RallyFlagScale);
        if (_flagModel is null || _flagModel.Model.Frames.Count == 0)
        {
            return false;
        }

        AnimationRange wave = _flagModel.Walk;
        int first = wave.IsValid && wave.LastFrame < _flagModel.Model.Frames.Count ? wave.FirstFrame : 0;
        int last = wave.IsValid && wave.LastFrame < _flagModel.Model.Frames.Count ? wave.LastFrame : 0;
        int most = 0;
        for (int frame = first; frame <= last; frame++)
        {
            var parts = new List<(ArrayMesh Mesh, Transform3D Local)>();
            CollectParts(_flagModel.Model, frame, _flagModel.TextureName, _textureLoader, null, new Color(0.9f, 0.1f, 0.1f), parts);
            _flagFrames.Add(parts);
            most = Math.Max(most, parts.Count);
        }

        _flag = new Node3D { Visible = false };
        _viewport.AddChild(_flag);
        for (int i = 0; i < most; i++)
        {
            var node = new MeshInstance3D();
            _flag.AddChild(node);
            _flagNodes.Add(node);
        }

        return most > 0;
    }

    /// <summary>Forgets groups and the flag when a match ends.</summary>
    private void ResetOrders()
    {
        _groups.Clear();
        if (_flag is not null)
        {
            _flag.Visible = false;
        }
    }
}
