using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace OpenEDMW.Net;

/// <summary>
/// A direct connection by address, for a local network or two game windows on one computer.
/// Each message is sent as a 4-byte length and the bytes. On connecting, the joiner sends its
/// id and the host answers with its own; the ids stay the same when a joiner later turns to a new
/// host (<see cref="FollowHost"/>), which listens on the same port. Sockets are read on background
/// threads; events wait in a queue until <see cref="TryReceive"/>.
/// </summary>
public sealed class TcpTransport : INetTransport
{
    /// <summary>The port used unless another is given.</summary>
    public const int DefaultPort = 27615;

    private const int MaxMessage = 64 * 1024 * 1024;

    /// <summary>How long a joiner keeps trying to reach a new host before it gives up on it.</summary>
    private const int FollowMilliseconds = 12000;

    private readonly ConcurrentQueue<NetEvent> _events = new();
    private readonly ConcurrentDictionary<ulong, Peer> _peers = new();
    private readonly ConcurrentDictionary<ulong, string> _addresses = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly int _port;
    private volatile TcpListener? _listener;
    private ulong _hostId;

    /// <summary>
    /// True once this computer took over as host (<see cref="BecomeHost"/>), even while the port
    /// is not free yet: it is the host from then on, and the others keep looking for it.
    /// </summary>
    private volatile bool _tookOver;

    private TcpTransport(ulong localId, TcpListener? listener, int port)
    {
        LocalId = localId;
        _listener = listener;
        _port = port;
    }

    /// <inheritdoc/>
    public ulong LocalId { get; }

    /// <inheritdoc/>
    public ulong HostId => IsHost ? LocalId : Interlocked.Read(ref _hostId);

    /// <inheritdoc/>
    public bool IsHost => _listener is not null || _tookOver;

    /// <summary>The port the host listens on.</summary>
    public int Port => _listener is not null ? ((IPEndPoint)_listener.LocalEndpoint).Port : 0;

