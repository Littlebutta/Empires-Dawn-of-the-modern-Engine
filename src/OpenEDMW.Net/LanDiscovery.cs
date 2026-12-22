using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OpenEDMW.Net;

/// <summary>A game waiting in its lobby on the local network, as its host described it.</summary>
/// <param name="Address">The host's address, as the answer came from it.</param>
/// <param name="Port">The host's game port (<see cref="TcpTransport"/>).</param>
/// <param name="Name">The game's name, typed by the host ("Host Network Game Name").</param>
/// <param name="HostName">The host player's name.</param>
/// <param name="People">People seated so far, the host among them.</param>
/// <param name="Open">Seats still open for people to join.</param>
/// <param name="SavedGame">True when the host continues a saved game.</param>
/// <param name="Joinable">False when the host runs another build or protocol, so joining would be refused.</param>
public sealed record LanGame(IPAddress Address, int Port, string Name, string HostName, int People, int Open, bool SavedGame, bool Joinable)
{
    /// <summary>"address:port", as the Join By IP Address box takes it.</summary>
    public string Endpoint => Address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{Address}]:{Port}" : $"{Address}:{Port}";
}

/// <summary>
/// Finding games on the local network, for the Multiplayer screen's "Join Network Game" list. A
/// host's <see cref="LanBeacon"/> answers the question a <see cref="LanScanner"/> broadcasts on
/// <see cref="DefaultPort"/> with the game's name, its host and its free seats. Both are polled
/// from the game loop: no threads, no blocking.
/// </summary>
public static class LanDiscovery
{
    /// <summary>The UDP port questions go to: one past the game's own TCP port.</summary>
    public const int DefaultPort = TcpTransport.DefaultPort + 1;

    /// <summary>First bytes of a question.</summary>
    internal static ReadOnlySpan<byte> Question => "OEDMW?"u8;

    /// <summary>First bytes of an answer.</summary>
    internal static ReadOnlySpan<byte> Answer => "OEDMW!"u8;

    /// <summary>Version of the question and answer layout.</summary>
    internal const byte Version = 1;

