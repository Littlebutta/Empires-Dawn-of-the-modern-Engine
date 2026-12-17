using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Recorded games: the lobby's "Record Game" writes the match settings and every order to a
/// file; the single player menu's "Load Recorded Game" lists them on the game's own screen
/// and plays one back.
/// </summary>
public partial class AssetBrowser
{
    private RecordingList? _replays;

    /// <summary>The orders of the recorded game being played back; null in an ordinary match.</summary>
    private List<(int At, PlayerCommand Command)>? _replayOrders;

    /// <summary>The settings lines written at the top of a recording.</summary>
    private IEnumerable<string> RecordingSettings(int tiles, int players, int seed, SkirmishMapType type, IReadOnlyList<Color>? colors, IReadOnlyList<int>? nations, bool globe)
    {
        MatchRules rules = _terrainView.Rules;
        string Join<T>(IEnumerable<T>? items, Func<T, string> show) => items is null ? string.Empty : string.Join(';', System.Linq.Enumerable.Select(items, show));
        yield return $"tiles={tiles}";
        yield return $"players={players}";
        yield return $"seed={seed}";
        yield return $"type={(int)type}";
        yield return $"globe={(globe ? 1 : 0)}";
        yield return "colors=" + Join(colors, color => color.ToHtml(false));
        yield return "nations=" + Join(nations, nation => nation.ToString(CultureInfo.InvariantCulture));
        yield return $"difficulty={_terrainView.ComputerDifficulty}";
        yield return $"speed={_terrainView.StartSpeed}";
        yield return $"start={rules.StartEpoch}";
        yield return $"end={rules.EndEpoch}";
        yield return $"population={rules.PopulationLimit}";
        yield return $"variant={(int)rules.Variant}";
        yield return $"deathmatch={(rules.Deathmatch ? 1 : 0)}";
        yield return $"reveal={(rules.RevealMap ? 1 : 0)}";
        yield return $"lock={(rules.LockTeams ? 1 : 0)}";
        yield return $"wonders={(rules.WondersForVictory ? 1 : 0)}";
        yield return $"daycycle={rules.DayCycleMinutes}";
        yield return $"biome={(int)rules.Biome}";
        yield return "teams=" + Join(rules.Teams, team => team.ToString(CultureInfo.InvariantCulture));
        yield return "date=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Shows the game's "Replay Recorded Game" screen with the recordings on this computer.</summary>
    private void ShowReplays()
    {
        if (_originalMenu is null)
        {
            return;
        }

        if (_replays is null)
        {
            _replays = new RecordingList(id => _originalMenu?.TextOfString(id));
            _replays.DoubleClicked += path => PlayRecordedGame(path);
        }
        if (!_originalMenu.ShowForm(RecordingList.FormName, _replays))
        {
            _replays = null;
            _originalMenu.SetNote("The game's recorded game screen was not found.");
        }
    }

    /// <summary>The buttons of the recorded game screen; true when the press was one of them.</summary>
    private bool OnReplayScreenPressed(UiControl control)
    {
        if (_replays is null || _originalMenu is null)
        {
            return false;
        }

        switch (control.Name)
        {
            case RecordingList.LoadButton:
                if (_replays.SelectedPath is { } path)
                {
                    PlayRecordedGame(path);
                }

                return true;
            case RecordingList.DeleteButton:
                if (_replays.SelectedPath is { } doomed)
                {
                    File.Delete(doomed);
                    _replays.Reload();
                    ShowReplays();
                }

                return true;
            case RecordingList.CancelButton:
                _replays = null;
                _originalMenu.ShowForm("Single Player Menu");
                return true;
            default:
                return false;
        }
    }

    /// <summary>Starts the match of a recording and plays its orders.</summary>
    private bool PlayRecordedGame(string path)
    {
        if (!RecordingList.TryRead(path, out Dictionary<string, string> settings, out List<(int, PlayerCommand)> orders))
        {
            _originalMenu?.SetNote("That recording cannot be read.");
            return false;
        }

        int Number(string key, int fallback = 0) =>
            settings.TryGetValue(key, out string? text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : fallback;
        List<int>? Numbers(string key)
        {
            if (!settings.TryGetValue(key, out string? text) || text.Length == 0)
            {
                return null;
            }

            var list = new List<int>();
            foreach (string part in text.Split(';'))
            {
                list.Add(int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0);
            }

            return list;
        }

        var colors = new List<Color>();
        if (settings.TryGetValue("colors", out string? colorText) && colorText.Length > 0)
        {
            foreach (string html in colorText.Split(';'))
            {
                colors.Add(Color.FromHtml(html));
            }
        }

        _terrainView.ComputerDifficulty = Number("difficulty", 2);
        _terrainView.StartSpeed = Number("speed", 2);
        _terrainView.RecordTo = null;
        _terrainView.Rules = new MatchRules(
            StartEpoch: Number("start"),
            EndEpoch: Number("end"),
            PopulationLimit: Number("population"),
            Variant: (GameVariant)Number("variant"),
            Deathmatch: Number("deathmatch") == 1,
            RevealMap: Number("reveal") == 1,
            LockTeams: Number("lock") == 1,
            WondersForVictory: Number("wonders") == 1,
            Teams: Numbers("teams"),
            DayCycleMinutes: Number("daycycle"),
            Biome: Enum.IsDefined((MapBiome)Number("biome")) ? (MapBiome)Number("biome") : MapBiome.Random);
        _replayOrders = orders;
        _replays = null;
        GD.Print($"Replay: {Path.GetFileName(path)}, {orders.Count} orders.");
        return StartSkirmish(Number("tiles", 120), Number("players", 2), Number("seed", 1), (SkirmishMapType)Number("type"), colors.Count > 0 ? colors : null, Numbers("nations"), globe: Number("globe") == 1);
    }
}

/// <summary>The list of recorded games on the game's "Single Player Replay Recorded Game Screen".</summary>
public sealed class RecordingList : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Single Player Replay Recorded Game Screen";

    /// <summary>The form's buttons.</summary>
    public const string LoadButton = "SPRR_Load Load Button";

    /// <inheritdoc cref="LoadButton"/>
    public const string DeleteButton = "SPRR_Load Delete Button";

    /// <inheritdoc cref="LoadButton"/>
    public const string CancelButton = "SPRR_Load Cancel Button";

    private const string ListBox = "SPRR_Load File List Box";
    private const string InfoBox = "SPRR_Load Info Multiline TextLabel";

    private readonly Func<int, string?> _strings;
    private readonly List<string> _paths = new();
    private int _selected = -1;

    /// <summary>Lists the recordings, newest first.</summary>
    public RecordingList(Func<int, string?> strings)
    {
        _strings = strings;
        Reload();
    }

    /// <summary>The chosen recording's file; null when none is chosen.</summary>
    public string? SelectedPath => _selected >= 0 && _selected < _paths.Count ? _paths[_selected] : null;

    /// <summary>Reads the folder again.</summary>
    public void Reload()
    {
        _paths.Clear();
        var files = new List<FileInfo>();
        foreach (string file in Directory.GetFiles(TerrainView.RecordingFolder(), "*" + TerrainView.RecordingExtension))
        {
            files.Add(new FileInfo(file));
        }

        files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        foreach (FileInfo file in files)
        {
            _paths.Add(file.FullName);
        }

        _selected = _paths.Count > 0 ? 0 : -1;
    }

    /// <summary>Reads a recording: its settings and its orders with the tick each was given on.</summary>
    public static bool TryRead(string path, out Dictionary<string, string> settings, out List<(int At, PlayerCommand Command)> orders)
    {
        settings = new Dictionary<string, string>(StringComparer.Ordinal);
        orders = new List<(int, PlayerCommand)>();
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (IOException)
        {
            return false;
        }

        if (lines.Length == 0 || lines[0] != TerrainView.RecordingMagic)
        {
            return false;
        }

        bool inOrders = false;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (!inOrders)
            {
                if (line == TerrainView.RecordingOrders)
                {
                    inOrders = true;
                    continue;
                }

                int equals = line.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0)
                {
                    settings[line[..equals]] = line[(equals + 1)..];
                }
            }
            else if (TerrainView.TryReadOrder(line, out int at, out PlayerCommand command))
            {
                orders.Add((at, command));
            }
        }

