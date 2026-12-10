using System.Collections.Generic;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// A nation a player can start as. Its citizens, town centre, buildings and units are found in
/// the game's technology table from the name of its citizen entry; the rest tells which of the
/// game's panel art and music belongs to it.
/// </summary>
/// <param name="Name">Name shown in the lobby and on the in-game bar.</param>
/// <param name="CitizenEntry">Name of the nation's citizen in the technology table.</param>
/// <param name="HudCode">The nation's letters in the names of the panel textures.</param>
/// <param name="HudAge">The age part of those names.</param>
/// <param name="MusicIndex">The nation's row in the game's civilization table, which the music table refers to.</param>
public sealed record Nation(string Name, string CitizenEntry, string HudCode, string HudAge, int MusicIndex)
{
    /// <summary>
    /// The animal nation: no epochs, no buildings, no gathering. It starts with an Ox and a few
    /// animals (see <see cref="HerdRoster"/>). The game has no panel art or music of its own for
    /// it, so England's stand in.
    /// </summary>
    public static Nation Herd { get; } = new("Wild Herd", string.Empty, "e", "06", 10) { Side = -1, IsHerd = true };

    /// <summary>The nations a match can begin with: the four of the medieval epochs, and the herd last. (The herd is declared first so that it exists when this list is made.)</summary>
    public static IReadOnlyList<Nation> Medieval { get; } = new[]
    {
        new Nation("England", "Q Citizen (English)", "e", "06", 10) { Side = 1, Powers = CivPowers.MasonsGuild | CivPowers.WelshMiningCamps },
        new Nation("Franks", "Q Citizen (France)", "fk", "06", 5)
        {
            Side = 0,
            Powers = CivPowers.MiningGuild | CivPowers.Watchmen | CivPowers.MedicalSchool | CivPowers.ButtressedDefenses | CivPowers.GardeNationale,
        },
        new Nation("China", "Q Citizen (China)", "c", "06", 3) { Side = 1, Powers = CivPowers.AncientDynasties | CivPowers.Monsoon },
        new Nation("Korea", "Q Citizen (Korea)", "k", "06", 4)
        {
            Side = 1,
            Powers = CivPowers.Bondservants | CivPowers.MartialArts | CivPowers.ZenMaster | CivPowers.PlannedCities | CivPowers.ProvincialMarkets,
            ExtraCitizens = 2,
        },
        Herd,
    };

    /// <summary>True for the animal nation.</summary>
    public bool IsHerd { get; init; }

    /// <summary>
    /// The five nations of the World War epochs. A player becomes one of them with the advance
    /// out of the last medieval epoch; <see cref="AdvanceName"/> is how the technology table
    /// names that advance ("Epoch 9 Up - UK").
    /// </summary>
    public static IReadOnlyList<Nation> Modern { get; } = new[]
    {
        new Nation("United Kingdom", "Q Citizen (UK)", "gb", "09", 6) { AdvanceName = "UK", Side = 1 },
        new Nation("United States", "Q Citizen (USA)", "us", "09", 11) { AdvanceName = "USA", Side = 1 },
        new Nation("France", "Q Citizen (French)", "f", "09", 9) { AdvanceName = "France", Side = 0 },
        new Nation("Germany", "Q Citizen (German)", "g", "09", 7) { AdvanceName = "Germany", Side = 0 },
        new Nation("Russia", "Q Citizen (Russia)", "r", "09", 8) { AdvanceName = "Russia", Side = 1 },
    };

    /// <summary>
    /// Which modern nations a medieval one may become at the advance to World War I: those with
    /// the same side. The value is the last number of the nation's row in the game's
    /// <c>db/dbphoenixcivtable.dat</c> (England, China, Korea, UK, USA, Russia 1; Franks, France,
    /// Germany 0); reading it as the transition rule is my interpretation of that table.
    /// </summary>
    public int Side { get; init; }

    /// <summary>The nation's powers from the game's manual that the simulation carries out.</summary>
    public CivPowers Powers { get; init; }

    /// <summary>Citizens a player of this nation starts with beyond everyone's (Korea's Kinship); the number is my guess.</summary>
    public int ExtraCitizens { get; init; }

    /// <summary>The last word of the advance that leads to this nation, for the modern ones.</summary>
    public string AdvanceName { get; init; } = string.Empty;
}
