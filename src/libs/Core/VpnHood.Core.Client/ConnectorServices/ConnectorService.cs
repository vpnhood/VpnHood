using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Memory;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels.Streams;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Core.Tunneling.ProbeResistance;
using VpnHood.Core.Tunneling.Utils;

namespace VpnHood.Core.Client.ConnectorServices;

/// <summary>
/// Manages the transport layer for outbound connections to the VPN server.
/// </summary>
/// <remarks>
/// Supports two transport backends:
/// <list type="bullet">
///   <item><term>TCP + TLS</term><description>Each tunnel request opens a new TLS-authenticated TCP connection via <see cref="TcpStreamConnectionFactory"/>. Connections that complete a request can be returned to the reuse pool.</description></item>
///   <item><term>QUIC</term><description>Connections are opened as bidirectional streams on a pooled <see cref="System.Net.Quic.QuicConnection"/> via <see cref="QuicStreamConnectionFactory"/>. As with TCP, those framed as WebSocket can be returned to the reuse pool.</description></item>
/// </list>
/// HTTP framing (POST header or WebSocket upgrade) is applied on top of the raw stream before
/// returning it — the server's <c>ProcessNewConnection</c> expects an HTTP/1.1 request regardless
/// of the underlying transport.
/// <para>
/// Our QUIC is a custom protocol, NOT HTTP/3. We use it purely as a transport layer,
/// with the same binary request/response framing as TCP. <c>SslApplicationProtocol.Http3</c>
/// is used only as the ALPN token during the TLS handshake.
/// </para>
/// Owned by <see cref="RequestSender"/> — created from <see cref="ConnectorServiceOptions"/>,
/// exposed via <see cref="RequestSender.ConnectorService"/>, and disposed by <see cref="RequestSender.DisposeAsync"/>.
/// </remarks>
internal class ConnectorService : IAsyncDisposable
{
    private const bool UseBuffer = true;
    private readonly ConcurrentQueue<IdleConnectionItem> _idleConnectionItems = new();
    private readonly TcpStreamConnectionFactory _tcpConnectionFactory;
    private readonly ClientRequestSigner _requestSigner;
    private readonly IProxyConnector? _proxyConnector;
    private readonly QuicRequestRecovery _quicRequestRecovery;
    private readonly QuicStreamConnectionFactory? _quicConnectionFactory; // null with no QUIC client factory or support
    private TimeSpan _idleConnectionTimeout;
    private readonly Job _cleanupJob;
    private readonly AsyncLock _disposeLock = new();
    private bool _disposed;
    private bool _useWebSocket;
    private int _generation; // RetireConnections moves it on: a connection made before it is not reused
    private readonly QuicReachability? _quicReachability; // with the QUIC factory

    // a connection kept too long draws a firewall's notice, so each retires at a random age between these: random,
    // so they do not retire together, as that would be a pattern too. Settable for tests
    internal static TimeSpan MinConnectionLifespan { get; set; } = TimeSpan.FromMinutes(5);
    internal static TimeSpan MaxConnectionLifespan { get; set; } = TimeSpan.FromMinutes(10);

    public ConnectorStat Stat { get; }
    // HTTP 15 carries the request proof, and stays 15 even if the server selects an older binary session format.
    // A server older than 15 answers it with a 401, as one does a refused proof; to such a server the app speaks
    // the HTTP of the apps before 15: no proof, and 8 until the hello agrees on a version, then that one below
    // 15, the versions the server's legacy entry takes. The hello alone decides which (ClientSessionBuilder).
    public int ProtocolVersion { get; private set; } = RequestProof.ProtocolVersion;
    public bool IsLegacyProtocol => ProtocolVersion < RequestProof.ProtocolVersion;
    public VpnEndPoint VpnEndPoint { get; init; }
    // its connections reach the server through a user's proxies, a managed list with no endpoint yet too, whose
    // connections wait for its first download or fail
    public bool IsProxyEnabled => _proxyConnector != null;
    public TimeSpan RequestTimeout { get; set; }
    public bool UseQuic { get; set; }
    public ClientInitialStreamPadding InitialPadding { get; } = new();

