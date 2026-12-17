using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own mouse pointers during a match: the plain pointer, and the ones that show what
/// a right-click would order (attack, chop, mine, pick, build, set the rally flag).
/// </summary>
public partial class TerrainView
{
    private const string PlainPointer = "cur_xpointernormal3";
    private const double PointerCheckSeconds = 0.08;

    private readonly Dictionary<string, Texture2D?> _pointers = new();
    private string _pointerShown = string.Empty;
    private double _pointerWait;

    /// <summary>Looks at what is under the mouse a few times a second and shows the pointer for it.</summary>
    private void UpdatePointer(double delta)
    {
        _pointerWait -= delta;
        if (_pointerWait > 0.0)
        {
            return;
        }

        _pointerWait = PointerCheckSeconds;
        ShowPointer(PointerWanted());
    }

    /// <summary>Gives the mouse back its ordinary look when the match ends.</summary>
    private void ResetPointer()
    {
        if (_pointerShown.Length > 0)
        {
            Input.SetCustomMouseCursor(null);
            _pointerShown = string.Empty;
        }
    }

    private void ShowPointer(string name)
    {
        if (name == _pointerShown || _textureLoader is null)
        {
            return;
        }

        if (!_pointers.TryGetValue(name, out Texture2D? picture))
        {
            // The pointer pictures are 32 pixels square; the mouse takes them as plain images.
            Image? image = _textureLoader(name)?.GetImage();
            if (image is not null && image.IsCompressed())
            {
                image.Decompress();
            }

            image?.ClearMipmaps();
            picture = image is null ? null : ImageTexture.CreateFromImage(image);
            _pointers[name] = picture;
        }

        if (picture is null)
        {
            if (name != PlainPointer)
            {
                ShowPointer(PlainPointer);
            }

            return;
        }

        Input.SetCustomMouseCursor(picture, Input.CursorShape.Arrow, Vector2.Zero);
        _pointerShown = name;
    }

