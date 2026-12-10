using OpenEDMW.Assets.Database;

namespace OpenEDMW.Assets.Ui;

/// <summary>A rectangle in fractions of the form (0 to 1), measured from the top left corner.</summary>
public readonly record struct UiRect(float Left, float Top, float Right, float Bottom)
{
    /// <summary>True when the rectangle has no area, which the game uses for "the whole form".</summary>
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    /// <summary>The whole form.</summary>
    public static UiRect Full => new(0f, 0f, 1f, 1f);
}

/// <summary>A colour with 0 to 255 channels.</summary>
public readonly record struct UiColor(byte Red, byte Green, byte Blue);

/// <summary>One screen or pop-up from <c>db/dbuiforms.dat</c>.</summary>
/// <param name="Id">Form number; controls and backgrounds refer to it.</param>
/// <param name="Name">Designer name, for example "Main Menu Screen".</param>
/// <param name="Music">Music file played while the form is open, or "none".</param>
/// <param name="ControlCount">Number of controls the designer counted on the form.</param>
/// <param name="Rect">Area of a pop-up on the screen; empty for full screen forms.</param>
/// <param name="DesignWidth">Width of the screen the form was laid out on.</param>
/// <param name="DesignHeight">Height of the screen the form was laid out on.</param>
/// <param name="FadeMilliseconds">Length of the fade when the form opens.</param>
public sealed record UiForm(
    int Id,
    string Name,
    string Music,
    int ControlCount,
    UiRect Rect,
    int DesignWidth,
    int DesignHeight,
    int FadeMilliseconds);

/// <summary>Kinds of control seen in <c>db/dbuicontrols.dat</c> that the client knows how to draw.</summary>
public static class UiControlKind
{
    /// <summary>A push button with a caption.</summary>
    public const int Button = 1;

    /// <summary>A single line text entry box.</summary>
    public const int EditBox = 8;

    /// <summary>A line of text.</summary>
    public const int Label = 15;

    /// <summary>A list of rows to pick from.</summary>
    public const int ListBox = 22;

    /// <summary>A box of wrapped text, also used for tool tips.</summary>
    public const int TextBox = 25;

    /// <summary>A box of wrapped, scrolling text.</summary>
    public const int MultiLineLabel = 35;
}

/// <summary>One control from <c>db/dbuicontrols.dat</c>.</summary>
/// <param name="Index">Position in the table.</param>
/// <param name="Id">Unique number of the control.</param>
/// <param name="Name">Designer name, for example "Single Player Button".</param>
/// <param name="FormId">Form the control belongs to.</param>
/// <param name="Kind">Kind of control, see <see cref="UiControlKind"/>.</param>
/// <param name="Rect">Area on the form.</param>
/// <param name="Order">Tab order on the form.</param>
/// <param name="TextId">String number of the caption in the language files; 0 for none.</param>
/// <param name="FontId">Row of <c>db/dbuifonts.dat</c>.</param>
/// <param name="TextColor">Caption colour.</param>
/// <param name="Alignment">0 or 1 left, 2 centred, 3 right.</param>
/// <param name="HighlightColor">Caption colour while the pointer is over the control.</param>
/// <param name="TooltipId">String number of the tool tip; 0 for none.</param>
/// <param name="SoundId">Sound played on a click, or -1.</param>
/// <param name="StyleId">Number that selects the look of the control; meaning not decoded.</param>
public sealed record UiControl(
    int Index,
    int Id,
    string Name,
    int FormId,
    int Kind,
    UiRect Rect,
    int Order,
    int TextId,
    int FontId,
    UiColor TextColor,
    int Alignment,
    UiColor HighlightColor,
    int TooltipId,
    int SoundId,
    int StyleId)
{
    /// <summary>Texture path of the control's picture ("textures\MiscIcons"), or empty.</summary>
    public string Texture { get; init; } = string.Empty;

    /// <summary>Texture path of the picture shown while the control is pressed, or empty.</summary>
    public string PressedTexture { get; init; } = string.Empty;

    /// <summary>The part of <see cref="Texture"/> to draw, in pixels: left, right, top, bottom; all 0 for the whole picture.</summary>
    public (int Left, int Right, int Top, int Bottom) Source { get; init; }

    /// <summary>The part of <see cref="PressedTexture"/> to draw while pressed.</summary>
    public (int Left, int Right, int Top, int Bottom) PressedSource { get; init; }

    /// <summary>The name of a texture path without folder, lower case.</summary>
    public static string TextureName(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return (slash >= 0 ? path[(slash + 1)..] : path).ToLowerInvariant();
    }
}