    // QUIC did not reach the server where TCP did, as on a network that drops UDP: the requests take TCP until a QUIC
    // handshake succeeds again (QuicReachability). The event comes at each turn, the mark's and its taking back
    public bool IsQuicUnreachable => _quicReachability?.IsUnreachable == true;
    public event EventHandler? QuicReachabilityChanged;

    // whether the session asks for QUIC: QUIC marked unreachable is probed only while it does
    public void SetQuicWanted(bool isWanted) => _quicReachability?.SetWanted(isWanted);


    public IPEndPoint? QuicEndPoint {
        get => _quicConnectionFactory?.QuicEndPoint;
        set {
            _quicConnectionFactory?.QuicEndPoint = value;
        }
    }

    public ConnectorService(ConnectorServiceOptions options, ClientRequestSigner requestSigner)
    {
        _requestSigner = requestSigner;
        _proxyConnector = options.ProxyConnector;
        AllowChannelReuse = options.AllowChannelReuse;
        Stat = new ConnectorStat(() => _idleConnectionItems.Count);
        VpnEndPoint = options.VpnEndPoint;
        RequestTimeout = options.RequestTimeout;
        _cleanupJob = new Job(Cleanup, "ConnectorCleanup");

        _tcpConnectionFactory = new TcpStreamConnectionFactory(
            options.SocketFactory,
            options.ProxyConnector,
            options.VpnEndPoint,
            UserCertificateValidationCallback,
            options.TcpPacketChannelKernelBufferSize);
        _quicRequestRecovery = new QuicRequestRecovery(
            _tcpConnectionFactory, requestSigner, options.VpnEndPoint, TimeProvider.System);

        _quicConnectionFactory = options.SocketFactory.QuicClientFactory is { IsSupported: true } quicClientFactory
            ? new QuicStreamConnectionFactory(
                quicClientFactory.CreateClient(),
                options.VpnEndPoint,
                UserCertificateValidationCallback) {
                ConnectTimeout = options.QuicConnectTimeout
            }
            : null;

        if (_quicConnectionFactory != null) {
            _quicConnectionFactory.PanicRecycled += QuicConnectionFactory_PanicRecycled;
            _quicReachability = new QuicReachability(ConnectQuicProbe, options.QuicConnectTimeout,
                minProbeDelay: QuicReachability.DefaultMinProbeDelay, maxProbeDelay: QuicReachability.DefaultMaxProbeDelay);
            _quicReachability.Changed += QuicReachability_Changed;
            _quicConnectionFactory.HandshakeEnded = _quicReachability.RecordHandshake;
        }

        // after quic (propagates to the QUIC factory if present)
        _idleConnectionTimeout = TimeSpan.FromSeconds(30).WhenNoDebugger();
    }

    public void UseProofProtocol() => ProtocolVersion = RequestProof.ProtocolVersion;

    public void UseLegacyProtocol(int protocolVersion) =>
        ProtocolVersion = Math.Clamp(protocolVersion, VpnHoodClientConfig.MinProtocolVersion,
            RequestProof.ProtocolVersion - 1);

    public void Init(TimeSpan channelIdleTimeout, bool useWebSocket,
        TimeSpan requestTimeout, bool useQuic, IPEndPoint? quicEndPoint)
    {
        _idleConnectionTimeout = channelIdleTimeout;
        _quicConnectionFactory?.IdleConnectionTimeout = channelIdleTimeout;
        _useWebSocket = useWebSocket;
        RequestTimeout = requestTimeout;
        UseQuic = useQuic;
        QuicEndPoint = quicEndPoint;
    }

    private static string BuildRequestPath(string? pathBase)
    {
        // the URL is /{pathBase}/{guid}
        var urlBuilder = new StringBuilder("/");
        if (!string.IsNullOrEmpty(pathBase)) {
            urlBuilder.Append(pathBase.Trim('/'));
            urlBuilder.Append('/');
        }
        urlBuilder.Append(Guid.NewGuid());
        return urlBuilder.ToString();
    }

