using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own window for choosing a random map ("Lobby Random Map Selection"): a grid of
/// pictures with a name under each. The pictures are the game's, one texture per map type named
/// after it. The 13 map types are those of the game's random map scripts
/// (<c>Data\Random Map Scripts</c>). One OpenEDMW cannot generate yet is shown greyed and
/// cannot be chosen.
/// </summary>
public sealed class MapTypePicker : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Lobby Random Map Selection";

    /// <summary>The window's buttons.</summary>
    public const string AcceptButton = "LRMS Random Map Accept Button";
    public const string CancelButton = "LRMS Random Map Cancel Button";

    private const string ButtonPrefix = "LRMS Random Map Button";
    private const string TextPrefix = "LRMS Random Map Text";

    /// <summary>What a slot of the window stands for.</summary>
    private enum Pick
    {
        /// <summary>One map type.</summary>
        One,

        /// <summary>Any map type, chosen by chance.</summary>
        Random,
    }

    /// <summary>
    /// The window's slots in order: title, picture, the generator's type (null when OpenEDMW cannot make it yet),
    /// the game's own help text (string id) and what the slot stands for.
    /// </summary>
    private static readonly (string Title, string Texture, SkirmishMapType? Type, int HelpId, Pick Pick)[] Entries =
    {
        ("Plains", "plains", SkirmishMapType.Plains, 26908, Pick.One),
        ("Highlands", "highlands", SkirmishMapType.Highlands, 26905, Pick.One),
        ("Continental", "continental", SkirmishMapType.Continental, 26904, Pick.One),
        ("Small Islands", "small islands", SkirmishMapType.Islands, 26910, Pick.One),
        ("Large Islands", "large islands", SkirmishMapType.LargeIslands, 26906, Pick.One),
        ("Team Islands", "team islands", SkirmishMapType.TeamIslands, 26911, Pick.One),
        ("Mediterranean", "mediterranean", SkirmishMapType.Mediterranean, 26907, Pick.One),
        ("Coastal", "coastal", SkirmishMapType.Coastal, 26903, Pick.One),
        ("Rivers", "rivers", SkirmishMapType.Rivers, 26909, Pick.One),
        ("Caspian Sea", "caspian sea", SkirmishMapType.CaspianSea, 26901, Pick.One),
        ("Channels", "channels", SkirmishMapType.Channels, 26902, Pick.One),
        ("Oceania", "oceania", SkirmishMapType.Oceania, 26912, Pick.One),
        ("Peloponnese", "defaultrandommap", SkirmishMapType.Peloponnese, 26916, Pick.One),
        ("Random", "random", null, 26914, Pick.Random),
        ("True Random", "tournament random", SkirmishMapType.TrueRandom, 0, Pick.One),
    };

    /// <summary>What the window says about True Random, which replaced the game's Tourney slot.</summary>
    private const string TrueRandomHelp = "A world made from scratch, mixing the other map types: mountains, coasts, lakes, rivers and islands may all turn up, and no two maps are alike.";

    private readonly Func<int, string?> _text;
    private int _entry = -1;

    private string? _refused;

    /// <summary>Opens the window with a map type already picked.</summary>
    /// <param name="current">The map type chosen so far.</param>
    /// <param name="text">Looks up a text of the game by its string id.</param>
    public MapTypePicker(SkirmishMapType current, Func<int, string?>? text = null)
    {
        Selected = current;
        _text = text ?? (_ => null);
        _entry = Array.FindIndex(Entries, entry => entry.Type == current);
    }

    /// <summary>The map type picked in the window.</summary>
    public SkirmishMapType Selected { get; private set; }

    /// <summary>True for a texture the window shows as a map type's picture (menu art, kept as the game drew it).</summary>
    public static bool IsPicture(string texture) =>
        Array.Exists(Entries, entry => string.Equals(entry.Texture, texture, StringComparison.OrdinalIgnoreCase));

    /// <summary>The texture with the game's picture of a map type.</summary>
    public static string TextureOf(SkirmishMapType type)
    {
        foreach ((_, string texture, SkirmishMapType? entry, _, _) in Entries)
        {
            if (entry == type)
            {
                return texture;
            }
        }

        return "defaultrandommap";
    }

    /// <summary>The name of a map type as the window shows it.</summary>
    public static string TitleOf(SkirmishMapType type)
    {
        foreach ((string title, _, SkirmishMapType? entry, _, _) in Entries)
        {
            if (entry == type)
            {
                return title;
            }
        }

        return type.ToString();
    }

    /// <summary>A picture was clicked. True when it changed the pick.</summary>
    public bool Pressed(UiControl control)
    {
        int entry = EntryOf(control.Name, ButtonPrefix);
        if (entry < 0)
        {
            return false;
        }

        SkirmishMapType type;
        switch (Entries[entry].Pick)
        {
            case Pick.Random:
                type = Enum.GetValues<SkirmishMapType>()[Random.Shared.Next(Enum.GetValues<SkirmishMapType>().Length)];
                break;
            default:
                if (Entries[entry].Type is not SkirmishMapType one)
                {
                    _refused = Entries[entry].Title;
                    _entry = entry;
                    return true;
                }

                type = one;
                break;
        }

        _refused = null;
        _entry = entry;
        Selected = type;
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public bool Shows(UiControl control) =>
        control.Name is AcceptButton or CancelButton or "LRMS Random Map Help Box"
        || EntryOf(control.Name, ButtonPrefix) >= 0
        || EntryOf(control.Name, TextPrefix) >= 0;

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        int entry = EntryOf(control.Name, TextPrefix);
        if (entry >= 0)
        {
            string title = Entries[entry].Title;
            return entry == _entry && _refused is null ? "> " + title + " <" : title;
        }

        return null;
    }

    /// <summary>What the window says about the picked map type.</summary>
    public string Note
    {
        get
        {
            if (_entry < 0)
            {
                return string.Empty;
            }

            (string title, _, _, int helpId, Pick pick) = Entries[_entry];
            string help = helpId > 0 ? _text(helpId)?.Trim() ?? string.Empty : TrueRandomHelp;
            if (_refused is not null)
            {
                return title + ": " + help + " (OpenEDMW cannot generate this map yet.)";
            }

            return pick == Pick.One
                ? title + ": " + help
                : title + ": " + help + " (This time: " + TitleOf(Selected) + ".)";
        }
    }

    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        int entry = EntryOf(control.Name, ButtonPrefix);
        if (entry < 0)
        {
            return null;
        }

        dimmed = Entries[entry].Type is null && Entries[entry].Pick == Pick.One;
        return Entries[entry].Texture;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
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
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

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

    /// <summary>Which entry a control such as "LRMS Random Map Button7" stands for; -1 when none.</summary>
    private static int EntryOf(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.Ordinal)
        && int.TryParse(name.AsSpan(prefix.Length), out int number)
        && number >= 1 && number <= Entries.Length
            ? number - 1
            : -1;
}
