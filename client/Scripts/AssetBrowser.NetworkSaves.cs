using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Saved network games, as in the original. The host saves (Save Game, F9, autosave) and every
/// computer writes the same saved game (Empires_DMW.exe 0x50307e: the save travels to every
/// computer, which shows "Saving game as '%s' ..."; joiners cannot save themselves, string
/// 30665). A saved game is continued from the lobby's "Saved Game" game type (string 31260,
/// tip 8655: "all (non-observer) players must be present to continue a saved multiplayer
/// game"): its seats are the saved game's, each person's kept under their name, and the start
/// needs everyone back (string 10038). Every computer then runs the saved orders alone up to
/// the saved tick before the turns go on together.
/// </summary>
public partial class AssetBrowser
{
    /// <summary>Most bytes a saved game from the host may unpack to.</summary>
    private const int MaxSavedGameBytes = 64 * 1024 * 1024;

    /// <summary>"Quick save and load are only available on the host."</summary>
    private const int HostOnlySaveString = 30665;

    /// <summary>The saved games list shown in place of the lobby while the host picks one; null otherwise.</summary>
    private SavedGameList? _netSavePicker;

    /// <summary>The file of the saved game the host chose in the lobby.</summary>
    private string? _netSavedPath;

    private bool _netSaveCheckChosen;
    private bool _netSaveCheckDone;

    /// <summary>The original's words for a joiner who tries to save.</summary>
    private string HostOnlySaveText() =>
        _gameMenu?.TextOfString(HostOnlySaveString) is { Length: > 0 } text ? text : "Quick save and load are only available on the host.";

    /// <summary>This computer saved the match: on the host of a network match, every other computer saves it too.</summary>
    private void OnGameSavedHere(string name, int tick)
    {
        if (_net is { IsHost: true, Match: not null })
        {
            _net.SendSavedGame(name, tick);
        }
    }

    /// <summary>A joiner: the host saved the match, so this computer writes the same saved game.</summary>
    private void OnHostSavedGame(string name, int tick)
    {
        string title = _gameMenu?.TextOfString(AutoSaveText) is { Length: > 0 } text ? text : "AutoSave";
        if (name.StartsWith(title + " ", StringComparison.Ordinal))
        {
            // The host's autosave: the oldest ones go here as well, as on the host.
            RemoveOldAutosaves(title, GameSettings.AutosavesToKeep - 1);
        }

        _terrainView.SaveWhenReached(name, tick);
    }

    /// <summary>The host chose "Saved Game" as the game type, or pressed the saved game's button: the saved games are listed.</summary>
    private void ShowNetSavePicker()
    {
        if (_originalMenu is null || _net is not { IsHost: true, Match: null })
        {
            return;
        }

        _netSavePicker = SavedGameList.ForLoading(inGame: false);
        _netSavePicker.DoubleClicked += path => ChooseNetSave(path);
        if (!_originalMenu.ShowForm(SavedGameList.MenuLoadFormName, _netSavePicker))
        {
            _netSavePicker = null;
            ShowLobby();
            _originalMenu.SetNote("The game's load screen was not found.");
        }
    }

