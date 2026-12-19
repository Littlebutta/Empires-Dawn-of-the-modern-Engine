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
    /// <summary>Button picture from the game's own button art, or null to draw the model.</summary>
    public string? Icon { get; init; }

    /// <summary>Food a body of this kind leaves on land for other nations to gather (my guess: a third of its hit points).</summary>
    public int CarcassFood => Flies || (Traits & HerdTrait.Aquatic) != 0 ? 0 : Math.Max(10, HitPoints / 3);

    /// <summary>What it fights with, as the simulation keeps it (all animals fight at melee reach).</summary>
    public UnitStats Stats => new(HitPoints, Attack, Fix64.Zero, Fix64.FromInt(SightTiles), CooldownTicks, CooldownTicks / 3);

    /// <summary>Speed in tiles per second.</summary>
    public Fix64 Speed => Fix64.FromRatio(SpeedTenths, 10);

    /// <summary>The simulation's description of the kind, once the object table gave its type.</summary>
    public HerdAnimal ToAnimal(int typeId) => new(typeId, Role, Traits, BreedSeconds, KillsToBreed, CarcassFood);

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
        "XSP - Ox", "Ox", HerdRole.Leader, HerdTrait.None, 600, 12, 30, 8, 9, 350, 45, 0)
    { Icon = "but_xKfireox_08T" };

    /// <summary>
    /// Every animal, the Ox first, in the order of the Ox's buttons. The bar has 14 places for
    /// them, so the squirrel was left out (the chicken already is the cheap swarm animal).
    /// Chickens never fight: they peck the grass for food. Wolves and bears have young only after
    /// eating small, timid animals (Prey). Eagles and falcons strike only at things that fly.
    /// </summary>
    public static IReadOnlyList<HerdRosterEntry> All { get; } = new[]
    {
        Ox,
        new HerdRosterEntry("Res - Chicken", "Chicken", HerdRole.Grazer, HerdTrait.Forager | HerdTrait.Prey, 20, 0, 20, 5, 12, 15, 6, 30),
        new HerdRosterEntry("Res - Sheep", "Sheep", HerdRole.Grazer, HerdTrait.Flock | HerdTrait.Prey, 70, 3, 24, 5, 10, 30, 10, 25),
        new HerdRosterEntry("Res - Bighorn Sheep", "Mountain Goat", HerdRole.Grazer, HerdTrait.Headbutt | HerdTrait.SureFooted | HerdTrait.Prey, 80, 6, 30, 6, 13, 40, 12, 30),
        new HerdRosterEntry("Res - Deer", "Deer", HerdRole.Grazer, HerdTrait.Skittish | HerdTrait.Prey, 50, 4, 20, 12, 22, 30, 10, 20),
        new HerdRosterEntry("Res - Wild Pig", "Wild Pig", HerdRole.Grazer, HerdTrait.Rage | HerdTrait.Wrecker, 120, 7, 24, 5, 13, 55, 15, 30),
        new HerdRosterEntry("Res - Elk", "Elk", HerdRole.Grazer, HerdTrait.Charge, 170, 10, 30, 7, 18, 80, 20, 45),
        new HerdRosterEntry("XSP - Geoffreys Horse", "Wild Horse", HerdRole.Grazer, HerdTrait.Kick, 150, 9, 28, 8, 26, 90, 20, 50)
        { Icon = "but_xSPRhorseOfGeoffrey_06T" },
        new HerdRosterEntry("Domestic Wolf", "Wolf", HerdRole.Predator, HerdTrait.Pack | HerdTrait.Herding, 90, 9, 20, 9, 20, 60, 15, 0, 2)
        { Icon = "but_xGscoutdog_09T" },
        new HerdRosterEntry("Res - Bear", "Bear", HerdRole.Predator, HerdTrait.Regenerate | HerdTrait.Swipe, 450, 22, 34, 6, 12, 200, 35, 0, 3),
        new HerdRosterEntry("Res - Eagle", "Eagle", HerdRole.Nester, HerdTrait.AntiAir, 80, 14, 24, 14, 30, 70, 18, 60, Flies: true)
        { Icon = "but_xcfalconscout_06t" },
        new HerdRosterEntry("Falcon", "Falcon", HerdRole.Nester, HerdTrait.AntiAir, 50, 8, 16, 18, 40, 40, 10, 45, Flies: true)
        { Icon = "but_xKfalconscout_06" },
        new HerdRosterEntry("Res - Fish", "Fish", HerdRole.Swimmer, HerdTrait.Aquatic, 30, 2, 20, 5, 12, 20, 8, 60)
        { Icon = "but_xfisht" },
        new HerdRosterEntry("Res - Dolphin", "Dolphin", HerdRole.Swimmer, HerdTrait.Aquatic, 150, 8, 24, 10, 26, 70, 15, 75),
    };

    /// <summary>Upgrades the Ox researches for food (names, amounts and prices are my choices).</summary>
    public static IReadOnlyList<HerdUpgrade> Upgrades { get; } = new[]
    {
        new HerdUpgrade(HerdResearch.ThickHides, "Thick Hides", "Every animal has 20% more hit points.", 300, 40, "But_xBetterArmorT",
            new[] { new ResearchBoost(BoostKind.HitPoints, 20) }),
        new HerdUpgrade(HerdResearch.HornsAndClaws, "Horns and Claws", "Every animal strikes 20% harder.", 300, 40, "but_xLeadership_06T",
            new[] { new ResearchBoost(BoostKind.Attack, 20) }),
        new HerdUpgrade(HerdResearch.SwiftHooves, "Swift Hooves", "Every animal moves 15% faster.", 250, 35, "But_xPackAnimalsT",
            new[] { new ResearchBoost(BoostKind.Speed, 15) }),
        new HerdUpgrade(HerdResearch.KeenSenses, "Keen Senses", "Every animal sees 25% farther.", 150, 25, "But_xIntelligenceServiceT",
            new[] { new ResearchBoost(BoostKind.Sight, 25) }),
        new HerdUpgrade(HerdResearch.FertileHerds, "Fertile Herds", "Animals breed a quarter faster.", 350, 45, "but_xNaturalPreservesT",
            Array.Empty<ResearchBoost>()),
        new HerdUpgrade(HerdResearch.RichPastures, "Rich Pastures", "The Ox grazes 1 more food a second and bare ground grows back twice as fast.", 300, 40, "But_xFertilizerT",
            Array.Empty<ResearchBoost>()),
        new HerdUpgrade(HerdResearch.ShortGestation, "Short Gestation", "The Ox carries young a quarter shorter.", 300, 40, "But_xAntibioticsT",
            new[] { new ResearchBoost(BoostKind.TrainTime, 75) }),
    };

    /// <summary>The animals a Stampede brings out at the Ox (my choice).</summary>
    public static IReadOnlyList<string> StampedeAnimals { get; } = new[]
    {
        "Domestic Wolf", "Domestic Wolf", "Domestic Wolf", "Res - Wild Pig", "Res - Wild Pig",
        "Res - Elk", "Res - Elk", "XSP - Geoffreys Horse", "XSP - Geoffreys Horse", "Res - Bear",
    };

    /// <summary>Button picture of the Stampede.</summary>
    public const string StampedeIcon = "but_xstampede";

    /// <summary>Button picture of the auto-breed switch.</summary>
    public const string AutoBreedIcon = "But_xanimalT";

    /// <summary>What a herd player starts with beside the Ox (my choice): food for the first births and a few animals.</summary>
    public static IReadOnlyList<string> StartingAnimals { get; } = new[]
    {
        "Res - Sheep", "Res - Sheep", "Res - Chicken", "Res - Chicken", "Domestic Wolf",
    };

    /// <summary>Food a herd player starts with (my guess).</summary>
    public const int StartingFood = 200;
}

/// <summary>An upgrade the Ox researches for food.</summary>
public sealed record HerdUpgrade(int Id, string Name, string Help, int Food, int Seconds, string Icon, IReadOnlyList<ResearchBoost> Boosts)
{
    /// <summary>The upgrade as a technology researched at the Ox, in any epoch (herds never advance).</summary>
    public ResearchType ToResearch(int oxTypeId) =>
        new(Id, new[] { oxTypeId }, -1, -1, 0, 0, Food, 0, Seconds * SimWorld.TicksPerSecond)
        {
            Effect = new ResearchEffect(ResearchEffectKind.Boosts, 0, 0),
            Boosts = Boosts,
        };
}