        return inOrders;
    }

    /// <summary>A few lines about a recording for the info box.</summary>
    private string Describe(string path)
    {
        if (!TryRead(path, out Dictionary<string, string> settings, out List<(int At, PlayerCommand Command)> orders))
        {
            return "This recording cannot be read.";
        }

        string Get(string key) => settings.TryGetValue(key, out string? value) ? value : "?";
        int lastTick = orders.Count > 0 ? orders[^1].At : 0;
        TimeSpan length = TimeSpan.FromSeconds(lastTick / (double)SimWorld.TicksPerSecond);
        int type = int.TryParse(Get("type"), out int parsed) ? parsed : 0;
        return $"{Get("date")}\n{Get("players")} players, {Get("tiles")} x {Get("tiles")} tiles\n"
            + $"{MapTypePicker.TitleOf((SkirmishMapType)type)}\n{orders.Count} orders, about {length:h\\:mm\\:ss} long";
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls) => controls;

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

    /// <inheritdoc/>
    public bool Shows(UiControl control) => true;

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        if (control.Name == InfoBox)
        {
            return SelectedPath is { } path ? Describe(path) : (_paths.Count == 0 ? "No games have been recorded yet. Tick Record Game in the lobby to record one." : string.Empty);
        }

        return null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        return null;
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => null;

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control) => null;

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return null;
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps) => false;

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total)
    {
        area = default;
        position = visible = total = 0;
        return false;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? ItemsOf(UiControl control, out int selected)
    {
        selected = _selected;
        if (control.Name != ListBox)
        {
            return null;
        }

        return _paths.ConvertAll(path => Path.GetFileNameWithoutExtension(path));
    }

    /// <inheritdoc/>
    public void Picked(UiControl control, int index, bool twice)
    {
        if (control.Name == ListBox && index >= 0 && index < _paths.Count)
        {
            _selected = index;
            if (twice)
            {
                DoubleClicked?.Invoke(_paths[index]);
            }
        }
    }

    /// <summary>A recording was double-clicked: play it.</summary>
    public event Action<string>? DoubleClicked;
}
