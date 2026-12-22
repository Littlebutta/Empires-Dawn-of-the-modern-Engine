using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The action buttons of selected soldiers, with the game's own pictures and places: Stop,
/// Attack-Move, Patrol, Explore, the four behaviour buttons (aggressive, stand ground, guard,
/// scout) and Change Mode for units that have a second form (a machine gun team digging in,
/// a gun changing its kind of fire). Attack-Move and Patrol wait for a left click on the ground;
/// a right click gives up.
/// </summary>
public partial class TerrainView
{
    private const string StopActionName = "ACTION - Stop";
    private const string AttackMoveActionName = "ACTION - Attack Move";
    private const string PatrolActionName = "ACTION - Patrol";
    private const string AttackGroundActionName = "ACTION - Attack Ground";
    private const string EngageActionName = "ACTION - Toggle Engage Mode (All Civs)";
    private const string ExploreActionName = "ACTION - Explore";
    private const string SelfDestructActionName = "ACTION - Self Destruct";
    private const string TributeActionName = "ACTION - Unit Tribute";
    private const string CitizenTributeActionName = "ACTION - Unit Tribute - Villager";
    private const string BehaviourActionName = "ACTION - Set Unit Behavior";
    private const string FormationActionName = "ACTION - Set Formation";

    /// <summary>True while the formation buttons are open (after Set Formation was pressed).</summary>
    private bool _formationOpen;

    /// <summary>The formation buttons of the bar (form 11), with their up and down pictures, tips and names.</summary>
    private static readonly (Formation Formation, string Control, string Up, string Down, int Tip, int Name)[] FormationButtons =
    {
        (Formation.ShortLine, "SRM Formation Short Line", "act_xshort_up", "act_xshort_down", 19501, 31005),
        (Formation.LongLine, "SRM Formation Long Line", "act_xlong_up", "act_xlong_down", 19502, 31006),
        (Formation.LooseLine, "SRM Formation Loose Line", "act_xloose_up", "act_xloose_down", 19503, 31007),
        (Formation.StaggeredLine, "SRM Formation Staggered Line", "act_xstaggered_up", "act_xstaggered_down", 19504, 31008),
        (Formation.DeepWedge, "SRM Formation Deep Wedge", "act_xdeepwedge_up", "act_xdeepwedge_down", 19505, 31009),
        (Formation.ShallowWedge, "SRM Formation Shallow Wedge", "act_xshallowwedge_up", "act_xshallowwedge_down", 19506, 31010),
        (Formation.InwardCircle, "SRM Formation Inward Circle", "act_xcirclein_up", "act_xcirclein_down", 19507, 31011),
        (Formation.OutwardCircle, "SRM Formation Outward Circle", "act_xcircleout_up", "act_xcircleout_down", 19508, 31012),
    };

    /// <summary>The selected soldiers that can keep a formation: those that move on land or water under their own power.</summary>
    private int[] SelectedFormers()
    {
        if (_world is null)
        {
            return Array.Empty<int>();
        }

        // Not a herd's animals: their Set Formation button (the table's plain "orders" picture,
        // a black square with a dot) looked like a stray map on a selected sheep.
        return Array.FindAll(SelectedFighters(), id => _world.MayKeepFormation(id) && !_world.IsHerdPlayer(_world.GetOwner(id)));
    }

    /// <summary>True while the behaviour buttons are open (after Set Unit Behavior was pressed).</summary>
    private bool _behaviourOpen;

    /// <summary>The order that waits for a click on the ground (Attack-Move or Patrol); null when none.</summary>
    private CommandType? _orderMode;

    /// <summary>The behaviour buttons of the bar (form 11), with their up and down pictures and help strings.</summary>
    private static readonly (UnitStance Stance, string Control, string Up, string Down, int Tip, int Help)[] StanceButtons =
    {
        (UnitStance.Scout, "SRM Behavior Scout", "UB_xflee_up", "UB_xflee_Down", 19001, 19009),
        (UnitStance.StandGround, "SRM Behavior Stand Ground", "UB_xstand ground_up", "UB_xstand ground_Down", 19002, 19008),
        (UnitStance.Guard, "SRM Behavior Guard", "UB_xGuard_Up", "UB_xGuard_Down", 19003, 19010),
        (UnitStance.Aggressive, "SRM Behavior Aggressive", "UB_xaggressive_up", "UB_xaggressive_down", 19006, 19007),
    };

