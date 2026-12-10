using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The choices of the game's own random map screen ("Multi/Single Setup Screen(Lobby)") for a
/// single player match. Only what OpenEDMW can act on is shown: who plays, their colours, the
/// map type and the map size. The rest of the form (ages, population limit, chat, ping) is left
/// out until it means something. The form was drawn for 8 seats; here it holds up to 20, in
/// slimmer rows that run on into the space the chat used.
/// </summary>
public sealed class SkirmishLobby : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Multi/Single Setup Screen(Lobby)";

    /// <summary>
    /// The button in the well under the map picture: it carries the map type's name, and a click
    /// on it or on the picture opens the window with all map types.
    /// </summary>
    public const string MapTypeButton = "M-SS Map/Scenario Button";

    /// <summary>The round picture of the map type above that button.</summary>
    public const string MapTypePicture = "M-SS Map Type Bitmap";

    /// <summary>Most seats: the human and 19 computer players.</summary>
    public const int Seats = SkirmishMap.MaxPlayers;

    private const int FormSeats = 16;

    /// <summary>Rows the form itself draws in its players panel; more seats are reached by scrolling.</summary>
    public const int VisibleRows = 8;

    private static readonly (string Label, int Tiles)[] Sizes =
    {
        ("Small (80 x 80)", 80),
        ("Medium (120 x 120)", 120),
        ("Large (160 x 160)", 160),
        ("Huge (240 x 240)", 240),
    };

    /// <summary>The size choices as the size drop-down shows them.</summary>
    public static IReadOnlyList<string> SizeLabels { get; } = Array.ConvertAll(Sizes, size => size.Label);

    /// <summary>Side in tiles of a size choice.</summary>
    public static int SizeTiles(int index) => Sizes[Math.Clamp(index, 0, Sizes.Length - 1)].Tiles;

    private static readonly string[] ComputerChoices = { "Computer", "Closed" };

    private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "M-SS Player Label", "M-SS Civilization Label", "M-SS Colors Label", "M-SS Map Type Title",
        "M-SS Map Size Title", "M-SS Map Size Combo", MapTypeButton, MapTypePicture, "M-SS Help Text Box",
        "M-SS Start Game Button", "M-SS Cancel Button",
        "M-SS Difficulty Title", DifficultyLabel,
    };

    /// <summary>The slider of the computer players' difficulty, in the form where the original has it.</summary>
    public const string DifficultySlider = "M-SS Difficulty Slider";

    /// <summary>The caption under the difficulty title; shown as a drop-down list of the levels.</summary>
    public const string DifficultyLabel = "M-SS Difficulty Label";

    /// <summary>The game's names of the difficulty levels (strings 32900 to 32904), easiest first.</summary>
    private static readonly (int StringId, string Fallback)[] DifficultyNames =
    {
        (32900, "Easiest"), (32901, "Easy"), (32902, "Medium"), (32903, "Hard"), (32904, "Hardest"),
    };

    /// <summary>The computer players' difficulty, 0 (easiest) to 4 (hardest); medium to start with.</summary>
    public int Difficulty { get; private set; } = 2;

    /// <summary>Looks up a text of the game by its number, for the difficulty names.</summary>
    public Func<int, string?>? Strings { get; set; }

    private readonly bool[] _closed = new bool[Seats + 1];
    private readonly int[] _color = new int[Seats + 1];
    private readonly int[] _nation = new int[Seats + 1];
    private int _size = 1;
    private int _scroll;

    /// <summary>Creates the lobby with three computer opponents; the other seats start closed.</summary>
    public SkirmishLobby()
    {
        for (int seat = 1; seat <= Seats; seat++)
        {
            _closed[seat] = seat > 4;
            _color[seat] = seat - 1;
        }
    }

    /// <summary>
    /// The 30 colours a player can take: ten hues, each in a strong, a light and a dark shade.
    /// The first few are the classic blue, red, green and yellow.
    /// </summary>
    public static IReadOnlyList<Color> Palette { get; } = BuildPalette();

    /// <summary>The kind of map to generate.</summary>
    public SkirmishMapType MapType { get; set; } = SkirmishMapType.Continental;

    /// <summary>Side of the map in tiles: the chosen size, or more when this many players need it.</summary>
    public int Tiles => Math.Max(Sizes[_size].Tiles, SkirmishMap.SmallestSide(Players));

    /// <summary>The human plus every computer player whose seat is not closed.</summary>
    public int Players
    {
        get
        {
            int players = 0;
            for (int seat = 1; seat <= Seats; seat++)
            {
                players += _closed[seat] ? 0 : 1;
            }

            return players;
        }
    }

    /// <summary>The nations of the players in the match, player 1 first, as places in <see cref="Nation.Medieval"/>.</summary>
    public IReadOnlyList<int> PlayerNations
    {
        get
        {
            var nations = new List<int>();
            for (int seat = 1; seat <= Seats; seat++)
            {
                if (!_closed[seat])
                {
                    nations.Add(_nation[seat]);
                }
            }

            return nations;
        }
    }

    /// <summary>The colours of the players in the match, player 1 first.</summary>
    public IReadOnlyList<Color> PlayerColors
    {
        get
        {
            var colors = new List<Color>();
            for (int seat = 1; seat <= Seats; seat++)
            {
                if (!_closed[seat])
                {
                    colors.Add(Palette[_color[seat]]);
                }
            }

            return colors;
        }
    }

    /// <summary>The first seat on show, counted from 0; the mouse wheel moves it.</summary>
    public int Scroll => _scroll;

    /// <inheritdoc/>
    public bool Scrolled(int steps)
    {
        int next = Math.Clamp(_scroll + steps, 0, Seats - VisibleRows);
        if (next == _scroll)
        {
            return false;
        }

        _scroll = next;
        return true;
    }

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total)
    {
        // Just right of the player rows, as tall as the eight rows on show.
        float top = float.MaxValue;
        float bottom = 0f;
        float right = 0f;
        foreach (UiControl control in controls)
        {
            if (SeatOf(control.Name) >= 1)
            {
                top = Math.Min(top, control.Rect.Top);
                bottom = Math.Max(bottom, control.Rect.Bottom);
                right = Math.Max(right, control.Rect.Right);
            }
        }

        // Kept left of the map options, which begin where the rows' last column ends.
        area = new UiRect(right - 0.018f, top, right - 0.002f, bottom);
        position = _scroll;
        visible = VisibleRows;
        total = Seats;
        return bottom > top;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        // The form's own first eight rows are the places on show; every seat that is scrolled
        // into view takes the place of the row it lands on, so the layout stays the game's own.
        var places = new Dictionary<(string Kind, int Row), UiRect>();
        foreach (UiControl control in controls)
        {
            int row = SeatOf(control.Name);
            if (row >= 1 && row <= VisibleRows)
            {
                places[(KindOf(control.Name), row)] = control.Rect;
            }
        }

        var arranged = new List<UiControl>(controls.Count + 32);
        foreach (UiControl control in controls)
        {
            int seat = SeatOf(control.Name);
            if (seat < 1)
            {
                arranged.Add(control);
                continue;
            }

            string kind = KindOf(control.Name);
            int last = seat == FormSeats ? Seats : seat;
            for (int each = seat; each <= last; each++)
            {
                // The form stops at seat 16; the seats after it are copies of that row.
                if (places.TryGetValue((kind, each - _scroll), out UiRect place))
                {
                    string name = each == seat ? control.Name : kind + each.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    arranged.Add(control with { Name = name, Rect = place });
                }
            }
        }

        return arranged;
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control)
    {
        if (Fixed.Contains(control.Name))
        {
            return true;
        }

        int seat = SeatOf(control.Name);
        if (seat < 1 || seat > Seats)
        {
            return false;
        }

        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return seat == 1;
        }

        if (control.Name.Contains("Name Combo Player", StringComparison.Ordinal))
        {
            return seat > 1;
        }

        return !_closed[seat]
            && (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal)
                || control.Name.Contains("Color Button Player", StringComparison.Ordinal));
    }

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {

        if (control.Name == MapTypeButton)
        {
            return MapTypePicker.TitleOf(MapType);
        }

        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return "You";
        }

        if (control.Name == "M-SS Player Label")
        {
            // Says which seats are on show; the mouse wheel moves through the rest.
            return $"Players {_scroll + 1}-{_scroll + VisibleRows} of {Seats}";
        }

        // Only the English have their buildings and citizens wired up so far.
        return control.Name.Contains("Civilization Label Player", StringComparison.Ordinal) ? "English" : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        if (control.Name == "M-SS Map Size Combo")
        {
            selected = _size;
            string[] labels = Array.ConvertAll(Sizes, size => size.Label);
            if (Tiles > Sizes[_size].Tiles)
            {
                labels[_size] = $"{Tiles} x {Tiles} (for {Players} players)";
            }

            return labels;
        }

        if (control.Name == DifficultyLabel)
        {
            // A drop-down list of the game's own level names (Devin found the slider hard to use).
            selected = Difficulty;
            var levels = new string[DifficultyNames.Length];
            for (int i = 0; i < levels.Length; i++)
            {
                (int id, string fallback) = DifficultyNames[i];
                levels[i] = Strings?.Invoke(id) is { Length: > 0 } name ? name : fallback;
            }

            return levels;
        }

        int seat = SeatOf(control.Name);
        if (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal))
        {
            if (seat < 1 || seat > Seats)
            {
                return null;
            }

            selected = _nation[seat];
            var names = new string[Nation.Medieval.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = Nation.Medieval[i].Name;
            }

            return names;
        }

        if (seat == 2)
        {
            // A match needs an opponent.
            return new[] { ComputerChoices[0] };
        }

        if (seat > 2 && seat <= Seats)
        {
            selected = _closed[seat] ? 1 : 0;
            return ComputerChoices;
        }

        return null;
    }

    /// <inheritdoc/>
    public int? SliderOf(UiControl control, out int steps)
    {
        steps = DifficultyNames.Length - 1;
        return control.Name == DifficultySlider ? Difficulty : null;
    }

    /// <inheritdoc/>
    public void Slid(UiControl control, int value)
    {
        if (control.Name == DifficultySlider)
        {
            Difficulty = Math.Clamp(value, 0, DifficultyNames.Length - 1);
        }
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
        if (control.Name == "M-SS Map Size Combo")
        {
            _size = Math.Clamp(index, 0, Sizes.Length - 1);
            return;
        }

        if (control.Name == DifficultyLabel)
        {
            Difficulty = Math.Clamp(index, 0, DifficultyNames.Length - 1);
            return;
        }

        int seat = SeatOf(control.Name);
        if (index < 0 || seat < 1 || seat > Seats)
        {
            return;
        }

        if (control.Name.Contains("Civilization Combo", StringComparison.Ordinal))
        {
            _nation[seat] = Math.Clamp(index, 0, Nation.Medieval.Count - 1);
        }
        else if (control.Name.Contains("Name Combo", StringComparison.Ordinal) && seat > 2)
        {
            _closed[seat] = index == 1;
            if (!_closed[seat])
            {
                TakeFreeColor(seat);
            }
        }
        else if (control.Name.Contains("Color Button", StringComparison.Ordinal) && index < Palette.Count)
        {
            // Two players never share a colour: whoever had it gets this seat's old one.
            for (int other = 1; other <= Seats; other++)
            {
                if (other != seat && !_closed[other] && _color[other] == index)
                {
                    _color[other] = _color[seat];
                }
            }

            _color[seat] = index;
        }
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => null;

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control)
    {
        int seat = SeatOf(control.Name);
        return seat >= 1 && seat <= Seats && !_closed[seat] ? Palette[_color[seat]] : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => Palette;

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return control.Name == MapTypePicture ? MapTypePicker.TextureOf(MapType) : null;
    }

    /// <summary>A seat that opens keeps its colour unless someone took it meanwhile.</summary>
    private void TakeFreeColor(int seat)
    {
        var used = new HashSet<int>();
        for (int other = 1; other <= Seats; other++)
        {
            if (other != seat && !_closed[other])
            {
                used.Add(_color[other]);
            }
        }

        for (int step = 0; step < Palette.Count && used.Contains(_color[seat]); step++)
        {
            _color[seat] = (_color[seat] + 1) % Palette.Count;
        }
    }

    /// <summary>A seat control's name without its seat number, such as "M-SS Name Combo Player ".</summary>
    internal static string KindOf(string name) => name[..(name.LastIndexOf("Player ", StringComparison.Ordinal) + 7)];

    /// <summary>The seat number at the end of a name such as "M-SS Name Combo Player 03"; 0 when there is none.</summary>
    internal static int SeatOf(string name)
    {
        int at = name.LastIndexOf("Player ", StringComparison.Ordinal);
        return at >= 0 && int.TryParse(name.AsSpan(at + 7), out int seat) ? seat : 0;
    }

    private static Color[] BuildPalette()
    {
        // Hue in degrees: blue, red, green, yellow, orange, purple, cyan, pink, lime, brown-gold.
        float[] hues = { 220, 0, 125, 52, 28, 275, 185, 320, 85, 38 };
        var colors = new Color[30];
        for (int i = 0; i < hues.Length; i++)
        {
            float hue = hues[i] / 360f;
            bool brown = i == 9;
            colors[i] = Color.FromHsv(hue, brown ? 0.75f : 0.85f, brown ? 0.6f : 0.95f);
            colors[i + 10] = Color.FromHsv(hue, 0.4f, 1f);
            colors[i + 20] = Color.FromHsv(hue, 0.9f, brown ? 0.32f : 0.5f);
        }

        // Three hues give way to the colours no hue can make.
        colors[18] = new Color(0.95f, 0.95f, 0.95f);
        colors[28] = new Color(0.12f, 0.12f, 0.14f);
        colors[19] = new Color(0.6f, 0.62f, 0.66f);
        return colors;
    }
}
