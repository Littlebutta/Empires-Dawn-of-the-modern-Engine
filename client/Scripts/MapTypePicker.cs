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

    private static readonly (string Title, string Texture, SkirmishMapType? Type, string About)[] Entries =
    {
        ("Plains", "plains", SkirmishMapType.Plains, "Open land with gentle hills. Every player starts on the same landmass."),
        ("Highlands", "highlands", SkirmishMapType.Highlands, "Mountains and cliffs divide the land into valleys and passes."),
        ("Continental", "continental", SkirmishMapType.Continental, "One large continent with the sea around it."),
        ("Small Islands", "small islands", SkirmishMapType.Islands, "Each player starts on an island. Ships are not in OpenEDMW yet, so players cannot reach each other."),
        ("Large Islands", "large islands", null, string.Empty),
        ("Team Islands", "team islands", null, string.Empty),
        ("Mediterranean", "mediterranean", null, string.Empty),
        ("Coastal", "coastal", null, string.Empty),
        ("Rivers", "rivers", null, string.Empty),
        ("Caspian Sea", "caspian sea", null, string.Empty),
        ("Channels", "channels", null, string.Empty),
        ("Oceania", "oceania", null, string.Empty),
        ("Peloponnese", "defaultrandommap", null, string.Empty),
    };

    private string? _refused;

    /// <summary>Opens the window with a map type already picked.</summary>
    public MapTypePicker(SkirmishMapType current) => Selected = current;

    /// <summary>The map type picked in the window.</summary>
    public SkirmishMapType Selected { get; private set; }

    /// <summary>The texture with the game's picture of a map type.</summary>
    public static string TextureOf(SkirmishMapType type)
    {
        foreach ((_, string texture, SkirmishMapType? entry, _) in Entries)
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
        foreach ((string title, _, SkirmishMapType? entry, _) in Entries)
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

        if (Entries[entry].Type is not SkirmishMapType type)
        {
            _refused = Entries[entry].Title;
            return true;
        }

        _refused = null;
        if (type == Selected)
        {
            return false;
        }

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
            (string title, _, SkirmishMapType? type, _) = Entries[entry];
            return type == Selected ? "> " + title + " <" : title;
        }

        return null;
    }

    /// <summary>What the window says about the picked map type.</summary>
    public string Note
    {
        get
        {
            if (_refused is not null)
            {
                return _refused + " maps cannot be generated in OpenEDMW yet.";
            }

            foreach ((string title, _, SkirmishMapType? type, string about) in Entries)
            {
                if (type == Selected)
                {
                    return title + ": " + about;
                }
            }

            return string.Empty;
        }
    }

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        int entry = EntryOf(control.Name, ButtonPrefix);
        if (entry < 0)
        {
            return null;
        }

        dimmed = Entries[entry].Type is null;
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