    /// <summary>The selected units of the human player that fight: neither buildings nor citizens.</summary>
    private int[] SelectedFighters()
    {
        var fighters = new List<int>();
        if (_world is not null)
        {
            foreach (int id in _selected)
            {
                if (_world.IsAlive(id) && !_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer && !_world.IsGatherer(id))
                {
                    fighters.Add(id);
                }
            }
        }

        return fighters.ToArray();
    }

    /// <summary>The selected fishing boats of the human player: gatherers that sail.</summary>
    private int[] SelectedBoats()
    {
        var boats = new List<int>();
        if (_world is not null)
        {
            foreach (int id in _selected)
            {
                if (_world.IsAlive(id) && !_playUnits[id].Building && _world.GetOwner(id) == _humanPlayer && _world.IsGatherer(id) && _world.IsShip(id))
                {
                    boats.Add(id);
                }
            }
        }

        return boats.ToArray();
    }

    /// <summary>Who Stop and Explore go to: the soldiers selected, or else the fishing boats.</summary>
    private int[] SelectedActors()
    {
        int[] fighters = SelectedFighters();
        return fighters.Length > 0 ? fighters : SelectedBoats();
    }

    /// <summary>The selected units the human player could hand to an ally.</summary>
    private int[] SelectedGivable()
    {
        var units = new List<int>();
        if (_world is not null && _humanPlayer > SimWorld.NeutralPlayer)
        {
            foreach (int id in _selected)
            {
                if (_world.MayGive(id, _humanPlayer))
                {
                    units.Add(id);
                }
            }
        }

        return units.ToArray();
    }

    /// <summary>The human player's allies still in the match, at most as many as the action grid has places beside Cancel.</summary>
    private int[] TributeAllies()
    {
        var allies = new List<int>();
        if (_world is not null && _humanPlayer > SimWorld.NeutralPlayer)
        {
            for (int player = 1; player < _objects.Players.Count && allies.Count < 8; player++)
            {
                if (player != _humanPlayer && _world.AreAllies(_humanPlayer, player) && _world.AreAllies(player, _humanPlayer)
                    && !_world.IsDefeated(player) && !_world.IsHerdPlayer(player))
                {
                    allies.Add(player);
                }
            }
        }

        return allies.ToArray();
    }

    /// <summary>
    /// The action grid of the selected units. With Unit Tribute pressed it shows the allies to
    /// choose from instead ("click the Unit Tribute button and then select the player to give
    /// them to"); otherwise the orders, and Unit Tribute itself when there is an ally to give to.
    /// </summary>
    private void AddUnitActionButtons()
    {
        if (_world is null)
        {
            return;
        }

        int[] givable = SelectedGivable();
        int[] allies = givable.Length > 0 ? TributeAllies() : Array.Empty<int>();
        if (allies.Length == 0)
        {
            _tributeOpen = false;
        }

        if (_tributeOpen)
        {
            _orderMode = null;
            _behaviourOpen = false;
            _formationOpen = false;
            for (int place = 0; place < allies.Length; place++)
            {
                string name = NameOfPlayer(allies[place]);
                AddActionButton(place + 1, 'T', allies[place], TributeActionName, $"Give the selected units to {name}", 24088, -1f);
                _hudButtons[^1] = _hudButtons[^1] with { Name = name };
            }

            AddActionButton(9, 'T', 0, StopActionName, "Cancel", 0, -1f);
            return;
        }

        AddOrderButtons();
        if (allies.Length > 0 && !_behaviourOpen && !_formationOpen)
        {
            AddActionButton(9, 'T', -1, SelectedFighters().Length > 0 ? TributeActionName : CitizenTributeActionName, GameText(6041, "Unit Tribute"), 24088, -1f);
        }
    }

