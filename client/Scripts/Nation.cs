using System;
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
        new Nation("England", "Q Citizen (English)", "e", "06", 10)
        {
            Side = 1,
            Becomes = new[] { "UK", "USA", "Germany" },
            // Bombardment is the Culverin's own second mode in the object table (it sets up to
            // fire high), so it needs no flag here.
            // Ballistics is England's from the start (the manual's list of its inherent abilities).
            // Capture Equipment is in the nation table's power list for England and the United Kingdom.
            Powers = CivPowers.MasonsGuild | CivPowers.WelshMiningCamps | CivPowers.SecretService | CivPowers.RoyalGeologicalSociety | CivPowers.Ballistics
                | CivPowers.CaptureEquipment,
            StartFoodPercent = 150,
            StartStonePercent = 250,
        },
        new Nation("Franks", "Q Citizen (France)", "fk", "06", 5)
        {
            Side = 0,
            Becomes = new[] { "France", "Germany" },
            // Crew: the Hussar "grabs his gun and fights on" when his horse dies (the nation table lists the power for the Franks too).
            Powers = CivPowers.MiningGuild | CivPowers.Watchmen | CivPowers.MedicalSchool | CivPowers.ButtressedDefenses | CivPowers.GardeNationale
                | CivPowers.Colonialism | CivPowers.Militia | CivPowers.Crew,
        },
        new Nation("China", "Q Citizen (China)", "c", "06", 3) { Side = 1, Becomes = new[] { "UK", "Russia" }, Powers = CivPowers.AncientDynasties | CivPowers.Monsoon | CivPowers.SiegeCraft },
        new Nation("Korea", "Q Citizen (Korea)", "k", "06", 4)
        {
            Side = 1,
            Becomes = new[] { "France", "USA", "Russia" },
            Powers = CivPowers.Bondservants | CivPowers.MartialArts | CivPowers.ZenMaster | CivPowers.PlannedCities | CivPowers.ProvincialMarkets,
            ExtraCitizens = 2,
        },
        Herd,
    };

    /// <summary>True for the animal nation.</summary>
    public bool IsHerd { get; init; }

    /// <summary>
    /// The nation's civilization number, the same row number as <see cref="MusicIndex"/>: China 3,
    /// Korea 4, the Franks 5, the United Kingdom 6, Germany 7, Russia 8, France 9, England 10, the
    /// USA 11. The technology table marks which nations have an entry by it, and the hot key
    /// profile keeps each nation's keys under it (the Customize Hotkeys screen's tabs).
    /// </summary>
    public int CivilizationId => MusicIndex;

    /// <summary>
    /// The five nations of the World War epochs. A player becomes one of them with the advance
    /// out of the last medieval epoch; <see cref="AdvanceName"/> is how the technology table
    /// names that advance ("Epoch 9 Up - UK").
    /// </summary>
    public static IReadOnlyList<Nation> Modern { get; } = new[]
    {
        // The game's nation table gives the United Kingdom self-building buildings and secret
        // agents, and France colonialism, militia, medical training and advanced mining: the
        // powers they share with England and the Franks. Their other powers have no code yet.
        new Nation("United Kingdom", "Q Citizen (UK)", "gb", "09", 6)
        {
            AdvanceName = "UK",
            Side = 1,
            // The nation table also gives the United Kingdom England's surveyors ("Exploration").
            Powers = CivPowers.MasonsGuild | CivPowers.SecretService | CivPowers.CaptureEquipment | CivPowers.RoyalGeologicalSociety,
            StartFoodPercent = 150,
            StartStonePercent = 250,
        },
        new Nation("United States", "Q Citizen (USA)", "us", "09", 11) { AdvanceName = "USA", Side = 1 },
        new Nation("France", "Q Citizen (French)", "f", "09", 9)
        {
            AdvanceName = "France",
            Side = 0,
            // The manual's French list: Maginot Line (walls and towers take more), Garde
            // Républicaine (a destroyed building's guard may fight on), French Underground
            // (citizens see far) and Crew (tank and aircraft crews survive) are the Franks'
            // Buttressed Defenses, Garde Nationale, Watchmen and Crew under new names.
            Powers = CivPowers.Colonialism | CivPowers.Militia | CivPowers.MedicalSchool | CivPowers.MiningGuild
                | CivPowers.ButtressedDefenses | CivPowers.GardeNationale | CivPowers.Watchmen | CivPowers.Crew | CivPowers.Partisans,
        },
        new Nation("Germany", "Q Citizen (German)", "g", "09", 7)
        {
            AdvanceName = "Germany",
            Side = 0,
            // Enigma Machine: graphs of every player's army and economy at the Town Centre.
            Powers = CivPowers.Enigma,
        },
        new Nation("Russia", "Q Citizen (Russia)", "r", "09", 8)
        {
            AdvanceName = "Russia",
            Side = 1,
            // Reissue Equipment: part of a lost unit's price comes back. Proletariat ("Russia
            // starts with a large working class population"): the nation table gives Russia the
            // same number as Korea's Kinship, so it gets the same two extra citizens.
            Powers = CivPowers.ReissueEquipment,
            ExtraCitizens = 2,
        },
    };

    /// <summary>
    /// Which modern nations a medieval one may become at the advance to World War I: those with
    /// the same side. The value is the last number of the nation's row in the game's
    /// <c>db/dbphoenixcivtable.dat</c> (England, China, Korea, UK, USA, Russia 1; Franks, France,
    /// Germany 0); reading it as the transition rule is my interpretation of that table.
    /// </summary>
    public int Side { get; init; }

    /// <summary>
    /// The modern nations this medieval nation may become at the advance to World War I, by
    /// <see cref="AdvanceName"/>. From the game's own "UP-&lt;nation&gt; Civ" upgrade entries and
    /// its help text: England to the UK, the USA or Germany; the Franks to France or Germany;
    /// China to the UK or Russia; Korea to France, the USA or Russia.
    /// </summary>
    public IReadOnlyList<string> Becomes { get; init; } = Array.Empty<string>();

    /// <summary>True when this nation may turn into another at the advance to World War I.</summary>
    public bool MayBecome(Nation other)
    {
        if (Becomes.Count == 0)
        {
            // No list of its own (a modern nation, the herd): only the same side.
            return other.Side == Side;
        }

        foreach (string name in Becomes)
        {
            if (name.Equals(other.AdvanceName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The nation's powers from the game's manual that the simulation carries out.</summary>
    public CivPowers Powers { get; init; }

    /// <summary>Citizens a player of this nation starts with beyond everyone's (Korea's Kinship); the number is my guess.</summary>
    public int ExtraCitizens { get; init; }

    /// <summary>
    /// Food and stone a player of this nation starts with, in percent of everyone's. The manual's
    /// Exchequer: "England begins with a cache of additional food and stone." The nation table
    /// holds 1.5 and 2.5 for England and the United Kingdom where most nations have 1 and 1; that
    /// these two numbers are the Exchequer's food and stone is my reading of that match.
    /// </summary>
    public int StartFoodPercent { get; init; } = 100;

    /// <inheritdoc cref="StartFoodPercent"/>
    public int StartStonePercent { get; init; } = 100;

    /// <summary>The last word of the advance that leads to this nation, for the modern ones.</summary>
    public string AdvanceName { get; init; } = string.Empty;

    /// <summary>
    /// The lobby's "Random" choice: the place just after the last nation of <see cref="Medieval"/>.
    /// The nation is drawn when the match starts, from the seed, so every computer of a network
    /// match draws the same one.
    /// </summary>
    public static int RandomChoice => Medieval.Count;

    /// <summary>A lobby choice kept in range: a place in <see cref="Medieval"/> or <see cref="RandomChoice"/>.</summary>
    public static int ClampChoice(int choice) => Math.Clamp(choice, 0, RandomChoice);

    /// <summary>The names the lobby's civilization list shows: every nation, then "Random".</summary>
    public static string[] ChoiceNames()
    {
        var names = new string[Medieval.Count + 1];
        for (int i = 0; i < Medieval.Count; i++)
        {
            names[i] = Medieval[i].Name;
        }

        names[RandomChoice] = "Random";
        return names;
    }

    /// <summary>
    /// True for the nations "Random" may draw. The animal nation (the only one on no side, -1)
    /// must be chosen by hand, so it is never drawn.
    /// </summary>
    public bool InRandomDraw => Side >= 0;

    /// <summary>
    /// The players' nations with every "Random" choice drawn: the same seed always draws the same
    /// nations. Other choices are kept in range.
    /// </summary>
    /// <param name="choices">Each player's lobby choice, player 1 first.</param>
    /// <param name="seed">The match's map seed, which every computer of the match shares.</param>
    public static IReadOnlyList<int> DrawRandom(IReadOnlyList<int> choices, int seed)
    {
        var pool = new List<int>();
        for (int i = 0; i < Medieval.Count; i++)
        {
            if (Medieval[i].InRandomDraw)
            {
                pool.Add(i);
            }
        }

        var drawn = new int[choices.Count];
        for (int player = 0; player < choices.Count; player++)
        {
            int choice = ClampChoice(choices[player]);
            if (choice == RandomChoice)
            {
                // A small integer hash of the seed and the player (string or HashCode hashes
                // differ between runs, so they would not agree across computers).
                uint mix = unchecked(((uint)seed * 2654435761u) ^ ((uint)(player + 1) * 40503u));
                mix ^= mix >> 15;
                mix = unchecked(mix * 2246822519u);
                mix ^= mix >> 13;
                choice = pool.Count > 0 ? pool[(int)(mix % (uint)pool.Count)] : 0;
            }

            drawn[player] = choice;
        }

        return drawn;
    }
}
