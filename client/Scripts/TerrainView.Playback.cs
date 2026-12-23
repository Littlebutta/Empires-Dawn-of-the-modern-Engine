using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>One of the controls of a recorded game's playback, as the game form ("Scott Main Game Form") lays them out.</summary>
public enum PlaybackControl
{
    /// <summary>"SRM Toggle Recorded Game Controls Button" at the top right: opens and closes the panel.</summary>
    Toggle,

    /// <summary>"SRM Restart Recorded Game Button" ("Restart or Quit").</summary>
    Restart,

    /// <summary>"SRM Pause Recorded Game Button".</summary>
    Pause,

    /// <summary>"SRM Slow Play Recorded Game Button".</summary>
    Slow,

    /// <summary>"SRM Play Recorded Game Button".</summary>
    Play,

    /// <summary>"SRM Fast Play Recorded Game Button".</summary>
    Fast,

    /// <summary>"SRM Show Recorded Game FOW Checkbox" ("Show FOW").</summary>
    Fog,

    /// <summary>"SRM Loop Recorded Game Checkbox" ("Demo Loop").</summary>
    Loop,

    /// <summary>"SRM Select Recorded Game Player Combobox": whose eyes the playback is seen through.</summary>
    Player,
}

/// <summary>
/// How the person has set the playback of a recorded game. Empires_DMW.exe keeps these when the
/// playback starts over ("Restart", 0x5140b6, or the end of it, 0x512b64, copy them into globals
/// that the start of the match, 0x513728, puts back); a recording picked from the list starts
/// with the program's defaults (0x69a8ae): normal speed, the first player, fog shown, no loop,
/// the panel closed.
/// </summary>
public sealed class PlaybackSettings
{
    /// <summary>The slow playback speed (Empires_DMW.exe 0x5c649f: 25 percent).</summary>
    public const int SlowSpeed = 0;

    /// <summary>The normal playback speed (100 percent).</summary>
    public const int NormalSpeed = 1;

    /// <summary>The fast playback speed (200 percent).</summary>
    public const int FastSpeed = 2;

    /// <summary><see cref="SlowSpeed"/>, <see cref="NormalSpeed"/> or <see cref="FastSpeed"/>.</summary>
    public int Speed { get; set; } = NormalSpeed;

    /// <summary>True while the playback is paused (0x69ad..: Pause stops it; a speed button starts it again).</summary>
    public bool Paused { get; set; }

    /// <summary>"Show FOW": the watched player's fog of war is drawn.</summary>
    public bool ShowFog { get; set; } = true;

    /// <summary>"Demo Loop": at its end the playback starts again by itself.</summary>
    public bool Loop { get; set; }

    /// <summary>True while the panel of controls is open.</summary>
    public bool ControlsShown { get; set; }

    /// <summary>The player watched; 0 for the one who recorded the game.</summary>
    public int Player { get; set; }

    /// <summary>How fast the playback runs against the match's own speed.</summary>
    public double Rate => Speed switch
    {
        SlowSpeed => 0.25,
        FastSpeed => 2.0,
        _ => 1.0,
    };
}

/// <summary>What the in-game bar shows of a playback: the settings and the players one can watch.</summary>
public sealed record HudPlayback(PlaybackSettings Settings, int Watched, IReadOnlyList<(int Player, string Name, Color Color)> Players);

/// <summary>
/// Playing back a recorded game with the original's controls: pause, three speeds (a quarter,
/// normal, double), start again or quit, the fog on or off, start again by itself at the end, and
/// whose eyes to see the match through. The original refuses to switch to a computer player
/// ("Switching to a Computer Player is not supported.", 0x69b249) because its computers think
/// again during a playback; here their recorded orders are played like everyone's, so every
/// player can be watched.
/// </summary>
public partial class TerrainView
{
    private int _playbackEnd = int.MaxValue;
    private bool _playbackComplete;

    /// <summary>The settings of the playback; they last from one playback of a recording to the next.</summary>
    public PlaybackSettings Playback { get; set; } = new();

    /// <summary>True while the person answers a question about the playback: it waits meanwhile.</summary>
    public bool PlaybackAsking { get; set; }

    /// <summary>True while a recorded game plays back (not a saved game catching up to where it was saved).</summary>
    public bool PlayingBack => _replay is not null && _resumeAt <= 0;

    /// <summary>Raised once the playback has reached the end of the recording.</summary>
    public event Action? PlaybackComplete;

    /// <summary>Raised when "Restart or Quit" was pressed.</summary>
    public event Action? PlaybackRestartPressed;

    /// <summary>The tick the playback ends on: where the recorded match was left.</summary>
    public int PlaybackEnd => _playbackEnd;

    /// <summary>How fast the clock runs for the playback; 1 outside one.</summary>
    private double PlaybackRate => PlayingBack ? Playback.Rate : 1.0;

    /// <summary>True while the playback waits: paused, at its end, or asking.</summary>
    private bool PlaybackHeld => PlayingBack && (Playback.Paused || _playbackComplete || PlaybackAsking);

