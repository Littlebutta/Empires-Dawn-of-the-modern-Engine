namespace OpenEDMW.Sim;

/// <summary>
/// Cheats typed in the chat. They arrive as <see cref="CommandType.Cheat"/> commands like any
/// other order, so a cheat changes every computer's game on the same tick.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>What a stockpile is kept at while "/gooch" is on.</summary>
    public const int CheatStockpile = 1_000_000;

    private readonly SortedSet<(int Player, CheatCode Code)> _cheats = new();

    /// <summary>True while a player has a cheat switched on.</summary>
    public bool HasCheat(int player, CheatCode code) => _cheats.Count > 0 && _cheats.Contains((player, code));

    private void ToggleCheat(int player, CheatCode code)
    {
        if (player <= NeutralPlayer || !Enum.IsDefined(code))
        {
            return;
        }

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
