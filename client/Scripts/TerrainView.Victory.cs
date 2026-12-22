using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>The end of a match: players defeated, wonder countdowns, and the victory or defeat banner.</summary>
public partial class TerrainView
{
    private readonly HashSet<int> _toldDefeated = new();
    private Label? _endBanner;
    private Label? _wonderLabel;
    private bool _toldOver;

    /// <summary>Looks up a text of the game by its number (the language files).</summary>
    public Func<int, string?>? GameStrings { get; set; }

    /// <summary>A line for the match chat: a player was defeated, or won.</summary>
    public event Action<string>? Announced;

    /// <summary>The name of a player as the match lists it.</summary>
    private string NameOfPlayer(int player) =>
        PlayerNames?.Invoke(player) ?? (player >= 0 && player < _objects.Players.Count ? _objects.Players[player].Name : $"Player {player}");

    private string GameText(int id, string fallback) => GameStrings?.Invoke(id) is { Length: > 0 } text ? text : fallback;

    /// <summary>Forgets what was told about the last match.</summary>
    private void ResetMatchEnd()
    {
        _toldDefeated.Clear();
        _toldOver = false;
        ResetPlayerCounts();
        if (_endBanner is not null)
        {
            _endBanner.Visible = false;
        }

        if (_wonderLabel is not null)
        {
            _wonderLabel.Visible = false;
        }
    }

    /// <summary>Each frame: tells of defeats and the winner, and counts down wonder victories.</summary>
    private void UpdateMatchEnd()
    {
        if (_world is null)
        {
            return;
        }

        foreach (int player in _world.DefeatedPlayers)
        {
            if (_toldDefeated.Add(player))
            {
                // "Player '%s' has been defeated!" (string 31814).
                Announced?.Invoke(GameText(31814, "Player '%s' has been defeated!").Replace("%s", NameOfPlayer(player), StringComparison.Ordinal));
            }
        }

        if (_world.IsOver && !_toldOver)
        {
            _toldOver = true;
            GD.Print($"Match over at {ClockText()}: {string.Join(", ", System.Linq.Enumerable.Select(_world.Victors, NameOfPlayer))} won.");
            foreach (int player in _world.Victors)
            {
                Announced?.Invoke(GameText(31815, "Player '%s' is victorious!").Replace("%s", NameOfPlayer(player), StringComparison.Ordinal));
            }

            bool won = false;
            foreach (int player in _world.Victors)
            {
                won |= player == _humanPlayer;
            }

            if (Spectating)
            {
                // Nobody here played: the banner names the winner.
                string winner = string.Join(", ", System.Linq.Enumerable.Select(_world.Victors, NameOfPlayer));
                ShowEndBanner(GameText(31815, "Player '%s' is victorious!").Replace("%s", winner, StringComparison.Ordinal), true);
            }
            else
            {
                ShowEndBanner(won ? GameText(30401, "You are Victorious!") : GameText(30402, "You have been Defeated!"), won);
            }
        }

        // "Seconds left until %s wins a Wonder victory: %d" (string 31282), for the nearest one.
        int nearest = int.MaxValue;
        int holder = -1;
        for (int player = 1; player < _objects.Players.Count; player++)
        {
            int left = _world.WonderTicksLeft(player);
            if (left >= 0 && left < nearest)
            {
                nearest = left;
                holder = player;
            }
        }

        if (holder > 0 && !_world.IsOver)
        {
            _wonderLabel ??= MakeEndLabel(20, 84);
            _wonderLabel.Visible = true;
            _wonderLabel.Text = GameText(31282, "Seconds left until %s wins a Wonder victory: %d")
                .Replace("%s", NameOfPlayer(holder), StringComparison.Ordinal)
                .Replace("%d", (nearest / SimWorld.TicksPerSecond).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Trim();
        }
        else if (_wonderLabel is not null)
        {
            _wonderLabel.Visible = false;
        }
    }

    private void ShowEndBanner(string text, bool won)
    {
        _endBanner ??= MakeEndLabel(54, 0);
        _endBanner.SetAnchorsPreset(Control.LayoutPreset.Center);
        _endBanner.GrowHorizontal = Control.GrowDirection.Both;
        _endBanner.GrowVertical = Control.GrowDirection.Both;
        _endBanner.AddThemeColorOverride("font_color", won ? new Color(0.98f, 0.84f, 0.25f) : new Color(0.9f, 0.25f, 0.2f));
        _endBanner.Text = text;
        _endBanner.Visible = true;
    }

    private Label MakeEndLabel(int size, float top)
    {
        var label = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        label.OffsetTop = top;
        label.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.35f));
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", size / 4);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeFontOverride("font", new SystemFont { FontNames = new[] { "Times New Roman", "Liberation Serif", "serif" }, FontWeight = 700 });
        AddChild(label);
        return label;
    }
}
