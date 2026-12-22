using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The advance to World War I, as Devin remembers the original: the town centre shows the one
/// advance button, and clicking it asks which world power to join. Only the nations open to the
/// player's present nation are offered (see <see cref="Nation.MayBecome"/>). The question is the
/// original's Civilization Transition window (<see cref="NationChoiceMenu"/>), shown by the menu
/// through <see cref="NationChoiceForm"/>; a plain window of mine stands in when there is none.
/// </summary>
public partial class TerrainView
{
    private Control? _nationChoice;

    /// <summary>
    /// Shows the original's Civilization Transition window for a building's choices; true when it
    /// opened (or another window is in the way), false to show the plain window instead.
    /// </summary>
    public Func<int, IReadOnlyList<NationChoice>, bool>? NationChoiceForm { get; set; }

    /// <summary>Each player's starting nation, for the nations the computer players may join.</summary>
    public IReadOnlyDictionary<int, Nation>? PlayerNations { get; set; }

    /// <summary>The human player's nation; decides which nations the World War I advance offers.</summary>
    public Nation? HumanNation { get; set; }

    /// <summary>The nation choices among a building's researches that the human player may take now.</summary>
    private List<Research> NationChoices(List<Research> researches)
    {
        var found = new List<Research>();
        if (_world is null)
        {
            return found;
        }

        foreach (Research research in researches)
        {
            if (research.Becomes is { } nation && research.FromEpoch == _world.GetEpoch(_humanPlayer)
                && (HumanNation is null || HumanNation.MayBecome(nation)))
            {
                found.Add(research);
            }
        }

        return found;
    }

    private void AddNationChoiceButton(Research sample, HashSet<int> used, int building)
    {
        int place = sample.Slot > 0 ? sample.Slot : 14;
        while (!used.Add(place))
        {
            place++;
        }

        int running = _world!.GetResearchInProgress(building);
        bool advancing = _world.IsAdvancing(_humanPlayer);
        string name = sample.ChoiceName.Length > 0 ? sample.ChoiceName : "Advance to World War I";
        _hudButtons.Add(new HudButton(
            place, sample.ChoiceIcon ?? sample.Icon, name, $"{name} ({CostText(PriceNow(_humanPlayer, sample))}): click to choose the nation you join",
            !advancing && CanAfford(_humanPlayer, PriceNow(_humanPlayer, sample)), advancing ? 1 : 0,
            running > 0 && _researchAt.TryGetValue(_world.GetTypeId(building), out List<Research>? offered) && offered.Exists(item => item.Id == running && item.Becomes is not null)
                ? _world.GetTrainProgressPermille(building) / 1000f
                : -1f)
        {
            Help = sample.Help,
        });
        _hudActions.Add(('n', building));
    }

