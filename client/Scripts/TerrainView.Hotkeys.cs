using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The original's keyboard shortcuts, from its own tables. Every button on the bar that comes
/// from the technology table has its own key there (+200: B for the Barracks, K for the Knight,
/// E for Heal), and Empires_DMW.exe adds it for each button on the bar, alone and with Shift
/// (0x76c3xx), so Shift trains five as a Shift click does. The keys that work everywhere come from
/// <c>db/dbuihotkey.dat</c>: the groups, idle citizens and soldiers, buildings by kind, the
/// behaviours, the camera, the flare, the alliance screen and the aircraft.
/// </summary>
public partial class TerrainView
{
    /// <summary>The game's numbers for the commands of <c>db/dbuihotkey.dat</c> that the match carries out.</summary>
    private enum HotkeyCommand
    {
        SelectGroup1 = 28,
        AddToGroup1 = 38,
        CreateGroup1 = 48,
        SelectAndCentreGroup1 = 58,
        TownCentreSelect = 68,
        CitizenSelect = 69,
        CitizenAddSelect = 70,
        IdleMilitarySelect = 72,
        IdleMilitaryAddSelect = 73,
        Flare = 89,
        AllIdleCitizens = 98,
        AllIdleMilitary = 99,
        BarracksSelect = 103,
        SiegeWorkshopSelect = 104,
        DockSelect = 105,
        TankFactorySelect = 106,
        GranarySelect = 107,
        SettlementSelect = 108,
        AirportSelect = 109,
        StableSelect = 110,
        TempleSelect = 111,
        NextPlayerEvent = 112,
        CameraCentre = 114,
        BomberSelect = 117,
        BomberAllSelect = 118,
        AtomicBomberSelect = 119,
        Scout = 131,
        StandGround = 132,
        Aggressive = 133,
        FighterSelect = 152,
        FighterAllSelect = 153,
        UniversitySelect = 158,
        ArmorySelect = 159,
        FortressSelect = 160,
        MissileBaseSelect = 161,
        ParatrooperSelect = 163,
        ParatrooperAllSelect = 164,
        AtomicBomberAllSelect = 165,
        HouseSelect = 166,
        AlliancesAndTribute = 167,
        HeroSelect = 168,
        Guard = 169,
        AttackMove = 172,
        SpecialActionCast = 173,
        WonderSelect = 174,
    }

    /// <summary>The families of the object table that the aircraft keys pick (dbfamily: 5 Aircraft, 24 Aircraft Carrier Fighter, 20 Bomber, 42 Atomic Bomber, 8 Hero).</summary>
    private const int FighterFamily = 5;
    private const int CarrierFighterFamily = 24;
    private const int BomberFamily = 20;
    private const int AtomicBomberFamily = 42;
    private const int HeroFamily = 8;

    /// <summary>The camera of a match as it starts (and as Home puts it back): its distance, turn and tilt.</summary>
    private const float PlayCameraDistance = 32f;
    private const float PlayCameraYaw = 0.6f;
    private const float PlayCameraPitch = 0.75f;

    /// <summary>How many places of things that happened Space remembers, and how long a press stays part of one run back through them.</summary>
    private const int EventsKept = 10;
    private const ulong EventRunMilliseconds = 4000;

    /// <summary>The keys that work everywhere (<c>db/dbuihotkey.dat</c>), in the table's order; empty without the table.</summary>
    public IReadOnlyList<UiHotkey> GlobalHotkeys { get; set; } = Array.Empty<UiHotkey>();

    /// <summary>
    /// The player's keys, as the Customize Hotkeys screen leaves them: the keys that work
    /// everywhere and the buttons' keys of each nation. Null uses the tables' keys as they are.
    /// </summary>
    public HotkeyProfile? Hotkeys { get; set; }

