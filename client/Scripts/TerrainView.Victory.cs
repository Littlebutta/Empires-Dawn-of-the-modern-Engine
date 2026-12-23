using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The end of a match: players defeated, wonder countdowns, and the victory or defeat picture,
/// shown where and as long as the game form shows them. Empires_DMW.exe 0x760ace: when the match
/// ends for the player here, "SRMVictory Bitmap" or "SRMDefeat Bitmap" (textures\smallvictorydefeat,
/// top half for a victory, bottom half for a defeat) stands at the top of the screen for 15
/// seconds by the clock; then it goes and "You are Victorious!" or "You have been Defeated!" takes
/// the place of "GAME PAUSED" ("SRMPauseGame*") for the rest of the game, which goes on. An install
/// in another language shows the picture without words (smallvictorydefeat_noneng) with its own
/// words on it, as the "NonEng" controls do.
/// </summary>
public partial class TerrainView
{
    /// <summary>How long the picture stays before the words take its place (the original's 15000 ms).</summary>
    private const ulong EndPictureMilliseconds = 15000;

    private readonly HashSet<int> _toldDefeated = new();
    private MatchEndOverlay? _endOverlay;
    private ulong _endShownAt;
    private string _endText = string.Empty;
    private bool _toldOver;

    /// <summary>True while the player here has paused the match: "GAME PAUSED" shows at the top.</summary>
    public bool PausedByPlayer { get; set; }

    /// <summary>True once the match has ended for the player here: won, lost, or (watching) over.</summary>
    public bool MatchEndedHere => _endShownAt > 0;

    /// <summary>Looks up a text of the game by its number (the language files).</summary>
    public Func<int, string?>? GameStrings { get; set; }

    /// <summary>A line for the match chat: a player was defeated, or won.</summary>
    public event Action<string>? Announced;

    /// <summary>The name of a player as the match lists it.</summary>
    private string NameOfPlayer(int player) =>
        PlayerNames?.Invoke(player) ?? (player >= 0 && player < _objects.Players.Count ? _objects.Players[player].Name : $"Player {player}");

    /// <summary>The name of a player without the " (you)" the match's lists add to this computer's person.</summary>
    private string PlainNameOfPlayer(int player)
    {
        string name = NameOfPlayer(player);
        return name.EndsWith(" (you)", StringComparison.Ordinal) ? name[..^" (you)".Length] : name;
    }

    private string GameText(int id, string fallback) => GameStrings?.Invoke(id) is { Length: > 0 } text ? text : fallback;

    /// <summary>Forgets what was told about the last match.</summary>
    private void ResetMatchEnd()
    {
        _toldDefeated.Clear();
        _toldOver = false;
        _endShownAt = 0;
        _endText = string.Empty;
        ResetPlayerCounts();
        ResetPowerNotices();
        _endOverlay?.Clear();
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
            if (_toldDefeated.Add(player) && player != _humanPlayer)
            {
                // To the others only, as the original (0x5d4382): "Player '%s' has been defeated!"
                // (string 31814), and for one who gave up "Player %s has resigned from the game"
                // (31808, 0x506d54). The player here sees the defeat picture instead.
                Announced?.Invoke(GameText(31814, "Player '%s' has been defeated!").Replace("%s", NameOfPlayer(player), StringComparison.Ordinal));
                if (_world.HasResigned(player))
                {
                    Announced?.Invoke(GameText(31808, "Player %s has resigned from the game").Replace("%s", NameOfPlayer(player), StringComparison.Ordinal));
                }
            }
        }

        if (_world.IsOver && !_toldOver)
        {
            _toldOver = true;
            GD.Print($"Match over at {ClockText()}: {string.Join(", ", System.Linq.Enumerable.Select(_world.Victors, NameOfPlayer))} won.");
            foreach (int player in _world.Victors)
            {
                if (player != _humanPlayer)
                {
                    Announced?.Invoke(GameText(31815, "Player '%s' is victorious!").Replace("%s", NameOfPlayer(player), StringComparison.Ordinal));
                }
            }

            if (Spectating)
            {
                // Nobody here played: the words name the winner, with no picture.
                string winner = string.Join(", ", System.Linq.Enumerable.Select(_world.Victors, NameOfPlayer));
                EndHere(won: true, GameText(31815, "Player '%s' is victorious!").Replace("%s", winner, StringComparison.Ordinal), picture: false);
            }
        }

