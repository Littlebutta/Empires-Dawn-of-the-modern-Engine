using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenEDMW.Assets.Database;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// Unit abilities: the "Cal-" entries of the game's technology table, used from a button for
/// Power. Prices, ranges, durations, shots and their buttons and texts are the tables' own. The
/// ability table does not label its other columns, so how each ability's remaining numbers are
/// read is noted where it is defined; where the tables give nothing at all the note says "guess".
/// </summary>
public partial class TerrainView
{
    /// <summary>Lists the unit abilities of the game's tables; set by the owner of the view.</summary>
    public Func<IReadOnlyList<AbilityInfo>>? AbilityLookup { get; set; }

    /// <summary>Gives the first row of the game's ability table whose name starts with a text; null for none.</summary>
    public Func<string, Calamity?>? CalamityLookup { get; set; }

    /// <summary>Finds what an object leaves where it comes down (a timed bomb, a look at the place); set by the browser.</summary>
    public Func<int, Aftermath?>? AftermathLookup { get; set; }

    /// <summary>
    /// The Arson project's fire, from its row of the ability table ("Q Arson (1 shot)": a fire
    /// of 45 s that takes 250 every 2 s). Which of the row's other numbers is the reach of a
    /// jump (5), its chance (0.1) and the most buildings it may jump to (5) is MY READING,
    /// from the same places in the plague's row (0.2 "the chance a plague spreads").
    /// </summary>
    private void DefineArsonFire(SimWorld world)
    {
        if (CalamityLookup?.Invoke("Q Arson (1 shot)") is not { } row || row.ValueB <= 0 || row.ValueC <= 0 || row.DurationMilliseconds <= 0)
        {
            return;
        }

        int Ticks(int milliseconds) => Math.Max(1, (int)Math.Round(milliseconds * SimWorld.TicksPerSecond / 1000.0));
        var fire = new ArsonFire(row.ValueB, Ticks(row.ValueC), Ticks(row.DurationMilliseconds), Fix64.FromFloatData(row.First),
            Math.Clamp((int)Math.Round(row.Second * 100f), 0, 100), Math.Max(0, row.ValueA));
        world.DefineArson(fire);
        GD.Print($"Arson fire: {fire.Damage} every {row.ValueC} ms for {row.DurationMilliseconds} ms; jumps {row.First} tiles with {fire.SpreadPercent}% each time, to {fire.MostSpreads} buildings at most");
    }

    private readonly Dictionary<int, AbilityInfo> _abilityInfo = new();
    private readonly Dictionary<(int Ability, int From, int Caster), int> _zoneLoops = new();
    private int _aimingAbility;
    private int _abilityUsesShown;
    private int _zoneShotsShown;
    private int _explosionsShown;

    /// <summary>The casting effect, the lasting effect of its zone, and the sound of each ability, by a part of its table name.</summary>
    private static readonly (string Words, string Cast, string Zone, string Sound)[] AbilityLooks =
    {
        ("Whirling Thunder", "sfx_xbladetrail", "", "pow-battlecry"),
        ("CivPowSappers", "", "", ""),
        ("Fire Propaganda", "sfx_xpropaganda", "", ""),
        ("ACTION - Run", "sfx_xbanzai", "", ""),
        ("Banzai", "sfx_xbanzai", "", "pow-battlecry"),
        ("Bulldoze", "sfx_xstampede", "", "exp-rock 1"),
        ("Stampede", "sfx_xstampedecast1", "", "pow-battlecry"),
        ("Noble Charge", "noble charge", "", "pow-battlecry"),
        ("Cal-Charge", "sfx_xbanzai", "", "pow-battlecry"),
        ("Paralysis", "sfx_xparalysis", "", "pow-panic war drum"),
        ("Chainshot", "sfx_xchainshot", "", ""),
        ("Caltrops", "sfx_xcaltrops", "sfx_xcaltropgrounding", ""),
        ("Barrage", "sfx_xbarrage", "", ""),
        ("Molotov", "sfx_xmolotov", "", "exp-flame burst"),
        ("Panzer Faust", "", "", ""),
        ("White Phosphorus", "sfx_xwhitephospherus", "", "exp-flame burst"),
        ("Torpedo Run", "sfx_xtorpedowake", "", ""),
        ("Flaming Arrow", "sfx_xflamearrowimpact", "", "game-fire 2"),
        ("Cow Projectile", "sfx_xbiocow", "biochem", ""),
        ("Gas Attack", "sfx_xbiochemshell", "biochem", ""),
        ("Smoke Screen", "sfx_xsmokescreen", "sfx_xsmokescreen2", ""),
        ("Encouragement", "sfx_xencouragement", "", "pow-rage"),
        ("SAS Bomb", "sfx_xsasbomb", "", ""),
        ("Demolish", "sfx_xtimebombclock", "", ""),
        ("Explosive Charge", "sfx_xpowderkegexplosion", "", "exp-rock 1"),
        ("Powder Keg", "sfx_xpowderkegexplosion", "", "exp-rock 1"),
        ("Convert Buildings", "sfx_xconverting", "", ""),
        ("Raise Dead", "sfx_xraisedeaddone", "", "pow - veteran status"),
        ("Sonar", "sfx_xsonarreturn", "", ""),
        ("Artillery Barrage", "sfx_xcommandlocation", "", ""),
        ("Volcano", "sfx_xvolcanogrow", "sfx_xvolcano", "exp-rock 1"),
        ("Earthquake", "sfx_xearthquake2", "sfx_xearthquake2", "exp-rock 1"),
        ("Plague", "sfx_xplaguerats", "", ""),
        ("Malaria", "leprosy", "", ""),
    };

    private static int AbilityTicks(int milliseconds) => Math.Max(1, milliseconds * SimWorld.TicksPerSecond / 1000);