    private static string BuildPostRequest(
        string hostName, string? pathBase,
        TunnelStreamType streamType, int protocolVersion,
        int contentLength, string connectionId, string? proofToken)
    {
        // write HTTP request
        var headerBuilder = new StringBuilder()
            .Append($"POST {BuildRequestPath(pathBase)} HTTP/1.1\r\n")
            .Append($"Host: {hostName}\r\n")
            .Append(proofToken != null ? $"Authorization: Bearer {proofToken}\r\n" : "")
            .Append($"Content-Length: {contentLength}\r\n")
            .Append("Content-Type: application/octet-stream\r\n")
            .Append("User-Agent: Hood\r\n")
            .Append($"X-Buffered: {UseBuffer}\r\n")
            .Append($"X-ProtocolVersion: {protocolVersion}\r\n")
            .Append($"X-ConnectionId: {connectionId}\r\n")
            .Append($"X-BinaryStream: {streamType}\r\n")
            .Append("\r\n");

        var header = headerBuilder.ToString();
        return header;
    }

    private async Task<IStreamConnection> CreateWebSocketConnection(
        IStreamConnection streamConnection, ReuseConnectionCallback? reuseCallback,
        string? proofToken, bool isTcpPacketChannel, CancellationToken callerCancellationToken,
        CancellationToken cancellationToken)
    {
        var useStandardMasking = InitialPadding.OffersMasking(isTcpPacketChannel);
        var webSocketKey = Convert.ToBase64String(Guid.NewGuid().ToByteArray());

        // write HTTP request
        var headerBuilder = new StringBuilder()
            .Append($"GET /{BuildRequestPath(VpnEndPoint.PathBase)} HTTP/1.1\r\n")
            .Append($"Host: {VpnEndPoint.HostName}\r\n")
            .Append(proofToken != null ? $"Authorization: Bearer {proofToken}\r\n" : "")
            .Append($"X-Buffered: {UseBuffer}\r\n")
            .Append($"X-ProtocolVersion: {ProtocolVersion}\r\n")
            .Append($"X-ConnectionId: {streamConnection.ConnectionId}\r\n")
            .Append("Upgrade: websocket\r\n")
            .Append("Connection: Upgrade\r\n")
            .Append("Sec-WebSocket-Version: 13\r\n")
            .Append(useStandardMasking ? "X-WebSocketMasking: true\r\n" : "")
            .Append($"Sec-WebSocket-Key: {webSocketKey}\r\n")
            .Append("\r\n");

        // Send header and wait for its response
        await WriteHttpHeader(streamConnection, headerBuilder.ToString(), callerCancellationToken, cancellationToken).Vhc();

        // wait for response and websocket upgrade if needed before sending any data because GET can not have body
        using var responseMessage = await ReadHttpResponse(streamConnection, callerCancellationToken, cancellationToken).Vhc();
        if (responseMessage.StatusCode == HttpStatusCode.Unauthorized)
            throw new RequestAuthorizationException(responseMessage.Headers.Date);
        if (responseMessage.StatusCode == HttpStatusCode.ServiceUnavailable)
            throw new MaintenanceException();

        if (responseMessage.StatusCode != HttpStatusCode.SwitchingProtocols)
            throw new Exception("Unexpected response.");

        // The request fixes framing; a proxy may strip custom response headers.
        var webSocketStream = new WebSocketStream(streamConnection.Stream, streamConnection.ConnectionId, UseBuffer,
            isServer: false, useStandardMasking: useStandardMasking);
        return new ReusableStreamConnection(streamConnection, webSocketStream, reuseCallback) {
            RequireHttpResponse = false
        };
    }

    // the connection's own for its whole life, as each reuse passes it on
    private ReuseConnectionCallback CreateReuseCallback()
    {
        var generation = _generation;
        var expirationTime = FastDateTime.UtcNow + TimeSpan.FromTicks(
            Random.Shared.NextInt64(MinConnectionLifespan.Ticks, MaxConnectionLifespan.Ticks + 1));
        return connection => ReturnConnection(connection, generation, expirationTime);
    }

    private async Task<IStreamConnection> CreateSimpleConnection(IStreamConnection streamConnection, int contentLength,
        string? proofToken, CancellationToken callerCancellationToken, CancellationToken cancellationToken)
    {
        // write HTTP request
        var header = BuildPostRequest(hostName: VpnEndPoint.HostName, pathBase: VpnEndPoint.PathBase,
            TunnelStreamType.None, ProtocolVersion, contentLength: contentLength,
            connectionId: streamConnection.ConnectionId, proofToken: proofToken);

        // Send header and wait for its response
        await WriteHttpHeader(streamConnection, header, callerCancellationToken, cancellationToken).Vhc();
        streamConnection.RequireHttpResponse = true;
        return streamConnection;
    }

