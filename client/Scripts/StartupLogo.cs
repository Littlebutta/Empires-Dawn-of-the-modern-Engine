using System;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own logo ("Empires: Dawn of the Modern World", texture <c>3du_xmain_logo</c>
/// from the player's install) on black when the program starts, in place of Godot's boot logo.
/// It fades in, holds, and fades out over the main menu; a click or a key skips it. In HD with
/// the AI upscaler it holds, with a progress bar, until <see cref="HdPrebuild"/> has every texture.
/// </summary>
public partial class StartupLogo : CanvasLayer
{
    /// <summary>The game's logo texture.</summary>
    public const string LogoTexture = "3du_xmain_logo";

    private const float FadeIn = 0.6f;
    private const float Hold = 1.8f;
    private const float FadeOut = 0.7f;

    private ColorRect? _black;
    private TextureRect? _logo;
    private PrepareBar? _bar;
    private bool _skipped;
    private float _time;
    private bool _leaving;

    /// <summary>Shows the logo over everything; null when the install has no logo texture.</summary>
    public static StartupLogo? Show(Node parent, Func<string, Texture2D?> loadTexture)
    {
        Texture2D? picture = loadTexture(LogoTexture);
        if (picture is null)
        {
            return null;
        }

        var shown = new StartupLogo { Layer = 120 };
        shown._black = new ColorRect { Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Stop };
        shown._black.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shown._logo = new TextureRect
        {
            Texture = picture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Modulate = new Color(1f, 1f, 1f, 0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        // The texture holds the title in its top fifth; the rest is see-through.
        shown._logo.SetAnchorsPreset(Control.LayoutPreset.Center);
        shown.AddChild(shown._black);
        shown.AddChild(shown._logo);

        // While HD textures are being prepared: a bar near the bottom of the screen, clear of the
        // title, drawn like the epoch bar in a match (dark framed strip, red fill, white words).
        shown._bar = new PrepareBar { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        shown.AddChild(shown._bar);
        parent.AddChild(shown);
        shown.Place();
        return shown;
    }

    private void Place()
    {
        if (_logo is null)
        {
            return;
        }

        Vector2 screen = GetViewport().GetVisibleRect().Size;
        float side = Math.Min(screen.X * 0.7f, screen.Y * 2.2f);

        // Only the top part of the square texture is drawn on, so the square is lowered to centre the title.
        _logo.Size = new Vector2(side, side);
        _logo.Position = new Vector2((screen.X - side) / 2f, (screen.Y / 2f) - (side * 0.12f));
        if (_bar is not null)
        {
            float height = Math.Clamp(screen.Y * 0.036f, 24f, 44f);
            _bar.Size = new Vector2(Math.Min(screen.X * 0.56f, 1100f), height);
            _bar.Position = new Vector2((screen.X - _bar.Size.X) / 2f, (screen.Y * 0.93f) - height);
        }
    }

    /// <inheritdoc />
    public override void _Process(double delta)
    {
        if (_black is null || _logo is null)
        {
            return;
        }

        Place();
        _time += (float)delta;
        float end = FadeIn + Hold + FadeOut;
        bool preparing = HdPrebuild.Busy && !_skipped;
        if (_bar is not null)
        {
            _bar.Visible = preparing;
            if (preparing)
            {
                _bar.Show(HdPrebuild.Status, HdPrebuild.Progress);
            }
        }

        if (preparing && !_leaving && _time > FadeIn + Hold)
        {
            // Hold the logo until the HD textures are ready.
            _time = FadeIn + Hold - 0.01f;
        }

        if (!_leaving && _time >= FadeIn + Hold)
        {
            _leaving = true;
        }

        float logoAlpha = _time < FadeIn ? _time / FadeIn : 1f;
        float blackAlpha = 1f;
        if (_leaving)
        {
            float share = Math.Clamp((_time - (FadeIn + Hold)) / FadeOut, 0f, 1f);
            logoAlpha *= 1f - share;
            blackAlpha = 1f - share;
        }

        _logo.Modulate = new Color(1f, 1f, 1f, logoAlpha);
        _black.Color = new Color(0f, 0f, 0f, blackAlpha);
        if (_time >= end)
        {
            QueueFree();
        }
    }

    /// <inheritdoc />
    public override void _Input(InputEvent inputEvent)
    {
        if ((inputEvent is InputEventMouseButton { Pressed: true } || inputEvent is InputEventKey { Pressed: true }) && !_leaving)
        {
            // Skipped: go straight to fading out (HD textures keep being made in the background).
            _skipped = true;
            _leaving = true;
            _time = FadeIn + Hold;
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>The strip that fills in red as the HD textures are made, like the epoch bar while a nation advances.</summary>
    private sealed partial class PrepareBar : Control
    {
        private string _text = string.Empty;
        private float _share;

        public void Show(string text, float share)
        {
            if (text != _text || Math.Abs(share - _share) > 0.0005f)
            {
                _text = text;
                _share = share;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            var all = new Rect2(Vector2.Zero, Size);
            float edge = Math.Max(2f, Size.Y * 0.09f);

            // Frame: a dark outer line, a gilded bevel (light above, dark below), then the dark well.
            DrawRect(all.Grow(edge), new Color(0.04f, 0.03f, 0.02f));
            DrawRect(all.Grow(edge * 0.6f), new Color(0.36f, 0.27f, 0.11f));
            DrawRect(new Rect2(all.Position - new Vector2(edge * 0.6f, edge * 0.6f), new Vector2(Size.X + (edge * 1.2f), edge * 0.6f)), new Color(0.78f, 0.63f, 0.3f));
            DrawRect(all, new Color(0.07f, 0.06f, 0.05f));

            float filled = Size.X * Math.Clamp(_share, 0f, 1f);
            if (filled > 0f)
            {
                DrawRect(new Rect2(0f, 0f, filled, Size.Y), new Color(0.75f, 0.05f, 0.05f, 0.9f));
                DrawRect(new Rect2(0f, 0f, filled, Size.Y * 0.35f), new Color(1f, 0.45f, 0.35f, 0.18f));
                DrawRect(new Rect2(0f, Size.Y * 0.8f, filled, Size.Y * 0.2f), new Color(0f, 0f, 0f, 0.22f));
            }

            Font face = ThemeDB.FallbackFont;
            int size = Math.Max(10, Mathf.RoundToInt(Size.Y * 0.5f));
            string text = $"{_text}   {Mathf.FloorToInt(Math.Clamp(_share, 0f, 1f) * 100f)}%";
            float baseline = (Size.Y + face.GetAscent(size) - face.GetDescent(size)) / 2f;
            DrawString(face, new Vector2(1f, baseline + 1f), text, HorizontalAlignment.Center, Size.X, size, new Color(0f, 0f, 0f, 0.85f));
            DrawString(face, new Vector2(0f, baseline), text, HorizontalAlignment.Center, Size.X, size, Colors.White);
        }
    }
}
