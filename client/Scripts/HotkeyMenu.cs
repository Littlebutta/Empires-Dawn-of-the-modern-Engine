using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>
/// The original's "Custom Hot Keys" screen (form 46, opened from Game Settings), as Empires_DMW.exe
/// runs it (the EEUIECHKE* events, 0x7548xx to 0x755600): a tab for each of the nine nations, the
/// 18 sets of keys on the left (a set with a command that lost its key in red, 0x75495f), the set's
/// commands with their keys on the right (the global keys in the table's order, the others by
/// name, a lost key in red; 0x77769f). With a command picked, the next key pressed becomes its
/// key: held keys only count in the global set; a fixed key cannot be given (string 10075); a key
/// another command has asks first whether to take it from that one (string 10076; 0x754e0a).
/// Reset Defaults asks (30543) and puts every key back; Apply Changes keeps the keys; OK keeps
/// them and closes; Cancel forgets what was changed since they were last kept.
/// </summary>
public sealed class HotkeyMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Custom Hot Keys";

    /// <summary>The form's buttons.</summary>
    public const string ResetButton = "CHK Reset Defaults Button";

    /// <inheritdoc cref="ResetButton"/>
    public const string ApplyButton = "CHK Apply Changes Button";

    /// <inheritdoc cref="ResetButton"/>
    public const string OkButton = "CHK OK Button";

    /// <inheritdoc cref="ResetButton"/>
    public const string CancelButton = "CHK Cancel Button";

    private const string GlobalTab = "CHK Global Tab";
    private const string GroupList = "CHK Hotkey Group List Box";
    private const string CommandList = "CHK Hotkeys List Box";
    private const int TabKind = 12;

    /// <summary>The names of the sets: "Global Commands" (27975) to "Special Actions" (27992).</summary>
    private const int FirstGroupText = 27975;
    private const int FixedKeyText = 10075;
    private const int ClashText = 10076;
    private const int ResetText = 30543;
    private const int YesText = 30288;
    private const int NoText = 30289;
    private const int OkText = 30228;

    /// <summary>The sound the screen makes before it refuses or asks (dbsounds 962; 0x754e0a).</summary>
    private const int AlertSound = 962;

    /// <summary>
    /// The nation of each tab by its order on the form, as the screen gives them out (0x755173 with
    /// the table at 0x86b484): China, England, the Franks, Korea, France, Germany, Russia, the
    /// United Kingdom and the USA. The Global tab (order 1) lies under the USA's and is never used.
    /// </summary>
    private static readonly int[] TabNations = { -1, -1, 3, 10, 5, 4, 9, 7, 8, 6, 11 };

    private readonly HotkeyProfile _edit;
    private readonly OriginalMenu _menu;
    private readonly Func<int, string> _text;
    private readonly Action<int>? _playSound;
    private readonly List<HotkeyState> _shown = new();
    private HotkeyList? _groups;
    private HotkeyList? _commands;
    private int _nation = 3;
    private int _group;
    private string? _picked;
    private int _groupScroll;
    private int _commandScroll;

    /// <summary>Opens the screen on a copy of the player's keys.</summary>
    public HotkeyMenu(HotkeyProfile keys, OriginalMenu menu, Func<int, string> text, Action<int>? playSound = null)
    {
        _edit = keys.Copy();
        _menu = menu;
        _text = text;
        _playSound = playSound;
        Refresh();
    }

    /// <summary>The keys as edited so far.</summary>
    public HotkeyProfile Edited => _edit;

    /// <summary>The nation of the tab on show (automated checks).</summary>
    public int Nation => _nation;

    /// <summary>A tab or Reset Defaults was pressed; true when the form should be shown again.</summary>
    public bool Pressed(UiControl control)
    {
        if (control.Order < TabNations.Length && TabNations[control.Order] > 0 && control.Name.EndsWith(" Tab", StringComparison.Ordinal))
        {
            ShowNation(TabNations[control.Order]);
            return true;
        }

        if (control.Name == ResetButton)
        {
            AskReset();
        }

        return false;
    }

    /// <summary>Whether a nation (civilization number) has a tab on the screen.</summary>
    public static bool HasTab(int nation) => nation > 0 && Array.IndexOf(TabNations, nation) >= 0;

    /// <summary>Reset Defaults: asks first, then puts every key back (string 30543).</summary>
    public void AskReset()
    {
        _menu.Ask(_text(ResetText), (_text(YesText), () =>
        {
            _edit.Reset();
            Refresh();
        }), (_text(NoText), () => { }));
    }

    /// <summary>Shows another nation's keys; the set on show stays.</summary>
    public void ShowNation(int nation)
    {
        _nation = nation;
        _picked = null;
        _commandScroll = 0;
        Refresh();
    }

    /// <summary>Picks a set (automated checks and the list).</summary>
    public void PickGroup(int group)
    {
        if (group is < 0 or >= HotkeyProfile.GroupCount)
        {
            return;
        }

        _group = group;
        _picked = null;
        _commandScroll = 0;
        Refresh();
    }

    /// <summary>Picks the command whose name is shown as <paramref name="text"/> in the set on show; false when there is none.</summary>
    public bool PickCommand(string text)
    {
        foreach (HotkeyState state in _shown)
        {
            if (string.Equals(NameOf(state.Command), text, StringComparison.OrdinalIgnoreCase))
            {
                _picked = state.Command.Name;
                Refresh();
                return true;
            }
        }

        return false;
    }

    /// <summary>The lines of the set on show as they read, "name = key" with "!" for a lost key (automated checks).</summary>
    public string Describe()
    {
        var lines = new List<string>(_shown.Count);
        foreach (HotkeyState state in _shown)
        {
            string key = DirectInputKeys.Text(state.Key);
            lines.Add($"{NameOf(state.Command)}={(key.Length > 0 ? key : "-")}{(state.Valid ? string.Empty : "!")}{(state.Command.Name == _picked ? "*" : string.Empty)}");
        }

        string red = string.Empty;
        for (int group = 0; group < HotkeyProfile.GroupCount; group++)
        {
            if (_edit.HasInvalid(_nation, group))
            {
                red += $" {_text(FirstGroupText + group)}";
            }
        }

        return $"nation {_nation}, set '{_text(FirstGroupText + _group)}': {string.Join("; ", lines)}{(red.Length > 0 ? $" | red sets:{red}" : string.Empty)}";
    }

    /// <summary>
    /// A key pressed while the screen is open: with a command picked it becomes the command's key,
    /// after the checks the original makes. True when the key was used here.
    /// </summary>
    public bool KeyPressed(InputEventKey key)
    {
        if (!key.Pressed || key.Echo)
        {
            return _menu.Asking;
        }

        if (_menu.Asking || _picked is null)
        {
            return _menu.Asking;
        }

        if (key.Keycode is Key.Shift or Key.Ctrl or Key.Alt or Key.Meta || key.PhysicalKeycode is Key.Shift or Key.Ctrl or Key.Alt or Key.Meta)
        {
            // Held keys wait for the key itself.
            return true;
        }

        int code = DirectInputKeys.Of(key);
        if (code <= 0)
        {
            return true;
        }

        int held = _group == HotkeyProfile.GlobalGroup
            ? (key.ShiftPressed ? HotkeyBinding.Shift : 0) | (key.CtrlPressed ? HotkeyBinding.Control : 0) | (key.AltPressed ? HotkeyBinding.Alt : 0)
            : 0;
        Give(new HotkeyBinding(code, held));
        return true;
    }

    /// <summary>Gives the picked command a key, as a key press does (automated checks use it directly).</summary>
    public void Give(HotkeyBinding key)
    {
        HotkeyState? picked = PickedState();
        if (picked is not { } state)
        {
            return;
        }

        string keyText = DirectInputKeys.Text(key);
        if (_edit.IsReserved(key))
        {
            _playSound?.Invoke(AlertSound);
            _menu.Ask(Format(_text(FixedKeyText), keyText), (_text(OkText), () => { }));
            return;
        }

        HotkeyCommand? clash = _edit.Clash(_nation, _group, state.Command.Name, key);
        if (clash is not null && key != state.Key)
        {
            _playSound?.Invoke(AlertSound);
            string other = NameOf(clash);
            _menu.Ask(
                Format(_text(ClashText), keyText, other, other),
                (_text(YesText), () => Assign(state.Command.Name, key, takeFromOthers: true)),
                (_text(NoText), () => { }));
            return;
        }

        Assign(state.Command.Name, key, clash is not null);
    }

    private void Assign(string name, HotkeyBinding key, bool takeFromOthers)
    {
        _edit.Assign(_nation, _group, name, key, takeFromOthers);
        Refresh();
    }

    private HotkeyState? PickedState()
    {
        foreach (HotkeyState state in _shown)
        {
            if (state.Command.Name == _picked)
            {
                return state;
            }
        }

        return null;
    }

    /// <summary>The game's "%s" text with the words in place, one by one.</summary>
    private static string Format(string text, params string[] words)
    {
        int at = 0;
        foreach (string word in words)
        {
            int mark = text.IndexOf("%s", at, StringComparison.Ordinal);
            if (mark < 0)
            {
                break;
            }

            text = text[..mark] + word + text[(mark + 2)..];
            at = mark + word.Length;
        }

        return text;
    }

    private string NameOf(HotkeyCommand command)
    {
        string name = command.TextId > 0 ? _text(command.TextId) : string.Empty;
        return name.Length > 0 ? name : command.Name;
    }

    /// <summary>Reads the set on show again and puts it in the lists.</summary>
    private void Refresh()
    {
        _shown.Clear();
        _shown.AddRange(_edit.Commands(_nation, _group));
        if (_group == HotkeyProfile.GlobalGroup)
        {
            // The global keys keep the table's order (0x77a5bc).
            _shown.Sort((a, b) => a.Command.Place.CompareTo(b.Command.Place));
        }
        else
        {
            // The others go by name, case aside (0x77a312).
            _shown.Sort((a, b) => string.Compare(NameOf(a.Command), NameOf(b.Command), CultureInfo.InvariantCulture, CompareOptions.IgnoreCase));
        }

        if (_groups is not null && GodotObject.IsInstanceValid(_groups))
        {
            _groups.SetRows(GroupRows(), _group);
        }

        if (_commands is not null && GodotObject.IsInstanceValid(_commands))
        {
            _commands.SetRows(CommandRows(), PickedIndex());
        }
    }

    private int PickedIndex() => _shown.FindIndex(state => state.Command.Name == _picked);

    private List<HotkeyList.Row> GroupRows()
    {
        var rows = new List<HotkeyList.Row>(HotkeyProfile.GroupCount);
        for (int group = 0; group < HotkeyProfile.GroupCount; group++)
        {
            bool red = _edit.HasInvalid(_nation, group);
            rows.Add(new HotkeyList.Row(_text(FirstGroupText + group), string.Empty, red, false));
        }

        return rows;
    }

    private List<HotkeyList.Row> CommandRows()
    {
        var rows = new List<HotkeyList.Row>(_shown.Count);
        foreach (HotkeyState state in _shown)
        {
            rows.Add(new HotkeyList.Row(NameOf(state.Command), DirectInputKeys.Text(state.Key), false, !state.Valid));
        }

        return rows;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        var arranged = new List<UiControl>(controls.Count);
        foreach (UiControl control in controls)
        {
            if (control.Kind == TabKind && control.Order < TabNations.Length && TabNations[control.Order] > 0)
            {
                // The tabs are drawn as buttons; the open one in gold.
                bool open = TabNations[control.Order] == _nation;
                arranged.Add(control with
                {
                    Kind = UiControlKind.Button,
                    TextColor = open ? new UiColor(237, 201, 8) : control.TextColor,
                    Alignment = 2,
                });
                continue;
            }

            arranged.Add(control);
        }

        return arranged;
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control) => control.Name != GlobalTab;

    /// <inheritdoc/>
    public Control? Custom(UiControl control, Font font)
    {
        if (control.Name == GroupList)
        {
            _groups = new HotkeyList(font) { Scroll = _groupScroll };
            _groups.SetRows(GroupRows(), _group);
            _groups.Picked += index => PickGroup(index);
            _groups.Scrolled += scroll => _groupScroll = scroll;
            return _groups;
        }

        if (control.Name == CommandList)
        {
            _commands = new HotkeyList(font) { Scroll = _commandScroll, TakesKeys = KeyPressed };
            _commands.SetRows(CommandRows(), PickedIndex());
            _commands.Picked += index =>
            {
                if (index >= 0 && index < _shown.Count)
                {
                    _picked = _shown[index].Command.Name;
                    Refresh();
                }
            };
            _commands.Scrolled += scroll => _commandScroll = scroll;
            return _commands;
        }

        return null;
    }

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
}