    /// <summary>After the recorded orders of a tick: notes the end of the recording.</summary>
    private void CheckPlaybackEnd()
    {
        if (!PlayingBack || _playbackComplete || _world is null || _world.Tick < _playbackEnd)
        {
            return;
        }

        _playbackComplete = true;
        GD.Print($"Playback: the recording ends at tick {_playbackEnd} ({ClockText()}).");
        PlaybackComplete?.Invoke();
    }

    /// <summary>At the start of a playback: the settings put back (the watched player and the fog).</summary>
    private void StartPlaybackView()
    {
        _playbackComplete = false;
        if (!PlayingBack || _world is null)
        {
            return;
        }

        if (Playback.Player > SimWorld.NeutralPlayer && Playback.Player != _humanPlayer)
        {
            WatchPlayer(Playback.Player);
        }
    }

    private HudPlayback? _hudPlayback;
    private IReadOnlyDictionary<int, Nation>? _hudPlaybackNations;

    /// <inheritdoc />
    public HudPlayback? HudPlayback
    {
        get
        {
            if (!PlayingBack || _world is null)
            {
                return null;
            }

            // The list is made again only when the watched player or a nation changed (the bar asks every frame).
            if (_hudPlayback is null || _hudPlayback.Watched != _humanPlayer || !ReferenceEquals(_hudPlaybackNations, PlayerNations)
                || !ReferenceEquals(_hudPlayback.Settings, Playback))
            {
                var players = new List<(int, string, Color)>();
                for (int player = 1; player < _objects.Players.Count; player++)
                {
                    string name = PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? nation)
                        ? $"{NameOfPlayer(player)} ({nation.Name})"
                        : NameOfPlayer(player);
                    players.Add((player, name, ColourOfPlayer(player)));
                }

                _hudPlaybackNations = PlayerNations;
                _hudPlayback = new HudPlayback(Playback, _humanPlayer, players);
            }

            return _hudPlayback;
        }
    }

    /// <inheritdoc />
    public void HudPlaybackPress(PlaybackControl control, int value)
    {
        if (!PlayingBack)
        {
            return;
        }

        PlaybackSettings settings = Playback;
        switch (control)
        {
            case PlaybackControl.Toggle:
                settings.ControlsShown = !settings.ControlsShown;
                break;
            case PlaybackControl.Restart:
                PlaybackRestartPressed?.Invoke();
                break;
            case PlaybackControl.Pause:
                // Pause again goes on at the speed chosen before (0x69ad4f).
                settings.Paused = !settings.Paused;
                break;
            case PlaybackControl.Slow:
            case PlaybackControl.Play:
            case PlaybackControl.Fast:
                settings.Paused = false;
                settings.Speed = control == PlaybackControl.Slow ? PlaybackSettings.SlowSpeed
                    : control == PlaybackControl.Fast ? PlaybackSettings.FastSpeed
                    : PlaybackSettings.NormalSpeed;
                break;
            case PlaybackControl.Fog:
                settings.ShowFog = !settings.ShowFog;
                _fogVersionShown = -1;
                _hudFogDrawnAt = 0;
                break;
            case PlaybackControl.Loop:
                settings.Loop = !settings.Loop;
                break;
            case PlaybackControl.Player:
                settings.Player = value;
                WatchPlayer(value);
                break;
        }
    }

    /// <summary>
    /// Sees the playback through another player's eyes: their fog, stock, buttons, nation art and
    /// music, as if they were the player here.
    /// </summary>
    private void WatchPlayer(int player)
    {
        if (_world is null || player <= SimWorld.NeutralPlayer || player >= _objects.Players.Count || player == _humanPlayer)
        {
            return;
        }

        _humanPlayer = player;
        _selected.Clear();
        _followUnit = -1;
        _fogVersionShown = -1;
        _hudFogVersion = int.MinValue;
        _hudFogDrawnAt = 0;

        // Another player's buildings show where that player has explored; how they looked when
        // last seen is not known, so they show as they stand.
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            PlayUnit unit = _playUnits[id];
            if (unit.Building && _world.IsAlive(id))
            {
                Vector2 at = unit.Current;
                unit.Spotted = _world.GetOwner(id) == player || _world.IsTileExplored(player, (int)MathF.Floor(at.X), (int)MathF.Floor(at.Y));
            }
        }

        // The end of the match as this player saw it: their picture or none yet.
        _endShownAt = 0;
        _endText = string.Empty;
        _endOverlay?.Clear();

        if (PlayerNations is not null && PlayerNations.TryGetValue(player, out Nation? nation))
        {
            _humanNation = nation;
            NationChanged?.Invoke(nation);
        }

        _shownEpoch = _world.GetEpoch(player);
        EpochChanged?.Invoke(_shownEpoch);

        // The camera goes to the player's first building (the town centre they started with), or a unit of theirs.
        int home = -1;
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == player)
            {
                if (_playUnits[id].Building)
                {
                    home = id;
                    break;
                }

                home = home < 0 ? id : home;
            }
        }

        if (home >= 0)
        {
            HudLookAt(_playUnits[home].Current);
        }

        GD.Print($"Playback: watching player {player} ({NameOfPlayer(player)}).");
    }
}
