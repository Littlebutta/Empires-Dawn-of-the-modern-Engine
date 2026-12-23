using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Net;

namespace OpenEDMW.Client;

/// <summary>
/// The original's chat box of a match ("Chat In Game pop-up dialog"): the title "Chat", a line to
/// type in and four radio buttons for who the line is for (Allies, All, Enemies, Custom). As in
/// Empires_DMW.exe (EEUIECEOpenChat 0x677add and the keys it registers): Enter sends, Escape
/// gives up, Tab moves the choice right and Shift+Tab left (EEUIECEChangeUserChatType 0x677a30),
/// and the up arrow brings back the last line sent (EEUIECEChatHistoryReplaceText).
/// </summary>
public sealed class ChatMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Chat In Game pop-up dialog";

    private const int EditOrder = 1;

    private readonly string _lastSent;
    private readonly bool _everyoneOnly;
    private string _text = string.Empty;

    /// <summary>Opens the box with a choice made.</summary>
    /// <param name="to">The choice it opens with.</param>
    /// <param name="lastSent">The last line sent, for the up arrow.</param>
    /// <param name="everyoneOnly">True for one who watches without playing: the original then offers "All" alone.</param>
    public ChatMenu(ChatTo to, string lastSent, bool everyoneOnly = false)
    {
        To = everyoneOnly ? ChatTo.All : to;
        _lastSent = lastSent;
        _everyoneOnly = everyoneOnly;
    }

    /// <summary>Raised with the typed line and its choice when Enter is pressed.</summary>
    public event Action<string, ChatTo>? Sent;

    /// <summary>Raised when Escape gives up the line.</summary>
    public event Action? Cancelled;

    /// <summary>Raised when Tab moved the choice, so the radio buttons show it.</summary>
    public event Action? ChoiceMoved;

    /// <summary>Who the line is for, as the radio buttons show it.</summary>
    public ChatTo To { get; private set; }

    /// <summary>The line being typed, once the form is built.</summary>
    public LineEdit? Entry { get; private set; }

    /// <summary>The radio button of a choice, by its place on the form (Empires_DMW.exe 0x677cd9).</summary>
    public static int OrderOf(ChatTo to) => to switch
    {
        ChatTo.Allies => 2,
        ChatTo.All => 3,
        ChatTo.Enemies => 4,
        _ => 5,
    };

    /// <summary>The choice of a radio button by its place on the form; null for the other controls.</summary>
    public static ChatTo? ToOf(int order) => order switch
    {
        2 => ChatTo.Allies,
        3 => ChatTo.All,
        4 => ChatTo.Enemies,
        5 => ChatTo.Custom,
        _ => null,
    };

    /// <summary>
    /// The choice Tab moves to: right along the row Allies, All, Enemies, Custom and round again;
    /// with Shift held to the left.
    /// </summary>
    public static ChatTo Next(ChatTo to, bool back)
    {
        int order = OrderOf(to) - 2 + (back ? 3 : 1);
        return ToOf((order % 4) + 2) ?? ChatTo.All;
    }

    /// <summary>The original's words before a line for each choice: "(All)", "(Allies)", "(Enemies)", "(Custom)" (strings 7171-7174).</summary>
    public static int LabelStringOf(ChatTo to) => to switch
    {
        ChatTo.Allies => 7171,
        ChatTo.Enemies => 7172,
        ChatTo.Custom => 7173,
        _ => 7174,
    };

    /// <summary>The English words of <see cref="LabelStringOf"/>, for when the game's strings are missing.</summary>
    public static string LabelOf(ChatTo to) => $"({(to == ChatTo.All ? "All" : to.ToString())})";

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public bool Shows(UiControl control) => !_everyoneOnly || ToOf(control.Order) is null or ChatTo.All;

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => null;

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        return null;
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => ToOf(control.Order) is ChatTo to ? to == To : null;

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        if (ticked && ToOf(control.Order) is ChatTo to)
        {
            To = to;
        }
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
        position = visible = total = 0;
        return false;
    }

    /// <inheritdoc/>
    public Control? Custom(UiControl control, Font font)
    {
        if (control.Order != EditOrder)
        {
            return null;
        }

        var entry = new LineEdit { Text = _text, MaxLength = 200, CaretBlink = true };
        entry.AddThemeFontOverride("font", font);
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0f, 0f, 0f, 0.6f),
            BorderColor = new Color(0.62f, 0.62f, 0.66f),
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
        };
        style.SetBorderWidthAll(1);
        entry.AddThemeStyleboxOverride("normal", style);
        entry.AddThemeStyleboxOverride("focus", style);
        entry.AddThemeColorOverride("font_color", Colors.White);
        entry.TextChanged += text => _text = text;
        entry.TextSubmitted += text => Sent?.Invoke(text, To);
        entry.GuiInput += inputEvent => OnKey(entry, inputEvent);
        Entry = entry;
        return entry;
    }

    /// <summary>Puts a line in the box and sends it as Enter would, for automated checks.</summary>
    public void SendForCheck(string text) => Sent?.Invoke(text, To);

    /// <summary>Moves the choice as Tab (or Shift+Tab) would, for automated checks.</summary>
    public void TabForCheck(bool back) => MoveChoice(back);

    private void OnKey(LineEdit entry, InputEvent inputEvent)
    {
        if (inputEvent is not InputEventKey { Pressed: true } key)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Escape:
                entry.AcceptEvent();
                Cancelled?.Invoke();
                break;
            case Key.Tab:
                // Tab would move the keyboard to another control; here it moves the choice.
                entry.AcceptEvent();
                MoveChoice(key.ShiftPressed);
                break;
            case Key.Up when _lastSent.Length > 0:
                entry.AcceptEvent();
                entry.Text = _lastSent;
                entry.CaretColumn = _lastSent.Length;
                _text = _lastSent;
                break;
        }
    }

    private void MoveChoice(bool back)
    {
        if (_everyoneOnly)
        {
            return;
        }

        To = Next(To, back);
        ChoiceMoved?.Invoke();
    }
}
