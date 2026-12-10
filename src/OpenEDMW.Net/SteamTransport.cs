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

    private readonly Queue<NetEvent> _events = new();
    private readonly HashSet<ulong> _dropped = new();
    private Lobby _lobby;
    private bool _disposed;

    /// <summary>Talks inside a lobby this player has already entered (or made).</summary>
    public SteamTransport(Lobby lobby)
    {
        _lobby = lobby;
        LocalId = SteamClient.SteamId.Value;
        HostId = lobby.Owner.Id.Value;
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
    public ulong HostId { get; }

    /// <inheritdoc/>
    public bool IsHost => LocalId == HostId;

    /// <inheritdoc/>
    public void Send(ulong peer, ReadOnlySpan<byte> data)
    {
        if (_disposed || _dropped.Contains(peer))
        {
            return;
        }

        byte[] copy = data.ToArray();
        SteamNetworking.SendP2PPacket(peer, copy, copy.Length, Channel, P2PSend.Reliable);
    }

    /// <inheritdoc/>
    public void Disconnect(ulong peer)
    {
        _dropped.Add(peer);
        SteamNetworking.CloseP2PSessionWithUser(peer);
    }

    /// <inheritdoc/>
    public void Poll()
    {
        if (_disposed)
        {
            return;
        }

        SteamService.RunCallbacks();
        while (SteamNetworking.IsP2PPacketAvailable(Channel))
        {
            P2Packet? packet = SteamNetworking.ReadP2PPacket(Channel);
            if (packet is not P2Packet received)
            {
                break;
            }

            ulong from = received.SteamId.Value;
            bool listened = IsHost ? IsMember(from) : from == HostId;
            if (listened && !_dropped.Contains(from))
            {
                _events.Enqueue(new NetEvent(NetEventKind.Data, from, received.Data));
            }
        }
    }

    /// <inheritdoc/>
    public bool TryReceive(out NetEvent netEvent) => _events.TryDequeue(out netEvent);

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
