using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;

namespace OpenEDMW.Client;

/// <summary>A nation the World War I advance may lead to, as the town centre offers it now.</summary>
/// <param name="Research">The advance that turns the player into that nation.</param>
/// <param name="Affordable">Whether the player can pay for it now; a choice they cannot pay for is greyed and does nothing.</param>
/// <param name="Tooltip">The words that show while the mouse rests on its button (name, price, help).</param>
public sealed record NationChoice(Research Research, bool Affordable, string Tooltip);

/// <summary>
/// The original's "Civilization Transition" window (form 75), which the advance to World War I
/// opens (EEUIEMGCivTransition, Empires_DMW.exe 0x758de1; filled at 0x41739b):
/// <list type="bullet">
/// <item>Title (Order 0): string 30146 + the player's epoch, the name of the age being entered ("World War I").</item>
/// <item>Text (Order 1): the player's nation's transition text from the nation table (dbphoenixcivtable +336).</item>
/// <item>The advances of the epoch that lead to a nation the player may join, in the technology table's order:
/// with two, the buttons of Orders 8 and 10 and the names below them (9, 11); otherwise those of
/// Orders 2, 4 and 6 (names 3, 5, 7). A name is the nation's (dbphoenixcivtable +208, "United Kingdom").</item>
/// <item>A button sends the advance as the bar's button does, and the window closes (0x758a45). Escape, or a
/// click of either mouse button outside the window, closes it (EEUIECSEEscape, 0x417a39).</item>
/// </list>
/// </summary>
public sealed class NationChoiceMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Civilization Transition";

    private const int TitleOrder = 0;
    private const int TextOrder = 1;
    private const int ThreeFirstButtonOrder = 2;
    private const int TwoFirstButtonOrder = 8;

    private readonly string _title;
    private readonly string _text;
    private readonly IReadOnlyList<NationChoice> _choices;
    private readonly IReadOnlyList<string> _names;

    /// <summary>The window for one town centre's choices.</summary>
    /// <param name="building">The building the advance is bought at.</param>
    /// <param name="title">The window's title.</param>
    /// <param name="text">The words about the player's nation.</param>
    /// <param name="choices">The nations on offer, in the order the buttons show them.</param>
    /// <param name="names">The name under each choice's button.</param>
    public NationChoiceMenu(int building, string title, string text, IReadOnlyList<NationChoice> choices, IReadOnlyList<string> names)
    {
        Building = building;
        _title = title;
        _text = text;
        _choices = choices;
        _names = names;
    }

    /// <summary>The building the advance is bought at.</summary>
    public int Building { get; }

    /// <summary>The names under the buttons, in order (automated checks).</summary>
    public IReadOnlyList<string> Names => _names;

    /// <summary>The window's title (automated checks).</summary>
    public string Title => _title;

    /// <summary>The words about the player's nation (automated checks).</summary>
    public string Text => _text;

    /// <summary>
    /// The choice a control of the form shows, or -1. Two choices use the form's two-button row;
    /// one or three use the three-button row (one alone in its middle place).
    /// </summary>
    private int ChoiceAt(UiControl control, out bool isButton)
    {
        isButton = false;
        int first = _choices.Count == 2 ? TwoFirstButtonOrder : ThreeFirstButtonOrder;
        int places = _choices.Count == 2 ? 2 : 3;
        int offset = control.Order - first;
        if (offset < 0 || offset >= places * 2)
        {
            return -1;
        }

        isButton = offset % 2 == 0;
        int place = offset / 2;
        int choice = _choices.Count == 1 ? (place == 1 ? 0 : -1) : place;
        return choice < _choices.Count ? choice : -1;
    }

    /// <summary>The advance a press of the control chooses; null for any other control or a choice the player cannot pay for.</summary>
    public Research? ChoiceOf(UiControl control) =>
        ChoiceAt(control, out bool isButton) is int index and >= 0 && isButton && _choices[index].Affordable ? _choices[index].Research : null;

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public bool Shows(UiControl control) =>
        control.Order is TitleOrder or TextOrder || ChoiceAt(control, out _) >= 0;

    /// <inheritdoc/>
    public string? TextOf(UiControl control) => control.Order switch
    {
        TitleOrder => _title,
        TextOrder => _text,
        _ => ChoiceAt(control, out bool isButton) is int index and >= 0 && !isButton ? _names[index] : null,
    };

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        if (ChoiceAt(control, out bool isButton) is not (int index and >= 0) || !isButton)
        {
            return null;
        }

        dimmed = !_choices[index].Affordable;
        return _choices[index].Research.Icon ?? _choices[index].Research.ChoiceIcon;
    }

    /// <inheritdoc/>
    public string? TooltipOf(UiControl control) =>
        ChoiceAt(control, out bool isButton) is int index and >= 0 && isButton ? _choices[index].Tooltip : null;

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = -1;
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
}
