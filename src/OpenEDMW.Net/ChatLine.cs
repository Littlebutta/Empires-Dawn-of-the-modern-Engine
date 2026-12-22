using OpenEDMW.Sim;

namespace OpenEDMW.Net;

/// <summary>
/// Who a chat line is for, as the original's in-game chat box offers it (radio buttons "Allies",
/// "All", "Enemies" and "Custom" of the form "Chat In Game pop-up dialog"). The numbers are the
/// original's: Empires_DMW.exe keeps them in each player (+0xd6c) and in every chat message.
/// </summary>
public enum ChatTo : byte
{
    /// <summary>Everyone in the game.</summary>
    All = 0,

    /// <summary>The players the speaker counts as allies (team mates included), and the speaker.</summary>
    Allies = 1,

    /// <summary>The players the speaker does not count as allies, and the speaker.</summary>
    Enemies = 2,

    /// <summary>The players the speaker ticked in the alliance window's Chat column, and the speaker.</summary>
    Custom = 3,
}

/// <summary>
/// One line of chat as it travels: who said it, what, the speaker's player number in the match
/// (0 for the host's notices and for lines said in the lobby), who it is for, and for
/// <see cref="ChatTo.Custom"/> the players it was sent to, one bit per player number.
/// </summary>
public sealed record ChatLine(string Speaker, string Text, int Player = 0, ChatTo To = ChatTo.All, uint CustomPlayers = 0)
{
    /// <summary>The bit of a player in <see cref="CustomPlayers"/>; players past 31 have none.</summary>
    public static uint BitOf(int player) => player is > 0 and < 32 ? 1u << player : 0u;

    /// <summary>The bits of a set of players, for <see cref="CustomPlayers"/>.</summary>
    public static uint BitsOf(IEnumerable<int> players)
    {
        uint bits = 0;
        foreach (int player in players)
        {
            bits |= BitOf(player);
        }

        return bits;
    }

    /// <summary>
    /// Whether the player at a computer sees this line, as the original decides it on arrival
    /// (EEMInGameChat, handler 0x501d5d): the speaker always sees their own line and everyone sees
    /// a line for all; a line for allies reaches the players the speaker counts as allies (on the
    /// same team, or declared an ally by the speaker, whatever the other answered), a line for
    /// enemies the rest, and a custom line the players the speaker ticked. Notices reach everyone.
    /// </summary>
    public bool Reaches(SimWorld world, int receiver)
    {
        if (Player <= 0 || Player == receiver || To == ChatTo.All)
        {
            return true;
        }

        bool ally = SpeakerCountsAsAlly(world, Player, receiver);
        return To switch
        {
            ChatTo.Allies => ally,
            ChatTo.Enemies => !ally,
            ChatTo.Custom => (CustomPlayers & BitOf(receiver)) != 0,
            _ => true,
        };
    }

    /// <summary>
    /// Whether a speaker counts another player as an ally: the original looks at the speaker's own
    /// stance towards the other (its relation table, +0xd70), which a team sets both ways.
    /// </summary>
    public static bool SpeakerCountsAsAlly(SimWorld world, int speaker, int other)
    {
        int team = world.GetTeam(speaker);
        return (team > 0 && team == world.GetTeam(other)) || world.HasDeclaredAlly(speaker, other);
    }
}
