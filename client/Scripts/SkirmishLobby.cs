using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The choices of the game's own random map screen ("Multi/Single Setup Screen(Lobby)") for a
/// single player match: who plays, their nations, colours and teams, the map type and size,
/// the starting and ending ages, the population limit, the game speed and variant, the
/// difficulty and the game options (Lock Teams, Wonders For Victory, Deathmatch, Reveal Map,
/// Record Game). The form was drawn for 8 seats; here it holds up to 20, scrolled with the wheel.
/// </summary>
public sealed class SkirmishLobby : IMenuFormHost
{
    /// <summary>Designer name of the form in dbuiforms.</summary>
    public const string FormName = "Multi/Single Setup Screen(Lobby)";

    /// <summary>
    /// The button in the well under the map picture: it carries the map type's name, and a click
    /// on it or on the picture opens the window with all map types.
    /// </summary>
    public const string MapTypeButton = "M-SS Map/Scenario Button";

    /// <summary>The round picture of the map type above that button.</summary>
    public const string MapTypePicture = "M-SS Map Type Bitmap";

    /// <summary>Most seats: the human and 19 computer players.</summary>
    public const int Seats = SkirmishMap.MaxPlayers;

    private const int FormSeats = 16;

    /// <summary>Rows the form itself draws in its players panel; more seats are reached by scrolling.</summary>
    public const int VisibleRows = 8;

    private static readonly (string Label, int Tiles)[] Sizes =
    {
        ("Small (80 x 80)", 80),
        ("Medium (120 x 120)", 120),
        ("Large (160 x 160)", 160),
        ("Huge (240 x 240)", 240),
        // Beyond the original's sizes (Devin: "at least 3x bigger than the huge"): twice and
        // three times Huge's side.
        ("Giant (480 x 480)", 480),
        ("Colossal (720 x 720)", 720),
    };

    /// <summary>
    /// The size drop-down's labels: on a globe each size shows its larger globe side, and the
    /// chosen one shows the side this many players need on this map type when that is bigger
    /// (island maps need sea between the players' islands).
    /// </summary>
    public static string[] SizeChoices(int chosen, int players, bool globe, SkirmishMapType type = SkirmishMapType.Plains, IReadOnlyList<int>? teams = null)
    {
        string[] labels = new string[Sizes.Length];
        for (int i = 0; i < Sizes.Length; i++)
        {
            int side = globe ? SkirmishMap.GlobeSide(Sizes[i].Tiles) : Sizes[i].Tiles;
            string name = Sizes[i].Label[..Sizes[i].Label.IndexOf(' ')];
            labels[i] = globe ? $"{name} globe ({side} x {side})" : Sizes[i].Label;
        }

        int needed = SideFor(Sizes[Math.Clamp(chosen, 0, Sizes.Length - 1)].Tiles, players, globe, type, teams);
        int plain = globe ? SkirmishMap.GlobeSide(Sizes[chosen].Tiles) : Sizes[chosen].Tiles;
        if (needed > plain)
        {
            labels[chosen] = $"{needed} x {needed}{(globe ? " globe" : string.Empty)} (for {players} players)";
        }

        return labels;
    }

    /// <summary>The size choices as the size drop-down shows them.</summary>
    public static IReadOnlyList<string> SizeLabels { get; } = Array.ConvertAll(Sizes, size => size.Label);

    /// <summary>Side in tiles of a size choice.</summary>
    public static int SizeTiles(int index) => Sizes[Math.Clamp(index, 0, Sizes.Length - 1)].Tiles;

    private static readonly string[] ComputerChoices = { "Computer", "Closed" };