    private Task<IStreamConnection> CreateHttpConnection(IStreamConnection streamConnection, int contentLength,
        ReuseConnectionCallback? reuseCallback, string? proofToken, bool isTcpPacketChannel,
        CancellationToken callerCancellationToken, CancellationToken cancellationToken)
    {
        return _useWebSocket
            ? CreateWebSocketConnection(streamConnection, reuseCallback, proofToken, isTcpPacketChannel,
                callerCancellationToken, cancellationToken)
            : CreateSimpleConnection(streamConnection, contentLength, proofToken, callerCancellationToken, cancellationToken);
    }

    private async Task WriteHttpHeader(IStreamConnection connection, string header,
        CancellationToken callerCancellationToken, CancellationToken cancellationToken)
    {
        try {
            await connection.Stream.WriteAsync(Encoding.UTF8.GetBytes(header), cancellationToken).Vhc();
        }
        catch {
            RecordQuicRequestFailure(connection, callerCancellationToken);
            throw;
        }
    }

    private async Task<HttpResponseMessage> ReadHttpResponse(IStreamConnection connection,
        CancellationToken callerCancellationToken, CancellationToken cancellationToken)
    {
        try {
            return await HttpUtils.ReadResponse(connection.Stream, cancellationToken).Vhc();
        }
        catch {
            RecordQuicRequestFailure(connection, callerCancellationToken);
            throw;
        }
    }

    // Gate on FRESH server connections (pooled reuse is not gated). Every fresh connection is a full
    // QUIC-stream open or TCP+TLS(+WebSocket) handshake whose native cost (Security/Network.framework
    // state, kernel socket buffers) lives outside every managed budget. A churn burst — e.g. a browser
    // re-opening dozens of flows after a tunnel stall — otherwise fires 10-20 handshakes simultaneously;
    // on iOS (~52 MB jetsam limit) such a burst spiked phys_footprint several MB inside 500 ms and killed
    // the extension even with the download-ingest and SYN-admission gates active (2026-07-11 on-device:
    // 232 fresh connections in a 12-min session, 11 inside one burst). Browsers cap ~6 per host for the
    // same reason; the tunnel talks to ONE server, and waiters usually pick up a pooled connection freed
    // meanwhile, so a small cap is safe. Static: the budget being protected (process footprint) is
    // process-wide, and a reconnect can briefly overlap two ConnectorService instances.
    private static readonly Lazy<SemaphoreSlim> ConnectGateLazy = new(() => new SemaphoreSlim(ConnectGateCapacity));
    private static SemaphoreSlim ConnectGate => ConnectGateLazy.Value;

    // read once, at the process's first connect: tests widen it before, as their parallel clients share the process.
    // tvOS's extension has iOS's ceiling (50 MB, footprint + os_proc_available_memory on an Apple TV 4K).
    internal static int ConnectGateCapacity { get; set; } =
        (OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst()) || OperatingSystem.IsTvOS() ? 3 : 8;

    // While the process footprint is critical, hold fresh establishment entirely (aligned with the QUIC
    // ingest gate and the TCP-stack admission gate at 42 MB): in the jammed-tunnel state native handshake
    // transients do not drain, so even serialized creates ratchet the footprint. Flows either get a pooled
    // connection, wait it out, or fail on their own RequestTimeout — all better than a jetsam kill.
    // No memory reader installed (ProcessFootprintMb is null) → comparison is false → no hold.
    private const double ConnectMemoryLimitMb = 41.0;

    // a wait this long before a connection even starts stalls the request that asked for it, and the log would
    // otherwise show only a slow server. Debug: making such waits in a burst is the gate's job, so they are no
    // fault, and the server finder alone checks more endpoints at once than the gate admits
    private static readonly TimeSpan LongConnectWaitTime = TimeSpan.FromMilliseconds(500);

