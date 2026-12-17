using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Automated check (--play-tribute, in a match where the human player has an ally): selects the
/// human player's citizens, presses Unit Tribute, lists the allies the action grid then offers,
/// gives half the citizens to the first of them and reports who owns them afterwards.
/// </summary>
public partial class TerrainView
{
    private int _tributeTestTick = -1;
    private int _tributeTestAlly = -1;
    private int[] _tributeTestGiven = Array.Empty<int>();

    public string RunTributeTest()
    {
        if (_world is null || _humanPlayer < 0)
        {
            return "Tribute test: no match is running";
        }

        var citizens = new List<int>();
        for (int id = 0; id < _playUnits.Count && id < _world.UnitCount; id++)
        {
            if (_world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer && !_playUnits[id].Building && _world.IsGatherer(id))
            {
                citizens.Add(id);
            }
        }

        _selected.Clear();
        _selected.AddRange(citizens.GetRange(0, citizens.Count / 2));
        CollectHudButtons();
        int button = _hudActions.FindIndex(action => action is ('T', -1));
        if (button < 0)
        {
            return $"Tribute test: {_selected.Count} citizens selected, no Unit Tribute button (allies: {TributeAllies().Length})";
        }

        string first = $"{_hudButtons[button].Name} on {_hudButtons[button].Control}, picture {_hudButtons[button].Icon ?? "none"}";
        PressActionButton('T', -1);
        CollectHudButtons();
        var offered = new List<string>();
        for (int i = 0; i < _hudActions.Count; i++)
        {
            if (_hudActions[i].Item1 == 'T')
            {
                offered.Add($"{_hudButtons[i].Name} ({_hudActions[i].Item2})");
                if (_tributeTestAlly < 0 && _hudActions[i].Item2 > 0)
                {
                    _tributeTestAlly = _hudActions[i].Item2;
                }
            }
        }

        _tributeTestGiven = _selected.ToArray();
        if (_tributeTestAlly > 0)
        {
            PressActionButton('T', _tributeTestAlly);
            _tributeTestTick = _world.Tick;
        }

        return $"Tribute test: button \"{first}\"; pressed, the grid offers {string.Join(", ", offered)}; gave {_tributeTestGiven.Length} citizens to player {_tributeTestAlly}; {_selected.Count} still selected";
    }

    private void StepTributeTest()
    {
        if (_tributeTestTick < 0 || _world is null || _world.Tick < _tributeTestTick + SimWorld.TicksPerSecond)
        {
            return;
        }

        _tributeTestTick = -1;
        int moved = 0;
        foreach (int id in _tributeTestGiven)
        {
            moved += _world.GetOwner(id) == _tributeTestAlly ? 1 : 0;
        }

        GD.Print($"Tribute test: a second later {moved} of {_tributeTestGiven.Length} belong to player {_tributeTestAlly}; people of player {_humanPlayer}: {_world.GetPopulation(_humanPlayer)}, of player {_tributeTestAlly}: {_world.GetPopulation(_tributeTestAlly)}");
    }
}