    private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        "M-SS Player Label", "M-SS Civilization Label", "M-SS Colors Label", "M-SS Map Type Title",
        "M-SS Map Size Title", "M-SS Map Size Combo", MapTypeButton, MapTypePicture, "M-SS Help Text Box",
        "M-SS Start Game Button", "M-SS Cancel Button",
        "M-SS Difficulty Title", DifficultyLabel,
        "M-SS Team Label", "M-SS Game Type Title", GameTypeCombo, "M-SS Epoch Start Title", StartAgeCombo,
        "M-SS Epoch End Title", EndAgeCombo, "M-SS World Pop Limit Title", PopulationCombo, "M-SS Game Speed Title", SpeedCombo,
        "M-SS Game Variant Title", VariantButton, VariantPicture,
        LockTeamsBox, WondersBox, DeathmatchBox, RevealMapBox, RecordGameBox,
        DayCycleTitle, DayCycleCombo, BiomeTitle, BiomeCombo, AddBotButton, RemoveBotButton,
    };

    /// <summary>Opens the next closed seat as a computer player.</summary>
    public const string AddBotButton = "OpenEDMW Add Bot Button";

    /// <summary>Closes the last computer player's seat.</summary>
    public const string RemoveBotButton = "OpenEDMW Remove Bot Button";

    // How far the colour and team columns move right (share of the screen), so the "Color"
    // heading no longer runs into the "Team" heading.
    private const float ColorColumnShift = 0.012f;
    private const float TeamColumnShift = 0.026f;

    /// <summary>Where the form's player rows end on the right, as the last <see cref="Arrange"/> found them.</summary>
    private float _rowsRight;

    /// <summary>The game type drop-down; a single player match is always a random map.</summary>
    public const string GameTypeCombo = "M-SS Game Type Combo";

    /// <summary>The starting age drop-down.</summary>
    public const string StartAgeCombo = "M-SS Epoch Start Combo";

    /// <summary>The ending age drop-down.</summary>
    public const string EndAgeCombo = "M-SS Epoch End Combo";

    /// <summary>The world population limit drop-down.</summary>
    public const string PopulationCombo = "M-SS World Pop Limit Combo";

    /// <summary>The game speed drop-down.</summary>
    public const string SpeedCombo = "M-SS Game Speed Combo";

    /// <summary>The button under the variant picture that names the variant; a click changes it.</summary>
    public const string VariantButton = "M-SS Game Variant Button";

    /// <summary>The crown or sword picture of the variant; a click changes it.</summary>
    public const string VariantPicture = "M-SS Game Varient Bitmap";

    /// <summary>The game option check boxes.</summary>
    public const string LockTeamsBox = "M-SS Game Op Lock Teams Check Box";

    /// <inheritdoc cref="LockTeamsBox"/>
    public const string WondersBox = "M-SS Wonders Victory CheckBox";

    /// <inheritdoc cref="LockTeamsBox"/>
    public const string DeathmatchBox = "M-SS Game Op Death Match";

    /// <inheritdoc cref="LockTeamsBox"/>
    public const string RevealMapBox = "M-SS Game Op Reveal Map Check Box";

    /// <inheritdoc cref="LockTeamsBox"/>
    public const string RecordGameBox = "M-SS Game Op Rec Game Check Box";

    /// <summary>The game's age names (strings 30150 to 30154), first epoch first.</summary>
    private static readonly (int StringId, string Fallback)[] AgeNames =
    {
        (30150, "Medieval Age"), (30151, "Gunpowder Age"), (30152, "Imperial Age"), (30153, "World War I"), (30154, "World War II"),
    };

    /// <summary>The world population limits on offer; the game's lobby shows 500 to start with. The last, 0, is "No limit".</summary>
    private static readonly int[] PopulationLimits = { 100, 200, 300, 400, 500, 600, 800, 1000, 1200, 1500, 2000, 3000, 4000, 0 };

    /// <summary>Minutes of one whole day and night on offer; 0 is "Off" (always day).</summary>
    private static readonly int[] DayCycles = { 0, 5, 10, 15, 20, 30, 45, 60 };

    /// <summary>The drop-down of the day and night cycle; not in the game's form, so it is added beside the map size.</summary>
    public const string DayCycleCombo = "OpenEDMW Day Night Combo";

    /// <summary>The words before <see cref="DayCycleCombo"/>.</summary>
    public const string DayCycleTitle = "OpenEDMW Day Night Title";

    /// <summary>The drop-down of the map's land (Devin: snow, temperate, desert, mixed); added under the day and night row.</summary>
    public const string BiomeCombo = "OpenEDMW Biome Combo";

    /// <summary>The words before <see cref="BiomeCombo"/>.</summary>
    public const string BiomeTitle = "OpenEDMW Biome Title";

    /// <summary>The lands on offer, in the drop-down's order.</summary>
    private static readonly (MapBiome Biome, string Name)[] Biomes =
    {
        (MapBiome.Random, "Random"), (MapBiome.Temperate, "Temperate"), (MapBiome.Snow, "Snow"),
        (MapBiome.Desert, "Desert"), (MapBiome.Savanna, "Savanna"), (MapBiome.Mixed, "Mixed"),
    };

    /// <summary>The rows added to the form's map panel, in order under the map size: (words, drop-down, how many rows up the old layout puts it).</summary>
    private static readonly (string Title, string Combo, int Rise)[] AddedRows =
    {
        (DayCycleTitle, DayCycleCombo, 1),
        (BiomeTitle, BiomeCombo, 2),
    };

    /// <summary>The game's speed names and the place of each in <see cref="TerrainView.GameSpeeds"/>.</summary>
    private static readonly (int StringId, string Fallback, int Speed)[] SpeedNames =
    {
        (30656, "Slow", 1), (31254, "Standard", 2), (30657, "Fast", 3), (31713, "Very Fast", 4),
    };

    /// <summary>Most teams; the last choice ("?") puts the seat on a team at random.</summary>
    private const int TeamCount = 10;

    private readonly int[] _team = new int[Seats + 1];
    private int _startAge;
    private int _endAge = 4;
    private int _population = 4;
    private int _speed = 1;

    /// <summary>Place in <see cref="DayCycles"/>: a cycle about every 10 minutes to start with.</summary>
    private int _dayCycle = 2;

    /// <summary>Place in <see cref="Biomes"/>: Random to start with, as before.</summary>
    private int _biome;

    /// <summary>Empire Builder or Action.</summary>
    public GameVariant Variant { get; private set; } = GameVariant.EmpireBuilder;

    /// <summary>
    /// The game type: false for a Normal map, true for a Globe, which is half as big again and
    /// wraps round on both axes, so walking or scrolling off one edge comes back in at the other.
    /// </summary>
    public bool Globe { get; set; }

    /// <summary>The game types the Game Type drop-down offers, Normal first.</summary>
    public static IReadOnlyList<string> GameTypes { get; } = new[] { "Normal", "Globe" };

    /// <summary>The game options as ticked.</summary>
    public bool LockTeams { get; private set; }

    /// <inheritdoc cref="LockTeams"/>
    public bool WondersForVictory { get; private set; }

    /// <inheritdoc cref="LockTeams"/>
    public bool Deathmatch { get; private set; }

    /// <inheritdoc cref="LockTeams"/>
    public bool RevealMap { get; private set; }

    /// <summary>True when the person only watches: their seat is played by a computer too.</summary>
    public bool Spectate { get; private set; }

    /// <summary>What the first seat's drop-down offers: playing, or watching the computers play.</summary>
    private static readonly string[] FirstSeatChoices = { "You", "Spectate" };

    /// <summary>True when the match's orders are written to a file to watch again later.</summary>
    public bool RecordGame { get; private set; }

    /// <summary>The speed to start at, as a place in <see cref="TerrainView.GameSpeeds"/>.</summary>
    public int StartSpeed => SpeedNames[_speed].Speed;

    /// <summary>
    /// Team of each playing seat as picked so far; a seat on the random team ("?") counts as a
    /// team alone until the match starts and deals it one.
    /// </summary>
    public List<int> SeatTeams()
    {
        var teams = new List<int>();
        for (int seat = 1; seat <= Seats; seat++)
        {
            if (!_closed[seat])
            {
                teams.Add(_team[seat] > TeamCount ? 0 : _team[seat]);
            }
        }

        return teams;
    }

    /// <summary>
    /// The settings for the match. Seats on the random team ("?") are given one of the teams
    /// with a number; <paramref name="random"/> gives a number from 0 below its argument.
    /// </summary>
    public MatchRules BuildRules(Func<int, int> random)
    {
        var teams = new List<int>();
        for (int seat = 1; seat <= Seats; seat++)
        {
            if (!_closed[seat])
            {
                teams.Add(_team[seat] > TeamCount ? 1 + random(Math.Max(2, Math.Min(TeamCount, Players))) : _team[seat]);
            }
        }

        return new MatchRules(
            StartEpoch: TerrainView.FirstEpoch + _startAge,
            EndEpoch: TerrainView.FirstEpoch + Math.Max(_startAge, _endAge),
            PopulationLimit: PopulationLimits[_population],
            Variant: Variant,
            Deathmatch: Deathmatch,
            RevealMap: RevealMap,
            LockTeams: LockTeams,
            WondersForVictory: WondersForVictory,
            Teams: teams,
            DayCycleMinutes: DayCycles[_dayCycle],
            Biome: Biomes[_biome].Biome);
    }

    /// <summary>
    /// The game options (ages, population, speed, variant, check boxes, difficulty) as bytes, so
    /// a network host can show joiners the same lobby.
    /// </summary>
    public byte[] SaveOptions()
    {
        int flags = (LockTeams ? 1 : 0) | (WondersForVictory ? 2 : 0) | (Deathmatch ? 4 : 0) | (RevealMap ? 8 : 0) | (RecordGame ? 16 : 0) | (Globe ? 32 : 0);
        return new[] { (byte)_startAge, (byte)_endAge, (byte)_population, (byte)_speed, (byte)Variant, (byte)flags, (byte)Difficulty, (byte)_dayCycle, (byte)_biome };
    }

    /// <summary>Takes the game options written by <see cref="SaveOptions"/>; anything short or out of range is left alone.</summary>
    public void LoadOptions(IReadOnlyList<byte> options)
    {
        if (options.Count < 7)
        {
            return;
        }

        _startAge = Math.Clamp((int)options[0], 0, AgeNames.Length - 1);
        _endAge = Math.Clamp((int)options[1], _startAge, AgeNames.Length - 1);
        _population = Math.Clamp((int)options[2], 0, PopulationLimits.Length - 1);
        _speed = Math.Clamp((int)options[3], 0, SpeedNames.Length - 1);
        Variant = options[4] == (byte)GameVariant.Action ? GameVariant.Action : GameVariant.EmpireBuilder;
        LockTeams = (options[5] & 1) != 0;
        WondersForVictory = (options[5] & 2) != 0;
        Deathmatch = (options[5] & 4) != 0;
        RevealMap = (options[5] & 8) != 0;
        RecordGame = (options[5] & 16) != 0;
        Globe = (options[5] & 32) != 0;
        Difficulty = Math.Clamp((int)options[6], 0, DifficultyNames.Length - 1);
        if (options.Count >= 8)
        {
            _dayCycle = Math.Clamp((int)options[7], 0, DayCycles.Length - 1);
        }

        if (options.Count >= 9)
        {
            _biome = Math.Clamp((int)options[8], 0, Biomes.Length - 1);
        }
    }

    /// <summary>A click on a plain button of the form; true when the form should be shown again.</summary>
    public bool Pressed(UiControl control)
    {
        if (control.Name is VariantButton or VariantPicture)
        {
            Variant = Variant == GameVariant.EmpireBuilder ? GameVariant.Action : GameVariant.EmpireBuilder;
            return true;
        }

        if (control.Name == AddBotButton)
        {
            // The first closed seat after the two that are always taken.
            for (int seat = 3; seat <= Seats; seat++)
            {
                if (_closed[seat])
                {
                    _closed[seat] = false;
                    TakeFreeColor(seat);
                    // Scroll so the new computer player is on show.
                    _scroll = Math.Clamp(Math.Max(_scroll, seat - VisibleRows), 0, Seats - VisibleRows);
                    return true;
                }
            }

            return false;
        }

        if (control.Name == RemoveBotButton)
        {
            for (int seat = Seats; seat >= 3; seat--)
            {
                if (!_closed[seat])
                {
                    _closed[seat] = true;
                    _scroll = Math.Clamp(Math.Min(_scroll, seat - 1), 0, Seats - VisibleRows);
                    return true;
                }
            }

            return false;
        }

        return false;
    }

    private string Text(int id, string fallback) => Strings?.Invoke(id) is { Length: > 0 } text ? text : fallback;

    /// <summary>The slider of the computer players' difficulty, in the form where the original has it.</summary>
    public const string DifficultySlider = "M-SS Difficulty Slider";

    /// <summary>The caption under the difficulty title; shown as a drop-down list of the levels.</summary>
    public const string DifficultyLabel = "M-SS Difficulty Label";

    /// <summary>The game's names of the difficulty levels (strings 32900 to 32904), easiest first.</summary>
    private static readonly (int StringId, string Fallback)[] DifficultyNames =
    {
        (32900, "Easiest"), (32901, "Easy"), (32902, "Medium"), (32903, "Hard"), (32904, "Hardest"),
    };

    /// <summary>The computer players' difficulty, 0 (easiest) to 4 (hardest); medium to start with.</summary>
    public int Difficulty { get; private set; } = 2;

    /// <summary>Looks up a text of the game by its number, for the difficulty names.</summary>
    public Func<int, string?>? Strings { get; set; }

    private readonly bool[] _closed = new bool[Seats + 1];
    private readonly int[] _color = new int[Seats + 1];
    private readonly int[] _nation = new int[Seats + 1];
    private int _size = 1;
    private int _scroll;

    /// <summary>Creates the lobby with three computer opponents; the other seats start closed.</summary>
    public SkirmishLobby()
    {
        for (int seat = 1; seat <= Seats; seat++)
        {
            _closed[seat] = seat > 4;
            _color[seat] = seat - 1;
            _nation[seat] = Nation.RandomChoice;
        }
    }

    /// <summary>
    /// The 30 colours a player can take: ten hues, each in a strong, a light and a dark shade.
    /// The first few are the classic blue, red, green and yellow.
    /// </summary>
    public static IReadOnlyList<Color> Palette { get; } = BuildPalette();

    /// <summary>The kind of map to generate.</summary>
    public SkirmishMapType MapType { get; set; } = SkirmishMapType.Continental;

    /// <summary>Side of the map in tiles: the chosen size, or more when this many players need it.</summary>
    public int Tiles => SideFor(Sizes[_size].Tiles, Players, Globe, MapType, SeatTeams());

    /// <summary>
    /// Side in tiles of a map of a size choice for this many players on this map type: bigger for
    /// many players (more so on island maps), and half as big again on a globe.
    /// </summary>
    public static int SideFor(int sizeTiles, int players, bool globe, SkirmishMapType type = SkirmishMapType.Plains, IReadOnlyList<int>? teams = null)
    {
        int side = Math.Max(sizeTiles, SkirmishMap.SmallestSide(players, type, teams));
        return globe ? SkirmishMap.GlobeSide(side) : side;
    }

    /// <summary>The human plus every computer player whose seat is not closed.</summary>
    public int Players
    {
        get
        {
            int players = 0;
            for (int seat = 1; seat <= Seats; seat++)
            {
                players += _closed[seat] ? 0 : 1;
            }

            return players;
        }
    }

    /// <summary>The nations of the players in the match, player 1 first, as places in <see cref="Nation.Medieval"/>.</summary>
    public IReadOnlyList<int> PlayerNations
    {
        get
        {
            var nations = new List<int>();
            for (int seat = 1; seat <= Seats; seat++)
            {
                if (!_closed[seat])
                {
                    nations.Add(_nation[seat]);
                }
            }

            return nations;
        }
    }

    /// <summary>The colours of the players in the match, player 1 first.</summary>
    public IReadOnlyList<Color> PlayerColors
    {
        get
        {
            var colors = new List<Color>();
            for (int seat = 1; seat <= Seats; seat++)
            {
                if (!_closed[seat])
                {
                    colors.Add(Palette[_color[seat]]);
                }
            }

            return colors;
        }
    }

    /// <summary>The first seat on show, counted from 0; the mouse wheel moves it.</summary>
    public int Scroll => _scroll;

    /// <inheritdoc/>
    public bool Scrolled(int steps)
    {
        int next = Math.Clamp(_scroll + steps, 0, Seats - VisibleRows);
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
        // Just right of the player rows, as tall as the eight rows on show.
        float top = float.MaxValue;
        float bottom = 0f;
        float right = 0f;
        foreach (UiControl control in controls)
        {
            if (SeatOf(control.Name) >= 1)
            {
                top = Math.Min(top, control.Rect.Top);
                bottom = Math.Max(bottom, control.Rect.Bottom);
                right = Math.Max(right, control.Rect.Right);
            }
        }

        // Kept left of the map options, which begin where the rows' last column ends; a column the
        // network lobby moved elsewhere (its pings) still marks where the rows end.
        right = Math.Max(right, _rowsRight);
        area = new UiRect(right - 0.018f, top, right - 0.002f, bottom);
        position = _scroll;
        visible = VisibleRows;
        total = Seats;
        return bottom > top;
    }

    /// <inheritdoc/>
    public IReadOnlyList<UiControl> Arrange(IReadOnlyList<UiControl> controls)
    {
        // The form's own first eight rows are the places on show; every seat that is scrolled
        // into view takes the place of the row it lands on, so the layout stays the game's own.
        var places = new Dictionary<(string Kind, int Row), UiRect>();
        foreach (UiControl control in controls)
        {
            int row = SeatOf(control.Name);
            if (row >= 1 && row <= VisibleRows)
            {
                places[(KindOf(control.Name), row)] = control.Rect;
            }
        }

        Dictionary<string, UiRect> optionPlaces = PackOptionRows(controls);
        UiRect? difficultyTitle = null;
        foreach (UiControl control in controls)
        {
            if (control.Name == "M-SS Difficulty Title")
            {
                difficultyTitle = control.Rect;
            }
        }
        var arranged = new List<UiControl>(controls.Count + 32);
        _rowsRight = 0f;
        foreach (UiControl control in controls)
        {
            int seat = SeatOf(control.Name);
            if (seat >= 1)
            {
                _rowsRight = Math.Max(_rowsRight, control.Rect.Right);
            }

            if (control.Name == "M-SS Start Game Button" && difficultyTitle is { } nextTo)
            {
                // Add Bot and Remove Bot: buttons in the form's own style, left of the difficulty row.
                float width = nextTo.Right - nextTo.Left;
                float gap = width * 0.06f;
                // Tall enough for the menu to give them the game's framed button look.
                float bottom = Math.Max(nextTo.Bottom, nextTo.Top + 0.036f);
                var remove = new UiRect(nextTo.Left - gap - width, nextTo.Top, nextTo.Left - gap, bottom);
                var add = new UiRect(remove.Left - gap - width, nextTo.Top, remove.Left - gap, bottom);
                arranged.Add(control with { Name = AddBotButton, Id = control.Id + 900010, Rect = add, TooltipId = 0, TextId = 0 });
                arranged.Add(control with { Name = RemoveBotButton, Id = control.Id + 900011, Rect = remove, TooltipId = 0, TextId = 0 });
            }

            if (control.Name is "M-SS Colors Label" or "M-SS Team Label")
            {
                float shift = control.Name == "M-SS Colors Label" ? ColorColumnShift : TeamColumnShift;
                arranged.Add(control with { Rect = Shifted(control.Rect, shift) });
                continue;
            }

            if (seat < 1)
            {
                if (optionPlaces.TryGetValue(control.Name, out UiRect packed))
                {
                    arranged.Add(control with { Rect = packed });
                    if (control.Name is "M-SS Map Size Title" or "M-SS Map Size Combo")
                    {
                        foreach ((string title, string combo, int rise) in AddedRows)
                        {
                            string copyName = control.Name == "M-SS Map Size Title" ? title : combo;
                            arranged.Add(AddedRowCopy(control, title, combo, rise) with { Rect = optionPlaces[copyName] });
                        }
                    }
                }
                else
                {
                    arranged.Add(control);
                    if (control.Name is "M-SS Map Size Title" or "M-SS Map Size Combo")
                    {
                        foreach ((string title, string combo, int rise) in AddedRows)
                        {
                            arranged.Add(AddedRowCopy(control, title, combo, rise));
                        }
                    }
                }

                continue;
            }

            string kind = KindOf(control.Name);
            int last = seat == FormSeats ? Seats : seat;
            for (int each = seat; each <= last; each++)
            {
                // The form stops at seat 16; the seats after it are copies of that row.
                if (places.TryGetValue((kind, each - _scroll), out UiRect place))
                {
                    if (kind.Contains("Color Button", StringComparison.Ordinal))
                    {
                        place = Shifted(place, ColorColumnShift);
                    }
                    else if (kind.Contains("Team Button", StringComparison.Ordinal))
                    {
                        place = Shifted(place, TeamColumnShift);
                    }

                    string name = each == seat ? control.Name : kind + each.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    arranged.Add(control with { Name = name, Rect = place });
                }
            }
        }

        return arranged;
    }

    private static UiRect Shifted(UiRect rect, float right) => new(rect.Left + right, rect.Top, rect.Right + right, rect.Bottom);

    /// <summary>The option rows of the map panel, top to bottom; the day and night row goes after the map size.</summary>
    private static readonly (string Title, string Combo)[] OptionRows =
    {
        ("M-SS Game Type Title", GameTypeCombo),
        ("M-SS Epoch Start Title", StartAgeCombo),
        ("M-SS Epoch End Title", EndAgeCombo),
        ("M-SS Map Size Title", "M-SS Map Size Combo"),
        ("M-SS World Pop Limit Title", PopulationCombo),
        ("M-SS Game Speed Title", SpeedCombo),
    };

    /// <summary>
    /// Fits the form's option rows and the added day and night row into the space the form's own
    /// rows take, each row a little shorter, so no row lies over another. Empty when the form
    /// lacks any of the rows (the day and night row then keeps its old place).
    /// </summary>
    private static Dictionary<string, UiRect> PackOptionRows(IReadOnlyList<UiControl> controls)
    {
        var rects = new Dictionary<string, UiRect>(StringComparer.Ordinal);
        foreach (UiControl control in controls)
        {
            rects[control.Name] = control.Rect;
        }

        var rows = new List<(string Title, string Combo)>();
        foreach ((string title, string combo) in OptionRows)
        {
            if (!rects.ContainsKey(title) || !rects.ContainsKey(combo))
            {
                return new Dictionary<string, UiRect>();
            }

            rows.Add((title, combo));
        }

        // The form's rows top to bottom, then the added rows straight after the map size.
        rows.Sort((a, b) => rects[a.Title].Top.CompareTo(rects[b.Title].Top));
        int sizeRow = rows.FindIndex(row => row.Title == "M-SS Map Size Title");
        for (int added = 0; added < AddedRows.Length; added++)
        {
            rows.Insert(sizeRow + 1 + added, (AddedRows[added].Title, AddedRows[added].Combo));
        }

        float top = float.MaxValue;
        float bottom = 0f;
        float height = 0f;
        foreach ((string title, string combo) in OptionRows)
        {
            top = Math.Min(top, Math.Min(rects[title].Top, rects[combo].Top));
            bottom = Math.Max(bottom, Math.Max(rects[title].Bottom, rects[combo].Bottom));
            height = Math.Max(height, rects[title].Bottom - rects[title].Top);
        }

        int count = rows.Count;
        float formGap = ((bottom - top) - (height * OptionRows.Length)) / Math.Max(1, OptionRows.Length - 1);
        float gapShare = Math.Clamp(formGap / Math.Max(height + formGap, 0.0001f), 0.05f, 0.4f);
        // The last row needs no gap below it, so the span holds count rows and count - 1 gaps.
        float pitch = (bottom - top) / (count - gapShare);
        float rowHeight = pitch * (1f - gapShare);

        var places = new Dictionary<string, UiRect>(StringComparer.Ordinal);
        UiRect sizeTitle = rects["M-SS Map Size Title"];
        UiRect sizeCombo = rects["M-SS Map Size Combo"];
        for (int index = 0; index < count; index++)
        {
            (string title, string combo) = rows[index];
            bool addedRow = Array.Exists(AddedRows, row => row.Title == title);
            UiRect titleShape = addedRow ? sizeTitle : rects[title];
            UiRect comboShape = addedRow ? sizeCombo : rects[combo];
            float rowTop = top + (index * pitch);
            places[title] = new UiRect(titleShape.Left, rowTop, titleShape.Right, rowTop + rowHeight);
            places[combo] = new UiRect(comboShape.Left, rowTop, comboShape.Right, rowTop + rowHeight);
        }

        return places;
    }

    /// <summary>
    /// An added row (day and night, land): a copy of a map size control (its words or its
    /// drop-down), <paramref name="rows"/> rows higher, in the empty part of the map panel between
    /// the map type and the map size. Used only when the form's rows cannot be packed.
    /// </summary>
    private static UiControl AddedRowCopy(UiControl sizeControl, string titleName, string comboName, int rows)
    {
        UiRect rect = sizeControl.Rect;
        float rise = (rect.Bottom - rect.Top) * 1.35f * rows;
        bool title = sizeControl.Name == "M-SS Map Size Title";
        return sizeControl with
        {
            Name = title ? titleName : comboName,
            Id = sizeControl.Id + 900000 + (2 * (rows - 1)) + (title ? 0 : 1),
            Rect = new UiRect(rect.Left, rect.Top - rise, rect.Right, rect.Bottom - rise),
            TooltipId = 0,
            TextId = 0,
        };
    }

    /// <inheritdoc/>
    public bool Shows(UiControl control)
    {
        if (Fixed.Contains(control.Name))
        {
            return true;
        }

        int seat = SeatOf(control.Name);
        if (seat < 1 || seat > Seats)
        {
            return false;
        }

        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return false;
        }

        if (control.Name.Contains("Name Combo Player", StringComparison.Ordinal))
        {
            return true;
        }

        return !_closed[seat]
            && (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal)
                || control.Name.Contains("Color Button Player", StringComparison.Ordinal)
                || control.Name.Contains("Team Button Player", StringComparison.Ordinal));
    }

    /// <inheritdoc/>
    public string? TextOf(UiControl control)
    {
        if (control.Name == AddBotButton)
        {
            return "Add Bot";
        }

        if (control.Name == RemoveBotButton)
        {
            return "Remove Bot";
        }

        if (control.Name == DayCycleTitle)
        {
            return "Day/Night";
        }

        if (control.Name == BiomeTitle)
        {
            return "Biome";
        }

        if (control.Name == MapTypeButton)
        {
            return MapTypePicker.TitleOf(MapType);
        }

        if (control.Name == VariantButton)
        {
            // The game's names: string 34751 Empire Builder, 34750 Action.
            return Variant == GameVariant.Action ? Text(34750, "Action") : Text(34751, "Empire Builder");
        }

        if (control.Name.Contains("Name Label Player", StringComparison.Ordinal))
        {
            return "You";
        }

        if (control.Name == "M-SS Player Label")
        {
            // Says which seats are on show; the mouse wheel moves through the rest.
            return $"Players {_scroll + 1}-{_scroll + VisibleRows} of {Seats}";
        }

        // Only the English have their buildings and citizens wired up so far.
        return control.Name.Contains("Civilization Label Player", StringComparison.Ordinal) ? "English" : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? OptionsOf(UiControl control, out int selected)
    {
        selected = 0;
        if (control.Name == "M-SS Map Size Combo")
        {
            selected = _size;
            return SizeChoices(_size, Players, Globe, MapType, SeatTeams());
        }

        if (control.Name == DifficultyLabel)
        {
            // A drop-down list of the game's own level names (Devin found the slider hard to use).
            selected = Difficulty;
            var levels = new string[DifficultyNames.Length];
            for (int i = 0; i < levels.Length; i++)
            {
                (int id, string fallback) = DifficultyNames[i];
                levels[i] = Strings?.Invoke(id) is { Length: > 0 } name ? name : fallback;
            }

            return levels;
        }

        switch (control.Name)
        {
            case GameTypeCombo:
                selected = Globe ? 1 : 0;
                return new[] { GameTypes[0], GameTypes[1] };
            case StartAgeCombo:
                selected = _startAge;
                return AgeList(0);
            case EndAgeCombo:
                // No earlier than the starting age.
                selected = Math.Max(0, _endAge - _startAge);
                return AgeList(_startAge);
            case PopulationCombo:
                selected = _population;
                return Array.ConvertAll(PopulationLimits, limit => limit > 0 ? limit.ToString(System.Globalization.CultureInfo.InvariantCulture) : "No limit");
            case DayCycleCombo:
                selected = _dayCycle;
                return Array.ConvertAll(DayCycles, minutes => minutes > 0 ? $"Every {minutes} minutes" : "Off");
            case BiomeCombo:
                selected = _biome;
                return Array.ConvertAll(Biomes, biome => biome.Name);
            case SpeedCombo:
                selected = _speed;
                return Array.ConvertAll(SpeedNames, speed => Text(speed.StringId, speed.Fallback));
        }

        int seat = SeatOf(control.Name);
        if (control.Name.Contains("Team Button Player", StringComparison.Ordinal) && seat >= 1 && seat <= Seats)
        {
            // "-" for none, the team numbers, and "?" for a team at random, as the game's tip says.
            selected = _team[seat];
            var teams = new string[TeamCount + 2];
            teams[0] = "-";
            for (int team = 1; team <= TeamCount; team++)
            {
                teams[team] = team.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            teams[TeamCount + 1] = "?";
            return teams;
        }

        if (control.Name.Contains("Civilization Combo Player", StringComparison.Ordinal))
        {
            if (seat < 1 || seat > Seats)
            {
                return null;
            }

            selected = _nation[seat];
            return Nation.ChoiceNames();
        }

        if (seat == 1 && control.Name.Contains("Name Combo", StringComparison.Ordinal))
        {
            selected = Spectate ? 1 : 0;
            return FirstSeatChoices;
        }

        if (seat == 2)
        {
            // A match needs an opponent.
            return new[] { ComputerChoices[0] };
        }

        if (seat > 2 && seat <= Seats)
        {
            selected = _closed[seat] ? 1 : 0;
            return ComputerChoices;
        }

        return null;
    }

    /// <inheritdoc/>
    public int? SliderOf(UiControl control, out int steps)
    {
        steps = DifficultyNames.Length - 1;
        return control.Name == DifficultySlider ? Difficulty : null;
    }

    /// <inheritdoc/>
    public void Slid(UiControl control, int value)
    {
        if (control.Name == DifficultySlider)
        {
            Difficulty = Math.Clamp(value, 0, DifficultyNames.Length - 1);
        }
    }

    /// <inheritdoc/>
    public void Chosen(UiControl control, int index)
    {
        if (control.Name == "M-SS Map Size Combo")
        {
            _size = Math.Clamp(index, 0, Sizes.Length - 1);
            return;
        }

        if (control.Name == DifficultyLabel)
        {
            Difficulty = Math.Clamp(index, 0, DifficultyNames.Length - 1);
            return;
        }

        switch (control.Name)
        {
            case GameTypeCombo:
                Globe = index == 1;
                return;
            case StartAgeCombo:
                _startAge = Math.Clamp(index, 0, AgeNames.Length - 1);
                _endAge = Math.Max(_endAge, _startAge);
                return;
            case EndAgeCombo:
                _endAge = Math.Clamp(_startAge + index, 0, AgeNames.Length - 1);
                return;
            case PopulationCombo:
                _population = Math.Clamp(index, 0, PopulationLimits.Length - 1);
                return;
            case SpeedCombo:
                _speed = Math.Clamp(index, 0, SpeedNames.Length - 1);
                return;
            case DayCycleCombo:
                _dayCycle = Math.Clamp(index, 0, DayCycles.Length - 1);
                return;
            case BiomeCombo:
                _biome = Math.Clamp(index, 0, Biomes.Length - 1);
                return;
        }

        int seat = SeatOf(control.Name);
        if (index < 0 || seat < 1 || seat > Seats)
        {
            return;
        }

        if (control.Name.Contains("Team Button", StringComparison.Ordinal))
        {
            _team[seat] = Math.Clamp(index, 0, TeamCount + 1);
        }
        else if (control.Name.Contains("Civilization Combo", StringComparison.Ordinal))
        {
            _nation[seat] = Nation.ClampChoice(index);
        }
        else if (control.Name.Contains("Name Combo", StringComparison.Ordinal) && seat == 1)
        {
            Spectate = index == 1;
        }
        else if (control.Name.Contains("Name Combo", StringComparison.Ordinal) && seat > 2)
        {
            _closed[seat] = index == 1;
            if (!_closed[seat])
            {
                TakeFreeColor(seat);
            }
        }
        else if (control.Name.Contains("Color Button", StringComparison.Ordinal) && index < Palette.Count)
        {
            // Two players never share a colour: whoever had it gets this seat's old one.
            for (int other = 1; other <= Seats; other++)
            {
                if (other != seat && !_closed[other] && _color[other] == index)
                {
                    _color[other] = _color[seat];
                }
            }

            _color[seat] = index;
        }
    }

    /// <inheritdoc/>
    public bool? CheckedOf(UiControl control) => control.Name switch
    {
        LockTeamsBox => LockTeams,
        WondersBox => WondersForVictory,
        DeathmatchBox => Deathmatch,
        RevealMapBox => RevealMap,
        RecordGameBox => RecordGame,
        _ => null,
    };

    /// <inheritdoc/>
    public void Toggled(UiControl control, bool ticked)
    {
        switch (control.Name)
        {
            case LockTeamsBox:
                LockTeams = ticked;
                break;
            case WondersBox:
                WondersForVictory = ticked;
                break;
            case DeathmatchBox:
                Deathmatch = ticked;
                break;
            case RevealMapBox:
                RevealMap = ticked;
                break;
            case RecordGameBox:
                RecordGame = ticked;
                break;
        }
    }

    /// <summary>The age names from one age on.</summary>
    private string[] AgeList(int from)
    {
        var names = new string[AgeNames.Length - from];
        for (int i = 0; i < names.Length; i++)
        {
            (int id, string fallback) = AgeNames[from + i];
            names[i] = Text(id, fallback);
        }

        return names;
    }

    /// <inheritdoc/>
    public Color? ColorOf(UiControl control)
    {
        int seat = SeatOf(control.Name);
        return seat >= 1 && seat <= Seats && !_closed[seat] ? Palette[_color[seat]] : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Color>? PaletteOf(UiControl control) => Palette;

    /// <inheritdoc/>
    public string? PictureOf(UiControl control, out bool dimmed)
    {
        dimmed = false;
        if (control.Name == VariantPicture)
        {
            // One texture holds both pictures, as the variant buttons of the form cut it:
            // Empire Builder ("Standard") from x 263, Action ("Tournament") from x 12.
            return Variant == GameVariant.Action ? "UI_xLobbyCrownSword_00T#12,12,238,188" : "UI_xLobbyCrownSword_00T#263,12,232,188";
        }

        return control.Name == MapTypePicture ? MapTypePicker.TextureOf(MapType) : null;
    }

    /// <summary>A seat that opens keeps its colour unless someone took it meanwhile.</summary>
    private void TakeFreeColor(int seat)
    {
        var used = new HashSet<int>();
        for (int other = 1; other <= Seats; other++)
        {
            if (other != seat && !_closed[other])
            {
                used.Add(_color[other]);
            }
        }

        for (int step = 0; step < Palette.Count && used.Contains(_color[seat]); step++)
        {
            _color[seat] = (_color[seat] + 1) % Palette.Count;
        }
    }

    /// <summary>A seat control's name without its seat number, such as "M-SS Name Combo Player ".</summary>
    internal static string KindOf(string name) => name[..(name.LastIndexOf("Player ", StringComparison.Ordinal) + 7)];

    /// <summary>The seat number at the end of a name such as "M-SS Name Combo Player 03"; 0 when there is none.</summary>
    internal static int SeatOf(string name)
    {
        int at = name.LastIndexOf("Player ", StringComparison.Ordinal);
        return at >= 0 && int.TryParse(name.AsSpan(at + 7), out int seat) ? seat : 0;
    }

    private static Color[] BuildPalette()
    {
        // Hue in degrees: blue, red, green, yellow, orange, purple, cyan, pink, lime, brown-gold.
        float[] hues = { 220, 0, 125, 52, 28, 275, 185, 320, 85, 38 };
        var colors = new Color[30];
        for (int i = 0; i < hues.Length; i++)
        {
            float hue = hues[i] / 360f;
            bool brown = i == 9;
            colors[i] = Color.FromHsv(hue, brown ? 0.75f : 0.85f, brown ? 0.6f : 0.95f);
            colors[i + 10] = Color.FromHsv(hue, 0.4f, 1f);
            colors[i + 20] = Color.FromHsv(hue, 0.9f, brown ? 0.32f : 0.5f);
        }

        // Three hues give way to the colours no hue can make.
        colors[18] = new Color(0.95f, 0.95f, 0.95f);
        colors[28] = new Color(0.12f, 0.12f, 0.14f);
        colors[19] = new Color(0.6f, 0.62f, 0.66f);
        return colors;
    }
}
