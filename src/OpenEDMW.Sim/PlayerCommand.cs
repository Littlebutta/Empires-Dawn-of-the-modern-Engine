namespace OpenEDMW.Sim;

/// <summary>What a command asks units to do.</summary>
public enum CommandType
{
    /// <summary>Walk to a point.</summary>
    Move = 1,

    /// <summary>Stop where they are.</summary>
    Stop = 2,
}

/// <summary>
/// One order from a player. Human players, AI players and the network all hand the simulation
/// the same commands, and nothing else may change the game state.
/// </summary>
/// <param name="ExecuteTick">Simulation tick on which the command takes effect.</param>
/// <param name="PlayerId">Player who gave the order; it only affects that player's units.</param>
/// <param name="Type">What to do.</param>
/// <param name="UnitIds">Units the order is for.</param>
/// <param name="Target">Target point in tiles, for commands that need one.</param>
public sealed record PlayerCommand(
    int ExecuteTick,
    int PlayerId,
    CommandType Type,
    IReadOnlyList<int> UnitIds,
    FixVector2 Target);
