using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Saved games. The simulation gives the same match from the same map and the same orders, so a
/// saved game is the match's settings and every order given so far, with the tick it was saved
/// on. Loading one starts the same map and runs the orders through at full speed up to that tick;
/// from there the match goes on as usual, with the computers thinking and the player in charge.
/// A network match is saved by its host, and every computer in it writes the same saved game
/// (Empires_DMW.exe 0x50307e: "Saving game as '%s' ..." on each); a saved network game is
/// continued from the lobby, every computer running the saved orders alone up to the saved tick
/// before the turns go on together.
/// </summary>
public partial class TerrainView
{
    /// <summary>File ending of saved games.</summary>
    public const string SaveExtension = ".oedsave";

    /// <summary>The settings line that holds the tick a saved game was saved on.</summary>
    public const string SavedTickKey = "saved";

    /// <summary>Ticks a loading game runs through in one drawn frame.</summary>
    private const int CatchUpTicksPerFrame = 240;

    private List<string>? _orderLog;
    private List<string>? _logSettings;
    private int _resumeAt;
    private string? _savedNote;
    private double _savedNoteSeconds;
    private (string Name, int Tick)? _saveWhenReached;

    /// <summary>
    /// Raised when this computer saved the match itself (Save Game, quick save, autosave): the
    /// name and the tick. The host of a network match then has every other computer save it too.
    /// </summary>
    public event Action<string, int>? GameSaved;

