using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// Plays the installed game's music the way the game does: each piece is a DirectMusic script
/// that moves between three levels of intensity as the "Action" number (0 to 100) changes.
/// <para>
/// The pieces are played by the music host, a separate 32-bit program, because Windows only has
/// a 32-bit DirectMusic. Without the host (other systems, or it was not built) nothing plays.
/// All music data comes from the installed game; the instrument collection is copied out of the
/// game's archive into this user's cache folder because DirectMusic needs it as a file.
/// </para>
/// </summary>
public partial class MusicPlayer : Node
{
    private const double SecondsPerPiece = 330.0;
    private const double SecondsOfEnding = 18.0;
    private const double SecondsBetweenUpdates = 1.0;

    // Table order: general pieces first, then one per campaign.
    private static readonly string[] SkirmishPieces = { "Heroic.spt", "Music.spt", "Heroic2.spt", "Piece4.spt", "Piece5.spt", "Piece6.spt" };

    private readonly ConcurrentQueue<string> _answers = new();
    private readonly List<string> _pieces = new();
    private readonly Random _random = new();
    private Process? _host;
    private string _musicFolder = string.Empty;
    private string _currentPiece = string.Empty;
    private int _action;
    private int _sentAction = -1;
    private double _sinceUpdate;
    private double _pieceTime;
    private bool _ending;
    private bool _matchMusic;

    /// <summary>What the player is doing, for the status line; empty until something was tried.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>True while the music host is running.</summary>
    public bool IsRunning => _host is { HasExited: false };

    /// <summary>How much fighting is going on, 0 to 100. The music follows it.</summary>
    public int Action
    {
        get => _action;
        set => _action = Math.Clamp(value, 0, 100);
    }

    /// <summary>Starts the host for an installed game and begins a piece. Safe to call again after the game folder changes.</summary>
    public void Start(GameInstall install, GameFileSystem files)
    {
        Shutdown();
        _pieces.Clear();
        if (!OperatingSystem.IsWindows())
        {
            Status = "Music: needs Windows for now.";
            return;
        }

        string hostPath = Path.GetFullPath(Path.Combine(
            ProjectSettings.GlobalizePath("res://"), "..", "tools", "OpenEDMW.MusicHost", "bin", "OpenEDMW.MusicHost.exe"));
        if (!File.Exists(hostPath))
        {
            Status = "Music: the music host is not built (run-viewer.bat builds it).";
            return;
        }

        _musicFolder = Path.Combine(install.DataPath, "Music", "Song1", "High");
        foreach (string piece in SkirmishPieces)
        {
            if (File.Exists(Path.Combine(_musicFolder, piece)))
            {
                _pieces.Add(piece);
            }
        }

        if (_pieces.Count == 0)
        {
            Status = "Music: no music files in the game folder.";
            return;
        }

        string? instruments = PrepareInstruments(files);
        if (instruments is null)
        {
            Status = "Music: the instrument collection was not found in the game's archives.";
            return;
        }

        try
        {
            _host = Process.Start(new ProcessStartInfo(hostPath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
            });
        }
        catch (Exception problem) when (problem is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Status = $"Music: the music host did not start ({problem.Message}).";
            _host = null;
            return;
        }

        if (_host is null)
        {
            Status = "Music: the music host did not start.";
            return;
        }

        _host.OutputDataReceived += (_, line) =>
        {
            if (line.Data is not null)
            {
                _answers.Enqueue(line.Data);
            }
        };
        _host.BeginOutputReadLine();

        long window = DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        Send($"init {window.ToString(CultureInfo.InvariantCulture)}");
        Send($"dls {instruments}");
        string reverb = Path.Combine(_musicFolder, "Reverb.aud");
        if (File.Exists(reverb))
        {
            Send($"path {reverb}");
        }

        if (_matchMusic)
        {
            PlayNextPiece();
        }
    }

