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
    /// The button in the well under the map picture. The game shows the map's picture in the round
    /// frame above it; until those pictures are read, the name here stands for it and a click moves
    /// to the next map type.
    /// </summary>
    public const string MapTypeButton = "M-SS Map/Scenario Button";

    /// <summary>Most seats: the human and 19 computer players.</summary>
    public const int Seats = SkirmishMap.MaxPlayers;

    private const int FormSeats = 16;
    private const int UpperRows = 12;
    private const float UpperTop = 0.079f;
    private const float LowerTop = 0.640f;
    private const float RowPitch = 0.041f;
    private const float RowHeight = 0.037f;

    private static readonly (string Label, int Tiles)[] Sizes =
    {
        ("Small (80 x 80)", 80),
        ("Medium (120 x 120)", 120),
        ("Large (160 x 160)", 160),
        ("Huge (240 x 240)", 240),
    };

    private static readonly string[] ComputerChoices = { "Computer", "Closed" };

    private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "M-SS Player Label", "M-SS Civilization Label", "M-SS Colors Label", "M-SS Map Type Title",
        "M-SS Map Size Title", "M-SS Map Size Combo", MapTypeButton, "M-SS Help Text Box",
        "M-SS Start Game Button", "M-SS Cancel Button",
    };

    private readonly bool[] _closed = new bool[Seats + 1];
    private readonly int[] _color = new int[Seats + 1];
    private int _size = 1;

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
    public SkirmishMapType MapType { get; private set; } = SkirmishMapType.Continental;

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

    /// <summary>Moves on to the next map type; the map type button does this.</summary>
    public void NextMapType()
    {
        SkirmishMapType[] types = Enum.GetValues<SkirmishMapType>();
        MapType = types[(Array.IndexOf(types, MapType) + 1) % types.Length];
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        var arranged = new List<UiControl>(controls.Count + 32);
        foreach (UiControl control in controls)
        {
            int seat = SeatOf(control.Name);
            if (seat < 1)
            {
                arranged.Add(control);
                continue;
            }

            arranged.Add(control with { Rect = RowRect(control.Rect, seat) });
            if (seat == FormSeats)
            {
                // The form stops at seat 16; the seats after it are copies of that row.
                for (int extra = FormSeats + 1; extra <= Seats; extra++)
                {
                    string name = control.Name[..^2] + extra.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    arranged.Add(control with { Name = name, Rect = RowRect(control.Rect, extra) });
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
            && (control.Name.Contains("Civilization Label Player", StringComparison.Ordinal)
                || control.Name.Contains("Color Button Player", StringComparison.Ordinal));
    }

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        if (control.Name == MapTypeButton)
        {
            return MapType == SkirmishMapType.Islands ? "Islands (no ships yet)" : MapType.ToString();
        }

        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return "You";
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

        int seat = SeatOf(control.Name);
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
    public void Chosen(UiControl control, int index)
    {
        if (control.Name == "M-SS Map Size Combo")
        {
            _size = Math.Clamp(index, 0, Sizes.Length - 1);
            return;
        }

        int seat = SeatOf(control.Name);
        if (index < 0 || seat < 1 || seat > Seats)
        {
            return;
        }

        if (control.Name.Contains("Name Combo", StringComparison.Ordinal) && seat > 2)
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

    /// <summary>Where a seat's row goes: twelve rows in the players panel, the rest below it.</summary>
    private static UiRect RowRect(UiRect rect, int seat)
    {
        float top = seat <= UpperRows
            ? UpperTop + ((seat - 1) * RowPitch)
            : LowerTop + ((seat - UpperRows - 1) * RowPitch);
        return new UiRect(rect.Left, top, rect.Right, top + RowHeight);
    }

    /// <summary>The seat number at the end of a name such as "M-SS Name Combo Player 03"; 0 when there is none.</summary>
    private static int SeatOf(string name)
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