/// <summary>
/// A list box of the hot key screen: a name on the left of each line and a key on the right, either
/// of them in red when the screen marks it, the picked line in gold. Drawn here because the
/// original's lines carry a right-aligned part and a colour (<c>/ar</c>, <c>/r255/g0/b0</c>).
/// </summary>
public sealed partial class HotkeyList : Control, IMenuTextSize
{
    /// <summary>One line: the name, the key, and which of them is red.</summary>
    public readonly record struct Row(string Left, string Right, bool LeftRed, bool RightRed);

    private static readonly Color Gold = new(0.93f, 0.79f, 0.03f);
    private static readonly Color Rim = new(0.82f, 0.68f, 0.2f);
    private static readonly Color Red = new(1f, 0.15f, 0.1f);

    private readonly Font _font;
    private List<Row> _rows = new();
    private int _selected = -1;

    /// <summary>A list in a form's font.</summary>
    public HotkeyList(Font font)
    {
        _font = font;
        MouseFilter = MouseFilterEnum.Stop;
        ClipContents = true;
    }

    /// <summary>Raised when a line is clicked, with its index.</summary>
    public event Action<int>? Picked;

    /// <summary>Raised when the list scrolls, with the first line on show.</summary>
    public event Action<int>? Scrolled;

    /// <summary>Takes the keys pressed while the list is on show; true when a key was used.</summary>
    public Func<InputEventKey, bool>? TakesKeys { get; init; }