    /// <summary>
    /// The addresses a question is sent to: the whole local network (255.255.255.255), each
    /// network card's own broadcast address, and this computer itself (a game hosted here).
    /// </summary>
    public static IReadOnlyList<IPAddress> BroadcastAddresses()
    {
        var addresses = new List<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
        try
        {
            foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation unicast in card.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                    {
                        continue;
                    }

                    byte[] address = unicast.Address.GetAddressBytes();
                    byte[] mask = unicast.IPv4Mask.GetAddressBytes();
                    for (int i = 0; i < 4; i++)
                    {
                        address[i] = (byte)(address[i] | ~mask[i]);
                    }

                    var broadcast = new IPAddress(address);
                    if (!addresses.Contains(broadcast))
                    {
                        addresses.Add(broadcast);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Without the list of network cards the general broadcast still reaches most networks.
        }

        return addresses;
    }

    /// <summary>
    /// This computer's addresses on its networks (IPv4, not the loopback), for "Show my IP
    /// address...": the ones others on the network type in to join.
    /// </summary>
    public static IReadOnlyList<IPAddress> LocalAddresses()
    {
        var addresses = new List<IPAddress>();
        try
        {
            foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation unicast in card.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(unicast.Address)
                        && !addresses.Contains(unicast.Address))
                    {
                        addresses.Add(unicast.Address);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return addresses;
    }

    /// <summary>Writes the answer a host gives.</summary>
    internal static byte[] WriteAnswer(LanGameInfo info, string build)
    {
        var writer = new PacketWriter();
        foreach (byte mark in Answer)
        {
            writer.WriteByte(mark);
        }

        writer.WriteByte(Version);
        writer.WriteInt32(MultiplayerSession.ProtocolVersion);
        writer.WriteString(build);
        writer.WriteUInt16((ushort)info.Port);
        writer.WriteString(Cut(info.Name));
        writer.WriteString(Cut(info.HostName));
        writer.WriteByte((byte)Math.Clamp(info.People, 0, byte.MaxValue));
        writer.WriteByte((byte)Math.Clamp(info.Open, 0, byte.MaxValue));
        writer.WriteBool(info.SavedGame);
        return writer.ToArray();
    }

    /// <summary>Reads an answer; null when the bytes are not one.</summary>
    internal static LanGame? ReadAnswer(ReadOnlySpan<byte> data, IPAddress from, string build)
    {
        if (!data.StartsWith(Answer))
        {
            return null;
        }

        try
        {
            var reader = new PacketReader(data[Answer.Length..]);
            if (reader.ReadByte() != Version)
            {
                return null;
            }

            int protocol = reader.ReadInt32();
            string theirBuild = reader.ReadString();
            int port = reader.ReadUInt16();
            string name = reader.ReadString();
            string hostName = reader.ReadString();
            int people = reader.ReadByte();
            int open = reader.ReadByte();
            bool saved = reader.ReadBool();
            return new LanGame(from, port, name, hostName, people, open, saved, protocol == MultiplayerSession.ProtocolVersion && theirBuild == build);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static string Cut(string text) => text.Length > 64 ? text[..64] : text;
}

/// <summary>What a host tells the network about its game.</summary>
/// <param name="Port">The game's TCP port.</param>
/// <param name="Name">The game's name.</param>
/// <param name="HostName">The host player's name.</param>
/// <param name="People">People seated so far, the host among them.</param>
/// <param name="Open">Seats still open for people.</param>
/// <param name="SavedGame">True when a saved game is continued.</param>
public readonly record struct LanGameInfo(int Port, string Name, string HostName, int People, int Open, bool SavedGame);

/// <summary>
/// A host's answerer: every question that reaches <see cref="LanDiscovery.DefaultPort"/> gets
/// the game's description back, while <see cref="Describe"/> gives one (null while the match
/// runs, so running games drop off the lists).
/// </summary>
public sealed class LanBeacon : IDisposable
{
    private readonly UdpClient? _socket;
    private readonly string _build;

    /// <summary>Starts answering on <paramref name="port"/>; a port already in use leaves the game unlisted, not broken.</summary>
    public LanBeacon(string build, Func<LanGameInfo?> describe, int port = LanDiscovery.DefaultPort)
    {
        _build = build;
        Describe = describe;
        try
        {
            var socket = new UdpClient();
            socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            _socket = socket;
        }
        catch (SocketException)
        {
            _socket = null;
        }
    }

    /// <summary>Gives the game's description; null for no answer.</summary>
    public Func<LanGameInfo?> Describe { get; }

    /// <summary>True when the port could be opened, so questions are heard.</summary>
    public bool Listening => _socket is not null;

    /// <summary>Answers the questions that came in since the last call.</summary>
    public void Poll()
    {
        if (_socket is null)
        {
            return;
        }

        try
        {
            while (_socket.Available > 0)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data = _socket.Receive(ref from);
                if (!data.AsSpan().StartsWith(LanDiscovery.Question) || Describe() is not LanGameInfo info)
                {
                    continue;
                }

                byte[] answer = LanDiscovery.WriteAnswer(info, _build);
                _socket.Send(answer, answer.Length, from);
            }
        }
        catch (SocketException)
        {
            // A question from a computer that went away; the next poll goes on.
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _socket?.Dispose();
}

/// <summary>
/// Asks the local network for games every few seconds and keeps the answers that are still
/// fresh, newest description of each game first come first listed.
/// </summary>
public sealed class LanScanner : IDisposable
{
    /// <summary>Seconds between two questions.</summary>
    public const double AskEverySeconds = 2;

    /// <summary>A game that has not answered for this long has gone.</summary>
    public const double ForgetAfterSeconds = 6.5;

    private readonly UdpClient? _socket;
    private readonly string _build;
    private readonly int _port;
    private readonly IReadOnlyList<IPAddress> _targets;
    private readonly List<(LanGame Game, double Seen)> _games = new();
    private double _lastAsked = double.NegativeInfinity;

    /// <summary>Opens a socket for the questions; <paramref name="targets"/> defaults to <see cref="LanDiscovery.BroadcastAddresses"/>.</summary>
    public LanScanner(string build, int port = LanDiscovery.DefaultPort, IReadOnlyList<IPAddress>? targets = null)
    {
        _build = build;
        _port = port;
        _targets = targets ?? LanDiscovery.BroadcastAddresses();
        try
        {
            _socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        }
        catch (SocketException)
        {
            _socket = null;
        }
    }

    /// <summary>The games heard from lately, in the order they were first heard.</summary>
    public IReadOnlyList<LanGame> Games
    {
        get
        {
            var games = new List<LanGame>(_games.Count);
            foreach ((LanGame game, _) in _games)
            {
                games.Add(game);
            }

            return games;
        }
    }

    /// <summary>
    /// Reads the answers that came in, forgets games that stopped answering and asks again when it
    /// is time; <paramref name="now"/> is a clock in seconds. True when the list changed.
    /// </summary>
    public bool Poll(double now)
    {
        if (_socket is null)
        {
            return false;
        }

        bool changed = false;
        try
        {
            while (_socket.Available > 0)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data = _socket.Receive(ref from);
                if (LanDiscovery.ReadAnswer(data, from.Address, _build) is LanGame game)
                {
                    changed |= Heard(game, now);
                }
            }
        }
        catch (SocketException)
        {
        }

        int before = _games.Count;
        _games.RemoveAll(entry => now - entry.Seen > ForgetAfterSeconds);
        changed |= _games.Count != before;
        if (now - _lastAsked >= AskEverySeconds)
        {
            _lastAsked = now;
            Ask();
        }

        return changed;
    }

    /// <inheritdoc/>
    public void Dispose() => _socket?.Dispose();

    private bool Heard(LanGame game, double now)
    {
        // A game is known by where it answers from; the same game heard through the loopback and
        // a network card counts once (the first address heard is kept).
        int known = _games.FindIndex(entry => (entry.Game.Address.Equals(game.Address) && entry.Game.Port == game.Port)
            || (entry.Game.Port == game.Port && entry.Game.Name == game.Name && entry.Game.HostName == game.HostName
                && (IPAddress.IsLoopback(entry.Game.Address) || IPAddress.IsLoopback(game.Address))));
        if (known < 0)
        {
            _games.Add((game, now));
            return true;
        }

        LanGame kept = _games[known].Game;
        LanGame updated = game with { Address = IPAddress.IsLoopback(kept.Address) && !IPAddress.IsLoopback(game.Address) ? game.Address : kept.Address };
        bool changed = updated != kept;
        _games[known] = (updated, now);
        return changed;
    }

    private void Ask()
    {
        byte[] question = new byte[LanDiscovery.Question.Length + 1];
        LanDiscovery.Question.CopyTo(question);
        question[^1] = LanDiscovery.Version;
        foreach (IPAddress target in _targets)
        {
            try
            {
                _socket!.Send(question, question.Length, new IPEndPoint(target, _port));
            }
            catch (SocketException)
            {
                // A network that refuses broadcasts; the others are still asked.
            }
        }
    }
}
