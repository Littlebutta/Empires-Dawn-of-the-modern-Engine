using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Models;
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

    /// <summary>How high above the ground each building's flag stands: the height of the thing it was set on.</summary>
    private readonly Dictionary<int, float> _rallyLift = new();
    private readonly List<List<(ArrayMesh Mesh, Transform3D Local)>> _flagFrames = new();
    private readonly List<MeshInstance3D> _flagNodes = new();
    private Node3D? _flag;
    private SceneryModel? _flagModel;
    private bool _flagLooked;
    private double _flagTime;

    /// <summary>The game's effect for an order to go somewhere: four red arrows that dive at the spot.</summary>
    private const string MoveEffect = "sfx_xcommandlocation";

    /// <summary>Size of the arrows on the ground; the effect's own size numbers are not decoded, so this is by eye.</summary>
    private const float MoveArrowScale = 0.15f;

    /// <summary>Frames of the arrow model played: the dive into the ground, without the run on beneath it.</summary>
    private const int ArrowFramesShown = 5;

    /// <summary>Length of the effect in seconds, as in the effect file (1000 ms).</summary>
    private const double MoveArrowSeconds = 1.0;

    /// <summary>Share of the effect in which each arrow draws itself from the outer edge in to the spot, before it dives.</summary>
    private const double ArrowDrawShare = 0.45;

    private readonly List<(Node3D Root, List<MeshInstance3D> Nodes, List<List<(ArrayMesh Mesh, Transform3D Local)>> Frames)> _moveArrows = new();

    /// <summary>For each arrow, the node that stretches it from its tail while it draws itself, and where the tail is.</summary>
    private readonly List<(Node3D Grow, float Tail)> _arrowGrowth = new();
    private bool _moveArrowsLooked;
    private double _moveArrowTime = -1.0;

    /// <summary>
    /// Finds the model parts of one of the game's effects by its name, each with its turn about
    /// the upright axis; set by the owner of the view.
    /// </summary>
    public Func<string, IReadOnlyList<(SceneryModel Model, float Turn)>?>? EffectLookup { get; set; }

    /// <summary>Finds a model by the name of its unit file and a scale; set by the owner of the view.</summary>
    public Func<string, float, SceneryModel?>? PropLookup { get; set; }

    /// <summary>
    /// Keys over the match: the original's keys from its tables (see TerrainView.Hotkeys.cs), then
    /// F1, plus and minus for the game speed, and the number groups on the keypad.
    /// </summary>
    public override void _UnhandledKeyInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventKey { Pressed: true, Echo: false } graphicsKey && HandleGraphicsKey(graphicsKey))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (_world is null || !IsVisibleInTree() || inputEvent is not InputEventKey { Pressed: true, Echo: false } key
            || WindowOpen?.Invoke() == true)
        {
            // A window over the match (the game menu, Alliance and Tribute) has the keys to itself.
            return;
        }

        if (key.Keycode == Key.Tab && key.CtrlPressed && _selected.Count > 1)
        {
            // Ctrl+Tab steps through what is selected (with Shift, back): the bottom bar shows
            // the one in focus, with its buttons. Tab alone is the original's idle citizen key.
            int at = Math.Max(0, _selected.IndexOf(HudSubject));
            int step = key.ShiftPressed ? _selected.Count - 1 : 1;
            _hudFocusId = _selected[(at + step) % _selected.Count];
            PlaySelectionSound();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (key.Keycode == Key.Delete && !key.CtrlPressed && !key.AltPressed)
        {
            // The original's Delete key (EEUIEMGKillUnits): the selected unit in the bar goes,
            // with Shift every selected one; the player's last citizen stays.
            DeleteSelected(key.ShiftPressed);
            GetViewport().SetInputAsHandled();
            return;
        }

        if (UseHotkey(key))
        {
            // The original's keys, from its tables: the bar's buttons, then the keys that work everywhere.
            GetViewport().SetInputAsHandled();
            return;
        }

        if (key.Keycode == Key.F1)
        {
            // The first special action of what is selected (also when the key table is missing).
            if (UseFirstSpecialAction())
            {
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        int number = key.Keycode switch
        {
            >= Key.Key0 and <= Key.Key9 => (int)(key.Keycode - Key.Key0),
            >= Key.Kp0 and <= Key.Kp9 => (int)(key.Keycode - Key.Kp0),
            _ => -1,
        };
        if (key.Keycode is Key.Equal or Key.Plus or Key.KpAdd or Key.Minus or Key.KpSubtract)
        {
            // Plus and minus make a single-player match run faster or slower.
            ChangeSpeed(key.Keycode is Key.Minus or Key.KpSubtract ? -1 : 1);
            GetViewport().SetInputAsHandled();
            return;
        }

        if (number < 0)
        {
            return;
        }

        // The number groups on the keypad (and on the number row without the key table): Ctrl
        // makes a group, Shift adds to it, Alt selects it and looks at it, alone selects it.
        if (key.CtrlPressed)
        {
            _groups[number] = new List<int>(_selected);
        }
        else if (key.ShiftPressed)
        {
            AddToGroup(number);
        }
        else
        {
            SelectGroup(number, centre: key.AltPressed);
        }

        GetViewport().SetInputAsHandled();
    }

    /// <summary>The selected unit or building that Tab last stepped to, or -1.</summary>
    private int _hudFocusId = -1;

    /// <summary>
    /// The one of the selection the bottom bar is about: the one Tab stepped to while it stays
    /// selected, else the first. Its buttons are shown, and its kind does the work.
    /// </summary>
    /// <summary>
    /// Delete and Shift+Delete: the player's own unit in focus, or all of the player's own
    /// selected units, die (<see cref="CommandType.DeleteUnits"/>). The original sends the first
    /// unit of the selection; here that is the one the bar shows.
    /// </summary>
    private void DeleteSelected(bool all)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        var own = new List<int>();
        foreach (int id in all ? _selected : new List<int> { HudSubject })
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer)
            {
                own.Add(id);
            }
        }

        if (own.Count > 0)
        {
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.DeleteUnits, own.ToArray(), FixVector2.Zero));
        }
    }

    private int HudSubject => _selected.Count == 0 ? -1 : _selected.Contains(_hudFocusId) ? _hudFocusId : _selected[0];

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

    /// <summary>Height of a placed model in the view's units, from the model's first frame.</summary>
    private static float TopOf(PlacedGroup group)
    {
        CemModel model = group.Model.Model;
        return model.Frames.Count == 0 ? 0f : Math.Max(0f, model.Frames[0].BoundsMax.Z * group.Scale);
    }

    /// <summary>True for a building that trains units (or launches aircraft): only those have a rally point.</summary>
    private bool TrainsUnits(int id)
    {
        if (_world is null)
        {
            return false;
        }

        if (_world.IsAirbase(id))
        {
            return true;
        }

        return _makes.TryGetValue(_world.GetTypeId(id), out List<Production>? made)
            && made.Exists(item => !_buildingFootprints.ContainsKey(item.TypeId));
    }

    /// <summary>The selected armed buildings (towers, forts, ships at anchor are not buildings) that can hurt a unit.</summary>
    private List<int> TowersThatCanHit(int target)
    {
        var towers = new List<int>();
        if (_world is null || !_world.IsAlive(target))
        {
            return towers;
        }

        foreach (int id in _selected)
        {
            int owner = _world.GetOwner(id);
            if (_playUnits[id].Building && _world.IsAlive(id) && (_humanPlayer < 0 || owner == _humanPlayer)
                && _world.GetAttackDamage(id) > 0 && owner != _world.GetOwner(target) && !_world.AreAllies(owner, _world.GetOwner(target))
                && _world.CanHarm(id, target))
            {
                towers.Add(id);
            }
        }

        return towers;
    }

    /// <summary>
    /// Sends the selected towers at an enemy the player picked (Devin: "allow towers to
    /// selectively attack enemy units"): they shoot it while it is in range, before anything
    /// else. False when none of them can hurt it.
    /// </summary>
    private bool OrderTowersToAttack(int target)
    {
        List<int> towers = TowersThatCanHit(target);
        if (_world is null || towers.Count == 0)
        {
            return false;
        }

        int owner = _world.GetOwner(towers[0]);
        Issue(new PlayerCommand(_world.Tick + 1, owner, CommandType.Attack, towers.ToArray(), _world.GetPosition(target), target));
        Sounds?.Play("game-rally point");
        return true;
    }

    /// <summary>Gives the selected buildings a rally point: the units they train walk there.</summary>
    private void OrderRally(Vector2 tile, float lift = 0f)
    {
        if (_world is null)
        {
            return;
        }

        var byOwner = new SortedDictionary<int, List<int>>();
        foreach (int id in _selected)
        {
            int owner = _world.GetOwner(id);
            if (_playUnits[id].Building && TrainsUnits(id) && (_humanPlayer < 0 || owner == _humanPlayer))
            {
                if (!byOwner.TryGetValue(owner, out List<int>? list))
                {
                    list = new List<int>();
                    byOwner[owner] = list;
                }

                list.Add(id);
                _rallyLift[id] = lift;
            }
        }

        var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        foreach ((int owner, List<int> buildings) in byOwner)
        {
            Issue(new PlayerCommand(_world.Tick + 1, owner, CommandType.SetRally, buildings, target));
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
            if (_world is not null && _playUnits[id].Building && TrainsUnits(id) && _world.HasRallyPoint(id))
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
        float lift = _rallyLift.TryGetValue(building, out float onTop) ? onTop : 0f;
        _flag.Transform = Placement(RallyFlagScale, tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + lift, 0f);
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

    /// <summary>
    /// Plays the game's move marker at a tile: its arrows, each turned as the effect file says,
    /// run through their frames once. False when the install has no such effect.
    /// </summary>
    private bool ShowMoveArrows(Vector2 tile)
    {
        if (!_moveArrowsLooked)
        {
            _moveArrowsLooked = true;
            IReadOnlyList<(SceneryModel Model, float Turn)>? parts = _textureLoader is null ? null : EffectLookup?.Invoke(MoveEffect);
            foreach ((SceneryModel model, float turn) in parts ?? Array.Empty<(SceneryModel, float)>())
            {
                var frames = new List<List<(ArrayMesh Mesh, Transform3D Local)>>();
                int most = 0;
                for (int frame = 0; frame < model.Model.Frames.Count; frame++)
                {
                    var meshes = new List<(ArrayMesh Mesh, Transform3D Local)>();
                    CollectParts(model.Model, frame, model.TextureName, _textureLoader!, null, new Color(0.9f, 0.1f, 0.1f), meshes);
                    frames.Add(meshes);
                    most = Math.Max(most, meshes.Count);
                }

                if (most == 0)
                {
                    continue;
                }

                var root = new Node3D { Visible = false, Basis = new Basis(Vector3.Up, turn).Scaled(Vector3.One * MoveArrowScale) };
                _viewport.AddChild(root);
                var nodes = new List<MeshInstance3D>();
                // As the model plays, its arrow runs away from where it stands and dives into the
                // ground head first. Turned about, each arrow stands off on its own side and runs
                // in, so the four come from the four sides and dive into the ground on the spot.
                var holder = new Node3D { Basis = new Basis(Vector3.Up, Mathf.Pi), Position = ArrowHead(frames, out float tail) };
                root.AddChild(holder);
                // The arrow first draws itself from its tail at the outer edge in to the spot.
                var grow = new Node3D();
                holder.AddChild(grow);
                for (int i = 0; i < most; i++)
                {
                    var node = new MeshInstance3D { CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                    grow.AddChild(node);
                    nodes.Add(node);
                }

                _moveArrows.Add((root, nodes, frames));
                _arrowGrowth.Add((grow, tail));
            }
        }

        if (_moveArrows.Count == 0)
        {
            return false;
        }

        Vector3 spot = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y) + 0.05f);
        foreach ((Node3D root, _, _) in _moveArrows)
        {
            root.Position = spot;
        }

        _moveArrowTime = 0.0;
        UpdateMoveArrows(0.0);
        return true;
    }

    /// <summary>
    /// Where an arrow is put, before it is turned about, so that its head lands on the spot: the
    /// head is the +X end of its first frame (the end that runs ahead and dives first).
    /// </summary>
    private static Vector3 ArrowHead(List<List<(ArrayMesh Mesh, Transform3D Local)>> frames, out float tail)
    {
        tail = 0f;
        static Aabb Box(List<(ArrayMesh Mesh, Transform3D Local)> parts)
        {
            if (parts.Count == 0)
            {
                return default;
            }

            Aabb box = parts[0].Local * parts[0].Mesh.GetAabb();
            for (int i = 1; i < parts.Count; i++)
            {
                box = box.Merge(parts[i].Local * parts[i].Mesh.GetAabb());
            }

            return box;
        }

        if (frames.Count == 0)
        {
            return Vector3.Zero;
        }

        // Turned about, the head at (x, z) moves to (-x, -z); setting the arrow off by (x, z)
        // brings it back onto the spot.
        Aabb first = Box(frames[0]);
        tail = first.Position.X;
        return new Vector3(first.End.X, 0f, first.GetCenter().Z);
    }

    /// <summary>Automated check: the move marker held still at a share of its play time; negative lets it play.</summary>
    public double HeldArrowShare { get; set; } = -1.0;

    /// <summary>Automated check: shows the move marker at a tile.</summary>
    public bool ShowMoveArrowsForCheck(float column, float row)
    {
        // Negative: where the camera looks.
        bool shown = ShowMoveArrows(column < 0f ? new Vector2(_target.X / GridSpacing, -_target.Z / GridSpacing) : new Vector2(column, row));
        GD.Print($"Arrow check: {_moveArrows.Count} arrows, turns {string.Join(", ", _moveArrows.ConvertAll(arrow => Mathf.RadToDeg(arrow.Root.Basis.GetEuler().Y).ToString("0", System.Globalization.CultureInfo.InvariantCulture)))}, frames {(_moveArrows.Count > 0 ? _moveArrows[0].Frames.Count : 0)}");
        return shown;
    }

    /// <summary>Steps the move marker through its frames and hides it when it has played.</summary>
    private void UpdateMoveArrows(double delta)
    {
        if (HeldArrowShare >= 0.0 && _moveArrowTime >= 0.0)
        {
            _moveArrowTime = HeldArrowShare * MoveArrowSeconds;
            delta = 0.0;
        }

        if (_moveArrowTime < 0.0)
        {
            return;
        }

        _moveArrowTime += delta;
        bool done = _moveArrowTime >= MoveArrowSeconds;
        double share = _moveArrowTime / MoveArrowSeconds;
        for (int arrow = 0; arrow < _moveArrows.Count; arrow++)
        {
            (Node3D root, List<MeshInstance3D> nodes, List<List<(ArrayMesh Mesh, Transform3D Local)>> frames) = _moveArrows[arrow];
            root.Visible = !done;
            if (done)
            {
                continue;
            }

            // First the arrow draws itself in from the edge, flat on its first frame; then it
            // dives head first into the spot. The last frames only carry the tail on under the
            // ground, away from the spot; the marker ends once the arrows have dived in.
            (Node3D grow, float tail) = _arrowGrowth[arrow];
            float drawn = (float)Math.Clamp(share / ArrowDrawShare, 0.04, 1.0);
            drawn = 1f - ((1f - drawn) * (1f - drawn));
            grow.Transform = new Transform3D(Basis.FromScale(new Vector3(drawn, 1f, 1f)), new Vector3(tail * (1f - drawn), 0f, 0f));
            int shown = Math.Min(frames.Count, ArrowFramesShown);
            double diving = Math.Max(0.0, (share - ArrowDrawShare) / (1.0 - ArrowDrawShare));
            int frame = Math.Min(shown - 1, (int)(diving * shown));
            List<(ArrayMesh Mesh, Transform3D Local)> parts = frames[frame];
            for (int i = 0; i < nodes.Count; i++)
            {
                nodes[i].Visible = i < parts.Count;
                if (i < parts.Count)
                {
                    nodes[i].Mesh = parts[i].Mesh;
                    nodes[i].Transform = parts[i].Local;
                }
            }
        }

        if (done)
        {
            _moveArrowTime = -1.0;
        }
    }

    /// <summary>Forgets groups and the flag when a match ends.</summary>
    private void ResetOrders()
    {
        _groups.Clear();
        _rallyLift.Clear();
        ResetPointer();
        _moveArrowTime = -1.0;
        foreach ((Node3D root, _, _) in _moveArrows)
        {
            root.Visible = false;
        }

        if (_flag is not null)
        {
            _flag.Visible = false;
        }
    }
}
