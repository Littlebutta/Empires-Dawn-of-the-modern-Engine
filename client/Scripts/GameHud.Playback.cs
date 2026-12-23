using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// The controls of a recorded game's playback, where the game form puts them: the round toggle
/// at the top right ("SRM Toggle Recorded Game Controls Button", the "textures\Network" picture),
/// and, while it is open, the panel above the small map with the five buttons of
/// "textures\but_xRecordIcons" (start again or quit, pause, slow, normal and fast), the "Show
/// FOW" and "Demo Loop" boxes and the list of players to watch. The tool tips are the game's
/// texts 33102 to 33107. The dark backing behind the panel and the gold rim on the button in use
/// are mine (the form gives none); the list of players opens below its box.
/// </summary>
public sealed partial class GameHud
{
    private const string PlaybackToggle = "SRM Toggle Recorded Game Controls Button";
    private const string PlaybackFogBox = "SRM Show Recorded Game FOW Checkbox";
    private const string PlaybackLoopBox = "SRM Loop Recorded Game Checkbox";
    private const string PlaybackPlayerBox = "SRM Select Recorded Game Player Combobox";

    private static readonly (string Control, PlaybackControl Kind, int TipId, string Tip)[] PlaybackButtons =
    {
        ("SRM Restart Recorded Game Button", PlaybackControl.Restart, 33103, "Restart or Quit"),
        ("SRM Pause Recorded Game Button", PlaybackControl.Pause, 33105, "Pause"),
        ("SRM Slow Play Recorded Game Button", PlaybackControl.Slow, 33104, "Slow Play"),
        ("SRM Play Recorded Game Button", PlaybackControl.Play, 33106, "Play"),
        ("SRM Fast Play Recorded Game Button", PlaybackControl.Fast, 33107, "Fast Play"),
    };

    private static readonly Color PlaybackGold = new(0.95f, 0.8f, 0.2f);

    /// <summary>The click areas of the playback controls; a value of -1 on the player box opens its list.</summary>
    private readonly List<(Rect2 Area, PlaybackControl Control, int Value, string Tip)> _playbackAreas = new();
    private bool _playerListOpen;
    private Rect2 _clockBox;

    /// <summary>Gives a text of the game by its number (the language files); set by the owner.</summary>
    public Func<int, string?>? GameText { get; set; }

    private string TextOf(int id, string fallback) => GameText?.Invoke(id) is { Length: > 0 } text ? text : fallback;

    private void DrawPlayback(IHudSource source)
    {
        _playbackAreas.Clear();
        if (source.HudPlayback is not { } playback)
        {
            _playerListOpen = false;
            return;
        }

        PlaybackSettings settings = playback.Settings;
        if (Find(PlaybackToggle) is { } toggle)
        {
            Rect2 area = Place(toggle.Rect);
            if (area.Intersects(_clockBox))
            {
                // The form puts it over the clock's corner; our clock box is taller, so it goes just under it.
                area.Position = new Vector2(area.Position.X, _clockBox.End.Y + 2f);
            }

            DrawPlaybackPicture(toggle, area, settings.ControlsShown);
            _playbackAreas.Add((area, PlaybackControl.Toggle, 0, TextOf(33102, "Toggle Recorded Game Controls")));
        }

        if (!settings.ControlsShown)
        {
            _playerListOpen = false;
            return;
        }

        // A dark backing behind the panel, so its icons and words read over any ground.
        Rect2? panel = null;
        foreach ((string name, _, _, _) in PlaybackButtons)
        {
            panel = Merge(panel, Find(name));
        }

        panel = Merge(Merge(Merge(panel, Find(PlaybackFogBox)), Find(PlaybackLoopBox)), Find(PlaybackPlayerBox));
        if (panel is { } backing)
        {
            Rect2 behind = backing.Grow(Mathf.Max(3f, backing.Size.Y * 0.04f));
            DrawRect(behind, new Color(0f, 0f, 0f, 0.55f));
            DrawRect(behind, new Color(PlaybackGold, 0.6f), false, 1f);
            _solid.Add(behind);
        }

        PlaybackControl active = settings.Paused ? PlaybackControl.Pause
            : settings.Speed == PlaybackSettings.SlowSpeed ? PlaybackControl.Slow
            : settings.Speed == PlaybackSettings.FastSpeed ? PlaybackControl.Fast
            : PlaybackControl.Play;
        foreach ((string name, PlaybackControl kind, int tipId, string tip) in PlaybackButtons)
        {
            if (Find(name) is { } button)
            {
                Rect2 area = Place(button.Rect);
                DrawPlaybackPicture(button, area, kind == active);
                _playbackAreas.Add((area, kind, 0, TextOf(tipId, tip)));
            }
        }

        DrawPlaybackBox(Find(PlaybackFogBox), TextOf(33108, "Show FOW"), settings.ShowFog, PlaybackControl.Fog);
        DrawPlaybackBox(Find(PlaybackLoopBox), TextOf(33109, "Demo Loop"), settings.Loop, PlaybackControl.Loop);
        DrawPlayerList(Find(PlaybackPlayerBox), playback);
    }

