using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// A question over the match with a row of answers, as the original's message boxes ask the end
/// of a playback (Empires_DMW.exe 0x77df73 for Yes and No, 0x77dfbe for Yes, No and Cancel; the
/// words "Yes" 30288, "No" 30289, "Cancel" 30225). Their art is drawn by the program and not
/// decoded, so the box has the menus' dark panel and gold rim, and the text the font of the
/// game's own question box ("QBE - Main Text", font 32).
/// </summary>
public sealed partial class GameHud
{
    /// <summary>The font of the game form "Question Box Effect" (Tahoma 24).</summary>
    private const int QuestionFont = 32;

    private string? _question;
    private readonly List<(string Label, Action Chosen)> _answers = new();
    private readonly List<Rect2> _answerAreas = new();

    /// <summary>True while a question waits for its answer.</summary>
    public bool Asking => _question is not null;

    /// <summary>The question asked, or null.</summary>
    public string? QuestionText => _question;

    /// <summary>Asks a question over the match; each answer's action runs once it is clicked, and the question goes.</summary>
    public void Ask(string text, params (string Label, Action Chosen)[] answers)
    {
        _question = text;
        _answers.Clear();
        _answers.AddRange(answers);
        QueueRedraw();
    }

    /// <summary>Takes the question away without an answer.</summary>
    public void ForgetQuestion()
    {
        _question = null;
        _answers.Clear();
        _answerAreas.Clear();
    }

    private void DrawQuestion()
    {
        _answerAreas.Clear();
        if (_question is null)
        {
            return;
        }

        // The question takes every click until it is answered.
        _solid.Add(new Rect2(Vector2.Zero, _size));
        float unit = Unit;
        Font face = _fontFor(_findFont(QuestionFont));
        int size = Math.Max(10, Mathf.RoundToInt(24f * PointsToPixels * unit / DesignHeight));
        float width = Mathf.Min(_size.X - 20f, unit * 4f / 3f * 0.5f);
        float margin = Mathf.Max(10f, size * 0.9f);
        float textWidth = width - (2f * margin);
        Vector2 textSize = face.GetMultilineStringSize(_question, HorizontalAlignment.Center, textWidth, size);
        float buttonHeight = Mathf.Max(size * 1.8f, unit * 0.042f);
        float height = margin + textSize.Y + margin + buttonHeight + margin;
        var panel = new Rect2((_size.X - width) / 2f, (_size.Y - height) / 2f, width, height);
        DrawRect(panel, new Color(0.06f, 0.05f, 0.035f, 0.94f));
        DrawRect(panel, PlaybackGold, false, 2f);
        float ascent = face.GetAscent(size);
        DrawMultilineString(face, new Vector2(panel.Position.X + margin + 1f, panel.Position.Y + margin + ascent + 1f), _question, HorizontalAlignment.Center, textWidth, size, -1, new Color(0f, 0f, 0f, 0.85f));
        DrawMultilineString(face, new Vector2(panel.Position.X + margin, panel.Position.Y + margin + ascent), _question, HorizontalAlignment.Center, textWidth, size, -1, Colors.White);

        int count = Math.Max(1, _answers.Count);
        float gap = margin * 0.6f;
        float buttonWidth = Mathf.Min(unit * 0.2f, (textWidth - (gap * (count - 1))) / count);
        float rowWidth = (buttonWidth * count) + (gap * (count - 1));
        float left = panel.Position.X + ((width - rowWidth) / 2f);
        float top = panel.End.Y - margin - buttonHeight;
        for (int i = 0; i < _answers.Count; i++)
        {
            var button = new Rect2(left + (i * (buttonWidth + gap)), top, buttonWidth, buttonHeight);
            bool hover = button.HasPoint(_pointer);
            DrawRect(button, hover ? new Color(0.13f, 0.11f, 0.07f, 0.95f) : new Color(0.03f, 0.03f, 0.02f, 0.95f));
            DrawRect(button, PlaybackGold, false, 2f);
            float baseline = button.Position.Y + ((button.Size.Y + ascent - face.GetDescent(size)) / 2f);
            DrawString(face, new Vector2(button.Position.X + 1f, baseline + 1f), _answers[i].Label, HorizontalAlignment.Center, button.Size.X, size, new Color(0f, 0f, 0f, 0.85f));
            DrawString(face, new Vector2(button.Position.X, baseline), _answers[i].Label, HorizontalAlignment.Center, button.Size.X, size, hover ? new Color(0.93f, 0.79f, 0.03f) : Colors.White);
            _answerAreas.Add(button);
        }
    }

    /// <summary>Gives an answer by its place, as a click on it does (for automated checks); false when no question is asked.</summary>
    public bool Answer(int index)
    {
        if (_question is null || index < 0 || index >= _answers.Count)
        {
            return false;
        }

        Action chosen = _answers[index].Chosen;
        ForgetQuestion();
        chosen();
        return true;
    }

    /// <summary>A left click while a question is asked: an answer, or nothing.</summary>
    private void PressQuestion(Vector2 at)
    {
        for (int i = 0; i < _answerAreas.Count && i < _answers.Count; i++)
        {
            if (_answerAreas[i].HasPoint(at))
            {
                Action chosen = _answers[i].Chosen;
                ForgetQuestion();
                chosen();
                return;
            }
        }
    }
}