    /// <summary>
    /// The civilization number of the player here (see <see cref="Nation.CivilizationId"/>), whose
    /// keys the bar's buttons use: the nation they started as, then the one they joined at World
    /// War I. 0 when there is none (a spectator), which has only the keys that work everywhere.
    /// </summary>
    public int HumanCivilization =>
        (_humanNation ?? (PlayerNations is not null && PlayerNations.TryGetValue(_humanPlayer, out Nation? nation) ? nation : null))?.CivilizationId ?? 0;

    /// <summary>The key of a technology entry's button by the entry's number (a DirectInput code); 0 for none.</summary>
    public Func<int, int>? TechKeyLookup { get; set; }

    /// <summary>The key of a technology entry's button by the entry's name ("ACTION - Stop" has Y); 0 for none.</summary>
    public Func<string, int>? ActionKeyLookup { get; set; }

    /// <summary>Raised when the player asks for the Alliance and Tribute screen by its key (Alt+T).</summary>
    public event Action? DiplomacyRequested;

    /// <summary>True while a window is open over the match (the game menu, Alliance and Tribute); the match's keys wait.</summary>
    public Func<bool>? WindowOpen { get; set; }

    private int _lastIdleSoldier = -1;
    private readonly Dictionary<HotkeyCommand, int> _lastPicked = new();
    private readonly List<(Vector2 Tile, int Tick)> _eventPlaces = new();
    private int _eventStep;
    private ulong _lastEventPress;

    /// <summary>How many keys were used this match (from the tables), for the automated checks.</summary>
    private int _hotkeysUsed;

    private int TechKey(int techId) => techId > 0 ? TechKeyLookup?.Invoke(techId) ?? 0 : 0;

    private int ActionKey(string entryName) => ActionKeyLookup?.Invoke(entryName) ?? 0;

    /// <summary>The key of a nation power's button: its technology entry's (M for Meteorology, S for the Field Report, B for Bombardment).</summary>
    private int PowerKey(PowerKind power) => power == PowerKind.Paratroopers
        ? ActionKey("ACTION - Paratroop Drop")
        : TechKey(PowerEntryLookup?.Invoke(power, _humanNation) ?? -1);

