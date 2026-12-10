using System.Collections.Generic;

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
    /// <summary>The four nations of the medieval epochs, with which every match begins.</summary>
    public static IReadOnlyList<Nation> Medieval { get; } = new[]
    {
        new Nation("England", "Q Citizen (English)", "e", "06", 10),
        new Nation("Franks", "Q Citizen (France)", "fk", "06", 5),
        new Nation("China", "Q Citizen (China)", "c", "06", 3),
        new Nation("Korea", "Q Citizen (Korea)", "k", "06", 4),
    };

    /// <summary>
    /// The five nations of the World War epochs. A player becomes one of them with the advance
    /// out of the last medieval epoch; <see cref="AdvanceName"/> is how the technology table
    /// names that advance ("Epoch 9 Up - UK").
    /// </summary>
    public static IReadOnlyList<Nation> Modern { get; } = new[]
    {
        new Nation("United Kingdom", "Q Citizen (UK)", "gb", "09", 6) { AdvanceName = "UK" },
        new Nation("United States", "Q Citizen (USA)", "us", "09", 11) { AdvanceName = "USA" },
        new Nation("France", "Q Citizen (French)", "f", "09", 9) { AdvanceName = "France" },
        new Nation("Germany", "Q Citizen (German)", "g", "09", 7) { AdvanceName = "Germany" },
        new Nation("Russia", "Q Citizen (Russia)", "r", "09", 8) { AdvanceName = "Russia" },
    };

    /// <summary>The last word of the advance that leads to this nation, for the modern ones.</summary>
    public string AdvanceName { get; init; } = string.Empty;
}
