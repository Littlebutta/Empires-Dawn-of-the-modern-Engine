using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Ui;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Client;

/// <summary>
/// The unit abilities of the game's tables: every "Cal-" entry of the technology table with the
/// units that use it, its button, its texts, its row of the ability table and its shot's numbers.
/// </summary>
public partial class AssetBrowser
{
    private IReadOnlyList<AbilityInfo>? _abilityInfos;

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
        // ("CivPowSappers": 175 wood, "Suicide attack damages surrounding enemies"). The blast is
        // that of the table's "Bomb for Explosive unit (sapper)".
        foreach (TechEntry entry in TechEntries().Where(entry => entry.Kind == TechKind.Action && entry.Name.StartsWith("CivPowSappers", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            GameButton? button = entry.ButtonIndex > 0 && GameButtons().TryGetValue(entry.ButtonIndex, out GameButton? picture) ? picture : null;
            GameObject? bomb = _objectsById?.Values.FirstOrDefault(item => item.Name.Contains("Bomb for Explosive unit", StringComparison.OrdinalIgnoreCase));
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
                new Calamity(-1, entry.Name, 0, 0f, 0f, 0f, 0f, 0, 0f, 0, 0, 0, 0, 0, 0, bomb?.Id ?? 0))
            {
                ShotDamage = bomb?.Attack ?? 0,
                ShotBlast = bomb?.BlastRadius ?? 0f,
                ShotEdgeShare = bomb?.BlastEdgeShare ?? 0f,
                ShotWeaponClass = bomb?.WeaponClass ?? -1,
            });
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