        if (_endShownAt == 0 && !Spectating && _humanPlayer > SimWorld.NeutralPlayer)
        {
            // Lost while the others play on, or won (alone or with allies) at the match's end.
            bool won = _world.IsOver && System.Linq.Enumerable.Contains(_world.Victors, _humanPlayer);
            if (won || _world.IsDefeated(_humanPlayer))
            {
                EndHere(won, won ? GameText(30401, "You are Victorious!") : GameText(30402, "You have been Defeated!"), picture: true);
            }
        }

        MatchEndOverlay overlay = EndOverlay();
        bool pictureTime = _endShownAt > 0 && Time.GetTicksMsec() - _endShownAt < EndPictureMilliseconds && _endText.Length > 0 && overlay.HasPicture;
        overlay.ShowPicture(pictureTime);

        // "GAME PAUSED" (string 30614) takes the line while the match is paused: by the player
        // here, or in a network match by anyone.
        bool paused = PausedByPlayer || (Lockstep?.PausedBy ?? 0) > 0;
        overlay.Line = paused ? GameText(30614, "GAME PAUSED") : _endShownAt > 0 && !pictureTime ? _endText : string.Empty;

        // "Seconds left until %s wins a Wonder victory: %d" (string 31282): a row for each player
        // holding a wonder, the nearest first, in the player's colour (the form's ten
        // "SRMCountdown Clock" rows).
        overlay.Rows.Clear();
        if (!_world.IsOver)
        {
            var holders = new List<(int Left, int Player)>();
            for (int player = 1; player < _objects.Players.Count; player++)
            {
                int left = _world.WonderTicksLeft(player);
                if (left >= 0)
                {
                    holders.Add((left, player));
                }
            }

            holders.Sort();
            foreach ((int left, int player) in holders)
            {
                if (overlay.Rows.Count == MatchEndOverlay.MostRows)
                {
                    break;
                }

                string text = GameText(31282, "Seconds left until %s wins a Wonder victory: %d")
                    .Replace("%s", NameOfPlayer(player), StringComparison.Ordinal)
                    .Replace("%d", (left / SimWorld.TicksPerSecond).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Trim();
                overlay.Rows.Add((text, ColourOfPlayer(player)));
            }
        }

        UpdatePowerNotices(overlay);
        overlay.RedrawIfChanged();
    }

    /// <summary>The colour a player plays in, for words about them.</summary>
    private Color ColourOfPlayer(int player) =>
        player >= 0 && player < _objects.Players.Count
            ? new Color(_objects.Players[player].Red, _objects.Players[player].Green, _objects.Players[player].Blue)
            : Colors.White;

    /// <summary>The match has ended for the player here: the picture first, then the words.</summary>
    private void EndHere(bool won, string text, bool picture)
    {
        _endShownAt = Math.Max(1UL, Time.GetTicksMsec());
        _endText = text;
        MatchEndOverlay overlay = EndOverlay();
        overlay.SetPicture(null, default, string.Empty);
        if (!picture)
        {
            return;
        }

        // The English picture has the words painted in; another language's has none, and its
        // own words go on it in the controls' font ("Tahoma 18 - Bold/Shadow").
        bool english = text == (won ? "You are Victorious!" : "You have been Defeated!");
        Texture2D? art = _textureLoader?.Invoke(english ? "smallvictorydefeat" : "smallvictorydefeat_noneng");
        if (art is not null)
        {
            // Source rectangles of the controls: x 0 to 512, y 0 to 182 (victory) or 182 to 364 (defeat).
            float scale = art.GetHeight() / 512f;
            var region = new Rect2(0f, (won ? 0f : 182f) * scale, 512f * scale, 182f * scale);
            overlay.SetPicture(art, region, english ? string.Empty : text);
        }
    }

    private MatchEndOverlay EndOverlay()
    {
        if (_endOverlay is null)
        {
            _endOverlay = new MatchEndOverlay { Name = "MatchEnd" };
            _container.AddChild(_endOverlay);
            _endOverlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }
        else if (_endOverlay.GetIndex() != _container.GetChildCount() - 1)
        {
            // Above the in-game bar and any panel opened since.
            _container.MoveChild(_endOverlay, -1);
        }

        return _endOverlay;
    }

