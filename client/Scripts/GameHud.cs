using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The original game's in-game bar, drawn over a match from the game's own "Scott Main Game
/// Form": its panel art, the places of the resource numbers, the unit box, the button places and
/// the small map all come from the installed game's tables. The form was laid out for a 4:3
/// screen; on wider screens the left part stays at the left edge, the small map at the right
/// edge, and the bottom bar is filled in between, so nothing is stretched.
/// </summary>
public sealed partial class GameHud : Control
{
    private const float DesignWidth = 1600f;
    private const float DesignHeight = 1200f;
    private const float PointsToPixels = 96f / 72f;
    private const string PanelTexture = "uib_xcbackground_06t";
    private const int FrameKind = 101;

    private enum Side
    {
        Left,
        Centre,
        Right,
    }

    private static readonly (string Control, ResourceKind Kind)[] ResourceControls =
    {
        ("SRMResource Food", ResourceKind.Food),
        ("SRMResource Wood", ResourceKind.Wood),
        ("SRMResource Gold", ResourceKind.Gold),
        ("SRMResource Stone", ResourceKind.Stone),
    };

    private readonly List<UiBackground> _backgrounds = new();
    private readonly Dictionary<string, UiControl> _controls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Texture2D?> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<int, UiFont?> _findFont;
    private readonly Func<UiFont?, Font> _fontFor;
    private readonly Func<string, Texture2D?> _loadTexture;
    private readonly List<Rect2> _solid = new();
    private readonly List<(Rect2 Area, int Index)> _buttonAreas = new();
    private readonly List<(Vector2 Tile, Color Color, bool Building)> _dots = new();
    private IReadOnlyList<HudButton> _buttons = Array.Empty<HudButton>();
    private Rect2 _mapArea;
    private Rect2 _menuArea;
    private Rect2 _idleArea;
    private readonly List<(string? Icon, float Health)> _selectedUnits = new();
    private readonly List<Rect2> _unitAreas = new();
    private readonly List<(string? Icon, string Name, float Progress)> _queue = new();
    private readonly List<(Rect2 Area, string Tip)> _queueAreas = new();
    private readonly List<(Rect2 Area, string Tip)> _storedAreas = new();
    private readonly List<(string? Icon, string Name, float Health, float Fuel)> _hangar = new();
    private readonly List<(Rect2 Area, string Tip)> _hangarAreas = new();
    private Rect2 _speedArea;

    /// <summary>
    /// Whether the clock box (match time and speed) shows; F11 turns it on and off for the rest of
    /// the session, as the original's game clock key does (EEUIEMGToggleGameClock, 0x759f10). The
    /// original starts with it off; ours starts on, since the speed is changed there too.
    /// </summary>
    public static bool ClockShown { get; set; } = true;
    private Vector2 _pointer = new(-1f, -1f);
    private bool _draggingMap;