    private Rect2? Merge(Rect2? so, UiControl? control)
    {
        if (control is null)
        {
            return so;
        }

        Rect2 area = Place(control.Rect);
        return so is { } before ? before.Merge(area) : area;
    }

    /// <summary>A button's part of its picture; lighter under the pointer, with a gold rim while it is the one in use.</summary>
    private void DrawPlaybackPicture(UiControl control, Rect2 area, bool inUse)
    {
        Texture2D? picture = control.Texture.Length > 0 ? TextureOf(UiControl.TextureName(control.Texture)) : null;
        bool hover = area.HasPoint(_pointer);
        if (picture is not null)
        {
            (int left, int right, int top, int bottom) = control.Source;
            Rect2 part = right > left && bottom > top ? new Rect2(left, top, right - left, bottom - top) : new Rect2(Vector2.Zero, picture.GetSize());
            // The pictures keep their shape inside the place the form gives them.
            float scale = Mathf.Min(area.Size.X / part.Size.X, area.Size.Y / part.Size.Y);
            Vector2 size = part.Size * scale;
            var place = new Rect2(area.Position + ((area.Size - size) / 2f), size);
            bool pressed = hover && Input.IsMouseButtonPressed(MouseButton.Left);
            Color tint = pressed ? new Color(0.8f, 0.8f, 0.8f) : hover || inUse ? new Color(1.2f, 1.2f, 1.2f) : new Color(0.85f, 0.85f, 0.85f);
            DrawTextureRectRegion(picture, place, part, tint);
        }

        if (inUse)
        {
            DrawRect(area.Grow(1f), PlaybackGold, false, 2f);
        }

        _solid.Add(area);
    }

    /// <summary>A check box: a gold square, filled while ticked, and its words in white.</summary>
    private void DrawPlaybackBox(UiControl? control, string text, bool ticked, PlaybackControl kind)
    {
        if (control is null)
        {
            return;
        }

        Rect2 area = Place(control.Rect);
        bool hover = area.HasPoint(_pointer);
        float side = Mathf.Round(area.Size.Y * 0.55f);
        var box = new Rect2(area.Position.X + 2f, area.Position.Y + ((area.Size.Y - side) / 2f), side, side);
        DrawRect(box, new Color(0.03f, 0.03f, 0.02f, 0.95f));
        DrawRect(box, PlaybackGold, false, 2f);
        if (ticked)
        {
            DrawRect(box.Grow(-Mathf.Max(2f, side * 0.25f)), PlaybackGold);
        }

        UiFont? font = _findFont(control.FontId);
        Font face = _fontFor(font);
        float textLeft = box.End.X + Mathf.Max(4f, side * 0.4f);
        float width = area.End.X - textLeft;
        int size = Math.Max(8, Mathf.RoundToInt(Mathf.Min((font?.Size ?? 12) * PointsToPixels * Unit / DesignHeight, area.Size.Y * 0.68f)));
        float baseline = area.Position.Y + ((area.Size.Y + face.GetAscent(size) - face.GetDescent(size)) / 2f);
        Color ink = hover ? new Color(0.93f, 0.79f, 0.03f) : Colors.White;
        DrawString(face, new Vector2(textLeft + 1f, baseline + 1f), text, HorizontalAlignment.Left, width, size, new Color(0f, 0f, 0f, 0.8f));
        DrawString(face, new Vector2(textLeft, baseline), text, HorizontalAlignment.Left, width, size, ink);
        _solid.Add(area);
        _playbackAreas.Add((area, kind, 0, string.Empty));
    }

