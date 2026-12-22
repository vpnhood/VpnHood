using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.Ads;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Filtering.DomainFiltering;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Core.Tunneling.Exceptions;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Core.Tunneling.Forwarding;
using VpnHood.Core.Tunneling.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Core.Common.Configuration;

namespace VpnHood.Core.Client;

internal class ClientSession : IClientSession, IDisposable, IAsyncDisposable
{
    private readonly IVpnAdapter _vpnAdapter;
    private readonly NetFilter _netFilter;
    private readonly Tunnel _tunnel;
    private readonly TrafficMeter _trafficMeter;
    private readonly ClientUsageTracker? _clientUsageTracker;
    private readonly ForwardingManager _forwardingManager;
    private readonly ClientPacketHandler _packetHandler;
    private readonly IClientTcpHost _clientTcpHost;
    private readonly RequestSender _requestSender;
    private readonly ClientSessionStatus _status;
    private readonly SessionAdHandler _adHandler;
    private readonly Job _cleanupJob;
    private readonly CancellationTokenSource _cancellationTokenSource;
    private readonly AsyncLock _disposeLock = new();
    private readonly AsyncLock _packetChannelLock = new();
    private readonly Lock _configLock = new();
    private readonly Lock _stateLock = new(); // a state's look and its set, as one step

    // canceled at a close's start, before its stop of the adapter, which an adapter start under way would outlast
    private readonly CancellationTokenSource _adapterStartCts = new();
    private readonly DomainFilteringService _domainFilteringService;

    // the session's UDP when the server offers it, which its tunnel owns
    private readonly ClientUdpPacketChannel? _udpChannel;

    // where the session's address came from the server's name, which may move it
    private readonly ServerAddressCheck? _serverAddressCheck;
    private int _isCheckingServerAddress;

