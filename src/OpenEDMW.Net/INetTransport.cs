namespace OpenEDMW.Net;

/// <summary>What happened on a connection.</summary>
public enum NetEventKind
{
    /// <summary>A computer is now reachable.</summary>
    Connected,

    /// <summary>A computer left or could no longer be reached.</summary>
    Disconnected,

    /// <summary>A message arrived.</summary>
    Data,
}

/// <summary>One thing that happened on a transport.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Peer">The computer it happened with.</param>
/// <param name="Data">The message, for <see cref="NetEventKind.Data"/>; empty otherwise.</param>
public readonly record struct NetEvent(NetEventKind Kind, ulong Peer, byte[] Data);

/// <summary>
/// Moves whole messages between the computers of one match, reliably and in order. The host
/// talks to every joiner; joiners talk only to the host. Everything is read on the caller's
/// thread through <see cref="TryReceive"/>, after <see cref="Poll"/>.
/// </summary>
public interface INetTransport : IDisposable
{
    /// <summary>This computer's id.</summary>
    ulong LocalId { get; }

    /// <summary>The host's id; for the host its own <see cref="LocalId"/>. 0 until it is known.</summary>
    ulong HostId { get; }

    /// <summary>True on the host.</summary>
    bool IsHost { get; }

    /// <summary>Sends one message to one computer, reliably and in order.</summary>
    void Send(ulong peer, ReadOnlySpan<byte> data);

    /// <summary>Drops a computer: nothing more is sent to it or read from it.</summary>
    void Disconnect(ulong peer);

    /// <summary>Lets the transport do its work, such as running Steam's callbacks.</summary>
    void Poll();

    /// <summary>Takes the oldest event; false when there is none.</summary>
    bool TryReceive(out NetEvent netEvent);

    /// <summary>
    /// Where a computer of the match can be reached, as this computer sees it: on the host, a
    /// joiner's network address. Null where the transport finds computers by itself (Steam) or
    /// does not know. The host hands these out so that the others can find a new host if it leaves.
    /// </summary>
    string? AddressOf(ulong peer);

    /// <summary>
    /// Makes this computer the host from now on, when the host left a match (the original's host
    /// migration): the others come to it. False when it cannot take them in.
    /// </summary>
    bool BecomeHost();

    /// <summary>
    /// Turns to a new host after the old one left: <paramref name="address"/> is where the old
    /// host saw it, for transports that connect by address. A <see cref="NetEventKind.Connected"/>
    /// event for <paramref name="host"/> follows once it answers, a
    /// <see cref="NetEventKind.Disconnected"/> one if it never does. False when it cannot be tried.
    /// </summary>
    bool FollowHost(ulong host, string? address);

    /// <summary>
    /// Takes no more new connections: a host that is out of the match stops answering, so that
    /// whoever takes over can have its port and nobody comes to it by mistake.
    /// </summary>
    void StopListening()
    {
    }
}