    /// <summary>The buttons of the saved games list opened from the lobby; true when the press was one of them.</summary>
    private bool OnNetSavePickerPressed(UiControl control)
    {
        if (_netSavePicker is not { } picker || _originalMenu is null)
        {
            return false;
        }

        switch (control.Name)
        {
            case SavedGameList.MenuLoadButton:
                if (picker.SelectedPath is { } path)
                {
                    ChooseNetSave(path);
                }
                else
                {
                    _originalMenu.SetNote("Choose a saved game first.");
                }

                return true;
            case SavedGameList.MenuDeleteButton:
                DeleteSave(picker);
                _originalMenu.ShowForm(picker.FormName, picker);
                return true;
            case SavedGameList.MenuCancelButton:
                _netSavePicker = null;
                ShowLobby();
                return true;
            case SavedGameList.MenuInfoButton:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Host: sets the lobby up to continue a saved game. Its players take the first seats in
    /// player order: the host the seat of the player whose computer saved it, the computers stay
    /// computers, and every other person's seat is kept for them by name.
    /// </summary>
    private bool ChooseNetSave(string path)
    {
        _netSavePicker = null;
        if (_net is not { IsHost: true, Match: null })
        {
            return false;
        }

        if (!RecordingList.TryRead(path, out Dictionary<string, string> settings, out _, out _) || !settings.ContainsKey(TerrainView.SavedTickKey))
        {
            ShowLobby();
            _originalMenu?.SetNote("That saved game cannot be read.");
            return false;
        }

        RecordedMatch saved = ReadRecordedMatch(settings, out MatchRules savedRules, out _, out _);
        if (saved.Players < 2 || saved.Players > MatchSetup.SeatCount)
        {
            ShowLobby();
            _originalMenu?.SetNote("There are too many players in the lobby to play this saved game.");
            return false;
        }

        var seats = new List<SeatInfo>();
        for (int player = 1; player <= saved.Players; player++)
        {
            SeatKind kind = player == saved.Player ? SeatKind.Human : saved.Humans.Contains(player) ? SeatKind.Open : SeatKind.Computer;
            string name = saved.Names is { } names && player <= names.Count ? names[player - 1] : $"Player {player}";
            int nation = saved.Nations is { } nations && player <= nations.Count ? nations[player - 1] : 0;
            int color = saved.Colors is { } colors && player <= colors.Count ? NearestPaletteColor(colors[player - 1]) : (player - 1) % SkirmishLobby.Palette.Count;
            int team = saved.Teams is { } teams && player <= teams.Count ? Math.Max(0, teams[player - 1]) : 0;
            seats.Add(new SeatInfo(kind, 0, kind == SeatKind.Computer ? "Computer" : name, nation, color, team));
        }

        _netSavedPath = path;
        _net.UseSavedGame(Path.GetFileNameWithoutExtension(path), SavedGameList.Describe(path), seats);
        _netLobby?.ShowSavedVariant(savedRules.Variant);
        GD.Print($"Network lobby: continuing the saved game {Path.GetFileName(path)}, {saved.Players} players, people {string.Join(", ", saved.Humans)}.");
        ShowLobby();
        return true;
    }

    /// <summary>The lobby palette's colour nearest a saved colour.</summary>
    private static int NearestPaletteColor(Color color)
    {
        int best = 0;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < SkirmishLobby.Palette.Count; i++)
        {
            Color each = SkirmishLobby.Palette[i];
            float distance = ((each.R - color.R) * (each.R - color.R)) + ((each.G - color.G) * (each.G - color.G)) + ((each.B - color.B) * (each.B - color.B));
            if (distance < bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>Host: starts the chosen saved game on every computer; a note says why when it cannot.</summary>
    private void StartNetworkSave()
    {
        if (_net is null || _netSavedPath is null)
        {
            _originalMenu?.SetNote("Choose a saved game first.");
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(_netSavedPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _originalMenu?.SetNote($"The saved game cannot be read: {error.Message}");
            return;
        }

        if (!RecordingList.TryReadLines(SplitLines(text), out Dictionary<string, string> settings, out _, out _)
            || !settings.TryGetValue(TerrainView.SavedTickKey, out string? tickText)
            || !int.TryParse(tickText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick))
        {
            _originalMenu?.SetNote("That saved game cannot be read.");
            return;
        }

        if (!_net.StartSaved(PackSavedGame(text), Math.Max(1, tick), out string problem, _net.SuggestedInputDelay))
        {
            _originalMenu?.SetNote(problem);
        }
    }

    /// <summary>
    /// Every computer of a continued saved network game builds the saved game's map and players,
    /// with the people where they sit now, and runs the saved orders up to the saved tick.
    /// </summary>
    private void StartNetworkSaveHere(MatchSetup setup, LockstepSession match)
    {
        string? text = UnpackSavedGame(setup.SavedGame);
        if (text is null || !RecordingList.TryReadLines(SplitLines(text), out Dictionary<string, string> settings, out List<(int At, PlayerCommand Command)> orders, out _))
        {
            NetworkSaveFailed("The saved game from the host cannot be read.");
            return;
        }

        RecordedMatch saved = ApplyRecordedSettings(settings);
        IReadOnlyList<SeatInfo> players = setup.Players;
        if (players.Count != saved.Players)
        {
            NetworkSaveFailed($"The saved game has {saved.Players} players, the lobby {players.Count}.");
            return;
        }

        var names = new List<string>();
        var remote = new HashSet<int>();
        for (int i = 0; i < players.Count; i++)
        {
            SeatInfo seat = players[i];
            names.Add(seat.Kind == SeatKind.Computer ? (saved.Names is { } old && i < old.Count ? old[i] : $"Computer {i + 1}") : seat.Name);
            if (seat.Kind == SeatKind.Human && i + 1 != match.LocalPlayer)
            {
                remote.Add(i + 1);
            }
        }

        _resumeAt = Math.Max(1, setup.ResumeTick);
        _replayOrders = orders;
        _replayEnd = int.MaxValue;
        _playbackPath = null;
        _mapPicker = null;
        _netSavePicker = null;
        GD.Print($"Network match: continuing a saved game from tick {setup.ResumeTick} ({orders.Count} saved orders), {players.Count} players, this computer plays {match.LocalPlayer}{(match.IsHost ? " and hosts" : string.Empty)}.");
        StartSkirmish(saved.Tiles, saved.Players, saved.Seed, saved.Type, saved.Colors, saved.Nations, match.LocalPlayer, match, remote, names, saved.Globe);
    }

    /// <summary>The saved game could not be continued here: this computer leaves the network game.</summary>
    private void NetworkSaveFailed(string why)
    {
        GD.PrintErr($"Network match: {why}");
        LeaveMultiplayer();
        ShowMenuForLobby();
        _originalMenu?.ShowForm("Main Menu Screen");
        _originalMenu?.SetNote(why);
    }

    /// <summary>
    /// Automated checks of saved network games: <c>--net-save-at=tick</c> has the host save the
    /// match as "Net save test" at that tick; <c>--net-saved=name</c> has the host's lobby take
    /// that saved game (with <c>--net-autostart=N</c> it starts once N people sit in it).
    /// </summary>
    private void StepNetworkSaveChecks()
    {
        if (_net is { IsHost: true, Match: null } && !_netSaveCheckChosen && _netLobby is not null && GetArgument("--net-saved=") is string name)
        {
            _netSaveCheckChosen = true;
            ChooseNetSave(Path.Combine(TerrainView.SaveFolder(), name + TerrainView.SaveExtension));
        }

        if (_net is { IsHost: true, Match: not null } && !_netSaveCheckDone
            && int.TryParse(GetArgument("--net-save-at="), NumberStyles.Integer, CultureInfo.InvariantCulture, out int at)
            && _terrainView.MatchTick >= at && !_terrainView.CatchingUp)
        {
            _netSaveCheckDone = true;
            int tick = _terrainView.MatchTick;
            ulong checksum = _terrainView.MatchChecksum;
            string? path = _terrainView.SaveGame("Net save test", out string problem);
            GD.Print($"Net save: saved at tick {tick}, checksum {checksum:X16}, {_terrainView.OrderLogDigest(tick)}, file {path ?? problem}");
        }
    }

    /// <summary>A saved game's text, packed to travel to every computer.</summary>
    private static byte[] PackSavedGame(string text)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(Encoding.UTF8.GetBytes(text));
        }

        return output.ToArray();
    }

    /// <summary>A saved game's text from its packed bytes; null when they are damaged or too big.</summary>
    private static string? UnpackSavedGame(byte[] packed)
    {
        try
        {
            using var input = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaxSavedGameBytes)
                {
                    return null;
                }

                output.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A text's lines, whichever line ends it was written with.</summary>
    private static string[] SplitLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
}
