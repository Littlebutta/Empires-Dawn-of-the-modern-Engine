using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Recorded games: every order of a match on this computer is written to a file with the tick
/// it was given on; played back, the same orders on the same map give the same match.
/// </summary>
public partial class TerrainView
{
    /// <summary>File ending of recorded games.</summary>
    public const string RecordingExtension = ".oedrec";

    /// <summary>First line of a recorded game.</summary>
    public const string RecordingMagic = "OpenEDMW recorded game 1";

    /// <summary>The line between the match settings and the orders.</summary>
    public const string RecordingOrders = "orders";

    /// <summary>
    /// The first word of the last line of a recording, before the tick the recorded match was
    /// left on: the playback ends there.
    /// </summary>
    public const string RecordingEnded = "ended";

    private StreamWriter? _recorder;
    private List<(int At, PlayerCommand Command)>? _replay;
    private int _replayNext;

    /// <summary>Where the next match is recorded; null for none.</summary>
    public string? RecordTo { get; set; }

    /// <summary>True while a recorded game plays: nobody gives orders and the computers do not think.</summary>
    public bool Replaying => _replay is not null;

    /// <summary>The folder of recorded games, made when missing.</summary>
    public static string RecordingFolder()
    {
        string folder = ProjectSettings.GlobalizePath("user://recordings");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A new file name for a recording, from the date and time.</summary>
    public static string NewRecordingPath() =>
        Path.Combine(RecordingFolder(), "Match " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + RecordingExtension);

    /// <summary>
    /// Starts writing <see cref="RecordTo"/> with the match settings; call just before the match
    /// starts, so that the opening orders are in it too.
    /// </summary>
    public void BeginRecording(IEnumerable<string> settings)
    {
        EndRecording();
        if (RecordTo is null)
        {
            return;
        }

        try
        {
            _recorder = new StreamWriter(CreateRecordingFile()) { AutoFlush = true };
            _recorder.WriteLine(RecordingMagic);
            foreach (string line in settings)
            {
                _recorder.WriteLine(line);
            }

            _recorder.WriteLine(RecordingOrders);
        }
        catch (IOException error)
        {
            GD.PrintErr($"Recording: cannot write {RecordTo}: {error.Message}");
            _recorder = null;
        }
    }

    /// <summary>
    /// Makes the file of <see cref="RecordTo"/>, never over another recording: two matches
    /// started in the same second (two copies of the game on one computer) get "Match ... (2)".
    /// </summary>
    private FileStream CreateRecordingFile()
    {
        string path = RecordTo!;
        for (int copy = 2; ; copy++)
        {
            try
            {
                var file = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.Read);
                RecordTo = path;
                return file;
            }
            catch (IOException) when (File.Exists(path) && copy < 100)
            {
                path = Path.Combine(Path.GetDirectoryName(RecordTo!) ?? string.Empty, $"{Path.GetFileNameWithoutExtension(RecordTo!)} ({copy}){Path.GetExtension(RecordTo!)}");
            }
        }
    }

    /// <summary>Closes the recording, if one is being written, with the tick the match is left on.</summary>
    public void EndRecording()
    {
        if (_recorder is not null && _world is not null)
        {
            try
            {
                _recorder.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{RecordingEnded} {_world.Tick}"));
            }
            catch (IOException error)
            {
                GD.PrintErr($"Recording: cannot finish {RecordTo}: {error.Message}");
            }
        }

        _recorder?.Dispose();
        _recorder = null;
    }

    /// <summary>
    /// Plays the orders of a recorded game in the next match instead of letting anyone give
    /// orders; null ends that. A playback ends at <paramref name="endTick"/>, where the recorded
    /// match was left.
    /// </summary>
    public void PlayRecording(List<(int At, PlayerCommand Command)>? orders, int resumeAt = 0, int endTick = int.MaxValue)
    {
        _replay = orders;
        _replayNext = 0;
        _resumeAt = orders is null ? 0 : resumeAt;
        _playbackEnd = endTick;
        _playbackComplete = false;
        PlaybackAsking = false;
    }

    /// <summary>Notes an order in the recording and in the match's own log (for saving), with the tick it was given on.</summary>
    private void RecordOrder(PlayerCommand command)
    {
        if (_world is null || (_recorder is null && _orderLog is null))
        {
            return;
        }

        string line = OrderLine(_world.Tick, command);
        _recorder?.WriteLine(line);
        _orderLog?.Add(line);
    }

    /// <summary>One order as a line of a recording: the tick it was given on, then the order.</summary>
    public static string OrderLine(int at, PlayerCommand command)
    {
        var line = new System.Text.StringBuilder();
        line.Append(at.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(command.ExecuteTick.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(command.PlayerId.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(((int)command.Type).ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(command.UnitIds.Count == 0 ? "-" : string.Join(';', command.UnitIds)).Append(' ')
            .Append(command.Target.X.Raw.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(command.Target.Y.Raw.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(command.TargetUnitId.ToString(CultureInfo.InvariantCulture));
        return line.ToString();
    }

    /// <summary>Reads one order line of a recording; false for a line that is not one.</summary>
    public static bool TryReadOrder(string line, out int at, out PlayerCommand command)
    {
        at = 0;
        command = null!;
        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 8)
        {
            return false;
        }

        var units = new List<int>();
        if (parts[4] != "-")
        {
            foreach (string unit in parts[4].Split(';'))
            {
                if (!int.TryParse(unit, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                {
                    return false;
                }

                units.Add(id);
            }
        }

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out at)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tick)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int player)
            || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type)
            || !long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out long x)
            || !long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out long y)
            || !int.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out int target))
        {
            return false;
        }

        command = new PlayerCommand(tick, player, (CommandType)type, units, new FixVector2(Fix64.FromRaw(x), Fix64.FromRaw(y)), target);
        return true;
    }

    /// <summary>Hands the simulation the recorded orders given before the coming tick.</summary>
    private void FeedRecordedOrders()
    {
        if (_replay is null || _world is null)
        {
            return;
        }

        while (_replayNext < _replay.Count && _replay[_replayNext].At <= _world.Tick)
        {
            _world.Enqueue(_replay[_replayNext].Command);
            _replayNext++;
        }

        CheckPlaybackEnd();
    }
}