/// <summary>How a background from <c>db/dbuiback.dat</c> is drawn.</summary>
public static class UiBackgroundKind
{
    /// <summary>Part of a texture, given by the source rectangle.</summary>
    public const int SubImage = 0;

    /// <summary>A picture; large ones are stored as tiles named <c>name_row_column</c>.</summary>
    public const int Image = 2;

    /// <summary>A frame: the texture's border stays fixed and the middle stretches.</summary>
    public const int Frame = 101;

    /// <summary>A 3D scene described by an XML file in <c>Data\User Interface</c>.</summary>
    public const int Scene3D = 103;
}

/// <summary>One background from <c>db/dbuiback.dat</c>.</summary>
/// <param name="Index">Position in the table.</param>
/// <param name="Id">Unique number of the background.</param>
/// <param name="Name">Designer name.</param>
/// <param name="Texture">Texture path such as <c>textures\EEGenericBack</c>, or a 3D scene name such as <c>3DUI_Main</c>.</param>
/// <param name="FormId">Form the background belongs to.</param>
/// <param name="Rect">Area on the form; empty for the whole form.</param>
/// <param name="Alpha">Opacity, 0 to 1; 0 is also used for opaque pictures.</param>
/// <param name="Kind">How it is drawn, see <see cref="UiBackgroundKind"/>.</param>
/// <param name="SourceLeft">Left edge of the part of the picture to draw, in pixels.</param>
/// <param name="SourceTop">Top edge of the part of the picture to draw, in pixels.</param>
/// <param name="SourceRight">Right edge of the part of the picture to draw, in pixels.</param>
/// <param name="SourceBottom">Bottom edge of the part of the picture to draw, in pixels.</param>
/// <param name="SourceInset">Width in texture pixels of the fixed border of a frame; 0 when the table leaves it out.</param>
/// <param name="Layer">Drawing order on the form; lower numbers are drawn first.</param>
/// <param name="BorderWidth">Width of the fixed border of a frame, in screen units of the design size.</param>
/// <param name="BorderHeight">Height of the fixed border of a frame.</param>
public sealed record UiBackground(
    int Index,
    int Id,
    string Name,
    string Texture,
    int FormId,
    UiRect Rect,
    float Alpha,
    int Kind,
    int SourceLeft,
    int SourceTop,
    int SourceRight,
    int SourceBottom,
    int SourceInset,
    int Layer,
    int BorderWidth,
    int BorderHeight)
{
    /// <summary>The texture name without folder, lower case, for example "eegenericback".</summary>
    public string TextureName
    {
        get
        {
            int slash = Texture.LastIndexOfAny(['\\', '/']);
            return (slash >= 0 ? Texture[(slash + 1)..] : Texture).ToLowerInvariant();
        }
    }
}

/// <summary>One font from <c>db/dbuifonts.dat</c>.</summary>
/// <param name="Index">Position in the table; controls refer to it.</param>
/// <param name="Name">Designer name, for example "Times New Roman36-bold/shadow".</param>
/// <param name="Face">Typeface name taken from the designer name: "Tahoma", "Times New Roman" and so on.</param>
/// <param name="Size">Point size on the design screen.</param>
/// <param name="Bold">True for bold fonts.</param>
/// <param name="Shadow">True for fonts drawn with a drop shadow.</param>
public sealed record UiFont(int Index, string Name, string Face, int Size, bool Bold, bool Shadow);