    /// <summary>The pointer for what a right-click at the mouse would do with the selection.</summary>
    private string PointerWanted()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return PlainPointer;
        }

        Control? under = GetViewport().GuiGetHoveredControl();
        if (under is null || (under != this && !IsAncestorOf(under)))
        {
            // Over the bar or a menu the pointer is the plain one.
            return PlainPointer;
        }

        if (_placingType >= 0)
        {
            return "cur_xpointerbuild";
        }

        if (_aimingAbility != 0)
        {
            return "cur_xpointercalamity";
        }

        if (_aimingPower is { } aiming)
        {
            // A power that goes where the player clicks: the game's own pointer for it.
            return aiming switch
            {
                PowerKind.SecretService => "cur_xpointercalamity",
                PowerKind.Paratroopers or PowerKind.WonderDrop => "cur_xparatrooperdrop",
                _ => "cur_xmove",
            };
        }

        if (_selected.Count == 0 || !_world.IsAlive(_selected[0]) || _world.GetOwner(_selected[0]) != _humanPlayer)
        {
            return PlainPointer;
        }

        if (OnlyBuildingsSelected())
        {
            // The flag only where a right-click would set a rally point: a building that trains
            // units, with the mouse over open ground rather than over a unit or building.
            Vector2 at = GetLocalMousePosition();
            int pointed = PickUnit(at, ownOnly: false);
            if (pointed >= 0 && TowersThatCanHit(pointed).Count > 0)
            {
                return "cur_xpointerattack";
            }

            return _selected.Exists(TrainsUnits) && pointed < 0
                ? "cur_xpointerrallyflag"
                : PlainPointer;
        }

        bool gatherer = false;
        bool fighter = false;
        foreach (int id in _selected)
        {
            if (!_playUnits[id].Building && _world.IsAlive(id))
            {
                gatherer |= _world.IsGatherer(id);
                fighter |= _playUnits[id].Group.Model.Attack > 0;
            }
        }

        Vector2 mouse = GetLocalMousePosition();
        int own = PickUnit(mouse, ownOnly: true);
        if (own >= 0 && _playUnits[own].Building && gatherer && (_world.IsUnderConstruction(own) || _world.NeedsRepair(own)))
        {
            return "cur_xpointerbuild";
        }

        if (own >= 0 && _world.GetTransportCapacity(own) > 0
            && _selected.Exists(id => id != own && !_playUnits[id].Building && _world.MayRide(id, own)))
        {
            // Units over a transport, fortress or house of their own that takes them: a right-click puts them inside.
            return "cur_xtransportload";
        }

        if (own >= 0 && _world.IsAirbase(own) && !_world.IsUnderConstruction(own) && _selected.Exists(_world.IsAircraft))
        {
            // Planes over their own airport (or carrier): a right-click lands them there.
            return "cur_xgarrison";
        }

        if (fighter && PickUnit(mouse, ownOnly: false, othersOnly: true) >= 0)
        {
            return "cur_xpointerattack";
        }

        int node = gatherer && own < 0 ? PickNode(mouse) : -1;
        if (node >= 0 && _selected.Exists(id => _world.MayGather(id, node)))
        {
            if (_world.IsWaterNode(node))
            {
                return "cur_xpointerfishing";
            }

            if (_world.IsFarmPlot(node))
            {
                return "cur_xpointerfarm";
            }

            return _world.GetNodeKind(node) switch
            {
                ResourceKind.Wood => "cur_xpointerwood",
                ResourceKind.Food => "cur_xpointerfruit",
                _ => "cur_xpointermining",
            };
        }

        if (own < 0 && TransportsCanUnloadAt(mouse))
        {
            return "cur_xtransportunload";
        }

        return PlainPointer;
    }
    /// <summary>Whether selected transports of the player carry someone and the mouse is on land they could put them on.</summary>
    private bool TransportsCanUnloadAt(Vector2 mouse)
    {
        if (_world is null || !_selected.Exists(id => _world.IsShip(id) && _world.GetTransportCapacity(id) > 0 && _world.GetPassengers(id).Count > 0))
        {
            return false;
        }

        return TryPickGround(mouse, out Vector2 tile) && _world.Grid.IsWalkable(Mathf.FloorToInt(tile.X), Mathf.FloorToInt(tile.Y));
    }

    /// <summary>
    /// The pop-up for what is under the mouse on the map, as in the original: a tree, mine or
    /// bush gives its name and what is left in it; a unit or building its name and health.
    /// Nothing that the fog hides is named.
    /// </summary>
    /// <summary>The map's pop-up text at a point of the view (for checks: <c>--tip-at=x,y</c>).</summary>
    public string TipAt(Vector2 atPosition) => MapTip(atPosition);

    private string MapTip(Vector2 atPosition)
    {
        if (_world is null || _humanPlayer < 0 || _placingType >= 0)
        {
            return string.Empty;
        }

        int unit = PickUnit(atPosition, ownOnly: false);
        if (unit >= 0 && _world.IsAlive(unit) && (_world.GetOwner(unit) == _humanPlayer || _world.IsUnitVisibleTo(_humanPlayer, unit)))
        {
            string name = _typeNames.TryGetValue(_world.GetTypeId(unit), out string? known) ? known : DisplayName(_playUnits[unit].Group.Model.Name);
            return $"{name} ({_world.GetHitPoints(unit)}/{_world.GetMaxHitPoints(unit)})";
        }

        int node = PickNode(atPosition);
        if (node < 0)
        {
            return string.Empty;
        }

        Vector2 tile = ToVector(_world.GetNodePosition(node));
        if (!_world.IsTileExplored(_humanPlayer, (int)tile.X, (int)tile.Y))
        {
            return string.Empty;
        }

        ResourceKind kind = _world.GetNodeKind(node);
        if (_world.IsMineSpent(node))
        {
            return $"{DisplayName(_nodeObjects[node].Group.Model.Name)}: worked out, gold comes slowly";
        }

        return $"{DisplayName(_nodeObjects[node].Group.Model.Name)}: {_world.GetNodeAmount(node)} {kind.ToString().ToLowerInvariant()} left";
    }
}
