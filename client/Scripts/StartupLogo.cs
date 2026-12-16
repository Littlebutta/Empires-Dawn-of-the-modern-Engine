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
    private Label? _status;
    private ProgressBar? _bar;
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

        // While HD textures are being prepared: a line and a bar under the title.
        shown._status = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        shown._status.AddThemeColorOverride("font_color", new Color(0.93f, 0.79f, 0.03f));
        shown._status.AddThemeFontSizeOverride("font_size", 18);
        shown._bar = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = true, Visible = false };
        shown.AddChild(shown._status);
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
        if (_status is not null && _bar is not null)
        {
            _status.Position = new Vector2(screen.X * 0.1f, screen.Y * 0.78f);
            _status.Size = new Vector2(screen.X * 0.8f, 30f);
            _bar.Position = new Vector2(screen.X * 0.25f, (screen.Y * 0.78f) + 36f);
            _bar.Size = new Vector2(screen.X * 0.5f, 22f);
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
        if (_status is not null && _bar is not null)
        {
            _status.Visible = preparing;
            _bar.Visible = preparing;
            if (preparing)
            {
                _status.Text = HdPrebuild.Status;
                _bar.Value = HdPrebuild.Progress;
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
}
