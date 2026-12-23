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
/// connection is doing; the chat has the form's own box and a line to type in, as in the
/// original (Enter sends the line to everyone in the lobby). The host's game type may be a
/// saved game, as in the original: the seats are then the saved game's, the saved game's name is on the map button
/// and what it holds is in the box where the map's picture was ("M-SS Scenario Info ML Text").
/// </summary>
public sealed class NetworkLobby : IMenuFormHost
{
    /// <summary>The button added beside Cancel on a Steam host's screen.</summary>
    public const string InviteButton = "Net Invite Button";

    /// <summary>The help text box at the foot of the form.</summary>
    public const string HelpBox = "M-SS Help Text Box";

    /// <summary>The box over the map's picture that tells what a chosen saved game holds.</summary>
    public const string SavedGameInfoBox = "M-SS Scenario Info ML Text";

    /// <summary>The box that lists the chat lines.</summary>
    public const string ChatBox = "M-SS Chat Previous Messages";

    /// <summary>The line to type a chat message in (tip 8657: "Type a message in this box and press Enter...").</summary>
    public const string ChatEntry = "M-SS Chat Text Edit Box";

    /// <summary>The ping column's heading (string 7096 "Ping").</summary>
    public const string PingHeading = "M-SS Ping Label";

    /// <summary>The ping column's rows, "M-SS Ping Status Player 01" to 16.</summary>
    private const string PingRow = "M-SS Ping Status Player ";

    /// <summary>The rating column's heading: online ratings, which this lobby has no use for.</summary>
    private const string RatingHeading = "M-SS Rating Label";

    /// <summary>The rating column's rows, "M-SS Rating Text 01" to 16.</summary>
    private const string RatingRow = "M-SS Rating Text ";

    /// <summary>The "Saved Game" game type (string 31260), the host's third choice after Normal and Globe.</summary>
    private const int SavedGameTypeIndex = 2;

    /// <summary>The game's controls that a saved game makes pointless: its map and options are the saved game's.</summary>
    private static readonly HashSet<string> NotForSavedGames = new(StringComparer.OrdinalIgnoreCase)
    {
        SkirmishLobby.MapTypePicture, "M-SS Map Size Title", "M-SS Map Size Combo", SkirmishLobby.AddBotButton, SkirmishLobby.RemoveBotButton,
    };

