using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// Shows one of the original game's screens, built at run time from the installed game's own
/// form, control, background and font tables and its language files. The forms were laid out for
/// a 4:3 screen: they are drawn in a centred 4:3 area as tall as the window, and a 3D background
/// scene fills the whole window behind it, so wide screens such as 21:9 work.
/// </summary>
public partial class OriginalMenu : Control
{
    private const float DesignAspect = 4f / 3f;
    private const int TileSize = 256;
    private const float PointsToPixels = 96f / 72f;

    private readonly Dictionary<string, MenuScene3D?> _scenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Font> _fonts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Placed> _placed = new();

    /// <summary>Captions whose words come from the form's host, so they can follow its changes in place.</summary>
    private readonly List<(UiControl Control, Control Node)> _hostedTexts = new();

    /// <summary>Text boxes with a host's words, which shrink their text until all of it shows (a nation's name under its flag).</summary>
    private readonly HashSet<Label> _fitted = new();

    /// <summary>The host's sliders on show by control name (automated checks move them).</summary>
    private readonly Dictionary<string, HSlider> _sliders = new(StringComparer.Ordinal);

    /// <summary>The host's drop-downs on show by control name (automated checks pick from them).</summary>
    private readonly Dictionary<string, (UiControl Control, TextButton Shown)> _combos = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _checks = new(StringComparer.Ordinal);

    /// <summary>The hosted check boxes and radio buttons with their controls, to show the host's ticks again.</summary>
    private readonly List<(UiControl Control, CheckBox Box)> _hostedChecks = new();

    private GameFileSystem _fileSystem = null!;
    private string _dataPath = string.Empty;
    private UiTables _tables = null!;
    private LanguageStrings _strings = LanguageStrings.Empty;
    private Func<string, Texture2D?> _loadTexture = _ => null;
    private ColorRect? _backdrop;
    private Control _sceneLayer = null!;
    private Control _area = null!;
    private Label? _help;
    private readonly ColorRect[] _bars = new ColorRect[4];
    private bool _framedScene;
    private UiForm? _form;
    private float _designHeight = 768f;

    /// <summary>Raised when a button of the shown form is clicked.</summary>
    public event Action<UiControl>? ControlPressed;

    /// <summary>True while a press made with the right mouse button is being handled.</summary>
    public static bool LastClickWasRight { get; private set; }

    /// <summary>The form on screen, or null.</summary>
    public UiForm? Form => _form;

    /// <summary>
    /// Reads the menu tables of an installed game. Returns null when the game does not have them,
    /// so the caller can fall back to its own plain menu.
    /// </summary>
    public static OriginalMenu? Create(GameFileSystem fileSystem, GameInstall install, Func<string, Texture2D?> loadTexture)
    {
        UiTables tables;
        try
        {
            if (!fileSystem.Exists("db/dbuiforms.dat") || !fileSystem.Exists("db/dbuicontrols.dat")
                || !fileSystem.Exists("db/dbuiback.dat") || !fileSystem.Exists("db/dbuifonts.dat"))
            {
                return null;
            }

            tables = UiTables.Read(
                fileSystem.ReadAllBytes("db/dbuiforms.dat"),
                fileSystem.ReadAllBytes("db/dbuicontrols.dat"),
                fileSystem.ReadAllBytes("db/dbuiback.dat"),
                fileSystem.ReadAllBytes("db/dbuifonts.dat"));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            GD.PushWarning($"The game's menu tables could not be read: {exception.Message}");
            return null;
        }

        var menu = new OriginalMenu
        {
            _fileSystem = fileSystem,
            _dataPath = install.DataPath,
            _tables = tables,
            _strings = LanguageStrings.Load(install.RootPath),
            _loadTexture = loadTexture,
            ClipContents = true,
        };
        menu.SetAnchorsPreset(LayoutPreset.FullRect);
        menu._sceneLayer = new Control { MouseFilter = MouseFilterEnum.Ignore };
        menu._sceneLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        menu.AddChild(menu._sceneLayer);
        for (int i = 0; i < menu._bars.Length; i++)
        {
            menu._bars[i] = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
            menu.AddChild(menu._bars[i]);
        }

        menu._area = new Control { MouseFilter = MouseFilterEnum.Ignore };
        menu.AddChild(menu._area);
        menu.Resized += menu.Arrange;
        return menu;
    }

    /// <summary>Number of strings found in the game's language files.</summary>
    public int StringCount => _strings.Count;

    private bool _passThrough;

    /// <summary>
    /// True for a small window that stands over a running match without stopping it (the chat
    /// box): no backdrop, and clicks beside the window's own controls reach the map.
    /// </summary>
    public bool PassThrough
    {
        get => _passThrough;
        set
        {
            _passThrough = value;
            MouseFilter = value ? MouseFilterEnum.Ignore : MouseFilterEnum.Stop;
        }
    }