    public Task<IStreamConnection> GetConnectionToServer(
        string streamId, int contentLength, bool isTcpPacketChannel, Action? onConnectAttempt,
        CancellationToken cancellationToken) => GetConnectionToServer(streamId, contentLength, isTcpPacketChannel,
            onConnectAttempt, cancellationToken, cancellationToken);

    // the recovery corrects the proof's clock: the legacy protocol has no proof, and a request that takes TCP corrects
    // the clock by its own answer
    public Task RecoverQuicRequest(string connectionId, CancellationToken cancellationToken) =>
        UseQuic && !IsQuicUnreachable && !IsLegacyProtocol
            ? _quicRequestRecovery.Recover(connectionId, cancellationToken)
            : Task.CompletedTask;

    public void RecordQuicRequestFailure(IStreamConnection connection, CancellationToken callerCancellationToken)
    {
        // These callers have an established stream but no usable admission response. A timeout can
        // mean an expired proof; stopping the request or failing before stream creation cannot.
        if (connection is QuicStreamConnection && !IsLegacyProtocol &&
            !callerCancellationToken.IsCancellationRequested && !_disposed)
            _quicRequestRecovery.RequireRecovery();
    }

    public async Task<IStreamConnection> GetConnectionToServer(
        string streamId, int contentLength, bool isTcpPacketChannel, Action? onConnectAttempt,
        CancellationToken callerCancellationToken, CancellationToken cancellationToken)
    {
        // Create raw stream connection from appropriate factory
        var useQuic = UseQuic;
        var quicFactory = _quicConnectionFactory;
        if (useQuic && quicFactory == null)
            throw new InvalidOperationException("QUIC is not supported by the current socket factory.");

        var waitStartTime = Stopwatch.GetTimestamp();
        await ConnectGate.WaitAsync(cancellationToken).Vhc();
        try {
            var slotWaitTime = Stopwatch.GetElapsedTime(waitStartTime);
            while (VhMemory.Instance.GetInfo().ProcessFootprintMb >= ConnectMemoryLimitMb)
                await Task.Delay(100, cancellationToken).Vhc();

            var waitTime = Stopwatch.GetElapsedTime(waitStartTime);
            if (waitTime >= LongConnectWaitTime)
                VhLogger.Instance.LogDebug(GeneralEventId.Request,
                    "A new connection to the server had to wait. WaitMs: {WaitMs}, SlotWaitMs: {SlotWaitMs}, " +
                    "FreeSlots: {FreeSlots}, ConnectionId: {ConnectionId}",
                    (long)waitTime.TotalMilliseconds, (long)slotWaitTime.TotalMilliseconds,
                    ConnectGate.CurrentCount, streamId);

            // before the connection is made, so one a network change overtakes is retired with the old ones. Packet
            // channels have transport-specific socket sizing and must never return to the generic forwarding/control pool;
            // this also keeps a finite channel lifespan meaningful
            var reuseCallback = AllowChannelReuse && !isTcpPacketChannel ? CreateReuseCallback() : null;

            var rawConnection = useQuic && quicFactory != null && _quicReachability is { IsUnreachable: false }
                ? await CreateQuicConnection(quicFactory, _quicReachability, streamId, isTcpPacketChannel,
                    onConnectAttempt, cancellationToken).Vhc()
                : await _tcpConnectionFactory.CreateConnection(
                    streamId, isTcpPacketChannel, onConnectAttempt, cancellationToken).Vhc();

            try {
                // Connection waits can outlast a proof; select it only after connect and TLS finish.
                var proofToken = IsLegacyProtocol ? null : _requestSigner.Sign();
                var connection = await CreateHttpConnection(rawConnection, contentLength, reuseCallback,
                    proofToken, isTcpPacketChannel, callerCancellationToken, cancellationToken).Vhc();
                lock (Stat) Stat.CreatedConnectionCount++;
                return connection;
            }
            catch (OperationCanceledException) {
                _ = rawConnection.TryDisposeAsync();
                throw;
            }
            catch {
                // not waited for: the gate's slot would be held while a QUIC stream's close waits for the peer
                _ = rawConnection.TryDisposeAsync();
                throw;
            }
        }
        finally {
            ConnectGate.Release();
        }
    }

