namespace OpenEDMW.Sim;

/// <summary>What a command asks units to do.</summary>
public enum CommandType
{
    /// <summary>
    /// Walk to a point. <c>TargetUnitId</c> <see cref="SimWorld.MoveAtGroupSpeed"/> keeps a group
    /// to the pace of its slowest, as the original does for players who tick "Use Group Speed"
    /// (the move message's flag, msg 0x4d +0x1f, settings +0x763 "Formation Movement");
    /// any other value lets each walk at its own speed.
    /// </summary>
    Move = 1,

    /// <summary>Stop where they are.</summary>
    Stop = 2,

    /// <summary>Attack one enemy unit, chasing it when needed.</summary>
    Attack = 3,

    /// <summary>Gather from one resource node and carry the load to the nearest drop-off, over and over.</summary>
    Gather = 4,

    /// <summary>Have a building train one unit; the cost is paid when the order is accepted.</summary>
    Train = 5,

    /// <summary>
    /// Set where a building sends the units it trains: they walk to the target point as soon
    /// as they appear.
    /// </summary>
    SetRally = 6,

    /// <summary>
    /// Start a building: <c>Target</c> is where it goes, <c>TargetUnitId</c> is the building's
    /// type id, and the units are the builders.
    /// </summary>
    Build = 7,

    /// <summary>Help with an unfinished building: <c>TargetUnitId</c> is the building.</summary>
    Assist = 8,

    /// <summary>
    /// Start a research at a building: <c>TargetUnitId</c> is the research's number. So far the
    /// researches are the advances to the next epoch.
    /// </summary>
    Research = 9,

    /// <summary>
    /// Plant again the farm plots of a granary that were used up or never planted:
    /// <c>TargetUnitId</c> is the granary. Each plot costs its wood again.
    /// </summary>
    Replant = 10,

    /// <summary>
    /// Give a stored innovation to a type of unit: <c>TargetUnitId</c> is the innovation's
    /// research number and the first of <c>UnitIds</c> is a unit of the type that gets it. All
    /// the player's units of that type have it from then on; a type takes one innovation only.
    /// </summary>
    GiveInnovation = 11,

    /// <summary>
    /// Use a stored classified project: <c>TargetUnitId</c> is its research number, <c>Target</c>
    /// the place it is aimed at and the first of <c>UnitIds</c>, if any, the unit or building it is
    /// used on. Projects aimed at a resource use the resource nearest to <c>Target</c>.
    /// </summary>
    UseProject = 12,

    /// <summary>
    /// Use a nation's own ability: <c>TargetUnitId</c> is the <see cref="PowerKind"/>, <c>UnitIds</c>
    /// the units (or the temple) it is used with. Each ability rests for a while after use.
    /// </summary>
    UsePower = 13,

    /// <summary>
    /// Take an item out of a building's queue and get its price back: the first of <c>UnitIds</c>
    /// is the building, <c>TargetUnitId</c> the item's place in the queue (0 is the one being made).
    /// </summary>
    CancelQueued = 14,

    /// <summary>
    /// The units take what they carry to the drop-off building in <see cref="PlayerCommand.TargetUnitId"/>,
    /// leave it there and wait.
    /// </summary>
    DropOff = 15,

    /// <summary>
    /// Declares the player in <see cref="PlayerCommand.TargetUnitId"/> an ally (Target.X 1) or an
    /// enemy (Target.X 0). Two players are allies once both have declared it. Refused while teams are locked.
    /// </summary>
    SetDiplomacy = 16,

    /// <summary>
    /// Sends the player in <see cref="PlayerCommand.TargetUnitId"/> resources: Target.X is the
    /// <see cref="ResourceKind"/>, Target.Y the amount paid. The receiver gets 60% of it (the
    /// game's 40% tribute tax).
    /// </summary>
    Tribute = 17,

    /// <summary>Fires a flare at Target for the player and its allies to see; it changes nothing else.</summary>
    Flare = 18,

    /// <summary>Walk to Target, fighting every enemy met on the way, then go on.</summary>
    AttackMove = 19,

    /// <summary>Walk back and forth between where the units stand and Target, fighting what comes.</summary>
    Patrol = 20,

    /// <summary>Sets how the units behave: <c>TargetUnitId</c> is the <see cref="UnitStance"/>.</summary>
    SetStance = 21,

    /// <summary>Changes the units to their other mode (a machine gun team digs in or gets up, a gun switches fire).</summary>
    ChangeMode = 22,

    /// <summary>The units walk off to the nearest ground their player has not seen, again and again.</summary>
    Explore = 23,

    /// <summary>The aircraft stored in an airport's hangar roll out and take off, one at a time down the runway.</summary>
    LaunchAircraft = 24,

    /// <summary>The aircraft fly back to an airport (<c>TargetUnitId</c>, or -1 for the nearest with room) and land.</summary>
    LandAircraft = 25,

    /// <summary>
    /// The airports keep aircraft that came home for fuel in the hangar (<c>TargetUnitId</c> 1), or
    /// send them back out once they are full again (0, the default).
    /// </summary>
    KeepAircraft = 26,

    /// <summary>A move given with Shift held: the units go there after the orders they already have.</summary>
    QueueMove = 27,

