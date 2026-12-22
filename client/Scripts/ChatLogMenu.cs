using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// The original's "Chat Log Form" (form 29): Page Up in a match opens it over the map
/// (EEUIEMGShowPreviousMessages, Empires_DMW.exe 0x75a6bf), with the match's chat lines and
/// notices in its text box, oldest first and scrolled to the newest, and a Close button.
/// </summary>
public sealed partial class ChatLogMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Chat Log Form";

    /// <summary>The form's Close button.</summary>
    public const string CloseButton = "Chat Log Close Button";

    private const string TextBox = "Chat Log Text Box";

    private readonly IReadOnlyList<(string Text, Color Color)> _lines;

    /// <summary>Shows a copy of the lines as they are now.</summary>
    public ChatLogMenu(IReadOnlyList<(string Text, Color Color)> lines)
    {
        _lines = new List<(string Text, Color Color)>(lines);
    }

    /// <summary>The lines on show (automated checks).</summary>
    public int LineCount => _lines.Count;

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public bool Shows(UiControl control) => true;

    /// <inheritdoc/>
    public Control? Custom(UiControl control, Font font) =>
        control.Name == TextBox ? new ChatLogBox(_lines, font) : null;

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => null;

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = -1;
        return null;
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => null;

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control) => null;

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return null;
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps) => false;

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total)
    {
        area = default;
        position = 0;
        visible = 0;
        total = 0;
        return false;
    }

    /// <summary>The log's text: each line in the colour it was shown in, wrapped, with a scroll bar once it is long.</summary>
    private sealed partial class ChatLogBox : Control, IMenuTextSize
    {
        private readonly RichTextLabel _text;
        private int _fontSize = 14;

        public ChatLogBox(IReadOnlyList<(string Text, Color Color)> lines, Font font)
        {
            ClipContents = true;
            _text = new RichTextLabel
            {
                BbcodeEnabled = false,
                ScrollActive = true,
                ScrollFollowing = true,
                SelectionEnabled = false,
                FitContent = false,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                MouseFilter = MouseFilterEnum.Stop,
            };
            _text.SetAnchorsPreset(LayoutPreset.FullRect);
            _text.OffsetLeft = 6;
            _text.OffsetTop = 4;
            _text.OffsetRight = -4;
            _text.OffsetBottom = -4;
            _text.AddThemeFontOverride("normal_font", font);
            _text.AddThemeColorOverride("font_outline_color", Colors.Black);
            _text.AddThemeConstantOverride("outline_size", 3);
            AddChild(_text);
            foreach ((string line, Color color) in lines)
            {
                _text.PushColor(color);
                _text.AddText(line);
                _text.Pop();
                _text.Newline();
            }

            ApplySize();
        }

        public int FontSize
        {
            get => _fontSize;
            set
            {
                _fontSize = Math.Max(8, value);
                ApplySize();
            }
        }

        public override void _Draw()
        {
            var area = new Rect2(Vector2.Zero, Size);
            DrawRect(area, new Color(0.05f, 0.045f, 0.035f, 0.88f));
            DrawRect(area, new Color(0.78f, 0.62f, 0.25f), filled: false, width: 2f);
        }

        private void ApplySize() => _text.AddThemeFontSizeOverride("normal_font_size", _fontSize);
    }
}
