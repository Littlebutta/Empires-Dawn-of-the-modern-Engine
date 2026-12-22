namespace OpenEDMW.Net;

/// <summary>The first byte of every network message.</summary>
public enum MessageType : byte
{
    /// <summary>Joiner to host: protocol, build and name.</summary>
    Hello = 1,

    /// <summary>Host to joiner: refused, with the reason.</summary>
    Refused = 2,

    /// <summary>Host to everyone: the lobby as it stands now, and which seat is theirs.</summary>
    LobbyState = 3,

    /// <summary>Joiner to host: a change to their own seat (nation, colour, team).</summary>
    SeatRequest = 4,

    /// <summary>Anyone: a chat line; the host passes joiners' lines on to everyone.</summary>
    Chat = 5,

    /// <summary>Host to everyone: the match starts with this setup.</summary>
    Start = 6,

    /// <summary>
    /// Host to everyone in a match: the host saved the game under a name at a tick; every
    /// computer writes the same saved game, as the original does ("Saving game as '%s' ...").
    /// </summary>
    SavedGame = 7,

    /// <summary>Joiner to host: commands given since the last batch.</summary>
    Commands = 10,

    /// <summary>Host to everyone: every command of one turn, sealed.</summary>
    TurnBundle = 11,

    /// <summary>Joiner to host: a turn was started, with the game's checksum at that moment.</summary>
    TurnAck = 12,

    /// <summary>Host to everyone: the games drifted apart at a turn.</summary>
    Desync = 13,
}
