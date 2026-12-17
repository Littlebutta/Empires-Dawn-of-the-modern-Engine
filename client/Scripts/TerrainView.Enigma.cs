using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Germany's Enigma Machine: "Receive coded intelligence about the economic and military output
/// of your enemies. At your Town Centre, you can review graphs prepared from this vital
/// information." The Town Centre gets the game's two buttons ("CivPow-Army Size" and
/// "CivPow-Economy Size"), and each opens the game's in-game graph: the form's "SRM InGame Army
/// Graph" with a row for each player beside it ("SRM InGame Player01" to 16) and its "Next
/// Graph" button, laid out where the form puts them.
///
/// What the two lines measure is MY READING of the names (no table says): the army's size is
/// the population its fighting units take, the economy's size is the number of citizens. The
/// player's own line is drawn too, for comparison. A Close button is added (the form has none).
/// </summary>
public partial class TerrainView
{
    private const string ArmyGraphActionName = "CivPow-Army Size";
    private const string EconomyGraphActionName = "CivPow-Economy Size";

    /// <summary>Seconds of the match between two points of the graphs.</summary>
    private const int EnigmaSampleSeconds = 5;

    /// <summary>The most points kept; when full, every other point goes and the pace halves.</summary>
    private const int EnigmaMostSamples = 720;

    private readonly List<int> _enigmaTicks = new();
    private readonly SortedDictionary<int, List<(int Army, int Economy)>> _enigmaLines = new();
    private int _enigmaEvery = EnigmaSampleSeconds * SimWorld.TicksPerSecond;
    private int _enigmaNextTick;
    private EnigmaGraphPanel? _enigmaPanel;

    /// <summary>Once a tick: every few seconds, notes each player's army and economy for the graphs.</summary>
    private void StepEnigma()
    {
        if (_world is null || _world.Tick < _enigmaNextTick)
        {
            return;
        }

        _enigmaNextTick = _world.Tick + _enigmaEvery;
        var now = new SortedDictionary<int, (int Army, int Economy)>();
        for (int id = 0; id < _world.UnitCount && id < _playUnits.Count; id++)
        {
            if (!_world.IsAlive(id) || _playUnits[id].Building)
            {
                continue;
            }

            int owner = _world.GetOwner(id);
            if (owner <= SimWorld.NeutralPlayer || (PlayerNations is not null && PlayerNations.TryGetValue(owner, out Nation? nation) && nation.IsHerd))
            {
                continue;
            }

            (int army, int economy) = now.TryGetValue(owner, out (int Army, int Economy) so) ? so : (0, 0);
            if (_world.IsGatherer(id))
            {
                economy++;
            }
            else if (_world.GetAttackDamage(id) > 0)
            {
                army += Math.Max(1, _world.GetPopulationCost(_world.GetTypeId(id)));
            }

            now[owner] = (army, economy);
        }

        foreach (int player in now.Keys)
        {
            if (!_enigmaLines.ContainsKey(player))
            {
                // A player first seen now had nothing before.
                var line = new List<(int Army, int Economy)>();
                for (int i = 0; i < _enigmaTicks.Count; i++)
                {
                    line.Add((0, 0));
                }

                _enigmaLines[player] = line;
            }
        }

        _enigmaTicks.Add(_world.Tick);
        foreach ((int player, List<(int Army, int Economy)> line) in _enigmaLines)
        {
            line.Add(now.TryGetValue(player, out (int Army, int Economy) value) ? value : (0, 0));
        }

        if (_enigmaTicks.Count > EnigmaMostSamples)
        {
            // A long match: keep every other point and note half as often from here on.
            for (int i = _enigmaTicks.Count - 2; i >= 1; i -= 2)
            {
                _enigmaTicks.RemoveAt(i);
                foreach (List<(int Army, int Economy)> line in _enigmaLines.Values)
                {
                    line.RemoveAt(i);
                }
            }

            _enigmaEvery *= 2;
        }
    }

    private void ResetEnigma()
    {
        CloseEnigmaGraph();
        _enigmaTicks.Clear();
        _enigmaLines.Clear();
        _enigmaEvery = EnigmaSampleSeconds * SimWorld.TicksPerSecond;
        _enigmaNextTick = 0;
    }