    /// <summary>
    /// The key of one of the table's commands as the game writes it in its tips, such as "(Tab)" for
    /// "Citizen Select"; empty when the table has no key for it. <paramref name="group"/> is the set
    /// of keys the game's strings name (<c>/hk1[Scout]</c>), or -1 for any.
    /// </summary>
    public string KeyText(string commandName, int group = -1)
    {
        foreach (UiHotkey row in GlobalHotkeys)
        {
            if ((group < 0 || row.Group == group) && row.Name.Equals(commandName, StringComparison.OrdinalIgnoreCase))
            {
                HotkeyBinding key = BindingOf(row);
                if (!key.IsNone)
                {
                    return DirectInputKeys.Text(key);
                }
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The key of one of the table's commands now: a fixed one's own, the others' from the
    /// player's profile for their nation (none when they have none, or lost theirs to another).
    /// </summary>
    private HotkeyBinding BindingOf(UiHotkey row)
    {
        if (row.Fixed || Hotkeys is null)
        {
            return row.Key > 0 ? HotkeyBinding.Of(row) : default;
        }

        return Hotkeys.TryGetKey(HumanCivilization, row.Group, row.Name, out HotkeyBinding key) ? key : default;
    }

    /// <summary>Puts the keys in place of a game string's key codes (<c>/hk0[Flare]</c>); "/hotkey" takes <paramref name="buttonKey"/>.</summary>
    private string WithKeys(string text, int buttonKey = 0)
    {
        if (!text.Contains("/h", StringComparison.Ordinal))
        {
            return text;
        }

        text = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"/hk(\d+)\[([^\]]*)\]",
            match => KeyText(match.Groups[2].Value, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)));
        return text.Replace("/hotkey", DirectInputKeys.Text(buttonKey), StringComparison.Ordinal);
    }

    /// <summary>Forgets the last match's key state.</summary>
    private void ResetHotkeys()
    {
        _lastIdleSoldier = -1;
        _lastPicked.Clear();
        _eventPlaces.Clear();
        _eventStep = 0;
        _hotkeysUsed = 0;
    }

    /// <summary>
    /// A key pressed over the match: first the key of a button on the bar (alone or with Shift),
    /// then the keys that work everywhere. True when the key was taken.
    /// </summary>
    private bool UseHotkey(InputEventKey key)
    {
        int code = DirectInputKeys.Of(key);
        if (_world is null || code <= 0)
        {
            return false;
        }

        if (!key.CtrlPressed && !key.AltPressed && !PlayingBack && PressButtonKey(code))
        {
            _hotkeysUsed++;
            return true;
        }

        foreach (UiHotkey row in GlobalHotkeys)
        {
            HotkeyBinding binding = BindingOf(row);
            if (binding.Key == code && binding.WithControl == key.CtrlPressed && binding.WithAlt == key.AltPressed && binding.WithShift == key.ShiftPressed
                && RunHotkey((HotkeyCommand)row.Command))
            {
                _hotkeysUsed++;
                return true;
            }
        }

        return false;
    }

    /// <summary>Presses the bar's button whose key this is, as a click does; a greyed button takes the key and does nothing.</summary>
    private bool PressButtonKey(int code)
    {
        if (_selected.Count == 0 || _humanPlayer < 0)
        {
            return false;
        }

        CollectHudButtons();
        for (int i = 0; i < _hudButtons.Count; i++)
        {
            if (_hudButtons[i].Key != code)
            {
                continue;
            }

            if (_hudButtons[i].Enabled)
            {
                PressHudButton(i);
            }

            return true;
        }

        return false;
    }

    /// <summary>Carries out one of the table's commands; false for one the match does not have (or that has nothing to do now).</summary>
    private bool RunHotkey(HotkeyCommand command)
    {
        if (_world is null || _humanPlayer < 0)
        {
            return false;
        }

        int number = (int)command;
        if (number is >= (int)HotkeyCommand.SelectGroup1 and < (int)HotkeyCommand.SelectGroup1 + 40)
        {
            // Group 1 to 10 on the keys 1 to 0: select, add to, make, select and look at.
            int place = (number - (int)HotkeyCommand.SelectGroup1) % 10;
            int digit = (place + 1) % 10;
            switch ((number - (int)HotkeyCommand.SelectGroup1) / 10)
            {
                case 0:
                    SelectGroup(digit, centre: false);
                    break;
                case 1:
                    AddToGroup(digit);
                    break;
                case 2:
                    _groups[digit] = new List<int>(_selected);
                    break;
                default:
                    SelectGroup(digit, centre: true);
                    break;
            }

            return true;
        }

        if (PlayingBack && command is not (HotkeyCommand.CameraCentre or HotkeyCommand.NextPlayerEvent))
        {
            // A recorded game is only watched.
            return false;
        }

        switch (command)
        {
            case HotkeyCommand.CitizenSelect:
                return HudSelectIdleCitizen();
            case HotkeyCommand.CitizenAddSelect:
                return PickNext(ref _lastIdleCitizen, IsIdleCitizen, add: true);
            case HotkeyCommand.IdleMilitarySelect:
                return PickNext(ref _lastIdleSoldier, IsIdleSoldier, add: false);
            case HotkeyCommand.IdleMilitaryAddSelect:
                return PickNext(ref _lastIdleSoldier, IsIdleSoldier, add: true);
            case HotkeyCommand.AllIdleCitizens:
                return SelectAll(IsIdleCitizen);
            case HotkeyCommand.AllIdleMilitary:
                return SelectAll(IsIdleSoldier);
            case HotkeyCommand.TownCentreSelect:
                return PickKind(command, id => NamedLike(id, "Town Center", "Capitol"));
            case HotkeyCommand.BarracksSelect:
                return PickKind(command, id => NamedLike(id, "Barracks"));
            case HotkeyCommand.SiegeWorkshopSelect:
                return PickKind(command, id => NamedLike(id, "Siege Workshop"));
            case HotkeyCommand.DockSelect:
                return PickKind(command, id => NamedLike(id, "Dock"));
            case HotkeyCommand.TankFactorySelect:
                return PickKind(command, id => NamedLike(id, "Tank Factory"));
            case HotkeyCommand.GranarySelect:
                return PickKind(command, id => NamedLike(id, "Granary"));
            case HotkeyCommand.SettlementSelect:
                return PickKind(command, id => NamedLike(id, "Settlement"));
            case HotkeyCommand.AirportSelect:
                return PickKind(command, id => NamedLike(id, "Airport"));
            case HotkeyCommand.StableSelect:
                return PickKind(command, id => NamedLike(id, "Stable"));
            case HotkeyCommand.TempleSelect:
                return PickKind(command, id => NamedLike(id, "Temple"));
            case HotkeyCommand.UniversitySelect:
                return PickKind(command, id => NamedLike(id, "University"));
            case HotkeyCommand.ArmorySelect:
                return PickKind(command, id => NamedLike(id, "Armory"));
            case HotkeyCommand.FortressSelect:
                return PickKind(command, id => NamedLike(id, "Fortress"));
            case HotkeyCommand.MissileBaseSelect:
                return PickKind(command, id => NamedLike(id, "Missile Base"));
            case HotkeyCommand.HouseSelect:
                return PickKind(command, id => NamedLike(id, "House"));
            case HotkeyCommand.WonderSelect:
                return PickKind(command, id => _playUnits[id].Building && _wonderTypes.Contains(_world.GetTypeId(id)));
            case HotkeyCommand.FighterSelect:
            case HotkeyCommand.FighterAllSelect:
                return PickAircraft(HotkeyCommand.FighterSelect, command == HotkeyCommand.FighterAllSelect, id => FamilyOf(id) is FighterFamily or CarrierFighterFamily);
            case HotkeyCommand.BomberSelect:
            case HotkeyCommand.BomberAllSelect:
                return PickAircraft(HotkeyCommand.BomberSelect, command == HotkeyCommand.BomberAllSelect, id => FamilyOf(id) == BomberFamily && !_world.HasParatroopers(id));
            case HotkeyCommand.AtomicBomberSelect:
            case HotkeyCommand.AtomicBomberAllSelect:
                return PickAircraft(HotkeyCommand.AtomicBomberSelect, command == HotkeyCommand.AtomicBomberAllSelect, id => FamilyOf(id) == AtomicBomberFamily);
            case HotkeyCommand.ParatrooperSelect:
            case HotkeyCommand.ParatrooperAllSelect:
                return PickAircraft(HotkeyCommand.ParatrooperSelect, command == HotkeyCommand.ParatrooperAllSelect, id => _world.HasParatroopers(id));
            case HotkeyCommand.HeroSelect:
                return PickKind(command, id => FamilyOf(id) == HeroFamily);
            case HotkeyCommand.Scout:
                return SelectedFighters().Length > 0 && PressActionButton('s', (int)UnitStance.Scout);
            case HotkeyCommand.StandGround:
                return SelectedFighters().Length > 0 && PressActionButton('s', (int)UnitStance.StandGround);
            case HotkeyCommand.Aggressive:
                return SelectedFighters().Length > 0 && PressActionButton('s', (int)UnitStance.Aggressive);
            case HotkeyCommand.Guard:
                return SelectedFighters().Length > 0 && PressActionButton('s', (int)UnitStance.Guard);
            case HotkeyCommand.AttackMove:
                return SelectedFighters().Length > 0 && PressActionButton('o', (int)CommandType.AttackMove);
            case HotkeyCommand.SpecialActionCast:
                return UseFirstSpecialAction();
            case HotkeyCommand.Flare:
                HudStartFlare();
                return true;
            case HotkeyCommand.AlliancesAndTribute:
                DiplomacyRequested?.Invoke();
                return true;
            case HotkeyCommand.CameraCentre:
                // "Default Camera View": the camera's distance, turn and tilt as the match began.
                _distance = PlayCameraDistance;
                _yaw = PlayCameraYaw;
                _pitch = PlayCameraPitch;
                UpdateCamera();
                return true;
            case HotkeyCommand.NextPlayerEvent:
                return LookAtLastEvent();
            default:
                return false;
        }
    }

    /// <summary>Selects a saved group; with <paramref name="centre"/> the camera looks at its first member.</summary>
    private void SelectGroup(int digit, bool centre)
    {
        if (_world is null || !_groups.TryGetValue(digit, out List<int>? members))
        {
            return;
        }

        _selected.Clear();
        foreach (int id in members)
        {
            if (id < _playUnits.Count && !_playUnits[id].Dead && !_playUnits[id].Gone && _world.IsAlive(id))
            {
                _selected.Add(id);
            }
        }

        if (centre && _selected.Count > 0)
        {
            HudLookAt(_playUnits[_selected[0]].Current);
        }

        PlaySelectionSound();
    }

    /// <summary>Adds what is selected to a saved group.</summary>
    private void AddToGroup(int digit)
    {
        if (!_groups.TryGetValue(digit, out List<int>? group))
        {
            group = new List<int>();
            _groups[digit] = group;
        }

        foreach (int id in _selected)
        {
            if (!group.Contains(id))
            {
                group.Add(id);
            }
        }
    }

    /// <summary>
    /// The next of the player's units that <paramref name="fits"/> after the one picked last (round
    /// the list), selected alone or added to the selection, and looked at. False when there is none.
    /// </summary>
    private bool PickNext(ref int last, Func<int, bool> fits, bool add)
    {
        if (_world is null || _playUnits.Count == 0)
        {
            return false;
        }

        for (int step = 1; step <= _playUnits.Count; step++)
        {
            int id = (Math.Max(-1, last) + step) % _playUnits.Count;
            if (!fits(id) || (add && _selected.Contains(id)))
            {
                continue;
            }

            last = id;
            if (!add)
            {
                _selected.Clear();
            }

            _selected.Add(id);
            PlaySelectionSound();
            HudLookAt(_playUnits[id].Current);
            return true;
        }

        return false;
    }

    /// <summary>The next of the player's buildings or units of one kind, selected alone and looked at ("Center on Barracks").</summary>
    private bool PickKind(HotkeyCommand command, Func<int, bool> fits)
    {
        int last = _lastPicked.GetValueOrDefault(command, -1);
        bool found = PickNext(ref last, id => IsOwnLiving(id) && fits(id), add: false);
        _lastPicked[command] = last;
        return found;
    }

    /// <summary>The aircraft keys: the next plane of a kind, alone, or with Shift added to what is selected.</summary>
    private bool PickAircraft(HotkeyCommand kind, bool add, Func<int, bool> fits)
    {
        int last = _lastPicked.GetValueOrDefault(kind, -1);
        bool found = PickNext(ref last, id => IsOwnLiving(id) && !_playUnits[id].Building && !_world!.IsStowed(id) && fits(id), add);
        _lastPicked[kind] = last;
        return found;
    }

    /// <summary>Selects every unit of the player that <paramref name="fits"/>; false when there is none.</summary>
    private bool SelectAll(Func<int, bool> fits)
    {
        var found = new List<int>();
        for (int id = 0; id < _playUnits.Count; id++)
        {
            if (fits(id))
            {
                found.Add(id);
            }
        }

        if (found.Count == 0)
        {
            return false;
        }

        _selected.Clear();
        _selected.AddRange(found);
        PlaySelectionSound();
        return true;
    }

    private bool IsOwnLiving(int id) =>
        _world is not null && id < _playUnits.Count && !_playUnits[id].Dead && !_playUnits[id].Gone && _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer;

    /// <summary>A soldier of the player with nothing to do: armed, not a citizen, standing, not fighting, not aboard anything.</summary>
    private bool IsIdleSoldier(int id) =>
        IsOwnLiving(id) && !_playUnits[id].Building && !_world!.IsGatherer(id) && _world.GetAttackDamage(id) > 0
        && !_world.IsMoving(id) && _world.GetTarget(id) < 0 && !_world.IsAboard(id) && !_world.IsStowed(id);

    /// <summary>True when a unit's type is named with one of the words, as "b  Barracks (English)" has "Barracks".</summary>
    private bool NamedLike(int id, params string[] words)
    {
        string name = _playUnits[id].Group.Model.Name;
        foreach (string word in words)
        {
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return _playUnits[id].Building;
            }
        }

        return false;
    }