    /// <summary>A building placed with Shift held (<c>TargetUnitId</c> the type): laid out now, built after the builders' other jobs.</summary>
    QueueBuild = 28,

    /// <summary>A rocket base launches one of its missiles (<c>TargetUnitId</c> the type, -1 any) at the spot.</summary>
    LaunchMissile = 29,

    /// <summary>
    /// Turns finished wall sections into gates: <c>UnitIds</c> are the sections and
    /// <c>TargetUnitId</c> the gate type. Each section becomes an unfinished gate that puts
    /// itself up (citizens can help); the owner's and allies' units walk through it, nobody else.
    /// </summary>
    MakeGate = 30,

    /// <summary>Go on board a transport (<see cref="PlayerCommand.TargetUnitId"/>): walk to the shore by it and into its hold.</summary>
    Board = 31,

    /// <summary>Sail transports to the shore nearest the target point and put their passengers on land there.</summary>
    Unload = 32,

    /// <summary>Paratrooper planes fly to the target point and drop their soldiers there, once.</summary>
    DropTroops = 33,

    /// <summary>
    /// The Town Bell: with <c>TargetUnitId</c> 1 every citizen of the player goes into the
    /// nearest house with room; with 0 they come out and go back to what they did.
    /// </summary>
    TownBell = 34,

    /// <summary>
    /// A unit ability (Whirling Thunder, Panzerfaust, Plague): <c>TargetUnitId</c> is the
    /// ability's number and <c>Target</c> the place it is aimed at. An ability aimed at a unit
    /// takes the nearest fitting unit to that place.
    /// </summary>
    UseAbility = 35,

    /// <summary>
    /// The chosen units keep firing at <c>Target</c>, a place on the map, whether or not anything
    /// stands there. Only weapons whose shot bursts take the order (catapults, cannon, artillery).
    /// </summary>
    AttackGround = 36,

    /// <summary>
    /// The chosen units that carry a shield raise it (<c>TargetUnitId</c> 1) or lower it (0): the
    /// Longswordsman's "Engage" mode, which blocks most of a shot but lets blows land harder.
    /// </summary>
    Shield = 37,

    /// <summary>
    /// The chosen units that carry a bomb (the Revolutionary, the Fire Ox, the Thunder Boat) set
    /// it off where they stand: the "Self Destruct" button.
    /// </summary>
    SelfDestruct = 38,

    /// <summary>
    /// Unit Tribute: the chosen units go over to the allied player <c>TargetUnitId</c> for good.
    /// </summary>
    GiveUnits = 39,

    /// <summary>
    /// Autoattack: the chosen units use the ability <c>TargetUnitId</c> on their own whenever
    /// they can (<c>Target.X</c> above zero), or stop doing so (zero).
    /// </summary>
    AutoAbility = 40,

    /// <summary>
    /// The chosen units keep a formation from now on: <c>TargetUnitId</c> is the
    /// <see cref="Formation"/> (0 for none). Sent somewhere as a group, they line up in it there.
    /// </summary>
    SetFormation = 41,

    /// <summary>
    /// A move with an arrow drawn (the right mouse button dragged): the units go to
    /// <c>Target</c> at the pace of the slowest of them and face the arrow's way once there.
    /// <c>TargetUnitId</c> holds the direction, packed by <see cref="SimWorld.PackFacing"/>.
    /// </summary>
    MoveFacing = 42,

    /// <summary>
    /// The player gives up: the menu's Resign, and what the host sends for a person whose
    /// computer has dropped out of a network match. As in the original (Empires_DMW.exe
    /// 0x506d54), they are defeated at once and the match goes on without them; they can watch.
    /// </summary>
    Resign = 43,

    /// <summary>
    /// The Delete key: the chosen units and buildings of the player's own die where they stand
    /// (the client sends the first chosen unit for Delete, all of them for Shift+Delete). As in
    /// the original (Empires_DMW.exe EEMKillUnit, 0x502892 with the check 0x6b5d66), a
    /// player's last citizen is kept.
    /// </summary>
    DeleteUnits = 44,

    /// <summary>
    /// The player's "Default Unit Behavior" (Game Settings, Interface tab): <c>TargetUnitId</c>
    /// is the <see cref="UnitStance"/> (Aggressive, Stand Ground, Guard or Scout) their buildings'
    /// new soldiers start in from then on. As in the original (Empires_DMW.exe
    /// EEMDefaultUnitBehavior, handler 0x50d507), each person's computer sends its setting as the
    /// match starts; computer players send none and keep each type's own behaviour.
    /// </summary>
    SetDefaultStance = 45,

    /// <summary>
    /// Herd animals breed by themselves, or stop: <c>TargetUnitId</c> 1 turns it on for the units,
    /// 0 off. Auto-breeding grazers, birds and sea animals go to a mate of their kind close by;
    /// wolves and bears hunt small animals to feed their young.
    /// </summary>
    HerdAutoBreed = 60,

    /// <summary>A herd's Stampede: the first of <c>UnitIds</c> is the Ox where the animals appear.</summary>
    HerdStampede = 61,

