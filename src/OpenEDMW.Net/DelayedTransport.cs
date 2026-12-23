using System.Diagnostics;

namespace OpenEDMW.Net;

/// <summary>
/// Wraps a transport so that what arrives is handed over later, as over a slow internet line:
/// each message waits a set time plus up to a set amount more, chosen at random, and never
/// overtakes one that came before it (a line delays, it does not reorder). With the same wait on
/// both computers a ping takes twice the wait. For checks of network matches between copies on
/// one computer (the client's <c>--net-lag</c> option); everything else goes straight through.
/// </summary>
public sealed class DelayedTransport : INetTransport
{
    private readonly INetTransport _inner;
    private readonly int _waitMilliseconds;
    private readonly int _varyMilliseconds;
    private readonly Random _random;
    private readonly Queue<(long Due, NetEvent Event)> _waiting = new();
    private readonly Func<long> _now;
    private long _lastDue;

    /// <summary>Wraps <paramref name="inner"/>.</summary>
    /// <param name="inner">The transport that carries the messages.</param>
    /// <param name="waitMilliseconds">How long every message waits after it came.</param>
    /// <param name="varyMilliseconds">Up to how much longer a message may wait, at random.</param>
    /// <param name="seed">Seed of the random extra waits.</param>
    /// <param name="clock">Milliseconds now; a running stopwatch when left out (tests set their own).</param>
    public DelayedTransport(INetTransport inner, int waitMilliseconds, int varyMilliseconds, int seed = 1, Func<long>? clock = null)
    {
        _inner = inner;
        _waitMilliseconds = Math.Max(0, waitMilliseconds);
        _varyMilliseconds = Math.Max(0, varyMilliseconds);
        _random = new Random(seed);
        if (clock is null)
        {
            Stopwatch watch = Stopwatch.StartNew();
            clock = () => watch.ElapsedMilliseconds;
        }

        _now = clock;
    }

    /// <inheritdoc/>
    public ulong LocalId => _inner.LocalId;

    /// <inheritdoc/>
    public ulong HostId => _inner.HostId;

    /// <inheritdoc/>
    public bool IsHost => _inner.IsHost;

    /// <inheritdoc/>
    public void Send(ulong peer, ReadOnlySpan<byte> data) => _inner.Send(peer, data);

    /// <inheritdoc/>
    public void Disconnect(ulong peer) => _inner.Disconnect(peer);

    /// <inheritdoc/>
    public void Poll() => _inner.Poll();

    /// <inheritdoc/>
    public bool TryReceive(out NetEvent netEvent)
    {
        long now = _now();
        while (_inner.TryReceive(out NetEvent arrived))
        {
            long due = Math.Max(_lastDue, now + _waitMilliseconds + _random.Next(_varyMilliseconds + 1));
            _lastDue = due;
            _waiting.Enqueue((due, arrived));
        }

        if (_waiting.Count > 0 && _waiting.Peek().Due <= now)
        {
            netEvent = _waiting.Dequeue().Event;
            return true;
        }

        netEvent = default;
        return false;
    }

    /// <inheritdoc/>
    public string? AddressOf(ulong peer) => _inner.AddressOf(peer);

    /// <inheritdoc/>
    public bool BecomeHost() => _inner.BecomeHost();

    /// <inheritdoc/>
    public bool FollowHost(ulong host, string? address) => _inner.FollowHost(host, address);

    /// <inheritdoc/>
    public void StopListening() => _inner.StopListening();

    /// <inheritdoc/>
    public void Dispose() => _inner.Dispose();
}
