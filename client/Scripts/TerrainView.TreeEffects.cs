using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Units;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Trees as the original shows them being cut: chips fly from a tree while a citizen chops at
/// it (its unit file's <c>sfx_xtreechop</c>), and a used-up tree falls (<c>sfx_xtreefall</c>)
/// before it leaves the map.
/// </summary>
public partial class TerrainView
{
    /// <summary>Seconds between two puffs of chips from a tree being chopped (one swing of the axe, by eye).</summary>
    private const double ChopEverySeconds = 1.1;

    /// <summary>How near a citizen stands to the tree it works, in tiles.</summary>
    private const float ChopReach = 1.8f;

    private readonly Dictionary<int, double> _chopTimers = new();

    /// <summary>The tree's own effect whose name holds <paramref name="part"/>, if its unit file has one.</summary>
    private static UnitEffect? TreeEffect(SceneryModel model, string part)
    {
        foreach (UnitEffect effect in model.Effects)
        {
            if (effect.Name.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                return effect;
            }
        }

        return null;
    }

    private Vector3 NodeSpot(int node)
    {
        FixVector2 at = _world!.GetNodePosition(node);
        float x = at.X.ToFloat();
        float y = at.Y.ToFloat();
        return ToWorld(x, y, GroundHeight(x, y));
    }

    /// <summary>Plays a tree's fall where it stood; called as it leaves the map.</summary>
    private void FellTree(int node)
    {
        SceneryModel model = _nodeObjects[node].Group.Model;
        if (TreeEffect(model, "treefall") is { } fall)
        {
            FixVector2 at = _world!.GetNodePosition(node);
            if (SeenAt(new Vector2(at.X.ToFloat(), at.Y.ToFloat())))
            {
                PlayEffect(fall.Name, NodeSpot(node), Basis.Identity.Rotated(Vector3.Up, (float)_effectRandom.NextDouble() * Mathf.Tau), Math.Max(0.1f, fall.Scale) * _nodeObjects[node].Group.Scale);
            }
        }

        _chopTimers.Remove(node);
    }

    /// <summary>Chips fly from each tree a citizen stands chopping at.</summary>
    private void ShowChopping(double delta)
    {
        if (_world is null)
        {
            return;
        }

        // Who chops where only changes when the world steps; the chips' timers run every frame.
        HashSet<int> worked = _chopWorked;
        bool stepped = !ReferenceEquals(_world, _chopWorld) || _world.Tick != _chopTick;
        _chopWorld = _world;
        _chopTick = _world.Tick;
        if (stepped)
        {
            worked.Clear();
        }

        for (int unit = 0; stepped && unit < _playUnits.Count; unit++)
        {
            if (!_world.IsAlive(unit) || _world.IsMoving(unit))
            {
                continue;
            }

            int node = _world.GetGatherNode(unit);
            if (node < 0 || node >= _nodeObjects.Count || _world.GetNodeKind(node) != ResourceKind.Wood || _world.GetNodeAmount(node) <= 0)
            {
                continue;
            }

            FixVector2 at = _world.GetNodePosition(node);
            FixVector2 me = _world.GetPosition(unit);
            if (Math.Abs((at.X - me.X).ToFloat()) > ChopReach || Math.Abs((at.Y - me.Y).ToFloat()) > ChopReach)
            {
                continue;
            }

            worked.Add(node);
        }

        foreach (int node in worked)
        {
            double left = _chopTimers.TryGetValue(node, out double timer) ? timer - delta : _effectRandom.NextDouble() * ChopEverySeconds;
            if (left <= 0)
            {
                left += ChopEverySeconds;
                SceneryModel model = _nodeObjects[node].Group.Model;
                FixVector2 at = _world.GetNodePosition(node);
                if (TreeEffect(model, "treechop") is { } chop && SeenAt(new Vector2(at.X.ToFloat(), at.Y.ToFloat())) && NearView(NodeSpot(node)))
                {
                    PlayEffect(chop.Name, NodeSpot(node), Basis.Identity, Math.Max(0.1f, chop.Scale) * _nodeObjects[node].Group.Scale);
                }
            }

            _chopTimers[node] = left;
        }

        _chopGone.Clear();
        foreach (int node in _chopTimers.Keys)
        {
            if (!worked.Contains(node))
            {
                _chopGone.Add(node);
            }
        }

        foreach (int node in _chopGone)
        {
            _chopTimers.Remove(node);
        }
    }

    private readonly HashSet<int> _chopWorked = new();
    private readonly List<int> _chopGone = new();
    private SimWorld? _chopWorld;
    private int _chopTick = -1;
}
