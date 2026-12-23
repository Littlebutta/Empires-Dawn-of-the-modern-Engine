using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using OpenEDMW.Net;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The original's out-of-synch log. When the games of a network match drift apart, the original
/// shows "The game is out-of-synch.  Log has been written.  Your checksum is %u." (string 31712)
/// in white for twice a message's usual time, plays OutOfSynch.wav and writes each player's
/// state to a log (Empires_DMW.exe 0x5b21b0). Here every computer that hears of the drift writes
/// a log: the tick the games were compared at, the checksums, which parts of the game differ (as
/// the host compared them), the hash of each part and of each unit at that tick, the game as it
/// stands now and the match settings, with a recording of the match so far beside it, so that a
/// drift can be traced. The message and the sound are for the computers whose own game differs
/// (everyone's, when nobody can tell whose is wrong).
/// </summary>
public partial class TerrainView
{
    /// <summary>Raised with a line for the match chat that the original shows in white for twice a message's usual time.</summary>
    public event Action<string>? Alerted;

    /// <summary>The last out-of-synch log written here, for automated checks.</summary>
    public string? LastDriftLog { get; private set; }

    /// <summary>What the lobby compared before the match (version, code and game files), for the log.</summary>
    public string NetworkBuildLabel { get; set; } = string.Empty;

    /// <summary>
    /// For tracing a drift (<c>--drift-log-at=TICK</c>, with <c>--replay=</c> and the recording
    /// written beside a log): when the match reaches the tick, writes the same log from this
    /// computer's game alone, to compare with the logs the computers of the match wrote. 0 for never.
    /// </summary>
    public int DriftLogTick { get; set; }