    /// <summary>The box naming the watched player; a click opens the list of players below it.</summary>
    private void DrawPlayerList(UiControl? control, HudPlayback playback)
    {
        if (control is null || playback.Players.Count == 0)
        {
            _playerListOpen = false;
            return;
        }

        Rect2 area = Place(control.Rect);
        UiFont? font = _findFont(control.FontId);
        Font face = _fontFor(font);
        int size = Math.Max(8, Mathf.RoundToInt(Mathf.Min((font?.Size ?? 12) * PointsToPixels * Unit / DesignHeight, area.Size.Y * 0.62f)));

        void Row(Rect2 row, (int Player, string Name, Color Color) player, bool lit)
        {
            DrawRect(row, lit ? new Color(0f, 0f, 1f, 0.75f) : new Color(0.04f, 0.035f, 0.025f, 0.92f));
            float swatch = Mathf.Round(row.Size.Y * 0.5f);
            var colour = new Rect2(row.Position.X + 4f, row.Position.Y + ((row.Size.Y - swatch) / 2f), swatch, swatch);
            DrawRect(colour, player.Color);
            DrawRect(colour, Colors.Black, false, 1f);
            float left = colour.End.X + 5f;
            float width = row.End.X - left - (row.Size.Y * 0.7f);

            // A long name is written smaller rather than cut.
            int fit = size;
            float wide = face.GetStringSize(player.Name, HorizontalAlignment.Left, -1f, size).X;
            if (wide > width && wide > 0f)
            {
                fit = Math.Max(7, Mathf.FloorToInt(size * width / wide));
            }

            float baseline = row.Position.Y + ((row.Size.Y + face.GetAscent(fit) - face.GetDescent(fit)) / 2f);
            DrawString(face, new Vector2(left + 1f, baseline + 1f), player.Name, HorizontalAlignment.Left, width, fit, new Color(0f, 0f, 0f, 0.8f));
            DrawString(face, new Vector2(left, baseline), player.Name, HorizontalAlignment.Left, width, fit, Colors.White);
        }

        (int Player, string Name, Color Color) watched = playback.Players[0];
        foreach ((int Player, string Name, Color Color) player in playback.Players)
        {
            if (player.Player == playback.Watched)
            {
                watched = player;
            }
        }

        Row(area, watched, false);
        DrawRect(area, PlaybackGold, false, 1f);

        // A small arrow at the right end says the box opens.
        float arrow = area.Size.Y * 0.28f;
        var tip = new Vector2(area.End.X - (area.Size.Y * 0.45f), area.Position.Y + (area.Size.Y * 0.62f));
        DrawColoredPolygon(new[] { tip, tip + new Vector2(-arrow, -arrow), tip + new Vector2(arrow, -arrow) }, area.HasPoint(_pointer) ? new Color(0.93f, 0.79f, 0.03f) : PlaybackGold);
        _solid.Add(area);
        _playbackAreas.Add((area, PlaybackControl.Player, -1, string.Empty));
        if (!_playerListOpen)
        {
            return;
        }

        // The list: one row a player, below the box, or above it where the screen ends.
        float rowHeight = area.Size.Y;
        float height = rowHeight * playback.Players.Count;
        float top = area.End.Y + height <= _size.Y ? area.End.Y : area.Position.Y - height;
        for (int i = 0; i < playback.Players.Count; i++)
        {
            var row = new Rect2(area.Position.X, top + (i * rowHeight), area.Size.X, rowHeight);
            Row(row, playback.Players[i], row.HasPoint(_pointer));
            _playbackAreas.Add((row, PlaybackControl.Player, playback.Players[i].Player, string.Empty));
        }

        DrawRect(new Rect2(area.Position.X, top, area.Size.X, height), PlaybackGold, false, 1f);

        // While the list is open, a click anywhere closes it.
        _solid.Add(new Rect2(Vector2.Zero, _size));
    }

    /// <summary>A left click on the playback controls; true when it landed on one (or closed the list).</summary>
    private bool PressPlayback(Vector2 at)
    {
        if (Source is null)
        {
            return false;
        }

        // The list's rows come last and lie over whatever is below them.
        for (int i = _playbackAreas.Count - 1; i >= 0; i--)
        {
            (Rect2 area, PlaybackControl control, int value, _) = _playbackAreas[i];
            if (!area.HasPoint(at))
            {
                continue;
            }

            if (control == PlaybackControl.Player && value < 0)
            {
                _playerListOpen = !_playerListOpen;
                return true;
            }

            _playerListOpen = false;
            Source.HudPlaybackPress(control, value);
            return true;
        }

        if (_playerListOpen)
        {
            _playerListOpen = false;
            return true;
        }

        return false;
    }

    /// <summary>The tool tip of a playback control under the pointer; null when none is.</summary>
    private string? PlaybackTip(Vector2 at)
    {
        foreach ((Rect2 area, _, _, string tip) in _playbackAreas)
        {
            if (area.HasPoint(at) && tip.Length > 0)
            {
                return tip;
            }
        }

        return null;
    }
}
