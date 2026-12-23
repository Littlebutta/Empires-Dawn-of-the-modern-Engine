using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Vfs;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The match chat on this screen: in a network match every line goes to every computer through
/// the host, and each shows it only to the players it is for (all, the speaker's allies or
/// enemies, or the players ticked in the alliance window's Chat column), with the original's
/// "(All)", "(Allies)", "(Enemies)" or "(Custom)" before it; in single player lines only show
/// here. Commands typed with "/" never show in the chat; "/gooch" switches the player's cheat on
/// or off in single player, as do the original's own cheat phrases (AssetBrowser.Cheats.cs).
/// </summary>
public partial class AssetBrowser
{
    private static readonly Color NoticeColor = new(0.85f, 0.85f, 0.85f);

    /// <summary>The sound the original plays when another player's line arrives: "Incoming Chat Message" (Game-Mail), sound 942, at 0x501fa4.</summary>
    private const int IncomingChatSound = 942;

    private GameChat? _chat;
    private int _chatCheckStage;

    /// <summary>The original's chat box, a window of its own over the match that does not stop it.</summary>
    private OriginalMenu? _chatMenu;
    private ChatMenu? _chatBox;

    /// <summary>The players ticked in the alliance window's Chat column: they get "Custom" lines.</summary>
    private readonly SortedSet<int> _customChat = new();

    /// <summary>True from a match's start until its first chat choice is set from the teams.</summary>
    private bool _chatChoicePending = true;

    private void BuildChat()
    {
        _chat = new GameChat();
        AddChild(_chat);
        _chat.Said += OnChatSaid;
        _chat.Command += OnChatCommand;
        _chat.OpenBox = OpenChatBox;
        _chat.CloseBox = CloseChatBox;
        _terrainView.Announced += line => _chat?.Add(string.Empty, line, new Color(1f, 0.85f, 0.35f));
        _terrainView.Alerted += line => _chat?.Add(string.Empty, line, Colors.White, GameChat.AlertSeconds);
        _terrainView.GameStrings = id => _originalMenu?.TextOfString(id);
    }

    /// <summary>Builds the original's chat box from the game's menu tables, beside the in-game menu.</summary>
    private void BuildChatBox(OpenEDMW.Assets.Install.GameInstall install, GameFileSystem fileSystem)
    {
        if (_chatMenu is not null)
        {
            CloseChatBox();
            RemoveChild(_chatMenu);
            _chatMenu.QueueFree();
            _chatMenu = null;
        }

        OriginalMenu? menu = OriginalMenu.Create(fileSystem, install, LoadTextureByName);
        if (menu is null)
        {
            return;
        }

        menu.Visible = false;
        menu.PassThrough = true;
        menu.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(menu);

        // The radio buttons click as the original's do (sound 1158, "Game-Button Accept").
        menu.ControlPressed += control => _sounds.PlayTableSound(control.SoundId);
        _chatMenu = menu;
    }

    /// <summary>Opens the original's chat box with a choice of who the line is for; false when the game has no such form.</summary>
    private bool OpenChatBox(ChatTo to)
    {
        if (_chatMenu is null || _chat is null)
        {
            return false;
        }

        var box = new ChatMenu(to, _chat.LastSent, everyoneOnly: _terrainView.Spectating);
        if (!_chatMenu.ShowFormOverGame(ChatMenu.FormName, box))
        {
            return false;
        }

        box.Sent += (text, sentTo) =>
        {
            CloseChatBox();
            _chat?.SendFromBox(text, sentTo);
        };
        box.Cancelled += () =>
        {
            CloseChatBox();
            _chat?.BoxClosed();
        };
        box.ChoiceMoved += () => _chatMenu?.RefreshHostedChecks();
        _chatBox = box;
        _chatMenu.Visible = true;
        box.Entry?.CallDeferred(Control.MethodName.GrabFocus);

        // The recent lines stand above the box: its top, from the form's place in the 4:3 area.
        if (_chatMenu.Form is { } form)
        {
            Vector2 size = GetViewport().GetVisibleRect().Size;
            float height = Mathf.Min(size.Y, size.X * 3f / 4f);
            _chat.BoxTop = size.Y > 0f ? (((size.Y - height) / 2f) + (form.Rect.Top * height)) / size.Y : 1f;
        }

        return true;
    }

