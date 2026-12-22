using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The herald's "We are under attack!" from the original (dbsounds "Under Attack (ENG)" and the
/// like, <c>sounds\E_CivUnderAttack.wav</c>), and its "Our ally is under attack!", when the
/// player's or an ally's units or buildings are hurt. Each is heard at most once a minute (the
/// table's own number for these sounds is 60 or 78, read here as its pause in seconds), and the
/// place shows on the minimap.
/// </summary>
public partial class TerrainView
{
    /// <summary>Least time between two alarms of the same kind.</summary>
    private const int AlarmPauseTicks = 60 * SimWorld.TicksPerSecond;

    /// <summary>How often hurt units are looked for.</summary>
    private const int AlarmCheckTicks = SimWorld.TicksPerSecond / 2;

    /// <summary>How long a place under attack stays marked on the minimap, in seconds.</summary>
    private const float AlarmPingSeconds = 4f;

    private readonly Dictionary<int, int> _alarmHitPoints = new();
    private readonly List<(Vector2 Tile, int Tick)> _alarmPings = new();
    private int _lastOwnAlarm = int.MinValue / 2;
    private int _lastAllyAlarm = int.MinValue / 2;
    private int _lastAlarmCheck = -1;

    /// <summary>How many alarms were raised this match (own, ally), for the automated checks.</summary>
    private (int Own, int Ally) _alarmsRaised;

    /// <summary>Forgets the last match's alarms.</summary>
    private void ResetAlarms()
    {
        _alarmHitPoints.Clear();
        _alarmPings.Clear();
        _lastOwnAlarm = int.MinValue / 2;
        _lastAllyAlarm = int.MinValue / 2;
        _lastAlarmCheck = -1;
        _alarmsRaised = (0, 0);
    }

    /// <summary>Raises the alarm when the player's (or an ally's) units lose hit points.</summary>
    private void WatchAttacks()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return;
        }

        if (_lastAlarmCheck > _world.Tick)
        {
            // A new match.
            ResetAlarms();
        }

        if (_lastAlarmCheck >= 0 && _world.Tick - _lastAlarmCheck < AlarmCheckTicks)
        {
            return;
        }

        bool first = _lastAlarmCheck < 0;
        _lastAlarmCheck = _world.Tick;
        int ownHurt = -1;
        int allyHurt = -1;
        for (int unit = 0; unit < _world.UnitCount; unit++)
        {
            if (!_world.IsAlive(unit))
            {
                _alarmHitPoints.Remove(unit);
                continue;
            }

            int owner = _world.GetOwner(unit);
            bool own = owner == _humanPlayer;
            if (!own && (owner < 0 || !_world.AreAllies(owner, _humanPlayer)))
            {
                continue;
            }

            int hitPoints = _world.GetHitPoints(unit);
            if (_alarmHitPoints.TryGetValue(unit, out int before) && hitPoints < before && !first)
            {
                if (own)
                {
                    ownHurt = ownHurt < 0 ? unit : ownHurt;
                }
                else
                {
                    allyHurt = allyHurt < 0 ? unit : allyHurt;
                }
            }

            _alarmHitPoints[unit] = hitPoints;
        }

        if (ownHurt >= 0 && _world.Tick - _lastOwnAlarm >= AlarmPauseTicks)
        {
            _lastOwnAlarm = _world.Tick;
            RaiseAlarm(ownHurt, "civunderattack", "You are under attack!");
            _alarmsRaised.Own++;
        }
        else if (allyHurt >= 0 && _world.Tick - _lastAllyAlarm >= AlarmPauseTicks && _world.Tick - _lastOwnAlarm >= AlarmCheckTicks * 4)
        {
            _lastAllyAlarm = _world.Tick;
            RaiseAlarm(allyHurt, "civallyunderattack", "Your ally is under attack!");
            _alarmsRaised.Ally++;
        }
    }

    private void RaiseAlarm(int unit, string wave, string text)
    {
        Vector2 at = ToVector(_world!.GetPosition(unit));
        _alarmPings.Add((at, _world.Tick));
        NoteEvent(at);
        Sounds?.PlayWave(HeraldPrefix(_humanNation) + "_" + wave + ".wav");
        Announced?.Invoke(text);
    }

    /// <summary>The herald's file prefix for a nation (E English, FR Franks, B United Kingdom, US...).</summary>
    private static string HeraldPrefix(Nation? nation) => nation?.Name switch
    {
        "Franks" => "fr",
        "China" => "c",
        "Korea" => "k",
        "United Kingdom" => "b",
        "United States" => "us",
        "France" => "f",
        "Germany" => "g",
        "Russia" => "r",
        _ => "e",
    };

    /// <summary>Adds the places under attack to the minimap's flares, in red.</summary>
    private void AddAlarmPings(List<(Vector2 Tile, Color Color, float Age)> into)
    {
        if (_world is null)
        {
            return;
        }

        _alarmPings.RemoveAll(ping => (_world.Tick - ping.Tick) / (float)SimWorld.TicksPerSecond > AlarmPingSeconds || ping.Tick > _world.Tick);
        foreach ((Vector2 tile, int tick) in _alarmPings)
        {
            into.Add((tile, new Color(1f, 0.15f, 0.1f), (_world.Tick - tick) / (float)SimWorld.TicksPerSecond));
        }
    }

    /// <summary>The alarms raised so far this match, as a line for the automated checks.</summary>
    public string AlarmSummary() => $"Alarms: {_alarmsRaised.Own} under attack, {_alarmsRaised.Ally} ally under attack";
}
