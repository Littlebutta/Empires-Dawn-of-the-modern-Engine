namespace OpenEDMW.Net;

/// <summary>
/// Joins transports inside one program, for tests: messages are delivered after a set number
/// of <see cref="Pump"/> calls, so tests can play with lag.
/// </summary>
public sealed class LoopbackHub
{
    private readonly Dictionary<ulong, LoopbackTransport> _members = new();
    private readonly List<(int Due, ulong To, NetEvent Event)> _inFlight = new();
    private int _clock;

    /// <summary>Pumps each message waits before it arrives.</summary>
    public int Delay { get; set; }

    /// <summary>The host transport.</summary>
    public LoopbackTransport CreateHost(ulong id)
    {
        var host = new LoopbackTransport(this, id, id);
        _members[id] = host;
        return host;
    }

    /// <summary>A joiner transport; the host hears of it at once.</summary>
    public LoopbackTransport Join(ulong id, ulong hostId)
    {
        var joiner = new LoopbackTransport(this, id, hostId);
        _members[id] = joiner;
        Post(hostId, new NetEvent(NetEventKind.Connected, id, Array.Empty<byte>()));
        Post(id, new NetEvent(NetEventKind.Connected, hostId, Array.Empty<byte>()));
        return joiner;
    }

    /// <summary>Delivers every message whose time has come.</summary>
    public void Pump()
    {
        _clock++;
        for (int i = 0; i < _inFlight.Count; i++)
        {
            (int due, ulong to, NetEvent netEvent) = _inFlight[i];
            if (due <= _clock)
            {
                if (_members.TryGetValue(to, out LoopbackTransport? member))
                {
                    member.Inbox.Enqueue(netEvent);
                }

                _inFlight.RemoveAt(i);
                i--;
            }
        }
    }

    /// <summary>
    /// Cuts a member off as if its computer died: what it sent to <paramref name="missed"/> and
    /// had not arrived yet is lost; the rest still arrives, then everyone hears that it left.
    /// </summary>
    public void Crash(ulong id, params ulong[] missed)
    {
        _inFlight.RemoveAll(each => each.Event.Peer == id && Array.IndexOf(missed, each.To) >= 0);
        Drop(id);
    }

    /// <summary>Cuts a member off: the others hear that it left.</summary>
    public void Drop(ulong id)
    {
        if (!_members.Remove(id))
        {
            return;
        }

        foreach (ulong other in _members.Keys)
        {
            Post(other, new NetEvent(NetEventKind.Disconnected, id, Array.Empty<byte>()));
        }
    }

    internal void Post(ulong to, NetEvent netEvent) => _inFlight.Add((_clock + Math.Max(1, Delay), to, netEvent));

    /// <summary>Joins two members, as when a joiner reaches a new host; false when either is gone.</summary>
    internal bool Connect(ulong from, ulong to)
    {
        if (!_members.ContainsKey(from) || !_members.ContainsKey(to))
        {
            return false;
        }

        Post(to, new NetEvent(NetEventKind.Connected, from, Array.Empty<byte>()));
        Post(from, new NetEvent(NetEventKind.Connected, to, Array.Empty<byte>()));
        return true;
    }
}

/// <summary>One member of a <see cref="LoopbackHub"/>.</summary>
public sealed class LoopbackTransport : INetTransport
{
    private readonly LoopbackHub _hub;

    internal LoopbackTransport(LoopbackHub hub, ulong id, ulong hostId)
    {
        _hub = hub;
        LocalId = id;
        HostId = hostId;
    }

    /// <inheritdoc/>
    public ulong LocalId { get; }

    /// <inheritdoc/>
    public ulong HostId { get; private set; }

    /// <inheritdoc/>
    public bool IsHost => LocalId == HostId;

    internal Queue<NetEvent> Inbox { get; } = new();

    /// <inheritdoc/>
    public void Send(ulong peer, ReadOnlySpan<byte> data) =>
        _hub.Post(peer, new NetEvent(NetEventKind.Data, LocalId, data.ToArray()));

    /// <inheritdoc/>
    public void Disconnect(ulong peer)
    {
        // As over a real line: what was sent before still arrives, then the other side hears it closed.
        _hub.Post(peer, new NetEvent(NetEventKind.Disconnected, LocalId, Array.Empty<byte>()));
    }

    /// <inheritdoc/>
    public void Poll()
    {
    }

    /// <inheritdoc/>
    public bool TryReceive(out NetEvent netEvent) => Inbox.TryDequeue(out netEvent);

    /// <inheritdoc/>
    public void Dispose() => _hub.Drop(LocalId);

    /// <inheritdoc/>
    public string? AddressOf(ulong peer) => null;

    /// <inheritdoc/>
    public bool BecomeHost()
    {
        HostId = LocalId;
        return true;
    }

    /// <inheritdoc/>
    public bool FollowHost(ulong host, string? address)
    {
        if (!_hub.Connect(LocalId, host))
        {
            return false;
        }

        HostId = host;
        return true;
    }
}
