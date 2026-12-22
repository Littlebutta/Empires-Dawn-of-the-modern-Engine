using System;
using System.Collections.Generic;
using Godot;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The nation powers used from a button, as the game's manual tells them: Korean soldiers'
/// Martial Arts, the Korean temple's Zen Master, the Chinese commoners' Monsoon forecast,
/// England's Secret Service (sent from the town centre) and Bombardment (field weapons), and the
/// Franks' Colonialism (fortress to fortress) and Militia (peasants become infantry). Icons
/// are the game's own where its technology table has an entry for the power; Monsoon has
/// none, so the tropical storm icon stands in.
/// </summary>
public partial class TerrainView
{
    /// <summary>The bar has places 1 to 42; powers take the free ones counting down from 40 (41 and 42 are Replant and Move).</summary>
    private const int PowerButtonSlot = 40;

    /// <summary>The power waiting for a click on the map (Secret Service, Colonialism); null when none.</summary>
    private PowerKind? _aimingPower;

    /// <summary>Each player's nation powers, handed to the simulation when the match starts.</summary>
    public IReadOnlyDictionary<int, CivPowers>? PlayerPowers { get; set; }

    private void AddPowerButtons(int first, bool building, HashSet<int> used)
    {
        if (_world is null)
        {
            return;
        }

        void Add(PowerKind power, string? icon, string name, string use, bool enabled = true)
        {
            int slot = PowerButtonSlot;
            while (slot > 1 && !used.Add(slot))
            {
                slot--;
            }

            // Casters with Power of their own pay from it; the button fills as the Power comes back.
            int price = SimWorld.PowerCost(power);
            int most = -1;
            if (price > 0)
            {
                foreach (int id in _selected)
                {
                    if (_world.GetOwner(id) == _humanPlayer && _world.GetUnitPowerMax(id) > 0)
                    {
                        most = Math.Max(most, _world.GetUnitPower(id));
                    }
                }
            }

            if (most >= 0)
            {
                bool ready = most >= price;
                string powerTip = !ready
                    ? $"{name}: needs {price} Power (has {most})"
                    : _aimingPower == power ? $"{name}: now click on the map (right click to cancel)" : $"{name}: {use} ({price} Power)";
                _hudButtons.Add(new HudButton(slot, icon, name, powerTip, ready && enabled, 0, ready ? (_aimingPower == power ? 1f : -1f) : most / (float)price) { Key = PowerKey(power) });
                _hudActions.Add(('w', (int)power));
                return;
            }

            int rest = _world.GetPowerRest(_humanPlayer, power);
            string tip = rest > 0
                ? $"{name}: ready again in {(rest + SimWorld.TicksPerSecond - 1) / SimWorld.TicksPerSecond} s"
                : _aimingPower == power ? $"{name}: now click on the map (right click to cancel)" : $"{name}: {use}";
            float total = power == PowerKind.WonderDrop ? SimWorld.WonderDropRestTicks : SimWorld.PowerRestTicks;
            float progress = rest > 0 ? Math.Max(0f, 1f - (rest / total)) : _aimingPower == power ? 1f : -1f;
            _hudButtons.Add(new HudButton(slot, icon, name, tip, rest == 0 && enabled, 0, progress) { Key = PowerKey(power) });
            _hudActions.Add(('w', (int)power));
        }

        string? Icon(string words, string? fallback = null) => ActionButtonLookup?.Invoke("~" + words).Icon ?? fallback;

        bool gatherer = _world.IsGatherer(first);
        if (!building && !gatherer && _world.GetAttackDamage(first) > 0 && _world.HasPower(_humanPlayer, CivPowers.MartialArts))
        {
            Add(PowerKind.MartialArts, "but_xmartialarts", "Martial Arts", "the chosen soldiers fight and move faster for a while, then tire");
        }

        if (building && _world.HasPower(_humanPlayer, CivPowers.ZenMaster)
            && _playUnits[first].Group.Model.Name.Contains("Temple", StringComparison.OrdinalIgnoreCase))
        {
            Add(PowerKind.ZenMaster, "but_xzenmaster", "Zen Master", "your units near the temple take half damage for a while");
        }

        if (!building && gatherer && _world.HasPower(_humanPlayer, CivPowers.Monsoon))
        {
            Add(PowerKind.Monsoon, "but_xtropicalstormt", "Monsoon", "heavy rain over a place near the citizen slows enemy units under it to a crawl and hurts aircraft (click, then click on the map)");
        }

        if (building && _world.HasPower(_humanPlayer, CivPowers.SecretService) && !_world.IsUnderConstruction(first)
            && _playUnits[first].Group.Model.Name.Contains("Town Center", StringComparison.OrdinalIgnoreCase))
        {
            Add(PowerKind.SecretService, Icon("Secret Service", "but_xsecretservice"), "Secret Service", $"an agent of the Crown lifts the fog of war over a place you choose for a while, for {SimWorld.SecretServiceGold} gold (click, then click on the map)", _world.GetStockpile(_humanPlayer, ResourceKind.Gold) >= SimWorld.SecretServiceGold);
        }

        if (!building && _world.HasPower(_humanPlayer, CivPowers.Bombardment) && _world.IsFieldWeapon(first))
        {
            bool dug = _world.IsBombarding(first);
            Add(
                PowerKind.Bombardment,
                Icon("Bombard", dug ? "but_xbombardmentup" : "but_xbombardmentdown"),
                dug ? "Limber Up" : "Bombardment",
                dug ? "the guns limber up and can move again" : "the guns dig in and fire in a high arc: stronger shot over a wider area, farther, but they cannot move");
        }

        if (!building && _world.HasPower(_humanPlayer, CivPowers.Colonialism) && _world.FortressesOf(_humanPlayer).Count >= 2)
        {
            Add(PowerKind.Colonialism, Icon("Colonialism"), "Colonialism", "the chosen units at one of your fortresses come out of another (click, then click near the fortress)");
        }

        if (building && !_world.IsUnderConstruction(first) && _world.GetWonderKind(first) == WonderKind.LincolnMemorial && _world.GetOwner(first) == _humanPlayer)
        {
            Add(PowerKind.WonderDrop, "but_xdropparatrooperst", "Paratroop Drop", "a plane flies in and drops paratroopers anywhere on the map you can see (click, then click on the map)");
        }

        if (!building && _selected.Exists(id => _world.HasParatroopers(id) && _world.GetOwner(id) == _humanPlayer))
        {
            Add(PowerKind.Paratroopers, "but_xdropparatrooperst", "Drop Paratroopers", "the plane flies to the place you choose and its soldiers jump, once (click, then click on the map)");
        }

        if (!building && gatherer && _world.HasPower(_humanPlayer, CivPowers.Militia) && _world.MilitiaTypeFor(_humanPlayer) is { } soldier)
        {
            TrainPrice price = _world.MilitiaPrice(_humanPlayer);
            var cost = new TrainCost(price.Wood, price.Stone, price.Food, price.Gold, 0);
            string becomes = _typeNames.GetValueOrDefault(soldier.TypeId, "infantry");
            Add(PowerKind.Militia, Icon("Militia", "but_xmilitiat"), "Militia", $"the chosen peasants join the militia and become {becomes} for good ({CostText(cost)} each)", CanAfford(_humanPlayer, cost));
        }
    }

