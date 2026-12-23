using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The game's own Post Game Statistics screen ("Post Game Summary Screen"), shown when a match is
/// left: a page for each tab (Summary, Timeline, Military, Economy, Age, Society, Miscellaneous)
/// with a row for each player, every figure a bar in the player's colour with a gold star on the
/// best of its column, and on the Timeline one statistic drawn over the whole match at a time
/// ("Next Graph"). The figures and scores are worked out as the original does
/// (<see cref="PostGameReport"/>); the layout, words and pictures come from the install.
/// </summary>
public sealed class PostGameStatistics : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Post Game Summary Screen";

    /// <summary>"Exit Summary": back to the main menu.</summary>
    public const string ExitButton = "PGS Exit Button";

    /// <summary>"Next Graph": the timeline's next statistic.</summary>
    public const string NextGraphButton = "PGS Next Graph";

    private const string TitleName = "PGS Main Title";
    private const string GraphName = "PGS Line Graph";
    private const string TabPrefix = "PGS Tab - ";
    private const string PlayerPrefix = "PGS Player ";
    private const string SwatchPrefix = "PGS Player Colour ";
    private const string ValueMark = " - Value - ";
    private const string TitleMark = " - Title - ";
    private const int SwatchKind = 31;

    /// <summary>dbuifonts rows: "Times NewRoman 24 - Bold/Shadow" for names, "Times New Roman 16 - Bold/Shadow" for tabs.</summary>
    private const int NameFont = 85;
    private const int TabFont = 84;
    private const int TeamKind = 20;
    private const int TabKind = 11;

    /// <summary>The form draws eight player rows; more players scroll through them.</summary>
    private const int RowsShown = 8;

    /// <summary>Distance between two player rows, from the form's rows 1 and 8.</summary>
    private const float RowPitch = (0.659f - 0.122f) / 7f;

    /// <summary>Where the value columns of a page lie across the window.</summary>
    private const float ColumnsLeft = 0.315f;
    private const float ColumnsRight = 0.988f;

    /// <summary>The Age page's columns: the original numbers its ages I to XIV; Medieval is VI.</summary>
    private const int FirstAgeColumn = 6;
    private const int LastAgeColumn = 10;

    /// <summary>The pages, numbered as the original numbers them (Empires_DMW.exe 0x99ea6c).</summary>
    public enum Page
    {
        Summary = 1,
        Timeline = 2,
        Military = 3,
        Economy = 4,
        Age = 5,
        Society = 6,
        Misc = 7,
    }

    private static readonly (Page Page, string Tab, int Title, string Prefix)[] Pages =
    {
        (Page.Summary, "Summary", 31237, "PGS Summary - "),
        (Page.Timeline, "Time Line", 31238, string.Empty),
        (Page.Military, "Military", 31239, "PGS Military - "),
        (Page.Economy, "Economy", 31240, "PGS Economy - "),
        (Page.Age, "Age", 31241, "PGS Epoch - "),
        (Page.Society, "Society", 31242, "PGS Society - "),
        (Page.Misc, "Misc", 31244, "PGS Misc - "),
    };

    /// <summary>A column of figures: its value for a player (null for N/A), and whether the lowest is the best.</summary>
    private sealed record Column(Func<PostGamePlayer, long?> Value, bool LowestBest = false, bool Percent = false);

    private static readonly Dictionary<string, Column> Columns = new(StringComparer.Ordinal)
    {
        ["PGS Military - Value - Units Killed"] = new(p => p.UnitsKilled),
        // The original puts the star on the lowest of two columns (0x6973a8): the losses.
        ["PGS Military - Value - Units Lost"] = new(p => p.UnitsLost, LowestBest: true),
        ["PGS Military - Value - Buildings Razed"] = new(p => p.BuildingsRazed),
        ["PGS Military - Value - Buildings Lost"] = new(p => p.BuildingsLost, LowestBest: true),
        ["PGS Military - Value - Conversions"] = new(p => p.Conversions),
        ["PGS Military - Value - Army Size"] = new(p => p.ArmySize),
        ["PGS Economy - Value - Food Collected"] = new(p => p.Food),
        ["PGS Economy - Value - Wood Collected"] = new(p => p.Wood),
        ["PGS Economy - Value - Gold Collected"] = new(p => p.Gold),
        ["PGS Economy - Value - Stone Collected"] = new(p => p.Stone),
        ["PGS Economy - Value - Total Gathered"] = new(p => p.ResourceTotal),
        ["PGS Economy - Value - Total Spent"] = new(p => p.TotalSpent),
        ["PGS Society - Value - Wonder Count"] = new(p => p.WonderCount),
        ["PGS Society - Value - Citizen Count"] = new(p => p.CitizenCount),
        ["PGS Society - Value - Tribute Sent"] = new(p => p.TributeSent),
        ["PGS Society - Value - Tribute Received"] = new(p => p.TributeReceived),
        ["PGS Society - Value - Research Count"] = new(p => p.ResearchCount),
        ["PGS Misc - Value - Map Explored"] = new(p => p.MapExplored, Percent: true),
        ["PGS Misc - Value - Hot Keys"] = new(p => p.HotKeys),
        ["PGS Misc - Value - Mouse Clicks"] = new(p => p.MouseClicks),
        ["PGS Misc - Value - Player Speed Rating"] = new(p => p.PlayerSpeed),
        ["PGS Summary - Value - Military"] = new(p => p.Scores.Military),
        ["PGS Summary - Value - Economy"] = new(p => p.Scores.Economy),
        ["PGS Summary - Value - Age"] = new(p => p.Scores.Age),
        ["PGS Summary - Value - Society"] = new(p => p.Scores.Society),
    };

    /// <summary>
    /// The statistics the timeline draws, by the original's numbers (its names are strings 31200
    /// and up), in the order "Next Graph" steps through them, starting with the population as the
    /// original does.
    /// </summary>
    private static readonly (int Stat, Func<StatisticsSample, double> Value)[] Graphs =
    {
        (23, s => s.Population),
        (13, s => s.Army),
        (14, s => s.Citizens),
        (7, s => s.Food),
        (8, s => s.Wood),
        (9, s => s.Gold),
        (10, s => s.Stone),
        (25, s => s.Inventory),
        (3, s => s.UnitsKilled),
        (4, s => s.UnitsLost),
        (2, s => s.BuildingsRazed),
        (1, s => s.BuildingsLost),
        (12, s => s.Epoch + 1),
        (19, s => s.Researches),
        (24, s => s.Explored),
    };

    /// <summary>The page and graph left open last, shown first next time (the original keeps "Last Open Post Game Stats Page").</summary>
    private static Page _lastPage = Page.Summary;
    private static int _lastGraph;

    private readonly PostGameReport _report;
    private readonly Func<int, string> _nameOf;
    private readonly Func<int, Color> _colorOf;
    private readonly Func<int, string?> _text;
    private readonly Func<string, Texture2D?> _loadTexture;
    private readonly bool _victory;
    private readonly HashSet<int> _hidden = new();
    private int _scroll;

    /// <summary>Makes the screen for a match that was left.</summary>
    /// <param name="report">The match's figures.</param>
    /// <param name="nameOf">A player's name.</param>
    /// <param name="colorOf">A player's colour.</param>
    /// <param name="text">The game's texts by number.</param>
    /// <param name="loadTexture">A texture of the install by name (the gold star).</param>
    /// <param name="victory">True for the victory picture behind the screen, false for the defeat picture.</param>
    public PostGameStatistics(PostGameReport report, Func<int, string> nameOf, Func<int, Color> colorOf, Func<int, string?> text, Func<string, Texture2D?> loadTexture, bool victory)
    {
        _report = report;
        _nameOf = nameOf;
        _colorOf = colorOf;
        _text = text;
        _loadTexture = loadTexture;
        _victory = victory;
        CurrentPage = _lastPage;
        Graph = Math.Clamp(_lastGraph, 0, Graphs.Length - 1);
    }

    /// <summary>The page on show.</summary>
    public Page CurrentPage { get; private set; }

    /// <summary>The timeline's statistic on show, an index into the list "Next Graph" steps through.</summary>
    public int Graph { get; private set; }

    /// <summary>Shows a page (for checks); false for a page the form has no tab for.</summary>
    public bool ShowPage(Page page)
    {
        if (!Enum.IsDefined(page))
        {
            return false;
        }

        CurrentPage = page;
        _lastPage = page;
        return true;
    }

    /// <summary>A button of the screen was clicked. True when the screen must be drawn again.</summary>
    public bool Pressed(UiControl control)
    {
        if (control.Name == NextGraphButton)
        {
            Graph = (Graph + 1) % Graphs.Length;
            _lastGraph = Graph;
            return true;
        }

        foreach ((Page page, string tab, int _, string _) in Pages)
        {
            if (control.Name == TabPrefix + tab)
            {
                return ShowPage(page);
            }
        }

        return false;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        var shown = new List<UiControl>(controls.Count);
        foreach (UiControl control in controls)
        {
            string name = control.Name;
            if (!Shows(control))
            {
                continue;
            }

            if (control.Kind == TabKind)
            {
                // The tabs are buttons; the page on show has its name in gold.
                // Captions centred and in the bold 16-point face (the form's plain 14 points was
                // lost in the wide frames).
                bool open = name == TabPrefix + TabOf(CurrentPage);
                shown.Add(control with
                {
                    Kind = UiControlKind.Button,
                    TextColor = open ? new UiColor(237, 201, 8) : new UiColor(255, 255, 255),
                    Alignment = 2,
                    FontId = TabFont,
                });
            }
            else if (name.Contains(ValueMark, StringComparison.Ordinal))
            {
                // The form holds a column's first cell; the original repeats it down the rows.
                UiRect rect = CurrentPage == Page.Age ? AgeColumn(control) : control.Rect;
                for (int row = 1; row <= RowsShown; row++)
                {
                    if (PlayerOfRow(row) is PostGamePlayer player && !_hidden.Contains(player.Player))
                    {
                        float down = (row - 1) * RowPitch;
                        shown.Add(control with
                        {
                            Name = $"{name}#{row}",
                            Rect = rect with { Top = rect.Top + down, Bottom = rect.Bottom + down },
                        });
                    }
                }
            }
            else if (CurrentPage == Page.Age && name.StartsWith("PGS Epoch" + TitleMark, StringComparison.Ordinal))
            {
                shown.Add(control with { Rect = AgeColumn(control) });
            }
            else if (control.Kind == TeamKind)
            {
                shown.Add(control with { Kind = UiControlKind.Label });
            }
            else if (name.StartsWith(PlayerPrefix, StringComparison.Ordinal) && name.EndsWith(" Name", StringComparison.Ordinal))
            {
                AddSwatch(shown, control, SwatchPrefix + RowText(name));
            }
            else
            {
                shown.Add(control);
            }
        }

        return shown;
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control)
    {
        string name = control.Name;
        int hash = name.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            name = name[..hash];
        }

        switch (name)
        {
            case "PGS Tool Tip" or "PGS Gold Star":
                // The help box would cover the player rows; the star is drawn in each best bar.
                return false;
            case NextGraphButton or GraphName:
                return CurrentPage == Page.Timeline;
            case "PGS Economy - Title - Steel Collected" or "PGS Economy - Value - Steel Collected"
                or "PGS Society - Title - Heroes" or "PGS Society - Value - Heroes"
                or "PGS Summary - Title - Misc" or "PGS Summary - Value - Misc":
                // Columns the original hides: there is no iron and there are no heroes.
                return false;
        }

        if (name.StartsWith(PlayerPrefix, StringComparison.Ordinal) || name.StartsWith(SwatchPrefix, StringComparison.Ordinal))
        {
            return int.TryParse(RowText(name), NumberStyles.None, CultureInfo.InvariantCulture, out int row) && PlayerOfRow(row) is not null;
        }

        if (name.Contains(ValueMark, StringComparison.Ordinal) || name.Contains(TitleMark, StringComparison.Ordinal))
        {
            string prefix = PrefixOf(CurrentPage);
            if (prefix.Length == 0 || !name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            if (CurrentPage == Page.Age)
            {
                return int.TryParse(name[(name.LastIndexOf(' ') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int age)
                    && age >= FirstAgeColumn && age <= LastAgeColumn;
            }

            return name.Contains(TitleMark, StringComparison.Ordinal) || Columns.ContainsKey(name);
        }

        return true;
    }

    /// <inheritdoc/>
    public bool ShowsBackground(UiBackground background) => background.Name switch
    {
        "Post Game Summary Victory Bg" => _victory,
        "Post Game Summary Defeat Bg" => !_victory,
        _ => true,
    };

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        string name = control.Name;
        if (name == TitleName)
        {
            // "Post Game Statistics - Summary", as the original builds it from strings 31232 and 31281.
            return Text(31232, "Post Game Statistics") + Text(31281, " - ") + Text(TitleOf(CurrentPage), CurrentPage.ToString());
        }

        if (!name.StartsWith(PlayerPrefix, StringComparison.Ordinal)
            || !int.TryParse(RowText(name), NumberStyles.None, CultureInfo.InvariantCulture, out int row)
            || PlayerOfRow(row) is not PostGamePlayer player)
        {
            return null;
        }

        if (name.EndsWith(" Name", StringComparison.Ordinal))
        {
            return _nameOf(player.Player);
        }

        if (name.EndsWith(" Team #", StringComparison.Ordinal))
        {
            return player.Team > 0 ? player.Team.ToString(CultureInfo.InvariantCulture) : "-";
        }

        return name.EndsWith(" Check Box", StringComparison.Ordinal) ? string.Empty : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => null;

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
    public bool? CheckedOf(UiControl control) =>
        control.Name.EndsWith(" Check Box", StringComparison.Ordinal)
        && int.TryParse(RowText(control.Name), NumberStyles.None, CultureInfo.InvariantCulture, out int row)
        && PlayerOfRow(row) is PostGamePlayer player
            ? !_hidden.Contains(player.Player)
            : null;

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        if (control.Name.EndsWith(" Check Box", StringComparison.Ordinal)
            && int.TryParse(RowText(control.Name), NumberStyles.None, CultureInfo.InvariantCulture, out int row)
            && PlayerOfRow(row) is PostGamePlayer player)
        {
            if (ticked)
            {
                _hidden.Remove(player.Player);
            }
            else
            {
                _hidden.Add(player.Player);
            }
        }
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control) =>
        control.Name.StartsWith(SwatchPrefix, StringComparison.Ordinal)
        && int.TryParse(control.Name[SwatchPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int row)
        && PlayerOfRow(row) is PostGamePlayer player
            ? _colorOf(player.Player)
            : null;

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        return null;
    }

    /// <inheritdoc/>
    public bool Scrolled(int steps)
    {
        int next = Math.Clamp(_scroll + steps, 0, Math.Max(0, _report.Players.Count - RowsShown));
        if (next == _scroll)
        {
            return false;
        }

        _scroll = next;
        return true;
    }

    /// <inheritdoc/>
    public bool ScrollBar(IReadOnlyList<UiControl> controls, out UiRect area, out int position, out int visible, out int total)
    {
        // At the left edge, beside the team numbers, as tall as the eight rows.
        area = new UiRect(0.008f, 0.122f, 0.020f, 0.167f + ((RowsShown - 1) * RowPitch));
        position = _scroll;
        visible = RowsShown;
        total = _report.Players.Count;
        return total > RowsShown;
    }

    /// <inheritdoc/>
    public Control? Custom(UiControl control, Font font)
    {
        if (control.Name == GraphName)
        {
            return MakeGraph(font);
        }

        int hash = control.Name.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0 || !int.TryParse(control.Name[(hash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int row)
            || PlayerOfRow(row) is not PostGamePlayer player)
        {
            return null;
        }

        string column = control.Name[..hash];
        return CurrentPage == Page.Age ? AgeBar(column, player, font) : ValueBar(column, player, font);
    }

    /// <summary>A figure of a column for a player: a bar as long as its share of the column's highest, a star on the best.</summary>
    private StatBar? ValueBar(string column, PostGamePlayer player, Font font)
    {
        if (!Columns.TryGetValue(column, out Column? kind))
        {
            return null;
        }

        long? value = kind.Value(player);
        if (value is not long figure)
        {
            return new StatBar { Text = Text(31280, "N/A"), TextFont = font };
        }

        long highest = 0;
        long lowest = long.MaxValue;
        foreach (PostGamePlayer other in _report.Players)
        {
            if (!_hidden.Contains(other.Player) && kind.Value(other) is long theirs)
            {
                highest = Math.Max(highest, theirs);
                lowest = Math.Min(lowest, theirs);
            }
        }

        // The original's rule (0x6973a8): the highest gets the star unless it is nought; for the
        // losses the lowest does.
        bool best = kind.LowestBest ? figure == lowest : figure == highest && figure != 0;
        return new StatBar
        {
            Fraction = highest > 0 ? figure / (float)highest : 0f,
            Text = kind.Percent ? $"{figure.ToString(CultureInfo.InvariantCulture)}%" : figure.ToString("N0", CultureInfo.InvariantCulture),
            Fill = _colorOf(player.Player),
            Star = best ? _loadTexture("gold star") : null,
            TextFont = font,
        };
    }

    /// <summary>When a player reached an age, as a bar across the match; a star on the first to get there.</summary>
    private StatBar? AgeBar(string column, PostGamePlayer player, Font font)
    {
        if (!int.TryParse(column[(column.LastIndexOf(' ') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int age))
        {
            return null;
        }

        int epoch = age - 1;
        int? reached = ReachedAt(player, epoch);
        if (reached is not int tick)
        {
            return new StatBar { Text = Text(31280, "N/A"), TextFont = font };
        }

        int earliest = int.MaxValue;
        foreach (PostGamePlayer other in _report.Players)
        {
            if (!_hidden.Contains(other.Player) && ReachedAt(other, epoch) is int theirs && theirs > 0)
            {
                earliest = Math.Min(earliest, theirs);
            }
        }

        return new StatBar
        {
            Fraction = _report.EndTick > 0 ? Math.Clamp(tick / (float)_report.EndTick, 0f, 1f) : 0f,
            Text = Clock(tick),
            Fill = _colorOf(player.Player),
            Star = tick > 0 && tick == earliest ? _loadTexture("gold star") : null,
            TextFont = font,
        };
    }

    /// <summary>The tick a player first stood in an epoch; null when it never did (or started past it).</summary>
    private static int? ReachedAt(PostGamePlayer player, int epoch)
    {
        foreach ((int reached, int tick) in player.Ages)
        {
            if (reached == epoch)
            {
                return tick;
            }
        }

        return null;
    }

    private LineGraph MakeGraph(Font font)
    {
        (int stat, Func<StatisticsSample, double> value) = Graphs[Graph];
        var lines = new List<(Color Color, Vector2[] Points)>();
        foreach (PostGamePlayer player in _report.Players)
        {
            if (_hidden.Contains(player.Player) || player.Timeline.Count == 0)
            {
                continue;
            }

            var points = new Vector2[player.Timeline.Count];
            for (int i = 0; i < points.Length; i++)
            {
                StatisticsSample sample = player.Timeline[i];
                points[i] = new Vector2(sample.Tick / (float)SimWorld.TicksPerSecond, (float)value(sample));
            }

            lines.Add((_colorOf(player.Player), points));
        }

        // "<statistic> Over Time", and "Game Time (hour:min:sec)" under the graph (strings 31233, 31234).
        return new LineGraph
        {
            Title = $"{Text(31200 + stat, $"Statistic {stat}")} {Text(31233, "Over Time")}",
            AxisTitle = Text(31234, "Game Time (hour:min:sec)"),
            Lines = lines,
            Seconds = (float)Math.Max(1.0, _report.Seconds),
            TextFont = font,
        };
    }

    /// <summary>
    /// A colour swatch before a player's name, the name moved right to make room, and written in
    /// the 24-point bold face: the form's 36 points stood taller than the row.
    /// </summary>
    private static void AddSwatch(List<UiControl> shown, UiControl label, string swatchName)
    {
        float height = label.Rect.Bottom - label.Rect.Top;
        float side = height * 0.6f;
        float top = label.Rect.Top + ((height - side) / 2f);
        float wide = side * 0.75f;
        shown.Add(label with { Rect = label.Rect with { Left = label.Rect.Left + wide + 0.006f }, FontId = NameFont });
        shown.Add(label with
        {
            Name = swatchName,
            Kind = SwatchKind,
            Rect = new UiRect(label.Rect.Left, top, label.Rect.Left + wide, top + side),
        });
    }

    /// <summary>
    /// The Age page's five columns (Medieval to World War II) spread across the page, in place
    /// of the original's fourteen narrow ones, most of them for ages this game never had.
    /// </summary>
    private static UiRect AgeColumn(UiControl control)
    {
        int age = int.TryParse(control.Name[(control.Name.LastIndexOf(' ') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? Math.Clamp(number, FirstAgeColumn, LastAgeColumn)
            : FirstAgeColumn;
        float wide = (ColumnsRight - ColumnsLeft) / (LastAgeColumn - FirstAgeColumn + 1);
        float left = ColumnsLeft + ((age - FirstAgeColumn) * wide);
        bool cell = control.Name.Contains(ValueMark, StringComparison.Ordinal);
        return control.Rect with { Left = left + (cell ? 0.006f : 0f), Right = left + wide - (cell ? 0.006f : 0f) };
    }

    /// <summary>The player on a row of the form (1 to 8), after scrolling; null for an empty row.</summary>
    private PostGamePlayer? PlayerOfRow(int row)
    {
        if (row < 1 || row > RowsShown)
        {
            return null;
        }

        int index = _scroll + row - 1;
        return index < _report.Players.Count ? _report.Players[index] : null;
    }

    /// <summary>The row number in a control name such as "PGS Player 3 Name" or "PGS Player Colour 3".</summary>
    private static string RowText(string name)
    {
        string rest = name.StartsWith(SwatchPrefix, StringComparison.Ordinal) ? name[SwatchPrefix.Length..] : name[PlayerPrefix.Length..];
        int space = rest.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? rest : rest[..space];
    }

    private static string TabOf(Page page) => Array.Find(Pages, entry => entry.Page == page).Tab ?? string.Empty;

    private static int TitleOf(Page page) => Array.Find(Pages, entry => entry.Page == page).Title;

    private static string PrefixOf(Page page) => Array.Find(Pages, entry => entry.Page == page).Prefix ?? string.Empty;

    private string Text(int id, string fallback) => _text(id) is { Length: > 0 } text ? text : fallback;

    /// <summary>A time of the match as h:mm:ss, as the original's graph writes it.</summary>
    internal static string Clock(int tick)
    {
        int seconds = tick / SimWorld.TicksPerSecond;
        return $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }
}

/// <summary>A figure of the post-game screen: a dark well, a bar of the player's colour, the number, perhaps a gold star.</summary>
public sealed partial class StatBar : Control, IMenuTextSize
{
    /// <summary>How much of the well the bar fills, 0 to 1.</summary>
    public float Fraction { get; init; }

    /// <summary>The figure written over the bar.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The bar's colour.</summary>
    public Color Fill { get; init; } = Colors.White;

    /// <summary>The gold star of the best figure, or null.</summary>
    public Texture2D? Star { get; init; }

    /// <summary>The font of the figure.</summary>
    public Font TextFont { get; init; } = ThemeDB.FallbackFont;

    /// <inheritdoc/>
    public int FontSize { get; set; } = 12;

    /// <inheritdoc/>
    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

    /// <inheritdoc/>
    public override void _Draw()
    {
        var well = new Rect2(Vector2.Zero, Size);
        DrawRect(well, new Color(0.05f, 0.045f, 0.035f, 0.88f));
        if (Fraction > 0f)
        {
            float inset = Mathf.Max(1f, Size.Y * 0.08f);
            DrawRect(new Rect2(inset, inset, (Size.X - (2f * inset)) * Mathf.Clamp(Fraction, 0f, 1f), Size.Y - (2f * inset)), Fill with { A = 0.85f });
        }

        DrawRect(well, new Color(0.82f, 0.68f, 0.2f), filled: false, width: 1.5f);
        float starSide = 0f;
        if (Star is not null)
        {
            starSide = Size.Y;
            DrawTextureRect(Star, new Rect2(Size.X - starSide, 0f, starSide, starSide), tile: false);
        }

        Vector2 size = TextFont.GetStringSize(Text, HorizontalAlignment.Left, -1, FontSize);
        float width = Size.X - starSide;
        var at = new Vector2(Mathf.Max(2f, (width - size.X) / 2f), ((Size.Y - size.Y) / 2f) + TextFont.GetAscent(FontSize));
        DrawString(TextFont, at + new Vector2(1.5f, 1.5f), Text, HorizontalAlignment.Left, -1, FontSize, new Color(0f, 0f, 0f, 0.9f));
        DrawString(TextFont, at, Text, HorizontalAlignment.Left, -1, FontSize, Colors.White);
    }
}

/// <summary>The post-game timeline: one line per player of a statistic over the match, times along the bottom.</summary>
public sealed partial class LineGraph : Control, IMenuTextSize
{
    /// <summary>The graph's title, such as "Total Population Over Time".</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>The words under the time axis.</summary>
    public string AxisTitle { get; init; } = string.Empty;

    /// <summary>The players' lines: points of (seconds, value).</summary>
    public IReadOnlyList<(Color Color, Vector2[] Points)> Lines { get; init; } = Array.Empty<(Color, Vector2[])>();

    /// <summary>The match's length in seconds: the right end of the time axis.</summary>
    public float Seconds { get; init; } = 1f;

    /// <summary>The font of the words and numbers.</summary>
    public Font TextFont { get; init; } = ThemeDB.FallbackFont;

    /// <inheritdoc/>
    public int FontSize { get; set; } = 12;

    /// <inheritdoc/>
    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

    /// <inheritdoc/>
    public override void _Draw()
    {
        var gold = new Color(0.82f, 0.68f, 0.2f);
        var faint = new Color(0.82f, 0.68f, 0.2f, 0.25f);
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.05f, 0.045f, 0.035f, 0.88f));
        DrawRect(new Rect2(Vector2.Zero, Size), gold, filled: false, width: 1.5f);
        float line = TextFont.GetHeight(FontSize);
        float top = line * 2.2f;
        float bottom = Size.Y - (line * 2.6f);
        float highest = 1f;
        foreach ((Color _, Vector2[] points) in Lines)
        {
            foreach (Vector2 point in points)
            {
                highest = Mathf.Max(highest, point.Y);
            }
        }

        float step = NiceStep(highest / 5f);
        float ceiling = Mathf.Ceil(highest / step) * step;
        string widest = Number(ceiling);
        float left = TextFont.GetStringSize(widest, HorizontalAlignment.Left, -1, FontSize).X + (line * 0.8f);
        float right = Size.X - (line * 1.2f);
        if (right <= left + 10f || bottom <= top + 10f)
        {
            return;
        }

        // The title half as large again as the numbers, as a heading.
        int titleSize = Mathf.RoundToInt(FontSize * 1.5f);
        DrawString(TextFont, new Vector2(1.5f, (line * 1.35f) + 1.5f), Title, HorizontalAlignment.Center, Size.X, titleSize, new Color(0f, 0f, 0f, 0.9f));
        DrawString(TextFont, new Vector2(0f, line * 1.35f), Title, HorizontalAlignment.Center, Size.X, titleSize, new Color(1f, 0.85f, 0.35f));
        for (float value = 0f; value <= ceiling + (step * 0.5f); value += step)
        {
            float y = bottom - ((bottom - top) * value / ceiling);
            DrawLine(new Vector2(left, y), new Vector2(right, y), faint, 1f);
            string text = Number(value);
            float width = TextFont.GetStringSize(text, HorizontalAlignment.Left, -1, FontSize).X;
            DrawString(TextFont, new Vector2(left - width - (line * 0.3f), y + (line * 0.35f)), text, HorizontalAlignment.Left, -1, FontSize, Colors.White);
        }

        // Five times along the bottom, from the start to the end of the match.
        for (int i = 0; i <= 4; i++)
        {
            float x = left + ((right - left) * i / 4f);
            DrawLine(new Vector2(x, top), new Vector2(x, bottom), faint, 1f);
            string text = PostGameStatistics.Clock((int)(Seconds * i / 4f * SimWorld.TicksPerSecond));
            float width = TextFont.GetStringSize(text, HorizontalAlignment.Left, -1, FontSize).X;
            DrawString(TextFont, new Vector2(Mathf.Clamp(x - (width / 2f), 0f, Size.X - width), bottom + (line * 1.05f)), text, HorizontalAlignment.Left, -1, FontSize, Colors.White);
        }

        DrawString(TextFont, new Vector2(0f, Size.Y - (line * 0.45f)), AxisTitle, HorizontalAlignment.Center, Size.X, FontSize, Colors.White);
        DrawLine(new Vector2(left, top), new Vector2(left, bottom), gold, 1.5f);
        DrawLine(new Vector2(left, bottom), new Vector2(right, bottom), gold, 1.5f);
        foreach ((Color color, Vector2[] points) in Lines)
        {
            if (points.Length == 0)
            {
                continue;
            }

            var at = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                at[i] = new Vector2(
                    left + ((right - left) * Mathf.Clamp(points[i].X / Seconds, 0f, 1f)),
                    bottom - ((bottom - top) * Mathf.Clamp(points[i].Y / ceiling, 0f, 1f)));
            }

            if (at.Length == 1)
            {
                DrawCircle(at[0], 2.5f, color);
            }
            else
            {
                DrawPolyline(at, new Color(0f, 0f, 0f, 0.6f), 4f, antialiased: true);
                DrawPolyline(at, color, 2.2f, antialiased: true);
            }
        }
    }

    /// <summary>A round step for the value lines: 1, 2 or 5 times a power of ten.</summary>
    private static float NiceStep(float rough)
    {
        if (rough <= 1f)
        {
            return 1f;
        }

        float power = Mathf.Pow(10f, Mathf.Floor(Mathf.Log(rough) / Mathf.Log(10f)));
        float scaled = rough / power;
        return (scaled <= 1f ? 1f : scaled <= 2f ? 2f : scaled <= 5f ? 5f : 10f) * power;
    }

    private static string Number(float value) => ((long)Mathf.Round(value)).ToString("N0", CultureInfo.InvariantCulture);
}