    /// <summary>Closes the original's chat box; the choice it showed is kept for the next Enter, as the original keeps it.</summary>
    private void CloseChatBox()
    {
        if (_chatBox is { } box)
        {
            if (_chat is not null)
            {
                _chat.To = box.To;
            }

            box.Entry?.ReleaseFocus();
        }

        _chatBox = null;
        if (_chatMenu is not null)
        {
            _chatMenu.Visible = false;
        }
    }

    /// <summary>Lets the chat open only over a running match with no menu in front of it.</summary>
    private void UpdateChat()
    {
        if (_chat is null)
        {
            return;
        }

        bool overMatch = _terrainView.MatchRunning && !_menu.Visible && _terrainView.IsVisibleInTree();
        // The chat log shows the same lines, so the recent ones step aside while it is open.
        _chat.Visible = overMatch && _chatLog is null;
        _chat.Enabled = overMatch && !(_gameMenu?.Visible ?? false);
        if (_terrainView.MatchRunning && _chatChoicePending)
        {
            // A player on a team starts out talking to the allies, as in the original (0x586b1f).
            _chatChoicePending = false;
            _chat.To = _terrainView.FirstChatTo;
            _customChat.Clear();
            foreach (string ticked in (GetArgument("--chat-custom=") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(ticked, out int player))
                {
                    _customChat.Add(player);
                }
            }
        }

        if (_chatBox?.Entry is { } entry && IsInstanceValid(entry) && entry.IsVisibleInTree() && !entry.HasFocus())
        {
            // The keyboard stays with the open chat box while the mouse works on the map, as in the
            // original: a click on the map must not send the next letters typed to the game's keys.
            entry.GrabFocus();
        }

        ChatBoxCheck();

        // Automated check: --chat=<line> is sent once the match runs; the result prints 100 ticks
        // later. Several lines go one every 15 ticks ("allies:hello|enemies:hi|custom:psst"; a word
        // before a colon says who a line is for), and --chat-custom=1,3 ticks players in the Chat column.
        string? line = GetArgument("--chat=");
        if (line is not null && _terrainView.MatchRunning)
        {
            string[] lines = line.Split('|', StringSplitOptions.RemoveEmptyEntries);
            if (_chatCheckStage < lines.Length && _terrainView.MatchTick >= _chatCheckStage * 15)
            {
                string said = lines[_chatCheckStage];
                int colon = said.IndexOf(':');
                if (colon > 0 && Enum.TryParse(said[..colon], ignoreCase: true, out ChatTo to))
                {
                    _chat.To = to;
                    said = said[(colon + 1)..];
                }

                _chatCheckStage++;
                _chat.Send(said);
                GD.Print($"Chat check: sent '{said}' for {_chat.To}.");
            }
            else if (_chatCheckStage == lines.Length && _terrainView.MatchTick > 100)
            {
                _chatCheckStage++;
                GD.Print("Chat check: " + _terrainView.CheatSummary());
            }
        }
    }

    private void OnChatSaid(string text, ChatTo to)
    {
        if (_net?.Match is not null)
        {
            // The host sends the line back to everyone, this computer included.
            _net.Say(text, to, to == ChatTo.Custom ? ChatLine.BitsOf(_customChat) : 0);
            return;
        }

        _chat?.Add("You", $"{ChatLabel(to)} {text}", LocalChatColor());
        TryOriginalCheat(text);
    }

