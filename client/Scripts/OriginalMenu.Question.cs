using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// A question over a form with a row of answers, as the original's message boxes ask (Empires_DMW.exe
/// 0x77df2b with OK, 0x77df73 with Yes and No). Their art is drawn by the program and not decoded,
/// so the box has the menus' dark panel and gold rim and the font of the game's own question box
/// ("QBE - Main Text", font 32), like the question over a match (<see cref="GameHud"/>).
/// </summary>
public partial class OriginalMenu
{
    /// <summary>The font of the game form "Question Box Effect".</summary>
    private const int QuestionFontId = 32;

    private QuestionBox? _question;

    /// <summary>True while a question waits for its answer.</summary>
    public bool Asking => _question is not null && IsInstanceValid(_question) && _question.IsInsideTree();

    /// <summary>
    /// Asks a question over the form on show; it takes every click until one of the answers is
    /// clicked, then goes, and that answer's action runs. Showing another form takes it away.
    /// </summary>
    public void Ask(string text, params (string Label, Action Chosen)[] answers)
    {
        ForgetQuestion();
        UiFont? font = _tables.FindFont(QuestionFontId);
        var box = new QuestionBox(PlainText(text), answers, FontFor(font));
        box.Answered += () => ForgetQuestion();
        _question = box;
        Place(box, UiRect.Full, font);
        Arrange();
    }

