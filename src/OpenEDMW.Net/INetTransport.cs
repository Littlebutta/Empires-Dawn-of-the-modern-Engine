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
}
