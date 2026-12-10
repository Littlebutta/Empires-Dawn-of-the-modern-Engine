using System;
using System.Collections.Generic;
using OpenEDMW.Sim;

namespace OpenEDMW.Client;

/// <summary>
/// The nation powers used from a button, as the game's manual tells them: Korean soldiers'
/// Martial Arts, the Korean temple's Zen Master and the Chinese commoners' Monsoon forecast.
/// The icons are the game's own (<c>but_xmartialarts</c>, <c>but_xzenmaster</c>); the game
/// lists no button for Monsoon, so its tropical storm icon stands in.
/// </summary>
public partial class TerrainView
{
    /// <summary>The bar has places 1 to 42; powers take the free ones counting down from 40 (41 and 42 are Replant and Move).</summary>
    private const int PowerButtonSlot = 40;

    /// <summary>Each player's nation powers, handed to the simulation when the match starts.</summary>
    public IReadOnlyDictionary<int, CivPowers>? PlayerPowers { get; set; }

    private void AddPowerButtons(int first, bool building, HashSet<int> used)
    {
        if (_world is null)
        {
            return;
        }

        void Add(PowerKind power, string icon, string name, string use)
        {
            int slot = PowerButtonSlot;
            while (slot > 1 && !used.Add(slot))
            {
                slot--;
            }

            int rest = _world.GetPowerRest(_humanPlayer, power);
            string tip = rest > 0 ? $"{name}: ready again in {(rest + SimWorld.TicksPerSecond - 1) / SimWorld.TicksPerSecond} s" : $"{name}: {use}";
            _hudButtons.Add(new HudButton(slot, icon, name, tip, rest == 0, 0, rest > 0 ? 1f - (rest / (float)SimWorld.PowerRestTicks) : -1f));
            _hudActions.Add(('w', (int)power));
        }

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
            Add(PowerKind.Monsoon, "but_xtropicalstormt", "Monsoon", "heavy rains slow every enemy unit for a while");
        }
    }

    private void UsePowerButton(PowerKind power)
    {
        if (_world is null || _selected.Count == 0)
        {
            return;
        }

        _world.Enqueue(new PlayerCommand(_world.Tick + 1, _humanPlayer, CommandType.UsePower, _selected.ToArray(), FixVector2.Zero, (int)power));
        Sounds?.Play("game-rally point");
    }
}
