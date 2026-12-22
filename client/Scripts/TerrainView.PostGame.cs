using System;
using System.Linq;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The Post Game Statistics screen's figures from the match, and the keys and clicks of the
/// player at this computer, which the screen's "Hot Keys Pressed", "Mouse Clicks" and "Player
/// Speed" count.
/// </summary>
public partial class TerrainView
{
    private int _hotKeysPressed;
    private int _mouseClicks;

    /// <summary>Counts the keys and clicks of the player at this computer while a match is played (never handles them).</summary>
    public override void _Input(InputEvent inputEvent)
    {
        if (_world is null || _humanPlayer <= SimWorld.NeutralPlayer || Replaying || !IsVisibleInTree())
        {
            return;
        }

        switch (inputEvent)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right }:
                _mouseClicks++;
                break;
            case InputEventKey { Pressed: true, Echo: false } key
                when key.Keycode is not (Key.Shift or Key.Ctrl or Key.Alt or Key.Meta or Key.Capslock)
                    && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit):
                // Typing a chat line is not a hot key.
                _hotKeysPressed++;
                break;
        }
    }

    /// <summary>Starts the counts of keys and clicks again for a new match.</summary>
    private void ResetPlayerCounts()
    {
        _hotKeysPressed = 0;
        _mouseClicks = 0;
    }

    /// <summary>
    /// The Post Game Statistics screen for the match on show, taken now (call it before the match
    /// is left); null when no match is running.
    /// </summary>
    /// <param name="loadTexture">A texture of the install by name, for the gold stars.</param>
    public PostGameStatistics? PostGameHost(Func<string, Texture2D?> loadTexture)
    {
        if (_world is null)
        {
            return null;
        }

        int count = _world.PlayerCount > 0 ? _world.PlayerCount : _objects.Players.Count - 1;
        if (count < 1)
        {
            return null;
        }

        // A playback has nobody's keys and clicks to show: those columns read N/A for all.
        PostGameReport report = PostGameReport.Create(_world, Enumerable.Range(1, count), PlayingBack ? -1 : _humanPlayer, _hotKeysPressed, _mouseClicks);
        // Whoever only watched sees the victory picture; a player who left before winning, the defeat one.
        bool victory = _humanPlayer <= SimWorld.NeutralPlayer || _world.Victors.Contains(_humanPlayer);
        return new PostGameStatistics(
            report,
            NameOfPlayer,
            player => _objects is not null && player >= 0 && player < _objects.Players.Count
                ? new Color(_objects.Players[player].Red, _objects.Players[player].Green, _objects.Players[player].Blue)
                : Colors.White,
            id => GameStrings?.Invoke(id),
            loadTexture,
            victory);
    }
}