/// <summary>
/// The game's own description of its screens: forms, the controls on them, their backgrounds and
/// fonts, read from <c>db/dbuiforms.dat</c>, <c>db/dbuicontrols.dat</c>, <c>db/dbuiback.dat</c>
/// and <c>db/dbuifonts.dat</c>. All four are tables of fixed-size records that start with a name.
/// </summary>
public sealed class UiTables
{
    private const int FormRecordSize = 308;
    private const int ControlRecordSize = 944;
    private const int BackgroundRecordSize = 564;
    private const int FontRecordSize = 128;

    private UiTables(
        IReadOnlyList<UiForm> forms,
        IReadOnlyList<UiControl> controls,
        IReadOnlyList<UiBackground> backgrounds,
        IReadOnlyList<UiFont> fonts)
    {
        Forms = forms;
        Controls = controls;
        Backgrounds = backgrounds;
        Fonts = fonts;
    }

    /// <summary>Every named form.</summary>
    public IReadOnlyList<UiForm> Forms { get; }

    /// <summary>Every named control.</summary>
    public IReadOnlyList<UiControl> Controls { get; }

    /// <summary>Every named background.</summary>
    public IReadOnlyList<UiBackground> Backgrounds { get; }

    /// <summary>Every named font.</summary>
    public IReadOnlyList<UiFont> Fonts { get; }

    /// <summary>Parses the four tables.</summary>
    /// <exception cref="InvalidDataException">A table does not have the expected record size.</exception>
    public static UiTables Read(byte[] forms, byte[] controls, byte[] backgrounds, byte[] fonts)
    {
        return new UiTables(
            ReadForms(Open("dbuiforms", forms, FormRecordSize)),
            ReadControls(Open("dbuicontrols", controls, ControlRecordSize)),
            ReadBackgrounds(Open("dbuiback", backgrounds, BackgroundRecordSize)),
            ReadFonts(Open("dbuifonts", fonts, FontRecordSize)));
    }

    /// <summary>Finds a form by its designer name, ignoring case.</summary>
    public UiForm? FindForm(string name)
    {
        foreach (UiForm form in Forms)
        {
            if (string.Equals(form.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return form;
            }
        }

        return null;
    }

    /// <summary>The controls of a form in tab order.</summary>
    public IReadOnlyList<UiControl> ControlsOf(int formId)
    {
        var result = new List<UiControl>();
        foreach (UiControl control in Controls)
        {
            if (control.FormId == formId)
            {
                result.Add(control);
            }
        }

        result.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Index.CompareTo(b.Index));
        return result;
    }