    /// <summary>Hands a new world the unit abilities of the tables and the units that use them.</summary>
    private void DefineAbilities(SimWorld world, SortedDictionary<int, SceneryModel> models)
    {
        _abilityInfo.Clear();
        _aimingAbility = 0;
        IReadOnlyList<AbilityInfo>? infos = AbilityLookup?.Invoke();
        if (infos is null || infos.Count == 0)
        {
            return;
        }

        var ships = new SortedSet<int>();
        var buildings = new SortedSet<int>();
        var capturable = new SortedSet<int>();
        var humans = new SortedSet<int>();
        var landUnits = new SortedSet<int>();
        var vehicles = new SortedSet<int>();
        foreach ((int type, SceneryModel model) in models)
        {
            if (_buildingFootprints.ContainsKey(type))
            {
                buildings.Add(type);
                if (!model.Name.Contains("Town Center", StringComparison.OrdinalIgnoreCase) && !model.Name.Contains("Tower", StringComparison.OrdinalIgnoreCase)
                    && !model.Name.Contains("Wall", StringComparison.OrdinalIgnoreCase) && !model.Name.Contains("Gate", StringComparison.OrdinalIgnoreCase)
                    && !model.Name.Contains("Wonder", StringComparison.OrdinalIgnoreCase))
                {
                    // "Capture a Building for your own use (except Town Centers or Towers)."
                    capturable.Add(type);
                }
            }
            else if (IsShipModel(model))
            {
                ships.Add(type);
            }
            else if (model.Speed > 0f && !model.Flies && model.FamilyId != BuildingFamily)
            {
                landUnits.Add(type);
                if (_unitSetTable is not null && _unitSetTable.Contains(HumanUnitSet, model.FamilyId, type))
                {
                    humans.Add(type);
                }
                else
                {
                    vehicles.Add(type);
                }
            }
        }

        var demolishable = new SortedSet<int>(buildings);
        demolishable.UnionWith(vehicles);
        int defined = 0;
        int casters = 0;
        foreach (AbilityInfo info in infos)
        {
            AbilityDefinition? ability = MakeAbility(info, ships, buildings, capturable, humans, landUnits, vehicles, demolishable);
            if (ability is null)
            {
                continue;
            }

            bool used = false;
            foreach (int caster in info.Casters)
            {
                if (!models.TryGetValue(caster, out SceneryModel? model))
                {
                    continue;
                }

                if (info.EntryName.StartsWith("CivPowSappers", StringComparison.OrdinalIgnoreCase) && !model.Name.Contains("(Russia)", StringComparison.OrdinalIgnoreCase))
                {
                    // The table lists every citizen under it; the Revolutionaries are Russia's power.
                    continue;
                }

                if (info.EntryName.Contains("Banzai", StringComparison.OrdinalIgnoreCase) && !model.Name.Contains("(USA)", StringComparison.OrdinalIgnoreCase))
                {
                    // The table lists one set of foot soldiers under both Banzai rows; Charge! is the Americans'.
                    continue;
                }

                if (ability.Power > 0 && model.PowerMax <= 0)
                {
                    // A caster the table gives no Power cannot pay for it.
                    continue;
                }

                if (model.PowerMax > 0 && model.PowerRecharge <= 0f)
                {
                    // The Surgeon's Power does not come back on its own: only a house or a supply wagon restores it.
                    world.DefineUnitPower(caster, model.PowerMax, Fix64.Zero);
                }

                if (ability.Kind == AbilityKind.Become && !DefineBecomingType(world, ability.BecomesType, info.Name))
                {
                    // The game has no model for what the caster would turn into.
                    continue;
                }

                world.DefineCaster(caster, ability.Id);
                if (ability.Kind == AbilityKind.Shell && world.IsFlagshipType(caster))
                {
                    // The flagship's special ammunition is this ability: it is fired from its button.
                    world.DefineFlagship(caster, 0, 0);
                }

                used = true;
                casters++;
            }

            if (used)
            {
                world.DefineAbility(ability);
                _abilityInfo[ability.Id] = info;
                defined++;
            }
        }

        GD.Print($"Abilities: {defined} of the table's {infos.Count} entries are in play, used by {casters} unit types");
    }

    /// <summary>
    /// Makes known to the world a kind of unit that nobody trains and that only comes from an
    /// ability (the Revolutionary): its numbers from the object table, its room on the ground,
    /// its bomb. False when the game has no model for it.
    /// </summary>
    private bool DefineBecomingType(SimWorld world, int typeId, string name)
    {
        if (_resolveScenery?.Invoke(typeId) is not { } model || model.Model.Frames.Count == 0)
        {
            return false;
        }

        if (world.IsExploderType(typeId))
        {
            return true;
        }

        if (!world.HasUnitType(typeId))
        {
            world.DefineUnitType(new UnitType(typeId, StatsFor(model), Fix64.FromFloatData(Math.Max(0f, model.Speed) * SpeedScale), 0, 0, -1, 0, 0, 0, 0, 1));
            DefineGunHandling(world, typeId, model);
            if (model.FootprintX > 0f && model.FootprintY > 0f && model.FootprintX < 8f)
            {
                world.DefineUnitRadius(typeId, Fix64.FromFloatData((model.FootprintX + model.FootprintY) / 4f));
            }
        }

        _typeNames.TryAdd(typeId, name);
        if (DefineExploderOf(world, typeId, model))
        {
            _specialNotes[typeId] = $"blows up for {model.ExplosionDamage} within {model.ExplosionBlast:0.##} tiles";
        }

        return true;
    }

