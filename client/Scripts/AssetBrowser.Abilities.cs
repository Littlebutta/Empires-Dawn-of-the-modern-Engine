using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Assets.Vfs;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The unit abilities of the game's tables: every "Cal-" entry of the technology table with the
/// units that use it, its button, its texts, its row of the ability table and its shot's numbers.
/// </summary>
public partial class AssetBrowser
{
    private IReadOnlyList<AbilityInfo>? _abilityInfos;
    private IReadOnlyDictionary<int, Calamity>? _calamityRows;
    private Dictionary<int, TechEntry>? _techById;
    private Dictionary<string, int>? _powerEntries;

    /// <summary>
    /// What an object leaves where it comes down, from the object the table names at +820: a
    /// bomb with a timed fuse (one that does harm and lasts a while) or a look at the place (one
    /// that does no harm but sees, for a while). Null for anything else, rubble and stumps among it.
    /// </summary>
    private Aftermath? FindAftermath(int objectId)
    {
        if (_objectsById is null || !_objectsById.TryGetValue(objectId, out GameObject? item) || item.LandingObjectId <= 0
            || !_objectsById.TryGetValue(item.LandingObjectId, out GameObject? landing) || landing.LifetimeMilliseconds <= 0)
        {
            return null;
        }

        if (landing.Attack > 0 && landing.BlastRadius > 0f)
        {
            return new Aftermath(landing.LifetimeMilliseconds, landing.Attack, landing.BlastRadius, landing.BlastEdgeShare, landing.WeaponClass, 0f, 0);
        }

        return landing.Attack <= 0 && landing.LineOfSight > 0f
            ? new Aftermath(0, 0, 0f, 0f, -1, landing.LineOfSight, landing.LifetimeMilliseconds)
            : null;
    }

    /// <summary>
    /// The leftover an object lays where it is destroyed or used up: the object it names at +820
    /// when that one is a look only (no attack, no lifetime, no sight): building rubble, a tree
    /// stump, a mine's rubble. 0 for none.
    /// </summary>
    private int FindLeftover(int objectId) =>
        _objectsById is not null && _objectsById.TryGetValue(objectId, out GameObject? item) && item.LandingObjectId > 0
        && _objectsById.TryGetValue(item.LandingObjectId, out GameObject? left) && left.Attack <= 0 && left.LifetimeMilliseconds <= 0 && left.LineOfSight <= 0f
            ? left.Id
            : 0;

    /// <summary>The rows of the game's ability table, read once.</summary>
    private IReadOnlyDictionary<int, Calamity> CalamityRows()
    {
        if (_calamityRows is null)
        {
            var none = new Dictionary<int, Calamity>();
            _calamityRows = none;
            if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbcalamity.dat", out GameFile? file))
            {
                try
                {
                    _calamityRows = CalamityTable.Read(_fileSystem.ReadAllBytes(file));
                }
                catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
                {
                    GD.PushWarning($"The ability table could not be read: {exception.Message}");
                }
            }
        }

        return _calamityRows;
    }

    /// <summary>
    /// A power every player is told of when someone employs it, by its technology entry (a
    /// Classified Project's research, an ability): the name people see and how many milliseconds
    /// its countdown runs (0 for none). Null for a power the original keeps quiet about (the
    /// entry's +266, the ability row's +208).
    /// </summary>
    private (string Name, int CountdownMilliseconds)? FindAnnouncedPower(int techId)
    {
        _techById ??= TechEntries().GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.First());
        if (!_techById.TryGetValue(techId, out TechEntry? entry) || !entry.Announced)
        {
            return null;
        }