    /// <summary>Opens the window that asks which nation to join.</summary>
    private void OpenNationChoice(int building)
    {
        CloseNationChoice();
        if (_world is null || _world.IsAdvancing(_humanPlayer) || !_researchAt.TryGetValue(_world.GetTypeId(building), out List<Research>? researches))
        {
            return;
        }

        List<Research> choices = NationChoices(researches);
        if (choices.Count == 0)
        {
            return;
        }

        if (NationChoiceForm is { } form
            && form(building, choices.ConvertAll(choice => new NationChoice(choice, CanAfford(_humanPlayer, PriceNow(_humanPlayer, choice)), NationChoiceTip(choice)))))
        {
            Sounds?.Play("game-select building");
            return;
        }

        var frame = new PanelContainer { Name = "NationChoice" };
        frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.07f, 0.05f, 0.94f),
            BorderColor = new Color(0.7f, 0.58f, 0.3f),
            BorderWidthBottom = 2,
            BorderWidthTop = 2,
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 10,
            ContentMarginBottom = 12,
        });
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        frame.AddChild(column);
        var title = new Label { Text = "Which world power will you join?", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeColorOverride("font_color", new Color(1f, 0.86f, 0.45f));
        column.AddChild(title);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        column.AddChild(row);
        foreach (Research choice in choices)
        {
            Research picked = choice;
            var button = new Button
            {
                Text = choice.Becomes!.Name,
                IconAlignment = HorizontalAlignment.Center,
                VerticalIconAlignment = VerticalAlignment.Top,
                ExpandIcon = true,
                CustomMinimumSize = new Vector2(150f, 120f),
                ClipText = true,
                Disabled = !CanAfford(_humanPlayer, PriceNow(_humanPlayer, choice)),
                TooltipText = $"{choice.Name} ({CostText(PriceNow(_humanPlayer, choice))})",
            };
            if (choice.Icon is not null && _textureLoader?.Invoke(choice.Icon) is { } picture)
            {
                button.Icon = picture;
            }

            button.AddThemeConstantOverride("icon_max_width", 96);
            button.Pressed += () =>
            {
                ChooseNation(building, picked);
                Sounds?.Play("game-rally point");
            };
            row.AddChild(button);
        }

        var cancel = new Button { Text = "Cancel" };
        cancel.Pressed += CloseNationChoice;
        column.AddChild(cancel);
        // Over the map and the bar, in the middle of the window whatever its size.
        var middle = new CenterContainer { Name = "NationChoice", MouseFilter = Control.MouseFilterEnum.Ignore };
        middle.AddChild(frame);
        frame.Name = "NationChoiceFrame";
        _container.AddChild(middle);
        middle.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _nationChoice = middle;
        Sounds?.Play("game-select building");
    }

    /// <summary>The words on a nation's button: the advance, its price now and (with Advanced Help on) the game's help for it.</summary>
    private string NationChoiceTip(Research choice)
    {
        string tip = $"{choice.Name} ({CostText(PriceNow(_humanPlayer, choice))})";
        return GameSettings.AdvancedHelp && choice.Help.Length > 0 ? $"{tip}\n{OriginalMenu.PlainText(choice.Help)}" : tip;
    }

    /// <summary>The human player picked the nation to join: the building starts the advance that leads there.</summary>
    public void ChooseNation(int building, Research choice)
    {
        CloseNationChoice();
        if (_world is null || !_world.IsAlive(building))
        {
            return;
        }

        _humanAdvance = choice;
        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Research, new[] { building }, FixVector2.Zero, choice.Id));
    }

    private void CloseNationChoice()
    {
        _nationChoice?.QueueFree();
        _nationChoice = null;
    }

    /// <summary>Automated check: whether the human player is advancing, to which nation, and whether the match is paused.</summary>
    public string NationChoiceCheck() =>
        _world is null
            ? "no match"
            : $"advancing {_world.IsAdvancing(_humanPlayer)} to {_humanAdvance?.Becomes?.Name ?? "no nation"}, match {(Paused ? "paused" : "running")}";

    /// <summary>Automated check: the human player is put in the last medieval epoch and the town centre's nation choice is opened. Returns a one-line summary.</summary>
    public string RunNationChoiceTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Nation choice test: no match is running";
        }

        _world.SetEpoch(_humanPlayer, FirstEpoch + 2);
        foreach (ResourceKind kind in new[] { ResourceKind.Wood, ResourceKind.Stone, ResourceKind.Food, ResourceKind.Gold })
        {
            _world.AddToStockpile(_humanPlayer, kind, 5000);
        }

        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer && _researchAt.TryGetValue(_world.GetTypeId(id), out List<Research>? researches)
                && NationChoices(researches) is { Count: > 0 } choices)
            {
                _selected.Clear();
                _selected.Add(id);
                OpenNationChoice(id);
                var names = choices.ConvertAll(choice => choice.Becomes!.Name);
                var nextIcons = new SortedSet<string>();
                foreach (List<Research> offered in _researchAt.Values)
                {
                    foreach (Research research in offered)
                    {
                        if (research.Becomes is null && research.FromEpoch == 8)
                        {
                            nextIcons.Add(research.Icon ?? "none");
                        }
                    }
                }

                return $"Nation choice test: {HumanNation?.Name ?? "?"} may join {string.Join(", ", names)}; World War II advance pictures: {string.Join(", ", nextIcons)}";
            }
        }

        return "Nation choice test: no town centre offers a nation choice";
    }
}
