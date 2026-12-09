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
}

/// <summary>The controls of a hosted form: drop-downs, check boxes, colour buttons and sliders.</summary>
public partial class OriginalMenu
{
    private const int CheckBoxKind = 2;
    private const int SliderKind = 17;
    private const int ColorButtonKind = 31;
    private const int ComboKind = 36;

    private IMenuFormHost? _host;
    private PopupMenu? _popup;
    private UiControl? _popupControl;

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
                frame.GuiInput += inputEvent =>
                {
                    if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                    {
                        host.Chosen(control, -1);
                        HostedChange?.Invoke();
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

    private static UiRect Inset(UiRect rect, float part)
    {
        float x = (rect.Right - rect.Left) * part;
        float y = (rect.Bottom - rect.Top) * part;
        return new UiRect(rect.Left + x, rect.Top + y, rect.Right - x, rect.Bottom - y);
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
