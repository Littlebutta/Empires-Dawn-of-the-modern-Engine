using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// A list a menu host fills and keeps up to date itself (the Multiplayer screen's games found on
/// the network), in the look the menus give the game's list boxes: a dark fill with a gold rim,
/// white lines and the chosen one in gold. Its lines change in place, so the form need not be
/// built again (and the keyboard stays where it was) when they do.
/// </summary>
public sealed partial class MenuListBox : ItemList, IMenuTextSize
{
    private int _fontSize = 16;

    /// <summary>Makes an empty list.</summary>
    public MenuListBox()
    {
        SelectMode = SelectModeEnum.Single;
        AllowReselect = true;
        AddThemeColorOverride("font_color", Colors.White);
        AddThemeColorOverride("font_selected_color", new Color(0.93f, 0.79f, 0.03f));
        var panel = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.045f, 0.035f, 0.88f),
            BorderColor = new Color(0.82f, 0.68f, 0.2f),
            ContentMarginLeft = 6, ContentMarginTop = 4, ContentMarginRight = 6, ContentMarginBottom = 4,
        };
        panel.SetBorderWidthAll(2);
        AddThemeStyleboxOverride("panel", panel);
        AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        var gold = new Color(0.93f, 0.79f, 0.03f);
        AddThemeColorOverride("font_hovered_color", gold);
        AddThemeColorOverride("font_hovered_selected_color", gold);
        var chosen = new StyleBoxFlat { BgColor = new Color(0.42f, 0.33f, 0.09f, 0.85f), BorderColor = gold };
        chosen.SetBorderWidthAll(1);
        AddThemeStyleboxOverride("selected", chosen);
        AddThemeStyleboxOverride("selected_focus", chosen);
        var hovered = new StyleBoxFlat { BgColor = new Color(1f, 1f, 1f, 0.08f) };
        AddThemeStyleboxOverride("hovered", hovered);
    }

    /// <inheritdoc/>
    public int FontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = value;
            AddThemeFontSizeOverride("font_size", value);
        }
    }
}