    /// <summary>
    /// A cheat typed in the chat: <c>TargetUnitId</c> is the <see cref="CheatCode"/>. Some are
    /// switched on or off for the player who typed it, the rest happen once. For
    /// <see cref="CheatCode.DestroyPlayer"/>, <c>Target.X</c> is the number typed after the words
    /// and <c>UnitIds</c> the units the typing player had picked out.
    /// </summary>
    Cheat = 100,
}

/// <summary>
/// The cheats a player can use from the chat. Besides "/gooch", these are the original's own:
/// Empires_DMW.exe matches the typed words (its text table, strings 30622 to 30670) to a number
/// (0x58007c) and carries each out in 0x57fe29. The client knows which words are which.
/// </summary>
public enum CheatCode
{
    /// <summary>"/gooch": stockpiles never run out, and building, training and research take one tick.</summary>
    Gooch = 1,

    /// <summary>
    /// Switched on or off: building, training, research and repairs are done at once and abilities
    /// rest only a second (the original's player flag +0xf45, which those timers check).
    /// </summary>
    KungFu = 2,

    /// <summary>Switched on or off: the player sees the whole map (the original's player flag +0x481).</summary>
    SeeAll = 3,

    /// <summary>1000 food.</summary>
    Food = 10,

    /// <summary>1000 wood.</summary>
    Wood = 11,

    /// <summary>1000 stone.</summary>
    Stone = 12,

    /// <summary>1000 gold.</summary>
    Gold = 13,

    /// <summary>100,000 each of food, wood, stone and gold.</summary>
    Riches = 14,

    /// <summary>The gold stockpile goes to nothing.</summary>
    NoGold = 15,

    /// <summary>The wood stockpile goes to nothing.</summary>
    NoWood = 16,

    /// <summary>The food stockpile goes to nothing.</summary>
    NoFood = 17,

    /// <summary>The stone stockpile goes to nothing.</summary>
    NoStone = 18,

    /// <summary>Food, wood, stone and gold all go to nothing.</summary>
    NoStockpiles = 19,

    /// <summary>The player wins at once; everyone not on its side is out.</summary>
    Win = 20,

    /// <summary>The player is out at once.</summary>
    Lose = 21,

    /// <summary>Every aircraft of the player has a full tank; one on its way home for fuel goes back out.</summary>
    Refuel = 22,

    /// <summary>Every unit and building of the player that holds Power is full.</summary>
    FullPower = 23,

    /// <summary>Every unit and finished building of the player is back to full hit points.</summary>
    Heal = 24,

    /// <summary>
    /// 100,000 of each resource, <see cref="SeeAll"/> and <see cref="KungFu"/> switched, then
    /// <see cref="FullPower"/> and <see cref="Heal"/>.
    /// </summary>
    Everything = 25,

    /// <summary>
    /// Everything the player numbered <c>Target.X</c> owns is destroyed. A number 10 higher means
    /// the same player, but the units the typing player has picked out are spared.
    /// </summary>
    DestroyPlayer = 26,
}

/// <summary>
/// A nation's powers, from the game's manual. Most work on their own; Martial Arts, Zen Master
/// and Monsoon are used from a button.
/// </summary>
[Flags]
public enum CivPowers
{
    /// <summary>No powers.</summary>
    None = 0,

    /// <summary>England, Masons Guild: buildings a worker has started go up on their own, more slowly than with builders.</summary>
    MasonsGuild = 1 << 0,

    /// <summary>England, Welsh Mining Camps: mining camps built over gold and stone mine them on their own. (A camp works for whoever owns one; the flag only names the power.)</summary>
    WelshMiningCamps = 1 << 1,

    /// <summary>China, Ancient Dynasties: more food from farms, foraging and fishing.</summary>
    AncientDynasties = 1 << 2,

    /// <summary>China, Monsoon: citizens can call rains that slow enemy units.</summary>
    Monsoon = 1 << 3,

    /// <summary>Korea, Bondservants: each enemy citizen killed brings a new citizen to the town centre.</summary>
    Bondservants = 1 << 4,

    /// <summary>Korea, Martial Arts: soldiers can fight and move faster for a while, then tire.</summary>
    MartialArts = 1 << 5,

    /// <summary>Korea, Zen Master: a temple makes units near it take less damage for a while.</summary>
    ZenMaster = 1 << 6,

    /// <summary>Korea, Planned Cities: buildings go up faster.</summary>
    PlannedCities = 1 << 7,

    /// <summary>Korea, Provincial Markets: hunting, fishing and gold mining are more productive.</summary>
    ProvincialMarkets = 1 << 8,

    /// <summary>Franks, Mining Guild: stone miners are more productive.</summary>
    MiningGuild = 1 << 9,

    /// <summary>Franks, Watchmen: citizens see farther.</summary>
    Watchmen = 1 << 10,

    /// <summary>Franks, University of Paris Medical School: idle units slowly heal themselves.</summary>
    MedicalSchool = 1 << 11,

    /// <summary>Franks, Buttressed Defenses: walls and towers withstand more damage.</summary>
    ButtressedDefenses = 1 << 12,

    /// <summary>Franks, Garde Nationale: a guard may escape a destroyed building to fight on.</summary>
    GardeNationale = 1 << 13,

    /// <summary>England, Secret Service: an agent of the Crown, sent from the town centre, lifts the fog of war over a chosen area for a while.</summary>
    SecretService = 1 << 14,

