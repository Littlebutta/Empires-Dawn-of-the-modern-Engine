using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// What a screen needs from the program behind it. The layout, art and fixed texts come from the
/// game's own UI tables; the host supplies what changes: which controls take part, the choices
/// in a drop-down, whether a box is ticked.
/// </summary>
public interface IMenuFormHost
{
    /// <summary>
    /// The controls to build, from the form's own: the host may move them or add copies, for
    /// example more player rows than the form was drawn with.
    /// </summary>
    IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls);

    /// <summary>The colours a colour button offers when clicked; null or empty offers none.</summary>
    IReadOnlyList<Color>? PaletteOf(UiControl control);

    /// <summary>False leaves a control of the form out.</summary>
    bool Shows(UiControl control);

    /// <summary>Text to show instead of the control's own, or null to keep that.</summary>
    string? TextOf(UiControl control);

    /// <summary>The choices of a drop-down and which one is chosen; null when it has none.</summary>
    IReadOnlyList<string>? OptionsOf(UiControl control, out int selected);

    /// <summary>The user picked a choice of a drop-down.</summary>
    void Chosen(UiControl control, int index);

    /// <summary>Whether a check box is ticked; null when the host does not know the box.</summary>
    bool? CheckedOf(UiControl control);

    /// <summary>The user ticked or cleared a check box.</summary>
    void Toggled(UiControl control, bool ticked);

    /// <summary>The colour a colour button shows; null hides it.</summary>
    Color? ColorOf(UiControl control);

    /// <summary>
    /// The texture a picture control shows (a bitmap or a picture button), by its name in the
    /// game's textures folder; null leaves the control out. <paramref name="dimmed"/> greys a
    /// picture that cannot be chosen.
    /// </summary>
    string? PictureOf(UiControl control, out bool dimmed);

    /// <summary>The mouse wheel turned over the form, by a number of steps (down is positive). True when the form changed.</summary>
    bool Scrolled(int steps);

    /// <summary>
    /// Whether a button also answers the right mouse button (then <see cref="OriginalMenu.LastClickWasRight"/>
    /// tells which one pressed it), as the tribute buttons do: left adds, right takes away.
    /// </summary>
    bool TakesRightClick(UiControl control) => false;

    /// <summary>Where a slider stands and how many steps it has (0 to steps); null leaves it out.</summary>
    int? SliderOf(UiControl control, out int steps)
    {
        steps = 0;
        return null;
    }

    /// <summary>The user moved a slider to a step.</summary>
    void Slid(UiControl control, int value)
    {
    }

    /// <summary>The lines of a list box and which one is chosen (-1 for none); null leaves it out.</summary>
    IReadOnlyList<string>? ItemsOf(UiControl control, out int selected)
    {
        selected = -1;
        return null;
    }

    /// <summary>The user chose a line of a list box; <paramref name="twice"/> for a double click.</summary>
    void Picked(UiControl control, int index, bool twice)
    {
    }

    /// <summary>The user changed the text of an edit box (its first text comes from <see cref="TextOf"/>).</summary>
    void Edited(UiControl control, string text)
    {
    }

    /// <summary>
    /// Where the form shows a scroll bar for rows that do not all fit, and how far it is
    /// scrolled: the first row on show, the rows on show and the rows there are. False for none.
    /// </summary>
    bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total);

    /// <summary>
    /// A control the host draws itself in the control's place (a bar of figures, a line graph),
    /// in the form's font for it; null builds the form's own control.
    /// </summary>
    Control? Custom(UiControl control, Font font) => null;

    /// <summary>False leaves one of the form's background pictures out (a victory or a defeat picture).</summary>
    bool ShowsBackground(UiBackground background) => true;

    /// <summary>
    /// The words that show while the mouse rests on a picture button, or in the help box while
    /// it rests on a text button (instead of the button's own tip); null or empty for none.
    /// </summary>
    string? TooltipOf(UiControl control) => null;

    /// <summary>True for a button drawn held down, lit like a pressed one: the open tab of a form whose tabs are buttons.</summary>
    bool IsHeld(UiControl control) => false;

    /// <summary>
    /// The colour of a caption's words instead of the form's, as the original's colour codes
    /// ("/r0/g255/b0") give them; null keeps the form's. The lobby's ping column uses it.
    /// </summary>
    Color? TextColorOf(UiControl control) => null;

    /// <summary>
    /// True for a control with "Test" in its name that the form really uses (the Game Settings
    /// screen's Test Sound Volume button); other such controls are the designers' left-overs and
    /// stay out.
    /// </summary>
    bool KeepsTestControl(UiControl control) => false;
}

