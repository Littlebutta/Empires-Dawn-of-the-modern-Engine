using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own lobby screen for a network game. The seats come from the host's
/// <see cref="MultiplayerSession"/>: the host opens, closes and fills seats with computer
/// players and picks the map; everyone picks their own nation and colour; other people's
/// choices show as the form's read-only labels, as in the original. The help box shows what the
/// connection is doing and the chat.
/// </summary>
public sealed class NetworkLobby : IMenuFormHost
{
    /// <summary>The button added beside Cancel on a Steam host's screen.</summary>
    public const string InviteButton = "Net Invite Button";

    /// <summary>The help text box at the foot of the form.</summary>
    public const string HelpBox = "M-SS Help Text Box";

    private const int ChatLines = 4;

    private static readonly string[] SeatChoices = { "Open", "Computer", "Closed" };

    private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "M-SS Player Label", "M-SS Civilization Label", "M-SS Colors Label", "M-SS Map Type Title",
        "M-SS Map Size Title", "M-SS Map Size Combo", SkirmishLobby.MapTypeButton, SkirmishLobby.MapTypePicture,
        HelpBox, "M-SS Cancel Button",
    };

    private readonly SkirmishLobby _layout = new();
    private readonly MultiplayerSession _session;
    private readonly bool _steam;
    private readonly List<string> _chat = new();

    /// <summary>Shows a session's lobby; <paramref name="steam"/> adds the invite button for the host.</summary>
    public NetworkLobby(MultiplayerSession session, bool steam)
    {
        _session = session;
        _steam = steam;
        session.ChatReceived += (speaker, text) =>
        {
            _chat.Add(speaker.Length > 0 ? $"{speaker}: {text}" : text);
            if (_chat.Count > ChatLines)
            {
                _chat.RemoveAt(0);
            }
        };
    }

    /// <summary>What the connection is doing, shown above the chat.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>What the help box at the foot of the screen shows: the connection's state and the latest chat.</summary>
    public string HelpText => Status + (_chat.Count > 0 ? "\n" + string.Join("\n", _chat) : string.Empty);

    /// <summary>The session behind the screen.</summary>
    public MultiplayerSession Session => _session;

    /// <summary>The kind of map the host picked.</summary>
    public SkirmishMapType MapType => (SkirmishMapType)Math.Clamp(_session.Setup.MapType, 0, Enum.GetValues<SkirmishMapType>().Length - 1);

    /// <summary>Side of the map in tiles: the chosen size, or more when this many players need it.</summary>
    public int Tiles => Math.Max(SkirmishLobby.SizeTiles(_session.Setup.SizeIndex), SkirmishMap.SmallestSide(Math.Max(2, PlayingSeats())));

    private bool IsHost => _session.IsHost;

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        IReadOnlyList<UiControl> arranged = _layout.Arrange(controls);
        if (!IsHost || !_steam)
        {
            return arranged;
        }

        // The invite button is a copy of Cancel, one button's width to the left of the leftmost
        // of Cancel and Start, so it wears the form's own button art.
        UiControl? cancel = null;
        float left = float.MaxValue;
        foreach (UiControl control in arranged)
        {
            if (control.Name == "M-SS Cancel Button")
            {
                cancel = control;
            }

            if (control.Name is "M-SS Cancel Button" or "M-SS Start Game Button")
            {
                left = Math.Min(left, control.Rect.Left);
            }
        }

        if (cancel is null)
        {
            return arranged;
        }

        float width = cancel.Rect.Right - cancel.Rect.Left;
        float gap = width * 0.1f;
        var list = new List<UiControl>(arranged)
        {
            cancel with { Name = InviteButton, Rect = new UiRect(left - gap - width, cancel.Rect.Top, left - gap, cancel.Rect.Bottom) },
        };
        return list;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control)
    {
        int seat = SkirmishLobby.SeatOf(control.Name);
        return seat >= 1 && seat <= MatchSetup.SeatCount && MayEdit(seat - 1) ? SkirmishLobby.Palette : null;
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control)
    {
        if (control.Name == InviteButton)
        {
            return IsHost && _steam;
        }

        if (control.Name == "M-SS Start Game Button")
        {
            return IsHost;
        }

        if (Fixed.Contains(control.Name))
        {
            return true;
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1 || seat > MatchSetup.SeatCount)
        {
            return false;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        bool hostSets = IsHost && info.Kind != SeatKind.Human;
        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return !hostSets;
        }

        if (control.Name.Contains("Name Combo Player", StringComparison.Ordinal))
        {
            return hostSets;
        }

        if (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal))
        {
            return info.Plays && MayEdit(seat - 1);
        }

        if (control.Name.Contains("Civilization Label Player", StringComparison.Ordinal))
        {
            return info.Plays && !MayEdit(seat - 1);
        }

        return info.Plays && control.Name.Contains("Color Button Player", StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        switch (control.Name)
        {
            case SkirmishLobby.MapTypeButton:
                return MapTypePicker.TitleOf(MapType);
            case InviteButton:
                return "Invite Friends";
            case "M-SS Player Label":
                return $"Players {_layout.Scroll + 1}-{_layout.Scroll + SkirmishLobby.VisibleRows} of {MatchSetup.SeatCount}";
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1 || seat > MatchSetup.SeatCount)
        {
            return null;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return info.Kind switch
            {
                SeatKind.Human => info.PeerId == _session.Transport.LocalId ? $"{info.Name} (you)" : info.Name,
                SeatKind.Computer => "Computer",
                SeatKind.Open => "Open",
                _ => "Closed",
            };
        }

        if (control.Name.Contains("Civilization Label Player", StringComparison.Ordinal))
        {
            return Nation.Medieval[Math.Clamp(info.Nation, 0, Nation.Medieval.Count - 1)].Name;
        }

        return null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        if (control.Name == "M-SS Map Size Combo")
        {
            int size = Math.Clamp(_session.Setup.SizeIndex, 0, SkirmishLobby.SizeLabels.Count - 1);
            if (!IsHost)
            {
                return new[] { SkirmishLobby.SizeLabels[size] };
            }

            selected = size;
            return SkirmishLobby.SizeLabels;
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1 || seat > MatchSetup.SeatCount)
        {
            return null;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        if (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal))
        {
            selected = Math.Clamp(info.Nation, 0, Nation.Medieval.Count - 1);
            var names = new string[Nation.Medieval.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = Nation.Medieval[i].Name;
            }

            return names;
        }

        if (control.Name.Contains("Name Combo Player", StringComparison.Ordinal) && IsHost)
        {
            selected = info.Kind switch { SeatKind.Open => 0, SeatKind.Computer => 1, _ => 2 };
            return SeatChoices;
        }

        return null;
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
        if (index < 0)
        {
            return;
        }

        if (control.Name == "M-SS Map Size Combo")
        {
            _session.SetMap(_session.Setup.MapType, index);
            return;
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1 || seat > MatchSetup.SeatCount)
        {
            return;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        if (control.Name.Contains("Name Combo", StringComparison.Ordinal))
        {
            _session.SetSeatKind(seat - 1, index switch { 0 => SeatKind.Open, 1 => SeatKind.Computer, _ => SeatKind.Closed }, "Computer");
        }
        else if (control.Name.Contains("Civilization Combo", StringComparison.Ordinal) && MayEdit(seat - 1))
        {
            _session.ChangeSeat(seat - 1, Math.Clamp(index, 0, Nation.Medieval.Count - 1), info.Color, info.Team);
        }
        else if (control.Name.Contains("Color Button", StringComparison.Ordinal) && MayEdit(seat - 1) && index < SkirmishLobby.Palette.Count)
        {
            _session.ChangeSeat(seat - 1, info.Nation, index, info.Team);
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
        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1 || seat > MatchSetup.SeatCount)
        {
            return null;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        return info.Plays ? SkirmishLobby.Palette[Math.Clamp(info.Color, 0, SkirmishLobby.Palette.Count - 1)] : null;
    }

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return control.Name == SkirmishLobby.MapTypePicture ? MapTypePicker.TextureOf(MapType) : null;
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps) => _layout.Scrolled(steps);

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total) =>
        _layout.ScrollBar(controls, out area, out position, out visible, out total);

    /// <summary>The host edits every playing seat; a joiner only their own.</summary>
    private bool MayEdit(int seat) =>
        IsHost ? _session.Setup.Seats[seat].Plays : _session.Setup.Seats[seat].PeerId == _session.Transport.LocalId;

    private int PlayingSeats()
    {
        int count = 0;
        foreach (SeatInfo seat in _session.Setup.Seats)
        {
            count += seat.Plays ? 1 : 0;
        }

        return count;
    }
}
