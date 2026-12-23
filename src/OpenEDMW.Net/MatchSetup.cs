using OpenEDMW.Sim;

namespace OpenEDMW.Net;

/// <summary>What sits in a lobby seat.</summary>
public enum SeatKind : byte
{
    /// <summary>Nobody plays here.</summary>
    Closed = 0,

    /// <summary>Waiting for a person to join.</summary>
    Open = 1,

    /// <summary>A computer player, run by the host.</summary>
    Computer = 2,

    /// <summary>A person, on the computer named by the seat's peer id.</summary>
    Human = 3,
}

/// <summary>One lobby seat.</summary>
/// <param name="Kind">Who sits here.</param>
/// <param name="PeerId">The person's network id (their Steam id over Steam); 0 for other seats.</param>
/// <param name="Name">Name to show.</param>
/// <param name="Nation">Place in the client's nation list.</param>
/// <param name="Color">Place in the lobby's 30-colour palette.</param>
/// <param name="Team">Team number; 0 plays for itself.</param>
public sealed record SeatInfo(SeatKind Kind, ulong PeerId, string Name, int Nation, int Color, int Team)
{
    /// <summary>True when somebody, person or computer, plays from this seat.</summary>
    public bool Plays => Kind is SeatKind.Computer or SeatKind.Human;
}

/// <summary>
/// Everything every computer in a match must agree on before the first tick: the map, and who
/// plays which seat. Player numbers in the simulation are the playing seats counted from 1, in
/// seat order, so all computers number the players the same way.
/// </summary>
public sealed class MatchSetup
{
    /// <summary>Seats in every lobby.</summary>
    public const int SeatCount = 20;

    /// <summary>Creates a lobby with every seat closed.</summary>
    public MatchSetup()
    {
        for (int i = 0; i < SeatCount; i++)
        {
            Seats.Add(new SeatInfo(SeatKind.Closed, 0, string.Empty, 0, i, 0));
        }
    }

    /// <summary>Network id of the host.</summary>
    public ulong HostId { get; set; }

    /// <summary>Map number; the same number always makes the same map.</summary>
    public int Seed { get; set; }

    /// <summary>Kind of map, a <c>SkirmishMapType</c> value.</summary>
    public int MapType { get; set; }

    /// <summary>Place of the chosen size in the lobby's size list.</summary>
    public int SizeIndex { get; set; } = 1;

    /// <summary>Side of the map in tiles, settled when the match starts.</summary>
    public int Tiles { get; set; }

    /// <summary>The lobby's game options as the client stores them, shown to joiners as they are.</summary>
    public byte[] Options { get; set; } = Array.Empty<byte>();

    /// <summary>The rules of the match, settled by the host when it starts; null in the lobby.</summary>
    public MatchRules? Rules { get; set; }

    /// <summary>
    /// The saved game the host chose to continue (the original's "Saved Game" game type), by
    /// the name the lobby shows; empty for a new match on a random map. Its players sit in the
    /// first seats in player order: the computers stay computers, and each person's seat is open
    /// for them, named after them, until someone takes it.
    /// </summary>
    public string SavedGameName { get; set; } = string.Empty;

    /// <summary>A few lines about the saved game for the lobby (when it was saved, the map, the time played).</summary>
    public string SavedGameInfo { get; set; } = string.Empty;

    /// <summary>True while the lobby is set up to continue a saved game.</summary>
    public bool IsSavedGame => SavedGameName.Length > 0;

    /// <summary>
    /// The tick a continued saved game goes on from: every computer runs the saved orders up to
    /// it alone, then the match goes on together. 0 for a new match. Sent with the start only.
    /// </summary>
    public int ResumeTick { get; set; }

    /// <summary>The saved game itself, as the client stores it, sent with the start only; empty for a new match.</summary>
    public byte[] SavedGame { get; set; } = Array.Empty<byte>();

    /// <summary>The seats, first to last.</summary>
    public List<SeatInfo> Seats { get; } = new(SeatCount);

    /// <summary>The playing seats in player order: the first is player 1.</summary>
    public IReadOnlyList<SeatInfo> Players => Seats.Where(seat => seat.Plays).ToList();

    /// <summary>The simulation player number of the seat a person sits in; 0 when they have none.</summary>
    public int PlayerOf(ulong peerId)
    {
        int player = 0;
        foreach (SeatInfo seat in Seats)
        {
            if (seat.Plays)
            {
                player++;
                if (seat.Kind == SeatKind.Human && seat.PeerId == peerId)
                {
                    return player;
                }
            }
        }

        return 0;
    }

    /// <summary>The seat index a person sits in; -1 when they have none.</summary>
    public int SeatOf(ulong peerId) => Seats.FindIndex(seat => seat.Kind == SeatKind.Human && seat.PeerId == peerId);

    /// <summary>
    /// Which simulation players each computer may give orders for: every person their own
    /// player, and the host also every computer player.
    /// </summary>
    public Dictionary<ulong, HashSet<int>> CommandRights()
    {
        var rights = new Dictionary<ulong, HashSet<int>> { [HostId] = new HashSet<int>() };
        int player = 0;
        foreach (SeatInfo seat in Seats)
        {
            if (!seat.Plays)
            {
                continue;
            }

            player++;
            ulong owner = seat.Kind == SeatKind.Human ? seat.PeerId : HostId;
            if (!rights.TryGetValue(owner, out HashSet<int>? players))
            {
                players = new HashSet<int>();
                rights[owner] = players;
            }

            players.Add(player);
        }

        return rights;
    }