    /// <summary>Builds the bar from the controls and backgrounds of the game's in-game form.</summary>
    public GameHud(
        IReadOnlyList<UiBackground> backgrounds,
        IReadOnlyList<UiControl> controls,
        Func<int, UiFont?> findFont,
        Func<UiFont?, Font> fontFor,
        Func<string, Texture2D?> loadTexture)
    {
        _findFont = findFont;
        _fontFor = fontFor;
        _loadTexture = loadTexture;
        foreach (UiBackground background in backgrounds)
        {
            if (background.Kind != FrameKind && !background.Rect.IsEmpty)
            {
                _backgrounds.Add(background);
            }
        }

        _backgrounds.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Index.CompareTo(b.Index));
        foreach (UiControl control in controls)
        {
            _controls.TryAdd(control.Name.TrimEnd('*', ' '), control);
        }

        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
    }

    /// <summary>The match the bar shows.</summary>
    public IHudSource? Source { get; set; }

    /// <summary>The letters of the nation in the names of the game's panel textures ("e" for England).</summary>
    public string NationCode { get; set; } = "e";

    /// <summary>The age part of those names: "06" for the medieval nations, "09" for the modern ones.</summary>
    public string NationAge { get; set; } = "06";

    /// <summary>The name of the human player's nation.</summary>
    public string NationName { get; set; } = string.Empty;

    /// <summary>Gives the name of an epoch by its number; set by the owner.</summary>
    public Func<int, string>? EpochName { get; set; }

    /// <summary>Raised when the options button of the bar is clicked.</summary>
    public event Action? MenuPressed;

    /// <summary>Raised when the alliance button beside the small map is clicked.</summary>
    public event Action? DiplomacyPressed;

    private Rect2 _allyArea;
    private readonly List<(Vector2 Tile, Color Color, float Age)> _flares = new();
    private Rect2 _flareArea;

    /// <summary>How many of the form's backgrounds found their texture at the last draw; for automated checks.</summary>
    public int DrawnPanels { get; private set; }

    public override void _Process(double delta)
    {
        _size = Size;
        bool show = Source?.HudActive ?? false;
        if (Visible != show)
        {
            Visible = show;
        }

        if (show)
        {
            QueueRedraw();
        }
    }

    /// <summary>Only the panels and buttons take the mouse; everywhere else the click goes to the map.</summary>
    public override bool _HasPoint(Vector2 point)
    {
        if (_draggingMap)
        {
            return true;
        }

        foreach (Rect2 area in _solid)
        {
            if (area.HasPoint(point))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Separates a button's short tip from its help text in the tooltip string.</summary>
    private const char HelpMark = '\u001f';

    /// <summary>Separates a tip from the key that does the same, which is shown after it in green as the game does ("(B)").</summary>
    private const char KeyMark = '\u001e';

    /// <summary>The key of one of the game's commands that work everywhere, as the game writes it ("(Tab)"); empty when it has none.</summary>
    public Func<string, string>? KeyText { get; set; }

    /// <summary>A tip with the key of a command of the key table after it.</summary>
    private string WithKey(string tip, string commandName) =>
        KeyText?.Invoke(commandName) is { Length: > 0 } key ? $"{tip}{KeyMark}{key}" : tip;

    private static readonly System.Text.RegularExpressions.Regex HelpCode = new(
        @"/t\[(?<texture>[^\]]*)\]|/co(?<preset>\d+)|/fb|/fn|/r(?<r>\d+)/g(?<g>\d+)/b(?<b>\d+)|\\n|\n|/[a-z]+\d*(\[\])?",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The pop-up for a button: its name and cost, then the game's own help text with its codes
    /// read (pictures such as the bullets, bold labels, colours). The frame and colours are mine.
    /// </summary>
    public override GodotObject? _MakeCustomTooltip(string forText)
    {
        if (string.IsNullOrEmpty(forText))
        {
            return null;
        }

        string[] parts = forText.Split(HelpMark, 2);
        var text = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(parts.Length > 1 ? 360f : 0f, 0f),
        };
        if (parts.Length == 1)
        {
            text.AutowrapMode = TextServer.AutowrapMode.Off;
        }

        Font bold = _fontFor(null);
        text.AddThemeColorOverride("default_color", new Color(0.95f, 0.92f, 0.85f));
        string[] keyed = parts[0].Split(KeyMark, 2);
        text.PushColor(new Color(1f, 0.86f, 0.45f));
        text.AddText(keyed[0]);
        text.Pop();
        if (keyed.Length > 1)
        {
            // The key in green, as the game's tips write it (/r0/g255/b0/hotkey).
            text.PushColor(new Color(0f, 1f, 0f));
            text.AddText(" " + keyed[1]);
            text.Pop();
        }
        if (parts.Length > 1)
        {
            text.Newline();
            AddGameText(text, parts[1], bold);
        }

        var frame = new PanelContainer();
        frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.07f, 0.05f, 0.92f),
            BorderColor = new Color(0.7f, 0.58f, 0.3f),
            BorderWidthBottom = 1,
            BorderWidthTop = 1,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 6,
            ContentMarginBottom = 6,
        });
        frame.AddChild(text);
        return frame;
    }

    /// <summary>Writes the game's coded help text into a label.</summary>
    private void AddGameText(RichTextLabel label, string coded, Font bold)
    {
        int at = 0;
        int colours = 0;
        bool inBold = false;
        foreach (System.Text.RegularExpressions.Match code in HelpCode.Matches(coded))
        {
            if (code.Index > at)
            {
                label.AddText(coded[at..code.Index]);
            }

            at = code.Index + code.Length;
            string value = code.Value;
            if (code.Groups["texture"].Success)
            {
                string name = code.Groups["texture"].Value;
                int slash = name.LastIndexOfAny(new[] { '\\', '/' });
                Texture2D? picture = TextureOf((slash >= 0 ? name[(slash + 1)..] : name).ToLowerInvariant());
                if (picture is not null)
                {
                    label.AddImage(picture, 12, 12);
                    label.AddText(" ");
                }
            }
            else if (code.Groups["preset"].Success)
            {
                for (; colours > 0; colours--)
                {
                    label.Pop();
                }

                if (code.Groups["preset"].Value != "0")
                {
                    label.PushColor(new Color(1f, 0.86f, 0.45f));
                    colours++;
                }
            }
            else if (code.Groups["r"].Success)
            {
                label.PushColor(new Color(
                    int.Parse(code.Groups["r"].Value, System.Globalization.CultureInfo.InvariantCulture) / 255f,
                    int.Parse(code.Groups["g"].Value, System.Globalization.CultureInfo.InvariantCulture) / 255f,
                    int.Parse(code.Groups["b"].Value, System.Globalization.CultureInfo.InvariantCulture) / 255f));
                colours++;
            }
            else if (value == "/fb" && !inBold)
            {
                for (; colours > 0; colours--)
                {
                    label.Pop();
                }

                label.PushColor(new Color(1f, 0.86f, 0.45f));
                colours++;
                inBold = true;
            }
            else if (value == "/fn" && inBold)
            {
                if (colours > 0)
                {
                    label.Pop();
                    colours--;
                }

                inBold = false;
            }
            else if (value is "\\n" or "\n")
            {
                for (; colours > 0; colours--)
                {
                    label.Pop();
                }

                inBold = false;
                label.Newline();
            }
        }

        if (at < coded.Length)
        {
            label.AddText(coded[at..]);
        }

        for (; colours > 0; colours--)
        {
            label.Pop();
        }
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        if (_question is not null)
        {
            return string.Empty;
        }

        if (PlaybackTip(atPosition) is { } playbackTip)
        {
            return playbackTip;
        }

        foreach ((Rect2 area, int index) in _buttonAreas)
        {
            if (area.HasPoint(atPosition) && index < _buttons.Count)
            {
                HudButton button = _buttons[index];
                string tip = button.Key > 0 ? $"{button.Tip}{KeyMark}{DirectInputKeys.Text(button.Key)}" : button.Tip;
                // The long description only with "Advanced Help" ticked (Basic Help leaves it out).
                return button.Help.Length > 0 && GameSettings.AdvancedHelp ? $"{tip}{HelpMark}{button.Help}" : tip;
            }
        }

        foreach ((Rect2 area, string tip) in _storedAreas)
        {
            if (area.HasPoint(atPosition))
            {
                return tip;
            }
        }

        foreach ((Rect2 area, string tip) in _queueAreas)
        {
            if (area.HasPoint(atPosition))
            {
                return tip;
            }
        }

        foreach ((Rect2 area, string tip) in _hangarAreas)
        {
            if (area.HasPoint(atPosition))
            {
                return tip;
            }
        }

        if (_menuArea.HasPoint(atPosition))
        {
            return "Game menu (Escape)";
        }

        if (_speedArea.HasPoint(atPosition))
        {
            return "Game speed: click for the next speed, or press + and -";
        }

        return _idleArea.HasPoint(atPosition) ? WithKey("Select a citizen with nothing to do", "Citizen Select")
            : _allyArea.HasPoint(atPosition) ? WithKey("Alliance and Tribute", "Alliances & Tribute screen")
            : _flareArea.HasPoint(atPosition) ? WithKey("Fire a flare: click the map or the small map", "Flare")
            : string.Empty;
    }

    public override void _GuiInput(InputEvent inputEvent)
    {
        if (Source is null)
        {
            return;
        }

        if (inputEvent is InputEventMouseMotion motion)
        {
            _pointer = motion.Position;
            if (_draggingMap)
            {
                Source.HudLookAt(MapTileAt(motion.Position));
            }

            AcceptEvent();
            return;
        }

        if (inputEvent is not InputEventMouseButton button)
        {
            return;
        }

        AcceptEvent();
        if (_question is not null)
        {
            // A question over the match takes the clicks until it is answered.
            if (button.ButtonIndex == MouseButton.Left && button.Pressed)
            {
                PressQuestion(button.Position);
            }

            return;
        }

        if (button.ButtonIndex == MouseButton.Right && button.Pressed && _mapArea.HasPoint(button.Position))
        {
            // A right-click on the small map orders the selected units there, as on the map itself.
            Source.HudOrderAt(MapTileAt(button.Position));
            return;
        }

        if (button.ButtonIndex == MouseButton.Right && button.Pressed)
        {
            // A right-click on an action button turns its Autoattack on or off.
            foreach ((Rect2 area, int index) in _buttonAreas)
            {
                if (area.HasPoint(button.Position))
                {
                    Source.HudAltPress(index);
                    return;
                }
            }
        }

        if (button.ButtonIndex != MouseButton.Left)
        {
            return;
        }

        if (!button.Pressed)
        {
            _draggingMap = false;
            return;
        }

        if (PressPlayback(button.Position))
        {
            return;
        }

        foreach ((Rect2 area, int index) in _buttonAreas)
        {
            if (area.HasPoint(button.Position))
            {
                if (index < _buttons.Count && _buttons[index].Enabled)
                {
                    Source.HudPress(index);
                }

                return;
            }
        }

        for (int i = 0; i < _storedAreas.Count; i++)
        {
            if (_storedAreas[i].Area.HasPoint(button.Position))
            {
                Source.HudUseStored(i);
                return;
            }
        }

        for (int i = 0; i < _queueAreas.Count; i++)
        {
            if (_queueAreas[i].Area.HasPoint(button.Position))
            {
                Source.HudCancelQueued(i);
                return;
            }
        }

        for (int i = 0; i < _hangarAreas.Count; i++)
        {
            if (_hangarAreas[i].Area.HasPoint(button.Position))
            {
                Source.HudLaunch(i);
                return;
            }
        }

        for (int i = 0; i < _unitAreas.Count; i++)
        {
            if (_unitAreas[i].HasPoint(button.Position))
            {
                Source.HudSelectOnly(i);
                return;
            }
        }

        if (_mapArea.HasPoint(button.Position) && Source.HudFlareMode)
        {
            Source.HudFlareAt(MapTileAt(button.Position));
        }
        else if (_mapArea.HasPoint(button.Position))
        {
            _draggingMap = true;
            Source.HudLookAt(MapTileAt(button.Position));
        }
        else if (_allyArea.HasPoint(button.Position))
        {
            DiplomacyPressed?.Invoke();
        }
        else if (_flareArea.HasPoint(button.Position))
        {
            Source.HudStartFlare();
        }
        else if (_menuArea.HasPoint(button.Position))
        {
            MenuPressed?.Invoke();
        }
        else if (_idleArea.HasPoint(button.Position))
        {
            Source.HudSelectIdleCitizen();
        }
        else if (_speedArea.HasPoint(button.Position))
        {
            Source.HudNextSpeed();
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseExit)
        {
            _pointer = new Vector2(-1f, -1f);
        }
    }

    public override void _Draw()
    {
        IHudSource? source = Source;
        if (source is null || !source.HudActive)
        {
            return;
        }

        _size = Size;
        _solid.Clear();
        _buttonAreas.Clear();
        _unitAreas.Clear();
        _queueAreas.Clear();
        _storedAreas.Clear();
        _hangarAreas.Clear();
        DrawPanels();
        DrawNumbers(source);
        DrawSelection(source);
        DrawSelectedUnits(source);
        DrawButtons(source);
        DrawMap(source);
        DrawSideButtons(source);
        _clockBox = default;
        DrawClock(source);
        DrawStored(source);
        DrawPlayback(source);
        DrawQuestion();
    }

    /// <summary>
    /// Researched innovations and projects waiting to be used, where the game form puts them: the
    /// "SRMOneTimeUse Button 001" to "032" places, eight along the top left, then eight along the
    /// top right, then a second row of each, with how many there are. Past 32 the rows go on
    /// down. (The power countdowns start just under the second row.)
    /// </summary>
    private void DrawStored(IHudSource source)
    {
        IReadOnlyList<HudButton> stored = source.HudStored;
        float size = Mathf.Round(Unit * 0.06f);
        for (int i = 0; i < stored.Count; i++)
        {
            HudButton item = stored[i];
            Rect2 area = StoredArea(i) ?? new Rect2(8f, 8f + (i * (size + 6f)), size, size);
            bool chosen = item.Progress >= 0f;
            bool hover = area.HasPoint(_pointer);
            DrawRect(area, new Color(0.08f, 0.07f, 0.06f, 0.85f));
            Texture2D? picture = item.Icon is null ? null : TextureOf(item.Icon);
            if (picture is not null)
            {
                DrawTextureRect(picture, Fit(area.Grow(-2f), picture.GetSize()), false, hover ? new Color(1.25f, 1.25f, 1.15f) : Colors.White);
            }
            else
            {
                DrawMultilineString(_fontFor(null), new Vector2(area.Position.X + 2f, area.Position.Y + 12f), item.Name, HorizontalAlignment.Center, size - 4f, 9, 4, Colors.White);
            }

            DrawRect(area, chosen ? new Color(0.3f, 1f, 0.35f) : hover ? new Color(0.95f, 0.8f, 0.2f) : new Color(0.55f, 0.42f, 0.28f), false, chosen || hover ? 2f : 1f);
            if (item.Queued > 1)
            {
                Font face = _fontFor(null);
                int textSize = Math.Max(9, Mathf.RoundToInt(size * 0.28f));
                string text = item.Queued.ToString(CultureInfo.InvariantCulture);
                var at = new Vector2(area.Position.X + 3f, area.End.Y - 3f);
                DrawString(face, at + Vector2.One, text, HorizontalAlignment.Left, -1f, textSize, Colors.Black);
                DrawString(face, at, text, HorizontalAlignment.Left, -1f, textSize, new Color(1f, 0.9f, 0.3f));
            }

            _storedAreas.Add((area, item.Tip));
            _solid.Add(area);
        }
    }

    /// <summary>The place of the stored item at <paramref name="index"/>, from the game form; null without the form.</summary>
    private Rect2? StoredArea(int index)
    {
        int row = index / 16;
        int column = index % 16;
        if (Find($"SRMOneTimeUse Button {((row % 2) * 16) + column + 1:000}") is not { } slot)
        {
            return null;
        }

        // The first eight of a row hang from the left edge, the other eight from the right.
        Rect2 area = Place(slot.Rect, column < 8 ? Side.Left : Side.Right);
        float rows = (row / 2) * 2 * (slot.Rect.Bottom - slot.Rect.Top) * Unit;
        return new Rect2(area.Position + new Vector2(0f, rows), area.Size);
    }

    /// <summary>The height in pixels that one whole form height takes: the window's, or less on a screen narrower than 4:3.</summary>
    private float Unit => Mathf.Min(_size.Y, _size.X * 3f / 4f);

    /// <summary>
    /// The bar's size, read from the engine once a frame: every placed control asks for it, and
    /// each read crosses into the engine (5% of a busy frame went on reading it).
    /// </summary>
    private Vector2 _size;

    /// <summary>Where the bottom bar is cut on a wide screen, as a share of the form's width.</summary>
    private const float BarCut = 0.648f;

    private static Side SideOf(UiRect rect)
    {
        if (rect.Top < 0.5f)
        {
            return rect.Left >= 0.75f ? Side.Right : rect.Right <= 0.3f ? Side.Left : Side.Centre;
        }

        // The bottom bar is cut after the stone slot: food, wood, gold, the emblem and stone stay
        // with the unit box, the population count and the rest go with the small map.
        return rect.Left >= 0.75f || (rect.Top >= 0.9f && rect.Left >= BarCut) ? Side.Right : Side.Left;
    }

    /// <summary>Where a rectangle of the form is in the window.</summary>
    private Rect2 Place(UiRect rect) => Place(rect, SideOf(rect));

    private Rect2 Place(UiRect rect, Side side)
    {
        float unit = Unit;
        float wide = unit * 4f / 3f;
        float left = side switch
        {
            Side.Left => rect.Left * wide,
            Side.Right => _size.X - ((1f - rect.Left) * wide),
            _ => (_size.X / 2f) + ((rect.Left - 0.5f) * wide),
        };
        float top = rect.Top < 0.5f ? rect.Top * unit : _size.Y - ((1f - rect.Top) * unit);
        return new Rect2(left, top, (rect.Right - rect.Left) * wide, (rect.Bottom - rect.Top) * unit);
    }

    /// <summary>The game's sheet of stat pictures: sword, winged foot, binoculars, armours.</summary>
    private const string StatSheet = "unit improvements_01";

    /// <summary>Pictures made while the game runs (the herd's animal portraits), by the name buttons give them.</summary>
    public static Dictionary<string, Texture2D> MadeTextures { get; } = new(StringComparer.OrdinalIgnoreCase);

    private Texture2D? TextureOf(string name)
    {
        if (MadeTextures.TryGetValue(name, out Texture2D? made))
        {
            return made;
        }

        if (!_textures.TryGetValue(name, out Texture2D? texture))
        {
            texture = _loadTexture(name);
            _textures[name] = texture;
        }

        return texture;
    }

    /// <summary>
    /// The texture of a panel piece. The table names one stand-in texture for all of them; the
    /// game swaps in the human player's nation: the large sheet ("...ta") for the bars and edges
    /// and the small one ("...tb") for the boxes behind the unit picture and the small map.
    /// </summary>
    private Texture2D? PanelTextureOf(UiBackground background, out float designSize)
    {
        bool box = background.SourceLeft == 0 && background.SourceTop == 0 && background.SourceRight == 256 && background.SourceBottom == 256;
        designSize = box ? 256f : 512f;
        if (!string.Equals(background.TextureName, PanelTexture, StringComparison.OrdinalIgnoreCase))
        {
            return TextureOf(background.TextureName);
        }

        string nation = $"uib_x{NationCode}background_{NationAge}t{(box ? "b" : "a")}";
        return TextureOf(nation) ?? TextureOf($"uib_xcbackground_06t{(box ? "b" : "a")}") ?? TextureOf(background.TextureName);
    }

    private (Texture2D Texture, Rect2 Source)? _titleArt;
    private float _titleWidth;

    private void DrawPanels()
    {
        int drawn = 0;
        _titleArt = null;
        _titleWidth = 0f;
        Texture2D? bar = null;
        float barScale = 1f;
        foreach (UiBackground background in _backgrounds)
        {
            Texture2D? texture = PanelTextureOf(background, out float designSize);
            if (texture is null)
            {
                continue;
            }

            float scale = texture.GetWidth() / designSize;
            if (bar is null && background.Rect.Top >= 0.9f)
            {
                bar = texture;
                barScale = scale;
            }

            if (background.Rect.Top >= 0.9f)
            {
                // The three pieces of the bottom bar are laid out anew (see DrawBottomBar).
                drawn++;
                continue;
            }

            Rect2 target = Place(background.Rect);
            if (background.Rect.Top < 0.02f && background.Rect.Bottom < 0.1f && (_titleArt is null || background.Rect.Right - background.Rect.Left > _titleWidth))
            {
                // The epoch bar at the top: its art also frames the clock (see DrawClock).
                _titleWidth = background.Rect.Right - background.Rect.Left;
                _titleArt = (texture, new Rect2(
                    background.SourceLeft * scale,
                    background.SourceTop * scale,
                    (background.SourceRight - background.SourceLeft) * scale,
                    (background.SourceBottom - background.SourceTop) * scale));
            }

            var source = new Rect2(
                background.SourceLeft * scale,
                background.SourceTop * scale,
                (background.SourceRight - background.SourceLeft) * scale,
                (background.SourceBottom - background.SourceTop) * scale);
            DrawTextureRectRegion(texture, target.Grow(0.5f), source);
            if (background.Rect.Top >= 0.5f)
            {
                _solid.Add(target);
            }

            drawn++;
        }

        if (bar is not null)
        {
            DrawBottomBar(bar, barScale);
        }

        DrawnPanels = drawn;
    }

    // The bottom bar as one strip of the game's art, in its own pixels: the three pieces of the
    // form side by side (0-512 from the sheet's rows 397-512, 512-817 from rows 167-282 at x 0-305,
    // 817-1329 from rows 282-397). A form width is 1600 of these pixels; the strip is 115 high.
    private const float StripPerForm = 1600f;
    private const float StripEnd = 1329f;
    private const float StripHeight = 115f;
    private const float GoldEnd = 709f;
    private const float StoneStart = 890f;
    private const float StoneEnd = 1030f;
    private const float StoneBoxEnd = 1025f;

    /// <summary>
    /// Where each nation's bar art has its emblem and a plain stretch, in strip pixels (measured
    /// from the sheets). England's and the Franks' emblems stand between two dividers at full
    /// height; China's dragons and Korea's characters lie low across the gold and stone boxes, so
    /// there the boxes are moved as the upper band only (<c>BoxRows</c>).
    /// </summary>
    private readonly record struct BarArt(float EmblemStart, float EmblemEnd, float EmblemTop, float EmblemBottom, float PlainStart, float PlainEnd, float BoxRows, float LowGoldEnd, float TopStart = 0f, float TopEnd = 0f);

    private BarArt ArtOfNation => NationCode switch
    {
        "c" => new BarArt(690f, 930f, 48f, 110f, 945f, 1025f, 48f, 688f, 714f, 760f),
        "k" => new BarArt(678f, 914f, 50f, 112f, 945f, 1025f, 50f, 676f, 714f, 760f),
        _ => new BarArt(724f, 880f, 0f, StripHeight, 170f, 300f, StripHeight, GoldEnd),
    };

    /// <summary>Where the stone count goes: in its box, now right after gold.</summary>
    private float StoneShift => (GoldEnd - StoneStart) / StripPerForm;

    /// <summary>
    /// Devin's layout (2026-12-10 mockup): food, wood, gold and stone side by side at the left, the
    /// nation's emblem in the middle of the bar, the population at the right by the small map, and
    /// the plain part of the bar between them, without the dividers. Every piece is the game's art.
    /// </summary>
    private void DrawBottomBar(Texture2D sheet, float scale)
    {
        BarArt art = ArtOfNation;
        Rect2 leftPlace = Place(new UiRect(0f, 0.904166f, GoldEnd / StripPerForm, 1f), Side.Left);
        Rect2 rightPlace = Place(new UiRect(StoneEnd / StripPerForm, 0.904166f, StripEnd / StripPerForm, 1f), Side.Right);
        float perPixel = leftPlace.Size.X / GoldEnd;
        float top = leftPlace.Position.Y;
        float rowScale = leftPlace.Size.Y / StripHeight;

        void Strip(float from, float to, float x, float rowFrom = 0f, float rowTo = StripHeight, bool flip = false)
        {
            // A range of the strip may cross from one piece of the sheet to the next.
            while (from < to)
            {
                (float pieceEnd, float sheetX, float sheetY) = from < 512f ? (512f, 0f, 397f)
                    : from < 817f ? (817f, -512f, 167f)
                    : (StripEnd, -817f, 282f);
                float end = Mathf.Min(to, pieceEnd);
                // A flipped piece is drawn with a negative width, mirrored, so repeats join without a seam.
                float width = ((end - from) * perPixel) + 0.5f;
                if (flip)
                {
                    DrawSetTransform(new Vector2((2f * x) + width, 0f), 0f, new Vector2(-1f, 1f));
                }

                DrawTextureRectRegion(
                    sheet,
                    new Rect2(x, top + (rowFrom * rowScale), width, (rowTo - rowFrom) * rowScale),
                    new Rect2((from + sheetX) * scale, (sheetY + rowFrom) * scale, (end - from) * scale, (rowTo - rowFrom) * scale));
                if (flip)
                {
                    DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
                }
                x += (end - from) * perPixel;
                from = end;
            }
        }

        float left = leftPlace.Position.X;
        float stoneRight = left + ((GoldEnd + StoneBoxEnd - StoneStart) * perPixel);
        float right = rightPlace.Position.X;

        // The plain bar first, under everything, from the gold box to the population box.
        float plainStart = left + (art.LowGoldEnd * perPixel) - 1f;
        void Tile(float start, float end, float rowFrom, float rowTo)
        {
            float step = (end - start) * perPixel;
            bool mirrored = false;
            for (float x = plainStart; x < right + 1f; x += step)
            {
                float part = Mathf.Min(end - start, (right + 1f - x) / perPixel);
                Strip(mirrored ? end - part : start, mirrored ? end : start + part, x, rowFrom, rowTo, mirrored);
                mirrored = !mirrored;
            }
        }

        if (art.TopEnd > art.TopStart && art.BoxRows < StripHeight)
        {
            // Bars whose boxes sit in a band of their own: that band and the rest are tiled apart.
            Tile(art.TopStart, art.TopEnd, 0f, art.BoxRows);
            Tile(art.PlainStart, art.PlainEnd, art.BoxRows, StripHeight);
        }
        else
        {
            Tile(art.PlainStart, art.PlainEnd, 0f, StripHeight);
        }

        if (art.BoxRows >= StripHeight)
        {
            Strip(0f, GoldEnd, left);
        }
        else
        {
            Strip(0f, GoldEnd, left, 0f, art.BoxRows);
            Strip(0f, art.LowGoldEnd, left, art.BoxRows, StripHeight);
        }

        Strip(StoneStart, StoneBoxEnd, left + (GoldEnd * perPixel), 0f, art.BoxRows);
        Strip(StoneEnd, StripEnd, right);

        // The emblem in the middle of the bar; a full-height one is kept clear of the boxes.
        float emblemWidth = (art.EmblemEnd - art.EmblemStart) * perPixel;
        float lowest = art.EmblemTop > 0f ? left + (art.LowGoldEnd * perPixel) : stoneRight;
        float emblemX = Mathf.Clamp(((left + rightPlace.End.X) / 2f) - (emblemWidth / 2f), lowest, Mathf.Max(lowest, right - emblemWidth));
        if (right - lowest >= emblemWidth)
        {
            Strip(art.EmblemStart, art.EmblemEnd, emblemX, art.EmblemTop, art.EmblemBottom);
        }

        _solid.Add(new Rect2(left, top, rightPlace.End.X - left, leftPlace.Size.Y));
    }

    private UiControl? Find(string name) => _controls.TryGetValue(name, out UiControl? control) ? control : null;

    private void DrawText(UiControl control, string text, Color? color = null, int? alignment = null)
    {
        UiFont? font = _findFont(control.FontId);
        Font face = _fontFor(font);
        Rect2 area = Place(control.Rect);
        // Never taller than its line, never wider than its place.
        int size = Math.Max(8, Mathf.RoundToInt(Mathf.Min((font?.Size ?? 10) * PointsToPixels * Unit / DesignHeight, area.Size.Y * 0.68f)));
        float width = face.GetStringSize(text, HorizontalAlignment.Left, -1f, size).X;
        if (width > area.Size.X && width > 0f)
        {
            size = Math.Max(7, Mathf.FloorToInt(size * area.Size.X / width));
        }

        HorizontalAlignment align = OriginalMenu.Across(alignment ?? control.Alignment);
        Color ink = color ?? new Color(control.TextColor.Red / 255f, control.TextColor.Green / 255f, control.TextColor.Blue / 255f);
        if (ink.R + ink.G + ink.B < 0.2f)
        {
            // The table leaves many colours black; the game draws these numbers light on the dark slots.
            ink = new Color(0.95f, 0.93f, 0.85f);
        }

        float baseline = area.Position.Y + ((area.Size.Y + face.GetAscent(size) - face.GetDescent(size)) / 2f);
        DrawString(face, new Vector2(area.Position.X + 1f, baseline + 1f), text, align, area.Size.X, size, new Color(0f, 0f, 0f, 0.8f));
        DrawString(face, new Vector2(area.Position.X, baseline), text, align, area.Size.X, size, ink);
    }

    private void DrawNumbers(IHudSource source)
    {
        foreach ((string name, ResourceKind kind) in ResourceControls)
        {
            if (Find(name) is { } control)
            {
                // Stone's box now sits right after gold's (see DrawBottomBar).
                UiControl shown = kind == ResourceKind.Stone
                    ? control with { Rect = new UiRect(control.Rect.Left + StoneShift, control.Rect.Top, control.Rect.Right + StoneShift, control.Rect.Bottom) }
                    : control;
                DrawText(shown, source.HudStock(kind).ToString(CultureInfo.InvariantCulture));
            }
        }

        if (Find("SRMPopulation") is { } population)
        {
            // "people/room" as the original shows it; the count alone when there is no limit.
            int room = source.HudPopulationCapacity;
            DrawText(population, room == int.MaxValue
                ? source.HudPopulation.ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{source.HudPopulation}/{room}"));
        }
    }

    /// <summary>A place moved up and left as needed so that all of it is on the screen.</summary>
    private Rect2 OnScreen(Rect2 place)
    {
        float x = Math.Min(place.Position.X, Size.X - place.Size.X - 2f);
        float y = Math.Min(place.Position.Y, Size.Y - place.Size.Y - 2f);
        return new Rect2(Math.Max(0f, x), Math.Max(0f, y), place.Size);
    }

    private void DrawSelection(IHudSource source)
    {
        if (Find("SRMSB: Civ Name") is { } nation && NationName.Length > 0)
        {
            DrawText(nation, NationName);
        }

        HudSelection? selection = source.HudSelection;
        if (selection is null)
        {
            return;
        }

        if (Find("SRMSB: Civ Unit Name") is { } name)
        {
            DrawText(name, selection.Count > 1 ? $"{selection.Name} ({selection.Count})" : selection.Name);
        }

        if (Find("SRMSB: Portrait") is { } portrait && selection.Icon is not null && TextureOf(selection.Icon) is { } picture)
        {
            Rect2 shown = Fit(Place(portrait.Rect), picture.GetSize());
            DrawTextureRect(picture, shown, false);
            DrawProgress(shown, selection.Progress);
        }

        // The game's stat lines to the left of the picture. Its fourth slot lies right of the
        // picture, where the shield art covers it, so with four lines they share the first three
        // slots' height instead.
        UiControl? first = Find("SRMUpgrade Button 1");
        UiControl? third = Find("SRMUpgrade Button 3");
        int lines = Math.Min(4, selection.Details.Count);
        for (int line = 0; line < lines; line++)
        {
            UiControl? stat = line < 3 ? Find($"SRMUpgrade Button {line + 1}") : null;
            if (lines > 3 && first is not null && third is not null)
            {
                float top = first.Rect.Top;
                float step = (third.Rect.Bottom - top) / lines;
                float tall = Math.Min(first.Rect.Bottom - first.Rect.Top, step);
                stat = first with { Rect = new UiRect(first.Rect.Left, top + (line * step), first.Rect.Right, top + (line * step) + tall) };
            }

            if (stat is null)
            {
                continue;
            }

            HudDetail detail = selection.Details[line];
            if (detail.Icon is HudStatIcon icon && TextureOf(StatSheet) is { } sheet)
            {
                // The picture sits at the left of the slot, as tall as the slot; the value follows it.
                Rect2 slot = Place(stat.Rect);
                float side = slot.Size.Y;
                float cell = sheet.GetWidth() / 3f;
                int index = (int)icon;
                DrawTextureRectRegion(sheet, new Rect2(slot.Position.X - (side * 0.35f), slot.Position.Y, side, side), new Rect2(index % 3 * cell, index / 3 * cell, cell, cell));
                DrawText(stat, detail.Text, new Color(0.95f, 0.93f, 0.85f), 2);
            }
            else
            {
                DrawText(stat, detail.Text, new Color(0.95f, 0.93f, 0.85f), 2);
            }
        }

        if (Find("SRMSB: HitPoints") is { } bar && selection.MaxHitPoints > 0)
        {
            Rect2 area = Place(bar.Rect).Grow(-2f);
            float part = Math.Clamp(selection.HitPoints / (float)selection.MaxHitPoints, 0f, 1f);
            DrawRect(area, new Color(0.1f, 0.08f, 0.06f, 0.9f));
            DrawRect(new Rect2(area.Position, new Vector2(area.Size.X * part, area.Size.Y)), new Color(1f - part, 0.25f + (0.5f * part), 0.1f).Darkened(0.15f));
            DrawText(bar, $"{selection.HitPoints}/{selection.MaxHitPoints}", Colors.White, 2);
            if (selection.Fuel >= 0f)
            {
                // A plane's fuel: a thin yellow gauge just under the health bar, red when it runs low.
                var gauge = new Rect2(area.Position.X, area.End.Y + 3f, area.Size.X, Math.Max(4f, area.Size.Y * 0.35f));
                DrawRect(gauge, new Color(0.1f, 0.08f, 0.06f, 0.9f));
                Color full = selection.Fuel > 0.25f ? new Color(0.95f, 0.82f, 0.08f) : new Color(0.85f, 0.1f, 0.05f);
                DrawRect(new Rect2(gauge.Position, new Vector2(gauge.Size.X * selection.Fuel, gauge.Size.Y)), full);
            }
            else if (selection.Power >= 0 && selection.MaxPower > 0)
            {
                // Power for abilities: a thin blue gauge just under the health bar, as in the game.
                var gauge = new Rect2(area.Position.X, area.End.Y + 3f, area.Size.X, Math.Max(4f, area.Size.Y * 0.35f));
                DrawRect(gauge, new Color(0.1f, 0.08f, 0.06f, 0.9f));
                float held = Math.Clamp(selection.Power / (float)selection.MaxPower, 0f, 1f);
                DrawRect(new Rect2(gauge.Position, new Vector2(gauge.Size.X * held, gauge.Size.Y)), new Color(0.2f, 0.5f, 0.95f));
            }
        }
    }

    /// <summary>
    /// With more than one unit selected, a row of their small pictures along the bottom of the screen
    /// ("SRMUnit Icon Bar"), each with a health strip; clicking one keeps only that unit selected.
    /// </summary>
    private void DrawSelectedUnits(IHudSource source)
    {
        source.HudSelectedUnits(_selectedUnits);
        if (_selectedUnits.Count < 2 || Find("SRMUnit Icon Bar") is not { } bar)
        {
            DrawQueue(source);
            return;
        }

        Rect2 strip = OnScreen(Place(bar.Rect));
        float side = strip.Size.Y;
        int fits = Math.Max(1, (int)(strip.Size.X / side));
        for (int i = 0; i < _selectedUnits.Count && i < fits; i++)
        {
            (string? icon, float health) = _selectedUnits[i];
            var cell = new Rect2(strip.Position.X + (i * side), strip.Position.Y, side, side);
            DrawRect(cell, new Color(0.08f, 0.07f, 0.05f, 0.85f));
            if (icon is not null && TextureOf(icon) is { } picture)
            {
                DrawTextureRect(picture, cell.Grow(-1f), false);
            }

            float barHeight = Mathf.Max(2f, side * 0.1f);
            var healthArea = new Rect2(cell.Position.X + 1f, cell.End.Y - barHeight - 1f, cell.Size.X - 2f, barHeight);
            DrawRect(healthArea, new Color(0.1f, 0.08f, 0.06f, 0.9f));
            DrawRect(new Rect2(healthArea.Position, new Vector2(healthArea.Size.X * health, barHeight)), new Color(1f - health, 0.25f + (0.5f * health), 0.1f));
            DrawRect(cell, new Color(0.82f, 0.68f, 0.2f), false, 1f);
            _unitAreas.Add(cell);
            _solid.Add(cell);
        }
    }

    /// <summary>
    /// What the one selected building is making, as small pictures along the bar under its picture
    /// ("SRMUnit Icon Bar"), the one under way first with its green tint. Clicking one cancels it.
    /// </summary>
    private void DrawQueue(IHudSource source)
    {
        source.HudQueue(_queue);
        source.HudHangar(_hangar);
        if ((_queue.Count == 0 && _hangar.Count == 0) || Find("SRMUnit Icon Bar") is not { } bar)
        {
            return;
        }

        Rect2 strip = OnScreen(Place(bar.Rect));
        float side = strip.Size.Y;
        int fits = Math.Max(1, (int)(strip.Size.X / side));
        DrawHangar(strip, side, fits, _queue.Count > 0 ? Math.Min(_queue.Count, fits) + 1 : 0);
        for (int i = 0; i < _queue.Count && i < fits; i++)
        {
            (string? icon, string name, float progress) = _queue[i];
            var cell = new Rect2(strip.Position.X + (i * side), strip.Position.Y, side, side);
            DrawRect(cell, new Color(0.08f, 0.07f, 0.05f, 0.85f));
            if (icon is not null && TextureOf(icon) is { } picture)
            {
                DrawTextureRect(picture, cell.Grow(-1f), false);
            }

            DrawProgress(cell.Grow(-1f), progress);
            DrawRect(cell, new Color(0.82f, 0.68f, 0.2f), false, 1f);
            _queueAreas.Add((cell, $"{name}: click to cancel and get the price back"));
            _solid.Add(cell);
        }
    }

    /// <summary>
    /// The aircraft stored in the one selected airport, a picture each after the queue (a cell
    /// apart), with health and fuel strips; clicking one sends it down the runway.
    /// </summary>
    private void DrawHangar(Rect2 strip, float side, int fits, int skip)
    {
        for (int i = 0; i < _hangar.Count && skip + i < fits; i++)
        {
            (string? icon, string name, float health, float fuel) = _hangar[i];
            var cell = new Rect2(strip.Position.X + ((skip + i) * side), strip.Position.Y, side, side);
            DrawRect(cell, new Color(0.08f, 0.07f, 0.05f, 0.85f));
            if (icon is not null && TextureOf(icon) is { } picture)
            {
                DrawTextureRect(picture, cell.Grow(-1f), false);
            }

            float barHeight = Mathf.Max(2f, side * 0.1f);
            var healthArea = new Rect2(cell.Position.X + 1f, cell.End.Y - (2f * barHeight) - 1f, cell.Size.X - 2f, barHeight);
            var fuelArea = new Rect2(cell.Position.X + 1f, cell.End.Y - barHeight - 1f, cell.Size.X - 2f, barHeight);
            DrawRect(healthArea, new Color(0.1f, 0.08f, 0.06f, 0.9f));
            DrawRect(new Rect2(healthArea.Position, new Vector2(healthArea.Size.X * health, barHeight)), new Color(1f - health, 0.25f + (0.5f * health), 0.1f));
            DrawRect(fuelArea, new Color(0.1f, 0.08f, 0.06f, 0.9f));
            DrawRect(new Rect2(fuelArea.Position, new Vector2(fuelArea.Size.X * fuel, barHeight)), new Color(0.2f, 0.55f, 0.95f));
            DrawRect(cell, new Color(0.55f, 0.75f, 0.95f), false, 1f);
            _hangarAreas.Add((cell, $"{name}: click to launch"));
            _solid.Add(cell);
        }
    }

    /// <summary>The green tint that crosses a picture from the left as the work on it goes on.</summary>
    private void DrawProgress(Rect2 picture, float progress)
    {
        if (progress < 0f)
        {
            return;
        }

        float part = Mathf.Clamp(progress, 0f, 1f);
        DrawRect(new Rect2(picture.Position, new Vector2(picture.Size.X * part, picture.Size.Y)), new Color(0.1f, 0.9f, 0.2f, 0.4f));
    }

    /// <summary>The largest rectangle with the picture's shape that fits an area, centred.</summary>
    private static Rect2 Fit(Rect2 area, Vector2 picture)
    {
        if (picture.X <= 0f || picture.Y <= 0f)
        {
            return area;
        }

        float scale = Mathf.Min(area.Size.X / picture.X, area.Size.Y / picture.Y);
        Vector2 size = picture * scale;
        return new Rect2(area.Position + ((area.Size - size) / 2f), size);
    }

    private void DrawButtons(IHudSource source)
    {
        _buttons = source.HudButtons;
        for (int i = 0; i < _buttons.Count; i++)
        {
            HudButton button = _buttons[i];
            UiControl? place = Find(button.Control ?? $"SRMTrain/Research Button {button.Slot:000}");
            if (place is null)
            {
                continue;
            }

            // The button rows start at the unit box and run right from there, whatever the screen's width.
            Rect2 area = Place(place.Rect, Side.Left).Grow(-1f);
            bool hover = area.HasPoint(_pointer) && button.Enabled;
            DrawRect(area, new Color(0.08f, 0.07f, 0.06f, 0.85f));
            Texture2D? picture = button.Icon is null ? null : TextureOf(button.Icon);
            Color tint = button.Enabled ? (hover ? new Color(1.25f, 1.25f, 1.15f) : Colors.White) : new Color(0.4f, 0.4f, 0.4f);
            if (picture is not null)
            {
                DrawTextureRect(picture, Fit(area.Grow(-2f), picture.GetSize()), false, tint);
            }
            else
            {
                Font face = _fontFor(_findFont(place.FontId));
                int size = Math.Max(7, Mathf.RoundToInt(area.Size.Y * 0.15f));
                DrawMultilineString(
                    face, new Vector2(area.Position.X + 2f, area.Position.Y + size + 2f), button.Name, HorizontalAlignment.Center,
                    area.Size.X - 4f, size, 3, button.Enabled ? Colors.White : Colors.Gray);
            }

            DrawProgress(area, button.Progress);
            DrawRect(area, hover ? new Color(0.95f, 0.8f, 0.2f) : new Color(0.55f, 0.42f, 0.28f), false, hover ? 2f : 1f);
            if (button.Auto)
            {
                // Autoattack: "A circle appears on the Action button."
                Vector2 centre = area.GetCenter();
                float radius = (Mathf.Min(area.Size.X, area.Size.Y) / 2f) - 3f;
                DrawArc(centre, radius, 0f, Mathf.Tau, 40, new Color(0f, 0f, 0f, 0.7f), 4f, true);
                DrawArc(centre, radius, 0f, Mathf.Tau, 40, new Color(1f, 0.85f, 0.25f), 2f, true);
            }

            if (button.Queued > 0)
            {
                Font face = _fontFor(null);
                int size = Math.Max(9, Mathf.RoundToInt(area.Size.Y * 0.28f));
                string text = button.Queued.ToString(CultureInfo.InvariantCulture);
                var at = new Vector2(area.Position.X + 3f, area.End.Y - 3f);
                DrawString(face, at + Vector2.One, text, HorizontalAlignment.Left, -1f, size, Colors.Black);
                DrawString(face, at, text, HorizontalAlignment.Left, -1f, size, new Color(1f, 0.9f, 0.3f));
            }

            _buttonAreas.Add((area, i));
            _solid.Add(area);
        }
    }

    private float MapScale(IHudSource source)
    {
        float yaw = source.HudCameraYaw;
        float span = source.HudMapTiles * (Mathf.Abs(Mathf.Cos(yaw)) + Mathf.Abs(Mathf.Sin(yaw)));
        return Mathf.Min(_mapArea.Size.X, _mapArea.Size.Y) / Mathf.Max(1f, span);
    }

    /// <summary>
    /// Where a tile is on the small map. The map is turned like the view, so what is ahead of the
    /// camera is up on the small map as well.
    /// </summary>
    private Vector2 MapPoint(IHudSource source, Vector2 tile)
    {
        float half = source.HudMapTiles / 2f;
        float yaw = source.HudCameraYaw;
        Vector2 centre = MapCentre(source);
        if (source.HudWraps)
        {
            // On a globe the small map is centred on the camera; every tile shows at its nearest copy.
            float tiles = source.HudMapTiles;
            tile = new Vector2(
                tile.X + (tiles * Mathf.Round((centre.X - tile.X) / tiles)),
                tile.Y + (tiles * Mathf.Round((centre.Y - tile.Y) / tiles)));
        }

        float x = tile.X - centre.X;
        float y = tile.Y - centre.Y;
        var turned = new Vector2((x * Mathf.Cos(yaw)) + (y * Mathf.Sin(yaw)), (x * Mathf.Sin(yaw)) - (y * Mathf.Cos(yaw)));
        return _mapArea.GetCenter() + (turned * MapScale(source));
    }

    private Vector2 MapTileAt(Vector2 point)
    {
        IHudSource source = Source!;
        float half = source.HudMapTiles / 2f;
        float yaw = source.HudCameraYaw;
        Vector2 turned = (point - _mapArea.GetCenter()) / Mathf.Max(0.0001f, MapScale(source));
        float x = (turned.X * Mathf.Cos(yaw)) + (turned.Y * Mathf.Sin(yaw));
        float y = (turned.X * Mathf.Sin(yaw)) - (turned.Y * Mathf.Cos(yaw));
        Vector2 centre = MapCentre(source);
        if (!source.HudWraps)
        {
            return new Vector2(x + half, y + half);
        }

        float tiles = source.HudMapTiles;
        return new Vector2(Mathf.PosMod(x + centre.X, tiles), Mathf.PosMod(y + centre.Y, tiles));
    }

    /// <summary>The tile at the middle of the small map: the map's middle, or on a globe the camera's tile.</summary>
    private static Vector2 MapCentre(IHudSource source) =>
        source.HudWraps ? source.HudCameraTile : new Vector2(source.HudMapTiles / 2f, source.HudMapTiles / 2f);

    /// <summary>
    /// Draws a map-sized picture (one texel row per tile, row 0 at the bottom) so that the tile at
    /// <paramref name="centre"/> is in the middle, wrapping round: up to four pieces, each from
    /// inside the picture. Drawn in the small map's turned frame, where the map spans -tiles/2..tiles/2.
    /// </summary>
    private void DrawWrappedPicture(Texture2D picture, float tiles, Vector2 centre)
    {
        float half = tiles / 2f;
        Vector2 size = picture.GetSize();
        float startU = Mathf.PosMod(centre.X - half, tiles);
        float startV = Mathf.PosMod((tiles - centre.Y) - half, tiles);
        Span<(float From, float Length, float At)> across = stackalloc (float, float, float)[2];
        Span<(float From, float Length, float At)> down = stackalloc (float, float, float)[2];
        across[0] = (startU, tiles - startU, -half);
        across[1] = (0f, startU, -half + (tiles - startU));
        down[0] = (startV, tiles - startV, -half);
        down[1] = (0f, startV, -half + (tiles - startV));
        foreach ((float fromU, float lengthU, float atX) in across)
        {
            foreach ((float fromV, float lengthV, float atY) in down)
            {
                if (lengthU <= 0.001f || lengthV <= 0.001f)
                {
                    continue;
                }

                var source = new Rect2(fromU / tiles * size.X, fromV / tiles * size.Y, lengthU / tiles * size.X, lengthV / tiles * size.Y);
                DrawTextureRectRegion(picture, new Rect2(atX, atY, lengthU, lengthV), source);
            }
        }
    }

    private readonly List<Vector2> _dotPoints = new();
    private readonly List<Color> _dotColors = new();
    private readonly List<int> _dotIndices = new();
    private int[] _dotIndexArray = Array.Empty<int>();
    private Vector2[] _dotPointArray = Array.Empty<Vector2>();
    private Color[] _dotColorArray = Array.Empty<Color>();

    private void DrawMap(IHudSource source)
    {
        UiControl? control = Find("SRMMiniMap");
        if (control is null)
        {
            return;
        }

        _mapArea = Place(control.Rect);
        _solid.Add(_mapArea);
        DrawRect(_mapArea, new Color(0.03f, 0.03f, 0.04f));
        Texture2D? picture = source.HudMapPicture;
        float scale = MapScale(source);
        float tiles = source.HudMapTiles;
        if (picture is not null)
        {
            DrawSetTransform(_mapArea.GetCenter(), source.HudCameraYaw, new Vector2(scale, scale));
            if (source.HudWraps)
            {
                Vector2 centre = MapCentre(source);
                DrawWrappedPicture(picture, tiles, centre);
                if (source.HudFogPicture is { } wrappedFog)
                {
                    DrawWrappedPicture(wrappedFog, tiles, centre);
                }
            }
            else
            {
                DrawTextureRect(picture, new Rect2(-tiles / 2f, -tiles / 2f, tiles, tiles), false);
                if (source.HudFogPicture is { } fog)
                {
                    DrawTextureRect(fog, new Rect2(-tiles / 2f, -tiles / 2f, tiles, tiles), false);
                }
            }

            DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
        }

        _dots.Clear();
        source.HudDots(_dots);
        float dot = Mathf.Max(2f, _mapArea.Size.X / 70f);
        // All the dots go to the engine in one call: one call a dot took a tenth of a busy frame
        // with 800 units on the map.
        _dotPoints.Clear();
        _dotColors.Clear();
        _dotIndices.Clear();
        foreach ((Vector2 tile, Color color, bool building) in _dots)
        {
            float size = building ? dot * 1.8f : dot;
            Vector2 at = MapPoint(source, tile);
            if (!_mapArea.HasPoint(at))
            {
                continue;
            }

            int first = _dotPoints.Count;
            Vector2 corner = at - new Vector2(size / 2f, size / 2f);
            _dotPoints.Add(corner);
            _dotPoints.Add(corner + new Vector2(size, 0f));
            _dotPoints.Add(corner + new Vector2(size, size));
            _dotPoints.Add(corner + new Vector2(0f, size));
            for (int corners = 0; corners < 4; corners++)
            {
                _dotColors.Add(color);
            }

            _dotIndices.Add(first);
            _dotIndices.Add(first + 1);
            _dotIndices.Add(first + 2);
            _dotIndices.Add(first);
            _dotIndices.Add(first + 2);
            _dotIndices.Add(first + 3);
        }

        if (_dotIndices.Count > 0)
        {
            // Arrays kept from frame to frame (new ones each frame were a twelfth of all garbage):
            // grown when needed, with the unused end drawn as empty triangles.
            if (_dotIndexArray.Length < _dotIndices.Count)
            {
                int size = Math.Max(_dotIndices.Count, _dotIndexArray.Length * 2);
                _dotIndexArray = new int[size];
                _dotPointArray = new Vector2[size / 6 * 4];
                _dotColorArray = new Color[size / 6 * 4];
            }

            _dotIndices.CopyTo(_dotIndexArray);
            Array.Clear(_dotIndexArray, _dotIndices.Count, _dotIndexArray.Length - _dotIndices.Count);
            _dotPoints.CopyTo(_dotPointArray);
            _dotColors.CopyTo(_dotColorArray);
            RenderingServer.CanvasItemAddTriangleArray(GetCanvasItem(), _dotIndexArray, _dotPointArray, _dotColorArray);
        }

        Vector2 camera = MapPoint(source, source.HudCameraTile);
        var view = new Vector2(_mapArea.Size.X * 0.16f, _mapArea.Size.X * 0.11f);
        DrawRect(new Rect2(camera - (view / 2f), view), Colors.White, false, 1f);

        // Flares pulse as widening rings in the colour of whoever fired them.
        source.HudFlares(_flares);
        foreach ((Vector2 tile, Color color, float age) in _flares)
        {
            Vector2 at = MapPoint(source, tile);
            float pulse = (age * 1.5f) % 1f;
            DrawArc(at, dot * (1.5f + (pulse * 4f)), 0f, Mathf.Tau, 20, new Color(color, 1f - pulse), 2f);
            DrawCircle(at, dot, color);
        }
    }

    /// <summary>
    /// The round buttons beside the small map, drawn with the pictures the game's form names for
    /// them: idle citizens (only while there are any, with their number), and the game options.
    /// </summary>
    private void DrawSideButtons(IHudSource source)
    {
        _menuArea = DrawSideButton(Find("SRMIngame Options"), null);
        _allyArea = DrawSideButton(Find("SRMDiplomacy(alliances)"), null);
        _flareArea = DrawSideButton(Find("SRMMinimap Flare Button"), null);
        if (Source?.HudFlareMode == true)
        {
            DrawRect(_flareArea.Grow(1f), new Color(0.95f, 0.8f, 0.2f), false, 2f);
        }
        int idle = source.HudIdleCitizens;
        _idleArea = idle > 0 ? DrawSideButton(Find("SRMIdle Citizen Button"), idle.ToString()) : default;
    }

    private Rect2 DrawSideButton(UiControl? control, string? text)
    {
        if (control is null)
        {
            return default;
        }

        Rect2 area = Place(control.Rect);
        bool hover = area.HasPoint(_pointer);
        bool pressed = hover && Input.IsMouseButtonPressed(MouseButton.Left);
        string path = pressed && control.PressedTexture.Length > 0 ? control.PressedTexture : control.Texture;
        (int left, int right, int top, int bottom) = pressed ? control.PressedSource : control.Source;
        Texture2D? picture = path.Length > 0 ? TextureOf(UiControl.TextureName(path)) : null;
        if (picture is not null)
        {
            Rect2 part = right > left && bottom > top
                ? new Rect2(left, top, right - left, bottom - top)
                : new Rect2(Vector2.Zero, picture.GetSize());
            DrawTextureRectRegion(picture, area, part, hover ? new Color(1.15f, 1.15f, 1.15f) : Colors.White);
        }

        if (text is not null)
        {
            Font face = _fontFor(_findFont(control.FontId));
            int size = Math.Max(8, Mathf.RoundToInt(area.Size.Y * 0.42f));
            float baseline = area.Position.Y + ((area.Size.Y + face.GetAscent(size) - face.GetDescent(size)) / 2f);
            DrawString(face, new Vector2(area.Position.X + 1f, baseline + 1f), text, HorizontalAlignment.Center, area.Size.X, size, new Color(0f, 0f, 0f, 0.85f));
            DrawString(face, new Vector2(area.Position.X, baseline), text, HorizontalAlignment.Center, area.Size.X, size, Colors.White);
        }

        _solid.Add(area);
        return area;
    }

    private void DrawClock(IHudSource source)
    {
        if (Find("SRM Game Clock") is not { } clock)
        {
            return;
        }

        if (Find("SRMTitle") is { } title && EpochName?.Invoke(source.HudEpoch) is { Length: > 0 } epoch)
        {
            // The bar at the top of the screen names the epoch the player is in. While the player
            // advances, a red bar fills it from the left as the advance goes on.
            int advance = source.HudAdvancePermille;
            if (advance >= 0)
            {
                Rect2 bar = Place(title.Rect);
                var filled = new Rect2(bar.Position, new Vector2(bar.Size.X * Math.Clamp(advance, 0, 1000) / 1000f, bar.Size.Y));
                DrawRect(filled, new Color(0.75f, 0.05f, 0.05f, 0.85f));
            }

            DrawText(title, epoch, Colors.White, 2);
        }

        if (!ClockShown)
        {
            _speedArea = default;
            return;
        }

        // The clock and the speed under it sit in a small copy of the epoch bar's frame, in the
        // nation's own art (wood, bamboo, painted beams).
        Rect2 clockPlace = Place(clock.Rect);
        // A little below the form's own place and a little taller, so the speed line clears the frame.
        var box = new Rect2(clockPlace.Position.X - (clockPlace.Size.Y * 0.4f), clockPlace.Position.Y + (clockPlace.Size.Y * 0.3f),
            clockPlace.Size.X + (clockPlace.Size.Y * 0.4f), clockPlace.Size.Y * 2.4f);
        if (_titleArt is { } art)
        {
            DrawFramed(art.Texture, art.Source, box, art.Source.Size.Y * 0.22f, Mathf.Max(3f, box.Size.Y * 0.16f));
        }

        int seconds = (int)source.HudSeconds;
        Font face = _fontFor(_findFont(clock.FontId));
        int size = Math.Max(8, Mathf.RoundToInt(clockPlace.Size.Y * 0.62f));
        var top = new Rect2(box.Position, new Vector2(box.Size.X, box.Size.Y / 2f));
        _speedArea = new Rect2(box.Position.X, top.End.Y, box.Size.X, box.Size.Y / 2f);

        // The clock on the first line, the speed of the match on the second; a click on it moves to the next speed.
        void Line(Rect2 area, string text, Color color, float lift)
        {
            float baseline = area.Position.Y + ((area.Size.Y + face.GetAscent(size) - face.GetDescent(size)) / 2f) + lift;
            DrawString(face, new Vector2(area.Position.X + 1f, baseline + 1f), text, HorizontalAlignment.Center, area.Size.X, size, new Color(0f, 0f, 0f, 0.8f));
            DrawString(face, new Vector2(area.Position.X, baseline), text, HorizontalAlignment.Center, area.Size.X, size, color);
        }

        Line(top, $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}", Colors.White, box.Size.Y * 0.05f);
        Line(_speedArea, $"Speed: {source.HudSpeed}", _speedArea.HasPoint(_pointer) ? Colors.Yellow : Colors.White, -box.Size.Y * 0.05f);
        _solid.Add(_speedArea);
        _solid.Add(box);
        _clockBox = box;
    }

    /// <summary>Draws a framed piece of art into a box of another size: corners and edges keep their thickness, the middle stretches.</summary>
    private void DrawFramed(Texture2D texture, Rect2 source, Rect2 target, float sourceBorder, float targetBorder)
    {
        float[] sx = { source.Position.X, source.Position.X + sourceBorder, source.End.X - sourceBorder, source.End.X };
        float[] sy = { source.Position.Y, source.Position.Y + sourceBorder, source.End.Y - sourceBorder, source.End.Y };
        float[] tx = { target.Position.X, target.Position.X + targetBorder, target.End.X - targetBorder, target.End.X };
        float[] ty = { target.Position.Y, target.Position.Y + targetBorder, target.End.Y - targetBorder, target.End.Y };
        for (int row = 0; row < 3; row++)
        {
            for (int column = 0; column < 3; column++)
            {
                var to = new Rect2(tx[column], ty[row], tx[column + 1] - tx[column], ty[row + 1] - ty[row]);
                var from = new Rect2(sx[column], sy[row], sx[column + 1] - sx[column], sy[row + 1] - sy[row]);
                if (to.Size.X > 0f && to.Size.Y > 0f && from.Size.X > 0f && from.Size.Y > 0f)
                {
                    DrawTextureRectRegion(texture, to.Grow(0.25f), from);
                }
            }
        }
    }
}
