using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The choices of the game's own random map screen ("Multi/Single Setup Screen(Lobby)") for a
/// single player match. Only what OpenEDMW can act on is shown: who plays, the map type and
/// the map size. The rest of the form (ages, population limit, chat, ping) is left out until
/// it means something.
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

    private readonly IReadOnlyList<Color> _colors;
    private readonly bool[] _closed = new bool[SkirmishMap.MaxPlayers + 1];
    private int _size = 1;

    /// <summary>Creates the lobby; <paramref name="colors"/> are the players' colours, player 1 first.</summary>
    public SkirmishLobby(IReadOnlyList<Color> colors)
    {
        _colors = colors;
    }

    /// <summary>The kind of map to generate.</summary>
    public SkirmishMapType MapType { get; private set; } = SkirmishMapType.Continental;

    /// <summary>Side of the map in tiles.</summary>
    public int Tiles => Sizes[_size].Tiles;

    /// <summary>The human plus every computer player that is not closed.</summary>
    public int Players
    {
        get
        {
            int players = 1;
            for (int slot = 2; slot <= SkirmishMap.MaxPlayers; slot++)
            {
                players += _closed[slot] ? 0 : 1;
            }

            return players;
        }
    }

    /// <summary>Moves on to the next map type; the map type button does this.</summary>
    public void NextMapType()
    {
        SkirmishMapType[] types = Enum.GetValues<SkirmishMapType>();
        MapType = types[(Array.IndexOf(types, MapType) + 1) % types.Length];
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control)
    {
        if (Fixed.Contains(control.Name))
        {
            return true;
        }

        int slot = SlotOf(control.Name);
        if (slot < 1 || slot > SkirmishMap.MaxPlayers)
        {
            return false;
        }

        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return slot == 1;
        }

        if (control.Name.Contains("Name Combo Player", StringComparison.Ordinal))
        {
            return slot > 1;
        }

        return !_closed[slot]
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
            return Array.ConvertAll(Sizes, size => size.Label);
        }

        int slot = SlotOf(control.Name);
        if (slot == 2)
        {
            // A match needs an opponent.
            return new[] { ComputerChoices[0] };
        }

        if (slot > 2 && slot <= SkirmishMap.MaxPlayers)
        {
            selected = _closed[slot] ? 1 : 0;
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

        int slot = SlotOf(control.Name);
        if (index >= 0 && slot > 2 && slot <= SkirmishMap.MaxPlayers && control.Name.Contains("Name Combo", StringComparison.Ordinal))
        {
            _closed[slot] = index == 1;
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
        // Colours go to the players in order, so a closed seat does not leave a gap.
        int slot = SlotOf(control.Name);
        int player = 0;
        for (int seat = 1; seat <= slot && seat <= SkirmishMap.MaxPlayers; seat++)
        {
            player += _closed[seat] ? 0 : 1;
        }

        return player >= 1 && player <= _colors.Count ? _colors[player - 1] : null;
    }

    /// <summary>The seat number at the end of a name such as "M-SS Name Combo Player 03"; 0 when there is none.</summary>
    private static int SlotOf(string name)
    {
        int at = name.LastIndexOf("Player ", StringComparison.Ordinal);
        return at >= 0 && int.TryParse(name.AsSpan(at + 7), out int slot) ? slot : 0;
    }
}