    /// <summary>
    /// The game form's words and picture at the top of the screen, where "Scott Main Game Form"
    /// (laid out on a 1600 x 1200 screen) puts them: the victory or defeat picture
    /// ("SRMVictory Bitmap", y 0.033 to 0.185, 0.34 to 0.66 across on a 4:3 screen; kept in shape
    /// and centred on a wider one), the line "SRMPauseGame*" (y 0.071 to 0.113, the whole width,
    /// centred, white "Times New Roman48-Bold/Shadow") and the countdown rows "SRMCountdown Clock
    /// 01*" to 10 (0.469 to 0.997 across from y 0.070, right-aligned "Tahoma 16 - Bold").
    /// </summary>
    private sealed partial class MatchEndOverlay : Control
    {
        public const int MostRows = 10;
        private const float DesignHeight = 1200f;
        private const float PointsToPixels = 96f / 72f;
        private const float PictureTop = 0.033333335f;
        private const float PictureBottom = 0.185f;
        private const float LineTop = 0.07083333f;
        private const float LineBottom = 0.1125f;
        private const float RowsLeft = 0.46875f;
        private const float RowsRight = 0.996875f;
        private const float RowsTop = 0.07f;
        private const float RowStep = 0.026666667f;
        private const float RowHeight = 0.023333333f;

        // "SRM Persistent Tech UI - Countdown Timers": x 0 to 0.313, y 0.125 to 0.317, "Tahoma 30"
        // bold with a shadow, left and top; "... - Notification Msg": x 0.063 to 0.938, y 0.117
        // to 0.363, "Times New Roman 48" bold with a shadow, centred, top.
        private const float CountdownRight = 0.3125f;
        private const float CountdownTop = 0.125f;
        private const float CountdownBottom = 0.316667f;
        private const float NoticeLeft = 0.0625f;
        private const float NoticeRight = 0.9375f;
        private const float NoticeTop = 0.116667f;
        private const float NoticeBottom = 0.3625f;

        // Made on first use, on the game's thread: the start-up warm-up runs static constructors early
        // on its own thread, and a system font looks itself up in the operating system's fonts.
        private static Font? _lineFont;
        private static Font? _rowFont;

        private static Font LineFont => _lineFont ??= new SystemFont { FontNames = new[] { "Times New Roman", "Liberation Serif", "DejaVu Serif", "serif" }, FontWeight = 700 };

        private static Font RowFont => _rowFont ??= new SystemFont { FontNames = new[] { "Tahoma", "Verdana", "DejaVu Sans", "sans-serif" }, FontWeight = 700 };

        private Texture2D? _picture;
        private Rect2 _region;
        private string _pictureWords = string.Empty;
        private bool _pictureShown;
        private string _drawnKey = string.Empty;

        public MatchEndOverlay()
        {
            MouseFilter = MouseFilterEnum.Ignore;
        }

        /// <summary>The words on the line, or empty for none.</summary>
        public string Line { get; set; } = string.Empty;

        /// <summary>The countdown rows, nearest first, each in its player's colour.</summary>
        public List<(string Text, Color Colour)> Rows { get; } = new();

        /// <summary>"[%s] has employed %s" lines, oldest first, each in its user's colour.</summary>
        public List<(string Text, Color Colour)> Notices { get; } = new();

        /// <summary>The powers' countdowns at the top left, oldest first, each in its user's colour.</summary>
        public List<(string Text, Color Colour)> Countdowns { get; } = new();

        public bool HasPicture => _picture is not null;

        public void SetPicture(Texture2D? picture, Rect2 region, string words)
        {
            _picture = picture;
            _region = region;
            _pictureWords = words;
        }

        public void ShowPicture(bool shown) => _pictureShown = shown;

        public void Clear()
        {
            SetPicture(null, default, string.Empty);
            _pictureShown = false;
            Line = string.Empty;
            Rows.Clear();
            Notices.Clear();
            Countdowns.Clear();
            RedrawIfChanged();
        }

        /// <summary>Draws again only when something shown has changed (the rows change once a second).</summary>
        public void RedrawIfChanged()
        {
            var key = new System.Text.StringBuilder();
            key.Append(_pictureShown && _picture is not null ? _picture.GetRid().Id : 0UL).Append('|').Append(_region).Append('|').Append(_pictureWords).Append('|').Append(Line);
            foreach ((string text, Color colour) in Rows)
            {
                key.Append('|').Append(text).Append(colour.ToRgba32());
            }

            foreach ((string text, Color colour) in Notices)
            {
                key.Append("|n").Append(text).Append(colour.ToRgba32());
            }

            foreach ((string text, Color colour) in Countdowns)
            {
                key.Append("|c").Append(text).Append(colour.ToRgba32());
            }

            string now = key.ToString();
            if (now != _drawnKey)
            {
                _drawnKey = now;
                QueueRedraw();
            }
        }