    /// <summary>England, Royal Geological Society: surveyors map all resource sites near the town centre.</summary>
    RoyalGeologicalSociety = 1 << 15,

    /// <summary>England, Bombardment: field weapons can dig in and fire in a high arc, with stronger shot over a wider area, but cannot move.</summary>
    Bombardment = 1 << 16,

    /// <summary>China, Siege Craft: commoners make siege and field weapons with their own hands.</summary>
    SiegeCraft = 1 << 17,

    /// <summary>Franks, Colonialism: units at one fortress can slip out of any other of the player's fortresses.</summary>
    Colonialism = 1 << 18,

    /// <summary>Franks, Militia: peasants can join the militia, which makes them infantrymen for good.</summary>
    Militia = 1 << 19,

    /// <summary>England, Ballistics: archers, cannon and towers hit moving targets without having to research it.</summary>
    Ballistics = 1 << 20,

    /// <summary>England and the United Kingdom, Capture Equipment: a battered, unguarded enemy siege or field weapon goes over to them.</summary>
    CaptureEquipment = 1 << 21,

    /// <summary>Franks and France, Crew: a destroyed tank's or aircraft's crew, or a cavalryman whose horse was killed, fights on as a foot soldier.</summary>
    Crew = 1 << 22,

    /// <summary>Russia, Reissue Equipment: part of the price of each lost soldier or weapon comes back.</summary>
    ReissueEquipment = 1 << 23,

    /// <summary>France's Partisans: "All human units can walk through forests."</summary>
    Partisans = 1 << 24,

    /// <summary>
    /// Germany's Enigma Machine: "At your Town Centre, you can review graphs" of every player's
    /// army and economy. It changes nothing in the match; the client shows the graphs.
    /// </summary>
    Enigma = 1 << 25,
}

/// <summary>The nation abilities used from a button (see <see cref="CommandType.UsePower"/>).</summary>
public enum PowerKind
{
    /// <summary>Korea: the chosen soldiers fight and move faster for a while, then tire.</summary>
    MartialArts = 0,

    /// <summary>Korea: the chosen temple makes the player's units around it take half damage for a while.</summary>
    ZenMaster = 1,

    /// <summary>China: rains slow every enemy unit for a while.</summary>
    Monsoon = 2,

    /// <summary>England: the fog of war lifts for a while around <c>Target</c>; <c>UnitIds</c> hold the town centre that sends the agent.</summary>
    SecretService = 3,

    /// <summary>England: the chosen field weapons dig in to bombard, or limber up again when they already are.</summary>
    Bombardment = 4,

    /// <summary>Franks: the chosen units at a fortress come out of the player's fortress nearest <c>Target</c>.</summary>
    Colonialism = 5,

    /// <summary>Franks: the chosen peasants join the militia and become infantrymen.</summary>
    Militia = 6,

    /// <summary>
    /// Paratrooper planes (not a nation power): the button that waits for a click on the map;
    /// the client then orders <see cref="CommandType.DropTroops"/> there.
    /// </summary>
    Paratroopers = 7,

    /// <summary>The Lincoln Memorial calls in a paratroop drop at <c>Target</c>; <c>UnitIds</c> hold the wonder.</summary>
    WonderDrop = 8,
}

/// <summary>What a modern nation's wonder does for its owner (the help text of each wonder's tech entry).</summary>
public enum WonderKind
{
    /// <summary>No wonder power.</summary>
    None = 0,

    /// <summary>USA, Lincoln Memorial: call in a paratroop drop anywhere on the map that is visible.</summary>
    LincolnMemorial = 1,

    /// <summary>UK, Trafalgar Square: full map visibility and reduced training time for all units.</summary>
    TrafalgarSquare = 2,

    /// <summary>Russia, the Kremlin: recruits new troops or manufactures new weapons to replace those lost in battle.</summary>
    Kremlin = 3,

    /// <summary>Germany, Brandenburg Gate: automatically generates gold over time.</summary>
    BrandenburgGate = 4,

    /// <summary>France, Notre Dame: periodically generates classified projects.</summary>
    NotreDame = 5,
}

/// <summary>What a classified project does when it is used.</summary>
public enum ProjectKind
{
    /// <summary>All the player's units are healed fully (Royal Proclamation and the other "Pay Raise" projects).</summary>
    HealAll = 0,

    /// <summary>Free soldiers appear at the town centre (Mercenaries).</summary>
    Mercenaries = 1,

    /// <summary>Every unit waiting in the player's production queues is finished at once (Feudal Bonds).</summary>
    FinishQueues = 2,

    /// <summary>Enemies train nothing for a while (Embargo).</summary>
    Embargo = 3,

    /// <summary>Enemies see half as far for a while (Night Operations).</summary>
    NightOperations = 4,

    /// <summary>The player's four stocks are evened out to their average (Black Market).</summary>
    BlackMarket = 5,

    /// <summary>A mine cannot be worked for a while (Collapse Mine).</summary>
    CollapseMine = 6,

    /// <summary>A share of an enemy's units of the chosen type join the player (Rebellion).</summary>
    Rebellion = 7,

    /// <summary>The trees around the chosen place burn away (Slash and Burn).</summary>
    SlashAndBurn = 8,