    /// <summary>Shows the form with a designer name such as "Main Menu Screen"; false when the game has no such form.</summary>
    public bool ShowForm(string name, IMenuFormHost? host = null) => ShowForm(name, host, overlay: false);

    /// <summary>
    /// Asks the host again for the words of its captions and puts them in place without building
    /// the form again, so a number beside a slider follows the slider while it is dragged.
    /// </summary>
    public void RefreshHostedTexts()
    {
        foreach ((UiControl control, Control node) in _hostedTexts)
        {
            if (_host?.TextOf(control) is not { } text || !IsInstanceValid(node))
            {
                continue;
            }

            Color? tint = _host.TextColorOf(control);
            if (node is TextButton framed)
            {
                framed.Text = text;
                if (tint is { } words)
                {
                    framed.Color = words;
                    framed.HoverColor = words;
                }
            }
            else if (node is Label plain)
            {
                plain.Text = text;
                if (tint is { } words)
                {
                    plain.AddThemeColorOverride("font_color", words);
                }
            }
        }
    }

    /// <summary>
    /// Shows a form as a window over the form already on show, which is dimmed and cannot be
    /// clicked until another form is shown. The game does this for its pickers.
    /// </summary>
    public bool ShowFormOver(string name, IMenuFormHost? host) => ShowForm(name, host, overlay: true);

    /// <summary>
    /// Shows a form as a window over the match, which stays visible, dimmed, behind it. The
    /// game's own in-game menu is such a window.
    /// </summary>
    public bool ShowFormOverGame(string name, IMenuFormHost? host) => ShowForm(name, host, overlay: false, overGame: true);

    private bool ShowForm(string name, IMenuFormHost? host, bool overlay, bool overGame = false)
    {
        _host = host;
        FadeWhenMouseAway = false;
        ClosesOnClickOutside = false;
        _popup?.Hide();
        _palette?.Hide();
        UiForm? form = _tables.FindForm(name);
        if (form is null)
        {
            return false;
        }

        _form = form;
        _designHeight = form.DesignHeight > 0 ? form.DesignHeight : 768f;
        // A window over a form leaves that form's help box on show beneath it.
        _coveredHelp = overlay ? _help ?? _coveredHelp : null;
        _help = null;
        _helpArea = Vector2.Zero;
        _hostedTexts.Clear();
        _sliders.Clear();
        _combos.Clear();
        _checks.Clear();
        _hostedChecks.Clear();
        bool hasScene = overlay;
        if (overlay)
        {
            var dim = new ColorRect { Color = new Color(0f, 0f, 0f, 0.55f), MouseFilter = MouseFilterEnum.Stop };
            Place(dim, UiRect.Full, null);
        }
        else
        {
            // The backdrop of the form shown before goes with it.
            if (_backdrop is not null)
            {
                RemoveChild(_backdrop);
                _backdrop.QueueFree();
                _backdrop = null;
            }

            foreach (Node child in _area.GetChildren())
            {
                _area.RemoveChild(child);
                child.QueueFree();
            }

            _placed.Clear();
            _fitted.Clear();
            foreach (MenuScene3D? scene in _scenes.Values)
            {
                if (scene is not null)
                {
                    scene.Visible = false;
                }
            }

            _framedScene = false;
        }

        foreach (UiBackground background in _tables.BackgroundsOf(form.Id))
        {
            if (host?.ShowsBackground(background) != false)
            {
                hasScene |= AddBackground(background);
            }
        }

        if (!hasScene && !PassThrough)
        {
            // Without a 3D scene the bars beside the 4:3 area are plain black.
            var black = new ColorRect { Color = overGame ? new Color(0f, 0f, 0f, 0.4f) : Colors.Black, MouseFilter = MouseFilterEnum.Stop };
            black.GuiInput += OnBackdropInput;
            Place(black, UiRect.Full, null, wholeWindow: true);
            _backdrop = black;
        }

        IReadOnlyList<UiControl> controls = _tables.ControlsOf(form.Id);
        if (host is not null)
        {
            controls = host.Arrange(controls);
        }
        foreach (UiControl control in controls)
        {
            if (!IsStrayButton(control, controls))
            {
                AddControl(control);
            }
        }

        AddScrollBar(controls);
        Arrange();
        return true;
    }

    /// <summary>Shows a line of text where the form shows its help or tool tip text.</summary>
    public void SetNote(string text)
    {
        if (_help is not null)
        {
            _help.Text = PlainText(text.Length > 0 ? text : RestingNote);
            FitHelp();
        }
    }