/// <summary>A control drawn by a host that writes text: the menu sets its font size to the window's size.</summary>
public interface IMenuTextSize
{
    /// <summary>The size of its text in pixels.</summary>
    int FontSize { get; set; }
}

/// <summary>The controls of a hosted form: drop-downs, check boxes, colour buttons and sliders.</summary>
public partial class OriginalMenu
{
    private const int CheckBoxKind = 2;
    private const int SliderKind = 17;
    private const int ColorButtonKind = 31;
    private const int ComboKind = 36;
    private const int BitmapKind = 0;
    private const int PictureButtonKind = 1025;

    /// <summary>
    /// A technology's button (the Civilization Transition window's choices): Empires_DMW.exe fills
    /// one with a technology at 0x76e871, which sets the technology's picture and the order its
    /// click sends. Drawn as a picture button with the picture the host names.
    /// </summary>
    private const int TechButtonKind = 1000;
    private const int ListBoxKind = 22;
    private const int OldListBoxKind = 9;

    /// <summary>
    /// A radio button: one of a group of which one is chosen (the chat box's "Allies", "All",
    /// "Enemies" and "Custom"). The host says which is chosen through <see cref="IMenuFormHost.CheckedOf"/>
    /// and hears a click through <see cref="IMenuFormHost.Toggled"/>.
    /// </summary>
    private const int RadioButtonKind = 11;

    /// <summary>Marks a check box whose words take the form's font size (the radio buttons).</summary>
    private const string SizedMeta = "openedmw_sized";

    private IMenuFormHost? _host;
    private PopupMenu? _popup;
    private UiControl? _popupControl;
    private Control? _popupAnchor;
    private PopupPanel? _palette;
    private ScrollStrip? _scrollStrip;
    private bool _scrollDragging;
    private float _scrollGrab;

    /// <summary>
    /// When set, a form shown over the game is see-through while the mouse is away from it, so the
    /// match can be watched, and solid again as soon as the mouse comes over it.
    /// </summary>
    public bool FadeWhenMouseAway { get; set; }

    private const float AwayAlpha = 0.35f;

    /// <summary>
    /// When set, a press of the left or right mouse button outside the form's own rectangle raises
    /// <see cref="ClickedOutside"/>: the Civilization Transition window closes so (its
    /// EEUIECSEEscape click events, Empires_DMW.exe 0x417a39, close the form when the form's
    /// rectangle does not contain the click). Cleared each time a form is shown.
    /// </summary>
    public bool ClosesOnClickOutside { get; set; }

    /// <summary>The mouse was pressed outside the form while <see cref="ClosesOnClickOutside"/> is set.</summary>
    public event Action? ClickedOutside;

    /// <summary>
    /// A press that no control of the form took: the menu itself catches it (it covers the whole
    /// window and stops the mouse; its pictures and words let presses through).
    /// </summary>
    public override void _GuiInput(InputEvent inputEvent) => OnBackdropInput(inputEvent);

    /// <summary>A press on the game around a form shown over it.</summary>
    private void OnBackdropInput(InputEvent inputEvent)
    {
        if (!ClosesOnClickOutside || _form is null || _form.Rect.IsEmpty || _area.Size.X <= 0f || _area.Size.Y <= 0f
            || inputEvent is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click)
        {
            return;
        }

        Vector2 at = (click.GlobalPosition - _area.GlobalPosition) / _area.Size;
        if (at.X < _form.Rect.Left || at.X > _form.Rect.Right || at.Y < _form.Rect.Top || at.Y > _form.Rect.Bottom)
        {
            AcceptEvent();
            ClickedOutside?.Invoke();
        }
    }

    public override void _Process(double delta)
    {
        if (!FadeWhenMouseAway || !IsVisibleInTree())
        {
            if (_area.Modulate.A < 1f)
            {
                _area.Modulate = Colors.White;
            }

            return;
        }

        Rect2? window = null;
        foreach (Node child in _area.GetChildren())
        {
            if (child is Control { Visible: true } control)
            {
                Rect2 rect = control.GetGlobalRect();
                window = window is { } so_far ? so_far.Merge(rect) : rect;
            }
        }

        bool inside = window is { } area && area.HasPoint(GetGlobalMousePosition())
            || (_popup?.Visible ?? false) || (_palette?.Visible ?? false) || _scrollDragging;
        float wanted = inside ? 1f : AwayAlpha;
        float alpha = Mathf.MoveToward(_area.Modulate.A, wanted, (float)delta * 4f);
        if (!Mathf.IsEqualApprox(alpha, _area.Modulate.A))
        {
            _area.Modulate = new Color(1f, 1f, 1f, alpha);
        }
    }