    /// <summary>
    /// True while a match is on screen. The adaptive pieces belong to matches; the menus play
    /// the theme song instead, so the pieces stop while this is false.
    /// </summary>
    public bool MatchMusic
    {
        get => _matchMusic;
        set
        {
            if (_matchMusic == value)
            {
                return;
            }

            _matchMusic = value;
            if (!IsRunning || _pieces.Count == 0)
            {
                return;
            }

            if (value)
            {
                PlayNextPiece();
            }
            else if (_currentPiece.Length > 0)
            {
                Send("call Stop");
                _currentPiece = string.Empty;
            }
        }
    }

    /// <summary>Stops the music and the host.</summary>
    public void Shutdown()
    {
        if (_host is null)
        {
            return;
        }

        try
        {
            if (!_host.HasExited)
            {
                Send("quit");
                if (!_host.WaitForExit(1500))
                {
                    _host.Kill();
                }
            }
        }
        catch (Exception problem) when (problem is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            GD.PrintErr($"Music host: {problem.Message}");
        }

        _host.Dispose();
        _host = null;
        _currentPiece = string.Empty;
    }

    public override void _Process(double delta)
    {
        // Presentation only: this passes the latest intensity on; the simulation is not run here.
        while (_answers.TryDequeue(out string? answer))
        {
            if (answer.StartsWith("error", StringComparison.Ordinal))
            {
                GD.PrintErr($"Music host: {answer}");
                Status = $"Music: {answer}";
            }
        }

        if (!IsRunning || _currentPiece.Length == 0)
        {
            return;
        }

        _pieceTime += delta;
        _sinceUpdate += delta;
        if (_ending)
        {
            if (_pieceTime >= SecondsOfEnding)
            {
                PlayNextPiece();
            }

            return;
        }

        if (_pieceTime >= SecondsPerPiece && _pieces.Count > 1)
        {
            // Let the piece play its own ending, then move on to another.
            Send("call PlayEnding");
            _ending = true;
            _pieceTime = 0;
            return;
        }

        if (_sinceUpdate >= SecondsBetweenUpdates && _sentAction != _action)
        {
            _sinceUpdate = 0;
            _sentAction = _action;
            Send($"set Action {_action.ToString(CultureInfo.InvariantCulture)}");
            Send("call ActionTransition");
        }
    }

    public override void _ExitTree() => Shutdown();

    private void PlayNextPiece()
    {
        string next = _pieces[_random.Next(_pieces.Count)];
        if (_pieces.Count > 1)
        {
            while (next == _currentPiece)
            {
                next = _pieces[_random.Next(_pieces.Count)];
            }
        }

        if (_currentPiece.Length > 0)
        {
            Send("call Stop");
        }

        _currentPiece = next;
        _ending = false;
        _pieceTime = 0;
        _sinceUpdate = 0;
        _sentAction = _action;
        Send($"load {Path.Combine(_musicFolder, next)}");
        Send($"set Action {_action.ToString(CultureInfo.InvariantCulture)}");
        Send("call Init");
        Status = $"Music: {Path.GetFileNameWithoutExtension(next)}.";
    }

    private void Send(string command)
    {
        try
        {
            _host?.StandardInput.WriteLine(command);
            _host?.StandardInput.Flush();
        }
        catch (Exception problem) when (problem is IOException or InvalidOperationException or ObjectDisposedException)
        {
            Status = "Music: the music host stopped.";
        }
    }

    /// <summary>
    /// Makes sure the instrument collection exists as a file in this user's cache folder and
    /// returns its path, or null when the game's archives do not have it.
    /// </summary>
    private static string? PrepareInstruments(GameFileSystem files)
    {
        if (!files.TryGetFile("High Quality Instruments.dls", out GameFile? source)
            && !files.TryGetFile("Low Quality Instruments.dls", out source))
        {
            return null;
        }

        string folder = Path.Combine(OS.GetUserDataDir(), "cache");
        string target = Path.Combine(folder, "Instruments.dls");
        try
        {
            if (File.Exists(target) && new FileInfo(target).Length == source.Length)
            {
                return target;
            }

            Directory.CreateDirectory(folder);
            using Stream input = files.Open(source);
            using FileStream output = File.Create(target);
            input.CopyTo(output);
            return target;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"Music: could not write {target}: {problem.Message}");
            return null;
        }
    }
}