    /// <summary>The original's words before a line for who it is for, such as "(Allies)".</summary>
    private string ChatLabel(ChatTo to) =>
        _originalMenu?.TextOfString(ChatMenu.LabelStringOf(to)) is { Length: > 0 } label ? label : ChatMenu.LabelOf(to);

    private void OnChatCommand(string command)
    {
        switch (command)
        {
            case "gooch":
                if (_net?.Match is not null)
                {
                    _chat?.Add(string.Empty, "Cheats are off in multiplayer games.", NoticeColor);
                    return;
                }

                _terrainView.UseCheat(CheatCode.Gooch);
                break;
            default:
                _chat?.Add(string.Empty, $"Unknown command: /{command}", NoticeColor);
                break;
        }
    }

    /// <summary>
    /// A chat line from the network, shown only if it is for the player here: the speaker's name in
    /// their player colour, then who it is for and what was said. Another player's line plays the
    /// original's chat sound.
    /// </summary>
    private void OnNetworkChat(ChatLine line)
    {
        if (_chat is null || _net?.Match is null || !_terrainView.ChatReachesHere(line))
        {
            return;
        }

        Color color = NoticeColor;
        foreach (SeatInfo seat in _net.Setup.Seats)
        {
            if (line.Speaker.Length > 0 && seat.Kind == SeatKind.Human && seat.Name == line.Speaker)
            {
                color = SkirmishLobby.Palette[Math.Clamp(seat.Color, 0, SkirmishLobby.Palette.Count - 1)].Lightened(0.35f);
            }
        }

        if (line.Player <= 0)
        {
            _chat.Add(line.Speaker, line.Text, color);
            return;
        }

        _chat.Add(line.Speaker, $"{ChatLabel(line.To)} {line.Text}", color);
        if (line.Player != _net.Match.LocalPlayer)
        {
            _sounds.PlayTableSound(IncomingChatSound);
        }
    }

    private string _chatBoxState = string.Empty;
    private int _chatHistorySeen;

    /// <summary>
    /// Automated check (--chat-box-check): prints each change of the chat box (open or closed, its
    /// choice and which radio button shows ticked) and each new chat line.
    /// </summary>
    private void ChatBoxCheck()
    {
        if (_chat is null || GetArgument("--chat-box-check") is null)
        {
            return;
        }

        string state;
        if (_chatBox is { } box && _chatMenu is not null)
        {
            var ticked = new List<string>();
            foreach (ChatTo to in Enum.GetValues<ChatTo>())
            {
                string name = to switch
                {
                    ChatTo.Allies => "Chat Ally Radio Button",
                    ChatTo.All => "Chat All Radio Button",
                    ChatTo.Enemies => "Chat Enemy Radio Button",
                    _ => "Chat Custom Radio Button",
                };
                if (_chatMenu.TickedForCheck(name) == true)
                {
                    ticked.Add(to.ToString());
                }
            }

            state = $"box open, choice {box.To}, ticked {string.Join("+", ticked)}, text '{box.Entry?.Text}', typing here {GetViewport().GuiGetFocusOwner() == box.Entry}";
        }
        else
        {
            state = $"box closed, Enter opens it for {_chat.To}, plain line {(_chat.Typing ? "open" : "closed")}, Custom lines go to players {(_customChat.Count > 0 ? string.Join(",", _customChat) : "none")}";
        }

        if (state != _chatBoxState)
        {
            _chatBoxState = state;
            GD.Print($"Chat box check: tick {_terrainView.MatchTick}, {state}");
        }

        for (; _chatHistorySeen < _chat.History.Count; _chatHistorySeen++)
        {
            GD.Print($"Chat box check: line '{_chat.History[_chatHistorySeen].Text}'");
        }
    }

    private Color LocalChatColor() =>
        _lastSkirmish?.Colors is { Count: > 0 } colors ? colors[0].Lightened(0.35f) : new Color(1f, 0.95f, 0.8f);
}