        string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : TechDisplayName(entry.Name);
        int countdown = entry.CalamityId > 0 && CalamityRows().TryGetValue(entry.CalamityId, out Calamity? row) && row.ShowsCountdown
            ? row.DurationMilliseconds
            : 0;
        return (name, countdown);
    }

    /// <summary>
    /// The technology entry behind a nation power used from a button, for the player's nation,
    /// by the name the game's table gives it, so that its notice follows the table like any other
    /// power's: Korea's Martial Arts and Zen Master and England's Bombardment are not announced
    /// there, the Monsoon, the Secret Service (the United Kingdom's Secret Agents) and the
    /// Militia are. -1 when the table has none (Colonialism).
    /// </summary>
    private int FindPowerEntry(PowerKind power, Nation? nation)
    {
        bool modern = nation is not null && Nation.Modern.Contains(nation);
        string? name = power switch
        {
            PowerKind.MartialArts => "Cal-Banzai Calamity (KOR)",
            PowerKind.ZenMaster => "Cal-Fanaticism Calamity",
            PowerKind.Monsoon => "CivPow-Meteorology",
            PowerKind.SecretService => modern ? "CivPow-Field Report (Infiltration) - UK" : "CivPow-Field Report (Infiltration) - ENG",
            PowerKind.Bombardment => "ACTION - Indirect fire (unpack)",
            PowerKind.Militia => modern ? "CivPow-Militia (Bundeswere) - French" : "CivPow-Militia (Bundeswere) - Franks",
            _ => null,
        };
        if (name is null)
        {
            return -1;
        }

        _powerEntries ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!_powerEntries.TryGetValue(name, out int id))
        {
            id = TechEntries().FirstOrDefault(entry => entry.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?.Id ?? -1;
            _powerEntries[name] = id;
        }

        return id;
    }

    /// <summary>The first row of the game's ability table whose name starts with the given text; null when there is none.</summary>
    private Calamity? FindCalamity(string namePrefix)
    {
        foreach (Calamity row in CalamityRows().Values.OrderBy(row => row.Index))
        {
            if (row.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }

        return null;
    }

    private IReadOnlyList<AbilityInfo> FindAbilities()
    {
        if (_abilityInfos is not null)
        {
            return _abilityInfos;
        }

        var found = new List<AbilityInfo>();
        _abilityInfos = found;
        IReadOnlyDictionary<int, Calamity>? rows = null;
        if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbcalamity.dat", out GameFile? file))
        {
            try
            {
                rows = CalamityTable.Read(_fileSystem.ReadAllBytes(file));
            }
            catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
            {
                GD.PushWarning($"The ability table could not be read: {exception.Message}");
            }
        }

        if (rows is null)
        {
            return found;
        }

        LoadSceneryTables();
        foreach (IGrouping<string, TechEntry> group in TechEntries().Where(entry => entry.Kind == TechKind.Calamity && entry.CalamityId > 0).GroupBy(entry => entry.Name))
        {
            TechEntry entry = group.First();
            if (!rows.TryGetValue(entry.CalamityId, out Calamity? row))
            {
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? picture) ? picture : null;
            GameObject? shot = row.ProjectileId > 0 && _objectsById is not null && _objectsById.TryGetValue(row.ProjectileId, out GameObject? projectile) ? projectile : null;
            GameObject? left = row.SpawnObjectId > 0 && _objectsById is not null && _objectsById.TryGetValue(row.SpawnObjectId, out GameObject? spawned) ? spawned : null;
            string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : TechDisplayName(entry.Name);
            found.Add(new AbilityInfo(
                entry.Id,
                entry.Name,
                name,
                HelpOf(entry),
                button?.TextureName,
                button?.Slot ?? 0,
                group.SelectMany(item => item.BuiltByObjectIds).Distinct().OrderBy(id => id).ToArray(),
                Math.Max(0, entry.Wood),
                Math.Max(0, entry.Gold),
                row)
            {
                ShotDamage = shot?.Attack ?? 0,
                ShotBlast = shot?.BlastRadius ?? 0f,
                ShotEdgeShare = shot?.BlastEdgeShare ?? 0f,
                ShotSpeed = shot?.Speed ?? 0f,
                ShotWeaponClass = shot?.WeaponClass ?? -1,
                LeftAttack = left?.Attack ?? 0,
                LeftRange = left?.AttackRange ?? 0f,
                LeftReloadSeconds = left?.ReloadSeconds ?? 0f,
                LeftBlast = left?.BlastRadius ?? 0f,
                LeftEdgeShare = left?.BlastEdgeShare ?? 0f,
            });
        }

        // Russia's Revolutionaries are an action of the citizen with no row in the ability table
        // ("CivPowSappers": 175 wood, "Suicide attack damages surrounding enemies"), beside the
        // Militia's. What the citizen turns into is the table's "Sapper 1", the one unit on foot
        // that the object table gives a bomb of its own ("Bomb for Explosive unit (sapper)").
        foreach (TechEntry entry in TechEntries().Where(entry => entry.Kind == TechKind.Action && entry.Name.StartsWith("CivPowSappers", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? picture) ? picture : null;
            GameObject? sapper = _objectsById?.Values.Where(item => item.ExplosionId > 0 && item.Speed > 0f && item.Name.StartsWith("Sapper", StringComparison.OrdinalIgnoreCase)).OrderBy(item => item.Id).FirstOrDefault();
            GameObject? bomb = sapper is not null && _objectsById is not null && _objectsById.TryGetValue(sapper.ExplosionId, out GameObject? charge) ? charge : null;
            string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : "Revolutionary";
            found.Add(new AbilityInfo(
                entry.Id,
                entry.Name,
                name,
                HelpOf(entry),
                button?.TextureName,
                button?.Slot ?? 0,
                entry.BuiltByObjectIds.Distinct().OrderBy(id => id).ToArray(),
                Math.Max(0, entry.Wood),
                Math.Max(0, entry.Gold),
                new Calamity(-1, entry.Name, 0, 0f, 0f, 0f, 0f, 0, 0f, sapper?.Id ?? 0, 0, 0, 0, 0, 0, bomb?.Id ?? 0))
            {
                ShotDamage = bomb?.Attack ?? 0,
                ShotBlast = bomb?.BlastRadius ?? 0f,
                ShotEdgeShare = bomb?.BlastEdgeShare ?? 0f,
                ShotWeaponClass = bomb?.WeaponClass ?? -1,
            });
        }

        // The Montgolfier Balloon's leaflets are an action ("Fire Propaganda") whose numbers are
        // the ability table's "Q Propaganda" row: 50 Power, 6 tiles around, 45 s, attacks 20% weaker.
        foreach (TechEntry entry in TechEntries().Where(entry => entry.Kind == TechKind.Action && entry.Name.Contains("Fire Propaganda", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            Calamity? row = rows.Values.FirstOrDefault(item => item.Name.Equals("Q Propaganda", StringComparison.OrdinalIgnoreCase));
            int[] balloons = _objectsById?.Values.Where(item => item.Name.Contains("Hot Air Balloon", StringComparison.OrdinalIgnoreCase)).Select(item => item.Id).OrderBy(id => id).ToArray() ?? Array.Empty<int>();
            if (row is null || balloons.Length == 0)
            {
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? picture) ? picture : null;
            string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : "Drop Propaganda Leaflets";
            found.Add(new AbilityInfo(entry.Id, entry.Name, name, HelpOf(entry), button?.TextureName, button?.Slot ?? 0, balloons, 0, 0, row));
        }

        // England's Oil Smithy ("Boiling Oil Prophet" in the object table: "Flaming oil attack
        // burns multiple targets") has no weapon of its own: its attack is the action "Fire
        // Boiling Oil (Attack ground)", "Engulf a target location in a river of flaming oil". The
        // ability table has two rows for it: "Q Boiling Oil Unit" (50 Power, the oil that is sent
        // out, with the action's own button) and "Q Boiling Oil Fire" (what burns where it lands).
        foreach (TechEntry entry in TechEntries().Where(entry => entry.Kind == TechKind.Action && entry.Name.Contains("Fire Boiling Oil", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            Calamity? oil = rows.Values.FirstOrDefault(item => item.Name.Equals("Q Boiling Oil Unit", StringComparison.OrdinalIgnoreCase));
            Calamity? fire = rows.Values.FirstOrDefault(item => item.Name.Equals("Q Boiling Oil Fire", StringComparison.OrdinalIgnoreCase));
            int[] smiths = _objectsById?.Values.Where(item => item.Name.Contains("Boiling Oil Prophet", StringComparison.OrdinalIgnoreCase)).Select(item => item.Id).OrderBy(id => id).ToArray() ?? Array.Empty<int>();
            if (oil is null || fire is null || smiths.Length == 0)
            {
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? picture) ? picture : null;
            GameObject? flow = oil.SpawnObjectId > 0 && _objectsById is not null && _objectsById.TryGetValue(oil.SpawnObjectId, out GameObject? sent) ? sent : null;
            string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : "Fire Boiling Oil";
            found.Add(new AbilityInfo(entry.Id, entry.Name, name, HelpOf(entry), button?.TextureName, button?.Slot ?? 0, smiths, 0, 0,
                fire with { PowerCost = oil.PowerCost, ProjectileId = flow?.Id ?? 0 })
            {
                ShotSpeed = flow?.Speed ?? 0f,
            });
        }

        // The Commando's Run is an action too; its numbers are his row of the special unit table
        // (1.6, 0.5, 30.0, 50). Read here as 1.6 times his speed for 30 seconds at 50 Power, after
        // the Knight's and the Cossack's charges in the same table (1.5 for 30000 ms at 50 and 75).
        foreach (TechEntry entry in TechEntries().Where(entry => entry.Kind == TechKind.Action && entry.Name.Equals("ACTION - Run", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            SpecialUnit? commando = null;
            if (_fileSystem is not null && _fileSystem.TryGetFile("db/dbspecialunittable.dat", out GameFile? specialFile))
            {
                try
                {
                    commando = SpecialUnitTable.Read(_fileSystem.ReadAllBytes(specialFile)).Values.FirstOrDefault(item => item.Name.Contains("Commando", StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception exception) when (exception is System.IO.IOException or System.IO.InvalidDataException)
                {
                    GD.PushWarning($"The special unit table could not be read: {exception.Message}");
                }
            }

            int[] runners = commando is null || _objectsById is null
                ? Array.Empty<int>()
                : _objectsById.Values.Where(item => item.SpecialUnitRow == commando.Index).Select(item => item.Id).OrderBy(id => id).ToArray();
            if (commando is null || runners.Length == 0 || commando.Share <= 1f || commando.Third <= 0f)
            {
                continue;
            }

            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? picture) ? picture : null;
            string name = _gameMenu?.TextOfString(entry.NameStringId) is { Length: > 0 } text ? text : "Run";
            found.Add(new AbilityInfo(
                entry.Id,
                entry.Name,
                name,
                HelpOf(entry),
                button?.TextureName,
                button?.Slot ?? 0,
                runners,
                0,
                0,
                new Calamity(-1, entry.Name, 0, commando.Share, commando.Second, 0f, 0f, (int)Math.Round(commando.Third * 1000f), 0f, 0, 0, 0, 0, 0, commando.EnterMilliseconds, 0)));
        }

        return found;
    }
}

/// <summary>A unit ability as the game's tables give it.</summary>
/// <param name="Id">Number of its technology entry.</param>
/// <param name="EntryName">The table's own name ("Cal-Panzer Faust").</param>
/// <param name="Name">The name players see.</param>
/// <param name="Help">Its help text, with the game's text codes.</param>
/// <param name="Icon">Its button's picture; null for none.</param>
/// <param name="Slot">Its place on the bar; 0 for none.</param>
/// <param name="Casters">The object types that use it.</param>
/// <param name="Wood">Wood it costs.</param>
/// <param name="Gold">Gold it costs.</param>
/// <param name="Row">Its row of the ability table.</param>
public sealed record AbilityInfo(int Id, string EntryName, string Name, string Help, string? Icon, int Slot, IReadOnlyList<int> Casters, int Wood, int Gold, Calamity Row)
{
    /// <summary>Attack of its shot's object.</summary>
    public int ShotDamage { get; init; }

    /// <summary>Blast radius of its shot, in tiles.</summary>
    public float ShotBlast { get; init; }

    /// <summary>Share of the damage at the rim of its shot's blast.</summary>
    public float ShotEdgeShare { get; init; }

    /// <summary>Speed of its shot, in the table's units.</summary>
    public float ShotSpeed { get; init; }

    /// <summary>Weapon class of its shot; -1 when unknown.</summary>
    public int ShotWeaponClass { get; init; } = -1;

    /// <summary>Attack of the object it leaves on the map (the volcano).</summary>
    public int LeftAttack { get; init; }

    /// <summary>Range of that object, in tiles.</summary>
    public float LeftRange { get; init; }

    /// <summary>Seconds between that object's shots.</summary>
    public float LeftReloadSeconds { get; init; }

    /// <summary>Blast radius of that object's shots, in tiles.</summary>
    public float LeftBlast { get; init; }

    /// <summary>Share of the damage at the rim of that blast.</summary>
    public float LeftEdgeShare { get; init; }
}