    /// <summary>Enemy units and buildings at the chosen place are destroyed (Mother of Lightning).</summary>
    Lightning = 9,

    /// <summary>Enemies around the chosen place take more damage for a while (Ki Hap).</summary>
    KiHap = 10,

    /// <summary>A new gold mine appears at the chosen place (Prospecting).</summary>
    Prospecting = 11,

    /// <summary>The chosen enemy building burns, and so do its neighbours a little (Arson).</summary>
    Arson = 12,

    /// <summary>Takes the innovation of the chosen enemy unit's type for the player to give out (Battlefield Plunder).</summary>
    Plunder = 13,

    /// <summary>The chosen resource holds more (Specialized Tools).</summary>
    SpecializedTools = 14,

    /// <summary>The player's units around the chosen place hit twice as hard and walk at three quarters speed for a while (Rage of Fury).</summary>
    Rage = 15,

    /// <summary>A storm at the chosen place hurts enemy land units for a while (Typhoon).</summary>
    Typhoon = 16,

    /// <summary>A storm at the chosen place hurts enemy ships for a while (Channel Storm).</summary>
    ChannelStorm = 17,

    /// <summary>Enemies around the chosen place attack whatever is nearest, friend or foe, for a while (Fireworks).</summary>
    Fireworks = 18,

    /// <summary>Enemies around the chosen place panic and stop fighting for a moment (War Drums).</summary>
    WarDrums = 19,

    /// <summary>The fog of war lifts for good around the chosen place (Minister's Report).</summary>
    Infiltration = 20,

    /// <summary>Every enemy unit shows through the fog of war for a while (Army Recon).</summary>
    UnitEspionage = 21,

    /// <summary>Every enemy building shows through the fog of war for a while (City Reconnaissance).</summary>
    BuildingEspionage = 22,

    /// <summary>Every aircraft of the player is refuelled and every gun reloaded at once (Rearm).</summary>
    Resupply = 23,

    /// <summary>The player's units around the chosen place take half damage for a while (Heroism, the original's Fanaticism).</summary>
    Heroism = 24,

    /// <summary>A thick wood grows at the chosen place (New Forest).</summary>
    NewForest = 25,

    /// <summary>For a while the enemies' resistance to conversion drops to nothing, so the player's monks convert at once (Buddhism; the game's own name is "The Force").</summary>
    Buddhism = 26,
}

/// <summary>What a finished research does besides moving the player to another epoch.</summary>
public enum ResearchEffectKind
{
    /// <summary>Gatherers of one group work faster by a percentage.</summary>
    GatherRate = 1,

    /// <summary>Buildings that make resources by themselves make more by a percentage.</summary>
    IncomeRate = 2,

    /// <summary>The player stores an innovation to give to one type of unit later.</summary>
    Innovation = 3,

    /// <summary>The player stores a classified project to use later; <see cref="ResearchEffect.Group"/> is its <see cref="ProjectKind"/> and <see cref="ResearchEffect.Percent"/> the uses one purchase gives (below 1 counts as 1). Each is bought once.</summary>
    Project = 5,

    /// <summary>The player's shots hit moving targets.</summary>
    Ballistics = 6,

    /// <summary>The player's buildings get more hit points by a percentage, those standing and those to come.</summary>
    BuildingStrength = 7,

    /// <summary>Researches cost the player half until the next epoch.</summary>
    HalfPriceResearch = 8,

    /// <summary>
    /// A unit line moves up: the research's conversions turn the player's units of the old types
    /// into the new ones, the old types can no longer be made and the unlocked ones can.
    /// </summary>
    Upgrade = 4,

    /// <summary>Room for more people at once, and as much more on the player's limit (Communal Living: 50).</summary>
    PopulationRoom = 9,

    /// <summary>Buildings other than walls and towers cost this percent of their price (War Footing: 50).</summary>
    BuildingPrice = 10,

    /// <summary>A class of the player's units gets better: the research's <see cref="ResearchType.Boosts"/> say what, by how much and for whom.</summary>
    Boosts = 11,
}

/// <summary>Which gatherers a gather-rate technology speeds up.</summary>
public enum GatherGroup
{
    /// <summary>Woodcutters.</summary>
    Wood = 0,

    /// <summary>Gold miners.</summary>
    Gold = 1,

    /// <summary>Stone miners.</summary>
    Stone = 2,

    /// <summary>Iron miners.</summary>
    Iron = 3,

    /// <summary>Farmers on farm plots.</summary>
    Farm = 4,

    /// <summary>Food from bushes and animals.</summary>
    Forage = 5,

    /// <summary>Fishing boats.</summary>
    Fish = 6,
}

/// <summary>What an innovation improves in the type of unit it is given to.</summary>
public enum InnovationKind
{
    /// <summary>Half as much attack again.</summary>
    Attack = 0,

    /// <summary>Half as many hit points again.</summary>
    HitPoints = 1,

    /// <summary>Half as much range again.</summary>
    Range = 2,

    /// <summary>Half as fast again.</summary>
    Speed = 3,

    /// <summary>Costs half as much to train.</summary>
    CostReduction = 4,

    /// <summary>Aircraft of the type stay up half as long again (Aerodynamics).</summary>
    FlightTime = 5,

