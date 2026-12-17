using System;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// "Unit Facing and Movement Speed" from the game's manual: a right click sends the selected
/// units somewhere; holding the button and dragging draws an arrow, and on release the units
/// are told which way to face once they are there and to keep together on the way (the
/// simulation's <see cref="CommandType.MoveFacing"/>).
/// </summary>
public partial class TerrainView
{
    /// <summary>How far, in pixels, the mouse must be dragged before the move takes a facing.</summary>
    private const float FacingSlackPixels = 24f;

    private bool _facingDrag;
    private Vector2 _facingStart;
    private Vector2 _facingTile;
    private Line2D? _facingArrow;

    /// <summary>A plain move was just ordered with the right button at this point: a drag from here gives it a facing.</summary>
    private void BeginFacingDrag(Vector2 screenPoint, Vector2 tile)
    {
        _facingDrag = true;
        _facingStart = screenPoint;
        _facingTile = tile;
    }

    /// <summary>The mouse moved with the right button held: draws the arrow from the place of the order to the mouse.</summary>
    private void MoveFacingDrag(Vector2 screenPoint)
    {
        if (!_facingDrag)
        {
            return;
        }

        if (_facingArrow is null)
        {
            _facingArrow = new Line2D
            {
                Width = 3f,
                DefaultColor = new Color(0.35f, 1f, 0.4f, 0.9f),
                JointMode = Line2D.LineJointMode.Round,
                BeginCapMode = Line2D.LineCapMode.Round,
                EndCapMode = Line2D.LineCapMode.Round,
                Visible = false,
            };
            _container.AddChild(_facingArrow);
        }

        Vector2 along = screenPoint - _facingStart;
        float length = along.Length();
        _facingArrow.Visible = length > FacingSlackPixels;
        if (!_facingArrow.Visible)
        {
            return;
        }

        Vector2 unit = along / length;
        Vector2 across = new Vector2(-unit.Y, unit.X);
        float head = Math.Min(16f, length * 0.4f);
        _facingArrow.Points = new[]
        {
            _facingStart,
            screenPoint,
            screenPoint - (unit * head) + (across * head * 0.6f),
            screenPoint,
            screenPoint - (unit * head) - (across * head * 0.6f),
        };
    }

    /// <summary>The right button was let go: a drag long enough sends the units again, now with the way to face.</summary>
    private void EndFacingDrag(Vector2 screenPoint)
    {
        if (!_facingDrag)
        {
            return;
        }

        _facingDrag = false;
        if (_facingArrow is not null)
        {
            _facingArrow.Visible = false;
        }

        if (_world is null || _facingStart.DistanceTo(screenPoint) <= FacingSlackPixels || !TryPickGround(screenPoint, out Vector2 toward))
        {
            return;
        }

        OrderMove(_facingTile, false, FacingToward(_facingTile, toward));
    }

    /// <summary>Gives up a drag under way (the selection changed, or the match ended).</summary>
    private void DropFacingDrag()
    {
        _facingDrag = false;
        if (_facingArrow is not null)
        {
            _facingArrow.Visible = false;
        }
    }

    /// <summary>The way from one tile toward another, packed for <see cref="CommandType.MoveFacing"/>; -1 when they are the same spot.</summary>
    private int FacingToward(Vector2 from, Vector2 toward)
    {
        Vector2 way = toward - from;
        if (_world is not null && _world.Wraps && Math.Abs(way.X) > _world.Grid.Width / 2f)
        {
            // Round a globe the short way.
            way.X -= Math.Sign(way.X) * _world.Grid.Width;
        }

        if (way.LengthSquared() < 0.0001f)
        {
            return -1;
        }

        way = way.Normalized();
        return SimWorld.PackFacing((int)MathF.Round(way.X * 1000f), (int)MathF.Round(way.Y * 1000f));
    }
}