    /// <summary>True while the allies to give units to are shown (after Unit Tribute was pressed).</summary>
    private bool _tributeOpen;

    /// <summary>Adds the order buttons (the game's 3 by 3 action grid) when soldiers are selected.</summary>
    private void AddOrderButtons()
    {
        if (_world is null)
        {
            return;
        }

        int[] fighters = SelectedFighters();
        if (fighters.Length == 0)
        {
            _orderMode = null;
            _behaviourOpen = false;
            _formationOpen = false;
            if (SelectedBoats().Length > 0)
            {
                // Fishing boats: Stop and Explore, as the game gives its boats.
                AddActionButton(1, 'x', (int)CommandType.Stop, StopActionName, GameText(6004, "Stop"), 24079, -1f);
                AddActionButton(4, 'e', (int)CommandType.Explore, ExploreActionName, GameText(6024, "Explore"), 24076, -1f);
            }

            return;
        }

        AddActionButton(1, 'x', (int)CommandType.Stop, StopActionName, GameText(6004, "Stop"), 24079, -1f);
        AddActionButton(2, 'o', (int)CommandType.AttackMove, AttackMoveActionName, GameText(7494, "Attack-Move"), 24275, _orderMode == CommandType.AttackMove ? 1f : -1f);
        AddActionButton(3, 'o', (int)CommandType.Patrol, PatrolActionName, GameText(6019, "Patrol"), 24077, _orderMode == CommandType.Patrol ? 1f : -1f);
        AddActionButton(4, 'e', (int)CommandType.Explore, ExploreActionName, GameText(6024, "Explore"), 24076, -1f);

        // Attack Ground, for weapons whose shot bursts: "Order selected units to attack a point on the map."
        if (Array.Exists(fighters, id => _world.CanAttackGround(id)))
        {
            AddActionButton(6, 'o', (int)CommandType.AttackGround, AttackGroundActionName, GameText(6007, "Attack Ground"), 24081, _orderMode == CommandType.AttackGround ? 1f : -1f);
        }

        // Self Destruct, for the walking bombs: "Explode to cause damage to surrounding enemies."
        if (Array.Exists(fighters, id => _world.IsExploder(id)))
        {
            AddActionButton(Array.Exists(fighters, id => _world.CanAttackGround(id)) ? 8 : 6, 'X', (int)CommandType.SelfDestruct, SelfDestructActionName, GameText(6029, "Self Destruct"), 24096, -1f);
        }

        // Change Mode, named and pictured after what the unit becomes.
        int changer = Array.FindIndex(fighters, id => _world.GetOtherMode(_world.GetTypeId(id)) >= 0);
        if (changer >= 0)
        {
            int to = _world.GetOtherMode(_world.GetTypeId(fighters[changer]));
            bool ship = _world.IsShip(fighters[changer]);
            string action = ship ? FlagshipActionName : ModeActionName(_resolveScenery?.Invoke(to)?.Name ?? string.Empty);
            string label = !ship ? GameText(6037, "Change Mode")
                : _world.IsFlagship(fighters[changer]) ? "Strike the flag: back to the line"
                : "Designate Flagship: fires special ammunition at enemy vessels when its Power is full";
            AddActionButton(5, 'c', (int)CommandType.ChangeMode, action, label, 0, -1f);
        }

        // The Longswordsman's shield ("Toggle Engage Mode"): up against arrows, down against blades.
        int[] shields = Array.FindAll(fighters, id => _world.HasShield(id));
        if (changer < 0 && shields.Length > 0)
        {
            bool allUp = Array.TrueForAll(shields, id => _world.IsShieldUp(id));
            AddActionButton(5, 'G', allUp ? 0 : 1, EngageActionName, allUp ? GameText(7487, "Lower Shield") : GameText(7488, "Raise Shield"), 24099, allUp ? 1f : -1f);
        }

        AddFormationButtons(Array.Exists(fighters, id => _world.IsExploder(id)) && Array.Exists(fighters, id => _world.CanAttackGround(id)));
        UnitStance current = _world.GetStance(fighters[0]);
        if (!_behaviourOpen)
        {
            // Closed, the button shows the behaviour in force.
            AddActionButton(7, 'h', 0, BehaviourActionName, GameText(6030, "Set Unit Behavior"), 24089, -1f);
            // "No Fight No Flee" has no button of its own; it shows as standing ground.
            int shown = Math.Max(0, Array.FindIndex(StanceButtons, entry => entry.Stance == (current == UnitStance.Passive ? UnitStance.StandGround : current)));
            _hudButtons[^1] = _hudButtons[^1] with { Icon = StanceButtons[shown].Up };
            return;
        }

        // Set Unit Behavior opens the four behaviour buttons over the top row.
        foreach ((UnitStance stance, string control, string up, string down, int tip, int help) in StanceButtons)
        {
            // The behaviour in force shows its pressed picture.
            _hudButtons.Add(new HudButton(0, stance == current ? down : up, stance.ToString(), PlainGameText(tip, stance.ToString()), true, 0)
            {
                Control = control,
                Help = ExpandStrings(GameText(help, string.Empty)),
            });
            _hudActions.Add(('s', (int)stance));
        }
    }