    /// <summary>The type's explosive weapons burst half as wide again (Chemical Engineering).</summary>
    BlastRadius = 6,
}

/// <summary>The effect of a technology or innovation.</summary>
/// <param name="Kind">What sort of effect.</param>
/// <param name="Group">For gather rates the <see cref="GatherGroup"/>; for innovations the <see cref="InnovationKind"/>.</param>
/// <param name="Percent">The size of a rate increase in percent.</param>
public sealed record ResearchEffect(ResearchEffectKind Kind, int Group, int Percent)
{
    /// <summary>
    /// For a classified project, how long its effect lasts, in ticks: the game's ability table
    /// row of the project (+140, milliseconds). 0 leaves the simulation's own number.
    /// </summary>
    public int Ticks { get; init; }

    /// <summary>
    /// For a classified project aimed at a place, how far its effect reaches, in tiles: the
    /// same row's +172 (the radius Empires_DMW.exe 0x4cf5e3 keeps at +0x20 and marks the ground
    /// with, 0x4cf48c). 0 leaves the simulation's own number.
    /// </summary>
    public Fix64 Radius { get; init; }
}

/// <summary>
/// The farm plots that a granary plants around itself once it is finished. Plots are resource
/// nodes of food that only their owner's citizens may work, one farmer each.
/// </summary>
/// <param name="GranaryTypeId">The granary type.</param>
/// <param name="PlotTypeIds">The object type of each plot, for drawing; one per side.</param>
/// <param name="Offsets">Where each plot lies from the granary's centre, in tiles.</param>
/// <param name="Reach">Half the size of a plot: how close a farmer has to stand.</param>
/// <param name="Food">Food in a freshly planted plot.</param>
/// <param name="Wood">Wood each plot costs to plant; 0 for nations whose farms are free.</param>
/// <param name="PlotHalf">
/// Half the width of a plot's square, in tiles. A plot is planted only where its whole square is
/// open ground and clear of other plots; 0 checks only the plot's centre.
/// </param>
public sealed record FarmLayout(int GranaryTypeId, IReadOnlyList<int> PlotTypeIds, IReadOnlyList<FixVector2> Offsets, Fix64 Reach, int Food, int Wood, Fix64 PlotHalf = default);

/// <summary>A farm plot planted by a granary.</summary>
/// <param name="Node">The resource node farmers work.</param>
/// <param name="Granary">The granary it belongs to.</param>
/// <param name="Slot">Which side of the granary, an index into the layout's plots.</param>
/// <param name="TypeId">The plot's object type, for drawing.</param>
public readonly record struct FarmPlot(int Node, int Granary, int Slot, int TypeId);

/// <summary>Everything the simulation needs to know to train a kind of unit.</summary>
/// <param name="TypeId">Object type from the game's object table.</param>
/// <param name="Stats">Fighting values.</param>
/// <param name="SpeedPerSecond">Walking speed in tiles per second.</param>
/// <param name="CarryCapacity">How much it carries when gathering; 0 for units that do not gather.</param>
/// <param name="TicksPerResource">Ticks of work for one unit of a resource.</param>
/// <param name="TrainedAtTypeId">Object type of the building that trains it.</param>
/// <param name="Wood">Wood cost.</param>
/// <param name="Stone">Stone cost.</param>
/// <param name="Food">Food cost.</param>
/// <param name="Gold">Gold cost.</param>
/// <param name="TrainTicks">Ticks it takes to train; values below 1 count as 1.</param>
public readonly record struct UnitType(
    int TypeId,
    UnitStats Stats,
    Fix64 SpeedPerSecond,
    int CarryCapacity,
    int TicksPerResource,
    int TrainedAtTypeId,
    int Wood,
    int Stone,
    int Food,
    int Gold,
    int TrainTicks);

/// <summary>An advance to a later epoch that a player can research at a building.</summary>
/// <param name="Id">Number of the research, above zero.</param>
/// <param name="AtTypeIds">Types of the buildings that can research it.</param>
/// <param name="FromEpoch">The epoch the player has to be in.</param>
/// <param name="ToEpoch">The epoch the player is in afterwards.</param>
/// <param name="Wood">Wood cost.</param>
/// <param name="Stone">Stone cost.</param>
/// <param name="Food">Food cost.</param>
/// <param name="Gold">Gold cost.</param>
/// <param name="Ticks">How long it takes.</param>
/// <param name="Conversions">
/// For an advance that makes the player another nation: object types of the old nation and the
/// types of the new nation that the player's units and buildings of those types become.
/// </param>
public sealed record ResearchType(
    int Id,
    IReadOnlyList<int> AtTypeIds,
    int FromEpoch,
    int ToEpoch,
    int Wood,
    int Stone,
    int Food,
    int Gold,
    int Ticks,
    IReadOnlyDictionary<int, int>? Conversions = null)
{
    /// <summary>
    /// For a technology or innovation, what it does. Such researches leave the epoch alone, may
    /// run beside an advance, and a player researches each technology once.
    /// </summary>
    public ResearchEffect? Effect { get; init; }

    /// <summary>For an upgrade, the types that cannot be made until a player has researched it.</summary>
    public IReadOnlyList<int>? Unlocks { get; init; }

    /// <summary>For a technology of the <see cref="ResearchEffectKind.Boosts"/> kind, what it makes better.</summary>
    public IReadOnlyList<ResearchBoost>? Boosts { get; init; }
}