        private int Pixels(float points) => Math.Max(8, Mathf.RoundToInt(points * PointsToPixels * Size.Y / DesignHeight));

        public override void _Draw()
        {
            Vector2 size = Size;
            if (_pictureShown && _picture is not null)
            {
                float height = (PictureBottom - PictureTop) * size.Y;
                float width = height * _region.Size.X / Math.Max(1f, _region.Size.Y);
                var place = new Rect2((size.X - width) / 2f, PictureTop * size.Y, width, height);
                DrawTextureRectRegion(_picture, place, _region);
                if (_pictureWords.Length > 0)
                {
                    Shadowed(RowFont, place, _pictureWords, HorizontalAlignment.Center, Pixels(18f), Colors.White, true);
                }
            }

            for (int row = 0; row < Rows.Count; row++)
            {
                var place = new Rect2(RowsLeft * size.X, (RowsTop + (row * RowStep)) * size.Y, (RowsRight - RowsLeft) * size.X, RowHeight * size.Y);
                Shadowed(RowFont, place, Rows[row].Text, HorizontalAlignment.Right, Pixels(16f), Rows[row].Colour, false);
            }

            if (Line.Length > 0)
            {
                var place = new Rect2(0f, LineTop * size.Y, size.X, (LineBottom - LineTop) * size.Y);
                Shadowed(LineFont, place, Line, HorizontalAlignment.Center, Pixels(48f), Colors.White, true);
            }

            // The form is laid out on a 4:3 screen: on a wider one the countdowns keep to the left
            // edge and the notices to the middle.
            float unit = Math.Min(size.Y, size.X * 0.75f);
            float formWidth = unit * 4f / 3f;
            if (Countdowns.Count > 0)
            {
                var place = new Rect2(0f, CountdownTop * unit, CountdownRight * formWidth, (CountdownBottom - CountdownTop) * unit);
                Lines(RowFont, place, Countdowns, HorizontalAlignment.Left, Pixels(30f));
            }

            if (Notices.Count > 0)
            {
                float left = ((size.X - formWidth) / 2f) + (NoticeLeft * formWidth);
                var place = new Rect2(left, NoticeTop * unit, (NoticeRight - NoticeLeft) * formWidth, (NoticeBottom - NoticeTop) * unit);
                Lines(LineFont, place, Notices, HorizontalAlignment.Center, Pixels(48f));
            }
        }

        /// <summary>Lines from the top of their place down, as many as fit, with the fonts' drop shadow.</summary>
        private void Lines(Font font, Rect2 place, List<(string Text, Color Colour)> lines, HorizontalAlignment across, int fontSize)
        {
            float height = font.GetHeight(fontSize);
            for (int line = 0; line < lines.Count; line++)
            {
                float top = place.Position.Y + (line * height);
                if (line > 0 && top + height > place.End.Y)
                {
                    break;
                }

                var row = new Rect2(place.Position.X, top, place.Size.X, height);
                Shadowed(font, row, lines[line].Text, across, fontSize, lines[line].Colour, true);
            }
        }

        /// <summary>One line of words centred up and down in its place, with the fonts' drop shadow (or a thin dark edge).</summary>
        private void Shadowed(Font font, Rect2 place, string text, HorizontalAlignment across, int fontSize, Color colour, bool shadow)
        {
            float baseline = place.Position.Y + ((place.Size.Y + font.GetAscent(fontSize) - font.GetDescent(fontSize)) / 2f);
            var at = new Vector2(place.Position.X, baseline);
            if (shadow)
            {
                float offset = Math.Max(1f, fontSize / 16f);
                DrawString(font, at + new Vector2(offset, offset), text, across, place.Size.X, fontSize, new Color(0f, 0f, 0f, 0.85f));
            }
            else
            {
                // Player colours can be dark; a thin edge keeps them readable on any ground.
                DrawStringOutline(font, at, text, across, place.Size.X, fontSize, 3, new Color(0f, 0f, 0f, 0.7f));
            }

            DrawString(font, at, text, across, place.Size.X, fontSize, colour);
        }
    }
}