    /// <summary>The folder of saved games, made when missing.</summary>
    public static string SaveFolder()
    {
        string folder = ProjectSettings.GlobalizePath("user://saves");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Starts the log of this match's orders, kept so the game can be saved. A loaded game
    /// passes the orders it was saved with, so that saving it again keeps them.
    /// </summary>
    public void BeginOrderLog(IEnumerable<string> settings, List<(int At, PlayerCommand Command)>? earlier)
    {
        _logSettings = new List<string>();
        foreach (string line in settings)
        {
            if (!line.StartsWith(SavedTickKey + "=", StringComparison.Ordinal))
            {
                _logSettings.Add(line);
            }
        }

        _orderLog = new List<string>();
        _saveWhenReached = null;
        if (earlier is not null)
        {
            foreach ((int at, PlayerCommand command) in earlier)
            {
                _orderLog.Add(OrderLine(at, command));
            }
        }
    }

    /// <summary>Forgets the order log: recorded games cannot be saved.</summary>
    public void EndOrderLog()
    {
        _orderLog = null;
        _logSettings = null;
        _saveWhenReached = null;
    }

    /// <summary>The running match's checksum, for automated checks.</summary>
    public ulong MatchChecksum => _world?.ComputeChecksum() ?? 0UL;

    /// <summary>True while a loaded game runs through its orders up to where it was saved.</summary>
    public bool CatchingUp => _world is not null && _resumeAt > 0 && _world.Tick < _resumeAt;

    /// <summary>
    /// True when the running match can be saved here now: a match on this computer, or a network
    /// match on its host ("Quick save and load are only available on the host.", string 30665).
    /// </summary>
    public bool CanSave => _world is not null && _orderLog is not null && _logSettings is not null && !Replaying && (Lockstep is null || Lockstep.IsHost);

    /// <summary>
    /// Saves the running match under a name in the saved games folder (a save of the same name is
    /// replaced). Returns the file written, or null with the reason in <paramref name="problem"/>.
    /// </summary>
    public string? SaveGame(string name, out string problem)
    {
        problem = string.Empty;
        if (!CanSave || _world is null || _orderLog is null || _logSettings is null)
        {
            // In a network match only the host saves, as in the original (string 30665).
            problem = Lockstep is { IsHost: false } ? GameText(30665, "Quick save and load are only available on the host.") : "This game cannot be saved.";
            return null;
        }

        string clean = CleanSaveName(name);
        if (clean.Length == 0)
        {
            problem = "Type a name for the saved game first.";
            return null;
        }

        int tick = _world.Tick;
        string? path = WriteSave(clean, tick, out problem, copy: false);
        if (path is not null)
        {
            _savedNote = $"Game saved as \"{clean}\".";
            _savedNoteSeconds = 3;
            GameSaved?.Invoke(clean, tick);
        }

        return path;
    }

    /// <summary>
    /// A computer in a network match the host saved: writes the same saved game, under the same
    /// name, once this computer's match has reached the tick the host saved on (at once when it
    /// is there already), with the orders given before that tick.
    /// </summary>
    public void SaveWhenReached(string name, int tick)
    {
        _saveWhenReached = (CleanSaveName(name), Math.Max(0, tick));
        WritePendingSave();
    }

    /// <summary>Writes the host's save asked for by <see cref="SaveWhenReached"/> once the match has got there.</summary>
    private void WritePendingSave()
    {
        if (_saveWhenReached is not { } pending || _world is null || _world.Tick < pending.Tick || _orderLog is null)
        {
            return;
        }

        _saveWhenReached = null;
        if (pending.Name.Length == 0)
        {
            return;
        }

        string? path = WriteSave(pending.Name, pending.Tick, out string problem, copy: true);
        // "Saving game as '%s' ..." (string 30661), as every computer in the original shows.
        _savedNote = GameText(30661, "Saving game as '%s' ...").Replace("%s", pending.Name, StringComparison.Ordinal);
        _savedNoteSeconds = 3;
        GD.Print(path is not null ? $"Saved game copy: {path} at tick {pending.Tick} ({OrderLogDigest(pending.Tick)})" : $"Saved game copy: {problem}");
    }

    /// <summary>
    /// Writes a saved game: the settings, the tick, and the orders given before it. A copy for
    /// the host's save leaves alone a file of the same name that already holds this match at
    /// this tick (two copies of the game on one computer share the folder).
    /// </summary>
    private string? WriteSave(string clean, int tick, out string problem, bool copy)
    {
        problem = string.Empty;
        if (_orderLog is null || _logSettings is null)
        {
            problem = "This game cannot be saved.";
            return null;
        }

        string path = Path.Combine(SaveFolder(), clean + SaveExtension);
        string tickLine = $"{SavedTickKey}={tick.ToString(CultureInfo.InvariantCulture)}";
        string? seedLine = _logSettings.Find(line => line.StartsWith("seed=", StringComparison.Ordinal));
        if (copy && File.Exists(path) && SameMatchAndTick(path, seedLine, tickLine))
        {
            return path;
        }

        try
        {
            using var writer = new StreamWriter(path, false);
            writer.WriteLine(RecordingMagic);
            foreach (string line in _logSettings)
            {
                if (!line.StartsWith("date=", StringComparison.Ordinal))
                {
                    writer.WriteLine(line);
                }
            }

            writer.WriteLine("date=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            writer.WriteLine(tickLine);
            writer.WriteLine(RecordingOrders);
            foreach (string line in _orderLog)
            {
                if (OrderTickOf(line) < tick)
                {
                    writer.WriteLine(line);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem = $"The game could not be saved: {error.Message}";
            return null;
        }

        return path;
    }

    /// <summary>True when a saved game file holds the same map number and saved tick.</summary>
    private static bool SameMatchAndTick(string path, string? seedLine, string tickLine)
    {
        bool seed = seedLine is null;
        bool tick = false;
        try
        {
            foreach (string line in File.ReadLines(path))
            {
                if (line == RecordingOrders)
                {
                    break;
                }

                seed |= line == seedLine;
                tick |= line == tickLine;
            }
        }
        catch (IOException)
        {
            return false;
        }

        return seed && tick;
    }

    /// <summary>
    /// For automated checks: how many orders of the match's log were given before a tick, and a
    /// hash of them, so that two computers can show they would save the same game.
    /// </summary>
    public string OrderLogDigest(int beforeTick)
    {
        if (_orderLog is null)
        {
            return "no order log";
        }

        ulong hash = 14695981039346656037UL;
        int count = 0;
        foreach (string line in _orderLog)
        {
            if (OrderTickOf(line) >= beforeTick)
            {
                continue;
            }

            count++;
            foreach (char c in line)
            {
                hash = (hash ^ c) * 1099511628211UL;
            }

            hash = (hash ^ '\n') * 1099511628211UL;
        }

        return $"{count} orders, hash {hash:X16}";
    }

    /// <summary>The tick an order line of the log was given on (its first number).</summary>
    private static int OrderTickOf(string line)
    {
        int space = line.IndexOf(' ', StringComparison.Ordinal);
        return space > 0 && int.TryParse(line.AsSpan(0, space), NumberStyles.Integer, CultureInfo.InvariantCulture, out int at) ? at : int.MaxValue;
    }

    /// <summary>A save name with the characters a file name cannot hold taken out.</summary>
    public static string CleanSaveName(string name)
    {
        var clean = new System.Text.StringBuilder();
        foreach (char c in name.Trim())
        {
            if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0 && c is not ('/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
            {
                clean.Append(c);
            }
        }

        return clean.ToString().Trim();
    }

    /// <summary>
    /// How many ticks to run this frame: a loading game runs a batch toward the tick it was
    /// saved on; otherwise none extra (the clock decides).
    /// </summary>
    private int CatchUpTicks() => CatchingUp && _world is not null ? Math.Min(CatchUpTicksPerFrame, _resumeAt - _world.Tick) : 0;

    /// <summary>A loaded game that has reached the tick it was saved on hands over to the player.</summary>
    private void FinishCatchingUp()
    {
        if (_world is null || _resumeAt <= 0 || _world.Tick < _resumeAt)
        {
            return;
        }

        _resumeAt = 0;
        _replay = null;
        _replayNext = 0;
        _tickAccumulator = 0;
        _savedNote = "Saved game loaded.";
        _savedNoteSeconds = 3;
        GD.Print($"Saved game: caught up at tick {_world.Tick}, checksum {_world.ComputeChecksum():X16}{(Lockstep is null ? string.Empty : "; the network match goes on together")}.");
    }

    /// <summary>Shows a short note at the top of the map, as saving does ("Game saved as ...").</summary>
    public void ShowSavedNote(string text, double seconds = 3)
    {
        _savedNote = text;
        _savedNoteSeconds = seconds;
    }

    /// <summary>The running match's world, to tell one match from the next; null between matches.</summary>
    public object? CurrentMatch => _world;

    /// <summary>The note to show at the top of the map for saving and loading; null for none.</summary>
    private string? SavedGameNote(double delta)
    {
        if (CatchingUp && _world is not null)
        {
            return $"Loading the saved game... {_world.Tick * 100 / Math.Max(1, _resumeAt)}%";
        }

        _savedNoteSeconds = Math.Max(0, _savedNoteSeconds - delta);
        return _savedNoteSeconds > 0 ? _savedNote : null;
    }
}