    /// <summary>
    /// Set Formation ("Choose the formation you want the selected units to line up in") and,
    /// once it is pressed, the eight formation buttons in their row over the action grid. The
    /// formation in force shows pressed; pressing it again takes it off.
    /// </summary>
    private void AddFormationButtons(bool placeTaken)
    {
        int[] formers = SelectedFormers();
        if (_world is null || formers.Length == 0 || placeTaken)
        {
            _formationOpen = false;
            return;
        }

        Formation current = _world.GetFormation(formers[0]);
        int shown = Array.FindIndex(FormationButtons, entry => entry.Formation == current);
        if (!_behaviourOpen)
        {
            AddActionButton(8, 'f', -1, FormationActionName, GameText(6031, "Set Formation"), 24080, _formationOpen ? 1f : -1f);
            if (shown >= 0)
            {
                // Closed, the button shows the formation in force.
                _hudButtons[^1] = _hudButtons[^1] with { Icon = FormationButtons[shown].Up };
            }
        }

        if (!_formationOpen)
        {
            return;
        }

        foreach ((Formation formation, string control, string up, string down, int tip, int name) in FormationButtons)
        {
            string label = PlainGameText(name, formation.ToString());
            _hudButtons.Add(new HudButton(0, formation == current ? down : up, label, label, true, 0)
            {
                Control = control,
                Help = ExpandStrings(GameText(tip, string.Empty)),
            });
            _hudActions.Add(('f', (int)formation));
        }
    }

    /// <summary>
    /// The one selected airport's actions: send every stored plane out, and lock or unlock the
    /// hangar (locked, planes that come home for fuel stay in; unlocked, they go back out when full).
    /// </summary>
    private void AddAirbaseActionButtons()
    {
        int airbase = SelectedAirbase();
        if (_world is null || airbase < 0)
        {
            return;
        }

        if (_world.GetStowedAircraft(airbase).Count > 0)
        {
            AddActionButton(1, 'L', airbase, "ACTION - Unload Transport", "Launch all aircraft", 0, -1f);
        }

        bool keeps = _world.KeepsAircraft(airbase);
        AddActionButton(2, 'K', keeps ? 0 : 1, keeps ? "ACTION - Unlock" : "ACTION - Lock",
            keeps ? "Send refuelled aircraft back out" : "Keep refuelled aircraft in the hangar", 0, -1f);
    }