    /// <summary>The mouse wheel scrolls a hosted form that has more rows than it shows.</summary>
    public override void _Input(InputEvent inputEvent)
    {
        if (_host is null || !IsVisibleInTree() || (_popup?.Visible ?? false) || (_palette?.Visible ?? false))
        {
            return;
        }

        if (_scrollDragging)
        {
            // The thumb of the scroll bar follows the pointer until the button is let go.
            if (inputEvent is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left })
            {
                _scrollDragging = false;
            }
            else if (inputEvent is InputEventMouseMotion motion && _scrollStrip is not null && IsInstanceValid(_scrollStrip))
            {
                int rows = _scrollStrip.StepsTo(motion.GlobalPosition.Y - _scrollGrab);
                if (rows != 0 && _host.Scrolled(rows))
                {
                    HostedChange?.Invoke();
                }
            }

            return;
        }

        if (inputEvent is not InputEventMouseButton { Pressed: true } button)
        {
            return;
        }

        int steps = button.ButtonIndex switch
        {
            MouseButton.WheelDown => 1,
            MouseButton.WheelUp => -1,
            _ => 0,
        };
        if (steps != 0 && _host.Scrolled(steps))
        {
            GetViewport().SetInputAsHandled();
            HostedChange?.Invoke();
        }
    }

    /// <summary>Raised after a hosted control changed, so the host can show the form again.</summary>
    public event Action? HostedChange;

    /// <summary>Builds a control whose content comes from the host. False when it is an ordinary one.</summary>
    private bool AddHostedControl(UiControl control, UiFont? font, string text)
    {
        IMenuFormHost host = _host!;
        int kind = (int)control.Kind;
        if (control.Kind == UiControlKind.Label && host.OptionsOf(control, out _) is { Count: > 0 })
        {
            // The host turned a caption into a drop-down list (the lobby's difficulty).
            kind = ComboKind;
        }

        switch (kind)
        {
            case ComboKind:
            {
                IReadOnlyList<string>? options = host.OptionsOf(control, out int selected);
                if (options is null || options.Count == 0)
                {
                    return true;
                }

                var combo = new TextButton
                {
                    Art = _loadTexture("eegenericbutton"),
                    Text = options[Math.Clamp(selected, 0, options.Count - 1)],
                    TextFont = FontFor(font),
                    Color = Colors.White,
                    HoverColor = new Color(0.93f, 0.79f, 0.03f),
                    Shadow = font?.Shadow ?? true,
                    Alignment = 2,
                };
                if (options.Count > 1)
                {
                    combo.Pressed += () => OpenChoices(control, combo, options);
                }

                Place(combo, control.Rect, font);
                _combos[control.Name] = (control, combo);
                return true;
            }

            case CheckBoxKind:
            {
                bool? ticked = host.CheckedOf(control);
                if (ticked is null)
                {
                    return true;
                }

                var box = new CheckBox { Text = text, ButtonPressed = ticked.Value, ClipText = true, MouseDefaultCursorShape = CursorShape.PointingHand };
                box.AddThemeFontOverride("font", FontFor(font));
                StyleCheckBox(box);
                box.Toggled += on =>
                {
                    host.Toggled(control, on);
                    HostedChange?.Invoke();
                };
                Place(box, control.Rect, font);
                _checks[control.Name] = box;
                _hostedChecks.Add((control, box));
                return true;
            }

            case RadioButtonKind:
            {
                bool? chosen = host.CheckedOf(control);
                if (chosen is null)
                {
                    return true;
                }

                // Never takes the keyboard: the chat box's text keeps it while a choice is clicked.
                var radio = new CheckBox { Text = text, ButtonPressed = chosen.Value, ClipText = true, FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
                radio.AddThemeFontOverride("font", FontFor(font));
                radio.SetMeta(SizedMeta, true);
                StyleCheckBox(radio);
                _radioOff ??= RadioTexture(false);
                _radioOn ??= RadioTexture(true);
                radio.AddThemeIconOverride("unchecked", _radioOff);
                radio.AddThemeIconOverride("checked", _radioOn);
                radio.Toggled += on =>
                {
                    if (!on)
                    {
                        // A choice is cleared only by choosing another one.
                        radio.SetPressedNoSignal(true);
                        return;
                    }

                    host.Toggled(control, true);
                    ControlPressed?.Invoke(control);
                    RefreshHostedChecks();
                };
                Place(radio, control.Rect, font);
                _checks[control.Name] = radio;
                _hostedChecks.Add((control, radio));
                return true;
            }

            case BitmapKind:
            case PictureButtonKind:
            case TechButtonKind:
            {
                string? name = host.PictureOf(control, out bool dimmed);
                Texture2D? texture = name is null ? null : PictureTexture(name);
                if (name is null)
                {
                    return true;
                }

                var picture = new TextureButton
                {
                    TextureNormal = texture,
                    IgnoreTextureSize = true,
                    StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered,
                    Modulate = dimmed ? new Color(0.45f, 0.45f, 0.45f) : Colors.White,
                    MouseDefaultCursorShape = dimmed ? CursorShape.Arrow : CursorShape.PointingHand,
                    TooltipText = host.TooltipOf(control) ?? string.Empty,
                };
                if (host.TakesRightClick(control))
                {
                    picture.ButtonMask = MouseButtonMask.Left | MouseButtonMask.Right;
                    picture.GuiInput += inputEvent =>
                    {
                        if (inputEvent is InputEventMouseButton { Pressed: true } click)
                        {
                            LastClickWasRight = click.ButtonIndex == MouseButton.Right;
                        }
                    };
                }

                picture.Pressed += () =>
                {
                    ControlPressed?.Invoke(control);
                    LastClickWasRight = false;
                };
                Place(picture, control.Rect, font);
                return true;
            }

            case ColorButtonKind:
            {
                Color? swatch = host.ColorOf(control);
                if (swatch is null)
                {
                    return true;
                }

                var frame = new Panel();
                var style = new StyleBoxFlat
                {
                    BgColor = swatch.Value,
                    BorderColor = new Color(0.82f, 0.68f, 0.2f),
                    BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
                };
                frame.AddThemeStyleboxOverride("panel", style);
                frame.MouseDefaultCursorShape = CursorShape.PointingHand;
                frame.GuiInput += inputEvent =>
                {
                    if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                    {
                        OpenPalette(control, frame);
                    }
                };
                Place(frame, Inset(control.Rect, 0.15f), font);
                return true;
            }

            case SliderKind:
            {
                int? value = host.SliderOf(control, out int steps);
                if (value is null || steps < 1)
                {
                    return true;
                }

                var slider = new HSlider
                {
                    MinValue = 0,
                    MaxValue = steps,
                    Step = 1,
                    Value = value.Value,
                    TickCount = steps + 1,
                    TicksOnBorders = true,
                    MouseDefaultCursorShape = CursorShape.PointingHand,
                };
                // Gold like the game's frames, on a dark groove.
                slider.AddThemeStyleboxOverride("slider", new StyleBoxFlat
                {
                    BgColor = new Color(0.08f, 0.07f, 0.05f, 0.9f),
                    BorderColor = new Color(0.82f, 0.68f, 0.2f),
                    BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
                    ContentMarginTop = 3, ContentMarginBottom = 3,
                });
                slider.AddThemeStyleboxOverride("grabber_area", new StyleBoxFlat { BgColor = new Color(0.82f, 0.68f, 0.2f, 0.85f), ContentMarginTop = 3, ContentMarginBottom = 3 });
                slider.AddThemeStyleboxOverride("grabber_area_highlight", new StyleBoxFlat { BgColor = new Color(0.93f, 0.79f, 0.03f), ContentMarginTop = 3, ContentMarginBottom = 3 });
                slider.ValueChanged += changed =>
                {
                    host.Slid(control, (int)Math.Round(changed));
                    HostedChange?.Invoke();
                };
                string tip = control.TooltipId > 0 ? _strings.Text(control.TooltipId) : string.Empty;
                slider.MouseEntered += () => SetNote(tip);
                slider.MouseExited += () => SetNote(string.Empty);
                Place(slider, control.Rect, font);
                _sliders[control.Name] = slider;
                return true;
            }

            case ListBoxKind:
            case OldListBoxKind:
            {
                IReadOnlyList<string>? items = host.ItemsOf(control, out int chosen);
                if (items is null)
                {
                    return true;
                }

                // Gold-rimmed dark list like the game's frames, in the game's font.
                var list = new ItemList { SelectMode = ItemList.SelectModeEnum.Single, AllowReselect = true };
                list.AddThemeFontOverride("font", FontFor(font));
                list.AddThemeColorOverride("font_color", Colors.White);
                list.AddThemeColorOverride("font_selected_color", new Color(0.93f, 0.79f, 0.03f));
                list.AddThemeStyleboxOverride("panel", new StyleBoxFlat
                {
                    BgColor = new Color(0.05f, 0.045f, 0.035f, 0.88f),
                    BorderColor = new Color(0.82f, 0.68f, 0.2f),
                    BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
                    ContentMarginLeft = 6, ContentMarginTop = 4, ContentMarginRight = 6, ContentMarginBottom = 4,
                });
                foreach (string item in items)
                {
                    list.AddItem(item);
                }

                if (chosen >= 0 && chosen < items.Count)
                {
                    list.Select(chosen);
                }

                list.ItemSelected += index =>
                {
                    host.Picked(control, (int)index, false);
                    HostedChange?.Invoke();
                };
                list.ItemActivated += index => host.Picked(control, (int)index, true);
                Place(list, control.Rect, font);
                return true;
            }

            case (int)UiControlKind.Button when text.Length == 0:
                return true;

            default:
                return false;
        }
    }

    private readonly Dictionary<Texture2D, Texture2D> _cropped = new();
    private static Texture2D? _tickOff;
    private static Texture2D? _tickOn;

    /// <summary>
    /// A check box in the menus' look: a dark panel with a gold rim like the other captions,
    /// white text that turns gold under the pointer, and a gold box that a gold mark fills.
    /// </summary>
    private static void StyleCheckBox(CheckBox box)
    {
        var gold = new Color(0.82f, 0.68f, 0.2f);
        StyleBoxFlat Panel(float light) => new()
        {
            BgColor = new Color(0.06f * light, 0.05f * light, 0.035f * light, 0.85f),
            BorderColor = gold,
            BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
            ContentMarginLeft = 8, ContentMarginRight = 6,
        };
        box.AddThemeStyleboxOverride("normal", Panel(1f));
        box.AddThemeStyleboxOverride("pressed", Panel(1f));
        box.AddThemeStyleboxOverride("hover", Panel(1.8f));
        box.AddThemeStyleboxOverride("hover_pressed", Panel(1.8f));
        box.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        foreach (string name in new[] { "font_color", "font_pressed_color", "font_focus_color" })
        {
            box.AddThemeColorOverride(name, Colors.White);
        }

        box.AddThemeColorOverride("font_hover_color", new Color(0.93f, 0.79f, 0.03f));
        box.AddThemeColorOverride("font_hover_pressed_color", new Color(0.93f, 0.79f, 0.03f));
        box.AddThemeColorOverride("font_shadow_color", Colors.Black);
        box.AddThemeConstantOverride("shadow_offset_x", 1);
        box.AddThemeConstantOverride("shadow_offset_y", 1);
        _tickOff ??= TickTexture(false);
        _tickOn ??= TickTexture(true);
        box.AddThemeIconOverride("unchecked", _tickOff);
        box.AddThemeIconOverride("checked", _tickOn);
    }

    private static Texture2D? _radioOff;
    private static Texture2D? _radioOn;

    /// <summary>A 16-pixel gold ring, empty or with a gold dot: the mark of a radio button.</summary>
    private static Texture2D RadioTexture(bool on)
    {
        const int Size = 16;
        var image = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        var gold = new Color(0.82f, 0.68f, 0.2f);
        var dark = new Color(0.06f, 0.05f, 0.035f, 0.9f);
        var centre = new Vector2((Size - 1) / 2f, (Size - 1) / 2f);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float distance = new Vector2(x, y).DistanceTo(centre);
                Color pixel = distance > 7.6f ? Colors.Transparent
                    : distance > 6f ? gold
                    : on && distance < 3.6f ? gold.Lightened(0.25f)
                    : dark;
                image.SetPixel(x, y, pixel);
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// Asks the host again which check boxes and radio buttons are ticked and shows that, without
    /// raising their clicks (the chat box's Tab moves its choice this way).
    /// </summary>
    public void RefreshHostedChecks()
    {
        if (_host is null)
        {
            return;
        }

        foreach ((UiControl control, CheckBox box) in _hostedChecks)
        {
            if (IsInstanceValid(box) && _host.CheckedOf(control) is bool ticked)
            {
                box.SetPressedNoSignal(ticked);
            }
        }
    }

    /// <summary>A 16-pixel gold box, empty or with a gold cross-hatched mark.</summary>
    private static Texture2D TickTexture(bool on)
    {
        const int Size = 16;
        var image = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        var gold = new Color(0.86f, 0.71f, 0.22f);
        var dark = new Color(0.03f, 0.03f, 0.02f, 0.95f);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool rim = x < 2 || y < 2 || x >= Size - 2 || y >= Size - 2;
                bool mark = on && x >= 4 && y >= 4 && x < Size - 4 && y < Size - 4;
                image.SetPixel(x, y, rim || mark ? gold : dark);
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// A host's picture: a texture name, cropped to what is not see-through, or a name with a
    /// part of it after '#' ("name#x,y,width,height" in pixels) for textures that hold several.
    /// </summary>
    private Texture2D? PictureTexture(string name)
    {
        int hash = name.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0)
        {
            return CropToContent(_loadTexture(name));
        }

        Texture2D? whole = _loadTexture(name[..hash]);
        string[] parts = name[(hash + 1)..].Split(',');
        if (whole is null || parts.Length != 4)
        {
            return whole;
        }

        float[] numbers = Array.ConvertAll(parts, part => float.Parse(part, System.Globalization.CultureInfo.InvariantCulture));
        return new AtlasTexture { Atlas = whole, Region = new Rect2(numbers[0], numbers[1], numbers[2], numbers[3]) };
    }

    /// <summary>
    /// The part of a picture that is not see-through. The game's map pictures sit in a corner of
    /// a larger empty texture; shown whole they would be small and off to one side.
    /// </summary>
    private Texture2D? CropToContent(Texture2D? texture)
    {
        if (texture is null)
        {
            return null;
        }

        if (_cropped.TryGetValue(texture, out Texture2D? known))
        {
            return known;
        }

        Texture2D result = texture;
        Image? image = texture.GetImage();
        if (image is not null && image.DetectAlpha() != Image.AlphaMode.None)
        {
            if (image.IsCompressed())
            {
                image.Decompress();
            }

            Rect2I used = image.GetUsedRect();
            if (used.Size.X > 0 && used.Size.Y > 0 && (used.Size.X < image.GetWidth() || used.Size.Y < image.GetHeight()))
            {
                result = new AtlasTexture { Atlas = texture, Region = new Rect2(used.Position, used.Size) };
            }
        }

        _cropped[texture] = result;
        return result;
    }

    private static UiRect Inset(UiRect rect, float part)
    {
        float x = (rect.Right - rect.Left) * part;
        float y = (rect.Bottom - rect.Top) * part;
        return new UiRect(rect.Left + x, rect.Top + y, rect.Right - x, rect.Bottom - y);
    }

    /// <summary>Shows every colour the host offers for a colour button, as a grid to pick from.</summary>
    private void OpenPalette(UiControl control, Control anchor)
    {
        IReadOnlyList<Color>? palette = _host?.PaletteOf(control);
        if (palette is null || palette.Count == 0)
        {
            return;
        }

        _palette?.QueueFree();
        _palette = new PopupPanel();
        _palette.AddThemeStyleboxOverride("panel", GameFrame());
        AddChild(_palette);
        var grid = new GridContainer { Columns = 6 };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        _palette.AddChild(grid);
        Color current = _host?.ColorOf(control) ?? Colors.Transparent;
        for (int i = 0; i < palette.Count; i++)
        {
            int index = i;
            bool chosen = palette[i].IsEqualApprox(current);
            var swatch = new Button { CustomMinimumSize = new Vector2(40, 40), FocusMode = FocusModeEnum.None };
            foreach (string state in new[] { "normal", "hover", "pressed" })
            {
                swatch.AddThemeStyleboxOverride(state, new StyleBoxFlat
                {
                    BgColor = state == "hover" ? palette[i].Lightened(0.2f) : palette[i],
                    BorderColor = chosen ? Colors.White : new Color(0.82f, 0.68f, 0.2f),
                    BorderWidthLeft = chosen ? 4 : 2, BorderWidthTop = chosen ? 4 : 2,
                    BorderWidthRight = chosen ? 4 : 2, BorderWidthBottom = chosen ? 4 : 2,
                });
            }

            swatch.Pressed += () =>
            {
                _palette?.Hide();
                _host?.Chosen(control, index);
                HostedChange?.Invoke();
            };
            grid.AddChild(swatch);
        }

        Vector2 at = anchor.GetScreenPosition() + new Vector2(anchor.Size.X + 6, 0);
        _palette.Popup(new Rect2I((Vector2I)at, Vector2I.Zero));
    }

    private void OpenChoices(UiControl control, Control anchor, IReadOnlyList<string> options)
    {
        if (_popup is null)
        {
            _popup = new PopupMenu();
            AddChild(_popup);
            // The list wears the game's own frame and letters instead of the engine's grey box.
            _popup.AddThemeStyleboxOverride("panel", GameFrame());
            _popup.AddThemeStyleboxOverride("hover", new StyleBoxFlat { BgColor = new Color(0.93f, 0.79f, 0.03f, 0.22f) });
            _popup.AddThemeColorOverride("font_color", Colors.White);
            _popup.AddThemeColorOverride("font_hover_color", new Color(0.93f, 0.79f, 0.03f));
            _popup.AddThemeConstantOverride("v_separation", 6);
            _popup.IndexPressed += index =>
            {
                if (_popupControl is not null && _host is not null)
                {
                    _host.Chosen(_popupControl, (int)index);
                    if (_popupAnchor is TextButton shown && IsInstanceValid(shown)
                        && _host.OptionsOf(_popupControl, out int now) is { Count: > 0 } choices)
                    {
                        // The drop-down shows its new choice at once, whether or not the host draws the form again.
                        shown.Text = choices[Math.Clamp(now, 0, choices.Count - 1)];
                    }

                    HostedChange?.Invoke();
                }
            };
        }

        _popup.Clear();
        foreach (string option in options)
        {
            _popup.AddItem(option);
        }

        UiFont? font = _tables.FindFont(control.FontId);
        _popup.AddThemeFontOverride("font", FontFor(font));
        _popup.AddThemeFontSizeOverride("font_size", Math.Max(10, Mathf.RoundToInt((font?.Size ?? 10) * PointsToPixels * AreaHeight() / _designHeight)));
        _popupControl = control;
        _popupAnchor = anchor;
        Vector2 at = anchor.GetScreenPosition() + new Vector2(0, anchor.Size.Y);
        _popup.Popup(new Rect2I((Vector2I)at, new Vector2I((int)anchor.Size.X, 0)));
    }

    /// <summary>The game's own window frame ("EEGenericBack") as a box for pop-ups.</summary>
    private StyleBox GameFrame()
    {
        // Dark with a gold rim like the game's buttons: the parchment frame made white words hard to read.
        var box = new StyleBoxFlat
        {
            BgColor = new Color(0.09f, 0.08f, 0.06f, 0.96f),
            BorderColor = new Color(0.82f, 0.68f, 0.2f),
        };
        box.SetBorderWidthAll(2);
        box.SetCornerRadiusAll(3);
        box.SetContentMarginAll(10f);
        return box;
    }

    /// <summary>Adds the scroll bar the host asks for, if any.</summary>
    private void AddScrollBar(IReadOnlyList<UiControl> controls)
    {
        _scrollStrip = null;
        if (_host is null || !_host.ScrollBar(controls, out UiRect area, out int position, out int visible, out int total) || total <= visible)
        {
            _scrollDragging = false;
            return;
        }

        var strip = new ScrollStrip(position, visible, total, _loadTexture("eegenericback"), _loadTexture("eegenericbutton_gold") ?? _loadTexture("eegenericbutton"), _loadTexture("uicontrols"));
        strip.Paged += steps =>
        {
            if (_host is not null && _host.Scrolled(steps))
            {
                HostedChange?.Invoke();
            }
        };
        strip.Grabbed += grab =>
        {
            _scrollDragging = true;
            _scrollGrab = grab;
        };
        Place(strip, area, null);
        _scrollStrip = strip;
    }

    /// <summary>A slim scroll bar drawn with the game's frame art: a track and a thumb that can be dragged.</summary>
    private sealed partial class ScrollStrip : Control
    {
        private readonly int _position;
        private readonly int _visible;
        private readonly int _total;
        private readonly Texture2D? _trackArt;
        private readonly Texture2D? _thumbArt;
        private readonly Texture2D? _arrowArt;

        public ScrollStrip(int position, int visible, int total, Texture2D? trackArt, Texture2D? thumbArt, Texture2D? arrowArt)
        {
            _arrowArt = arrowArt;
            _position = position;
            _visible = visible;
            _total = Math.Max(1, total);
            _trackArt = trackArt;
            _thumbArt = thumbArt;
            MouseFilter = MouseFilterEnum.Stop;
        }

        /// <summary>The track was clicked above or below the thumb: scroll by a page, as a number of rows.</summary>
        public event Action<int>? Paged;

        /// <summary>The thumb was grabbed; the value is how far below the thumb's top the pointer is, in pixels.</summary>
        public event Action<float>? Grabbed;

        /// <summary>Height of the arrow button at each end; none when the game's control art is missing.</summary>
        private float Arrow => _arrowArt is null ? 0f : Size.X;

        private float TrackTop => Arrow;

        private float TrackHeight => Mathf.Max(1f, Size.Y - (2f * Arrow));

        private Rect2 Thumb => new(0f, TrackTop + (TrackHeight * _position / _total), Size.X, Mathf.Max(12f, TrackHeight * _visible / _total));

        /// <summary>How many rows to scroll so that the thumb's top comes to a height on screen.</summary>
        public int StepsTo(float globalTop)
        {
            float local = globalTop - GlobalPosition.Y - TrackTop;
            int wanted = Mathf.RoundToInt(local / TrackHeight * _total);
            return Math.Clamp(wanted, 0, _total - _visible) - _position;
        }

        public override void _GuiInput(InputEvent inputEvent)
        {
            if (inputEvent is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } button)
            {
                return;
            }

            AcceptEvent();
            Rect2 thumb = Thumb;
            if (button.Position.Y < Arrow)
            {
                Paged?.Invoke(-1);
            }
            else if (button.Position.Y > Size.Y - Arrow)
            {
                Paged?.Invoke(1);
            }
            else if (thumb.HasPoint(button.Position))
            {
                Grabbed?.Invoke(button.Position.Y - thumb.Position.Y);
            }
            else
            {
                Paged?.Invoke(button.Position.Y < thumb.Position.Y ? -_visible : _visible);
            }
        }

        public override void _Draw()
        {
            var whole = new Rect2(0f, TrackTop, Size.X, TrackHeight);
            DrawRect(whole, new Color(0.05f, 0.04f, 0.03f, 0.75f));
            Slice(_trackArt, whole, 3f);
            if (_arrowArt is not null)
            {
                // The game's control sheet is a grid of six by six buttons; the up arrow is the third of
                // the second row and the down arrow the fifth.
                float cell = _arrowArt.GetWidth() / 6f;
                DrawTextureRectRegion(_arrowArt, new Rect2(0f, 0f, Size.X, Arrow), new Rect2(2f * cell, cell, cell, cell));
                DrawTextureRectRegion(_arrowArt, new Rect2(0f, Size.Y - Arrow, Size.X, Arrow), new Rect2(4f * cell, cell, cell, cell));
            }

            DrawRect(Thumb.Grow(-2f), new Color(0.45f, 0.33f, 0.1f));
            Slice(_thumbArt, Thumb.Grow(-1f), 4f);
        }

        /// <summary>Draws a frame texture with fixed corners and edges, stretched to an area.</summary>
        private void Slice(Texture2D? art, Rect2 target, float border)
        {
            if (art is null)
            {
                DrawRect(target, new Color(0.82f, 0.68f, 0.2f), false, 1f);
                return;
            }

            float rim = art.GetWidth() / 8f;
            border = Mathf.Min(border, Mathf.Min(target.Size.X, target.Size.Y) / 2f);
            float[] sourceX = { 0f, rim, art.GetWidth() - rim, art.GetWidth() };
            float[] sourceY = { 0f, rim, art.GetHeight() - rim, art.GetHeight() };
            float[] targetX = { target.Position.X, target.Position.X + border, target.End.X - border, target.End.X };
            float[] targetY = { target.Position.Y, target.Position.Y + border, target.End.Y - border, target.End.Y };
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 3; column++)
                {
                    if (row == 1 && column == 1)
                    {
                        continue;
                    }

                    DrawTextureRectRegion(
                        art,
                        new Rect2(targetX[column], targetY[row], targetX[column + 1] - targetX[column], targetY[row + 1] - targetY[row]),
                        new Rect2(sourceX[column], sourceY[row], sourceX[column + 1] - sourceX[column], sourceY[row + 1] - sourceY[row]));
                }
            }
        }
    }
}
