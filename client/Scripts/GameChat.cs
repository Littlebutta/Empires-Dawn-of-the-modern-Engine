using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// The chat of a match, in single player as in multiplayer: Enter opens a line to type in, Enter
/// sends it and Escape gives up. Lines that start with "/" are commands (such as cheats) and are
/// handed over without ever showing in the chat. Recent lines stand over the bottom-left of the
/// map and fade after a while.
/// </summary>
public partial class GameChat : Control
{
    private const double LineSeconds = 12.0;
    private const int MostLines = 8;

    /// <summary>How many lines the chat log keeps.</summary>
    private const int MostHistory = 500;

    private readonly List<(Label Label, double Age)> _lines = new();
    private readonly List<(string Text, Color Color)> _history = new();
    private VBoxContainer _box = null!;
    private LineEdit _entry = null!;

    /// <summary>Raised with a line the player sent that is not a command.</summary>
    public event Action<string>? Said;

    /// <summary>Raised with a command the player typed, without its "/", such as "gooch".</summary>
    public event Action<string>? Command;

    /// <summary>True while the chat may be opened: a match is on screen and no menu covers it.</summary>
    public bool Enabled { get; set; }

    /// <summary>True while the player is typing.</summary>
    public bool Typing => _entry.Visible;

    /// <summary>Every line of the match so far, oldest first, as the chat log (Page Up) lists them.</summary>
    public IReadOnlyList<(string Text, Color Color)> History => _history;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        _box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        _box.AnchorLeft = 0f;
        _box.AnchorRight = 0.45f;
        _box.AnchorTop = 0.35f;
        _box.AnchorBottom = 0.68f;

        // Setting an anchor keeps the control where it was (its offsets move instead), and this
        // control already has the screen's size here: the offsets are set after the anchors, or
        // the lines stood at the very top of the screen.
        _box.OffsetLeft = 16;
        _box.OffsetRight = 0;
        _box.OffsetTop = 0;
        _box.OffsetBottom = 0;

        // A width of its own: under a parent that has no size yet, wrapped lines broke after every letter.
        _box.CustomMinimumSize = new Vector2(520f, 0f);
        AddChild(_box);

        _entry = new LineEdit
        {
            Visible = false,
            MaxLength = 200,
            PlaceholderText = "Say something (Enter sends, Escape cancels)",
            CaretBlink = true,
        };
        _entry.AnchorLeft = 0f;
        _entry.AnchorRight = 0.45f;
        _entry.AnchorTop = 0.69f;
        _entry.AnchorBottom = 0.69f;
        _entry.OffsetLeft = 16;
        _entry.OffsetRight = 0;
        _entry.OffsetTop = 0;
        _entry.OffsetBottom = 32;
        var style = new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, 0.65f), BorderColor = new Color(0.78f, 0.62f, 0.25f), ContentMarginLeft = 8, ContentMarginRight = 8 };
        style.SetBorderWidthAll(2);
        _entry.AddThemeStyleboxOverride("normal", style);
        _entry.AddThemeStyleboxOverride("focus", style);
        _entry.AddThemeColorOverride("font_color", new Color(1f, 0.95f, 0.8f));
        _entry.TextSubmitted += Submit;
        _entry.GuiInput += inputEvent =>
        {
            if (inputEvent is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                Close();
                AcceptEvent();
            }
        };
        AddChild(_entry);
    }

    public override void _UnhandledKeyInput(InputEvent inputEvent)
    {
        if (Enabled && !Typing && inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.KpEnter })
        {
            _entry.Text = string.Empty;
            _entry.Visible = true;
            _entry.GrabFocus();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (!Enabled && Typing)
        {
            Close();
        }

        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            (Label label, double age) = _lines[i];
            age += delta;
            _lines[i] = (label, age);
            float fade = (float)Math.Clamp((LineSeconds - age) / 2.0, 0.0, 1.0);
            label.Modulate = new Color(1f, 1f, 1f, Typing ? 1f : fade);
            if (age > LineSeconds && !Typing)
            {
                label.QueueFree();
                _lines.RemoveAt(i);
            }
        }
    }

    /// <summary>Shows a line: who said it (empty for a notice) and what, in the speaker's colour.</summary>
    public void Add(string speaker, string text, Color color)
    {
        string line = speaker.Length > 0 ? $"{speaker}: {text}" : text;
        _history.Add((line, color));
        if (_history.Count > MostHistory)
        {
            _history.RemoveRange(0, _history.Count - MostHistory);
        }

        var label = new Label
        {
            Text = line,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 5);
        label.AddThemeFontSizeOverride("font_size", 17);
        _box.AddChild(label);
        _lines.Add((label, 0));
        while (_lines.Count > MostLines)
        {
            _lines[0].Label.QueueFree();
            _lines.RemoveAt(0);
        }
    }

    /// <summary>Clears the chat, for a new match.</summary>
    public void Clear()
    {
        foreach ((Label label, _) in _lines)
        {
            label.QueueFree();
        }

        _lines.Clear();
        _history.Clear();
        Close();
    }

    /// <summary>Sends a line as if the player had typed it, for automated checks.</summary>
    public void Send(string text) => Submit(text);

    private void Submit(string text)
    {
        Close();
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (text.StartsWith('/'))
        {
            Command?.Invoke(text[1..].Trim().ToLowerInvariant());
        }
        else
        {
            Said?.Invoke(text);
        }
    }

    private void Close()
    {
        _entry.Visible = false;
        _entry.ReleaseFocus();
        _entry.Text = string.Empty;
    }
}