    /// <summary>Starts hosting on a port (0 picks a free one).</summary>
    public static TcpTransport Host(int port = DefaultPort)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        var transport = new TcpTransport(NewId(), listener, ((IPEndPoint)listener.LocalEndpoint).Port);
        _ = Task.Run(transport.AcceptLoop);
        return transport;
    }

    /// <summary>Starts connecting to a host; a <see cref="NetEventKind.Connected"/> event follows once it answers.</summary>
    public static TcpTransport Join(string address, int port = DefaultPort)
    {
        var transport = new TcpTransport(NewId(), null, port);
        _ = Task.Run(() => transport.ConnectLoop(address, port));
        return transport;
    }

    /// <inheritdoc/>
    public string? AddressOf(ulong peer) => _addresses.TryGetValue(peer, out string? address) ? address : null;

    /// <inheritdoc/>
    /// <remarks>Listens on the port the old host used, where the others look for it.</remarks>
    public bool BecomeHost()
    {
        if (_listener is not null)
        {
            return true;
        }

        _tookOver = true;

        if (TryListen())
        {
            _ = Task.Run(AcceptLoop);
            return true;
        }

        // The old host's program may hold the port a little longer (both on one computer): keep
        // trying while the others keep looking for this one.
        _ = Task.Run(ListenSoon);
        return true;
    }

    /// <inheritdoc/>
    public void StopListening()
    {
        try
        {
            _listener?.Stop();
        }
        catch (SocketException)
        {
        }
    }

    private bool TryListen()
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, _port);
            listener.Start();
            _listener = listener;
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task ListenSoon()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested && clock.ElapsedMilliseconds < FollowMilliseconds)
        {
            try
            {
                await Task.Delay(400, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (TryListen())
            {
                await AcceptLoop().ConfigureAwait(false);
                return;
            }
        }
    }

    /// <inheritdoc/>
    public bool FollowHost(ulong host, string? address)
    {
        if (IsHost || string.IsNullOrWhiteSpace(address) || _stop.IsCancellationRequested)
        {
            return false;
        }

        Interlocked.Exchange(ref _hostId, 0);
        _ = Task.Run(() => FollowLoop(address, host));
        return true;
    }

    /// <inheritdoc/>
    public void Send(ulong peer, ReadOnlySpan<byte> data)
    {
        if (!_peers.TryGetValue(peer, out Peer? target))
        {
            return;
        }

        var frame = new byte[data.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, data.Length);
        data.CopyTo(frame.AsSpan(4));
        try
        {
            target.Outbox.Add(frame);
        }
        catch (InvalidOperationException)
        {
            // The connection closed meanwhile; the reader reports it.
        }
    }

    /// <inheritdoc/>
    public void Disconnect(ulong peer)
    {
        if (_peers.TryRemove(peer, out Peer? gone))
        {
            // What was already sent to it still goes out (a refusal says why); then the line closes.
            gone.CloseAfterSending();
        }
    }

    /// <inheritdoc/>
    public void Poll()
    {
    }

    /// <inheritdoc/>
    public bool TryReceive(out NetEvent netEvent) => _events.TryDequeue(out netEvent);

    /// <inheritdoc/>
    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Stop();
        foreach (Peer peer in _peers.Values)
        {
            peer.Close();
        }

        _peers.Clear();
    }

    private static ulong NewId()
    {
        Span<byte> bytes = stackalloc byte[8];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes) | 1UL;
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => Greet(client));
        }
    }

    /// <summary>Keeps trying a new host for a while: it may not be listening yet when the old one leaves.</summary>
    private async Task FollowLoop(string address, ulong host)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested && clock.ElapsedMilliseconds < FollowMilliseconds)
        {
            var client = new TcpClient { NoDelay = true };
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                attempt.CancelAfter(3000);
                await client.ConnectAsync(address, _port, attempt.Token).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                var id = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(id, LocalId);
                await stream.WriteAsync(id, attempt.Token).ConfigureAwait(false);
                var answer = new byte[8];
                await stream.ReadExactlyAsync(answer, attempt.Token).ConfigureAwait(false);
                if (BinaryPrimitives.ReadUInt64LittleEndian(answer) == host)
                {
                    Start(host, client, isHost: true);
                    return;
                }

                // Someone else answers there: not the game this computer is in.
                client.Dispose();
                break;
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or EndOfStreamException)
            {
                client.Dispose();
            }

            try
            {
                await Task.Delay(400, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (!_stop.IsCancellationRequested)
        {
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, host, Array.Empty<byte>()));
        }
    }

    private async Task Greet(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            var id = new byte[8];
            await stream.ReadExactlyAsync(id, _stop.Token).ConfigureAwait(false);
            var answer = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(answer, LocalId);
            await stream.WriteAsync(answer, _stop.Token).ConfigureAwait(false);
            Start(BinaryPrimitives.ReadUInt64LittleEndian(id), client);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or EndOfStreamException)
        {
            client.Dispose();
        }
    }

    private async Task ConnectLoop(string address, int port)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(address, port, _stop.Token).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            var id = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(id, LocalId);
            await stream.WriteAsync(id, _stop.Token).ConfigureAwait(false);
            var answer = new byte[8];
            await stream.ReadExactlyAsync(answer, _stop.Token).ConfigureAwait(false);
            Start(BinaryPrimitives.ReadUInt64LittleEndian(answer), client, isHost: true);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or EndOfStreamException)
        {
            client.Dispose();
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, 0, Array.Empty<byte>()));
        }
    }

    private void Start(ulong id, TcpClient client, bool isHost = false)
    {
        var peer = new Peer(client);
        _peers[id] = peer;
        if (client.Client.RemoteEndPoint is IPEndPoint remote)
        {
            IPAddress seen = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address;
            _addresses[id] = seen.ToString();
        }

        if (isHost)
        {
            // Known as the host only once messages to it can be sent.
            Interlocked.Exchange(ref _hostId, id);
        }

        _events.Enqueue(new NetEvent(NetEventKind.Connected, id, Array.Empty<byte>()));
        _ = Task.Run(() => ReadLoop(id, peer));
        _ = Task.Run(() => WriteLoop(id, peer));
    }

    private async Task ReadLoop(ulong id, Peer peer)
    {
        var header = new byte[4];
        try
        {
            NetworkStream stream = peer.Client.GetStream();
            while (!_stop.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, _stop.Token).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length < 0 || length > MaxMessage)
                {
                    break;
                }

                var data = new byte[length];
                await stream.ReadExactlyAsync(data, _stop.Token).ConfigureAwait(false);
                if (_peers.ContainsKey(id))
                {
                    _events.Enqueue(new NetEvent(NetEventKind.Data, id, data));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or EndOfStreamException or ObjectDisposedException or InvalidOperationException)
        {
        }

        Lost(id, peer);
    }

    private void WriteLoop(ulong id, Peer peer)
    {
        try
        {
            NetworkStream stream = peer.Client.GetStream();
            foreach (byte[] frame in peer.Outbox.GetConsumingEnumerable(_stop.Token))
            {
                stream.Write(frame);
            }

            if (!_peers.ContainsKey(id))
            {
                // Dropped after its last messages (see Peer.CloseAfterSending): everything is
                // sent, so the other side may hear at once that the line is closing.
                peer.Client.Client.Shutdown(SocketShutdown.Send);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
        }

        Lost(id, peer);
    }

    private void Lost(ulong id, Peer peer)
    {
        if (_peers.TryGetValue(id, out Peer? current) && ReferenceEquals(current, peer))
        {
            _peers.TryRemove(id, out _);
            peer.Close();
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, id, Array.Empty<byte>()));
        }
    }

    private sealed class Peer
    {
        public Peer(TcpClient client) => Client = client;

        public TcpClient Client { get; }

        public BlockingCollection<byte[]> Outbox { get; } = new();

        public void Close()
        {
            Outbox.CompleteAdding();
            Client.Dispose();
        }

        /// <summary>
        /// Takes no more messages; the write loop sends those queued, and the line closes a little
        /// later (also when the other side stopped reading).
        /// </summary>
        public void CloseAfterSending()
        {
            Outbox.CompleteAdding();
            _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => Client.Dispose(), TaskScheduler.Default);
        }
    }
}