    /// <summary>
    /// One selected ship's actions: a transport with people aboard puts them ashore at the nearest
    /// land; a carrier with planes aboard sends them all out.
    /// </summary>
    private void AddShipActionButtons()
    {
        if (_world is null || _selected.Count != 1 || !_world.IsAlive(_selected[0]) || _world.GetOwner(_selected[0]) != _humanPlayer)
        {
            return;
        }

        int ship = _selected[0];
        if (_world.GetTransportCapacity(ship) > 0 && _world.GetPassengers(ship).Count > 0)
        {
            AddActionButton(6, 'U', ship, "ACTION - Unload Transport",
                $"Unload here ({_world.GetPassengers(ship).Count}/{_world.GetTransportCapacity(ship)} aboard)", 0, -1f);
        }
        else if (_world.IsAirbase(ship) && _world.GetStowedAircraft(ship).Count > 0)
        {
            AddActionButton(6, 'L', ship, "ACTION - Unload Transport", "Launch all aircraft", 0, -1f);
        }
    }

    private const string FlagshipActionName = "ACTION - Flagship";

    private void AddActionButton(int place, char kind, int value, string actionName, string label, int helpId, float progress)
    {
        (string? icon, _) = ActionButtonLookup?.Invoke(actionName) ?? (null, 0);
        _hudButtons.Add(new HudButton(0, icon, label, label, true, 0, progress)
        {
            Control = $"SRMAction Button {place}",
            Help = helpId > 0 ? ExpandStrings(GameText(helpId, string.Empty)) : string.Empty,
            Key = ActionKey(actionName),
        });
        _hudActions.Add((kind, value));
    }

    /// <summary>
    /// The game's action entry for changing into a type, found from the type's name in the
    /// object table ("Inf09 - Machine Gun Team (Entrenched)" digs in).
    /// </summary>
    private static string ModeActionName(string becomes)
    {
        if (becomes.Contains("Cannonade", StringComparison.OrdinalIgnoreCase))
        {
            return "ACTION - Cannonade ON";
        }

        if (becomes.Contains("Siege", StringComparison.OrdinalIgnoreCase))
        {
            return "ACTION - Cannonade OFF";
        }

        if (becomes.Contains("Pavice", StringComparison.OrdinalIgnoreCase))
        {
            return becomes.Contains("no move", StringComparison.OrdinalIgnoreCase) ? "ACTION - Pavice (Raised) - unpack" : "ACTION - Pavice (Lowered) - pack";
        }

        if (Regex.IsMatch(becomes, @"\bAA\d*\b"))
        {
            return "ACTION - Change to AA (unpack)";
        }

        if (Regex.IsMatch(becomes, @"\bAT\d*\b"))
        {
            return "ACTION - Change to AT (pack)";
        }

        if (becomes.Contains("INDIRECT", StringComparison.Ordinal))
        {
            return "ACTION - Indirect fire (unpack)";
        }

        if (becomes.Contains("Cannon", StringComparison.OrdinalIgnoreCase))
        {
            return "ACTION - Direct fire (pack)";
        }

        bool digsIn = becomes.Contains("Entrenched", StringComparison.OrdinalIgnoreCase) || becomes.Contains("slow move", StringComparison.OrdinalIgnoreCase);
        return digsIn ? "ACTION - Entrench (unpack)" : "ACTION - UnEntrench (pack)";
    }

    /// <summary>A game string without its colour and hot-key codes, for a one-line tip.</summary>
    private string PlainGameText(int id, string fallback)
    {
        string text = Regex.Replace(WithKeys(GameText(id, fallback)), @"/(r|g|b)\d+|/hk\d+|/fd|/hotkey", string.Empty);
        return text.Replace("[", "(").Replace("]", ")").Trim();
    }

