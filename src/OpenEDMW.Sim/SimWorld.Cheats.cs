namespace OpenEDMW.Sim;

/// <summary>
/// Cheats typed in the chat. They arrive as <see cref="CommandType.Cheat"/> commands like any
/// other order, so a cheat changes every computer's game on the same tick.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>What a stockpile is kept at while "/gooch" is on.</summary>
    public const int CheatStockpile = 1_000_000;

    /// <summary>What one of the original's single-resource cheats adds (0x57fe29, cases 5 to 8).</summary>
    public const int CheatHandful = 1000;

    /// <summary>What the original's big cheats add of each resource (0x57fe29, cases 11 and 21).</summary>
    public const int CheatRiches = 100_000;

    /// <summary>How far above a player's number <see cref="CheatCode.DestroyPlayer"/> spares the picked-out units.</summary>
    public const int DestroySparingPicked = 10;

    /// <summary>The four resources the original's stockpile cheats touch, in the order its "everything" cheats add them.</summary>
    private static readonly ResourceKind[] CheatResources = { ResourceKind.Stone, ResourceKind.Gold, ResourceKind.Wood, ResourceKind.Food };

    private readonly SortedSet<(int Player, CheatCode Code)> _cheats = new();

    /// <summary>True while a player has a cheat switched on.</summary>
    public bool HasCheat(int player, CheatCode code) => _cheats.Count > 0 && _cheats.Contains((player, code));

    /// <summary>True while a player's building, training and research take no time ("/gooch" or <see cref="CheatCode.KungFu"/>).</summary>
    private bool WorksAtOnce(int player) => _cheats.Count > 0 && (_cheats.Contains((player, CheatCode.Gooch)) || _cheats.Contains((player, CheatCode.KungFu)));

    /// <summary>How long an ability of a player rests: a second while <see cref="CheatCode.KungFu"/> or "/gooch" is on.</summary>
    private int RestTicks(int player, int ticks) => WorksAtOnce(player) ? Math.Min(ticks, TicksPerSecond) : ticks;

    /// <summary>Carries out a <see cref="CommandType.Cheat"/> command.</summary>
    private void UseCheat(PlayerCommand command)
    {
        int player = command.PlayerId;
        CheatCode code = (CheatCode)command.TargetUnitId;
        if (player <= NeutralPlayer || (_playerCount > 0 && player > _playerCount) || !Enum.IsDefined(code))
        {
            return;
        }

        switch (code)
        {
            case CheatCode.Gooch or CheatCode.KungFu or CheatCode.SeeAll:
                ToggleCheat(player, code);
                break;
            case CheatCode.Food:
                AddToStockpile(player, ResourceKind.Food, CheatHandful);
                break;
            case CheatCode.Wood:
                AddToStockpile(player, ResourceKind.Wood, CheatHandful);
                break;
            case CheatCode.Stone:
                AddToStockpile(player, ResourceKind.Stone, CheatHandful);
                break;
            case CheatCode.Gold:
                AddToStockpile(player, ResourceKind.Gold, CheatHandful);
                break;
            case CheatCode.Riches:
                AddRiches(player);
                break;
            case CheatCode.NoGold:
                EmptyStockpile(player, ResourceKind.Gold);
                break;
            case CheatCode.NoWood:
                EmptyStockpile(player, ResourceKind.Wood);
                break;
            case CheatCode.NoFood:
                EmptyStockpile(player, ResourceKind.Food);
                break;
            case CheatCode.NoStone:
                EmptyStockpile(player, ResourceKind.Stone);
                break;
            case CheatCode.NoStockpiles:
                foreach (ResourceKind kind in CheatResources)
                {
                    EmptyStockpile(player, kind);
                }

                break;
            case CheatCode.Win:
                if (!IsOver && !_defeated.Contains(player))
                {
                    DeclareWinner(player);
                }

                break;
            case CheatCode.Lose:
                if (!IsOver)
                {
                    _defeated.Add(player);
                    _wonderSince.Remove(player);
                }

                break;
            case CheatCode.Refuel:
                RefuelAircraft(player);
                break;
            case CheatCode.FullPower:
                FillPower(player);
                break;
            case CheatCode.Heal:
                HealAll(player);
                break;
            case CheatCode.Everything:
                // The original's "everything" cheat (0x57fe29 case 21): the riches, the map,
                // the quick work, full Power, full health.
                AddRiches(player);
                ToggleCheat(player, CheatCode.SeeAll);
                ToggleCheat(player, CheatCode.KungFu);
                FillPower(player);
                HealAll(player);
                break;
            case CheatCode.DestroyPlayer:
                DestroyPlayer(command.Target.X.FloorToInt(), command.UnitIds);
                break;
        }
    }

    private void ToggleCheat(int player, CheatCode code)
    {
        if (!_cheats.Remove((player, code)))
        {
            _cheats.Add((player, code));
            TopUpCheaters();
        }
    }

    /// <summary>Fills the stockpiles of players with "/gooch" on, before anything is paid for this tick.</summary>
    private void TopUpCheaters()
    {
        foreach ((int player, CheatCode code) in _cheats)
        {
            if (code != CheatCode.Gooch)
            {
                continue;
            }

            for (int kind = 0; kind < ResourceKindCount; kind++)
            {
                int missing = CheatStockpile - GetStockpile(player, (ResourceKind)kind);
                if (missing > 0)
                {
                    AddToStockpile(player, (ResourceKind)kind, missing);
                }
            }
        }
    }

    private void AddRiches(int player)
    {
        foreach (ResourceKind kind in CheatResources)
        {
            AddToStockpile(player, kind, CheatRiches);
        }
    }

    private void EmptyStockpile(int player, ResourceKind kind)
    {
        if ((uint)player < (uint)_stockpiles.Count)
        {
            _stockpiles[player][(int)kind] = 0;
        }
    }

    /// <summary>
    /// The original's refuel cheat (0x5807cd): every aircraft with a tank is full; one that turned
    /// for home on an empty tank flies again (its flight state back to 1), here back out to where
    /// it was going.
    /// </summary>
    private void RefuelAircraft(int player)
    {
        if (_aircraftFuel.Count == 0)
        {
            return;
        }

        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (!_alive[unit] || _owner[unit] != player || !NeedsFuel(unit))
            {
                continue;
            }

            bool wasEmpty = _fuelLeft.TryGetValue(unit, out int left) && left <= 0;
            _fuelLeft[unit] = FullTank(unit);
            if (wasEmpty && !_landedAt.ContainsKey(unit) && !_rolling.ContainsKey(unit) && !_outOfBombs.Contains(unit) && _flyingHome.Remove(unit))
            {
                _circling.Remove(unit);
                if (_returnTo.TryGetValue(unit, out FixVector2 back))
                {
                    _returnTo.Remove(unit);
                    FlyStraightTo(unit, back.X, back.Y);
                }
            }
        }
    }

    /// <summary>The original's Power cheat (0x580894): every unit of the player that holds Power is full.</summary>
    private void FillPower(int player)
    {
        if (_powerSpent.Count == 0)
        {
            return;
        }

        foreach (int unit in new List<int>(_powerSpent.Keys))
        {
            if (_alive[unit] && _owner[unit] == player)
            {
                RestorePower(unit);
            }
        }
    }

    /// <summary>
    /// The original's healing cheat (0x580848): every living unit of the player that is not still
    /// being built gets its full hit points (0x6f3a00 with the most, unit vtable +0x74).
    /// </summary>
    private void HealAll(int player)
    {
        for (int unit = 0; unit < _alive.Count; unit++)
        {
            if (_alive[unit] && _owner[unit] == player && _hitPoints[unit] > 0 && _buildLeft[unit] == 0)
            {
                _hitPoints[unit] = _maxHitPoints[unit];
            }
        }
    }

    /// <summary>
    /// The original's destroy cheat (0x5803af): everything the player owns is destroyed (unit
    /// vtable +0x78). With 10 added to the number the units in <paramref name="spared"/> are left.
    /// Aircraft in a hangar go with it.
    /// </summary>
    private void DestroyPlayer(int number, IReadOnlyList<int> spared)
    {
        int last = _playerCount > 0 ? _playerCount : _stockpiles.Count - 1;
        int victim = number;
        bool spare = false;
        if (victim <= NeutralPlayer || victim > last)
        {
            // The original also takes player 0, its world player; here the neutral player's
            // animals and wrecks are left alone.
            victim -= DestroySparingPicked;
            spare = true;
            if (victim <= NeutralPlayer || victim > last)
            {
                return;
            }
        }

        var keep = spare ? new SortedSet<int>(spared) : new SortedSet<int>();

        // Units that come out of a building or a ship as it goes are caught on the next pass.
        for (int pass = 0; pass < 3; pass++)
        {
            bool any = false;
            int count = _alive.Count;
            for (int unit = 0; unit < count; unit++)
            {
                if (!_alive[unit] || _owner[unit] != victim || keep.Contains(unit) || _landedAt.ContainsKey(unit))
                {
                    continue;
                }

                _hitter = -1;
                _hitPoints[unit] = 0;
                Die(unit);
                any = true;
            }

            if (!any)
            {
                break;
            }
        }
    }

    private void MixCheatState(Action<long> mix)
    {
        mix(_cheats.Count);
        foreach ((int player, CheatCode code) in _cheats)
        {
            mix(player);
            mix((long)code);
        }
    }
}
