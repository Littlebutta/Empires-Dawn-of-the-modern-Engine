using System;
using Godot;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The match chat on this screen: in a network match lines go to everyone through the host; in
/// single player they only show here. Commands typed with "/" never show in the chat; "/gooch"
/// switches the player's cheat on or off in single player.
/// </summary>
public partial class AssetBrowser
{
    private static readonly Color NoticeColor = new(0.85f, 0.85f, 0.85f);

    private GameChat? _chat;
    private int _chatCheckStage;

    private void BuildChat()
    {
        _chat = new GameChat();
        AddChild(_chat);
        _chat.Said += OnChatSaid;
        _chat.Command += OnChatCommand;
        _terrainView.Announced += line => _chat?.Add(string.Empty, line, new Color(1f, 0.85f, 0.35f));
        _terrainView.GameStrings = id => _originalMenu?.TextOfString(id);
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

        // Automated check: --chat=<line> is sent once the match runs; the result prints 100 ticks later.
        string? line = GetArgument("--chat=");
        if (line is not null && _terrainView.MatchRunning)
        {
            if (_chatCheckStage == 0)
            {
                _chatCheckStage = 1;
                _chat.Send(line);
                GD.Print($"Chat check: sent '{line}'.");
            }
            else if (_chatCheckStage == 1 && _terrainView.MatchTick > 100)
            {
                _chatCheckStage = 2;
                GD.Print("Chat check: " + _terrainView.CheatSummary());
            }
        }
    }

    private void OnChatSaid(string text)
    {
        if (_net?.Match is not null)
        {
            // The host sends the line back to everyone, this computer included.
            _net.Say(text);
            return;
        }

        _chat?.Add("You", text, LocalChatColor());
    }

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

    /// <summary>A chat line from the network: the speaker's name in their player colour.</summary>
    private void OnNetworkChat(string speaker, string text)
    {
        if (_chat is null || _net?.Match is null)
        {
            return;
        }

        Color color = NoticeColor;
        foreach (SeatInfo seat in _net.Setup.Seats)
        {
            if (speaker.Length > 0 && seat.Kind == SeatKind.Human && seat.Name == speaker)
            {
                color = SkirmishLobby.Palette[Math.Clamp(seat.Color, 0, SkirmishLobby.Palette.Count - 1)].Lightened(0.35f);
            }
        }

        _chat.Add(speaker, text, color);
    }

    private Color LocalChatColor() =>
        _lastSkirmish?.Colors is { Count: > 0 } colors ? colors[0].Lightened(0.35f) : new Color(1f, 0.95f, 0.8f);
}