/// <summary>A kind of building that units can put up.</summary>
/// <param name="TypeId">Object type from the game's object table.</param>
/// <param name="HitPoints">Hit points when finished.</param>
/// <param name="Radius">How far the body reaches from the centre, in tiles.</param>
/// <param name="SightRange">How far it sees, in tiles.</param>
/// <param name="BuiltByTypeId">Type of the unit that may build it.</param>
/// <param name="Wood">Wood cost.</param>
/// <param name="Stone">Stone cost.</param>
/// <param name="Food">Food cost.</param>
/// <param name="Gold">Gold cost.</param>
/// <param name="BuildTicks">Ticks of work by one builder until it is finished.</param>
/// <param name="HalfWidth">Half the footprint along X, in whole cells; the cells under it are closed.</param>
/// <param name="HalfDepth">Half the footprint along Y, in whole cells.</param>
/// <param name="DropSite">True when gatherers may bring their loads to it.</param>
public readonly record struct BuildingType(
    int TypeId,
    int HitPoints,
    Fix64 Radius,
    Fix64 SightRange,
    int BuiltByTypeId,
    int Wood,
    int Stone,
    int Food,
    int Gold,
    int BuildTicks,
    int HalfWidth,
    int HalfDepth,
    bool DropSite)
{
    /// <summary>Footprint width in cells; 0 means <c>2 * HalfWidth + 1</c>. An even width centres the building on a cell corner.</summary>
    public int Width { get; init; }

    /// <summary>Footprint depth in cells; 0 means <c>2 * HalfDepth + 1</c>.</summary>
    public int Depth { get; init; }

    /// <summary>
    /// The weapon of a building that shoots (towers): damage, reach, reload and shot. Hit points
    /// and sight come from the building type itself. Null for a building that does not fight.
    /// </summary>
    public UnitStats? Weapon { get; init; }

    /// <summary>Cells across, along X.</summary>
    public int CellsWide => Width > 0 ? Width : (2 * HalfWidth) + 1;

    /// <summary>Cells across, along Y.</summary>
    public int CellsDeep => Depth > 0 ? Depth : (2 * HalfDepth) + 1;
}

/// <summary>Resources a finished building hands its owner on its own, every so often.</summary>
/// <param name="TypeId">The building type.</param>
/// <param name="Kind">What it makes.</param>
/// <param name="Amount">How much each time.</param>
/// <param name="IntervalTicks">Ticks between payments, when <paramref name="MillisecondsPerUnit"/> is 0.</param>
/// <param name="MillisecondsPerUnit">
/// The object table's work time for one unit; when set, the building works like the game's
/// producing buildings (<see cref="SimWorld.BuildingWorkTicks"/>) and pays <paramref name="Amount"/>
/// once it has made that many.
/// </param>
public readonly record struct BuildingIncome(int TypeId, ResourceKind Kind, int Amount, int IntervalTicks, int MillisecondsPerUnit = 0);

/// <summary>The things players stockpile.</summary>
public enum ResourceKind
{
    /// <summary>Wood, from trees.</summary>
    Wood = 0,

    /// <summary>Stone, from stone mines.</summary>
    Stone = 1,

    /// <summary>Food, from forage bushes, farms and animals.</summary>
    Food = 2,

    /// <summary>Gold, from gold mines.</summary>
    Gold = 3,

    /// <summary>Iron, from iron deposits.</summary>
    Iron = 4,
}

/// <summary>How a unit behaves on its own, as the game's behaviour buttons set it.</summary>
public enum UnitStance
{
    /// <summary>Attacks and chases any enemy that comes into sight.</summary>
    Aggressive = 0,

    /// <summary>Attacks enemies in range but never moves on its own.</summary>
    StandGround = 1,

    /// <summary>Stays near the spot it was told to guard; chases enemies a little way and comes back.</summary>
    Guard = 2,

    /// <summary>Attacks nothing unless ordered; runs from those who hit it.</summary>
    Scout = 3,

    /// <summary>
    /// Attacks nothing unless ordered and does not run either: the game's "No Fight No Flee", the
    /// behaviour rocket launchers and repeating crossbows start in. It cannot be chosen by the player.
    /// </summary>
    Passive = 4,
}

/// <summary>What a healer can mend.</summary>
public enum HealerKind
{
    /// <summary>People and animals on land (priests, medics, surgeons).</summary>
    Medic = 0,

    /// <summary>Land vehicles and guns (the engineer).</summary>
    Mechanic = 1,

    /// <summary>Ships (the repair ship).</summary>
    Shipwright = 2,
}