    /// <summary>Presses a control of the form on show by its name, as a click does (automated checks).</summary>
    public bool PressForCheck(string name)
    {
        if (_form is null)
        {
            return false;
        }

        foreach (UiControl control in _tables.ControlsOf(_form.Id))
        {
            if (control.Name == name)
            {
                ControlPressed?.Invoke(control);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Moves a slider of the form on show, by its control's name, to a value, as a drag does,
    /// picks the line at that index of a drop-down, or ticks a box (1) or clears it (0), as a
    /// click does (automated checks); false when no such control is on show.
    /// </summary>
    public bool SlideForCheck(string name, int value)
    {
        if (_sliders.TryGetValue(name, out HSlider? slider) && IsInstanceValid(slider))
        {
            slider.Value = value;
            return true;
        }

        if (_checks.TryGetValue(name, out CheckBox? box) && IsInstanceValid(box))
        {
            box.ButtonPressed = value != 0;
            return true;
        }

        if (_host is null || !_combos.TryGetValue(name, out (UiControl Control, TextButton Shown) combo) || !IsInstanceValid(combo.Shown))
        {
            return false;
        }

        _host.Chosen(combo.Control, value);
        if (_host.OptionsOf(combo.Control, out int now) is { Count: > 0 } choices)
        {
            combo.Shown.Text = choices[Math.Clamp(now, 0, choices.Count - 1)];
        }

        HostedChange?.Invoke();
        return true;
    }

    /// <summary>Whether a check box or radio button of the form on show is ticked; null when there is none by that name (automated checks).</summary>
    public bool? TickedForCheck(string name) =>
        _checks.TryGetValue(name, out CheckBox? box) && IsInstanceValid(box) ? box.ButtonPressed : null;

    /// <summary>Answers the question on show with its answer at <paramref name="index"/>, as a click does (automated checks).</summary>
    public bool AnswerQuestion(int index) => Asking && _question!.Choose(index);

    /// <summary>The question's text, or null when none waits (automated checks).</summary>
    public string? QuestionText => Asking ? _question!.Text : null;

    private void ForgetQuestion()
    {
        if (_question is null)
        {
            return;
        }

        QuestionBox old = _question;
        _question = null;
        _placed.RemoveAll(placed => placed.Control == old);
        if (IsInstanceValid(old))
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
    }

    /// <summary>The panel of a question, drawn over the whole form so that nothing under it can be clicked.</summary>
    private sealed partial class QuestionBox : Control, IMenuTextSize
    {
        private static readonly Color Gold = new(0.95f, 0.8f, 0.2f);

        private readonly (string Label, Action Chosen)[] _answers;
        private readonly Font _font;
        private readonly List<Rect2> _buttons = new();
        private Vector2 _pointer = new(-1f, -1f);
        private bool _done;

        public QuestionBox(string text, (string Label, Action Chosen)[] answers, Font font)
        {
            Text = text;
            _answers = answers;
            _font = font;
            MouseFilter = MouseFilterEnum.Stop;
        }

        public event Action? Answered;

        public string Text { get; }

        public int FontSize { get; set; } = 16;

        /// <summary>Runs an answer's action once and closes the question.</summary>
        public bool Choose(int index)
        {
            if (_done || index < 0 || index >= _answers.Length)
            {
                return false;
            }

            _done = true;
            Answered?.Invoke();
            _answers[index].Chosen();
            return true;
        }

        public override void _GuiInput(InputEvent inputEvent)
        {
            if (inputEvent is InputEventMouseMotion motion)
            {
                _pointer = motion.Position;
                QueueRedraw();
            }
            else if (inputEvent is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
            {
                for (int i = 0; i < _buttons.Count; i++)
                {
                    if (_buttons[i].HasPoint(click.Position))
                    {
                        Choose(i);
                        break;
                    }
                }
            }

            AcceptEvent();
        }

        public override void _Draw()
        {
            _buttons.Clear();
            Vector2 size = Size;
            int fontSize = Math.Max(10, FontSize);
            float width = Mathf.Min(size.X - 20f, size.X * 0.5f);
            float margin = Mathf.Max(10f, fontSize * 0.9f);
            float textWidth = width - (2f * margin);
            Vector2 textSize = _font.GetMultilineStringSize(Text, HorizontalAlignment.Center, textWidth, fontSize);
            float buttonHeight = Mathf.Max(fontSize * 1.8f, size.Y * 0.042f);
            float height = margin + textSize.Y + margin + buttonHeight + margin;
            var panel = new Rect2((size.X - width) / 2f, (size.Y - height) / 2f, width, height);
            DrawRect(new Rect2(Vector2.Zero, size), new Color(0f, 0f, 0f, 0.35f));
            DrawRect(panel, new Color(0.06f, 0.05f, 0.035f, 0.94f));
            DrawRect(panel, Gold, false, 2f);
            float ascent = _font.GetAscent(fontSize);
            var at = new Vector2(panel.Position.X + margin, panel.Position.Y + margin + ascent);
            DrawMultilineString(_font, at + Vector2.One, Text, HorizontalAlignment.Center, textWidth, fontSize, -1, new Color(0f, 0f, 0f, 0.85f));
            DrawMultilineString(_font, at, Text, HorizontalAlignment.Center, textWidth, fontSize, -1, Colors.White);

            int count = Math.Max(1, _answers.Length);
            float gap = margin * 0.6f;
            float buttonWidth = Mathf.Min(size.X * 0.15f, (textWidth - (gap * (count - 1))) / count);
            float rowWidth = (buttonWidth * count) + (gap * (count - 1));
            float left = panel.Position.X + ((width - rowWidth) / 2f);
            float top = panel.End.Y - margin - buttonHeight;
            for (int i = 0; i < _answers.Length; i++)
            {
                var button = new Rect2(left + (i * (buttonWidth + gap)), top, buttonWidth, buttonHeight);
                bool hover = button.HasPoint(_pointer);
                DrawRect(button, hover ? new Color(0.13f, 0.11f, 0.07f, 0.95f) : new Color(0.03f, 0.03f, 0.02f, 0.95f));
                DrawRect(button, Gold, false, 1.5f);
                string label = _answers[i].Label;
                Vector2 labelSize = _font.GetStringSize(label, HorizontalAlignment.Left, -1, fontSize);
                var labelAt = new Vector2(button.Position.X + ((button.Size.X - labelSize.X) / 2f), button.Position.Y + ((button.Size.Y - labelSize.Y) / 2f) + _font.GetAscent(fontSize));
                DrawString(_font, labelAt + Vector2.One, label, HorizontalAlignment.Left, -1, fontSize, new Color(0f, 0f, 0f, 0.85f));
                DrawString(_font, labelAt, label, HorizontalAlignment.Left, -1, fontSize, hover ? Gold : Colors.White);
                _buttons.Add(button);
            }
        }
    }
}