    /// <summary>
    /// Turns a table entry into the simulation's terms; null for entries that are something
    /// else here already (Monsoon, Martial Arts, Zen Master, Secret Service, the Cho-ku-nu's
    /// magazine) or are not abilities of the finished game.
    /// </summary>
    private AbilityDefinition? MakeAbility(
        AbilityInfo info, SortedSet<int> ships, SortedSet<int> buildings, SortedSet<int> capturable, SortedSet<int> humans,
        SortedSet<int> landUnits, SortedSet<int> vehicles, SortedSet<int> demolishable)
    {
        Calamity row = info.Row;
        string name = info.EntryName;
        bool Has(string words) => name.Contains(words, StringComparison.OrdinalIgnoreCase);
        static Fix64 Tiles(float value) => Fix64.FromFloatData(Math.Max(0f, value));

        AbilityDefinition Basic(AbilityKind kind, AbilityTarget target) => new(info.Id, kind, target)
        {
            Power = row.PowerCost,
            Wood = info.Wood,
            Gold = info.Gold,
            Range = Tiles(row.Range),
            DurationTicks = AbilityTicks(row.DurationMilliseconds),
        };

        // A shot flies as fast as other shots do, and bursts as its own object in the table says.
        AbilityDefinition Shot(AbilityTarget target) => Basic(AbilityKind.Shell, target) with
        {
            Damage = info.ShotDamage,
            BlastRadius = Tiles(info.ShotBlast),
            BlastEdgePercent = (int)Math.Round(Math.Clamp(info.ShotEdgeShare, 0f, 1f) * 100f),
            ProjectileType = Math.Max(0, row.ProjectileId),
            ProjectileSpeedPerTick = Fix64.FromFloatData((info.ShotSpeed > 0.01f ? info.ShotSpeed * ProjectileSpeedScale : 10f) / SimWorld.TicksPerSecond),
            WeaponClass = info.ShotDamage > 0 ? info.ShotWeaponClass : -1,
        };

        if (Has("ACTION - Run"))
        {
            // The Commando "bursts into a run": faster for a while, for Power.
            return Basic(AbilityKind.Boost, AbilityTarget.None) with { Range = Fix64.Zero, SpeedPercent = Math.Max(100, (int)Math.Round(row.First * 100f)) };
        }

        if (Has("Fire Propaganda"))
        {
            // The balloon's leaflets: enemies around the place "do not attack as well". The row's
            // 20 is read as the percent their blows lose. It is dropped from where the balloon is.
            return Basic(AbilityKind.Weaken, AbilityTarget.Ground) with
            {
                Range = Tiles(Math.Max(row.Range, 1.5f)),
                Radius = Tiles(row.Radius),
                AttackPercent = Math.Clamp(100 - (int)Math.Round(row.First), 10, 100),
            };
        }

        if (Has("Fire Boiling Oil"))
        {
            // The Oil Smithy's river of flaming oil: the oil runs to the place and burns there.
            // The fire's row gives 20 hit points every 1000 ms for 10000 ms; its 2.0 is read as
            // how far around the place it burns (MY READING: the row's radius holds 4.0 as most
            // rows for single targets do). The oil burning along its way is not shown.
            return row.ValueB <= 0 || row.ValueC <= 0
                ? null
                : Basic(AbilityKind.Cloud, AbilityTarget.Ground) with
                {
                    Radius = Tiles(row.First > 0f ? row.First : 2f),
                    TickDamage = row.ValueB,
                    TickEvery = AbilityTicks(row.ValueC),
                    ProjectileType = Math.Max(0, row.ProjectileId),
                    ProjectileSpeedPerTick = Fix64.FromFloatData((info.ShotSpeed > 0.01f ? info.ShotSpeed * ProjectileSpeedScale : 10f) / SimWorld.TicksPerSecond),
                    TargetTypes = landUnits,
                };
        }

        if (Has("CivPowSappers"))
        {
            // Russia's Revolutionary: for its price in wood the citizen becomes the table's
            // "Sapper 1", who blows up with his first blow or from his Self Destruct button.
            return row.SpawnObjectId <= 0 || info.ShotDamage <= 0
                ? null
                : Basic(AbilityKind.Become, AbilityTarget.None) with { BecomesType = row.SpawnObjectId };
        }

        if (Has("Banzai Calamity (USA)"))
        {
            // "Charge!", the Americans' power: the table's Banzai row gives 60 s and the shares
            // 0.25 and 0.5. Reading them as a quarter more speed and half again the rate of
            // attack follows the help text of its Korean twin ("increase speed and rate of
            // attack"); which share is which is my reading, not a label in the table.
            return Basic(AbilityKind.Boost, AbilityTarget.None) with
            {
                Range = Fix64.Zero,
                SpeedPercent = 100 + Math.Clamp(Mathf.RoundToInt(row.First * 100f), 0, 300),
                HastePercent = 100 + Math.Clamp(Mathf.RoundToInt(row.Second * 100f), 0, 300),
            };
        }

        if (name.StartsWith("zzz", StringComparison.OrdinalIgnoreCase) || Has("DON'T DELETE") || Has("Meteorology") || Has("Banzai")
            || Has("Field Report") || Has("Fanaticism") || Has("Arrow Barrage"))
        {
            return null;
        }

        if (Has("Whirling Thunder"))
        {
            // +184 = 300, the blow; +120 = 1, its reach around the Highlander.
            return Basic(AbilityKind.Whirl, AbilityTarget.None) with { Damage = row.ValueA, Range = Tiles(Math.Max(1.5f, row.Range)), TargetTypes = landUnits };
        }

        if (Has("Bulldoze"))
        {
            // The special unit row "Q Bulldoze" names 9 beside its time; read as nine times the tank's blow (guess).
            int times = SpecialNumber(34, 9);
            return Basic(AbilityKind.Ram, AbilityTarget.Enemy) with { Range = Fix64.FromRatio(3, 2), AttackPercent = times * 100, TargetTypes = landUnits };
        }

        if (Has("Stampede"))
        {
            // The special unit row "Q Stampede": 30000 ms and 4, read as four times the blow on all beside it (guess).
            SpecialUnit? special = _specialUnitTable is not null && _specialUnitTable.TryGetValue(9, out SpecialUnit? found) ? found : null;
            return Basic(AbilityKind.Trample, AbilityTarget.None) with
            {
                DurationTicks = AbilityTicks(special is { EnterMilliseconds: > 0 } ? special.EnterMilliseconds : row.DurationMilliseconds),
                AttackPercent = SpecialNumber(9, 4) * 100,
            };
        }

        if (Has("Noble Charge"))
        {
            // +120 = 8: "all surrounding units"; the special unit row "Q Noble Charge" gives 1.5.
            return Basic(AbilityKind.Boost, AbilityTarget.None) with { Range = Fix64.Zero, Radius = Tiles(row.Range), SpeedPercent = SpecialShare(10, 150) };
        }

        if (Has("Cal-Charge"))
        {
            // "A temporary boost to Speed and Attack strength": 1.5 from "Q Charge", +184 = 125 read as the attack in percent.
            return Basic(AbilityKind.Boost, AbilityTarget.None) with { Range = Fix64.Zero, SpeedPercent = SpecialShare(14, 150), AttackPercent = Math.Max(100, row.ValueA) };
        }

        if (Has("Paralysis"))
        {
            // The table gives no area for it; two tiles around the place is a guess.
            return Basic(AbilityKind.Hold, AbilityTarget.Ground) with { Radius = Fix64.FromInt(2), Frightens = true, TargetTypes = landUnits };
        }

        if (Has("Chainshot"))
        {
            return Basic(AbilityKind.Hold, AbilityTarget.Enemy) with { TargetTypes = ships };
        }

        if (Has("Caltrops"))
        {
            // "Slows down and damages enemy units": the special unit row "Q Caltrops" gives 15000 ms and 1000 ms;
            // half speed and 20 a second are guesses.
            SpecialUnit? special = _specialUnitTable is not null && _specialUnitTable.TryGetValue(35, out SpecialUnit? found) ? found : null;
            return Basic(AbilityKind.Cloud, AbilityTarget.Ground) with
            {
                Radius = Tiles(Math.Max(1.5f, row.Third)),
                DurationTicks = AbilityTicks(special is { EnterMilliseconds: > 0 } ? special.EnterMilliseconds : 15000),
                TickDamage = 20,
                TickEvery = AbilityTicks(special is { LeaveMilliseconds: > 0 } ? special.LeaveMilliseconds : 1000),
                SpeedPercent = 50,
                ProjectileType = Math.Max(0, row.ProjectileId),
                ProjectileSpeedPerTick = Fix64.FromFloatData((info.ShotSpeed > 0.01f ? info.ShotSpeed * ProjectileSpeedScale : 10f) / SimWorld.TicksPerSecond),
                TargetTypes = landUnits,
            };
        }

        if (Has("Barrage Calamity") || Has("Turtle Boat Barrage") || Has("Tower Barrage"))
        {
            // +100 = 9 shots, +108 = 1.5 tiles of spread.
            return Shot(AbilityTarget.Ground) with { Shots = Math.Clamp((int)row.First, 1, 32), Spread = Tiles(row.Third) };
        }

        if (Has("Molotov"))
        {
            return Shot(AbilityTarget.Ground);
        }

        if (Has("Panzer Faust"))
        {
            // "Fires a vehicle-killing projectile": the shot's own 750, and +184 = 50 read as the share of the vehicle's hit points.
            return Shot(AbilityTarget.Enemy) with { SharePercent = Math.Clamp(row.ValueA, 0, 100), TargetTypes = vehicles };
        }

        if (Has("White Phosphorus"))
        {
            // "Ignites the target, which bursts into flame": the shell's blast, then +188 every +192 ms.
            return Shot(AbilityTarget.Enemy) with { TickDamage = row.ValueB, TickEvery = AbilityTicks(row.ValueC) };
        }

        if (Has("Torpedo Run"))
        {
            // "Annihilates ships", "severe damage": +184 = 70 read as the share of the ship's hit points.
            return Shot(AbilityTarget.Enemy) with { Damage = 0, BlastRadius = Fix64.Zero, SharePercent = Math.Clamp(row.ValueA, 0, 100), TargetTypes = ships };
        }

        if (Has("Flaming Arrow"))
        {
            // "Sets the target on fire, which does continual damage for a time": +188 every +192 ms.
            return Shot(AbilityTarget.Enemy) with { Damage = 0, BlastRadius = Fix64.Zero, TickDamage = row.ValueB, TickEvery = AbilityTicks(row.ValueC) };
        }

        if (Has("Cow Projectile") || Has("Gas Attack"))
        {
            // The cloud: +108 its radius, +184 its damage every +188 ms.
            return Basic(AbilityKind.Cloud, AbilityTarget.Ground) with
            {
                Radius = Tiles(row.Third > 0f ? row.Third : 1.5f),
                TickDamage = row.ValueA,
                TickEvery = AbilityTicks(row.ValueB),
                ProjectileType = Math.Max(0, row.ProjectileId),
                ProjectileSpeedPerTick = Fix64.FromFloatData((info.ShotSpeed > 0.01f ? info.ShotSpeed * ProjectileSpeedScale : 10f) / SimWorld.TicksPerSecond),
                TargetTypes = landUnits,
            };
        }

        if (Has("Smoke Screen"))
        {
            // "Lowers the line of sight and range of enemy units within": by half is a guess; its
            // area effect row gives two tiles.
            return Basic(AbilityKind.Cloud, AbilityTarget.Ground) with
            {
                Radius = Tiles(Math.Max(2f, row.Third)),
                SightPercent = 50,
                ProjectileType = Math.Max(0, row.ProjectileId),
                ProjectileSpeedPerTick = Fix64.FromFloatData((info.ShotSpeed > 0.01f ? info.ShotSpeed * ProjectileSpeedScale : 10f) / SimWorld.TicksPerSecond),
            };
        }

        if (Has("Encouragement"))
        {
            // "Kills the unit... the survivors attack faster and take less battle damage". The exe
            // (FUN_004cd346, row 43) adds +100 (2.0) to the unit's attack-rate factor, which starts
            // at 1, so the rest after each blow runs out three times as fast; and it takes 10% off
            // every blow (FUN_006b8e64). Six tiles around is still a guess (+172 is 0).
            return Basic(AbilityKind.Boost, AbilityTarget.Friend) with
            {
                Sacrifice = true,
                Radius = Fix64.FromInt(6),
                HastePercent = 100 + (int)Math.Clamp(row.First * 100f, 0f, 400f),
                DamageTakenPercent = 90,
                TargetTypes = humans,
            };
        }

        if (Has("SAS Bomb"))
        {
            // +140 the fuse, +180 = 100 read as the share of the building it takes.
            return Basic(AbilityKind.Bomb, AbilityTarget.Enemy) with { DelayTicks = AbilityTicks(row.DurationMilliseconds), SharePercent = Math.Clamp(row.Count, 1, 100), TargetTypes = buildings };
        }

        if (Has("Demolish"))
        {
            return Basic(AbilityKind.Bomb, AbilityTarget.Enemy) with { DelayTicks = AbilityTicks(row.DurationMilliseconds), SharePercent = Math.Clamp(row.Count, 1, 100), TargetTypes = demolishable };
        }

        if (Has("Explosive Charge") || Has("Powder Keg"))
        {
            // "Reduces it to rubble, which must be removed before mining can resume": +180 = 300 read as seconds.
            return Basic(AbilityKind.Rubble, AbilityTarget.Node) with { DurationTicks = Math.Max(1, row.Count) * SimWorld.TicksPerSecond };
        }

        if (Has("Convert Buildings"))
        {
            return Basic(AbilityKind.Capture, AbilityTarget.Enemy) with { DelayTicks = AbilityTicks(row.DurationMilliseconds), TargetTypes = capturable };
        }

        if (Has("Raise Dead"))
        {
            // "Life-saving surgery on a mortally wounded unit": the unit comes back with half its hit points (guess).
            // The manual: revived enemies join your side. Troops only, not machines.
            return Basic(AbilityKind.Revive, AbilityTarget.Ground) with { Range = Fix64.FromRatio(3, 2), Radius = Fix64.FromInt(2), SharePercent = 50, TargetTypes = humans };
        }

        if (Has("Sonar"))
        {
            // +180 names its area effect row: the detection radius.
            float radius = _areaEffectTable is not null && _areaEffectTable.TryGetValue(row.Count, out AreaEffect? effect) && effect.Radius > 0f ? effect.Radius : 5f;
            return Basic(AbilityKind.Detect, AbilityTarget.None) with { Range = Fix64.Zero, Radius = Tiles(radius) };
        }

        if (Has("Artillery Barrage"))
        {
            // +100 = 20 shells over +140 ms inside +172 tiles; each is the "Artillery Barrage projectile" (450, blast 1.25).
            return Basic(AbilityKind.Barrage, AbilityTarget.Ground) with
            {
                Radius = Tiles(row.Radius > 0f ? row.Radius : 4f),
                Shots = Math.Clamp((int)row.First, 1, 100),
                Damage = info.ShotDamage > 0 ? info.ShotDamage : 450,
                BlastRadius = Tiles(info.ShotBlast > 0f ? info.ShotBlast : 1.25f),
                BlastEdgePercent = info.ShotDamage > 0 ? (int)Math.Round(Math.Clamp(info.ShotEdgeShare, 0f, 1f) * 100f) : 25,
                WeaponClass = info.ShotDamage > 0 ? info.ShotWeaponClass : -1,
            };
        }

        if (Has("Volcano"))
        {
            // The volcano is an object of the table: it throws a rock of its attack as often as it reloads, as far as it reaches.
            return Basic(AbilityKind.Volcano, AbilityTarget.Ground) with
            {
                Radius = Tiles(info.LeftRange > 0f ? info.LeftRange : 9f),
                Damage = info.LeftAttack > 0 ? info.LeftAttack : 600,
                BlastRadius = Tiles(info.LeftBlast > 0f ? info.LeftBlast : 1.5f),
                BlastEdgePercent = (int)Math.Round(Math.Clamp(info.LeftEdgeShare, 0f, 1f) * 100f),
                TickEvery = AbilityTicks((int)((info.LeftReloadSeconds > 0f ? info.LeftReloadSeconds : 2f) * 1000f)),
            };
        }

        if (Has("Earthquake"))
        {
            // "Heavily damages buildings": +180 = 5 shocks, +184 = 60 read as the share of their hit points in all.
            return Basic(AbilityKind.Quake, AbilityTarget.Ground) with
            {
                Radius = Tiles(row.Radius > 0f ? row.Radius : 6f),
                Shots = Math.Clamp(row.Count, 1, 50),
                SharePercent = Math.Clamp(row.ValueA, 1, 100),
                TargetTypes = buildings,
            };
        }

        if (Has("Plague"))
        {
            // "Slowly kills them and can spread": +188 = 20 every +184 = 3000 ms, +104 = 0.2 the chance to spread.
            // The table gives no area; a tile and a half around the place is a guess.
            return Basic(AbilityKind.Sicken, AbilityTarget.Ground) with
            {
                Radius = Fix64.FromRatio(3, 2),
                TickDamage = row.ValueB,
                TickEvery = AbilityTicks(row.ValueA),
                SpreadPercent = (int)Math.Clamp(row.Second * 100f, 0f, 100f),
                TargetTypes = landUnits,
            };
        }

        if (Has("Malaria"))
        {
            // Bad Karma, "decreasing their health over time": +184 = 50 every +192 = 1000 ms; +104 = 2 read as its radius.
            return Basic(AbilityKind.Sicken, AbilityTarget.Ground) with
            {
                Radius = Tiles(row.Second > 0f ? row.Second : 2f),
                TickDamage = row.ValueA,
                TickEvery = AbilityTicks(row.ValueC),
                TargetTypes = landUnits,
            };
        }

        return null;
    }