    private int FamilyOf(int id) => _playUnits[id].Group.Model.FamilyId;

    /// <summary>For the key checks: what is selected, where the camera looks, and the modes the keys set.</summary>
    public string KeyCheckState()
    {
        if (_world is null)
        {
            return "no match";
        }

        string selection = _selected.Count == 0 ? "nothing selected" : $"selected {_selected.Count}";
        if (_selected.Count > 0)
        {
            int first = _selected[0];
            Vector2 at = _playUnits[first].Current;
            selection += $" (first {_playUnits[first].Group.Model.Name.Trim()} at {at.X:0},{at.Y:0}";
            int[] fighters = SelectedFighters();
            selection += fighters.Length > 0 ? $", behaviour {_world.GetStance(fighters[0])})" : ")";
        }

        Vector2 camera = HudCameraTile;
        string modes = (_flareMode ? ", flare on" : string.Empty) + (_orderMode is { } order ? $", order {order}" : string.Empty)
            + (_placingType >= 0 ? $", placing {_typeNames.GetValueOrDefault(_placingType, _placingType.ToString(System.Globalization.CultureInfo.InvariantCulture))}" : string.Empty);
        int own = 0;
        for (int id = 0; id < _world.UnitCount; id++)
        {
            own += _world.IsAlive(id) && _world.GetOwner(id) == _humanPlayer ? 1 : 0;
        }

        return $"{selection}, camera at {camera.X:0},{camera.Y:0} distance {_distance:0}{modes}, keys used {_hotkeysUsed}, training {TrainingCount()}, own units {own}";
    }