    /// <summary>A copy that can be changed without touching this one.</summary>
    public MatchSetup Clone()
    {
        var copy = new MatchSetup
        {
            HostId = HostId,
            Seed = Seed,
            MapType = MapType,
            SizeIndex = SizeIndex,
            Tiles = Tiles,
            Options = Options,
            Rules = Rules,
            SavedGameName = SavedGameName,
            SavedGameInfo = SavedGameInfo,
            ResumeTick = ResumeTick,
            SavedGame = SavedGame,
        };
        copy.Seats.Clear();
        copy.Seats.AddRange(Seats);
        return copy;
    }

    /// <summary>Writes the setup.</summary>
    public void Write(PacketWriter writer)
    {
        writer.WriteUInt64(HostId);
        writer.WriteInt32(Seed);
        writer.WriteInt32(MapType);
        writer.WriteInt32(SizeIndex);
        writer.WriteInt32(Tiles);
        writer.WriteByte((byte)Seats.Count);
        foreach (SeatInfo seat in Seats)
        {
            writer.WriteByte((byte)seat.Kind);
            writer.WriteUInt64(seat.PeerId);
            writer.WriteString(seat.Name);
            writer.WriteByte((byte)seat.Nation);
            writer.WriteByte((byte)seat.Color);
            writer.WriteByte((byte)seat.Team);
        }

        writer.WriteVarUInt((uint)Options.Length);
        foreach (byte option in Options)
        {
            writer.WriteByte(option);
        }

        writer.WriteBool(Rules is not null);
        if (Rules is not null)
        {
            writer.WriteInt32(Rules.StartEpoch);
            writer.WriteInt32(Rules.EndEpoch);
            writer.WriteInt32(Rules.PopulationLimit);
            writer.WriteByte((byte)Rules.Variant);
            writer.WriteByte((byte)((Rules.Deathmatch ? 1 : 0) | (Rules.RevealMap ? 2 : 0) | (Rules.LockTeams ? 4 : 0) | (Rules.WondersForVictory ? 8 : 0)));
            IReadOnlyList<int> teams = Rules.Teams ?? Array.Empty<int>();
            writer.WriteVarUInt((uint)teams.Count);
            foreach (int team in teams)
            {
                writer.WriteVarInt(team);
            }

            writer.WriteVarInt(Rules.DayCycleMinutes);
            writer.WriteByte((byte)Rules.Biome);
        }

        writer.WriteString(SavedGameName);
        writer.WriteString(SavedGameInfo);
    }

    /// <summary>Reads a setup written by <see cref="Write"/>.</summary>
    public static MatchSetup Read(ref PacketReader reader)
    {
        var setup = new MatchSetup
        {
            HostId = reader.ReadUInt64(),
            Seed = reader.ReadInt32(),
            MapType = reader.ReadInt32(),
            SizeIndex = reader.ReadInt32(),
            Tiles = reader.ReadInt32(),
        };
        int count = reader.ReadByte();
        if (count > SeatCount)
        {
            throw new InvalidDataException("The lobby has too many seats.");
        }

        setup.Seats.Clear();
        for (int i = 0; i < count; i++)
        {
            var kind = (SeatKind)reader.ReadByte();
            if (!Enum.IsDefined(kind))
            {
                throw new InvalidDataException("Unknown seat kind.");
            }

            setup.Seats.Add(new SeatInfo(kind, reader.ReadUInt64(), reader.ReadString(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte()));
        }

        while (setup.Seats.Count < SeatCount)
        {
            setup.Seats.Add(new SeatInfo(SeatKind.Closed, 0, string.Empty, 0, setup.Seats.Count, 0));
        }

        uint optionCount = reader.ReadVarUInt();
        if (optionCount > 1024)
        {
            throw new InvalidDataException("The lobby options are too long.");
        }

        var options = new byte[optionCount];
        for (int i = 0; i < options.Length; i++)
        {
            options[i] = reader.ReadByte();
        }

        setup.Options = options;
        if (reader.ReadBool())
        {
            int start = reader.ReadInt32();
            int end = reader.ReadInt32();
            int population = reader.ReadInt32();
            var variant = reader.ReadByte() == (byte)GameVariant.Action ? GameVariant.Action : GameVariant.EmpireBuilder;
            byte flags = reader.ReadByte();
            uint teamCount = reader.ReadVarUInt();
            if (teamCount > SeatCount)
            {
                throw new InvalidDataException("The rules name too many teams.");
            }

            var teams = new int[teamCount];
            for (int i = 0; i < teams.Length; i++)
            {
                teams[i] = reader.ReadVarInt();
            }

            int dayCycle = Math.Clamp(reader.ReadVarInt(), 0, 24 * 60);
            var biome = (MapBiome)reader.ReadByte();
            if (!Enum.IsDefined(biome))
            {
                biome = MapBiome.Random;
            }

            setup.Rules = new MatchRules(start, end, population, variant, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, teams, dayCycle, biome);
        }

        setup.SavedGameName = reader.ReadString();
        setup.SavedGameInfo = reader.ReadString();
        return setup;
    }
}
