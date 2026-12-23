using Steamworks;
using Steamworks.Data;

namespace OpenEDMW.Net;

/// <summary>
/// Messages between the members of a Steam lobby through Steam's peer-to-peer packets, relayed
/// by Steam when a direct path is blocked. The lobby owner is the host. Only members of the
/// lobby are listened to.
/// </summary>
public sealed class SteamTransport : INetTransport
{
    private const int Channel = 0;

    /// <summary>
    /// Steam sends at most 1 MB in one reliable packet, so longer messages go in parts of this
    /// size; the first byte of every packet says whether more parts follow.
    /// </summary>
    private const int PartSize = 512 * 1024;

    private const byte Whole = 0;
    private const byte MorePart = 1;
    private const byte LastPart = 2;

    private readonly Dictionary<ulong, MemoryStream> _partial = new();

    private readonly Queue<NetEvent> _events = new();
    private readonly HashSet<ulong> _dropped = new();
    private readonly List<(ulong Peer, DateTime At)> _closing = new();
    private Lobby _lobby;
    private ulong _hostId;
    private bool _disposed;

    /// <summary>Talks inside a lobby this player has already entered (or made).</summary>
    public SteamTransport(Lobby lobby)
    {
        _lobby = lobby;
        LocalId = SteamClient.SteamId.Value;
        _hostId = lobby.Owner.Id.Value;
        SteamNetworking.AllowP2PPacketRelay(true);
        SteamNetworking.OnP2PSessionRequest += OnSessionRequest;
        SteamNetworking.OnP2PConnectionFailed += OnConnectionFailed;
        SteamMatchmaking.OnLobbyMemberLeave += OnMemberGone;
        SteamMatchmaking.OnLobbyMemberDisconnected += OnMemberGone;
        if (!IsHost)
        {
            _events.Enqueue(new NetEvent(NetEventKind.Connected, HostId, Array.Empty<byte>()));
        }
    }

    /// <summary>The lobby, for invites.</summary>
    public Lobby Lobby => _lobby;

    /// <inheritdoc/>
    public ulong LocalId { get; }

    /// <inheritdoc/>
    /// <remarks>The lobby's owner at first; after a host left a match, the person who took over (not always Steam's new owner).</remarks>
    public ulong HostId => _hostId;

    /// <inheritdoc/>
    public bool IsHost => LocalId == _hostId;

    /// <inheritdoc/>
    public void Send(ulong peer, ReadOnlySpan<byte> data)
    {
        if (_disposed || _dropped.Contains(peer))
        {
            return;
        }

        for (int start = 0; start < data.Length || start == 0; start += PartSize)
        {
            int length = Math.Min(PartSize, data.Length - start);
            bool last = start + length >= data.Length;
            var packet = new byte[length + 1];
            packet[0] = start == 0 && last ? Whole : last ? LastPart : MorePart;
            data.Slice(start, length).CopyTo(packet.AsSpan(1));
            SteamNetworking.SendP2PPacket(peer, packet, packet.Length, Channel, P2PSend.Reliable);
            if (last)
            {
                break;
            }
        }
    }

    /// <inheritdoc/>
    public void Disconnect(ulong peer)
    {
        // Nothing more is read from it; the session closes a little later, so that what was
        // already sent to it (a refusal says why) still arrives.
        if (_dropped.Add(peer))
        {
            _closing.Add((peer, DateTime.UtcNow.AddSeconds(3)));
        }
    }

    /// <inheritdoc/>
    public void Poll()
    {
        if (_disposed)
        {
            return;
        }

        SteamService.RunCallbacks();
        for (int i = _closing.Count - 1; i >= 0; i--)
        {
            if (_closing[i].At <= DateTime.UtcNow)
            {
                SteamNetworking.CloseP2PSessionWithUser(_closing[i].Peer);
                _closing.RemoveAt(i);
            }
        }

        while (SteamNetworking.IsP2PPacketAvailable(Channel))
        {
            P2Packet? packet = SteamNetworking.ReadP2PPacket(Channel);
            if (packet is not P2Packet received)
            {
                break;
            }

            ulong from = received.SteamId.Value;
            bool listened = IsHost ? IsMember(from) : from == HostId;
            if (listened && !_dropped.Contains(from) && received.Data.Length > 0)
            {
                Reassemble(from, received.Data);
            }
        }
    }

    /// <inheritdoc/>
    public bool TryReceive(out NetEvent netEvent) => _events.TryDequeue(out netEvent);

    /// <inheritdoc/>
    public string? AddressOf(ulong peer) => null;

    /// <inheritdoc/>
    public bool BecomeHost()
    {
        // Steam carries packets between any members of the lobby: listening to them all is enough.
        _hostId = LocalId;
        return !_disposed;
    }

    /// <inheritdoc/>
    public bool FollowHost(ulong host, string? address)
    {
        if (_disposed || !IsMember(host) || _dropped.Contains(host))
        {
            return false;
        }

        _hostId = host;
        SteamNetworking.AcceptP2PSessionWithUser(host);
        _events.Enqueue(new NetEvent(NetEventKind.Connected, host, Array.Empty<byte>()));
        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SteamNetworking.OnP2PSessionRequest -= OnSessionRequest;
        SteamNetworking.OnP2PConnectionFailed -= OnConnectionFailed;
        SteamMatchmaking.OnLobbyMemberLeave -= OnMemberGone;
        SteamMatchmaking.OnLobbyMemberDisconnected -= OnMemberGone;
        foreach (Friend member in _lobby.Members)
        {
            if (!member.IsMe)
            {
                SteamNetworking.CloseP2PSessionWithUser(member.Id);
            }
        }

        _lobby.Leave();
    }

    private void Reassemble(ulong from, byte[] packet)
    {
        byte kind = packet[0];
        if (kind == Whole && !_partial.ContainsKey(from))
        {
            _events.Enqueue(new NetEvent(NetEventKind.Data, from, packet[1..]));
            return;
        }

        if (!_partial.TryGetValue(from, out MemoryStream? parts))
        {
            parts = new MemoryStream();
            _partial[from] = parts;
        }

        parts.Write(packet, 1, packet.Length - 1);
        if (kind != MorePart)
        {
            _partial.Remove(from);
            _events.Enqueue(new NetEvent(NetEventKind.Data, from, parts.ToArray()));
        }
    }

    private bool IsMember(ulong id)
    {
        foreach (Friend member in _lobby.Members)
        {
            if (member.Id.Value == id)
            {
                return true;
            }
        }

        return false;
    }

    private void OnSessionRequest(SteamId id)
    {
        if (IsHost ? IsMember(id.Value) : id.Value == HostId)
        {
            SteamNetworking.AcceptP2PSessionWithUser(id);
        }
    }

    private void OnConnectionFailed(SteamId id, P2PSessionError error)
    {
        if (IsHost ? !_dropped.Contains(id.Value) : id.Value == HostId)
        {
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, id.Value, Array.Empty<byte>()));
        }
    }

    private void OnMemberGone(Lobby lobby, Friend member)
    {
        if (lobby.Id == _lobby.Id && !member.IsMe)
        {
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, member.Id.Value, Array.Empty<byte>()));
        }
    }
}
