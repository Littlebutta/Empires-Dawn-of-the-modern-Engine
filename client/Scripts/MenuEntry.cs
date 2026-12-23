using Godot;

namespace OpenEDMW.Client;

/// <summary>
/// A line to type in, in the look our menus give the game's edit boxes: white words on a dark,
/// see-through fill with a thin gold rim. The menu sets its font size to the window's size.
/// </summary>
public static class MenuEntry
{
    /// <summary>The gold of the rims around the menus' boxes.</summary>
    public static readonly Color Gold = new(0.78f, 0.62f, 0.22f);

    /// <summary>Makes a line showing <paramref name="text"/> in <paramref name="font"/>, at most <paramref name="maxLength"/> letters long.</summary>
    public static LineEdit Make(Font font, string text, int maxLength)
    {
        var entry = new LineEdit { Text = text, MaxLength = maxLength, CaretBlink = true };
        entry.AddThemeFontOverride("font", font);
        var style = new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, 0.6f), BorderColor = Gold, ContentMarginLeft = 8, ContentMarginRight = 8 };
        style.SetBorderWidthAll(1);
        entry.AddThemeStyleboxOverride("normal", style);
        entry.AddThemeStyleboxOverride("focus", style);
        entry.AddThemeColorOverride("font_color", Colors.White);
        entry.AddThemeColorOverride("font_placeholder_color", new Color(1f, 1f, 1f, 0.45f));
        return entry;
    }
}
