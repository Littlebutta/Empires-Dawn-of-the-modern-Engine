using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Net;

namespace OpenEDMW.Client;

/// <summary>
/// The chat of a match, in single player as in multiplayer: Enter opens a line to type in, Enter
/// sends it and Escape gives up. As in the original, Enter opens it for whoever the last line
/// went to, Shift+Enter for everyone and Ctrl+Enter for the enemies (Empires_DMW.exe registers
/// these at 0x763c3d). The original's chat box (<see cref="ChatMenu"/>) is used when the game has
/// it, a plain line otherwise. Lines that start with "/" are commands (such as cheats) and are
/// handed over without ever showing in the chat. Recent lines stand over the bottom-left of the
/// map and fade after a while.
/// </summary>
public partial class GameChat : Control
{
    private const double LineSeconds = 12.0;

    /// <summary>How long a line the original shows for twice a message's usual time stays (such as "The game is out-of-synch.").</summary>
    public const double AlertSeconds = LineSeconds * 2;
    private const int MostLines = 8;

    /// <summary>How many lines the chat log keeps.</summary>
    private const int MostHistory = 500;

    private readonly List<(Label Label, double Age, double Seconds)> _lines = new();
    private readonly List<(string Text, Color Color)> _history = new();
    private VBoxContainer _box = null!;
    private LineEdit _entry = null!;

    /// <summary>Raised with a line the player sent that is not a command, and who it is for.</summary>
    public event Action<string, ChatTo>? Said;

    /// <summary>
    /// Who Enter opens the chat for: the choice the last line was sent with (the original keeps it
    /// in each player, +0xd6c). Set when a match starts.
    /// </summary>
    public ChatTo To { get; set; } = ChatTo.All;

    /// <summary>The last line sent, which the up arrow brings back.</summary>
    public string LastSent { get; private set; } = string.Empty;

    /// <summary>Opens the original's chat box with a choice made; false when it cannot, and the plain line is used.</summary>
    public Func<ChatTo, bool>? OpenBox { get; set; }

    /// <summary>Closes the original's chat box.</summary>
    public Action? CloseBox { get; set; }

    private bool _boxOpen;

    /// <summary>Where the recent lines end when no chat box is open, as a share of the screen's height.</summary>
    private const float LinesBottom = 0.68f;

    /// <summary>The top of the original's chat box while it is open, as a share of the screen's height: the recent lines stay above it.</summary>
    public float BoxTop { get; set; } = 1f;

    /// <summary>Who the plain line is for.</summary>
    private ChatTo _entryTo;

    /// <summary>Raised with a command the player typed, without its "/", such as "gooch".</summary>
    public event Action<string>? Command;

    /// <summary>True while the chat may be opened: a match is on screen and no menu covers it.</summary>
    public bool Enabled { get; set; }

    /// <summary>True while the player is typing.</summary>
    public bool Typing => _entry.Visible || _boxOpen;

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
        _box.AnchorBottom = LinesBottom;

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
        _entry.TextSubmitted += text =>
        {
            To = _entryTo;
            Submit(text, _entryTo);
        };
        _entry.GuiInput += inputEvent =>
        {
            if (inputEvent is not InputEventKey { Pressed: true } key)
            {
                return;
            }

            if (key.Keycode == Key.Escape)
            {
                To = _entryTo;
                Close();
                _entry.AcceptEvent();
            }
            else if (key.Keycode == Key.Tab)
            {
                _entryTo = ChatMenu.Next(_entryTo, key.ShiftPressed);
                _entry.PlaceholderText = Placeholder(_entryTo);
                _entry.AcceptEvent();
            }
            else if (key.Keycode == Key.Up && LastSent.Length > 0)
            {
                _entry.Text = LastSent;
                _entry.CaretColumn = LastSent.Length;
                _entry.AcceptEvent();
            }
        };
        AddChild(_entry);
    }

    public override void _UnhandledKeyInput(InputEvent inputEvent)
    {
        if (Enabled && !Typing && inputEvent is InputEventKey { Pressed: true, Echo: false, AltPressed: false, Keycode: Key.Enter or Key.KpEnter } key)
        {
            Open(key.ShiftPressed ? ChatTo.All : key.CtrlPressed ? ChatTo.Enemies : To);
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>Opens the chat for a choice of who the line is for, as Enter does.</summary>
    public void Open(ChatTo to)
    {
        if (!Enabled || Typing)
        {
            return;
        }

        if (OpenBox?.Invoke(to) == true)
        {
            _boxOpen = true;
            return;
        }

        _entryTo = to;
        _entry.PlaceholderText = Placeholder(to);
        _entry.Text = string.Empty;
        _entry.Visible = true;
        _entry.GrabFocus();
    }

    /// <summary>Sends a line typed in the original's chat box, which has closed.</summary>
    public void SendFromBox(string text, ChatTo to)
    {
        _boxOpen = false;
        To = to;
        Submit(text, to);
    }

    /// <summary>The original's chat box closed (Escape, or the match went away).</summary>
    public void BoxClosed() => _boxOpen = false;

    private static string Placeholder(ChatTo to) => $"{ChatMenu.LabelOf(to)} Say something (Enter sends, Tab changes who hears it, Escape cancels)";

    public override void _Process(double delta)
    {
        if (!Enabled && Typing)
        {
            Close();
        }

        float bottom = _boxOpen ? Math.Min(LinesBottom, BoxTop - 0.01f) : LinesBottom;
        if (!Mathf.IsEqualApprox(_box.AnchorBottom, bottom))
        {
            _box.AnchorBottom = bottom;
            _box.OffsetBottom = 0;
        }

        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            (Label label, double age, double seconds) = _lines[i];
            age += delta;
            _lines[i] = (label, age, seconds);
            float fade = (float)Math.Clamp((seconds - age) / 2.0, 0.0, 1.0);
            label.Modulate = new Color(1f, 1f, 1f, Typing ? 1f : fade);
            if (age > seconds && !Typing)
            {
                label.QueueFree();
                _lines.RemoveAt(i);
            }
        }
    }

    /// <summary>Shows a line: who said it (empty for a notice) and what, in the speaker's colour, for a while (12 seconds unless said).</summary>
    public void Add(string speaker, string text, Color color, double seconds = LineSeconds)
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
        _lines.Add((label, 0, seconds));
        while (_lines.Count > MostLines)
        {
            _lines[0].Label.QueueFree();
            _lines.RemoveAt(0);
        }
    }

    /// <summary>Clears the chat, for a new match.</summary>
    public void Clear()
    {
        foreach ((Label label, _, _) in _lines)
        {
            label.QueueFree();
        }

        _lines.Clear();
        _history.Clear();
        Close();
    }

    /// <summary>Sends a line as if the player had typed it, for automated checks.</summary>
    public void Send(string text) => Submit(text, To);

    private void Submit(string text, ChatTo to)
    {
        Close();
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        LastSent = text;
        if (text.StartsWith('/'))
        {
            Command?.Invoke(text[1..].Trim().ToLowerInvariant());
        }
        else
        {
            Said?.Invoke(text, to);
        }
    }

    private void Close()
    {
        _entry.Visible = false;
        _entry.ReleaseFocus();
        _entry.Text = string.Empty;
        if (_boxOpen)
        {
            _boxOpen = false;
            CloseBox?.Invoke();
        }
    }
}