    /// <summary>
    /// A game string as plain text: its line breaks made real, its little pictures (bullets)
    /// turned into bullet marks, and its font and colour codes taken out.
    /// </summary>
    public static string PlainText(string text)
    {
        text = text.Replace("\\n", "\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"/t\[[^\]]*\]", "\u2022 ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"/(fb|fd|fi|fu|co\d+|r\d+|g\d+|b\d+|hk\d+|hotkey)", string.Empty);
        return text.Trim();
    }

    /// <summary>
    /// The across part of a control's alignment. The tables hold flags: 1 left, 2 centred, 4 right,
    /// and 8 top or 16 middle for up and down (18 is centred both ways, 20 right and middle). No
    /// control has two of the first three.
    /// </summary>
    public static HorizontalAlignment Across(int alignment) =>
        (alignment & 4) != 0 ? HorizontalAlignment.Right
        : (alignment & 2) != 0 ? HorizontalAlignment.Center
        : HorizontalAlignment.Left;

    /// <summary>The size the help box's text was laid out at; it shrinks from there to fit long help.</summary>
    private int _helpFontSize;

    /// <summary>The help box's place in pixels, as the form draws it: a label that wraps grows to hold its words, so its own size is no guide.</summary>
    private Vector2 _helpArea;

    /// <summary>The help box of the form under a window shown over it (<see cref="ShowFormOver"/>), which stays on show.</summary>
    private Label? _coveredHelp;

    /// <summary>Shrinks the help box's text until it fits the box, and grows it back for short notes.</summary>
    private void FitHelp()
    {
        if (_help is not null)
        {
            FitHelpText(_help, _helpArea.X > 1f && _helpArea.Y > 1f ? _helpArea : _help.Size, _helpFontSize > 0 ? _helpFontSize : _help.GetThemeFontSize("font_size"));
        }
    }

    /// <summary>Shrinks a help box's words from <paramref name="size"/> until they fit <paramref name="area"/>.</summary>
    private static void FitHelpText(Label help, Vector2 area, int size)
    {
        if (area.X <= 1f || area.Y <= 1f)
        {
            return;
        }

        // The words fit inside the dark fill's margins, a line at a time as the label wraps them.
        Font font = help.GetThemeFont("font");
        Vector2 margins = help.GetThemeStylebox("normal")?.GetMinimumSize() ?? Vector2.Zero;
        float width = area.X - margins.X - 2f;
        float height = area.Y - margins.Y;
        while (size > 8 && font.GetMultilineStringSize(help.Text, HorizontalAlignment.Left, width, size).Y > height)
        {
            size--;
        }

        help.AddThemeFontSizeOverride("font_size", size);
        help.Size = area;
    }

    /// <summary>
    /// Shrinks a text box's words from the size the form gives them until they fit the box: no
    /// word wider than a line, no more lines than the box holds. A long name ("United Kingdom")
    /// in a narrow box under its flag was cut to its first letters.
    /// </summary>
    private static void FitLabel(Label label, int fontSize)
    {
        if (label.Size.X <= 1f || label.Size.Y <= 1f || label.Text.Length == 0)
        {
            return;
        }

        Font font = label.GetThemeFont("font");
        StyleBox? fill = label.GetThemeStylebox("normal");
        float width = label.Size.X - (fill?.GetMinimumSize().X ?? 0f) - 2f;
        string[] words = label.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int smallest = Math.Max(8, (int)(fontSize * 0.55f));
        for (int size = fontSize; ; size--)
        {
            label.AddThemeFontSizeOverride("font_size", size);
            bool wordsFit = true;
            foreach (string word in words)
            {
                wordsFit &= font.GetStringSize(word, HorizontalAlignment.Left, -1f, size).X <= width;
            }

            // The label's own count of lines, with its line spacing, against the lines it shows.
            if (size <= smallest || (wordsFit && label.GetLineCount() <= label.GetVisibleLineCount()))
            {
                return;
            }
        }
    }

    /// <summary>
    /// What the help box shows while nothing else is said there, such as the state of a network
    /// lobby and its chat; empty for nothing.
    /// </summary>
    public string RestingNote { get; set; } = string.Empty;

    /// <summary>
    /// The tables keep buttons the shipped game does not show (the tables have no visibility
    /// flag that was found). One gives itself away by lying across another button while standing
    /// out of line with every other button of the form.
    /// </summary>
    private static bool IsStrayButton(UiControl control, IReadOnlyList<UiControl> controls)
    {
        if (control.Kind != UiControlKind.Button)
        {
            return false;
        }

        bool overlaps = false;
        bool aligned = false;
        foreach (UiControl other in controls)
        {
            if (ReferenceEquals(other, control) || other.Kind != UiControlKind.Button)
            {
                continue;
            }

            aligned |= Mathf.Abs(other.Rect.Left - control.Rect.Left) < 0.002f;
            overlaps |= other.Rect.Left < control.Rect.Right - 0.002f && control.Rect.Left < other.Rect.Right - 0.002f
                && other.Rect.Top < control.Rect.Bottom - 0.002f && control.Rect.Top < other.Rect.Bottom - 0.002f;
        }

        return overlaps && !aligned;
    }

    private bool AddBackground(UiBackground background)
    {
        UiRect rect = background.Rect.IsEmpty ? UiRect.Full : background.Rect;
        if (background.Kind == UiBackgroundKind.Image && _form is not null && !_form.Rect.IsEmpty)
        {
            // The picture of a window fills the window: its controls line up with the picture
            // only then (seen on the random map window, whose own rectangle is a little smaller).
            rect = _form.Rect;
        }

        if (background.Kind == UiBackgroundKind.Scene3D)
        {
            if (!_scenes.TryGetValue(background.Texture, out MenuScene3D? scene))
            {
                scene = MenuScene3D.Create(_fileSystem, _dataPath, background.Texture, _loadTexture);
                _scenes[background.Texture] = scene;
                if (scene is not null)
                {
                    _sceneLayer.AddChild(scene);
                }
            }

            if (scene is not null)
            {
                scene.Visible = true;
                _framedScene = scene.Framed;
                return true;
            }

            return false;
        }

        var picture = new BackgroundPicture(background, _loadTexture, () => Size.Y > 0 ? AreaHeight() / 768f : 1f);
        if (!picture.HasTexture)
        {
            picture.Free();
            return false;
        }

        Place(picture, rect, null);
        return false;
    }

    private void AddControl(UiControl control)
    {
        if (control.Rect.IsEmpty || control.Rect.Right > 1.0005f || control.Rect.Bottom > 1.0005f
            || (control.Name.Contains("Test", StringComparison.OrdinalIgnoreCase) && _host?.KeepsTestControl(control) != true))
        {
            // Left-overs of the designers: test buttons and controls parked off the screen.
            return;
        }

        if (_host is not null && !_host.Shows(control))
        {
            return;
        }

        _fontIds[control.Name] = control.FontId;
        UiFont? font = _tables.FindFont(control.FontId);
        if (_host?.Custom(control, FontFor(font)) is Control custom)
        {
            Place(custom, control.Rect, font);
            return;
        }

        string text = control.TextId > 0 ? _strings.Text(control.TextId) : string.Empty;
        string? hostText = _host?.TextOf(control);
        text = hostText ?? text;
        if (_host is not null && AddHostedControl(control, font, text))
        {
            return;
        }

        var color = new Color(control.TextColor.Red / 255f, control.TextColor.Green / 255f, control.TextColor.Blue / 255f);
        if (control.TextColor is { Red: 0, Green: 0, Blue: 0 })
        {
            color = Colors.White;
        }

        color = _host?.TextColorOf(control) ?? color;
        switch (control.Kind)
        {
            case UiControlKind.Button:
                if (text.Length == 0)
                {
                    return;
                }

                var highlight = control.HighlightColor is { Red: 0, Green: 0, Blue: 0 }
                    ? new Color(0.93f, 0.79f, 0.03f)
                    : new Color(control.HighlightColor.Red / 255f, control.HighlightColor.Green / 255f, control.HighlightColor.Blue / 255f);
                var button = new TextButton
                {
                    // The title screen's buttons are bare words, and so is a button that sits in a
                    // slim well painted into the background.
                    Art = (_form is not null && _form.Name.StartsWith("Main Menu", StringComparison.OrdinalIgnoreCase))
                        || control.Rect.Bottom - control.Rect.Top < 0.03f
                        ? null
                        : _loadTexture("eegenericbutton"),
                    Text = text,
                    TextFont = FontFor(font),
                    Color = color,
                    HoverColor = highlight,
                    Shadow = font?.Shadow ?? true,
                    Alignment = control.Alignment,
                    Held = _host?.IsHeld(control) == true,
                };
                button.TakesRight = _host?.TakesRightClick(control) == true;
                button.Pressed += () =>
                {
                    ControlPressed?.Invoke(control);
                    LastClickWasRight = false;
                };
                string tip = _host?.TooltipOf(control) is { Length: > 0 } hostTip ? hostTip
                    : control.TooltipId > 0 ? _strings.Text(control.TooltipId) : string.Empty;
                button.MouseEntered += () => SetNote(tip);
                button.MouseExited += () => SetNote(string.Empty);
                Place(button, control.Rect, font);
                break;

            case UiControlKind.Label:
                if (text.Length == 0)
                {
                    return;
                }

                if (_form is not null && !_form.Name.StartsWith("Main Menu", StringComparison.OrdinalIgnoreCase)
                    && control.Rect.Bottom - control.Rect.Top >= 0.02f)
                {
                    // Words on a window sit in the game's gold-rimmed button frame, like the buttons
                    // beside them (Devin: plain text was hard to read on the parchment).
                    var framed = new TextButton
                    {
                        Art = _loadTexture("eegenericbutton"),
                        Text = text,
                        TextFont = FontFor(font),
                        Color = color,
                        HoverColor = color,
                        Shadow = font?.Shadow ?? true,
                        Alignment = 2,
                        Passive = true,
                    };
                    Place(framed, control.Rect, font);
                    if (hostText is not null)
                    {
                        _hostedTexts.Add((control, framed));
                    }

                    break;
                }

                Label plain = MakeLabel(text, font, color, control.Alignment, wrap: false);
                Place(plain, control.Rect, font);
                if (hostText is not null)
                {
                    _hostedTexts.Add((control, plain));
                }

                break;

            case UiControlKind.TextBox:
            case UiControlKind.MultiLineLabel:
                // A host's text (a recording's summary) stays; otherwise the box shows help.
                string? hosted = _host?.TextOf(control);
                Label box = MakeLabel(hosted ?? (_help is null ? RestingNote : string.Empty), font, color, control.Alignment, wrap: true);
                if (hosted is null)
                {
                    _help ??= box;
                }
                else
                {
                    box.ClipText = true;
                    _fitted.Add(box);
                }
                BackLabel(box);
                Place(box, control.Rect, font);
                break;

            case UiControlKind.EditBox:
                IMenuFormHost? editHost = _host;
                var edit = new LineEdit { Text = editHost?.TextOf(control) ?? "Player", MaxLength = editHost is null ? 24 : 48 };
                edit.AddThemeFontOverride("font", FontFor(font));
                if (editHost is not null)
                {
                    edit.TextChanged += text => editHost.Edited(control, text);
                }

                Place(edit, control.Rect, font);
                break;
        }
    }

    /// <summary>
    /// Text laid straight on a window's light picture gets the same dark fill the game's buttons
    /// have behind their words (Devin: white text was hard to read on the parchment).
    /// </summary>
    private void BackLabel(Label label)
    {
        if (_form is not null && _form.Name.StartsWith("Main Menu", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var fill = new StyleBoxFlat
        {
            BgColor = LabelFill,
            BorderColor = new Color(0.78f, 0.62f, 0.22f),
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            BorderWidthBottom = 2,
            ContentMarginLeft = 6f,
            ContentMarginRight = 6f,
            ContentMarginTop = 2f,
            ContentMarginBottom = 2f,
        };
        fill.SetCornerRadiusAll(3);
        label.AddThemeStyleboxOverride("normal", fill);
    }

    /// <summary>The dark brown-black inside the game's button art, a little see-through.</summary>
    private static readonly Color LabelFill = new(0.12f, 0.10f, 0.07f, 0.78f);

    private Label MakeLabel(string text, UiFont? font, Color color, int alignment, bool wrap)
    {
        var label = new Label
        {
            Text = text,
            ClipText = !wrap,
            AutowrapMode = wrap ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off,
            VerticalAlignment = wrap ? VerticalAlignment.Top : VerticalAlignment.Center,
            HorizontalAlignment = Across(alignment),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeFontOverride("font", FontFor(font));
        label.AddThemeColorOverride("font_color", color);
        if (font?.Shadow ?? false)
        {
            label.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.85f));
            label.AddThemeConstantOverride("shadow_offset_x", 2);
            label.AddThemeConstantOverride("shadow_offset_y", 2);
        }

        return label;
    }

    private Font FontFor(UiFont? font)
    {
        string face = font?.Face ?? "Tahoma";
        bool bold = font?.Bold ?? false;
        string key = face + (bold ? "|b" : "|r");
        if (_fonts.TryGetValue(key, out Font? cached))
        {
            return cached;
        }

        bool serif = face.StartsWith("Times", StringComparison.OrdinalIgnoreCase)
            || face.Contains("Roman", StringComparison.OrdinalIgnoreCase)
            || face.Contains("Garamond", StringComparison.OrdinalIgnoreCase);
        var system = new SystemFont
        {
            FontNames = serif
                ? new[] { face, "Times New Roman", "Liberation Serif", "DejaVu Serif", "serif" }
                : new[] { face, "Tahoma", "Verdana", "DejaVu Sans", "sans-serif" },
            FontWeight = bold ? 700 : 400,
            Antialiasing = TextServer.FontAntialiasing.Gray,
        };
        _fonts[key] = system;
        return system;
    }

    private void Place(Control control, UiRect rect, UiFont? font, bool wholeWindow = false)
    {
        (wholeWindow ? this : _area).AddChild(control);
        if (wholeWindow)
        {
            control.SetAnchorsPreset(LayoutPreset.FullRect);
            MoveChild(control, 0);
            return;
        }

        _placed.Add(new Placed(control, rect, font?.Size ?? 12, _designHeight));
    }

    private float AreaHeight() => Mathf.Min(Size.Y, Size.X / DesignAspect);

    /// <summary>Lays the form out again for the current window size.</summary>
    private void Arrange()
    {
        float height = AreaHeight();
        float width = height * DesignAspect;
        _area.Position = new Vector2((Size.X - width) / 2f, (Size.Y - height) / 2f);
        _area.Size = new Vector2(width, height);
        ArrangeBars(width, height);
        foreach (Placed placed in _placed)
        {
            placed.Control.Position = new Vector2(placed.Rect.Left * width, placed.Rect.Top * height);
            placed.Control.Size = new Vector2((placed.Rect.Right - placed.Rect.Left) * width, (placed.Rect.Bottom - placed.Rect.Top) * height);
            // Each form's lettering scales with its own design height: a window drawn for 768 lines
            // over a screen drawn for 1200 leaves the screen's words as they were.
            int fontSize = Math.Max(8, Mathf.RoundToInt(placed.FontPoints * PointsToPixels * height / placed.DesignHeight));
            switch (placed.Control)
            {
                case TextButton button:
                    button.FontSize = fontSize;
                    button.QueueRedraw();
                    break;
                case Label or LineEdit:
                    placed.Control.AddThemeFontSizeOverride("font_size", fontSize);
                    if (placed.Control == _help)
                    {
                        _helpFontSize = fontSize;
                        _helpArea = placed.Control.Size with { Y = (placed.Rect.Bottom - placed.Rect.Top) * height };
                        FitHelp();
                    }
                    else if (placed.Control == _coveredHelp)
                    {
                        FitHelpText(_coveredHelp, placed.Control.Size with { Y = (placed.Rect.Bottom - placed.Rect.Top) * height }, fontSize);
                    }
                    else if (placed.Control is Label fitted && _fitted.Contains(fitted))
                    {
                        FitLabel(fitted, fontSize);
                    }

                    break;
                case IMenuTextSize sized:
                    sized.FontSize = fontSize;
                    placed.Control.QueueRedraw();
                    break;
                case CheckBox radio when radio.HasMeta(SizedMeta):
                    radio.AddThemeFontSizeOverride("font_size", fontSize);
                    break;
                default:
                    placed.Control.QueueRedraw();
                    break;
            }
        }
    }

    /// <summary>
    /// A framed scene is a picture made for a 4:3 screen: its gold frame ends at the edge of that
    /// area, so what the camera sees beyond it on a wider or taller window is blacked out.
    /// </summary>
    private void ArrangeBars(float width, float height)
    {
        const float extraX = 0f;
        const float extraY = 0f;
        float left = _area.Position.X - extraX;
        float right = _area.Position.X + width + extraX;
        float top = _area.Position.Y - extraY;
        float bottom = _area.Position.Y + height + extraY;
        var rects = new[]
        {
            new Rect2(0f, 0f, left, Size.Y),
            new Rect2(right, 0f, Size.X - right, Size.Y),
            new Rect2(0f, 0f, Size.X, top),
            new Rect2(0f, bottom, Size.X, Size.Y - bottom),
        };
        for (int i = 0; i < _bars.Length; i++)
        {
            bool needed = _framedScene && rects[i].Size.X > 0.5f && rects[i].Size.Y > 0.5f;
            _bars[i].Visible = needed;
            if (needed)
            {
                _bars[i].Position = rects[i].Position;
                _bars[i].Size = rects[i].Size;
            }
        }
    }

    private sealed record Placed(Control Control, UiRect Rect, int FontPoints, float DesignHeight);

    /// <summary>A caption that lights up under the pointer and can be clicked, as on the original menus.</summary>
    private sealed partial class TextButton : Control
    {
        private bool _hover;
        private bool _down;

        public event Action? Pressed;

        private string _text = string.Empty;

        public string Text
        {
            get => _text;
            set
            {
                _text = value;
                QueueRedraw();
            }
        }

        public Font TextFont { get; init; } = ThemeDB.FallbackFont;

        public int FontSize { get; set; } = 16;

        private Color _color = Colors.White;
        private Color _hoverColor = Colors.Yellow;

        public Color Color
        {
            get => _color;
            set
            {
                _color = value;
                QueueRedraw();
            }
        }

        public Color HoverColor
        {
            get => _hoverColor;
            set
            {
                _hoverColor = value;
                QueueRedraw();
            }
        }

        public bool Shadow { get; init; }

        /// <summary>
        /// The game's button picture, or null for a bare caption: the upper half is the resting
        /// button and the lower half the lit one; its gold rim stays the same width at any size.
        /// </summary>
        public Texture2D? Art { get; init; }

        public int Alignment { get; init; } = 2;

        /// <summary>True for words in a frame that cannot be clicked: no hover light, clicks pass through.</summary>
        public bool Passive { get; init; }

        /// <summary>Drawn lit, as while pressed, with gold words: the open tab.</summary>
        public bool Held { get; init; }

        /// <summary>The gold of a held button's words.</summary>
        private static readonly Color HeldColor = new(0.93f, 0.79f, 0.03f);

        public override void _Ready()
        {
            if (Passive)
            {
                MouseFilter = MouseFilterEnum.Ignore;
                return;
            }

            MouseDefaultCursorShape = CursorShape.PointingHand;
            MouseEntered += () =>
            {
                _hover = true;
                QueueRedraw();
            };
            MouseExited += () =>
            {
                _hover = false;
                _down = false;
                QueueRedraw();
            };
        }

        /// <summary>Whether the right mouse button presses it too.</summary>
        public bool TakesRight { get; set; }

        public override void _GuiInput(InputEvent inputEvent)
        {
            if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } click
                && (click.ButtonIndex == MouseButton.Left || TakesRight))
            {
                if (click.Pressed)
                {
                    _down = true;
                    LastClickWasRight = click.ButtonIndex == MouseButton.Right;
                }
                else if (_down)
                {
                    _down = false;
                    Pressed?.Invoke();
                }

                QueueRedraw();
                AcceptEvent();
            }
        }

        public override void _Draw()
        {
            HorizontalAlignment alignment = Across(Alignment);
            if (Art is not null)
            {
                DrawArt(Art);
            }

            float ascent = TextFont.GetAscent(FontSize);
            float descent = TextFont.GetDescent(FontSize);
            var origin = new Vector2(0f, ((Size.Y - ascent - descent) / 2f) + ascent + (_down ? 1f : 0f));
            if (Shadow)
            {
                float offset = Mathf.Max(1f, FontSize / 18f);
                DrawString(TextFont, origin + new Vector2(offset, offset), Text, alignment, Size.X, FontSize, new Color(0f, 0f, 0f, 0.85f));
            }

            DrawString(TextFont, origin, Text, alignment, Size.X, FontSize, Held ? HeldColor : _hover ? HoverColor : Color);
        }
    }

    private sealed partial class TextButton
    {
        private static readonly Dictionary<Texture2D, (Rect2 Idle, Rect2 Lit, float Rim)> ArtLayouts = new();

        /// <summary>
        /// Finds the button pictures inside the texture: solid-rimmed bands stacked from the top,
        /// the first for the resting button and the second for the lit one.
        /// </summary>
        private static (Rect2 Idle, Rect2 Lit, float Rim) LayoutOf(Texture2D art)
        {
            if (ArtLayouts.TryGetValue(art, out (Rect2 Idle, Rect2 Lit, float Rim) known))
            {
                return known;
            }

            Vector2 size = art.GetSize();
            var whole = new Rect2(Vector2.Zero, size);
            (Rect2 Idle, Rect2 Lit, float Rim) layout = (whole, whole, Mathf.Max(2f, size.Y / 16f));
            Image? image = art.GetImage();
            if (image is not null && image.GetWidth() > 8 && image.GetHeight() > 8)
            {
                if (image.IsCompressed())
                {
                    image.Decompress();
                }

                int width = image.GetWidth();
                int height = image.GetHeight();
                int middle = width / 2;
                bool Solid(int x, int y) => image.GetPixel(x, y).A > 0.5f;
                bool Used(int y) => Solid(8, y) || Solid(middle, y);
                var bands = new List<(int Top, int Bottom)>();
                int start = -1;
                for (int y = 0; y <= height; y++)
                {
                    bool used = y < height && Used(y);
                    if (used && start < 0)
                    {
                        start = y;
                    }
                    else if (!used && start >= 0)
                    {
                        if (y - start >= 8)
                        {
                            bands.Add((start, y));
                        }

                        start = -1;
                    }
                }

                if (bands.Count > 0)
                {
                    int left = 0;
                    while (left < middle && !Solid(left, bands[0].Top + ((bands[0].Bottom - bands[0].Top) / 2)))
                    {
                        left++;
                    }

                    int rim = 0;
                    while (bands[0].Top + rim < bands[0].Bottom && Solid(middle, bands[0].Top + rim))
                    {
                        rim++;
                    }

                    Rect2 Band(int index) => new(left, bands[index].Top, width - (2 * left), bands[index].Bottom - bands[index].Top);
                    float bandHeight = bands[0].Bottom - bands[0].Top;
                    layout = (Band(0), Band(Math.Min(1, bands.Count - 1)), Mathf.Clamp(rim, 2f, bandHeight / 3f));
                }
            }

            ArtLayouts[art] = layout;
            return layout;
        }

        private void DrawArt(Texture2D art)
        {
            (Rect2 rest, Rect2 lit, float rim) = LayoutOf(art);
            Rect2 source = _hover || _down || Held ? lit : rest;
            float border = Mathf.Min(Mathf.Max(3f, Size.Y / 5f), Mathf.Min(Size.X, Size.Y) / 2f);
            float[] sourceX = { source.Position.X, source.Position.X + rim, source.End.X - rim, source.End.X };
            float[] sourceY = { source.Position.Y, source.Position.Y + rim, source.End.Y - rim, source.End.Y };
            float[] targetX = { 0f, border, Size.X - border, Size.X };
            float[] targetY = { 0f, border, Size.Y - border, Size.Y };
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 3; column++)
                {
                    DrawTextureRectRegion(
                        art,
                        new Rect2(targetX[column], targetY[row], targetX[column + 1] - targetX[column], targetY[row + 1] - targetY[row]),
                        new Rect2(sourceX[column], sourceY[row], sourceX[column + 1] - sourceX[column], sourceY[row + 1] - sourceY[row]));
                }
            }
        }
    }

    /// <summary>A flat background of a form: a picture, a part of a picture, or a frame with a fixed border.</summary>
    private sealed partial class BackgroundPicture : Control
    {
        private readonly UiBackground _background;
        private readonly Func<float> _scale;
        private readonly Texture2D? _single;
        private readonly List<(Texture2D Texture, int Row, int Column)> _tiles = new();

        public BackgroundPicture(UiBackground background, Func<string, Texture2D?> loadTexture, Func<float> scale)
        {
            _background = background;
            _scale = scale;
            MouseFilter = MouseFilterEnum.Ignore;
            string name = background.TextureName;
            _single = loadTexture(name);
            if (_single is null && background.Kind == UiBackgroundKind.Image)
            {
                // Large pictures are cut into 256 pixel tiles named name_row_column, counted from 1.
                int rows = Math.Max(1, (background.SourceBottom - background.SourceTop + TileSize - 1) / TileSize);
                int columns = Math.Max(1, (background.SourceRight - background.SourceLeft + TileSize - 1) / TileSize);
                for (int row = 0; row < rows; row++)
                {
                    for (int column = 0; column < columns; column++)
                    {
                        Texture2D? tile = loadTexture($"{name}_{row + 1}_{column + 1}");
                        if (tile is not null)
                        {
                            _tiles.Add((tile, row, column));
                        }
                    }
                }
            }

            float alpha = background.Alpha > 0f && background.Kind == UiBackgroundKind.Frame ? background.Alpha : 1f;
            Modulate = new Color(1f, 1f, 1f, alpha);
        }

        public bool HasTexture => _single is not null || _tiles.Count > 0;

        public override void _Draw()
        {
            var whole = new Rect2(Vector2.Zero, Size);
            float sourceWidth = _background.SourceRight - _background.SourceLeft;
            float sourceHeight = _background.SourceBottom - _background.SourceTop;
            if (_tiles.Count > 0 && sourceWidth > 0f && sourceHeight > 0f)
            {
                var unit = new Vector2(Size.X / sourceWidth, Size.Y / sourceHeight);
                foreach ((Texture2D texture, int row, int column) in _tiles)
                {
                    float left = column * TileSize;
                    float top = row * TileSize;
                    float width = Mathf.Min(TileSize, sourceWidth - left);
                    float height = Mathf.Min(TileSize, sourceHeight - top);
                    var target = new Rect2(left * unit.X, top * unit.Y, (width * unit.X) + 0.5f, (height * unit.Y) + 0.5f);
                    var source = new Rect2(0f, 0f, width * texture.GetWidth() / TileSize, height * texture.GetHeight() / TileSize);
                    DrawTextureRectRegion(texture, target, source);
                }

                return;
            }

            if (_single is null)
            {
                return;
            }

            Vector2 textureSize = _single.GetSize();
            if (_background.Kind == UiBackgroundKind.Frame)
            {
                float inset = _background.SourceInset > 0 ? _background.SourceInset : _background.BorderWidth;
                float border = Mathf.Max(1f, _background.BorderWidth * _scale());
                DrawFrame(_single, whole, textureSize, Mathf.Min(inset, textureSize.X / 2f - 1f), Mathf.Min(border, Mathf.Min(Size.X, Size.Y) / 2f));
                return;
            }

            if (sourceWidth > 0f && sourceHeight > 0f && sourceWidth <= textureSize.X && sourceHeight <= textureSize.Y)
            {
                DrawTextureRectRegion(_single, whole, new Rect2(_background.SourceLeft, _background.SourceTop, sourceWidth, sourceHeight));
                return;
            }

            DrawTextureRect(_single, whole, false);
        }

        private void DrawFrame(Texture2D texture, Rect2 target, Vector2 textureSize, float inset, float border)
        {
            if (inset <= 0f || border <= 0f)
            {
                DrawTextureRect(texture, target, false);
                return;
            }

            float[] sourceX = { 0f, inset, textureSize.X - inset, textureSize.X };
            float[] sourceY = { 0f, inset, textureSize.Y - inset, textureSize.Y };
            float[] targetX = { target.Position.X, target.Position.X + border, target.End.X - border, target.End.X };
            float[] targetY = { target.Position.Y, target.Position.Y + border, target.End.Y - border, target.End.Y };
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 3; column++)
                {
                    var from = new Rect2(sourceX[column], sourceY[row], sourceX[column + 1] - sourceX[column], sourceY[row + 1] - sourceY[row]);
                    var to = new Rect2(targetX[column], targetY[row], targetX[column + 1] - targetX[column], targetY[row + 1] - targetY[row]);
                    if (to.Size.X > 0f && to.Size.Y > 0f)
                    {
                        DrawTextureRectRegion(texture, to, from);
                    }
                }
            }
        }
    }
}