    /// <summary>The whole number a special unit row carries beside its time (its +124), or a fallback.</summary>
    private int SpecialNumber(int row, int fallback) =>
        _specialUnitTable is not null && _specialUnitTable.TryGetValue(row, out SpecialUnit? special) && special.LeaveMilliseconds is > 0 and < 100
            ? special.LeaveMilliseconds
            : fallback;

    /// <summary>A special unit row's share (its +108) in percent, or a fallback.</summary>
    private int SpecialShare(int row, int fallback) =>
        _specialUnitTable is not null && _specialUnitTable.TryGetValue(row, out SpecialUnit? special) && special.Share is > 0f and < 10f
            ? (int)Math.Round(special.Share * 100f)
            : fallback;

    /// <summary>The ability buttons of the first selected unit.</summary>
    private void AddAbilityButtons(int first, HashSet<int> used)
    {
        if (_world is null || _world.GetOwner(first) != _humanPlayer || _world.IsUnderConstruction(first))
        {
            return;
        }

        foreach (int id in _world.GetAbilities(first))
        {
            if (!_abilityInfo.TryGetValue(id, out AbilityInfo? info) || _world.GetAbility(id) is not { } ability)
            {
                continue;
            }

            int slot = info.Slot > 0 ? info.Slot : PowerButtonSlot;
            while (slot > 1 && !used.Add(slot))
            {
                slot--;
            }

            int most = 0;
            foreach (int unit in _selected)
            {
                if (_world.IsAlive(unit) && _world.GetOwner(unit) == _humanPlayer && _world.GetAbilities(unit).Contains(id))
                {
                    most = Math.Max(most, _world.GetUnitPower(unit));
                }
            }

            bool powered = most >= ability.Power;
            bool paid = _world.GetStockpile(_humanPlayer, ResourceKind.Wood) >= ability.Wood && _world.GetStockpile(_humanPlayer, ResourceKind.Gold) >= ability.Gold;
            string price = ability.Power > 0 ? $"{ability.Power} Power" : string.Empty;
            if (ability.Wood > 0 || ability.Gold > 0)
            {
                price += (price.Length > 0 ? ", " : string.Empty) + CostText(new TrainCost(ability.Wood, 0, 0, ability.Gold, 0));
            }

            string tip = !powered
                ? $"{info.Name}: needs {ability.Power} Power (has {most})"
                : _aimingAbility == id ? $"{info.Name}: now click on {AimWords(ability)} (right click to cancel)"
                : price.Length > 0 ? $"{info.Name} ({price})" : info.Name;
            float progress = !powered && ability.Power > 0 ? most / (float)ability.Power : _aimingAbility == id ? 1f : -1f;
            bool auto = AutoAbilityUsers(id, out int[] users) && Array.TrueForAll(users, unit => _world.IsAutoAbility(unit, id));
            if (_world.MayAutoAbility(id))
            {
                tip += auto ? " - Autoattack is on (right click to turn it off)" : " - right click for Autoattack";
            }

            _hudButtons.Add(new HudButton(slot, info.Icon, info.Name, tip, powered && paid, 0, progress) { Help = info.Help, Auto = auto, Key = TechKey(id) });
            _hudActions.Add(('y', id));
        }
    }