/// <summary>What a unit can take and deal in a fight.</summary>
/// <param name="HitPoints">Hit points when unharmed; values below 1 count as 1.</param>
/// <param name="AttackDamage">Hit points taken off per attack; 0 for units that cannot fight.</param>
/// <param name="AttackRange">How far the unit can hit, in tiles; anything shorter than melee reach counts as melee.</param>
/// <param name="SightRange">How far the unit notices enemies on its own, in tiles.</param>
/// <param name="AttackCooldownTicks">Ticks from one blow (or shot) to the start of the next swing; values below 1 count as 1.</param>
/// <param name="AttackWindupTicks">Ticks from the start of a swing to the blow or the release of the shot; 0 strikes at once.</param>
/// <param name="ProjectileSpeedPerTick">How far a shot flies per tick, in tiles; zero for melee blows that land at once.</param>
/// <param name="ProjectileType">Object type of the shot, for drawing; 0 for none.</param>
public readonly record struct UnitStats(
    int HitPoints,
    int AttackDamage,
    Fix64 AttackRange,
    Fix64 SightRange,
    int AttackCooldownTicks,
    int AttackWindupTicks = 0,
    Fix64 ProjectileSpeedPerTick = default,
    int ProjectileType = 0);

/// <summary>A shot on its way, as the simulation keeps it.</summary>
/// <param name="Shooter">Unit that fired it.</param>
/// <param name="Target">Unit it will hit.</param>
/// <param name="Type">Object type of the shot, for drawing.</param>
/// <param name="From">Where it left, in tiles.</param>
/// <param name="LaunchTick">Tick it was fired.</param>
/// <param name="ArriveTick">Tick it lands.</param>
/// <param name="Damage">Hit points it takes off.</param>
public readonly record struct Projectile(int Shooter, int Target, int Type, FixVector2 From, int LaunchTick, int ArriveTick, int Damage)
{
    /// <summary>Where the target stood when the shot left; a target that has walked well away by the time it lands is missed, unless the shooter's player has Ballistics.</summary>
    public FixVector2 TargetAt { get; init; }

    /// <summary>A bomb let go by an aircraft: it falls on the ground at <see cref="TargetAt"/> instead of flying at its target.</summary>
    public bool Dropped { get; init; }

    /// <summary>Weapon class of the shooter (a column of the family damage table); -1 when unknown.</summary>
    public int WeaponClass { get; init; } = -1;

    /// <summary>Radius of the blast where the shot lands, in tiles; zero for a shot that hurts only its target.</summary>
    public Fix64 BlastRadius { get; init; }

    /// <summary>Share of the damage, in percent, dealt at the rim of the blast (full at its centre).</summary>
    public int BlastEdgePercent { get; init; } = 100;

    /// <summary>Player who fired it; the blast spares that player and its allies.</summary>
    public int Owner { get; init; }

    /// <summary>For a paratrooper under his parachute: the unit type that lands; 0 for any other shot.</summary>
    public int TroopType { get; init; }

    /// <summary>For a shot of a unit ability, the ability's number; 0 for any other shot.</summary>
    public int Ability { get; init; }

    /// <summary>True for a shot aimed at the place <see cref="TargetAt"/> and not at a unit.</summary>
    public bool AtGround { get; init; }

    /// <summary>True for a bomb with a timed fuse lying where it came down (the Korean grenade): it bursts at <see cref="Projectile.ArriveTick"/>.</summary>
    public bool Fused { get; init; }
}

/// <summary>
/// How a kind of object fights and is hurt, from the game's object table.
/// </summary>
/// <param name="Family">Row of the family damage table the object is hurt by (its family).</param>
/// <param name="WeaponClass">Column of the family damage table the object's attacks use; -1 for none.</param>
/// <param name="BlastRadius">Radius of the blast its shots make, in tiles; zero for none.</param>
/// <param name="BlastEdgePercent">Share of the damage dealt at the rim of the blast, in percent.</param>
/// <param name="ShotsPerAttack">Bombs an aircraft carries (1 for everything else).</param>
/// <param name="Bomber">True for aircraft that drop bombs on what lies below them.</param>
/// <param name="MultipleRuns">True for a bomber that can make several bombing passes before it must go home to re-arm (the B-17).</param>
/// <param name="MinimumRange">Closest a target may be for the weapon to fire at it, in tiles (siege guns and artillery); zero for none.</param>
/// <param name="BombsPerPass">Bombs a bomber drops on one pass (dbobjects +496); zero to drop all it carries.</param>
public readonly record struct WeaponInfo(
    int Family,
    int WeaponClass,
    Fix64 BlastRadius = default,
    int BlastEdgePercent = 100,
    int ShotsPerAttack = 1,
    bool Bomber = false,
    bool MultipleRuns = false,
    Fix64 MinimumRange = default,
    int BombsPerPass = 0);

/// <summary>
/// One order from a player. Human players, AI players and the network all hand the simulation
/// the same commands, and nothing else may change the game state.
/// </summary>
/// <param name="ExecuteTick">Simulation tick on which the command takes effect.</param>
/// <param name="PlayerId">Player who gave the order; it only affects that player's units.</param>
/// <param name="Type">What to do.</param>
/// <param name="UnitIds">Units the order is for.</param>
/// <param name="Target">Target point in tiles, for commands that need one.</param>
/// <param name="TargetUnitId">
/// Unit to attack for <see cref="CommandType.Attack"/>, resource node to work for
/// <see cref="CommandType.Gather"/>, object type to train for <see cref="CommandType.Train"/>; otherwise -1.
/// </param>
public sealed record PlayerCommand(
    int ExecuteTick,
    int PlayerId,
    CommandType Type,
    IReadOnlyList<int> UnitIds,
    FixVector2 Target,
    int TargetUnitId = -1);