    /// <summary>The backgrounds of a form in drawing order.</summary>
    public IReadOnlyList<UiBackground> BackgroundsOf(int formId)
    {
        var result = new List<UiBackground>();
        foreach (UiBackground background in Backgrounds)
        {
            if (background.FormId == formId)
            {
                result.Add(background);
            }
        }

        result.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Index.CompareTo(b.Index));
        return result;
    }

    /// <summary>The font with a table index, or null when the row is empty.</summary>
    public UiFont? FindFont(int index)
    {
        foreach (UiFont font in Fonts)
        {
            if (font.Index == index)
            {
                return font;
            }
        }

        return null;
    }

    private static DbTable Open(string name, byte[] data, int recordSize)
    {
        DbTable table = DbTable.Read(name, data);
        if (table.RecordSize != recordSize)
        {
            throw new InvalidDataException(
                $"Table '{name}' has {table.RecordSize}-byte records; expected {recordSize}.");
        }

        return table;
    }

    private static List<UiForm> ReadForms(DbTable table)
    {
        var forms = new List<UiForm>();
        foreach (DbRecord record in table.Records)
        {
            if (record.Name.Length == 0)
            {
                continue;
            }

            forms.Add(new UiForm(
                record.GetInt32(204),
                record.Name,
                record.GetString(100, 100),
                record.GetInt32(208),
                ReadControlRect(record, 216),
                record.GetInt32(232),
                record.GetInt32(236),
                record.GetInt32(240)));
        }

        return forms;
    }

    private static List<UiControl> ReadControls(DbTable table)
    {
        var controls = new List<UiControl>();
        foreach (DbRecord record in table.Records)
        {
            if (record.Name.Length == 0)
            {
                continue;
            }

            controls.Add(new UiControl(
                record.Index,
                record.GetInt32(656),
                record.Name,
                record.GetInt32(664),
                record.GetInt32(672),
                ReadControlRect(record, 632),
                record.GetInt32(680),
                record.GetInt32(720),
                record.GetInt32(728),
                ReadColor(record, 732),
                record.GetInt32(744),
                ReadColor(record, 848),
                record.GetInt32(876),
                record.GetInt32(916),
                record.GetInt32(924))
            {
                Texture = record.GetString(100, 100),
                PressedTexture = record.GetString(200, 100),
                Source = (record.GetInt32(748), record.GetInt32(752), record.GetInt32(756), record.GetInt32(760)),
                PressedSource = (record.GetInt32(764), record.GetInt32(768), record.GetInt32(772), record.GetInt32(776)),
            });
        }

        return controls;
    }

    private static List<UiBackground> ReadBackgrounds(DbTable table)
    {
        var backgrounds = new List<UiBackground>();
        foreach (DbRecord record in table.Records)
        {
            if (record.Name.Length == 0)
            {
                continue;
            }

            // Floats: top, bottom, left, right, alpha. Integers: source top, left, bottom, right.
            var rect = new UiRect(record.GetSingle(408), record.GetSingle(400), record.GetSingle(412), record.GetSingle(404));
            backgrounds.Add(new UiBackground(
                record.Index,
                record.GetInt32(428),
                record.Name,
                record.GetString(100, 300),
                record.GetInt32(436),
                rect,
                record.GetSingle(416),
                record.GetInt32(488),
                record.GetInt32(444),
                record.GetInt32(440),
                record.GetInt32(452),
                record.GetInt32(448),
                record.GetInt32(456),
                record.GetInt32(516),
                record.GetInt32(536),
                record.GetInt32(540)));
        }

        return backgrounds;
    }

    private static List<UiFont> ReadFonts(DbTable table)
    {
        var fonts = new List<UiFont>();
        foreach (DbRecord record in table.Records)
        {
            string name = record.Name;
            if (name.Length == 0)
            {
                continue;
            }

            int flags = record.GetInt32(120);
            bool bold = (flags & 1) != 0 || name.Contains("bold", StringComparison.OrdinalIgnoreCase);
            bool shadow = (flags & 0x01000000) != 0 || name.Contains("shadow", StringComparison.OrdinalIgnoreCase);
            fonts.Add(new UiFont(record.Index, name, FaceOf(name), record.GetInt32(112), bold, shadow));
        }

        return fonts;
    }

    /// <summary>The leading letters and spaces of a font's designer name are its typeface.</summary>
    private static string FaceOf(string name)
    {
        int end = 0;
        while (end < name.Length && (char.IsLetter(name[end]) || name[end] == ' '))
        {
            end++;
        }

        string face = name[..end].Trim();
        return face.Length > 0 ? face : "Tahoma";
    }

    /// <summary>Controls and forms store left, right, bottom, top.</summary>
    private static UiRect ReadControlRect(DbRecord record, int offset) => new(
        record.GetSingle(offset),
        record.GetSingle(offset + 12),
        record.GetSingle(offset + 4),
        record.GetSingle(offset + 8));

    private static UiColor ReadColor(DbRecord record, int offset) => new(
        (byte)Math.Clamp(record.GetInt32(offset), 0, 255),
        (byte)Math.Clamp(record.GetInt32(offset + 4), 0, 255),
        (byte)Math.Clamp(record.GetInt32(offset + 8), 0, 255));
}