    private DateTime? _autoWaitTime;
    // the current network's: a change cancels it, so a packet channel still being added on the old network gives
    // up the channel lock at once rather than at its connect timeout
    private CancellationTokenSource _networkCts = new();
    private bool _disposed;
    private int _filterGeneration;
    private readonly Lock _filterLock = new();
    // whether a domain rule was on when the rules last changed, so the TCP connections open now were decided by name
    private bool _wasDomainFilterOn;
    // the one asked for, and the one taken: TCP where the session can not have the one asked for
    private ChannelProtocol _requestedChannelProtocol;
    private ChannelProtocol _channelProtocol;
    private ChannelProtocol _oldChannelProtocol;
    private bool _useTcpForwarding;
    private bool _dropQuic;
    private bool _dropUdp;
    // whether a domain rule was on while the server forwards no TCP, so the warning comes once each time one turns on
    private bool _isTcpUnreadByDomainRules;
    private DateTime? _lastConnectionErrorTime;
    // the session's own state: State shows WaitingForAd in its place while an ad is awaited
    private ClientState _state = ClientState.None;
    // AddPacketChannel retry-flood backoff (see ShouldManagePacketChannels): 1s, 2s, 4s ... capped at 15s
    private readonly ExponentialBackoff _packetChannelBackoff = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15));

    public event EventHandler? StateChanged;
    public ISessionStatus Status => _status;
    public ClientSessionConfig Config { get; }
    public VpnEndPoint VpnEndPoint => _requestSender.ConnectorService.VpnEndPoint;
    public SessionInfo Info { get; }
    public ISessionAdHandler AdHandler => _adHandler;
    public Exception? LastException { get; private set; }
    public int CreatedPacketChannelCount { get; private set; }
    // UDP is on and its socket open, so it carries the session's packets
    internal bool IsUdpOpen => _tunnel.UseUdp && _udpChannel is { IsSocketOpen: true };

    // the packets' handling as the settings and the server make it now
    internal ClientPacketHandler PacketHandler => _packetHandler;
    internal ClientUdpPacketChannel? UdpChannel => _udpChannel;
    internal bool IsAdapterStarted => _vpnAdapter.IsStarted;
    internal AdRoute? AdRoute => _adHandler.Route;
    internal bool IsLastAdRoute => _adHandler.IsLastRoute;
    internal PassthroughState PassthroughState { get; } = new();

    public ClientSession(
        ClientSessionOptions options,
        ClientSessionConfig config)
    {
        _netFilter = options.NetFilter;
        _requestSender = options.RequestSender;
        _requestedChannelProtocol = options.ChannelProtocol;
        _channelProtocol = options.ChannelProtocol;
        _oldChannelProtocol = options.ChannelProtocol;
        _useTcpForwarding = options.UseTcpForwarding;
        _dropQuic = options.DropQuic;
        _dropUdp = options.DropUdp;
        _domainFilteringService = options.DomainFilteringService;
        _serverAddressCheck = options.ServerAddressCheck;
        Config = config;
        Info = options.SessionInfo;

        // init VPN adapter
        _vpnAdapter = options.VpnAdapter;
        _vpnAdapter.PrimaryAdapterIpChanged += VpnAdapter_PrimaryAdapterIpChanged;
        _vpnAdapter.PrimaryNetworkChanged += VpnAdapter_PrimaryNetworkChanged;
        _vpnAdapter.PacketReceived += VpnAdapter_PacketReceived;
        _vpnAdapter.Failed += VpnAdapter_Failed;

        // the session's limit and traffic count. The client limits only what it sends: the server shapes the
        // download already, and a second limit here would only drop what the server let through
        _trafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(sent: (config.MaxSpeedMbps?.Sent ?? 0) * 1_000_000 / 8, received: 0),
            MaxSpeedBurst = new Traffic(sent: TransportDefaults.MaxSpeedBurst, received: TransportDefaults.MaxSpeedBurst),
            OverheadFactor = options.AccessUsage.TrafficOverheadFactor ?? 1 // none from an older server
        };

        // its UDP: the count starts at random, below 2⁶³, so it never wraps under the server's freshness mark
        _udpChannel = Config.HostUdpEndPoint is { } hostUdpEndPoint
            ? new ClientUdpPacketChannel(options.SocketFactory, hostUdpEndPoint, Config.Transport.UdpChannelBufferSize,
                Config.SessionId, Config.SessionKey.Span,
                firstSendSequenceNumber: BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)) >> 1,
                _trafficMeter)
            : null;

        // Tunnel; a send limit paces its packets
        var tunnelOptions = new TunnelOptions {
            MaxPacketChannelCount = Config.MaxPacketChannelCount,
            Mtu = config.Mtu,
            UdpChannel = _udpChannel
        };
        _tunnel = _trafficMeter.MaxSpeed.Sent > 0
            ? new ThrottledTunnel(tunnelOptions, _trafficMeter)
            : new Tunnel(tunnelOptions);

        _tunnel.PacketReceived += Tunnel_PacketReceived;

        // delegator
        _forwardingManager = new ForwardingManager(options.SocketFactory, new ForwardingManagerOptions {
            IsPingSupported = false,
            PacketForwarderCallbacks = null,
            UdpTimeout = TransportDefaults.UdpTimeout,
            MaxUdpClientCount = Config.Transport.MaxUdpClientCount,
            MaxUdpDnsClientCount = Config.Transport.MaxUdpDnsClientCount,
            MaxPingClientCount = TransportDefaults.MaxPingClientCount,
            PacketQueueCapacity = Config.Transport.UdpForwardingQueueCapacity,
            IcmpTimeout = TransportDefaults.IcmpTimeout,
            UdpBufferSize = Config.Transport.UdpForwardingBufferSize,
            LogScope = null
        });
        _forwardingManager.PacketReceived += Forwarder_PacketReceived;

        // Stream handler
        var streamHandler = new ClientStreamHandler(
            this,
            sessionId: Config.SessionId,
            sessionKey: Config.SessionKey,
            domainFilterService: options.DomainFilteringService,
            socketFactory: options.SocketFactory,
            tunnel: _tunnel,
            trafficMeter: _trafficMeter,
            tcpConnectTimeout: Config.Transport.TcpConnectTimeout,
            forwardingManager: _forwardingManager,
            netFilter: _netFilter,
            streamForwardingBufferSize: Config.Transport.StreamForwardingBufferSize,
            dnsServers: Config.DnsConfig.DnsServers,
            splitDnsMode: options.SplitDnsMode,
            passthroughState: PassthroughState);

        // ends the device's TCP connections, for TCP forwarding and for traffic excluded from the VPN
        _clientTcpHost = new ClientTcpHost(streamHandler);
        _clientTcpHost.PacketReceived += ClientTcpHostPacketReceived;

        // packet handler
        _packetHandler = new ClientPacketHandler(
            tunnel: _tunnel,
            clientTcpHost: _clientTcpHost,
            domainFilteringService: options.DomainFilteringService,
            netFilter: _netFilter,
            forwardingManager: _forwardingManager,
            dnsServers: Config.DnsConfig.DnsServers,
            isIpV6SupportedByServer: Config.IsIpV6SupportedByServer,
            splitDnsMode: options.SplitDnsMode,
            passthroughState: PassthroughState);

        _status = new ClientSessionStatus(
            session: this,
            tunnel: _tunnel,
            trafficMeter: _trafficMeter,
            domainFilteringService: options.DomainFilteringService,
            requestSender: _requestSender,
            forwardingManager: _forwardingManager,
            streamHandler: streamHandler,
            packetHandler: _packetHandler,
            accessUsage: options.AccessUsage);

        if (options.Tracker != null)
            _clientUsageTracker = new ClientUsageTracker(_status, options.Tracker);

        // Ad
        _adHandler = new SessionAdHandler(this);
        _adHandler.IsWaitingForChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);

        // Create simple disposable objects
        _cancellationTokenSource = new CancellationTokenSource();
        _cleanupJob = new Job(Cleanup, nameof(VpnHoodClient));

        // A rule that changes while a domain rule is on ends the TCP connections, so the apps' new ones follow it: a
        // TCP connection is then decided once, by its name first (ClientPacketHandler), and its packets meet no IP
        // gate that a new block would stop. Followed before the first config, as is Split Domains turned on or off,
        // so a change that comes as the session is built is not missed until the next. The rules' state is read after,
        // under the lock a change takes, so none falls between
        if (_netFilter.IpFilter != null)
            _netFilter.IpFilter.Changed += NetFilter_Changed;
        if (_netFilter.DomainFilter != null)
            _netFilter.DomainFilter.Changed += NetFilter_Changed;

        lock (_filterLock)
            _wasDomainFilterOn = IsDomainFilterOn;

        _domainFilteringService.IsEnabledChanged += DomainFilteringService_IsEnabledChanged;

        _requestSender.ConnectorService.QuicReachabilityChanged += ConnectorService_QuicReachabilityChanged;
        UpdateConfig();
    }

    public async Task Start(CancellationToken cancellationToken)
    {
        // can not start again
        if (State != ClientState.None)
            throw new InvalidOperationException("Client has been already started.");

        // set state
        State = ClientState.Connecting;

        // start client host
        _clientTcpHost.Start();

        // we can start managing datagram channels but lets wait for it after ad
        var manageChannelsTask = ManagePacketChannels(waitForLock: false, cancellationToken);

        // the ad's first try comes before the adapter, so its network sees no VPN; the routes after it follow below, but
        // after a stop, which ends the start here
        var isAdShown = Config.AdRequirement == AdRequirement.None ||
                        await _adHandler.TryShowBeforeVpn(cancellationToken).Vhc();

        // manage datagram channels
        await manageChannelsTask.Vhc();

        // closed meanwhile: go no further. The closing ends the ad wait too, and that is no failed ad to retry
        // once the adapter is up
        ThrowIfClosing();

        // start adapter: a close ends its start at its next step, or before its first, where it came after the look
        // above
        using var adapterStartCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _adapterStartCts.Token);

        try {
            await _vpnAdapter.Start(Config.AdapterOptions, adapterStartCts.Token).Vhc();
        }
        catch (OperationCanceledException) when (IsClosing && !cancellationToken.IsCancellationRequested) {
            ThrowIfClosing();
            throw;
        }

        // A close whose stop came between the look above and the start found the adapter down and left it, and the
        // start brought it up after: down again, as the close would have it, as an adapter the caller keeps stays after
        // its client
        if (IsClosing) {
            if (_vpnAdapter.IsStarted)
                await VhInvoker.TryInvokeAsync("stop the VPN adapter", LogLevel.Warning, _vpnAdapter.Stop).Vhc();

            ThrowIfClosing();
        }

        // an ad that failed before the adapter, on the routes after it
        if (!isAdShown)
            await _adHandler.ShowAfterVpn(cancellationToken).Vhc();

        // closed while the adapter started or the ad was retried: the caller must not take it for connected
        ThrowIfClosing();
        State = ClientState.Connected;
    }

    private bool IsClosing => _state is ClientState.Disconnecting or ClientState.Disposed;

    // a start that its session's closing ends fails with what closed the session, when that was an error
    private void ThrowIfClosing()
    {
        if (IsClosing && LastException != null)
            ExceptionDispatchInfo.Throw(LastException);

        ObjectDisposedException.ThrowIf(IsClosing, this);
    }

    private bool ShouldManagePacketChannels {
        get {
            // already at capacity: UDP's is its socket, open; TCP's its channels, up to the maximum. Asked per packet,
            // so a UDP session skips the count, which takes a lock
            var isAtCapacity = _channelProtocol == ChannelProtocol.Udp
                ? _udpChannel is { IsSocketOpen: true }
                : _tunnel.PacketChannelCount >= _tunnel.MaxPacketChannelCount;
            if (isAtCapacity)
                return false;

            // RETRY-FLOOD FIX (device-measured 2026-06-10): this is checked per outgoing packet, so when
            // channel creation kept failing ("Unexpected response" on the WebSocket upgrade) the client
            // hammered the server with ~5 TLS handshakes/sec — 464 handshakes/323 requests in one minute —
            // whose native transients alone jetsam-killed the iOS extension (a death spiral). The backoff
            // window between FAILED attempts (1s, 2s, 4s ... capped at 15s) throttles the retries.
            return _packetChannelBackoff.IsReady;
        }
    }

    public ClientState State {
        get {
            if (IsClosing) return _state;
            if (AdHandler.IsWaitingForAd) return ClientState.WaitingForAd;
            return _state;
        }
        private set {
            // A closing session does not reopen, whatever a request still under way comes back with: the look and the
            // set are one step, as a close may set its state between them
            lock (_stateLock) {
                if (_state == value) return;
                if (IsClosing && value is not ClientState.Disposed)
                    return;

                _state = value;
            }

            // raised in place, as the client's release runs inside the Disposed one; a failed handler must not stop
            // the close, whose first step this may be
            VhInvoker.TryInvoke("raise the session's state change", LogLevel.Error,
                () => StateChanged?.Invoke(this, EventArgs.Empty));
        }
    }

    // Each setting is set under the lock its update takes, with it: an update under way, as the adapter's, reads the old
    // value and writes the tunnel protocol back after the set
    public bool DropUdp {
        get => _dropUdp;
        set {
            lock (_configLock) {
                if (_dropUdp == value) return;
                _dropUdp = value;
                UpdateConfigCore();
            }
        }
    }

    public bool DropQuic {
        get => _dropQuic;
        set {
            lock (_configLock) {
                if (_dropQuic == value) return;
                _dropQuic = value;
                UpdateConfigCore();
            }
        }
    }

    public bool UseTcpForwarding {
        get => _useTcpForwarding;
        set {
            lock (_configLock) {
                if (_useTcpForwarding == value) return;
                _useTcpForwarding = value;
                UpdateConfigCore();
            }
        }
    }

    // set: the one asked for; get: the one taken
    public ChannelProtocol ChannelProtocol {
        get => _channelProtocol;
        set {
            lock (_configLock) {
                if (_requestedChannelProtocol == value) return;
                _requestedChannelProtocol = value;
                var channelProtocol = _channelProtocol;
                UpdateConfigCore();

                // a protocol that can not be had leaves the one taken as it was, which the update does not log
                if (_channelProtocol == channelProtocol && _channelProtocol != value)
                    LogChannelProtocol(_requestSender.ConnectorService.IsQuicUnreachable);
            }
        }
    }

    // the protocol taken, and why, where it is not the one asked for
    private void LogChannelProtocol(bool isQuicUnreachable)
    {
        var unavailableReason =
            ChannelProtocolValidator.GetUnavailableReason(_requestedChannelProtocol, Info, isQuicUnreachable);
        if (unavailableReason != null)
            VhLogger.Instance.LogWarning("VpnProtocol is {VpnProtocol} in place of {RequestedProtocol}, as {Reason}.",
                _channelProtocol, _requestedChannelProtocol, unavailableReason);
        else
            VhLogger.Instance.LogInformation("VpnProtocol is changed to {VpnProtocol}.", _channelProtocol);
    }

    private bool CalcUseTcpForwarding(bool isTcpPacketSupported)
    {
        // server does not support TCP forwarding
        // ReSharper disable once ConvertIfStatementToReturnStatement
        if (Info is { IsTcpForwardingSupported: false })
            return false;

        // server does not support tcp packets so only TCP forwarding can work
        if (!isTcpPacketSupported)
            return true;

        // DomainFilter needs TcpForwarding
        if (_domainFilteringService.IsEnabled)
            return true;

        // follow config
        return _useTcpForwarding;
    }

    // One update at a time: the setters and the adapter's and the domain filter's events each run one, and an older
    // one's flags written after a newer one's would stay. Not on the packets' path
    private void UpdateConfig()
    {
        lock (_configLock)
            UpdateConfigCore();
    }

    private void UpdateConfigCore()
    {
        // UseTcp, by IP version: a server may carry IPv6 TCP only by forwarding
        var useTcpForwardingIpV4 = CalcUseTcpForwarding(Info.IsTcpPacketIpV4Supported);
        var useTcpForwardingIpV6 = CalcUseTcpForwarding(Info.IsTcpPacketIpV6Supported);

        // DropQuic and DropUdp move apps to TCP, which helps only where TCP forwarding is chosen: by the user, or by the
        // server's Cloak Mode. Then every IP version's TCP is forwarded, so one flag serves both. Forwarding the client
        // takes on by itself, for a server adapter that carries no TCP packets of a version or for the domain rules,
        // drops nothing, nor does TCP as packets. A server that does not carry QUIC or UDP has the client drop it
        // whatever the setting, as it would not cross the server
        var isTcpForwardingChosen = Info.IsTcpForwardingSupported && (_useTcpForwarding || Info.IsTcpForwardingRequired);
        var dropQuic = (_dropQuic && isTcpForwardingChosen) || !Info.IsQuicPacketSupported;
        var dropUdp = (_dropUdp && isTcpForwardingChosen) || !Info.IsUdpPacketSupported;

        // ChannelProtocol: the one asked for, or TCP where the session can not have it, for now or for good. UDP takes
        // every packet at once, and a turn to TCP stops it before its first TCP channel
        // QUIC marked unreachable is probed only while the session asks for it
        _requestSender.ConnectorService.SetQuicWanted(
            _requestedChannelProtocol == ChannelProtocol.Quic && Info.IsQuicChannelSupported);
        var isQuicUnreachable = _requestSender.ConnectorService.IsQuicUnreachable;
        _channelProtocol = ChannelProtocolValidator.Validate(_requestedChannelProtocol, Info, isQuicUnreachable);
        _tunnel.UseUdp = _channelProtocol == ChannelProtocol.Udp;
        if (_channelProtocol != _oldChannelProtocol) {
            LogChannelProtocol(isQuicUnreachable);
            _oldChannelProtocol = _channelProtocol;
            _requestSender.ConnectorService.UseQuic = _channelProtocol == ChannelProtocol.Quic && Config.HostQuicEndPoint != null;
            _requestSender.ConnectorService.QuicEndPoint = Config.HostQuicEndPoint;
            _tunnel.RemoveChannels<IPacketChannel>();
            _packetChannelBackoff.Reset(); // new protocol is a fresh start: clear the old protocol's retry-flood backoff
            Task.Run(() => ManagePacketChannels(waitForLock: false, _cancellationTokenSource.Token));
        }

        if (useTcpForwardingIpV4 != _useTcpForwarding)
            VhLogger.Instance.LogWarning("UseTcpForwarding is changed to {UseTcpForwarding} because of config or capability change.", useTcpForwardingIpV4);

        // why a requested drop is off: the server forwards no TCP, or no one chose TCP forwarding
        var dropOffReason = Info.IsTcpForwardingSupported
            ? "neither the setting nor the server's Cloak Mode turns TCP forwarding on"
            : "the server does not forward TCP";

        if (_dropQuic && !dropQuic)
            VhLogger.Instance.LogWarning("DropQuic is off, as {Reason}.", dropOffReason);

        if (_dropUdp && !dropUdp)
            VhLogger.Instance.LogWarning("DropUdp is off, as {Reason}.", dropOffReason);

        WarnIfTcpUnreadByDomainRules();

        // update handlers. The requested drops stay as asked: a time without TCP forwarding turns them off only for
        // that time
        _packetHandler.UseTcpForwardingIpV4 = useTcpForwardingIpV4;
        _packetHandler.UseTcpForwardingIpV6 = useTcpForwardingIpV6;
        _packetHandler.DropQuic = dropQuic;
        _packetHandler.DropUdp = dropUdp;

        // update ipv6 support
        var isIpV6Supported = _vpnAdapter.IsIpVersionSupported(IpVersion.IPv6);
        _packetHandler.IsIpV6SupportedByClient = isIpV6Supported;
        _forwardingManager.IsIpV6Supported = isIpV6Supported;
    }

    // A domain rule reads a TCP connection's name only where the client forwards it: from a server that forwards no TCP,
    // the connections go as packets, which no rule reads. By the rules themselves, as names may be read with none
    // (ForceLogSni); under the config lock, once each time a rule comes
    private void WarnIfTcpUnreadByDomainRules()
    {
        var isTcpUnreadByDomainRules = _netFilter.DomainFilter is { IsEmpty: false } && !Info.IsTcpForwardingSupported;
        if (isTcpUnreadByDomainRules && !_isTcpUnreadByDomainRules)
            VhLogger.Instance.LogWarning(
                "The domain rules cannot read TCP connections, as the server does not forward TCP. " +
                "SessionId: {SessionId}, HostEndPoint: {HostEndPoint}",
                VhLogger.FormatSessionId(Config.SessionId), VhLogger.Format(Config.HostTcpEndPoint));

        _isTcpUnreadByDomainRules = isTcpUnreadByDomainRules;
    }

    private void VpnAdapter_PrimaryAdapterIpChanged(object? sender, EventArgs e)
    {
        UpdateConfig();
    }

    private void DomainFilteringService_IsEnabledChanged(object? sender, EventArgs e)
    {
        UpdateConfig();
    }

    // The rules' generation: a connection that its stream decided under one does not go out under another
    // (ClientStreamHandler)
    internal int FilterGeneration => Volatile.Read(ref _filterGeneration);

    // Adds the channel of a connection decided under a generation of the rules, unless they have changed since. A
    // change takes the same lock before its reset, so the channel is refused, or it is added before the reset, which
    // then ends it: no channel of the old rules is added after the reset has run
    internal void AddChannelUnlessRulesChanged(int filterGeneration, Action addChannel)
    {
        lock (_filterLock) {
            if (_filterGeneration != filterGeneration)
                throw new NetFilterException("The filter rules changed while the connection was decided.");

            addChannel();
        }
    }

    // The service's flag follows the domain filter's event as this session does, and it may come second, so the filter
    // is asked too
    private bool IsDomainFilterOn => _domainFilteringService.IsEnabled || _netFilter.DomainFilter is { IsEmpty: false };

    private void NetFilter_Changed(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        lock (_configLock)
            WarnIfTcpUnreadByDomainRules();

        lock (_filterLock) {
            // With no domain rule on, before the change and after it, nothing needs ending: each packet of a TCP
            // connection still meets the IP gates, so a new block stops it there. With one on, a connection is
            // decided once, by its name first, and no gate sees its packets after: so the connections end when the
            // last domain rule goes too, which decided them, and when the first one comes, which never saw them
            var wasDomainFilterOn = _wasDomainFilterOn;
            _wasDomainFilterOn = IsDomainFilterOn;
            if (!wasDomainFilterOn && !_wasDomainFilterOn)
                return;

            // The generation first. The reset below ends the connections on the device's side, one still being set
            // up too, but not what such a one has under way on the other: the connect to its host, or the request to
            // the server, whose channel the generation then refuses
            _filterGeneration++;
        }

        VhLogger.Instance.LogInformation("The filter rules have changed, so the TCP connections end, and new ones follow the new rules.");
        try {
            DropCurrentConnections();
        }
        catch (Exception ex) {
            // the connections decided by the old rules would go on: the session ends instead
            _ = DisposeAsync(ex);
        }
    }

    // The host moved to other networks: the tunnel's connections from the old ones are dead, yet an OS may keep
    // them open until the channel idle timeout (Linux does), so they go now and new ones open from the new
    // network; the apps' forwarded TCP connections go with theirs
    private void VpnAdapter_PrimaryNetworkChanged(object? sender, EventArgs e)
    {
        if (IsClosing)
            return;

        try {
            VhLogger.Instance.LogInformation("The network changed. Replacing the tunnel's connections...");
            _udpChannel?.CloseSocket();
            Interlocked.Exchange(ref _networkCts, new CancellationTokenSource()).TryCancel();
            _requestSender.ConnectorService.DropConnections();
            _tunnel.RemoveChannels<IPacketChannel>();
            DropCurrentConnections();

            // the protocol asked for, or TCP while QUIC stays marked, which the new network tries at once: after the old
            // channels went, so a channel the turn adds is not removed
            UpdateConfig();
            _packetChannelBackoff.Reset();
            Task.Run(() => ManagePacketChannels(waitForLock: true, _cancellationTokenSource.Token));
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not replace the tunnel's connections after a network change.");
        }
    }

    // QUIC marked unreachable, the session takes TCP; the mark taken back, QUIC again. The mark comes on the request that
    // found it, before its connection goes on, so a packet channel it makes is not dropped by the turn
    private void ConnectorService_QuicReachabilityChanged(object? sender, EventArgs e)
    {
        if (IsClosing)
            return;

        VhInvoker.TryInvoke("follow QUIC's reachability", LogLevel.Error, UpdateConfig);
    }

    // The adapter stopped on its own and stays down. Without it, the device's traffic bypasses the
    // tunnel, so the session ends with the error rather than staying connected in name; an error of its
    // own, which always on tries again, as the next connect makes a new adapter.
    private void VpnAdapter_Failed(object? sender, Exception ex)
    {
        _ = DisposeAsync(new VpnAdapterFailedException($"The VPN adapter has stopped. {ex.Message}", ex));
    }

    private void VpnAdapter_PacketReceived(object? sender, IpPacket ipPacket)
    {
        // stop traffic if the client has been disposed; the packet is this handler's, so it goes here
        if (_disposed) {
            ipPacket.Dispose();
            return;
        }

        // stop traffic if the client is paused and unpause after AutoPauseTimeout
        if (_autoWaitTime != null) {
            if (FastDateTime.UtcNow - _autoWaitTime.Value < Config.Transport.AutoWaitTimeout)
                throw new PacketDropException("Connection is paused. The packet has been dropped.");

            // resume connection if the client is paused and AutoWaitTimeout is not set
            _autoWaitTime = null;
            State = ClientState.Unstable;
        }

        // Manage datagram channels if needed
        if (ShouldManagePacketChannels && !_packetChannelLock.IsLocked)
            _ = ManagePacketChannels(waitForLock: false, _cancellationTokenSource.Token);

        // simple process if domain filtering is not enabled to improve performance
        _packetHandler.ProcessOutgoingPacket(ipPacket);
    }

    private void ClientTcpHostPacketReceived(object? sender, IpPacket ipPacket) =>
        ProcessIncomingPacket(ipPacket, true);

    private void Forwarder_PacketReceived(object? sender, IpPacket ipPacket) =>
        ProcessIncomingPacket(ipPacket, true);

    private void Tunnel_PacketReceived(object? sender, IpPacket ipPacket) =>
        ProcessIncomingPacket(ipPacket, false);

    // WARNING: Performance Critical!
    private void ProcessIncomingPacket(IpPacket ipPacket, bool useMapper)
    {
        if (useMapper && _netFilter.IpMapper?.FromHost(ipPacket.Protocol, ipPacket.GetSourceEndPoint(), out var newEndPoint) == true) {
            ipPacket.SetSourceEndPoint(newEndPoint);
            ipPacket.UpdateAllChecksums();
        }

        _vpnAdapter.SendPacketQueued(ipPacket);
    }

    // Without waitForLock, a lock taken means another thread is managing the channels already. A network change
    // waits for it: an add on the old network gives it up at once, cut off
    private async ValueTask ManagePacketChannels(bool waitForLock, CancellationToken cancellationToken)
    {
        using var lockResult = await _packetChannelLock.LockAsync(
            waitForLock ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, cancellationToken).Vhc();
        if (!lockResult.Succeeded)
            return;

        var networkCts = _networkCts;
        try {
            // check is adding channels allowed (includes the retry-flood backoff; see ShouldManagePacketChannels)
            if (!ShouldManagePacketChannels)
                return;

            if (_channelProtocol == ChannelProtocol.Udp) {
                var udpChannel = _udpChannel ?? throw new InvalidOperationException("The server serves no UDP.");
                udpChannel.OpenSocket();
            }
            else {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, networkCts.Token);
                await AddTcpPacketChannel(linkedCts.Token).Vhc();
            }

            _packetChannelBackoff.Reset();
        }
        catch (Exception) when (networkCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
            // no failure to back off from: the network change adds a channel itself
            VhLogger.Instance.LogDebug(GeneralEventId.PacketChannel,
                "A packet channel being added on the old network was cut off by the network change.");
        }
        catch (Exception ex) {
            _packetChannelBackoff.OnFail();
            if (!_disposed)
                VhLogger.LogError(GeneralEventId.PacketChannel, ex, "Could not Manage PacketChannels.");
        }
    }


    private async Task AddTcpPacketChannel(CancellationToken cancellationToken)
    {
        // nothing goes out on UDP after this, not even a packet that took UDP as the session turned to TCP: every
        // datagram sent is below the request's UDP seq, so none can turn the server back to UDP
        _udpChannel?.CloseSocket();

        // Create and send the Request Message
        var requestId = UniqueIdFactory.Create();
        var request = new TcpPacketChannelRequest {
            RequestId = requestId,
            ChannelId = requestId, // use request id as channel id for simplicity
            SessionId = Config.SessionId,
            SessionKey = Config.SessionKey,
            ActiveChannelIds = _tunnel.GetPacketChannels().Select(c => c.ChannelId).ToArray(),
            UdpSendSequenceNumber = _udpChannel?.NextSendSequenceNumber
        };

        var requestResult = await SendRequest<SessionResponse>(request, cancellationToken).Vhc();
        try {
            // the session turned to UDP while this channel was connecting: it is no longer wanted
            if (_channelProtocol == ChannelProtocol.Udp) {
                _ = requestResult.TryDisposeAsync();
                return;
            }

            var lifespan = DrawPacketChannelLifespan(Config.MinPacketChannelLifespan, Config.MaxPacketChannelLifespan);

            // add the new channel; it never holds the adapter's reader, which carries all the device's
            // traffic: a full queue drops its oldest packet, as a router on the path would
            var channel = new StreamPacketChannel(new StreamPacketChannelOptions {
                StreamConnection = requestResult.StreamConnection,
                BufferSize = Config.Transport.PacketChannelBufferSize,
                ChannelId = request.ChannelId,
                RequestTime = request.RequestTime,
                Blocking = false,
                AutoDisposePackets = true,
                Lifespan = lifespan,
                TrafficMeter = _trafficMeter
            });
            _tunnel.AddChannel(channel, true);
            CreatedPacketChannelCount++;
        }
        catch {
            _ = requestResult.TryDisposeAsync();
            throw;
        }
    }

    internal Task<ConnectorRequestResult<T>> SendRequest<T>(ClientRequest request,
        CancellationToken cancellationToken) where T : SessionResponse
    {
        return SendRequest<T>(new ClientRequestEx { Request = request }, cancellationToken);
    }

    internal async Task<ConnectorRequestResult<T>> SendRequest<T>(ClientRequestEx request,
        CancellationToken cancellationToken) where T : SessionResponse
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        try {
            // create a connection and send the request 
            var requestResult = await _requestSender.SendRequest<T>(request, cancellationToken).Vhc();
            _status.Update(requestResult.Response.AccessUsage);

            // client is disposed meanwhile
            if (_disposed) {
                _ = requestResult.TryDisposeAsync();
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            _lastConnectionErrorTime = null;

            // an answered request ends the trouble that failed ones began. It does not connect a session that is
            // still starting: Start does, once the adapter is up
            if (_state is ClientState.Unstable or ClientState.Waiting)
                State = ClientState.Connected;

            return requestResult;
        }
        catch (SessionException ex) {
            _status.Update(ex.SessionResponse.AccessUsage);

            // SessionException means that the request accepted by server but there is an error for that request
            _lastConnectionErrorTime = null;

            // close session if server has ended the session
            if (ex.SessionResponse.ErrorCode != SessionErrorCode.GeneralError &&
                ex.SessionResponse.ErrorCode != SessionErrorCode.RewardedAdRejected) {
                await DisposeAsync(ex).Vhc();
            }

            throw;
        }
        catch (Exception ex) {
            if (_disposed)
                throw;

            var now = FastDateTime.UtcNow;
            _lastConnectionErrorTime ??= now;

            // dispose by session timeout and must before pause because SessionTimeout is bigger than ReconnectTimeout
            if (now - _lastConnectionErrorTime.Value > Config.Transport.SessionTimeout)
                await DisposeAsync(ex).Vhc();

            // pause after retry limit, unless the network lacks the server's IP version, where no wait would end; a
            // pause's start asks whether the server has moved
            else if (now - _lastConnectionErrorTime.Value > Config.Transport.UnstableTimeout) {
                var isPauseStart = _state != ClientState.Waiting;
                if (isPauseStart && await EndIfServerIpVersionUnsupported().Vhc())
                    throw;

                _autoWaitTime = now;
                _status.WaitingCount++;
                State = ClientState.Waiting;
                VhLogger.Instance.LogWarning(ex, "Client is paused because of too many connection errors.");
                if (isPauseStart && _serverAddressCheck != null)
                    _ = VhInvoker.TryInvokeAsync("check whether the server has moved", LogLevel.Warning,
                        () => CheckServerAddress(_serverAddressCheck, _cancellationTokenSource.Token));
            }

            // set unstable state if it could not establish any connection
            else if (State == ClientState.Connected) {
                _status.UnstableCount++;
                State = ClientState.Unstable; //unstable
            }

            throw;
        }
    }

    private ValueTask Cleanup(CancellationToken cancellationToken)
    {
        if (FastDateTime.UtcNow > _status.SessionExpirationTime) {
            var ex = new SessionException(SessionErrorCode.SessionExpired);
            VhLogger.Instance.LogError(GeneralEventId.Session, ex, "Session has been expired.");
            return DisposeAsync(ex);
        }

        return default;
    }

    // A network with the other IP version alone never reaches the server's address: the session ends for a new
    // connect, whose server finder takes an address the network has. Only by the network's versions, never by a
    // failed connect: a network with neither version is not up yet, and a server that does not answer on a network
    // with its version may come back, so both wait. Through a user's proxy, the proxy reaches the server. The adapter
    // looks again first, as the OS may move the traffic to another network after the address change it saw: Android
    // to a Wi-Fi once it has validated it.
    internal async Task<bool> EndIfServerIpVersionUnsupported()
    {
        if (_requestSender.ConnectorService.IsProxyEnabled)
            return false;

        _vpnAdapter.RefreshPrimaryAdapterIps();
        var serverIpVersion = VpnEndPoint.TcpEndPoint.IpVersion();
        var otherIpVersion = serverIpVersion == IpVersion.IPv4 ? IpVersion.IPv6 : IpVersion.IPv4;
        if (_vpnAdapter.IsIpVersionSupported(serverIpVersion) || !_vpnAdapter.IsIpVersionSupported(otherIpVersion))
            return false;

        VhLogger.Instance.LogWarning(
            "The network has no {ServerIpVersion}, which the server's address needs, only {OtherIpVersion}. " +
            "Ending the session for a new connect...", serverIpVersion, otherIpVersion);
        await DisposeAsync(new ServerIpVersionUnsupportedException(
            $"This network has no {serverIpVersion}, which the server's address needs. Please connect again.")).Vhc();
        return true;
    }

    // A packet channel's age limit: at random from the shortest up to, not including, the longest, by ticks, as whole
    // seconds made one under a second 0, which closed the channel at its first check; the shortest where the two are
    // equal; none where the longest is infinite
    internal static TimeSpan? DrawPacketChannelLifespan(TimeSpan minLifespan, TimeSpan maxLifespan)
    {
        return VhUtils.IsInfinite(maxLifespan)
            ? null
            : TimeSpan.FromTicks(Random.Shared.NextInt64(minLifespan.Ticks, maxLifespan.Ticks));
    }

    // A server that stopped answering may have moved, its name now giving other addresses: the session then ends with
    // that error, carrying them, for a new connect. Not once a request was answered meanwhile: the server is still
    // where the session is, whatever its name says. One check at a time: a pause may start while the last pause's
    // check still waits for its answer.
    internal async Task CheckServerAddress(ServerAddressCheck serverAddressCheck, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _isCheckingServerAddress, 1) == 1)
            return;

        try {
            var newAddresses = await serverAddressCheck.TryGetNewAddresses(cancellationToken).Vhc();
            if (newAddresses is null)
                return;

            if (_state is not (ClientState.Unstable or ClientState.Waiting)) {
                VhLogger.Instance.LogInformation("The session recovered while the server's name was asked, so it goes on.");
                return;
            }

            await DisposeAsync(new ServerAddressChangedException(
                "The server's address has changed. Please connect again.", newAddresses)).Vhc();
        }
        finally {
            Volatile.Write(ref _isCheckingServerAddress, 0);
        }
    }

    public void DropCurrentConnections()
    {
        _clientTcpHost.DropCurrentConnections();
        _tunnel.RemoveChannels<IStreamForwardingChannel>();
    }

    public async Task UpdateStatus(CancellationToken cancellationToken)
    {
        // all request will update the status
        var requestResult = await SendRequest<SessionResponse>(
                new SessionStatusRequest {
                    RequestId = UniqueIdFactory.Create(),
                    SessionId = Config.SessionId,
                    SessionKey = Config.SessionKey
                },
                cancellationToken)
            .Vhc();

        _ = requestResult.TryDisposeAsync();
    }



    private ValueTask DisposeAsync(Exception ex)
    {
        // DisposeAsync will try SendByte, and it may cause calling this dispose method again and go to deadlock
        if (_disposed || _disposeLock.IsLocked) // IsLocked means that DisposeAsync is already running
            return ValueTask.CompletedTask;

        VhLogger.Instance.LogDebug(ex, "Session is closing due to an error.");
        LastException = ex;
        return DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        using var lockScope = await _disposeLock.LockAsync(CancellationToken.None).Vhc();
        if (_disposed)
            return;

        // set state to disconnecting, and end an adapter start under way, before the stop
        VhLogger.Instance.LogInformation("Session is closing...");
        State = ClientState.Disconnecting;
        _adapterStartCts.TryCancel();

        // stop adapter and events before sending bye request to free client from VPN as fast as possible and
        // Do not dispose VpnAdapter. It must be at the end of the disposal process so channels can be disposed properly
        // network change events can cause problems too. Always: one down for a restart would come back otherwise
        await VhInvoker.TryInvokeAsync("stop the VPN adapter", LogLevel.Warning, _vpnAdapter.Stop).Vhc();

        // dispose async resources

        // Sending Bye if the session was active before disposal
        var shouldSendBye = LastException == null;
        if (shouldSendBye) {
            VhLogger.Instance.LogInformation("Sending bye to the server...");
            try {
                // don't use SendRequest because it can be disposed
                var byeTimeout = TransportDefaults.ByeTimeout.WhenNoDebugger();
                using var byteCts = new CancellationTokenSource(byeTimeout);
                var requestResult = await _requestSender.SendRequest<SessionResponse>(
                        new ByeRequest {
                            RequestId = UniqueIdFactory.Create(),
                            SessionId = Config.SessionId,
                            SessionKey = Config.SessionKey
                        },
                        byteCts.Token)
                    .Vhc();

                _ = requestResult.TryDisposeAsync();
                VhLogger.Instance.LogInformation("Session has been closed on the server successfully.");
            }
            catch (Exception ex) {
                VhLogger.Instance.LogDebug(GeneralEventId.Request, ex, "Could not send the bye to the server..");
            }
        }

        await _cancellationTokenSource.TryCancelAsync().Vhc();

        // a sync Dispose may have run meanwhile
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        DisposeSyncMembers(isAdapterStopped: true);
        VhLogger.Instance.LogDebug("Disposing ConnectorService...");
        await _requestSender.DisposeAsync().Vhc();

        // invoke disposed event
        State = ClientState.Disposed;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        DisposeSyncMembers(isAdapterStopped: false);
        VhLogger.Instance.LogDebug("Disposing ConnectorService...");

        // not waited for: its connections' closes may wait for their peers
        _ = _requestSender.TryDisposeAsync();

        // invoke disposed event
        State = ClientState.Disposed;
    }

    // what both closes share; the request sender's close, async only, is each one's own, before the disposed state.
    // isAdapterStopped: the graceful close's, which has awaited the adapter's stop
    private void DisposeSyncMembers(bool isAdapterStopped)
    {
        State = ClientState.Disconnecting;
        _adapterStartCts.TryCancel();
        _cancellationTokenSource.TryCancel();
        _cancellationTokenSource.Dispose();
        _networkCts.TryCancel();
        _networkCts.Dispose();

        // stop adapter and events before sending bye request
        // Do not dispose VpnAdapter. It must be at the end of the disposal process so channels can be disposed properly
        // network change events can cause problems too. Always: one down for a restart would come back otherwise.
        // The quick close's one block, as the adapter's own Dispose (the owner's exception to rule 13, 2026-11-30): the
        // session's end tells its host that the adapter is down. Called on this thread, which the stop reads before any
        // await, so a close on the adapter's reader does not wait for itself; its awaits leave any synchronization
        // context
        if (!isAdapterStopped)
            VhInvoker.TryInvoke("stop the VPN adapter", LogLevel.Warning, () => _vpnAdapter.Stop().VhWaitSync());

        // stop processing tunnel & adapter packets
        _vpnAdapter.PacketReceived -= VpnAdapter_PacketReceived;
        _vpnAdapter.PrimaryAdapterIpChanged -= VpnAdapter_PrimaryAdapterIpChanged;
        _vpnAdapter.PrimaryNetworkChanged -= VpnAdapter_PrimaryNetworkChanged;
        _vpnAdapter.Failed -= VpnAdapter_Failed;
        _tunnel.PacketReceived -= Tunnel_PacketReceived;
        _clientTcpHost.PacketReceived -= ClientTcpHostPacketReceived;
        _forwardingManager.PacketReceived -= Forwarder_PacketReceived;
        _domainFilteringService.IsEnabledChanged -= DomainFilteringService_IsEnabledChanged;
        _requestSender.ConnectorService.QuicReachabilityChanged -= ConnectorService_QuicReachabilityChanged;
        if (_netFilter.IpFilter != null)
            _netFilter.IpFilter.Changed -= NetFilter_Changed;
        if (_netFilter.DomainFilter != null)
            _netFilter.DomainFilter.Changed -= NetFilter_Changed;

        PassthroughState.PassthroughForAd = false;

        // stop reusing tcp connections for faster disposal
        _requestSender.ConnectorService.AllowChannelReuse = false;

        VhLogger.Instance.LogDebug("Disposing ClientHost...");
        _clientTcpHost.Dispose();

        // the tunnel's UDP channel, and its socket, go with it
        VhLogger.Instance.LogDebug("Disposing Tunnel...");
        _tunnel.Dispose();
        _trafficMeter.Dispose();

        VhLogger.Instance.LogDebug("Disposing ForwardingManager...");
        _forwardingManager.Dispose();

        _cleanupJob.Dispose();
        _clientUsageTracker?.Dispose();
        AdHandler.Dispose();
    }
}