    /// <inheritdoc/>
    public int FontSize { get; set; } = 14;

    /// <summary>The first line on show.</summary>
    public int Scroll { get; set; }

    /// <summary>Puts new lines in the list, with the picked one; the list scrolls to show it.</summary>
    public void SetRows(List<Row> rows, int selected)
    {
        _rows = rows;
        _selected = selected;
        int visible = LinesOnShow();
        if (_selected >= 0 && visible > 0)
        {
            if (_selected < Scroll)
            {
                Scroll = _selected;
            }
            else if (_selected >= Scroll + visible)
            {
                Scroll = _selected - visible + 1;
            }
        }

        ClampScroll();
        QueueRedraw();
    }

    private float LineHeight => Mathf.Max(8f, FontSize * 1.35f);

    private float Margin => Mathf.Max(4f, FontSize * 0.4f);

    private int LinesOnShow() => Size.Y > 0f ? Math.Max(1, (int)((Size.Y - (2f * Margin)) / LineHeight)) : 0;

    private void ClampScroll()
    {
        int visible = LinesOnShow();
        Scroll = Math.Clamp(Scroll, 0, Math.Max(0, _rows.Count - Math.Max(1, visible)));
    }

    /// <inheritdoc/>
    public override void _Input(InputEvent inputEvent)
    {
        if (TakesKeys is null || inputEvent is not InputEventKey key || !IsVisibleInTree())
        {
            return;
        }

        if (TakesKeys(key))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    /// <inheritdoc/>
    public override void _GuiInput(InputEvent inputEvent)
    {
        if (inputEvent is not InputEventMouseButton { Pressed: true } button)
        {
            return;
        }

        int step = button.ButtonIndex switch
        {
            MouseButton.WheelDown => 1,
            MouseButton.WheelUp => -1,
            _ => 0,
        };
        if (step != 0)
        {
            int before = Scroll;
            Scroll += step;
            ClampScroll();
            if (Scroll != before)
            {
                Scrolled?.Invoke(Scroll);
                QueueRedraw();
            }

            AcceptEvent();
            return;
        }

        if (button.ButtonIndex != MouseButton.Left)
        {
            return;
        }

        float bar = ScrollBarWidth();
        if (bar > 0f && button.Position.X >= Size.X - bar - Margin)
        {
            // A click on the bar scrolls to that place.
            float share = Mathf.Clamp((button.Position.Y - Margin) / Mathf.Max(1f, Size.Y - (2f * Margin)), 0f, 1f);
            Scroll = Mathf.RoundToInt(share * Math.Max(0, _rows.Count - LinesOnShow()));
            ClampScroll();
            Scrolled?.Invoke(Scroll);
            QueueRedraw();
            AcceptEvent();
            return;
        }

        int index = Scroll + (int)((button.Position.Y - Margin) / LineHeight);
        if (button.Position.Y >= Margin && index >= 0 && index < _rows.Count)
        {
            _selected = index;
            QueueRedraw();
            Picked?.Invoke(index);
        }

        AcceptEvent();
    }

    private float ScrollBarWidth() => _rows.Count > LinesOnShow() ? Mathf.Max(6f, FontSize * 0.5f) : 0f;

    /// <inheritdoc/>
    public override void _Draw()
    {
        var area = new Rect2(Vector2.Zero, Size);
        DrawRect(area, new Color(0.05f, 0.045f, 0.035f, 0.88f));
        DrawRect(area.Grow(-1f), Rim, false, 2f);
        ClampScroll();
        int visible = LinesOnShow();
        float bar = ScrollBarWidth();
        float margin = Margin;
        float width = Size.X - (2f * margin) - (bar > 0f ? bar + margin : 0f);
        float ascent = _font.GetAscent(FontSize);
        for (int line = 0; line < visible && Scroll + line < _rows.Count; line++)
        {
            int index = Scroll + line;
            Row row = _rows[index];
            float top = margin + (line * LineHeight);
            if (index == _selected)
            {
                DrawRect(new Rect2(margin * 0.5f, top, Size.X - margin - (bar > 0f ? bar + margin : 0f), LineHeight), new Color(0.25f, 0.2f, 0.07f, 0.85f));
            }

            float baseline = top + ((LineHeight - _font.GetHeight(FontSize)) / 2f) + ascent;
            float rightWidth = row.Right.Length > 0 ? _font.GetStringSize(row.Right, HorizontalAlignment.Left, -1, FontSize).X : 0f;
            Color leftColor = row.LeftRed ? Red : index == _selected ? Gold : Colors.White;
            Color rightColor = row.RightRed ? Red : index == _selected ? Gold : Colors.White;
            float leftWidth = Mathf.Max(10f, width - rightWidth - (rightWidth > 0f ? margin : 0f));
            DrawText(new Vector2(margin, baseline), row.Left, leftWidth, leftColor);
            if (rightWidth > 0f)
            {
                DrawText(new Vector2(margin + width - rightWidth, baseline), row.Right, rightWidth + 1f, rightColor);
            }
        }

        if (bar > 0f)
        {
            var track = new Rect2(Size.X - margin - bar, margin, bar, Size.Y - (2f * margin));
            DrawRect(track, new Color(0f, 0f, 0f, 0.6f));
            float share = Math.Min(1f, visible / (float)Math.Max(1, _rows.Count));
            float start = Scroll / (float)Math.Max(1, _rows.Count);
            DrawRect(new Rect2(track.Position.X, track.Position.Y + (start * track.Size.Y), bar, Mathf.Max(4f, share * track.Size.Y)), Rim);
        }
    }

    private void DrawText(Vector2 at, string text, float width, Color color)
    {
        DrawString(_font, at + Vector2.One, text, HorizontalAlignment.Left, width, FontSize, new Color(0f, 0f, 0f, 0.85f));
        DrawString(_font, at, text, HorizontalAlignment.Left, width, FontSize, color);
    }
}