    /// <summary>The game options a saved game still shows: the game type, its variant (as saved) and the team column's heading.</summary>
    private static readonly HashSet<string> SavedGameOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "M-SS Game Type Title", SkirmishLobby.GameTypeCombo, "M-SS Team Label",
        "M-SS Game Variant Title", SkirmishLobby.VariantButton, SkirmishLobby.VariantPicture,
    };

    /// <summary>The chat lines the box keeps.</summary>
    private const int ChatLines = 100;

    /// <summary>The longest line that can be typed.</summary>
    private const int ChatLength = 200;

    /// <summary>Most teams; one more is the random team ("?"), as in the single player lobby.</summary>
    private const int TeamCount = 10;

    private static readonly string[] SeatChoices = { "Open", "Computer", "Closed" };

    private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "M-SS Player Label", "M-SS Civilization Label", "M-SS Colors Label", "M-SS Map Type Title",
        "M-SS Map Size Title", "M-SS Map Size Combo", SkirmishLobby.MapTypeButton, SkirmishLobby.MapTypePicture,
        HelpBox, "M-SS Cancel Button", ChatBox, ChatEntry,
    };

    private readonly SkirmishLobby _layout;
    private readonly MultiplayerSession _session;
    private readonly bool _steam;
    private readonly List<ChatLine> _chat = new();
    private LobbyChatBox? _chatBox;
    private LineEdit? _entry;
    private string _typed = string.Empty;
    private bool _refocus;

    /// <summary>Shows a session's lobby; <paramref name="steam"/> adds the invite button for the host.</summary>
    public NetworkLobby(MultiplayerSession session, bool steam, Func<int, string?>? strings)
    {
        _session = session;
        _steam = steam;
        _layout = new SkirmishLobby { Strings = strings };
        if (session.IsHost)
        {
            session.SetOptions(_layout.SaveOptions());
        }

        session.PingsChanged += () => PingsChanged = true;

        session.ChatReceived += line =>
        {
            if (session.Match is not null)
            {
                // In a match the lines belong to the match's own chat.
                return;
            }

            _chat.Add(line);
            if (_chat.Count > ChatLines)
            {
                _chat.RemoveAt(0);
            }

            if (_chatBox is not null && GodotObject.IsInstanceValid(_chatBox))
            {
                _chatBox.Add(line);
            }
        };
    }

    /// <summary>What the connection is doing, shown in the help box.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Set when a ping changed: the screen puts the new pings in place (and clears it).</summary>
    public bool PingsChanged { get; set; }

    /// <summary>For automated checks: the ping column as shown, one entry per person's seat but the host's.</summary>
    public string PingsForCheck()
    {
        var shown = new List<string>();
        for (int seat = 0; seat < _session.Setup.Seats.Count; seat++)
        {
            if (HasPing(_session.Setup.Seats[seat]))
            {
                int ping = _session.PingOf(seat);
                shown.Add($"seat {seat + 1} {_session.Setup.Seats[seat].Name}: {PingText(ping)}{(ping < 0 ? string.Empty : $" ms ({PingShade(ping)})")}");
            }
        }

        return shown.Count == 0 ? "none" : string.Join(", ", shown);
    }

    /// <summary>
    /// A ping as the original's lobby shows it: rounded down to 25 milliseconds; "..." until the
    /// host has measured it.
    /// </summary>
    private static string PingText(int ping) => ping < 0 ? "..." : (ping - (ping % 25)).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The original's colours for a ping (as rounded): green up to 500 ms, yellow up to 1000 ms,
    /// red above ("/r0/g255/b0", "/r255/g255/b0", "/r255/g0/b0").
    /// </summary>
    private static string PingShade(int ping)
    {
        int shown = ping - (ping % 25);
        return shown <= 500 ? "green" : shown <= 1000 ? "yellow" : "red";
    }

    /// <summary>
    /// True for a seat with a ping: a person's, but not the host's own, as in the original (the
    /// host's row has none, the time is to the host and back).
    /// </summary>
    private bool HasPing(SeatInfo seat) => seat.Kind == SeatKind.Human && seat.PeerId != 0 && seat.PeerId != _session.Setup.HostId;

    /// <summary>Raised on the host when it chose "Saved Game" as the game type: the saved games should be listed.</summary>
    public event Action? SavedGameWanted;

    /// <summary>
    /// Raised on the host when it picked Open, Computer or Closed for a seat a person holds: the
    /// original asks "Boot this Player?" (string 10006) first. The seat and what it should become.
    /// </summary>
    public event Action<int, SeatKind>? BootWanted;

    /// <summary>
    /// Host: sends the person in a seat away, if they still sit there, and makes the seat what was
    /// picked; <paramref name="reason"/> is what their screen says.
    /// </summary>
    public void Boot(int seat, ulong peer, SeatKind kind, string reason)
    {
        if (!IsHost || (uint)seat >= (uint)_session.Setup.Seats.Count || _session.Setup.Seats[seat] is not { Kind: SeatKind.Human } held || held.PeerId != peer)
        {
            return;
        }

        _session.Kick(seat, reason);
        if (kind != SeatKind.Open)
        {
            _session.SetSeatKind(seat, kind, "Computer");
        }
    }

    /// <summary>
    /// True for a seat the host may boot its person from, as in the original: anyone's but the
    /// host's own (a saved game's seats are the saved game's).
    /// </summary>
    private bool MayBoot(SeatInfo info) => IsHost && !SavedGame && info.Kind == SeatKind.Human && info.PeerId != 0 && info.PeerId != _session.Transport.LocalId;

    /// <summary>True while the host has a saved game to continue rather than a new map.</summary>
    public bool SavedGame => _session.Setup.IsSavedGame;

    /// <summary>What the help box at the foot of the screen shows: the connection's state.</summary>
    public string HelpText => Status;

    /// <summary>
    /// Called before the form is built again (a seat or an option changed): when the chat line
    /// has the keyboard, the new one takes it over with the words typed so far.
    /// </summary>
    public void NoteTyping() => _refocus = _entry is not null && GodotObject.IsInstanceValid(_entry) && _entry.HasFocus();

    /// <summary>For automated checks: the lines in the chat box and what the typing line holds.</summary>
    public string ChatStateForCheck()
    {
        bool box = _chatBox is not null && GodotObject.IsInstanceValid(_chatBox) && _chatBox.IsInsideTree();
        bool line = _entry is not null && GodotObject.IsInstanceValid(_entry) && _entry.IsInsideTree();
        string last = _chat.Count > 0 ? $"{_chat[^1].Speaker}: {_chat[^1].Text}" : "none";
        return $"{_chat.Count} lines (last '{last}'), box {(box ? $"shows {_chatBox!.GetParagraphCount()} lines" : "missing")}, "
            + (line ? $"typing line '{_entry!.Text}' {(_entry.HasFocus() && _entry.IsEditing() ? "takes the keys" : "does not take the keys")}" : "typing line missing");
    }

    /// <summary>The session behind the screen.</summary>
    public MultiplayerSession Session => _session;

    /// <summary>The kind of map the host picked.</summary>
    public SkirmishMapType MapType => (SkirmishMapType)Math.Clamp(_session.Setup.MapType, 0, Enum.GetValues<SkirmishMapType>().Length - 1);

    /// <summary>Side of the map in tiles: the chosen size, or more when this many players need it.</summary>
    public int Tiles => SkirmishLobby.SideFor(SkirmishLobby.SizeTiles(_session.Setup.SizeIndex), Math.Max(2, PlayingSeats()), Options.Globe, MapType, SeatTeams());

    /// <summary>Team of each playing seat as picked so far; a seat on the random team counts as a team alone.</summary>
    private List<int> SeatTeams()
    {
        var teams = new List<int>();
        foreach (SeatInfo seat in _session.Setup.Seats)
        {
            if (seat.Plays)
            {
                teams.Add(seat.Team > TeamCount ? 0 : seat.Team);
            }
        }

        return teams;
    }

    private bool IsHost => _session.IsHost;

    /// <summary>The game options as the host set them: ages, population, speed, variant, check boxes, difficulty.</summary>
    public SkirmishLobby Options
    {
        get
        {
            if (!IsHost)
            {
                _layout.LoadOptions(_session.Setup.Options);
            }

            return _layout;
        }
    }

    /// <summary>
    /// The host's rules for the match: the lobby's options, and each playing seat's team, a seat on
    /// the random team getting a numbered one. <paramref name="random"/> gives a number below its argument.
    /// </summary>
    public MatchRules BuildRules(Func<int, int> random)
    {
        var teams = new List<int>();
        int players = PlayingSeats();
        foreach (SeatInfo seat in _session.Setup.Seats)
        {
            if (seat.Plays)
            {
                teams.Add(seat.Team > TeamCount ? 1 + random(Math.Max(2, Math.Min(TeamCount, players))) : seat.Team);
            }
        }

        return Options.BuildRules(random) with { Teams = teams };
    }

    /// <summary>A click on the variant button or picture: only the host changes it. True when the form should be shown again.</summary>
    public bool Pressed(UiControl control)
    {
        if (IsHost && control.Name == SkirmishLobby.AddBotButton)
        {
            // As in the single player lobby: the first closed seat gets a computer player.
            for (int seat = 0; seat < _session.Setup.Seats.Count; seat++)
            {
                if (_session.Setup.Seats[seat].Kind == SeatKind.Closed)
                {
                    _session.SetSeatKind(seat, SeatKind.Computer, "Computer");
                    return true;
                }
            }

            return false;
        }

        if (IsHost && control.Name == SkirmishLobby.RemoveBotButton)
        {
            // The last computer player's seat closes.
            for (int seat = _session.Setup.Seats.Count - 1; seat >= 0; seat--)
            {
                if (_session.Setup.Seats[seat].Kind == SeatKind.Computer)
                {
                    _session.SetSeatKind(seat, SeatKind.Closed);
                    return true;
                }
            }

            return false;
        }

        if (!IsHost || SavedGame || !_layout.Pressed(control))
        {
            // A saved game keeps the variant it was played with.
            return false;
        }

        _session.SetOptions(_layout.SaveOptions());
        return true;
    }

    /// <summary>Host: the variant picture shows the chosen saved game's variant (Empire Builder or Action).</summary>
    public void ShowSavedVariant(GameVariant variant)
    {
        if (!IsHost)
        {
            return;
        }

        byte[] options = _layout.SaveOptions();
        options[4] = (byte)variant;
        _layout.LoadOptions(options);
        _session.SetOptions(_layout.SaveOptions());
    }

    /// <inheritdoc/>
    public int? SliderOf(UiControl control, out int steps) => Options.SliderOf(control, out steps);

    /// <inheritdoc/>
    public void Slid(UiControl control, int value)
    {
        if (IsHost)
        {
            _layout.Slid(control, value);
            _session.SetOptions(_layout.SaveOptions());
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        var arranged = new List<UiControl>(FitSavedGameInfo(_layout.Arrange(controls)));
        PlacePingColumn(arranged);
        UiControl? addBot = arranged.Find(control => control.Name == SkirmishLobby.AddBotButton);
        bool buttonRow = IsHost && (!SavedGame || _steam);
        if (addBot is null || !buttonRow)
        {
            return arranged;
        }

        // The host's own buttons (Add Bot, Remove Bot, Invite Friends) sit in a row above the
        // chat; the chat box starts just below them.
        float below = addBot.Rect.Bottom + 0.008f;
        int box = arranged.FindIndex(control => control.Name == ChatBox);
        if (box >= 0 && arranged[box].Rect.Top < below)
        {
            UiRect rect = arranged[box].Rect;
            arranged[box] = arranged[box] with { Rect = new UiRect(rect.Left, below, rect.Right, rect.Bottom) };
        }

        if (_steam)
        {
            // Invite Friends wears the same button art as Add Bot, to its left in the row, from
            // where the original has its online lobby's tab ("M-SS GS Lobby Tab Button", which
            // this lobby does not show) to the gap before Add Bot.
            float width = addBot.Rect.Right - addBot.Rect.Left;
            float right = addBot.Rect.Left - (width * 0.06f);
            float left = arranged.Find(control => control.Name == "M-SS GS Lobby Tab Button")?.Rect.Left ?? right - (width * 1.3f);
            arranged.Add(addBot with { Name = InviteButton, Id = addBot.Id + 2, Rect = new UiRect(left, addBot.Rect.Top, right, addBot.Rect.Bottom) });
        }

        return arranged;
    }

    /// <summary>
    /// The original's ping column is right of the team column, where this lobby has the scroll
    /// bar for its 20 seats; it moves into the rating column's place between the names and the
    /// nations (online ratings are not used here), each row on its own seat's line.
    /// </summary>
    private static void PlacePingColumn(List<UiControl> arranged)
    {
        UiControl? heading = arranged.Find(control => control.Name == RatingHeading);
        UiControl? row = arranged.Find(control => control.Name.StartsWith(RatingRow, StringComparison.Ordinal));
        if (heading is null || row is null)
        {
            return;
        }

        float left = row.Rect.Left;
        float right = row.Rect.Right;
        for (int i = 0; i < arranged.Count; i++)
        {
            UiControl control = arranged[i];
            if (control.Name == PingHeading)
            {
                arranged[i] = control with { Rect = new UiRect(left, heading.Rect.Top, right, heading.Rect.Bottom) };
            }
            else if (control.Name.StartsWith(PingRow, StringComparison.Ordinal))
            {
                arranged[i] = control with { Rect = new UiRect(left, control.Rect.Top, right, control.Rect.Bottom) };
            }
        }
    }

    /// <summary>
    /// The form's saved game box reaches down over the saved game's button; it ends just above
    /// it, so the button's name stays clear.
    /// </summary>
    private static IReadOnlyList<UiControl> FitSavedGameInfo(IReadOnlyList<UiControl> controls)
    {
        UiControl? button = null;
        int box = -1;
        for (int i = 0; i < controls.Count; i++)
        {
            if (controls[i].Name == SkirmishLobby.MapTypeButton)
            {
                button = controls[i];
            }
            else if (controls[i].Name == SavedGameInfoBox)
            {
                box = i;
            }
        }

        if (button is null || box < 0 || controls[box].Rect.Bottom <= button.Rect.Top)
        {
            return controls;
        }

        var fitted = new List<UiControl>(controls);
        UiRect rect = controls[box].Rect;
        fitted[box] = controls[box] with { Rect = new UiRect(rect.Left, rect.Top, rect.Right, button.Rect.Top - 0.004f) };
        return fitted;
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

        if (control.Name == SavedGameInfoBox)
        {
            return SavedGame;
        }

        if (SavedGame && NotForSavedGames.Contains(control.Name))
        {
            return false;
        }

        if (control.Name is "M-SS Start Game Button" or SkirmishLobby.AddBotButton or SkirmishLobby.RemoveBotButton)
        {
            // Only the host starts the game and seats computer players.
            return IsHost;
        }

        if (Fixed.Contains(control.Name) || control.Name == PingHeading)
        {
            return true;
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (control.Name.StartsWith(PingRow, StringComparison.Ordinal))
        {
            return seat >= 1 && seat <= _session.Setup.Seats.Count && HasPing(_session.Setup.Seats[seat - 1]);
        }

        if (seat < 1)
        {
            // The game options belong to the single player lobby's own code; a saved game has its own.
            return SavedGame ? SavedGameOptions.Contains(control.Name) : Options.Shows(control);
        }

        if (seat > MatchSetup.SeatCount)
        {
            return false;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        if (control.Name.Contains("Team Button Player", StringComparison.Ordinal))
        {
            return Shown(info);
        }

        // The host sets what sits in a seat without a person, and may boot the person from another's.
        bool hostSets = IsHost && !SavedGame && (info.Kind != SeatKind.Human || MayBoot(info));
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
            return Shown(info) && !MayEdit(seat - 1);
        }

        return Shown(info) && control.Name.Contains("Color Button Player", StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    public Control? Custom(UiControl control, Font font)
    {
        switch (control.Name)
        {
            case ChatBox:
                return MakeChatBox(control, font);
            case ChatEntry:
                return MakeChatEntry(font);
        }

        if (control.Name != SavedGameInfoBox || !SavedGame)
        {
            return null;
        }

        // What the chosen saved game holds, where the map's picture was.
        var info = new Label
        {
            Text = _session.Setup.SavedGameInfo,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipText = true,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        info.AddThemeFontOverride("font", font);
        info.AddThemeColorOverride("font_color", Colors.White);
        info.AddThemeColorOverride("font_outline_color", Colors.Black);
        info.AddThemeConstantOverride("outline_size", 4);
        var fill = new StyleBoxFlat { BgColor = new Color(0.12f, 0.10f, 0.07f, 0.78f), BorderColor = new Color(0.78f, 0.62f, 0.22f) };
        fill.SetBorderWidthAll(2);
        fill.SetContentMarginAll(6f);
        info.AddThemeStyleboxOverride("normal", fill);
        return info;
    }

    /// <summary>The chat lines so far, on the dark fill the form's other text boxes have.</summary>
    private LobbyChatBox MakeChatBox(UiControl control, Font font)
    {
        var box = new LobbyChatBox(new Color(control.TextColor.Red / 255f, control.TextColor.Green / 255f, control.TextColor.Blue / 255f));
        box.AddThemeFontOverride("normal_font", font);
        var fill = new StyleBoxFlat { BgColor = new Color(0.12f, 0.10f, 0.07f, 0.78f), BorderColor = new Color(0.78f, 0.62f, 0.22f) };
        fill.SetBorderWidthAll(2);
        fill.SetContentMarginAll(6f);
        box.AddThemeStyleboxOverride("normal", fill);
        foreach (ChatLine line in _chat)
        {
            box.Add(line);
        }

        _chatBox = box;
        return box;
    }

    /// <summary>
    /// The line to type in: Enter sends it to everyone in the lobby (EEUIELEChat), an empty line
    /// is not sent. What was typed, and the keyboard, carry over when the form is built again.
    /// </summary>
    private LineEdit MakeChatEntry(Font font)
    {
        // Enter sends and the line stays ready for the next one, as in the original.
        LineEdit entry = MenuEntry.Make(font, _typed, ChatLength);
        entry.KeepEditingOnTextSubmit = true;
        entry.TextChanged += text => _typed = text;
        entry.TextSubmitted += text =>
        {
            Send(text);
            entry.Clear();
        };
        entry.GuiInput += inputEvent =>
        {
            if (inputEvent is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                // Escape lets go of the keyboard; the words stay.
                entry.AcceptEvent();
                entry.ReleaseFocus();
            }
        };
        if (_refocus)
        {
            _refocus = false;
            entry.CaretColumn = _typed.Length;
            entry.CallDeferred(LineEdit.MethodName.Edit);
        }

        _entry = entry;
        return entry;
    }

    private void Send(string text)
    {
        _typed = string.Empty;
        _session.Say(text.Trim());
    }

    /// <summary>
    /// True when a seat's nation, colour and team show: a playing seat, or in a saved game a
    /// person's seat that waits for them.
    /// </summary>
    private bool Shown(SeatInfo info) => info.Plays || (SavedGame && info.Kind == SeatKind.Open);

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        switch (control.Name)
        {
            case SkirmishLobby.MapTypeButton:
                return SavedGame ? _session.Setup.SavedGameName : MapTypePicker.TitleOf(MapType);
            case InviteButton:
                return "Invite Friends";
            case "M-SS Player Label":
                return $"Players {_layout.Scroll + 1}-{_layout.Scroll + SkirmishLobby.VisibleRows} of {MatchSetup.SeatCount}";
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1)
        {
            return Options.TextOf(control);
        }

        if (seat > MatchSetup.SeatCount)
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
                SeatKind.Open when SavedGame && info.Name.Length > 0 => $"Waiting for {info.Name}",
                SeatKind.Open => "Open",
                _ => "Closed",
            };
        }

        if (control.Name.Contains("Civilization Label Player", StringComparison.Ordinal))
        {
            return Nation.ChoiceNames()[Nation.ClampChoice(info.Nation)];
        }

        if (control.Name.StartsWith(PingRow, StringComparison.Ordinal))
        {
            return PingText(_session.PingOf(seat - 1));
        }

        return null;
    }

    /// <inheritdoc/>
    public Color? TextColorOf(UiControl control)
    {
        if (!control.Name.StartsWith(PingRow, StringComparison.Ordinal))
        {
            return null;
        }

        int ping = _session.PingOf(SkirmishLobby.SeatOf(control.Name) - 1);
        if (ping < 0)
        {
            return null;
        }

        return PingShade(ping) switch
        {
            "green" => new Color(0f, 1f, 0f),
            "yellow" => new Color(1f, 1f, 0f),
            _ => new Color(1f, 0f, 0f),
        };
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        if (control.Name == "M-SS Map Size Combo")
        {
            int size = Math.Clamp(_session.Setup.SizeIndex, 0, SkirmishLobby.SizeLabels.Count - 1);
            string[] labels = SkirmishLobby.SizeChoices(size, Math.Max(2, PlayingSeats()), Options.Globe, MapType, SeatTeams());
            if (!IsHost)
            {
                return new[] { labels[size] };
            }

            selected = size;
            return labels;
        }

        if (control.Name == SkirmishLobby.GameTypeCombo)
        {
            // Normal, Globe, and for the host of a network game "Saved Game"; joiners see the choice only.
            string[] types = { SkirmishLobby.GameTypes[0], SkirmishLobby.GameTypes[1], SavedGameTypeName };
            int type = SavedGame ? SavedGameTypeIndex : Options.Globe ? 1 : 0;
            if (!IsHost)
            {
                return new[] { types[type] };
            }

            selected = type;
            return types;
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1)
        {
            // Joiners see the host's choice only.
            IReadOnlyList<string>? choices = Options.OptionsOf(control, out selected);
            if (choices is null || IsHost || selected < 0 || selected >= choices.Count)
            {
                return choices;
            }

            string chosen = choices[selected];
            selected = 0;
            return new[] { chosen };
        }

        if (seat > MatchSetup.SeatCount)
        {
            return null;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        if (control.Name.Contains("Team Button Player", StringComparison.Ordinal))
        {
            selected = Math.Clamp(info.Team, 0, TeamCount + 1);
            var teams = new string[TeamCount + 2];
            teams[0] = "-";
            for (int team = 1; team <= TeamCount; team++)
            {
                teams[team] = team.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            teams[TeamCount + 1] = "?";
            if (!MayEdit(seat - 1))
            {
                string chosen = teams[selected];
                selected = 0;
                return new[] { chosen };
            }

            return teams;
        }

        if (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal))
        {
            selected = Nation.ClampChoice(info.Nation);
            return Nation.ChoiceNames();
        }

        if (control.Name.Contains("Name Combo Player", StringComparison.Ordinal) && MayBoot(info))
        {
            // The person's name, then what the seat may become instead (Empires_DMW.exe 0x68c6e4).
            selected = 0;
            return new[] { info.Name, SeatChoices[0], SeatChoices[1], SeatChoices[2] };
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

        if (control.Name == SkirmishLobby.GameTypeCombo && IsHost)
        {
            if (index == SavedGameTypeIndex)
            {
                // The saved game takes over once one is picked from the list.
                SavedGameWanted?.Invoke();
                return;
            }

            _session.ClearSavedGame();
        }

        int seat = SkirmishLobby.SeatOf(control.Name);
        if (seat < 1)
        {
            if (IsHost)
            {
                _layout.Chosen(control, index);
                _session.SetOptions(_layout.SaveOptions());
            }

            return;
        }

        if (seat > MatchSetup.SeatCount)
        {
            return;
        }

        SeatInfo info = _session.Setup.Seats[seat - 1];
        if (control.Name.Contains("Team Button", StringComparison.Ordinal) && MayEdit(seat - 1))
        {
            _session.ChangeSeat(seat - 1, info.Nation, info.Color, Math.Clamp(index, 0, TeamCount + 1));
        }
        else if (control.Name.Contains("Name Combo", StringComparison.Ordinal) && MayBoot(info))
        {
            // Picking anything but the person asks first, as the original does.
            if (index > 0)
            {
                BootWanted?.Invoke(seat - 1, index switch { 1 => SeatKind.Open, 2 => SeatKind.Computer, _ => SeatKind.Closed });
            }
        }
        else if (control.Name.Contains("Name Combo", StringComparison.Ordinal))
        {
            _session.SetSeatKind(seat - 1, index switch { 0 => SeatKind.Open, 1 => SeatKind.Computer, _ => SeatKind.Closed }, "Computer");
        }
        else if (control.Name.Contains("Civilization Combo", StringComparison.Ordinal) && MayEdit(seat - 1))
        {
            _session.ChangeSeat(seat - 1, Nation.ClampChoice(index), info.Color, info.Team);
        }
        else if (control.Name.Contains("Color Button", StringComparison.Ordinal) && MayEdit(seat - 1) && index < SkirmishLobby.Palette.Count)
        {
            _session.ChangeSeat(seat - 1, info.Nation, index, info.Team);
        }
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => Options.CheckedOf(control);

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        if (IsHost)
        {
            _layout.Toggled(control, ticked);
            _session.SetOptions(_layout.SaveOptions());
        }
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
        return Shown(info) ? SkirmishLobby.Palette[Math.Clamp(info.Color, 0, SkirmishLobby.Palette.Count - 1)] : null;
    }

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return control.Name == SkirmishLobby.MapTypePicture ? MapTypePicker.TextureOf(MapType) : Options.PictureOf(control, out dimmed);
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps) => _layout.Scrolled(steps);

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total) =>
        _layout.ScrollBar(controls, out area, out position, out visible, out total);

    /// <summary>The host edits every playing seat; a joiner only their own; nobody a saved game's.</summary>
    private bool MayEdit(int seat) =>
        !SavedGame && (IsHost ? _session.Setup.Seats[seat].Plays : _session.Setup.Seats[seat].PeerId == _session.Transport.LocalId);

    /// <summary>The game's words for the "Saved Game" game type.</summary>
    private string SavedGameTypeName => _layout.Strings?.Invoke(31260) is { Length: > 0 } text ? text : "Saved Game";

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
