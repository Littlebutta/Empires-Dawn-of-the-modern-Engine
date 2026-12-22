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
        if (earlier is not null)
        {
            foreach ((int at, PlayerCommand command) in earlier)
            {
                _orderLog.Add(OrderLine(at, command));
            }
        }
    }

    /// <summary>Forgets the order log: network matches and recorded games cannot be saved.</summary>
    public void EndOrderLog()
    {
        _orderLog = null;
        _logSettings = null;
    }

    /// <summary>The running match's checksum, for automated checks.</summary>
    public ulong MatchChecksum => _world?.ComputeChecksum() ?? 0UL;

    /// <summary>True while a loaded game runs through its orders up to where it was saved.</summary>
    public bool CatchingUp => _world is not null && _resumeAt > 0 && _world.Tick < _resumeAt;

    /// <summary>True when the running match can be saved now.</summary>
    public bool CanSave => _world is not null && _orderLog is not null && _logSettings is not null && !Replaying && Lockstep is null;

    /// <summary>
    /// Saves the running match under a name in the saved games folder (a save of the same name is
    /// replaced). Returns the file written, or null with the reason in <paramref name="problem"/>.
    /// </summary>
    public string? SaveGame(string name, out string problem)
    {
        problem = string.Empty;
        if (!CanSave || _world is null || _orderLog is null || _logSettings is null)
        {
            problem = "This game cannot be saved.";
            return null;
        }

        string clean = CleanSaveName(name);
        if (clean.Length == 0)
        {
            problem = "Type a name for the saved game first.";
            return null;
        }

        string path = Path.Combine(SaveFolder(), clean + SaveExtension);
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
            writer.WriteLine($"{SavedTickKey}={_world.Tick.ToString(CultureInfo.InvariantCulture)}");
            writer.WriteLine(RecordingOrders);
            foreach (string line in _orderLog)
            {
                writer.WriteLine(line);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem = $"The game could not be saved: {error.Message}";
            return null;
        }

        _savedNote = $"Game saved as \"{clean}\".";
        _savedNoteSeconds = 3;
        return path;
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
