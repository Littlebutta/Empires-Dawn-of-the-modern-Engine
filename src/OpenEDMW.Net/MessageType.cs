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

    /// <summary>
    /// Host to everyone as the match starts: where it reaches each person's computer, so that
    /// they can find whoever takes over if the host leaves.
    /// </summary>
    Addresses = 14,

    /// <summary>Host to everyone: a person's computer left the match (it is not asked to take over).</summary>
    PeerGone = 15,

    /// <summary>
    /// Joiner to a new host after the old one left: the last turn it started and every sealed turn
    /// it holds, so that nobody misses a turn the old host sent to some but not all.
    /// </summary>
    Rejoin = 16,

    /// <summary>New host to everyone: everybody who came back is in; the match goes on.</summary>
    HostMoved = 17,

    /// <summary>Joiner to host: this computer's person pauses the match, or unpauses it.</summary>
    PauseRequest = 18,

    /// <summary>Host to a joiner: its person has used up their pauses ("You can't pause the game, you are over the pause limit").</summary>
    PauseRefused = 19,

    /// <summary>Host to everyone: the match goes on after a pause.</summary>
    Resume = 20,

    /// <summary>
    /// Host to a joiner in the lobby: the host's clock, to be sent straight back, as the
    /// original's connection check (NEMPlayerConnectionCheck) is.
    /// </summary>
    Ping = 21,

    /// <summary>Joiner to host: the clock of a <see cref="Ping"/>, sent back as it came (NEMPlayerConnectionCheckResponse).</summary>
    Pong = 22,

    /// <summary>Host to everyone in the lobby: each seat's ping in milliseconds, as the original's EEMUpdatePingStat.</summary>
    Pings = 23,

    /// <summary>
    /// Host to everyone in a match: at a turn most computers agreed on the game's checksum and
    /// these differed; they are out of the match ("Player '%s' is out-of-synch and has been
    /// removed from the game"), the host too when it was one of them.
    /// </summary>
    OutOfSync = 24,

    /// <summary>
    /// Host to a joiner the match has waited on too long: it is out ("You have been booted due
    /// to internet lag."); the others hear it dropped out.
    /// </summary>
    LagBoot = 25,

    /// <summary>
    /// Host to everyone in a match, about once a second while no turn goes out (a pause, or a wait
    /// on someone's computer): it is still there, and the player whose computer the match waits
    /// on (0 for none). A joiner that hears nothing from the host for long takes it for gone.
    /// </summary>
    HostWaiting = 26,
}
