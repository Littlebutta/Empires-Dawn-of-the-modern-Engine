using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The original's "Persistent Tech UI": when someone employs a Classified Project or one of
/// most civilization powers, every player is told for ten seconds ("[Devin] has employed Night
/// Operations", string 7498, in the user's colour, the game form's "SRM Persistent Tech UI -
/// Notification Msg"), and a power that lasts shows the seconds it has left at the top left
/// ("Night Operations: 59", "SRM Persistent Tech UI - Countdown Timers"). Empires_DMW.exe:
/// 0x4954fc and its kin tell every player (0x5c848f) when the power's technology entry has
/// flag bit 7 (the table's +266); a countdown is added when the ability row's +208 is set and
/// runs for its duration; a notice lasts 10000 ms; both lists count down with the match's time
/// (0x5d6030) and the oldest is listed first (0x766bd8). A new NightFall ends the countdown of
/// the one before it (0x4db069). Nation powers used from a button are told by the entry the
/// game's table has for them.
/// </summary>
public partial class TerrainView
{
    /// <summary>How long a notice stays: the original's 10000 ms.</summary>
    private const int NoticeTicks = 10 * SimWorld.TicksPerSecond;

    /// <summary>The game's text codes in string 7498: a colour, "/np" and the font codes.</summary>
    private static readonly Regex TextCodes = new(@"/r%d/g%d/b%d#|/np|/f[a-z]", RegexOptions.CultureInvariant);

    private readonly List<PowerNotice> _powerNotices = new();
    private readonly List<PowerCountdown> _powerCountdowns = new();
    private int _noticedProjects;
    private int _noticedAbilities;
    private int _noticedPowers;

    /// <summary>
    /// A power every player is told of when it is employed, by its technology entry: the name
    /// people see and how many milliseconds its countdown runs (0 for none); null for others.
    /// </summary>
    public Func<int, (string Name, int CountdownMilliseconds)?>? AnnouncedPowerLookup { get; set; }

    /// <summary>The technology entry of a nation power used from a button, for a player of the given nation; -1 for none.</summary>
    public Func<PowerKind, Nation?, int>? PowerEntryLookup { get; set; }

    /// <summary>The notices showing now, oldest first, for automated checks.</summary>
    public IEnumerable<string> PowerNoticeLines
    {
        get
        {
            foreach (PowerNotice notice in _powerNotices)
            {
                yield return notice.Text;
            }

            foreach (PowerCountdown countdown in _powerCountdowns)
            {
                yield return CountdownText(countdown);
            }
        }
    }

    private readonly record struct PowerNotice(string Text, int Player, int Until);

    private readonly record struct PowerCountdown(string Name, int Player, int Until, bool NightFall);

    /// <summary>Forgets the last match's notices.</summary>
    private void ResetPowerNotices()
    {
        _powerNotices.Clear();
        _powerCountdowns.Clear();
        _noticedProjects = 0;
        _noticedAbilities = 0;
        _noticedPowers = 0;
    }

    /// <summary>Each frame: notices for the powers employed since the last, and what is still to show.</summary>
    private void UpdatePowerNotices(MatchEndOverlay overlay)
    {
        overlay.Notices.Clear();
        overlay.Countdowns.Clear();
        if (_world is null)
        {
            return;
        }

        IReadOnlyList<SimWorld.ProjectUse> projects = _world.ProjectsUsed;
        for (; _noticedProjects < projects.Count; _noticedProjects++)
        {
            SimWorld.ProjectUse use = projects[_noticedProjects];
            Announce(use.Player, use.Research, use.Tick, use.Kind == ProjectKind.NightOperations);
        }

        IReadOnlyList<SimWorld.AbilityUse> abilities = _world.AbilityUses;
        for (; _noticedAbilities < abilities.Count; _noticedAbilities++)
        {
            SimWorld.AbilityUse use = abilities[_noticedAbilities];
            Announce(use.Player, use.AbilityId, use.Tick, nightFall: false);
        }

        IReadOnlyList<SimWorld.PowerUse> powers = _world.PowerUses;
        for (; _noticedPowers < powers.Count; _noticedPowers++)
        {
            SimWorld.PowerUse use = powers[_noticedPowers];
            Nation? nation = PlayerNations is not null && PlayerNations.TryGetValue(use.Player, out Nation? found) ? found : null;
            Announce(use.Player, PowerEntryLookup?.Invoke(use.Kind, nation) ?? -1, use.Tick, nightFall: false);
        }

        int now = _world.Tick;
        _powerNotices.RemoveAll(notice => notice.Until <= now);
        _powerCountdowns.RemoveAll(countdown => countdown.Until <= now);
        foreach (PowerNotice notice in _powerNotices)
        {
            overlay.Notices.Add((notice.Text, ColourOfPlayer(notice.Player)));
        }

        foreach (PowerCountdown countdown in _powerCountdowns)
        {
            overlay.Countdowns.Add((CountdownText(countdown), ColourOfPlayer(countdown.Player)));
        }
    }

    /// <summary>"Night Operations: 59": the whole seconds left (the exe's "%s: %d" of milliseconds x 0.001).</summary>
    private string CountdownText(PowerCountdown countdown)
    {
        int left = Math.Max(0, countdown.Until - (_world?.Tick ?? 0));
        return $"{countdown.Name}: {(left / SimWorld.TicksPerSecond).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Tells every player that a power was employed, when the original does, and starts its countdown.</summary>
    private void Announce(int player, int techId, int tick, bool nightFall)
    {
        if (techId < 0 || player <= SimWorld.NeutralPlayer || AnnouncedPowerLookup?.Invoke(techId) is not { } power || _world is null)
        {
            return;
        }

        string user = NameOfPlayer(player);
        if (user.EndsWith(" (you)", StringComparison.Ordinal))
        {
            user = user[..^" (you)".Length];
        }

        string text = TextCodes.Replace(GameText(7498, "[%s] has employed %s"), string.Empty);
        text = FillFirst(FillFirst(text, user), power.Name).Trim();
        _powerNotices.Add(new PowerNotice(text, player, tick + NoticeTicks));
        Godot.GD.Print($"Notice at tick {tick}: {text}{(power.CountdownMilliseconds > 0 ? $" (counts down {power.CountdownMilliseconds / 1000} s)" : string.Empty)}");
        if (power.CountdownMilliseconds > 0)
        {
            if (nightFall)
            {
                // Only one NightFall darkens the land: the one before it ends here.
                _powerCountdowns.RemoveAll(countdown => countdown.NightFall);
            }

            int ticks = (int)Math.Min(int.MaxValue / 2, (long)power.CountdownMilliseconds * SimWorld.TicksPerSecond / 1000);
            _powerCountdowns.Add(new PowerCountdown(power.Name, player, tick + ticks, nightFall));
        }

        static string FillFirst(string text, string value)
        {
            int at = text.IndexOf("%s", StringComparison.Ordinal);
            return at < 0 ? text : string.Concat(text.AsSpan(0, at), value, text.AsSpan(at + 2));
        }
    }
}
