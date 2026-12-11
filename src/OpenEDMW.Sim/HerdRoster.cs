namespace OpenEDMW.Sim;

/// <summary>One animal of the herd nation, by the name of its object in the game's object table.</summary>
/// <param name="ObjectName">Exact name in <c>db/dbobjects.dat</c>; its model and animations come from there.</param>
/// <param name="DisplayName">Name people see.</param>
/// <param name="Role">What it does for the herd.</param>
/// <param name="Traits">What sets it apart.</param>
/// <param name="HitPoints">Hit points.</param>
/// <param name="Attack">Damage per blow (horns, teeth, hooves, claws, beaks).</param>
/// <param name="CooldownTicks">Ticks between blows.</param>
/// <param name="SightTiles">How far it sees.</param>
/// <param name="SpeedTenths">Speed in tenths of a tile per second.</param>
/// <param name="Food">Food the Ox spends to gestate one.</param>
/// <param name="GestateSeconds">Seconds the Ox carries one.</param>
/// <param name="BreedSeconds">Seconds of grazing (or idling in water) between young; 0 for none.</param>
/// <param name="KillsToBreed">Kills until a hunter has young; 0 for none.</param>
/// <param name="Flies">True for birds.</param>
public sealed record HerdRosterEntry(
    string ObjectName,
    string DisplayName,
    HerdRole Role,
    HerdTrait Traits,
    int HitPoints,
    int Attack,
    int CooldownTicks,
    int SightTiles,
    int SpeedTenths,
    int Food,
    int GestateSeconds,
    int BreedSeconds,
    int KillsToBreed = 0,
    bool Flies = false)
{
    /// <summary>What it fights with, as the simulation keeps it (all animals fight at melee reach).</summary>
    public UnitStats Stats => new(HitPoints, Attack, Fix64.Zero, Fix64.FromInt(SightTiles), CooldownTicks, CooldownTicks / 3);

    /// <summary>Speed in tiles per second.</summary>
    public Fix64 Speed => Fix64.FromRatio(SpeedTenths, 10);

    /// <summary>The simulation's description of the kind, once the object table gave its type.</summary>
    public HerdAnimal ToAnimal(int typeId) => new(typeId, Role, Traits, BreedSeconds, KillsToBreed);

    /// <summary>The kind as a unit the Ox gestates.</summary>
    public UnitType ToUnitType(int typeId, int oxTypeId) =>
        new(typeId, Stats, Speed, 0, 0, oxTypeId, 0, 0, Food, 0, Math.Max(1, GestateSeconds * SimWorld.TicksPerSecond));
}

/// <summary>
/// The animals of the herd nation. They use the game's own animal objects (models and
/// animations from the install); every number here is my guess for a first balance pass.
/// The game has no models of their own for its tiger, goat, walrus and wolf entries (they reuse
/// the sheep), so the Bighorn Sheep stands in for the goat and the Domestic Wolf for the wolf.
/// </summary>
public static class HerdRoster
{
    /// <summary>The Ox, the herd's home.</summary>
    public static HerdRosterEntry Ox { get; } = new(
        "XSP - Ox", "Ox", HerdRole.Leader, HerdTrait.None, 600, 12, 30, 8, 9, 350, 45, 0);

    /// <summary>
    /// Every animal, the Ox first, in the order of the Ox's buttons. The bar has 14 places for
    /// them, so the squirrel was left out (the chicken already is the cheap swarm animal).
    /// </summary>
    public static IReadOnlyList<HerdRosterEntry> All { get; } = new[]
    {
        Ox,
        new HerdRosterEntry("Res - Chicken", "Chicken", HerdRole.Layer, HerdTrait.None, 20, 1, 20, 5, 12, 15, 6, 45),
        new HerdRosterEntry("Res - Sheep", "Sheep", HerdRole.Grazer, HerdTrait.Flock, 70, 3, 24, 5, 10, 30, 10, 25),
        new HerdRosterEntry("Res - Bighorn Sheep", "Mountain Goat", HerdRole.Grazer, HerdTrait.Headbutt | HerdTrait.SureFooted, 80, 6, 30, 6, 13, 40, 12, 30),
        new HerdRosterEntry("Res - Deer", "Deer", HerdRole.Grazer, HerdTrait.Skittish, 50, 4, 20, 12, 22, 30, 10, 20),
        new HerdRosterEntry("Res - Wild Pig", "Wild Pig", HerdRole.Grazer, HerdTrait.Rage | HerdTrait.Wrecker, 120, 7, 24, 5, 13, 55, 15, 30),
        new HerdRosterEntry("Res - Elk", "Elk", HerdRole.Grazer, HerdTrait.Charge, 170, 10, 30, 7, 18, 80, 20, 45),
        new HerdRosterEntry("XSP - Geoffreys Horse", "Wild Horse", HerdRole.Grazer, HerdTrait.Kick, 150, 9, 28, 8, 26, 90, 20, 50),
        new HerdRosterEntry("Domestic Wolf", "Wolf", HerdRole.Predator, HerdTrait.Pack | HerdTrait.Herding, 90, 9, 20, 9, 20, 60, 15, 0, 3),
        new HerdRosterEntry("Res - Bear", "Bear", HerdRole.Predator, HerdTrait.Regenerate | HerdTrait.Swipe, 450, 22, 34, 6, 12, 200, 35, 0, 4),
        new HerdRosterEntry("Res - Eagle", "Eagle", HerdRole.Predator, HerdTrait.None, 60, 6, 24, 14, 30, 70, 18, 0, 3, Flies: true),
        new HerdRosterEntry("Falcon", "Falcon", HerdRole.Predator, HerdTrait.None, 40, 3, 16, 18, 40, 40, 10, 0, 2, Flies: true),
        new HerdRosterEntry("Res - Fish", "Fish", HerdRole.Swimmer, HerdTrait.Aquatic, 30, 2, 20, 5, 12, 20, 8, 60),
        new HerdRosterEntry("Res - Dolphin", "Dolphin", HerdRole.Swimmer, HerdTrait.Aquatic, 150, 8, 24, 10, 26, 70, 15, 75),
    };

    /// <summary>What a herd player starts with beside the Ox (my choice): food for the first births and a few animals.</summary>
    public static IReadOnlyList<string> StartingAnimals { get; } = new[]
    {
        "Res - Sheep", "Res - Sheep", "Res - Chicken", "Res - Chicken", "Domestic Wolf",
    };

    /// <summary>Food a herd player starts with (my guess).</summary>
    public const int StartingFood = 200;
}
