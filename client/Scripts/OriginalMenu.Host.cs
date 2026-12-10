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

    private IMenuFormHost? _host;
    private PopupMenu? _popup;
    private UiControl? _popupControl;
    private PopupPanel? _palette;

    /// <summary>The mouse wheel scrolls a hosted form that has more rows than it shows.</summary>
    public override void _Input(InputEvent inputEvent)
    {
        if (_host is null || !IsVisibleInTree() || (_popup?.Visible ?? false) || (_palette?.Visible ?? false)
            || inputEvent is not InputEventMouseButton { Pressed: true } button)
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
        switch ((int)control.Kind)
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
                return true;
            }

            case CheckBoxKind:
            {
                bool? ticked = host.CheckedOf(control);
                if (ticked is null)
                {
                    return true;
                }

                var box = new CheckBox { Text = text, ButtonPressed = ticked.Value, ClipText = true };
                box.AddThemeFontOverride("font", FontFor(font));
                box.Toggled += on =>
                {
                    host.Toggled(control, on);
                    HostedChange?.Invoke();
                };
                Place(box, control.Rect, font);
                return true;
            }

            case BitmapKind:
            case PictureButtonKind:
            {
                string? name = host.PictureOf(control, out bool dimmed);
                Texture2D? texture = name is null ? null : CropToContent(_loadTexture(name));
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
                };
                picture.Pressed += () => ControlPressed?.Invoke(control);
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
                return true;

            case (int)UiControlKind.Button when text.Length == 0:
                return true;

            default:
                return false;
        }
    }

    private readonly Dictionary<Texture2D, Texture2D> _cropped = new();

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
            _popup.IndexPressed += index =>
            {
                if (_popupControl is not null && _host is not null)
                {
                    _host.Chosen(_popupControl, (int)index);
                    HostedChange?.Invoke();
                }
            };
        }

        _popup.Clear();
        foreach (string option in options)
        {
            _popup.AddItem(option);
        }

        _popupControl = control;
        Vector2 at = anchor.GetScreenPosition() + new Vector2(0, anchor.Size.Y);
        _popup.Popup(new Rect2I((Vector2I)at, new Vector2I((int)anchor.Size.X, 0)));
    }
}