    /// <summary>How many units the player has waiting in training queues, for the key checks.</summary>
    private int TrainingCount()
    {
        int count = 0;
        for (int id = 0; _world is not null && id < _playUnits.Count; id++)
        {
            if (IsOwnLiving(id) && _playUnits[id].Building)
            {
                count += _world.GetTrainQueueLength(id);
            }
        }

        return count;
    }

    /// <summary>Remembers where something happened that the player heard about, for Space.</summary>
    private void NoteEvent(Vector2 tile)
    {
        if (_world is null)
        {
            return;
        }

        _eventPlaces.Add((tile, _world.Tick));
        if (_eventPlaces.Count > EventsKept)
        {
            _eventPlaces.RemoveAt(0);
        }

        _eventStep = 0;
    }

    /// <summary>
    /// Space ("Last Sound Event"): the camera goes to where the last thing the player heard about
    /// happened; pressed again soon after, to the one before.
    /// </summary>
    private bool LookAtLastEvent()
    {
        if (_eventPlaces.Count == 0)
        {
            return false;
        }

        ulong now = Time.GetTicksMsec();
        _eventStep = now - _lastEventPress <= EventRunMilliseconds ? _eventStep + 1 : 0;
        _lastEventPress = now;
        (Vector2 tile, _) = _eventPlaces[_eventPlaces.Count - 1 - (_eventStep % _eventPlaces.Count)];
        HudLookAt(tile);
        return true;
    }
}