    // A QUIC connect that fails, not cut off by its caller, is made on TCP in its place; where TCP connects too, QUIC may
    // be marked unreachable (QuicReachability). Right after a failed handshake a request that would need a new one takes
    // TCP at once, rather than wait out another, and its TCP marks nothing, as it tells nothing new; a connection that
    // is up with room still takes it
    private async Task<IStreamConnection> CreateQuicConnection(QuicStreamConnectionFactory quicFactory,
        QuicReachability quicReachability, string streamId, bool isTcpPacketChannel, Action? onConnectAttempt,
        CancellationToken cancellationToken)
    {
        var networkGeneration = quicReachability.NetworkGeneration;
        QuicConnectException? quicConnectException = null;
        if (!quicReachability.IsRecentFailure || quicFactory.HasLiveConnectionWithRoom) {
            try {
                return await quicFactory.CreateConnection(streamId, cancellationToken).Vhc();
            }
            catch (QuicConnectException ex) {
                quicConnectException = ex;
            }
        }

        VhLogger.Instance.LogDebug(GeneralEventId.Request, quicConnectException,
            "QUIC did not connect to the server just now. Trying TCP... ConnectionId: {ConnectionId}", streamId);
        var connection = await _tcpConnectionFactory.CreateConnection(
            streamId, isTcpPacketChannel, onConnectAttempt, cancellationToken).Vhc();

        // a QUIC stream kept for reuse would take a later request past TCP, so the pool goes with the mark
        if (quicConnectException != null &&
            quicReachability.TryMark(networkGeneration, quicFactory.HasLiveConnection, RetireConnections))
            VhLogger.Instance.LogWarning(GeneralEventId.Request, quicConnectException,
                "QUIC does not reach the server from this network, while TCP does. The requests take TCP, and QUIC " +
                "is tried again in a while.");

        return connection;
    }

    public ReusableStreamConnection? GetFreeConnection()
    {
        // Kill all expired client streams
        while (_idleConnectionItems.TryDequeue(out var queueItem)) {
            if (!IsExpired(queueItem))
                return queueItem.StreamConnection;

            Close(queueItem.StreamConnection);
        }

        return null;
    }

    // a connection whose logical stream ended cleanly, back for another request
    private void ReturnConnection(ReusableStreamConnection connection, int generation, DateTime expirationTime)
    {
        if (_disposed || !AllowChannelReuse || generation != _generation || FastDateTime.UtcNow >= expirationTime) {
            VhLogger.Instance.LogDebug(GeneralEventId.Stream,
                "A connection is closed rather than kept, as reuse is off, the connector is disposed, or the " +
                "connection is retired or past its lifespan. ConnectionId: {ConnectionId}", connection.ConnectionId);

            Close(connection);
            return;
        }

        // it goes when its idle time or its lifespan is up, whichever comes first
        var idleExpirationTime = FastDateTime.UtcNow + _idleConnectionTimeout;
        _idleConnectionItems.Enqueue(new IdleConnectionItem {
            StreamConnection = connection,
            Generation = generation,
            ExpirationTime = idleExpirationTime < expirationTime ? idleExpirationTime : expirationTime
        });

        // disposed meanwhile: its drain may have come before this enqueue, and nothing dequeues after it
        if (_disposed)
            RetireConnections();
    }

    // also one retired while it went back to the queue
    private bool IsExpired(IdleConnectionItem item)
    {
        return item.ExpirationTime <= FastDateTime.UtcNow || item.Generation != _generation ||
               !item.StreamConnection.Connected;
    }

    // The quick close: with reuse prevented, the graceful one would do no more, as a connection here has no
    // stream in progress to end with its peer
    private static void Close(ReusableStreamConnection connection)
    {
        connection.PreventReuse();
        connection.Dispose();
    }

    private ValueTask Cleanup(CancellationToken cancellationToken)
    {
        // Kill all expired client streams
        while (_idleConnectionItems.TryPeek(out var queueItem) && IsExpired(queueItem)) {
            if (_idleConnectionItems.TryDequeue(out queueItem))
                Close(queueItem.StreamConnection);
        }

        return ValueTask.CompletedTask;
    }

    // connections made before it are not reused: the idle ones close now, the ones in use when they come back
    private void RetireConnections()
    {
        Interlocked.Increment(ref _generation);
        while (_idleConnectionItems.TryDequeue(out var queueItem))
            Close(queueItem.StreamConnection);
    }

