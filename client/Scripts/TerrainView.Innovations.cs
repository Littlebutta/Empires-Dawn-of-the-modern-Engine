using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Innovations, as the game's manual tells it: researched at the armoury, they are "stored for
/// later use as icons at the top left of the screen. When you want to give an Innovation to a
/// type of unit, click on its icon and then click on a unit. All units of that type immediately
/// receive the advantage". A right click gives up the choice.
/// </summary>
public partial class TerrainView
{
    private readonly List<HudButton> _storedButtons = new();
    private readonly List<int> _storedIds = new();
    private int _givingInnovation = -1;

    /// <inheritdoc />
    public IReadOnlyList<HudButton> HudStored
    {
        get
        {
            _storedButtons.Clear();
            _storedIds.Clear();
            if (_world is null || _humanPlayer < 0)
            {
                return _storedButtons;
            }

            foreach ((int research, int count) in _world.GetHeldInnovations(_humanPlayer))
            {
                Research? known = FindKnownResearch(research);
                string name = known?.Name ?? "Innovation";
                string tip = _givingInnovation == research
                    ? $"{name}: now click on a unit of yours to give it to its whole type (right click to cancel)"
                    : $"{name}: click, then click on a unit to give it to all units of that type";
                _storedButtons.Add(new HudButton(0, known?.Icon, name, tip, true, count, _givingInnovation == research ? 1f : -1f));
                _storedIds.Add(research);
            }

            if (_givingInnovation >= 0 && !_storedIds.Contains(_givingInnovation))
            {
                _givingInnovation = -1;
            }

            return _storedButtons;
        }
    }

    /// <inheritdoc />
    public void HudUseStored(int index)
    {
        if (index >= 0 && index < _storedIds.Count)
        {
            _givingInnovation = _givingInnovation == _storedIds[index] ? -1 : _storedIds[index];
            Sounds?.Play("game-select building");
        }
    }

    private Research? FindKnownResearch(int researchId)
    {
        foreach (List<Research> offered in _researchAt.Values)
        {
            Research? found = offered.Find(item => item.Id == researchId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// A left click while an innovation is chosen: gives it to the clicked unit's type. True when
    /// the click was used for that (also when it hit no unit, which gives up the choice).
    /// </summary>
    private bool GiveInnovationAt(Vector2 screenPoint)
    {
        if (_givingInnovation < 0 || _world is null)
        {
            return false;
        }

        int unit = PickUnit(screenPoint, ownOnly: true, othersOnly: false, buildings: false);
        if (unit >= 0)
        {
            _world.Enqueue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.GiveInnovation, new[] { unit }, FixVector2.Zero, _givingInnovation));
            Sounds?.Play("game-rally point");
        }

        _givingInnovation = -1;
        return true;
    }

    /// <summary>The innovation a unit's type has, as a line for the unit box; empty when none.</summary>
    private string InnovationText(int unitId)
    {
        if (_world is null || _world.GetInnovation(_world.GetOwner(unitId), _world.GetTypeId(unitId)) is not { } kind)
        {
            return string.Empty;
        }

        return kind switch
        {
            InnovationKind.Attack => "+50% attack (innovation)",
            InnovationKind.HitPoints => "+50% hit points (innovation)",
            InnovationKind.Range => "+50% range (innovation)",
            InnovationKind.Speed => "+50% speed (innovation)",
            _ => "Half cost (innovation)",
        };
    }
}
