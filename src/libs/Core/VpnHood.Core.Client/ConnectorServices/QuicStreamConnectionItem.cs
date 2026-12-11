using System.Diagnostics;
using System.Net;
using System.Net.Security;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Quic.Abstractions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Connections;

namespace VpnHood.Core.Client.ConnectorServices;

/// <summary>
/// Represents a single QUIC connection in the <see cref="QuicStreamConnectionFactory"/> pool,
/// tracking active/lifetime streams and idle state.
/// </summary>
/// <remarks>
/// <c>maxStreamsPerConnection</c> and <c>maxLifetimeStreamsPerConnection</c> are soft limits.
/// <see cref="CanOpenStream"/> is intentionally lock-free to keep allocation path lightweight,
/// therefore under race a small temporary exceed is acceptable by design.
/// </remarks>
internal class QuicStreamConnectionItem(
    IQuicClient quicClient,
    int maxStreamsPerConnection,
    int maxLifetimeStreamsPerConnection,
    IPEndPoint quicEndPoint,
    TimeSpan connectTimeout,
    Action<long, Exception?> handshakeEnded) : IAsyncDisposable
{
    private IQuicConnection? _connection; // set and taken under the state lock
    // the handshake's failure, under the connect lock: the requests that waited for it fail with it, rather than each
    // wait for a handshake of its own on a path that gave none
    private Exception? _connectError;
    private bool _disposed; // under the state lock
    private readonly AsyncLock _connectLock = new();
    private readonly Lock _usageLock = new();
    private readonly Lock _stateLock = new();

    public bool IsDead { get; private set; }

    /// <summary>
    /// True when a stream open failed with a REAL error (not the caller's own cancellation): the underlying
    /// QUIC connection itself is bad — e.g. stream-credit starvation or a stalled path. Unlike a merely
    /// <see cref="IsDead"/> item (which drains naturally), a jammed item must be disposed EVEN WITH active
    /// streams: its streams are zombies that never close, and on a stalled path Network.framework hoards
    /// every unacknowledged frame in native memory (device-measured 2026-07-12: +16.6 MB of MALLOC_SMALL
    /// into the iOS extension's ~52 MB jetsam limit). Disposing frees that hoard at once and fails the
    /// zombie flows over to a fresh connection.
    /// </summary>
    public bool IsJammed { get; private set; }

    /// <summary>Number of streams currently open.</summary>
    public int ActiveStreamCount { get; private set; }

    /// <summary>Total streams ever opened successfully on this connection.</summary>
    public int TotalStreamCount { get; private set; }

    /// <summary>True when open failed and this connection should no longer accept new streams.</summary>

    /// <summary>
    /// Timestamp of when active stream count reached zero last time.
    /// Null means the item is currently active or has not become idle yet.
    /// </summary>
    public DateTime? ZeroActiveSince { get; private set; }

    public bool CanOpenStream => !IsDead &&
        ActiveStreamCount < maxStreamsPerConnection && 
        TotalStreamCount < maxLifetimeStreamsPerConnection;

    public IQuicConnection Connection =>
        Volatile.Read(ref _connection) ?? throw new InvalidOperationException("QUIC connection has not been established yet.");

    // its connection is up and serves streams: not failed, and short of its lifetime's streams, as one past them is never
    // taken again whatever its path does now
    public bool IsLive => Volatile.Read(ref _connection) != null && !IsDead &&
                          TotalStreamCount < maxLifetimeStreamsPerConnection;

    // a handshake alone, as QUIC's probe makes: the connection stays for the streams to come, idle from now
    public async Task Connect(
        VpnEndPoint vpnEndPoint,
        RemoteCertificateValidationCallback certificateValidationCallback,
        CancellationToken cancellationToken)
    {
        using var asyncLock = await _connectLock.LockAsync(cancellationToken).Vhc();
        ThrowIfUnusable();
        if (Volatile.Read(ref _connection) != null)
            return;

        try {
            await Handshake(vpnEndPoint, certificateValidationCallback, cancellationToken).Vhc();
            lock (_usageLock) {
                if (ActiveStreamCount == 0)
                    ZeroActiveSince ??= FastDateTime.UtcNow;
            }
        }
        catch (Exception ex) {
            IsDead = true; // already protected by asyncLock
            if (ex is not OperationCanceledException)
                IsJammed = true;
            throw;
        }
    }

    public async Task<IStreamConnection> OpenStreamConnection(
        VpnEndPoint vpnEndPoint,
        RemoteCertificateValidationCallback certificateValidationCallback,
        string connectionId,
        CancellationToken cancellationToken)
    {
        using var asyncLock = await _connectLock.LockAsync(cancellationToken).Vhc();
        ThrowIfUnusable();

        try {
            var quicConnection = Volatile.Read(ref _connection) ??
                                 await Handshake(vpnEndPoint, certificateValidationCallback, cancellationToken).Vhc();
            var stream = await quicConnection.OpenOutboundStreamAsync(cancellationToken).Vhc();

            lock (_usageLock) {
                TotalStreamCount++;
                ActiveStreamCount++;
                ZeroActiveSince = null;
            }

            var connection = new QuicStreamConnection(stream,
                localEndPoint: quicConnection.LocalEndPoint,
                remoteEndPoint: quicConnection.RemoteEndPoint,
                connectionName: "tunnel",
                isServer: false,
                connectionId: connectionId);

            connection.Disposed += Connection_Disposed;

            return connection;
        }
        catch (Exception ex) {
            IsDead = true; // already protected by asyncLock
            // Cancellation is the CALLER giving up (timeout/dispose) — the connection may be healthy, so
            // let it drain naturally. Any other failure condemns the connection itself; see IsJammed.
            if (ex is not OperationCanceledException)
                IsJammed = true;
            throw;
        }
    }

    // Under the connect lock. A handshake that failed fails the requests that waited for it. Given up by the request that
    // waited before this one, or closed, the item takes none: a handshake there would make a connection that no pool
    // holds, so the factory takes another item
    private void ThrowIfUnusable()
    {
        if (_connectError != null)
            throw new QuicConnectException("Could not connect to the server by QUIC.", _connectError);

        lock (_stateLock) {
            if (IsDead || _disposed)
                throw new QuicConnectionGoneException();
        }
    }

    private void Connection_Disposed(object? sender, EventArgs e)
    {
        lock (_usageLock) {
            ActiveStreamCount--;
            if (ActiveStreamCount == 0)
                ZeroActiveSince = FastDateTime.UtcNow;
        }
    }

    // A handshake that fails, or does not end in time, is a QuicConnectException, the caller's own cancel excepted. The
    // time limit is ours, as not every platform's QUIC gives up by itself where nothing answers: a network that drops
    // UDP may leave it waiting until the request's own end, past which no TCP could take its place
    private async Task<IQuicConnection> Handshake(
        VpnEndPoint vpnEndPoint,
        RemoteCertificateValidationCallback certificateValidationCallback,
        CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogDebug(GeneralEventId.Request,
            "Establishing a new QUIC connection to the Server... EndPoint: {EndPoint}",
            VhLogger.Format(quicEndPoint));

        var options = new QuicClientConnectOptions {
            RemoteEndPoint = quicEndPoint,
            TargetHost = vpnEndPoint.HostName,
            CertificateValidationCallback = certificateValidationCallback,
            // a certificate that someone on the way shows can name any address, which the device would fetch outside
            // the tunnel. Our server sends its chain itself
            AllowCertificateDownloads = false
        };

        // its end is reported once, with its start: the caller's own cancel tells nothing of the path
        var startTime = Stopwatch.GetTimestamp();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(connectTimeout);
        IQuicConnection connection;
        try {
            connection = await quicClient.ConnectAsync(options, timeoutCts.Token).Vhc();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
            _connectError = ex is OperationCanceledException
                ? new TimeoutException($"The QUIC handshake did not end within {connectTimeout}.", ex)
                : ex;
            handshakeEnded(startTime, _connectError);
            throw new QuicConnectException("Could not connect to the server by QUIC.", _connectError);
        }

        handshakeEnded(startTime, null);

        // closed while it connected, by its pool or a network change: no one else would close it
        lock (_stateLock) {
            if (!_disposed) {
                _connection = connection;
                return connection;
            }
        }

        _ = connection.TryDisposeAsync();
        throw new QuicConnectionGoneException();
    }

    // the connection is taken under the state lock, so one that comes up after it is closed by its connect instead
    public ValueTask DisposeAsync()
    {
        IQuicConnection? connection;
        lock (_stateLock) {
            _disposed = true;
            connection = _connection;
            _connection = null;
        }

        return connection?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