    // The host moved to other networks: every connection is from the old ones, so none goes back to the
    // pool, the idle ones close, and QUIC's pooled connections go. QUIC's go first: an idle QUIC stream's close
    // waits for its peer's acknowledgment, which on a dead network never comes until its connection is closed. What
    // the requests found of QUIC counts no more, and QUIC marked unreachable is tried at once (QuicReachability)
    public void DropConnections()
    {
        _quicReachability?.NetworkChanging();
        _quicConnectionFactory?.DropConnections();
        RetireConnections();
        _quicReachability?.NetworkChanged();
    }

    public bool AllowChannelReuse {
        get;
        set {
            field = value;
            if (!value)
                RetireConnections();
        }
    }

    private bool UserCertificateValidationCallback(object sender, X509Certificate? certificate, X509Chain? chain,
        SslPolicyErrors sslPolicyErrors)
    {
        return IsServerCertificateValid(VpnEndPoint.CertificateHash, certificate, chain, sslPolicyErrors);
    }

    // The VPN server's certificate: one the system trusts, the one whose hash its access key holds, or one whose chain's
    // only fault is a Let's Encrypt root this system lacks; a name that doesn't match still fails
    internal static bool IsServerCertificateValid(ReadOnlySpan<byte> certificateHash, X509Certificate? certificate,
        X509Chain? chain, SslPolicyErrors sslPolicyErrors)
    {
        if (certificate == null)
            return false;

        if (sslPolicyErrors == SslPolicyErrors.None)
            return true;

        if (!certificateHash.IsEmpty && certificateHash.SequenceEqual(certificate.GetCertHash()))
            return true;

        return sslPolicyErrors == SslPolicyErrors.RemoteCertificateChainErrors && chain != null &&
               LetsEncryptRoots.IsChainTrusted(certificate, chain);
    }

    // QUIC again: the connections kept for reuse are TCP's, which would take the requests past it
    private void QuicReachability_Changed(object? sender, EventArgs e)
    {
        if (!IsQuicUnreachable)
            RetireConnections();

        QuicReachabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    // A probe's handshake takes a connect slot only where one is free, and none while memory is short: the requests come
    // first, and a probe that finds none looks again in a second
    private async Task ConnectQuicProbe(CancellationToken cancellationToken)
    {
        var quicFactory = _quicConnectionFactory ??
                          throw new InvalidOperationException("QUIC is not supported by the current socket factory.");
        while (VhMemory.Instance.GetInfo().ProcessFootprintMb >= ConnectMemoryLimitMb ||
               !await ConnectGate.WaitAsync(0, cancellationToken).Vhc())
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).Vhc();

        try {
            await quicFactory.ConnectNew(cancellationToken).Vhc();
        }
        finally {
            ConnectGate.Release();
        }
    }

    private void QuicConnectionFactory_PanicRecycled(object? sender, EventArgs e)
    {
        VhLogger.Instance.LogWarning(GeneralEventId.Request,
            "ConnectorService: QUIC pool panic recycle triggered. Clearing all idle shared connections.");
        RetireConnections();
    }

    // async only: the QUIC factory's close waits for its connections' closes
    public async ValueTask DisposeAsync()
    {
        // a second close waits for the first one's end
        using var scopeLock = await _disposeLock.LockAsync(CancellationToken.None).Vhc();
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // Stop the cleanup job
        _cleanupJob.Dispose();

        // Dispose connection factories
        _tcpConnectionFactory.Dispose();
        if (_quicConnectionFactory != null) {
            _quicConnectionFactory.PanicRecycled -= QuicConnectionFactory_PanicRecycled;
            if (_quicReachability != null) {
                _quicReachability.Changed -= QuicReachability_Changed;
                _quicReachability.Dispose();
            }

            await _quicConnectionFactory.DisposeAsync().Vhc();
        }

        // the idle connections close now, the ones in use when they come back
        RetireConnections();
    }

    private class IdleConnectionItem
    {
        public required ReusableStreamConnection StreamConnection { get; init; }
        public required int Generation { get; init; }
        public required DateTime ExpirationTime { get; init; }
    }

}
