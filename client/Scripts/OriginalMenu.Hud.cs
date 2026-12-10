using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>The in-game bar is built from the same tables as the menus.</summary>
public partial class OriginalMenu
{
    private const string GameFormName = "Scott Main Game Form";

    /// <summary>Builds the original in-game bar, or returns null when the game's tables do not hold its form.</summary>
    public GameHud? CreateHud()
    {
        UiForm? form = _tables.FindForm(GameFormName);
        if (form is null)
        {
            return null;
        }

        return new GameHud(_tables.BackgroundsOf(form.Id), _tables.ControlsOf(form.Id), _tables.FindFont, FontFor, _loadTexture);
    }

    /// <summary>A text of the game's language files by its number; empty when the game has none.</summary>
    public string TextOfString(int id) => id > 0 ? _strings.Find(id) ?? string.Empty : string.Empty;
}