    /// <summary>The folder of out-of-synch logs, made when missing.</summary>
    public static string DriftLogFolder()
    {
        string folder = ProjectSettings.GlobalizePath("user://out-of-synch");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private void OnDrifted(DriftReport report)
    {
        string? path = WriteDriftLog(report, fromRecording: false);
        GD.PushWarning($"Network match: the games drifted apart at tick {report.Tick}; this computer's checksum {report.OwnChecksum}, agreed {report.AgreedChecksum}; "
            + $"differing: {DifferingText(report)}; log {path ?? "not written"}.");
        if (!report.OwnDiffers)
        {
            // Those who stay in the match hear who was removed ("Player '%s' is out-of-synch ...").
            return;
        }

        string text = GameText(31712, "The game is out-of-synch.  Log has been written.  Your checksum is %u.")
            .Replace("%u", report.OwnChecksum.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Alerted?.Invoke(text);

        // The original asks for "OutOfSynch.wav"; the game's files hold it as outofsync.wav.
        Sounds?.PlayWave("outofsync.wav");
    }

    /// <summary>Writes the log of <see cref="DriftLogTick"/> when the match has got there.</summary>
    private void WriteDriftLogWhenReached()
    {
        if (DriftLogTick <= 0 || _world is null || _world.Tick != DriftLogTick)
        {
            return;
        }

        var parts = new ulong[SimWorld.ChecksumPartNames.Count];
        var units = new ulong[_world.UnitCount];
        ulong sum = _world.ComputeChecksum(parts, units);
        var report = new DriftReport(_world.Tick / LockstepSession.TicksPerTurn, false, true, sum, parts, units, sum, parts, Array.Empty<DriftedGame>());
        string? path = WriteDriftLog(report, fromRecording: Replaying);
        GD.Print($"Drift log at tick {_world.Tick}: checksum {sum} ({sum:X16}), {path ?? "not written"}");
    }

    /// <summary>Who differs in which parts, in a line.</summary>
    private string DifferingText(DriftReport report)
    {
        var games = new List<string>();
        foreach (DriftedGame game in report.Differing)
        {
            var parts = new List<string>();
            foreach (int part in game.Parts)
            {
                parts.Add(DriftReport.PartName(part));
            }

            games.Add($"{PlayerLabel(game.Player)} in {(parts.Count > 0 ? string.Join(", ", parts) : "no part")}");
        }

        return games.Count > 0 ? string.Join("; ", games) : "none";
    }

    private string PlayerLabel(int player) => player > SimWorld.NeutralPlayer ? $"player {player} ({PlainNameOfPlayer(player)})" : "a computer watching";

    /// <summary>Writes an out-of-synch log and a recording of the match so far beside it; the log's path, or null when it could not be written.</summary>
    private string? WriteDriftLog(DriftReport report, bool fromRecording)
    {
        if (_world is null)
        {
            return null;
        }

        try
        {
            string folder = DriftLogFolder();
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            string who = fromRecording ? "recording" : _humanPlayer > SimWorld.NeutralPlayer ? $"player {_humanPlayer}" : "watching";
            string name = $"Out of synch {stamp} tick {report.Tick} {who}";
            for (int copy = 2; File.Exists(Path.Combine(folder, name + ".txt")) && copy < 100; copy++)
            {
                name = $"Out of synch {stamp} tick {report.Tick} {who} ({copy})";
            }

            string path = Path.Combine(folder, name + ".txt");
            string? recording = fromRecording ? null : WriteDriftRecording(Path.Combine(folder, name + RecordingExtension));
            File.WriteAllText(path, DriftLogText(report, recording, fromRecording));
            LastDriftLog = path;
            return path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"Out-of-synch log: cannot write it: {error.Message}");
            return null;
        }
    }

    /// <summary>The match so far as a recorded game (settings and every order), to play it again on one computer; null when there are no orders kept.</summary>
    private string? WriteDriftRecording(string path)
    {
        if (_world is null || _orderLog is null || _logSettings is null)
        {
            return null;
        }

        using var writer = new StreamWriter(path, false);
        writer.WriteLine(RecordingMagic);
        foreach (string line in _logSettings)
        {
            writer.WriteLine(line);
        }

        writer.WriteLine(RecordingOrders);
        foreach (string line in _orderLog)
        {
            writer.WriteLine(line);
        }

        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{RecordingEnded} {_world.Tick}"));
        return path;
    }

    private string DriftLogText(DriftReport report, string? recording, bool fromRecording)
    {
        SimWorld world = _world!;
        var text = new StringBuilder();
        CultureInfo invariant = CultureInfo.InvariantCulture;
        text.AppendLine("OpenEDMW out-of-synch log");
        text.AppendLine(invariant, $"Written {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", invariant)} (this computer's clock).");
        if (NetworkBuildLabel.Length > 0)
        {
            text.AppendLine(invariant, $"Build: {NetworkBuildLabel}.");
        }

        if (fromRecording)
        {
            text.AppendLine("Written from a recorded game played on this computer alone, to compare with the logs of the match's computers.");
        }
        else
        {
            text.AppendLine(invariant, $"This computer: {PlayerLabel(_humanPlayer)}{(Lockstep?.IsHost == true ? ", the host" : string.Empty)}.");
        }

        text.AppendLine();
        text.AppendLine(invariant, $"The games were compared at tick {report.Tick} ({report.Tick / (double)SimWorld.TicksPerSecond:0.0} s into the match).");
        if (report.NobodyCanTell)
        {
            text.AppendLine("Nobody can tell whose game is wrong (two computers, or as many on each side): the games are compared with the host's.");
        }

        text.AppendLine(report.OwnKnown
            ? string.Create(invariant, $"This computer's checksum: {report.OwnChecksum} ({report.OwnChecksum:X16}).")
            : "This computer no longer held its own game of that tick.");
        text.AppendLine(invariant, $"The checksum the others are compared with: {report.AgreedChecksum} ({report.AgreedChecksum:X16}).");
        text.AppendLine(invariant, $"Games that differ: {DifferingText(report)}.");

        text.AppendLine();
        text.AppendLine(invariant, $"Parts of the game at tick {report.Tick}: this computer's hash, the compared game's hash.");
        for (int part = 0; part < SimWorld.ChecksumPartNames.Count; part++)
        {
            string own = part < report.OwnParts.Count ? report.OwnParts[part].ToString("X16", invariant) : "-";
            string agreed = part < report.AgreedParts.Count ? report.AgreedParts[part].ToString("X16", invariant) : "-";
            string differs = part < report.OwnParts.Count && part < report.AgreedParts.Count && report.OwnParts[part] != report.AgreedParts[part] ? "  differs" : string.Empty;
            text.AppendLine(invariant, $"  {SimWorld.ChecksumPartNames[part],-40} {own}  {agreed}{differs}");
        }

        text.AppendLine();
        text.AppendLine(invariant, $"Each unit's hash at tick {report.Tick} (its place, health, target, path, training and gathering), by unit number:");
        text.AppendLine("compare them with another computer's log to find the units whose games differ.");
        for (int unit = 0; unit < report.OwnUnits.Count; unit++)
        {
            text.AppendLine(invariant, $"  {unit,6} {report.OwnUnits[unit]:X16}");
        }

        text.AppendLine();
        text.AppendLine(invariant, $"The game now, at tick {world.Tick} (another computer's log may be at another tick):");
        for (int player = 1; player <= world.PlayerCount; player++)
        {
            text.Append(invariant, $"  {PlayerLabel(player)}: age {world.GetEpoch(player)}");
            foreach (ResourceKind kind in Enum.GetValues<ResourceKind>())
            {
                text.Append(invariant, $", {kind.ToString().ToLowerInvariant()} {world.GetStockpile(player, kind)}");
            }

            text.AppendLine(invariant, $", population {world.GetPopulation(player)}{(world.IsDefeated(player) ? ", defeated" : string.Empty)}");
        }

        text.AppendLine();
        text.AppendLine("Units now (number, player, kind, place, health, target, carrying, gathering at):");
        int dead = 0;
        for (int unit = 0; unit < world.UnitCount; unit++)
        {
            if (!world.IsAlive(unit))
            {
                dead++;
                continue;
            }

            int type = world.GetTypeId(unit);
            string kind = _typeNames.TryGetValue(type, out string? known) ? $"{known} ({type})" : type.ToString(invariant);
            FixVector2 at = world.GetPosition(unit);
            text.Append(invariant, $"  {unit,6} p{world.GetOwner(unit)} {kind} at ({at.X.ToFloat():0.000}, {at.Y.ToFloat():0.000}) health {world.GetHitPoints(unit)}/{world.GetMaxHitPoints(unit)}");
            if (world.GetTarget(unit) >= 0)
            {
                text.Append(invariant, $" target {world.GetTarget(unit)}");
            }

            if (world.GetCarriedAmount(unit) > 0)
            {
                text.Append(invariant, $" carries {world.GetCarriedAmount(unit)} {world.GetCarriedKind(unit).ToString().ToLowerInvariant()}");
            }

            if (world.GetGatherNode(unit) >= 0)
            {
                text.Append(invariant, $" gathers at {world.GetGatherNode(unit)}");
            }

            text.AppendLine();
        }

        text.AppendLine(invariant, $"  ({dead} fallen units not listed)");
        if (_logSettings is not null)
        {
            text.AppendLine();
            text.AppendLine("Match settings:");
            foreach (string line in _logSettings)
            {
                text.AppendLine("  " + line);
            }
        }

        if (recording is not null)
        {
            text.AppendLine();
            text.AppendLine(invariant, $"The match so far, as a recorded game: {recording}");
            text.AppendLine(invariant, $"To write this log's tick from it on one computer: --replay=\"{recording}\" --drift-log-at={report.Tick}");
        }

        return text.ToString();
    }
}
