using Godot;
using OpenEDMW.Net;

namespace OpenEDMW.Client;

/// <summary>
/// The chat lines of a network lobby, in the place of the original's "M-SS Chat Previous
/// Messages" box. As in Empires_DMW.exe (EEUIELEChat 0x68b434, format "%s%d%s%d%s%d#%s: ")
/// each line starts with the speaker's name and a colon in the colour table's
/// "MultiPlayerColor1" (dbcolortable entry 69: yellow), and the words follow in the box's own
/// colour. The game's own lines (someone joined or left) have no name. The newest line is at
/// the foot and the box follows it.
/// </summary>
public sealed partial class LobbyChatBox : RichTextLabel, IMenuTextSize
{
    /// <summary>The colour of the speaker's name: dbcolortable "MultiPlayerColor1" (1, 1, 0).</summary>
    public static readonly Color NameColor = new(1f, 1f, 0f);

    private readonly Color _textColor;
    private int _fontSize = 14;

    /// <summary>Makes an empty box whose words are drawn in <paramref name="textColor"/>.</summary>
    public LobbyChatBox(Color textColor)
    {
        _textColor = textColor;
        BbcodeEnabled = false;
        ScrollActive = true;
        ScrollFollowing = true;
        SelectionEnabled = false;
        AutowrapMode = TextServer.AutowrapMode.WordSmart;
        MouseFilter = MouseFilterEnum.Pass;
        AddThemeColorOverride("default_color", textColor);
        AddThemeColorOverride("font_outline_color", Colors.Black);
        AddThemeConstantOverride("outline_size", 3);
    }

    /// <summary>Godot needs a constructor without arguments for every node class.</summary>
    public LobbyChatBox()
        : this(Colors.White)
    {
    }

    /// <inheritdoc/>
    public int FontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = value;
            AddThemeFontSizeOverride("normal_font_size", value);
        }
    }

    /// <summary>Adds a line at the foot of the box.</summary>
    public void Add(ChatLine line)
    {
        if (GetParagraphCount() > 0 && GetTotalCharacterCount() > 0)
        {
            Newline();
        }

        if (line.Speaker.Length > 0)
        {
            // AddText never reads square brackets as codes, so typed words show as typed.
            PushColor(NameColor);
            AddText(line.Speaker + ": ");
            Pop();
        }

        PushColor(_textColor);
        AddText(line.Text);
        Pop();
    }
}