    /// <summary>True for a finished Town Centre of the human player while that player has the Enigma Machine.</summary>
    private bool OffersEnigma(int building) =>
        _world is not null && _world.IsAlive(building) && _world.GetOwner(building) == _humanPlayer && !_world.IsUnderConstruction(building)
        && _world.HasPower(_humanPlayer, CivPowers.Enigma)
        && _typeNames.TryGetValue(_world.GetTypeId(building), out string? name) && name.Contains("Town Center", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Town Centre's two Enigma buttons, on the places the game's button table gives them.</summary>
    private void AddEnigmaButtons(int building, HashSet<int> used)
    {
        if (!OffersEnigma(building))
        {
            return;
        }

        (string Action, int Economy, int NameId, string Name, string Use, int Place)[] buttons =
        {
            (ArmyGraphActionName, 0, 7416, "Enigma Machine (Military)", "View the military strength of all other civilizations.", 36),
            (EconomyGraphActionName, 1, 7417, "Enigma Machine (Economy)", "View the economic output of all other civilizations.", 37),
        };
        foreach ((string action, int economy, int nameId, string fallback, string use, int place) in buttons)
        {
            (string? icon, int slot) = ActionButtonLookup?.Invoke(action) ?? (null, 0);
            slot = slot > 0 ? slot : place;
            while (!used.Add(slot))
            {
                slot++;
            }

            string name = GameText(nameId, fallback);
            bool shown = _enigmaPanel is not null && _enigmaPanel.Economy == (economy == 1);
            _hudButtons.Add(new HudButton(slot, icon, name, $"{name}: {use}", true, 0, shown ? 1f : -1f)
            {
                Help = use,
            });
            _hudActions.Add(('E', economy));
        }
    }

    /// <summary>A press on an Enigma button: its graph opens, or closes when it is the one showing.</summary>
    private void PressEnigmaButton(int economy)
    {
        bool wanted = economy == 1;
        if (_enigmaPanel is not null && _enigmaPanel.Economy == wanted)
        {
            CloseEnigmaGraph();
        }
        else
        {
            OpenEnigmaGraph(wanted);
        }

        Sounds?.Play("game-select building");
    }

    private void OpenEnigmaGraph(bool economy)
    {
        if (_world is null)
        {
            return;
        }

        if (_enigmaPanel is null)
        {
            _enigmaPanel = new EnigmaGraphPanel(this) { Name = "EnigmaGraph" };
            _container.AddChild(_enigmaPanel);
            _enigmaPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }

        _enigmaPanel.Economy = economy;
        _enigmaPanel.QueueRedraw();
    }

    private void CloseEnigmaGraph()
    {
        _enigmaPanel?.QueueFree();
        _enigmaPanel = null;
    }

    /// <summary>What the graph panel draws: the title, the times, and each player's name, colour and line.</summary>
    private (string Title, IReadOnlyList<int> Ticks, List<(string Name, Color Colour, List<int> Values)> Lines) EnigmaGraphData(bool economy)
    {
        var lines = new List<(string Name, Color Colour, List<int> Values)>();
        foreach ((int player, List<(int Army, int Economy)> line) in _enigmaLines)
        {
            var values = new List<int>(line.Count);
            foreach ((int army, int size) in line)
            {
                values.Add(economy ? size : army);
            }

            string name = player == _humanPlayer ? "You" : NameOfPlayer(player);
            if (_world is not null && _world.IsDefeated(player))
            {
                name += " (defeated)";
            }

            lines.Add((name, TeamColor(player), values));
        }

        string title = economy ? GameText(7417, "Enigma Machine (Economy)") : GameText(7416, "Enigma Machine (Military)");
        return (title, _enigmaTicks, lines);
    }

    /// <summary>
    /// The in-game graph, drawn over the map where the game's main form puts its "SRM InGame"
    /// controls (all as shares of the window): the graph from 0.3125 to 0.96875 across and
    /// 0.0708 to 0.6667 down, a row for each player at its left, "Next Graph" under it.
    /// </summary>
    private sealed partial class EnigmaGraphPanel : Control
    {
        private static readonly Rect2 GraphShare = new(0.3125f, 0.07083333f, 0.96875f - 0.3125f, 0.6666667f - 0.07083333f);
        private static readonly Rect2 NextShare = new(0.566875f, 0.6666667f, 0.714375f - 0.566875f, 0.6933333f - 0.6666667f);
        private const float RowTop = 0.09583333f;
        private const float RowStep = 0.0375f;
        private const float RowHeight = 0.02916667f;
        private const float RowRight = 0.3125f;
        private const int MostRows = 16;

        private readonly TerrainView _view;
        private readonly Button _next;
        private readonly Button _close;
        private double _sinceDrawn;

        public EnigmaGraphPanel(TerrainView view)
        {
            _view = view;
            MouseFilter = MouseFilterEnum.Ignore;
            _next = new Button { Text = view.GameText(31275, "Next Graph"), Name = "NextGraph", FocusMode = FocusModeEnum.None };
            _next.Pressed += () =>
            {
                Economy = !Economy;
                QueueRedraw();
            };
            AddChild(_next);
            _close = new Button { Text = "Close", Name = "CloseGraph", FocusMode = FocusModeEnum.None };
            _close.Pressed += view.CloseEnigmaGraph;
            AddChild(_close);
            Resized += PlaceButtons;
        }

        /// <summary>True while the economy graph shows; false for the army graph.</summary>
        public bool Economy { get; set; }

        public override void _Ready() => PlaceButtons();

        private void PlaceButtons()
        {
            Vector2 size = Size;
            _next.Position = new Vector2(NextShare.Position.X * size.X, NextShare.Position.Y * size.Y + 4f);
            _next.Size = new Vector2(NextShare.Size.X * size.X, Math.Max(26f, NextShare.Size.Y * size.Y));
            _close.Position = _next.Position + new Vector2(_next.Size.X + 12f, 0f);
            _close.Size = new Vector2(_next.Size.X * 0.6f, _next.Size.Y);
        }

        public override void _Process(double delta)
        {
            // New points arrive every few seconds.
            _sinceDrawn += delta;
            if (_sinceDrawn >= 0.5)
            {
                _sinceDrawn = 0.0;
                QueueRedraw();
            }
        }

        public override void _Input(InputEvent @event)
        {
            if (@event is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                GetViewport().SetInputAsHandled();
                _view.CloseEnigmaGraph();
            }
        }

        public override void _Draw()
        {
            (string title, IReadOnlyList<int> ticks, List<(string Name, Color Colour, List<int> Values)> lines) = _view.EnigmaGraphData(Economy);
            Vector2 size = Size;
            Font font = GetThemeDefaultFont();
            int fontSize = Math.Clamp((int)(size.Y * 0.02f), 12, 22);
            var graph = new Rect2(GraphShare.Position * size, GraphShare.Size * size);
            var ink = new Color(1f, 0.86f, 0.45f);
            var paper = new Color(0.05f, 0.05f, 0.04f, 0.9f);

            // The players' rows, each in its colour, and the title over them, on paper of their own.
            int rows = Math.Min(lines.Count, MostRows);
            float rowsEnd = Math.Max(RowTop + (rows * RowStep), RowTop + RowStep) * size.Y;
            DrawRect(new Rect2(0f, graph.Position.Y, (RowRight * size.X) - 2f, rowsEnd - graph.Position.Y), paper);
            DrawString(font, new Vector2(8f, (GraphShare.Position.Y * size.Y) + fontSize), title, HorizontalAlignment.Left, (RowRight * size.X) - 12f, fontSize, ink);
            for (int row = 0; row < lines.Count && row < MostRows; row++)
            {
                var box = new Rect2(0f, (RowTop + (row * RowStep)) * size.Y, RowRight * size.X - 6f, RowHeight * size.Y);
                Color colour = lines[row].Colour;
                DrawRect(box, new Color(colour.R, colour.G, colour.B, 0.85f));
                DrawRect(box, new Color(0f, 0f, 0f, 0.8f), false, 1f);
                int last = lines[row].Values.Count > 0 ? lines[row].Values[^1] : 0;
                Color text = colour.Luminance > 0.55f ? Colors.Black : Colors.White;
                float baseline = box.Position.Y + ((box.Size.Y + fontSize) * 0.5f) - 2f;
                DrawString(font, new Vector2(box.Position.X + 8f, baseline), lines[row].Name, HorizontalAlignment.Left, box.Size.X - 70f, fontSize, text);
                DrawString(font, new Vector2(box.Position.X, baseline), last.ToString(System.Globalization.CultureInfo.InvariantCulture), HorizontalAlignment.Right, box.Size.X - 8f, fontSize, text);
            }

            // The graph: paper, a frame, four level lines with their numbers, the times along the foot.
            DrawRect(graph, paper);
            DrawRect(graph, ink, false, 2f);
            int most = 1;
            foreach ((_, _, List<int> values) in lines)
            {
                foreach (int value in values)
                {
                    most = Math.Max(most, value);
                }
            }

            int top = NiceTop(most);
            var faint = new Color(ink.R, ink.G, ink.B, 0.25f);
            for (int level = 1; level <= 4; level++)
            {
                float y = graph.End.Y - (graph.Size.Y * level / 4f);
                if (level < 4)
                {
                    DrawLine(new Vector2(graph.Position.X, y), new Vector2(graph.End.X, y), faint, 1f);
                }

                DrawString(font, new Vector2(graph.Position.X + 6f, y + fontSize + 2f), (top * level / 4).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    HorizontalAlignment.Left, 80f, fontSize, ink);
            }

            if (ticks.Count == 0)
            {
                return;
            }

            int firstTick = ticks[0];
            int span = Math.Max(1, ticks[^1] - firstTick);
            DrawString(font, new Vector2(graph.Position.X, graph.End.Y - 6f), Clock(ticks[^1]), HorizontalAlignment.Right, graph.Size.X - 8f, fontSize, ink);
            foreach ((_, Color colour, List<int> values) in lines)
            {
                if (values.Count == 0)
                {
                    continue;
                }

                var points = new Vector2[Math.Max(2, values.Count)];
                for (int i = 0; i < values.Count; i++)
                {
                    float x = graph.Position.X + (graph.Size.X * (ticks[i] - firstTick) / span);
                    float y = graph.End.Y - (graph.Size.Y * Math.Min(values[i], top) / top);
                    points[i] = new Vector2(x, y);
                }

                if (values.Count == 1)
                {
                    points[0] = new Vector2(graph.Position.X, points[0].Y);
                    points[1] = new Vector2(graph.End.X, points[0].Y);
                }

                // A dark line under the coloured one keeps dark colours readable on the paper.
                DrawPolyline(points, new Color(0f, 0f, 0f, 0.6f), 4f, true);
                DrawPolyline(points, colour, 2f, true);
            }
        }

        /// <summary>A round number at or above the greatest value, for the top of the graph.</summary>
        private static int NiceTop(int most)
        {
            int step = 4;
            while (step < most)
            {
                step = step < 20 ? step + 4 : step < 100 ? step + 20 : step < 1000 ? step + 100 : step + 1000;
            }

            return step;
        }

        private static string Clock(int tick)
        {
            int seconds = tick / SimWorld.TicksPerSecond;
            return $"{seconds / 60}:{seconds % 60:00}";
        }
    }

    /// <summary>
    /// Automated check (--play-enigma, with --play-research --play-epoch=7,Germany): once the
    /// human player has the Enigma Machine, selects its Town Centre, reports the two buttons,
    /// opens the army graph (the economy graph with --play-enigma=economy), and then reports each player's numbers every half minute.
    /// </summary>
    public string RunEnigmaTest(bool economy = false)
    {
        _enigmaTestEconomy = economy;
        if (_world is null || _humanPlayer < 0)
        {
            return "Enigma test: no match is running";
        }

        _enigmaTestWanted = true;
        return "Enigma test: waiting for a Town Centre with the Enigma Machine";
    }

    private bool _enigmaTestWanted;
    private bool _enigmaTestEconomy;
    private int _enigmaTestOpened = -1;
    private int _enigmaTestReports;

    private void StepEnigmaTest()
    {
        if (!_enigmaTestWanted || _world is null)
        {
            return;
        }

        if (_enigmaTestOpened < 0)
        {
            if (_world.Tick % SimWorld.TicksPerSecond != 0)
            {
                return;
            }

            int centre = -1;
            for (int id = 0; id < _playUnits.Count && centre < 0; id++)
            {
                if (OffersEnigma(id))
                {
                    centre = id;
                }
            }

            if (centre < 0)
            {
                return;
            }

            _selected.Clear();
            _selected.Add(centre);
            CollectHudButtons();
            var found = new List<string>();
            for (int i = 0; i < _hudButtons.Count && i < _hudActions.Count; i++)
            {
                if (_hudActions[i].Kind == 'E')
                {
                    found.Add($"'{_hudButtons[i].Name}' place {_hudButtons[i].Slot} picture {_hudButtons[i].Icon ?? "none"}");
                }
            }

            OpenEnigmaGraph(_enigmaTestEconomy);
            _enigmaTestOpened = _world.Tick;
            GD.Print($"Enigma test at {_world.Tick / SimWorld.TicksPerSecond} s: Town Centre {centre} offers {found.Count} buttons: {string.Join("; ", found)}");
            return;
        }

        if (_enigmaTestReports >= 4 || _world.Tick < _enigmaTestOpened + ((_enigmaTestReports + 1) * 30 * SimWorld.TicksPerSecond))
        {
            return;
        }

        _enigmaTestReports++;
        var parts = new List<string>();
        foreach ((int player, List<(int Army, int Economy)> line) in _enigmaLines)
        {
            parts.Add($"{(player == _humanPlayer ? "You" : NameOfPlayer(player))}: army {line[^1].Army}, economy {line[^1].Economy}");
        }

        GD.Print($"Enigma test at {_world.Tick / SimWorld.TicksPerSecond} s: {_enigmaTicks.Count} points; {string.Join("; ", parts)}; graph {(_enigmaPanel is null ? "closed" : _enigmaPanel.Economy ? "economy" : "army")}");
    }
}