    /// <summary>Puts the text of other game strings in place of their "/string123" codes.</summary>
    private string ExpandStrings(string text) =>
        Regex.Replace(text, @"/string(\d+)", match => GameText(int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), string.Empty));

    /// <summary>Runs an action button: true when the kind was one of these.</summary>
    private bool PressActionButton(char kind, int value)
    {
        if (_world is null)
        {
            return false;
        }

        int[] fighters = SelectedFighters();
        switch (kind)
        {
            case 'x':
                _orderMode = null;
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Stop, SelectedActors(), FixVector2.Zero));
                PlayOrderSound();
                return true;
            case 'o':
                _orderMode = _orderMode == (CommandType)value ? null : (CommandType)value;
                Sounds?.Play("game-select building");
                return true;
            case 'e':
                _orderMode = null;
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Explore, SelectedActors(), FixVector2.Zero));
                PlayOrderSound();
                return true;
            case 'c':
                _orderMode = null;
                var changing = Array.FindAll(fighters, id => _world.GetOtherMode(_world.GetTypeId(id)) >= 0);
                int flag = Array.FindIndex(changing, _world.IsShip);
                if (flag >= 0)
                {
                    // One flagship at a time: only the first ship of the selection takes or strikes the flag.
                    changing = Array.FindAll(changing, id => !_world.IsShip(id) || id == changing[flag]);
                }

                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.ChangeMode, changing, FixVector2.Zero));
                PlayOrderSound();
                return true;
            case 'T':
                _orderMode = null;
                if (value < 0)
                {
                    _tributeOpen = true;
                    Sounds?.Play("game-select building");
                    return true;
                }

                _tributeOpen = false;
                if (value > 0)
                {
                    int[] given = SelectedGivable();
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.GiveUnits, given, FixVector2.Zero, value));
                    _selected.RemoveAll(id => Array.IndexOf(given, id) >= 0);
                    PlayOrderSound();
                }
                else
                {
                    Sounds?.Play("game-select building");
                }

                return true;
            case 'X':
                _orderMode = null;
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.SelfDestruct, Array.FindAll(fighters, id => _world.IsExploder(id)), FixVector2.Zero));
                return true;
            case 'G':
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Shield, Array.FindAll(fighters, id => _world.HasShield(id)), FixVector2.Zero, value));
                PlayOrderSound();
                return true;
            case 'f':
                _orderMode = null;
                if (value < 0)
                {
                    _formationOpen = !_formationOpen;
                    Sounds?.Play("game-select building");
                    return true;
                }

                _formationOpen = false;
                int[] formers = SelectedFormers();
                if (formers.Length > 0)
                {
                    // The formation in force, pressed again, is taken off.
                    int wanted = _world.GetFormation(formers[0]) == (Formation)value ? (int)Formation.None : value;
                    Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.SetFormation, formers, FixVector2.Zero, wanted));
                    PlayOrderSound();
                }

                return true;
            case 'h':
                _formationOpen = false;
                _behaviourOpen = true;
                Sounds?.Play("game-select building");
                return true;
            case 's':
                _behaviourOpen = false;
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.SetStance, fighters, FixVector2.Zero, value));
                PlayOrderSound();
                return true;
            case 'M':
                return PressMissileButton(value);
            case 'L':
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.LaunchAircraft, new[] { value }, FixVector2.Zero));
                PlayOrderSound();
                return true;
            case 'B':
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.TownBell, Array.Empty<int>(), FixVector2.Zero, value));
                Sounds?.Play("game-select building");
                return true;
            case 'U':
                // Ashore at the land nearest where the ship lies now.
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.Unload, new[] { value }, _world.GetPosition(value)));
                PlayOrderSound();
                return true;
            case 'K' when SelectedAirbase() is var airbase and >= 0:
                Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.KeepAircraft, new[] { airbase }, FixVector2.Zero, value));
                Sounds?.Play("game-select building");
                return true;
            default:
                return false;
        }
    }

    /// <summary>A left click while Attack-Move or Patrol waits for its spot: sends the soldiers. True when the click was used.</summary>
    private bool GiveOrderAt(Vector2 screenPoint)
    {
        if (_orderMode is not { } order || _world is null)
        {
            return false;
        }

        int[] fighters = SelectedFighters();
        if (fighters.Length > 0 && TryPickGround(screenPoint, out Vector2 tile))
        {
            var target = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, order, fighters, target));
            ShowMoveArrows(tile);
            PlayOrderSound();
        }

        _orderMode = null;
        return true;
    }
}
