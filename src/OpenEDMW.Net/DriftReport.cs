using OpenEDMW.Sim;

namespace OpenEDMW.Net;

/// <summary>
/// What a computer knows when the games of a network match drifted apart: the checked turn,
/// its own checksum there with the hash of each part of its game (as
/// <see cref="SimWorld.ChecksumPartNames"/> lists them) and of each unit, the checksum the
/// others agreed on (the host's, when nobody can tell), and whose games differ in which parts.
/// The original said "The game is out-of-synch.  Log has been written.  Your checksum is %u."
/// (string 31712); this is what goes in the log.
/// </summary>
/// <param name="Turn">The checked turn the games differ at.</param>
/// <param name="NobodyCanTell">True with two computers, or as many on each side: nobody can tell whose game is wrong, and the match goes on.</param>
/// <param name="OwnKnown">False when this computer no longer held its own game of that turn.</param>
/// <param name="OwnChecksum">This computer's checksum at the turn.</param>
/// <param name="OwnParts">The hash of each part of this computer's game at the turn.</param>
/// <param name="OwnUnits">The hash of each unit of this computer's game at the turn, by unit number.</param>
/// <param name="AgreedChecksum">The checksum most computers had (the host's, when nobody can tell).</param>
/// <param name="AgreedParts">The hash of each part of that game.</param>
/// <param name="Differing">The games that differ from it, by player, with the parts that differ.</param>
public sealed record DriftReport(
    int Turn,
    bool NobodyCanTell,
    bool OwnKnown,
    ulong OwnChecksum,
    IReadOnlyList<ulong> OwnParts,
    IReadOnlyList<ulong> OwnUnits,
    ulong AgreedChecksum,
    IReadOnlyList<ulong> AgreedParts,
    IReadOnlyList<DriftedGame> Differing)
{
    /// <summary>The tick the games were compared at: the start of <see cref="Turn"/>.</summary>
    public int Tick => Turn * LockstepSession.TicksPerTurn;

    /// <summary>True when this computer's own game is one that differs (with nobody able to tell, everyone's is).</summary>
    public bool OwnDiffers => NobodyCanTell || (OwnKnown && OwnChecksum != AgreedChecksum);

    /// <summary>The parts in which two lists of part hashes differ, by number; every part when the lists do not match up.</summary>
    public static int[] PartsThatDiffer(IReadOnlyList<ulong> first, IReadOnlyList<ulong> second)
    {
        int count = Math.Max(first.Count, second.Count);
        var parts = new List<int>();
        for (int part = 0; part < count; part++)
        {
            if (first.Count != second.Count || first[part] != second[part])
            {
                parts.Add(part);
            }
        }

        return parts.ToArray();
    }

    /// <summary>The name of a part by its number (<see cref="SimWorld.ChecksumPartNames"/>).</summary>
    public static string PartName(int part) =>
        (uint)part < (uint)SimWorld.ChecksumPartNames.Count ? SimWorld.ChecksumPartNames[part] : $"part {part}";
}

/// <summary>A computer's game that differs from the agreed one: its player (0 for someone watching), its checksum and the parts that differ.</summary>
public sealed record DriftedGame(int Player, ulong Checksum, IReadOnlyList<int> Parts);
