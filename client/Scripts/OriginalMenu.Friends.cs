using System;
using System.Collections.Generic;
using Godot;

namespace OpenEDMW.Client;

/// <summary>One friend in the invite window.</summary>
/// <param name="Id">Their Steam id.</param>
/// <param name="Name">Their Steam name.</param>
/// <param name="Note">Shown after the name, such as "playing OpenEDMW" or "invited"; empty for nothing.</param>
public sealed record FriendEntry(ulong Id, string Name, string Note);

/// <summary>
/// The Invite Friends window over the lobby: the game's dark, gold-rimmed window with the online
/// friends as the game's own buttons. A click on a friend sends the invite; Close shuts it.
/// </summary>
public partial class OriginalMenu
{
    private readonly Dictionary<string, int> _fontIds = new();
    private Control? _friendsWindow;

    /// <summary>True while the invite window is open.</summary>
    public bool FriendsWindowOpen => _friendsWindow is not null;

    /// <summary>
    /// Opens (or refreshes) the invite window. <paramref name="invite"/> is called with the
    /// friend clicked and returns the note to show beside them afterwards.
    /// </summary>
    public void ShowFriendsWindow(IReadOnlyList<FriendEntry> friends, string note, int fontId, Func<FriendEntry, string> invite)
    {
        CloseFriendsWindow();
        Font font = FontFor(_tables.FindFont(fontId));
        float area = AreaHeight();
        int fontSize = Math.Max(12, Mathf.RoundToInt(area * 0.026f));

        // Takes the clicks meant for the lobby while the window is open, without darkening it.
        var blocker = new Control { MouseFilter = MouseFilterEnum.Stop };
        blocker.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(blocker);
        _friendsWindow = blocker;

        var window = new PanelContainer();
        window.AddThemeStyleboxOverride("panel", GameFrame());
        window.AnchorLeft = 0.5f;
        window.AnchorRight = 0.5f;
        window.AnchorTop = 0.5f;
        window.AnchorBottom = 0.5f;
        float width = area * 0.62f;
        float height = area * 0.7f;
        window.OffsetLeft = -width / 2f;
        window.OffsetRight = width / 2f;
        window.OffsetTop = -height / 2f;
        window.OffsetBottom = height / 2f;
        blocker.AddChild(window);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", Mathf.RoundToInt(fontSize * 0.5f));
        window.AddChild(column);

        var title = new Label { Text = "Invite Friends", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontOverride("font", font);
        title.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(fontSize * 1.3f));
        title.AddThemeColorOverride("font_color", new Color(0.93f, 0.79f, 0.03f));
        title.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.85f));
        column.AddChild(title);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        column.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(list);

        Texture2D? art = _loadTexture("eegenericbutton");
        var notes = new Dictionary<ulong, string>();
        foreach (FriendEntry friend in friends)
        {
            notes[friend.Id] = friend.Note;
        }

        void Fill()
        {
            foreach (Node child in list.GetChildren())
            {
                child.QueueFree();
            }

            foreach (FriendEntry friend in friends)
            {
                string shown = notes[friend.Id];
                var button = new TextButton
                {
                    Art = art,
                    Text = shown.Length > 0 ? $"{friend.Name}  ({shown})" : friend.Name,
                    TextFont = font,
                    FontSize = fontSize,
                    Color = Colors.White,
                    HoverColor = new Color(0.93f, 0.79f, 0.03f),
                    Shadow = true,
                    Alignment = 2,
                    CustomMinimumSize = new Vector2(0, fontSize * 2.2f),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                button.Pressed += () =>
                {
                    notes[friend.Id] = invite(friend);
                    Fill();
                };
                list.AddChild(button);
            }
        }

        Fill();
        var noteLabel = new Label
        {
            Text = friends.Count == 0 ? "None of your Steam friends are online." : note,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        noteLabel.AddThemeFontOverride("font", font);
        noteLabel.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(fontSize * 0.85f));
        noteLabel.AddThemeColorOverride("font_color", new Color(0.9f, 0.88f, 0.8f));
        column.AddChild(noteLabel);

        var close = new TextButton
        {
            Art = art,
            Text = "Close",
            TextFont = font,
            FontSize = fontSize,
            Color = Colors.White,
            HoverColor = new Color(0.93f, 0.79f, 0.03f),
            Shadow = true,
            Alignment = 2,
            CustomMinimumSize = new Vector2(width * 0.3f, fontSize * 2.2f),
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
        };
        close.Pressed += CloseFriendsWindow;
        column.AddChild(close);
    }

    /// <summary>The font of a control on the form shown now; 0 when there is no such control.</summary>
    public int FontIdOf(string controlName)
    {
        return _fontIds.TryGetValue(controlName, out int id) ? id : 0;
    }

    /// <summary>Shuts the invite window.</summary>
    public void CloseFriendsWindow()
    {
        _friendsWindow?.QueueFree();
        _friendsWindow = null;
    }
}