    /// <summary>The selected units of the human player that have an ability; false when there are none.</summary>
    private bool AutoAbilityUsers(int ability, out int[] users)
    {
        var found = new List<int>();
        if (_world is not null)
        {
            foreach (int unit in _selected)
            {
                if (_world.IsAlive(unit) && _world.GetOwner(unit) == _humanPlayer && _world.GetAbilities(unit).Contains(ability))
                {
                    found.Add(unit);
                }
            }
        }

        users = found.ToArray();
        return users.Length > 0;
    }

    /// <summary>
    /// A right click on an ability's button: Autoattack on for the selected units that have it,
    /// or off when all of them already use it on their own.
    /// </summary>
    private void ToggleAutoAbility(int ability)
    {
        if (_world is null || !_world.MayAutoAbility(ability) || !AutoAbilityUsers(ability, out int[] users))
        {
            Sounds?.Play("game-error");
            return;
        }

        bool on = !Array.TrueForAll(users, unit => _world.IsAutoAbility(unit, ability));
        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.AutoAbility, users, new FixVector2(on ? Fix64.One : Fix64.Zero, Fix64.Zero), ability));
        Sounds?.Play("game-select building");
    }

    /// <summary>
    /// F1: "A unit's special action (or first special action if there's more than one) can be
    /// activated by selecting the unit and pressing the F1 hotkey." True when the key was taken.
    /// </summary>
    private bool UseFirstSpecialAction()
    {
        if (_world is null || _selected.Count == 0 || _humanPlayer < 0)
        {
            return false;
        }

        CollectHudButtons();
        foreach (char wanted in "yGc")
        {
            for (int i = 0; i < _hudActions.Count; i++)
            {
                if (_hudActions[i].Kind == wanted && i < _hudButtons.Count && _hudButtons[i].Enabled)
                {
                    PressHudButton(i);
                    return true;
                }
            }
        }

        return false;
    }

    private static string AimWords(AbilityDefinition ability) => ability.Target switch
    {
        AbilityTarget.Enemy => "the target",
        AbilityTarget.Friend => "one of your units",
        AbilityTarget.Node => "a gold or stone mine",
        _ => "the map",
    };

    private void UseAbilityButton(int id)
    {
        if (_world is null || _selected.Count == 0 || _world.GetAbility(id) is not { } ability)
        {
            return;
        }

        if (ability.Target != AbilityTarget.None)
        {
            // It goes where the player clicks next.
            _aimingAbility = _aimingAbility == id ? 0 : id;
            _aimingPower = null;
            Sounds?.Play("game-select building");
            return;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UseAbility, _selected.ToArray(), FixVector2.Zero, id));
        Sounds?.Play("game-rally point");
    }

    /// <summary>A left click while an ability waits for its target: uses it there. True when the click was taken.</summary>
    private bool UseAbilityAt(Vector2 screenPoint)
    {
        if (_aimingAbility == 0 || _world is null)
        {
            return false;
        }

        int id = _aimingAbility;
        _aimingAbility = 0;
        if (_selected.Count == 0 || !TryPickGround(screenPoint, out Vector2 tile))
        {
            return true;
        }

        var place = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        if (_world.GetAbility(id) is { Target: AbilityTarget.Enemy or AbilityTarget.Friend } && _world.FindAbilityTarget(_humanPlayer, id, place) < 0)
        {
            Sounds?.Play("game-error");
            return true;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UseAbility, _selected.ToArray(), place, id));
        Sounds?.Play("game-rally point");
        return true;
    }

    private (string Cast, string Zone, string Sound) LookOf(int abilityId)
    {
        if (_abilityInfo.TryGetValue(abilityId, out AbilityInfo? info))
        {
            foreach ((string words, string cast, string zone, string sound) in AbilityLooks)
            {
                if (info.EntryName.Contains(words, StringComparison.OrdinalIgnoreCase))
                {
                    return (cast, zone, sound);
                }
            }
        }

        return (string.Empty, string.Empty, string.Empty);
    }

    /// <summary>Forgets what the last match showed.</summary>
    private void ResetAbilityLooks()
    {
        foreach (int loop in _zoneLoops.Values)
        {
            StopEffectLoop(loop);
        }

        _zoneLoops.Clear();
        _abilityUsesShown = 0;
        _zoneShotsShown = 0;
        _explosionsShown = 0;
        _aimingAbility = 0;
    }

    /// <summary>Shows the abilities used since the last frame, and the clouds and quakes that go on.</summary>
    private void ShowAbilities()
    {
        if (_world is null)
        {
            return;
        }

        bool Seen(int player, Vector2 tile) => player == _humanPlayer || _humanPlayer < 0
            || _world.IsTileVisible(_humanPlayer, (int)tile.X, (int)tile.Y);

        IReadOnlyList<SimWorld.AbilityUse> uses = _world.AbilityUses;
        if (_abilityUsesShown > uses.Count)
        {
            _abilityUsesShown = 0;
        }

        for (; _abilityUsesShown < uses.Count; _abilityUsesShown++)
        {
            SimWorld.AbilityUse use = uses[_abilityUsesShown];
            Vector2 tile = ToVector(use.At);
            if (_world.Tick - use.Tick > SimWorld.TicksPerSecond * 2 || !Seen(use.Player, tile))
            {
                continue;
            }

            (string cast, _, string sound) = LookOf(use.AbilityId);
            Vector3 at = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y));
            if (cast.Length > 0 && _world.GetAbility(use.AbilityId) is { Kind: not (AbilityKind.Shell or AbilityKind.Cloud) })
            {
                PlayEffect(cast, at, Basis.Identity, 1f);
            }

            if (sound.Length > 0)
            {
                Sounds?.Play(sound, 1f, use.Player == _humanPlayer ? null : tile);
            }
        }

        // Clouds, volcanoes and quakes show for as long as they last.
        var live = new HashSet<(int, int, int)>();
        foreach (SimWorld.AbilityZone zone in _world.AbilityZones)
        {
            var key = (zone.AbilityId, zone.From, zone.Caster);
            live.Add(key);
            if (_zoneLoops.ContainsKey(key))
            {
                continue;
            }

            Vector2 tile = ToVector(zone.Centre);
            (string cast, string loop, _) = LookOf(zone.AbilityId);
            Vector3 at = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y));
            float size = _world.GetAbility(zone.AbilityId) is { Kind: AbilityKind.Cloud } cloud ? Math.Max(0.6f, cloud.Radius.ToFloat() / 2f) : 1f;
            if (Seen(zone.Owner, tile) && cast.Length > 0 && _world.GetAbility(zone.AbilityId) is { Kind: AbilityKind.Cloud })
            {
                PlayEffect(cast, at, Basis.Identity, size);
            }

            _zoneLoops[key] = loop.Length > 0 ? StartEffectLoop(loop, at, Basis.Identity, size) : 0;
        }

        foreach ((int, int, int) key in new List<(int, int, int)>(_zoneLoops.Keys))
        {
            if (!live.Contains(key))
            {
                StopEffectLoop(_zoneLoops[key]);
                _zoneLoops.Remove(key);
            }
        }

        // The shells of a barrage and the rocks of a volcano burst where they land.
        IReadOnlyList<(int AbilityId, FixVector2 At, int Tick)> shots = _world.ZoneShots;
        foreach ((int abilityId, FixVector2 where, int tick) in shots)
        {
            if (tick <= _zoneShotsShown)
            {
                continue;
            }

            Vector2 tile = ToVector(where);
            if (_humanPlayer >= 0 && !_world.IsTileVisible(_humanPlayer, (int)tile.X, (int)tile.Y))
            {
                continue;
            }

            Vector3 at = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y));
            bool volcano = _world.GetAbility(abilityId) is { Kind: AbilityKind.Volcano };
            PlayEffect(volcano ? "sfx_xlavaimpact" : "sfx_xbombimpact", at, Basis.Identity, 1f);
            PlayEffectSound(volcano ? "exp-rock 1" : "exp-flame burst", at);
        }

        if (shots.Count > 0)
        {
            _zoneShotsShown = Math.Max(_zoneShotsShown, shots[^1].Tick);
        }

        // The walking bombs: each kind has an explosion of its own among the game's effects.
        IReadOnlyList<(int TypeId, FixVector2 At, int Tick)> bursts = _world.Explosions;
        foreach ((int typeId, FixVector2 where, int tick) in bursts)
        {
            if (tick <= _explosionsShown)
            {
                continue;
            }

            Vector2 tile = ToVector(where);
            if (_humanPlayer >= 0 && !_world.IsTileVisible(_humanPlayer, (int)tile.X, (int)tile.Y))
            {
                continue;
            }

            string kind = _resolveScenery?.Invoke(typeId)?.Name ?? string.Empty;
            string effect = kind.Contains("Demolition Ship", StringComparison.OrdinalIgnoreCase) ? "sfx_xdemoshipexplosion"
                : kind.Contains("Fire Ox", StringComparison.OrdinalIgnoreCase) ? "sfx_xfireoxexplosion"
                : "sfx_xsasexplosion";
            Vector3 at = ToWorld(tile.X, tile.Y, GroundHeight(tile.X, tile.Y));
            PlayEffect(effect, at, Basis.Identity, 1f);
            PlayEffectSound("exp-rock 1", at);
        }

        if (bursts.Count > 0)
        {
            _explosionsShown = Math.Max(_explosionsShown, bursts[^1].Tick);
        }
    }

    /// <summary>
    /// A computer player's units use their abilities: when an enemy the ability can be aimed at
    /// is within sight of a caster with the Power for it, one caster at a time.
    /// </summary>
    private void ComputerAbilities(int player)
    {
        if (_world is null || _abilityInfo.Count == 0)
        {
            return;
        }

        int used = 0;
        for (int id = 0; id < _playUnits.Count && used < 2; id++)
        {
            if (!_world.IsAlive(id) || _world.GetOwner(id) != player || _world.IsCasting(id) || _world.IsStowed(id))
            {
                continue;
            }

            if (_world.HasShield(id) && _world.GetTarget(id) is var aim and >= 0 && _world.IsAlive(aim))
            {
                // A Longswordsman raises his shield against those who shoot and lowers it against blades.
                bool shoots = _resolveScenery?.Invoke(_world.GetTypeId(aim)) is { AttackRange: > 2f };
                if (shoots != _world.IsShieldUp(id))
                {
                    Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.Shield, new[] { id }, FixVector2.Zero, shoots ? 1 : 0));
                }
            }

            foreach (int abilityId in _world.GetAbilities(id))
            {
                if (!_world.CanUseAbility(id, abilityId) || _world.GetAbility(abilityId) is not { } ability)
                {
                    continue;
                }

                Vector2 here = _playUnits[id].Current;
                int foe = NearestKnownEnemy(player, here, ability);
                bool fights = foe >= 0;
                FixVector2? place = ability.Kind switch
                {
                    // Self-buffs and the blow around the caster want the enemy at hand.
                    AbilityKind.Whirl when fights && here.DistanceTo(_playUnits[foe].Current) <= ability.Range.ToFloat() + 0.75f => FixVector2.Zero,
                    AbilityKind.Boost when ability.Target == AbilityTarget.None && fights && here.DistanceTo(_playUnits[foe].Current) <= 8f => FixVector2.Zero,
                    AbilityKind.Trample when fights && here.DistanceTo(_playUnits[foe].Current) <= 3f => FixVector2.Zero,
                    // A citizen turns Revolutionary when the enemy is upon it.
                    AbilityKind.Become when fights && here.DistanceTo(_playUnits[foe].Current) <= 5f => FixVector2.Zero,
                    AbilityKind.Detect when _world.IsShip(id) && _world.GetTarget(id) < 0 && _world.Tick % (SimWorld.TicksPerSecond * 90) < SimWorld.TicksPerSecond * 2 => FixVector2.Zero,
                    AbilityKind.Shell or AbilityKind.Cloud or AbilityKind.Hold or AbilityKind.Sicken or AbilityKind.Quake or AbilityKind.Volcano
                        or AbilityKind.Weaken or AbilityKind.Barrage or AbilityKind.Ram or AbilityKind.Bomb or AbilityKind.Capture when fights => _world.GetPosition(foe),
                    _ => null,
                };

                if (place is null || ability.Sacrifice || ability.Kind is AbilityKind.Revive or AbilityKind.Rubble)
                {
                    continue;
                }

                Issue(new PlayerCommand(_world.Tick + 1, player, CommandType.UseAbility, new[] { id }, place.Value, abilityId));
                used++;
                break;
            }
        }
    }

    /// <summary>The nearest enemy unit a player can see that an ability works on, within reach of its caster's sight; -1 for none.</summary>
    private int NearestKnownEnemy(int player, Vector2 from, AbilityDefinition ability)
    {
        float reach = Math.Max(ability.Range.ToFloat(), 6f) + 4f;
        int best = -1;
        float nearest = reach;
        for (int other = 0; other < _playUnits.Count; other++)
        {
            if (!_world!.IsAlive(other) || _world.GetOwner(other) == SimWorld.NeutralPlayer || _world.AreAllies(_world.GetOwner(other), player)
                || !_world.IsUnitVisibleTo(player, other) || (ability.TargetTypes is not null && !ability.TargetTypes.Contains(_world.GetTypeId(other))))
            {
                continue;
            }

            // Quakes and captures are for buildings, bombs and shots for either, the rest for units.
            bool wantsBuilding = ability.Kind is AbilityKind.Quake or AbilityKind.Capture;
            bool either = ability.Kind is AbilityKind.Bomb or AbilityKind.Shell or AbilityKind.Volcano or AbilityKind.Barrage;
            if (!either && _playUnits[other].Building != wantsBuilding)
            {
                continue;
            }

            float gap = from.DistanceTo(_playUnits[other].Current);
            if (gap < nearest)
            {
                nearest = gap;
                best = other;
            }
        }

        return best;
    }
}