    /// <summary>Whether the bar shows a unit's Power: it has some, and its owner's nation has an ability it could spend it on.</summary>
    private bool ShowsPower(int id)
    {
        if (_world is null || _world.GetUnitPowerMax(id) <= 0)
        {
            return false;
        }

        if (_world.GetAbilities(id).Count > 0)
        {
            return true;
        }

        int owner = _world.GetOwner(id);
        bool building = _playUnits[id].Building;
        bool gatherer = _world.IsGatherer(id);
        return (!building && gatherer && _world.HasPower(owner, CivPowers.Monsoon))
            || (!building && !gatherer && _world.GetAttackDamage(id) > 0 && _world.HasPower(owner, CivPowers.MartialArts))
            || (building && (_world.HasPower(owner, CivPowers.SecretService) || _world.HasPower(owner, CivPowers.ZenMaster)));
    }

    private void UsePowerButton(PowerKind power)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        if (power is PowerKind.SecretService or PowerKind.Colonialism or PowerKind.Paratroopers or PowerKind.WonderDrop or PowerKind.Monsoon)
        {
            // These go where the player clicks next.
            _aimingPower = _aimingPower == power ? null : power;
            _aimingAbility = 0;
            Sounds?.Play("game-select building");
            return;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UsePower, _selected.ToArray(), FixVector2.Zero, (int)power));
        Sounds?.Play("game-rally point");
    }

    /// <summary>A left click while a power waits for its place: uses it there. True when the click was taken.</summary>
    private bool UsePowerAt(Vector2 screenPoint)
    {
        if (_aimingPower is not { } power || _world is null)
        {
            return false;
        }

        _aimingPower = null;
        if (_selected.Count == 0 || !TryPickGround(screenPoint, out Vector2 tile))
        {
            return true;
        }

        var place = new FixVector2(Fix64.FromFloatData(tile.X), Fix64.FromFloatData(tile.Y));
        if (power == PowerKind.Paratroopers)
        {
            int[] planes = _selected.FindAll(id => _world.HasParatroopers(id) && _world.GetOwner(id) == _humanPlayer).ToArray();
            Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.DropTroops, planes, place));
            Sounds?.Play("game-rally point");
            return true;
        }

        Issue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UsePower, _selected.ToArray(), place, (int)power));
        Sounds?.Play("game-rally point");
        return true;
    }
}
