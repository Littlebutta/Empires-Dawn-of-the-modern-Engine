using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own "Alliance and Tribute" window ("Diplomacy Screen"), opened from the button
/// beside the small map: one row per other player with a "Chat" box (the players ticked there
/// get the chat box's "Custom" lines), its name, nation, attitude, an "Ally" box and buttons that
/// add tribute. OK sends the changes as orders, so they reach every computer of a network match
/// on the same tick, and keeps the Chat ticks.
/// </summary>
public sealed class DiplomacyMenu : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Diplomacy Screen";

    /// <summary>The window's buttons.</summary>
    public const string OkButton = "D OK Button";
    public const string CancelButton = "D Cancel Button";
    public const string ClearButton = "D Clear Tributes Button";

    /// <summary>What one click on a tribute button adds (a right click takes it away).</summary>
    public const int TributeStep = 100;

    /// <summary>What one click adds or takes away with Shift held.</summary>
    public const int TributeShiftStep = 500;

    /// <summary>The boxes of the Chat column, one per row: who gets "Custom" chat lines.</summary>
    private const string CustomChatPrefix = "D Custom Chat Checkbox ";

    /// <summary>The colour swatch put before each player's name.</summary>
    private const string SwatchPrefix = "D Player Colour ";
    private const string OwnSwatch = "D Player Colour Own";
    private const int SwatchKind = 31;

    // The form's own rows are numbered 2 to 16; row 1 is the player's own line. Only the first
    // eight fit inside the window above its buttons, so those show the players scrolled into view.
    private const int FirstRow = 2;
    private const int VisibleRows = 8;
    private const int LastRow = FirstRow + VisibleRows - 1;
    private int _scroll;

    private static readonly (string Name, ResourceKind Kind)[] Resources =
    {
        ("Food", ResourceKind.Food), ("Wood", ResourceKind.Wood), ("Stone", ResourceKind.Stone), ("Gold", ResourceKind.Gold),
    };

    private readonly SimWorld _world;
    private readonly int _human;
    private readonly IReadOnlyList<int> _others;
    private readonly Func<int, string> _nameOf;
    private readonly Func<int, string> _nationOf;
    private readonly Func<int, Color>? _colorOf;
    private readonly Dictionary<int, bool> _ally = new();
    private readonly Dictionary<(int Player, ResourceKind Kind), int> _tribute = new();

    /// <summary>Opens the window for the human player of a match.</summary>
    /// <param name="world">The match.</param>
    /// <param name="human">The player at this computer.</param>
    /// <param name="players">Every player of the match, the human player included.</param>
    /// <param name="nameOf">The name shown for a player.</param>
    /// <param name="nationOf">The nation shown for a player.</param>
    /// <param name="colorOf">A player's colour, shown before the name; null shows none.</param>
    public DiplomacyMenu(SimWorld world, int human, IEnumerable<int> players, Func<int, string> nameOf, Func<int, string> nationOf, Func<int, Color>? colorOf = null)
    {
        _world = world;
        _human = human;
        _nameOf = nameOf;
        _nationOf = nationOf;
        _colorOf = colorOf;
        var others = new List<int>();
        foreach (int player in players)
        {
            if (player != human && player > SimWorld.NeutralPlayer)
            {
                others.Add(player);
                _ally[player] = world.HasDeclaredAlly(human, player) || world.GetTeam(human) > 0 && world.GetTeam(human) == world.GetTeam(player);
            }
        }

        _others = others;
    }

    /// <summary>
    /// The players ticked in the Chat column, who get the chat box's "Custom" lines: filled with
    /// the ticks kept from before when the window opens, read back when OK is pressed.
    /// </summary>
    public SortedSet<int> CustomChat { get; } = new();

    /// <summary>The orders the window's changes stand for, to be issued when OK is pressed.</summary>
    public IEnumerable<PlayerCommand> Orders(int tick)
    {
        foreach (int player in _others)
        {
            bool teamMate = _world.GetTeam(_human) > 0 && _world.GetTeam(_human) == _world.GetTeam(player);
            if (!teamMate && !_world.TeamsLocked && _ally[player] != _world.HasDeclaredAlly(_human, player))
            {
                yield return new PlayerCommand(tick, _human, CommandType.SetDiplomacy, Array.Empty<int>(),
                    new FixVector2(_ally[player] ? Fix64.One : Fix64.Zero, Fix64.Zero), player);
            }
        }

        foreach (((int player, ResourceKind kind), int amount) in _tribute)
        {
            if (amount > 0)
            {
                yield return new PlayerCommand(tick, _human, CommandType.Tribute, Array.Empty<int>(),
                    new FixVector2(Fix64.FromInt((int)kind), Fix64.FromInt(amount)), player);
            }
        }
    }

    /// <summary>A button of the window was clicked. True when it changed what the window shows.</summary>
    public bool Pressed(UiControl control)
    {
        if (control.Name == ClearButton)
        {
            _tribute.Clear();
            return true;
        }

        foreach ((string name, ResourceKind kind) in Resources)
        {
            string prefix = $"D {name} Button ";
            if (control.Name.StartsWith(prefix, StringComparison.Ordinal) && PlayerOfRow(control.Name[prefix.Length..]) is int player)
            {
                // A left click adds a step, up to what the player has; a right click takes a
                // step away. With Shift held the step is 500 instead of 100.
                int step = Input.IsKeyPressed(Key.Shift) ? TributeShiftStep : TributeStep;
                if (OriginalMenu.LastClickWasRight)
                {
                    int left = Math.Max(0, _tribute.GetValueOrDefault((player, kind)) - step);
                    if (left > 0)
                    {
                        _tribute[(player, kind)] = left;
                    }
                    else
                    {
                        _tribute.Remove((player, kind));
                    }

                    return true;
                }

                Add(player, kind, step);
                return true;
            }
        }

        return false;
    }

    /// <summary>Plans a tribute of a resource to a player, up to what is left of the stock after the other plans.</summary>
    public void Add(int player, ResourceKind kind, int step)
    {
        int planned = 0;
        foreach (((int _, ResourceKind what), int amount) in _tribute)
        {
            planned += what == kind ? amount : 0;
        }

        int add = Math.Min(step, _world.GetStockpile(_human, kind) - planned);
        if (add > 0)
        {
            _tribute[(player, kind)] = _tribute.GetValueOrDefault((player, kind)) + add;
        }
    }

    /// <summary>What is planned for a player of a resource.</summary>
    public int Planned(int player, ResourceKind kind) => _tribute.GetValueOrDefault((player, kind));

    /// <inheritdoc/>
    public bool TakesRightClick(UiControl control)
    {
        foreach ((string name, ResourceKind _) in Resources)
        {
            if (control.Name.StartsWith($"D {name} Button ", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A colour swatch before a name label, the name moved right to make room, so each player is
    /// known by colour as on the map.
    /// </summary>
    private void AddSwatch(List<UiControl> shown, UiControl label, string swatchName)
    {
        float height = label.Rect.Bottom - label.Rect.Top;
        float side = height * 0.75f;
        float top = label.Rect.Top + ((height - side) / 2f);
        // The window is wider than tall: a square swatch is about half as wide, in form units.
        float wide = side * 0.75f;
        shown.Add(label with { Rect = label.Rect with { Left = label.Rect.Left + wide + 0.004f } });
        shown.Add(label with
        {
            Name = swatchName,
            Kind = SwatchKind,
            Rect = new UiRect(label.Rect.Left, top, label.Rect.Left + wide, top + side),
        });
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        var shown = new List<UiControl>(controls.Count);
        foreach (UiControl control in controls)
        {
            if (!Shows(control))
            {
                // Rows with nobody on them are left out altogether, so their buttons cannot be
                // taken for strays lying over the window's own buttons.
                continue;
            }

            // The resource pictures become their names, the number boxes and tribute buttons
            // ordinary words and buttons.
            if (control.Name is "D Food Icon" or "D Wood Icon" or "D Stone Icon" or "D Gold Icon" || control.Kind == 20)
            {
                shown.Add(control with { Kind = UiControlKind.Label });
            }
            else if (control.Kind == 31)
            {
                shown.Add(control with { Kind = UiControlKind.Button });
            }
            else if (_colorOf is not null && control.Name == "D Player's Name Label")
            {
                AddSwatch(shown, control, OwnSwatch);
            }
            else if (_colorOf is not null && control.Name.StartsWith("D Player Name Label ", StringComparison.Ordinal))
            {
                AddSwatch(shown, control, SwatchPrefix + control.Name["D Player Name Label ".Length..]);
            }
            else
            {
                shown.Add(control);
            }
        }

        return shown;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public bool Shows(UiControl control)
    {
        string name = control.Name;
        if (name.Contains("Iron", StringComparison.Ordinal)
            || name.StartsWith("D Current Relationship Label", StringComparison.Ordinal)
            || name.Contains("Status Bitmap", StringComparison.Ordinal) || name == "D Tool Tips")
        {
            // No iron and no network status pictures in OpenEDMW's matches.
            return false;
        }

        int space = name.LastIndexOf(' ');
        if (space > 0 && int.TryParse(name[(space + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return PlayerOfRow(name[(space + 1)..]) is not null;
        }

        return true;
    }

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        string name = control.Name;
        switch (name)
        {
            case CancelButton:
                return "Cancel";
            case "D Player's Name Label":
                return _nameOf(_human);
            case "D Player's Civ Label":
                return _nationOf(_human);
            case "D Food Icon":
                return "Food";
            case "D Wood Icon":
                return "Wood";
            case "D Stone Icon":
                return "Stone";
            case "D Gold Icon":
                return "Gold";
        }

        foreach ((string resource, ResourceKind kind) in Resources)
        {
            if (name == $"D Player's {resource} Label")
            {
                return _world.GetStockpile(_human, kind).ToString(CultureInfo.InvariantCulture);
            }

            string prefix = $"D {resource} Button ";
            if (name.StartsWith(prefix, StringComparison.Ordinal) && PlayerOfRow(name[prefix.Length..]) is int to)
            {
                return _tribute.GetValueOrDefault((to, kind)).ToString(CultureInfo.InvariantCulture);
            }
        }

        int space = name.LastIndexOf(' ');
        if (space < 0 || PlayerOfRow(name[(space + 1)..]) is not int player)
        {
            return null;
        }

        if (name.StartsWith("D Player Name Label", StringComparison.Ordinal))
        {
            return _nameOf(player);
        }

        if (name.StartsWith("D Civ Name Label", StringComparison.Ordinal))
        {
            // The nation, and how the two stand (the form's own attitude labels sit over its title).
            return $"{_nationOf(player)} ({Standing(player)})";
        }

        if (name.StartsWith("D Allied Check Box", StringComparison.Ordinal) || name.StartsWith(CustomChatPrefix, StringComparison.Ordinal))
        {
            // The boxes have no words of their own (the Chat boxes' caption in the table is a stray "Arial").
            return string.Empty;
        }

        return null;
    }

    /// <summary>How the human player and another stand: team, ally, offering an alliance, or enemy.</summary>
    private string Standing(int player)
    {
        bool teamMate = _world.GetTeam(_human) > 0 && _world.GetTeam(_human) == _world.GetTeam(player);
        return teamMate ? "Team"
            : _world.AreAllies(_human, player) ? "Ally"
            : _world.HasDeclaredAlly(player, _human) ? "Offers alliance"
            : "Enemy";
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
    public bool? CheckedOf(UiControl control)
    {
        if (control.Name.StartsWith(CustomChatPrefix, StringComparison.Ordinal))
        {
            return PlayerOfRow(control.Name[CustomChatPrefix.Length..]) is int chatter ? CustomChat.Contains(chatter) : null;
        }

        const string Prefix = "D Allied Check Box ";
        if (!control.Name.StartsWith(Prefix, StringComparison.Ordinal) || PlayerOfRow(control.Name[Prefix.Length..]) is not int player)
        {
            return null;
        }

        return _ally[player];
    }

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        if (control.Name.StartsWith(CustomChatPrefix, StringComparison.Ordinal) && PlayerOfRow(control.Name[CustomChatPrefix.Length..]) is int chatter)
        {
            if (ticked)
            {
                CustomChat.Add(chatter);
            }
            else
            {
                CustomChat.Remove(chatter);
            }

            return;
        }

        const string Prefix = "D Allied Check Box ";
        if (control.Name.StartsWith(Prefix, StringComparison.Ordinal) && PlayerOfRow(control.Name[Prefix.Length..]) is int player)
        {
            // Team mates stay allies, and nothing changes while the teams are locked.
            bool teamMate = _world.GetTeam(_human) > 0 && _world.GetTeam(_human) == _world.GetTeam(player);
            _ally[player] = teamMate || (_world.TeamsLocked ? _ally[player] : ticked);
        }
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control)
    {
        if (_colorOf is null || !control.Name.StartsWith(SwatchPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        if (control.Name == OwnSwatch)
        {
            return _colorOf(_human);
        }

        return PlayerOfRow(control.Name[SwatchPrefix.Length..]) is int player ? _colorOf(player) : null;
    }

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return null;
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps)
    {
        int next = Math.Clamp(_scroll + steps, 0, Math.Max(0, _others.Count - VisibleRows));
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
        // Just right of the player rows, as tall as the rows on show.
        float top = float.MaxValue;
        float bottom = 0f;
        float right = 0f;
        foreach (UiControl control in controls)
        {
            int space = control.Name.LastIndexOf(' ');
            if (space > 0 && int.TryParse(control.Name[(space + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int row)
                && row >= FirstRow && row <= LastRow)
            {
                top = Math.Min(top, control.Rect.Top);
                bottom = Math.Max(bottom, control.Rect.Bottom);
                right = Math.Max(right, control.Rect.Right);
            }
        }

        area = new UiRect(right + 0.002f, top, right + 0.011f, bottom);
        position = _scroll;
        visible = VisibleRows;
        total = _others.Count;
        return bottom > top;
    }

    /// <summary>The player on a row of the form, by the row's number text; null for a row with nobody.</summary>
    private int? PlayerOfRow(string number)
    {
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int row) || row < FirstRow || row > LastRow)
        {
            return null;
        }

        int index = _scroll + row - FirstRow;
        return index < _others.Count ? _others[index] : null;
    }
}
