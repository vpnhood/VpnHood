using Ga4.Trackers;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Trackers;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Server.Access;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.OsConfiguration;
using VpnHood.Core.Server.ProbeResistance;
using VpnHood.Core.Server.ReverseProxies;
using VpnHood.Core.Server.SystemInformation;
using VpnHood.Core.Server.Utils;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.ProbeResistance;
using VpnHood.Core.Tunneling.Sockets;

namespace VpnHood.Core.Server;

/// <summary>
/// Represents a VPN server: it takes its configuration from its access manager, listens for clients, and carries their
/// sessions, until it is disposed.
/// </summary>
/// <remarks>
/// Once started, it asks the access manager for its configuration until it has one, pausing after failures, then sends
/// it its status at the configuration's interval, by default every 2 minutes, which may ask for a new configuration. A
/// configuration of its own (<see cref="ServerOptions.Config"/>) overrides the settings it sets.
/// </remarks>
public class VpnHoodServer : IAsyncDisposable, IDisposable
{
    private readonly bool _autoDisposeAccessManager;
    private readonly string _lastConfigFilePath;
    private readonly ConfigErrorTracker _configErrorTracker;
    private bool _disposing; // a close has begun, either one: no new work
    private bool _disposed; // the release has run
    private Exception? _lastConfigException;
    private string? _lastConfigCode;
    private readonly bool _publicIpDiscovery;
    private readonly ServerConfig? _config;
    private Task _configureTask = Task.CompletedTask;
    private Task _sendStatusTask = Task.CompletedTask;
    private readonly Http01ChallengeService _http01ChallengeService;
    private readonly OsConfigurationService? _osConfigurationService;
    private readonly ISystemInfoProvider _systemInfoProvider;
    private readonly NetFilter _netFilter;
    private readonly IReadOnlyList<IpNetwork> _nonPublicNetworks;
    private readonly ReverseProxyTrust _reverseProxyTrust;
    private readonly UnauthenticatedConnections _unauthenticatedConnections = new();
    internal int UnauthenticatedConnectionCount => _unauthenticatedConnections.Count;
    private bool _isRestarted = true;
    private readonly Job _configureAndSendStatusJob;
    private ServerHostEndPointStatus[] _endPointStatuses = [];
    private bool _endPointStatusesSent;
    private readonly ConfiguringSocketFactory _socketFactory;
    private readonly TimeSpan _serverHostDisposeTimeout;
    private readonly AsyncLock _disposeLock = new();

    internal ServerHost ServerHost { get; }
    /// <summary>Gets the server's version: this assembly's.</summary>
    public static Version ServerVersion => typeof(VpnHoodServer).Assembly.GetName().Version ?? new Version();

    /// <summary>Gets the server's sessions.</summary>
    public SessionManager SessionManager { get; }
    internal ServerState State { get; private set; } = ServerState.NotStarted;
    internal IAccessManager AccessManager { get; }

    /// <summary>Initializes a new instance of the <see cref="VpnHoodServer"/> class.</summary>
    /// <param name="accessManager">The access manager, which the server disposes with itself.</param>
    /// <param name="options">The options.</param>
    /// <exception cref="ArgumentNullException"><paramref name="accessManager"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The options' VPN adapter has no NAT for IPv4.</exception>
    public VpnHoodServer(IAccessManager accessManager, ServerOptions options)
    {
        if (options.SocketFactory == null)
            throw new ArgumentNullException(nameof(options.SocketFactory));

        if (options.VpnAdapter?.IsNatSupported(IpVersion.IPv4) == false)
            throw new ArgumentException("The VPN adapter must support NAT for IPv4 to work with the server.",
                nameof(options));

        AccessManager = accessManager;
        _netFilter = options.NetFilter;
        _nonPublicNetworks = options.NonPublicNetworks;
        _systemInfoProvider = options.SystemInfoProvider ?? SystemInfoProviderFactory.Create();
        _socketFactory = new ConfiguringSocketFactory(new BindingSocketFactory(options.SocketFactory));
        SessionManager = new SessionManager(accessManager,
            socketFactory: _socketFactory,
            tracker: options.Tracker,
            vpnAdapter: options.VpnAdapter,
            natMappingWatcher: options.NatMappingWatcher,
            netFilter: options.NetFilter,
            serverVersion: ServerVersion,
            storagePath: options.StoragePath,
            options: new SessionManagerOptions {
                DeadSessionTimeout = options.DeadSessionTimeout,
                HeartbeatInterval = options.HeartbeatInterval,
                StatusTimeout = options.StatusTimeout,
                VirtualIpNetworkV4 = options.VirtualIpNetworkV4,
                VirtualIpNetworkV6 = options.VirtualIpNetworkV6
            });

        _http01ChallengeService = new Http01ChallengeService((token, cancellationToken) =>
            AccessManager.Acme_GetHttp01KeyAuthorization(token, cancellationToken),
            _unauthenticatedConnections, throttleRequests: options.Http01ChallengeThrottling);
        _autoDisposeAccessManager = options.AutoDisposeAccessManager;
        _lastConfigFilePath = Path.Combine(options.StoragePath, "last-config.json");
        _configErrorTracker = new ConfigErrorTracker(options.StoragePath, options.ConfigErrorStrikeDuration, options.ConfigErrorRetryInterval);
        _publicIpDiscovery = options.PublicIpDiscovery;
        _osConfigurationService = options.OsConfigurationProvider != null
            ? new OsConfigurationService(options.OsConfigurationProvider, options.StoragePath, options.IsPrivilegedProcess)
            : null;
        _config = options.Config;
        _serverHostDisposeTimeout = options.ServerHostDisposeTimeout;
        _reverseProxyTrust = new ReverseProxyTrust(options.StoragePath, httpMessageHandler: null);
        ServerHost = new ServerHost(SessionManager, options.DownloadsPath, options.QuicServer, _reverseProxyTrust,
            _unauthenticatedConnections);

        VhLogger.TcpCloseEventId = GeneralEventId.Stream;
        // started by Start, its first periodic run an interval after Start's own: a run queued before that sent a
        // status of its own right after the start, which a caller's status call then skipped as already under way
        _configureAndSendStatusJob = new Job(ConfigureAndSendStatus, new JobOptions {
            Interval = options.ConfigureInterval,
            Name = nameof(VpnHoodServer),
            AutoStart = false
        });
    }

    internal async ValueTask ConfigureAndSendStatus(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposing, this);
        using var scope = VhLogger.Instance.BeginScope("Server");

        switch (State) {
            case ServerState.Waiting when _configureTask.IsCompleted:
                if (_configErrorTracker.IsPaused) return;
                _configureTask = Configure(cancellationToken); // throws only a stop's cancellation, which the job swallows
                await _configureTask.Vhc();
                return;

            case ServerState.Ready or ServerState.BadConfig when _sendStatusTask.IsCompleted:
                if (_configErrorTracker.IsPaused) return;
                _sendStatusTask = SendStatusToAccessManager(true, cancellationToken);
                await _sendStatusTask.Vhc();
                break;
        }
    }

    /// <summary>
    /// Starts the server: it configures itself, recovering at its first configuration the sessions it had before a
    /// restart, and sends its status to the access manager, and keeps doing so.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task that completes once the first attempt at the configuration has run; a failure of the recovery or of the
    /// configuration is logged, not thrown.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The server is disposed.</exception>
    /// <exception cref="Exception">The server has started already.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled. The server stays started, and its job's next run goes on
    /// from where the cancel left it: dispose the server to stop it.
    /// </exception>
    public async Task Start(CancellationToken cancellationToken)
    {
        using var scope = VhLogger.Instance.BeginScope("Server");
        if (_disposing) throw new ObjectDisposedException(nameof(VpnHoodServer));
        if (State != ServerState.NotStarted)
            throw new Exception("Server has already started!");

        // Report current OS Version
        VhLogger.Instance.LogInformation("Module: {Module}", GetType().Assembly.GetName().FullName);
        VhLogger.Instance.LogInformation("OS: {OS}", _systemInfoProvider.GetSystemInfo());
        VhLogger.Instance.LogInformation("VirtualNetworkV4: {VirtualIpV4}, VirtualNetworkV6: {VirtualIpV6}",
            SessionManager.VirtualIpNetworkV4, SessionManager.VirtualIpNetworkV6);
        VhLogger.Instance.LogInformation("MinLogLevel: {MinLogLevel}", VhLogger.MinLogLevel);
        VhLogger.Instance.LogInformation("DownloadsPath: {DownloadsPath}", ServerHost.DownloadPath);

        // Report TcpBuffers
        using (var tcpClient = new TcpClient()) {
            VhLogger.Instance.LogInformation(
                "DefaultTcpKernelSentBufferSize: {DefaultTcpKernelSentBufferSize}, DefaultTcpKernelReceiveBufferSize: {DefaultTcpKernelReceiveBufferSize}",
                tcpClient.SendBufferSize, tcpClient.ReceiveBufferSize);
        }

        // Report Anonymous info
        _ = SessionManager.Tracker?.TryTrack(new TrackEvent {
            EventName = TrackEventNames.SessionStart,
            Parameters = new Dictionary<string, object?> {
                { "access_manager", AccessManager.GetType().Name }
            }
        }, CancellationToken.None);

        // Configure
        State = ServerState.Waiting;

        // ReSharper disable once DisposeOnUsingVariable
        scope?.Dispose();
        _configureAndSendStatusJob.Start(); // before its own run, so a run that throws still leaves it running
        await _configureAndSendStatusJob.RunNow(cancellationToken).Vhc();

        // the job ends a canceled run quietly: the caller's cancel is the caller's to see
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task Configure(CancellationToken cancellationToken)
    {
        try {
            VhLogger.Instance.LogInformation("Configuring by the Access Manager...");
            State = ServerState.Configuring;

            // get server info
            VhLogger.Instance.LogDebug("Finding free EndPoints...");
            var freeUdpPortV4 = ServerUtils.GetFreeUdpPort(AddressFamily.InterNetwork, null);
            var freeUdpPortV6 = ServerUtils.GetFreeUdpPort(AddressFamily.InterNetworkV6, freeUdpPortV4);
            var freeQuicPortV4 = ServerUtils.GetFreeUdpPort(AddressFamily.InterNetwork, 443);
            var freeQuicPortV6 = ServerUtils.GetFreeUdpPort(AddressFamily.InterNetworkV6, 443);

            VhLogger.Instance.LogDebug("Finding public addresses...");
            var privateIpAddresses = await IPAddressUtil.GetPrimaryIpAddresses().Vhc();

            VhLogger.Instance.LogDebug("Finding public addresses..., PublicIpDiscovery: {PublicIpDiscovery}",
                _publicIpDiscovery);
            var publicIpAddresses = _publicIpDiscovery
                ? await IPAddressUtil.GetPublicIpAddresses(cancellationToken).Vhc()
                : [];

            var networkInterfaceNames = _osConfigurationService != null
                ? await _osConfigurationService.GetNetworkInterfaceNames(cancellationToken).Vhc()
                : null;

            var providerSystemInfo = _systemInfoProvider.GetSystemInfo();
            var serverInfo = new ServerInfo {
                EnvironmentVersion = Environment.Version,
                Version = ServerVersion,
                PrivateIpAddresses = [.. privateIpAddresses],
                PublicIpAddresses = [.. publicIpAddresses],
                Status = await GetStatus(cancellationToken).Vhc(),
                MachineName = Environment.MachineName,
                OsInfo = providerSystemInfo.OsInfo,
                OsVersion = Environment.OSVersion.ToString(),
                TotalMemory = providerSystemInfo.TotalMemory,
                LogicalCoreCount = providerSystemInfo.LogicalCoreCount,
                FreeUdpPortV4 = freeUdpPortV4,
                FreeUdpPortV6 = freeUdpPortV6,
                FreeQuicPortV4 = freeQuicPortV4,
                FreeQuicPortV6 = freeQuicPortV6,
                IsRestarted = _isRestarted,
                NetworkInterfaceNames = networkInterfaceNames?.ToArray()
            };

            // get configuration from access server, which reports the server's info too
            VhLogger.Instance.LogDebug("Sending config request to the Access Server...");
            var serverConfig = await ReadConfig(serverInfo, cancellationToken).Vhc();

            // a close that began meanwhile takes no new configuration
            ObjectDisposedException.ThrowIf(_disposing, this);
            VhLogger.IsAnonymousMode = serverConfig.LogAnonymizerValue;
            SessionManager.ServerSecret = serverConfig.ServerSecret ?? SessionManager.ServerSecret;
            _socketFactory.TcpKernelBufferSize = serverConfig.SessionOptions.TcpKernelBufferSize;
            _configureAndSendStatusJob.Interval = serverConfig.UpdateStatusIntervalValue < serverConfig.SessionOptions.SyncIntervalValue
                ? serverConfig.UpdateStatusIntervalValue // update status interval must be less than sync interval
                : serverConfig.SessionOptions.SyncIntervalValue;

            var allServerIps = serverInfo.PublicIpAddresses
                .Concat(serverInfo.PrivateIpAddresses)
                .Concat(serverConfig.TcpEndPoints?.Select(x => x.Address) ?? []);

            var ipFilter = ConfigIpFilter(_netFilter.IpFilter, ServerHost, serverConfig.NetFilterOptions,
                privateAddresses: allServerIps,
                isIpV6Supported: serverInfo.PublicIpAddresses.Any(x => x.IsV6),
                dnsServers: serverConfig.DnsServersValue,
                virtualIpNetworkV4: SessionManager.VirtualIpNetworkV4,
                virtualIpNetworkV6: SessionManager.VirtualIpNetworkV6,
                nonPublicNetworks: _nonPublicNetworks);

            // the sessions under way take it too, before the recovery below: a configuration tried again after an
            // interrupted one reaches the sessions that one recovered
            var netFilter = new NetFilter {
                IpFilter = ipFilter,
                DomainFilter = _netFilter.DomainFilter,
                IpMapper = _netFilter.IpMapper
            };

            SessionManager.Configure(new SessionPolicy(netFilter, serverConfig.NetFilterOptions,
                serverConfig.SessionOptions, serverConfig.TrackingOptions));

            WarnIfProbeResistanceIsOff();

            // The sessions it had before a restart, once, before the listeners take their requests: a session takes
            // the rest of its options at its making, and before the first configuration the filter blocked nothing,
            // the server's loopback and its private networks included
            await SessionManager.RecoverSessions(cancellationToken).Vhc();

            // the OS's settings, the listeners' addresses with them before the listeners start
            if (_osConfigurationService != null)
                await _osConfigurationService.Configure(serverConfig.OsOptions,
                    serverConfig.TcpEndPointsValue.Select(x => x.Address).ToArray(), cancellationToken).Vhc();

            // Reconfigure server host
            await _reverseProxyTrust.Configure(serverConfig.ReverseProxyProvidersValue,
                serverConfig.ReverseProxyIpRangesValue, cancellationToken).Vhc();
            _unauthenticatedConnections.MaxCount = serverConfig.SessionOptions.MaxUnauthenticatedConnectionCountValue;
            _endPointStatusesSent = false;
            var endPointStatuses = await ServerHost.Configure(new ServerHostConfiguration {
                DnsServers = serverConfig.DnsServersValue,
                TcpEndPoints = serverConfig.TcpEndPointsValue,
                UdpEndPoints = serverConfig.UdpEndPointsValue,
                QuicEndPoints = serverConfig.QuicEndPointsValue,
                Certificates =
                    serverConfig.Certificates.Select(x => X509CertificateLoader.LoadPkcs12(x.RawData, null)).ToArray(),
                UdpChannelBufferSize = serverConfig.SessionOptions.UdpChannelBufferSizeValue,
                SpeedTestKey = serverConfig.SpeedTestKey
            }, cancellationToken).Vhc();

            //empty array means no error, null means not reported
            _endPointStatuses = endPointStatuses;

            // Reconfigure dns challenge
            _http01ChallengeService.Stop();
            if (serverConfig.EnableHttp01ChallengeValue)
                _http01ChallengeService.Start(serverConfig.TcpEndPointsValue);

            // set config status
            _lastConfigCode = serverConfig.ConfigCode;

            // make sure at least one tcp end point is working
            // We treat server as ready, because the configuration will not be change by retrying
            // so don't throw and let 
            if (!HasWorkingEndPointsStatus(_endPointStatuses)) 
                throw new NoWorkingEndPointException("No working tcp end point is available after configuration.");

            // set status after successful configuration
            _lastConfigException = null;
            State = ServerState.Ready;
            VhLogger.Instance.LogInformation("Server is ready!");
            await SendStatusToAccessManager(false, cancellationToken).Vhc();
        }
        catch (NoWorkingEndPointException ex) {
            State = ServerState.BadConfig;
            _lastConfigException = ex;
            SessionManager.Tracker?.TryTrackError(ex, "Bad Configuration!", "Configure", CancellationToken.None);
            VhLogger.Instance.LogError(ex, "Bad Configuration.");
            await _configErrorTracker.RecordError(ex, cancellationToken).Vhc();
            await SendStatusToAccessManager(false, cancellationToken).Vhc();
        }
        // a stop's cancellation is not a configuration error: it passes, and the job swallows it. One the server's
        // close made reports the close, as a configuration the close interrupts after its read does. Back to waiting,
        // so the job's next run configures again: a canceled start left it Configuring, which no run took up. One
        // that came once the server was ready, as during the status it sends then, leaves it ready
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            ObjectDisposedException.ThrowIf(_disposing, this);
            if (State == ServerState.Configuring)
                State = ServerState.Waiting;

            throw;
        }
        // nor is a refusal once the server's close has begun, which would keep the next start from configuring
        catch (ObjectDisposedException) when (_disposing) {
            throw;
        }
        catch (Exception ex) {
            State = ServerState.Waiting;
            _lastConfigException = ex;
            SessionManager.Tracker?.TryTrackError(ex, "Could not configure server!", "Configure", CancellationToken.None);
            await _configErrorTracker.RecordError(ex, cancellationToken).Vhc();
            VhLogger.Instance.LogError(ex,
                "Could not configure server! Retrying after {TotalSeconds} seconds.",
                _configureAndSendStatusJob.Interval.TotalSeconds);

            await SendStatusToAccessManager(false, cancellationToken).Vhc();
        }
    }

    // Compatibility (2026-11): a minimum below the proof's protocol takes older apps' requests with no proof; drop
    // when protocol 14 and older end in April 2027, as the server's own minimum is then the proof's protocol
    private void WarnIfProbeResistanceIsOff()
    {
        if (ServerHost.MinClientProtocolVersion >= RequestProof.ProtocolVersion)
            return;

        VhLogger.Instance.LogWarning(
            "Advanced probe resistance is off: {Setting} is {MinClientProtocolVersion}. Set it to {ProofVersion} once " +
            "your users' apps are updated. Protocol 14 and older are supported until April 2027, so update all apps " +
            "and servers by then.",
            nameof(SessionOptions.MinClientProtocolVersion), ServerHost.MinClientProtocolVersion, RequestProof.ProtocolVersion);
    }

    private static StaticIpFilter ConfigIpFilter(IIpFilter? ipFilter, ServerHost serverHost, NetFilterOptions netFilterOptions,
        IEnumerable<IPAddress> privateAddresses, bool isIpV6Supported, IEnumerable<IPAddress> dnsServers,
        IpNetwork virtualIpNetworkV4, IpNetwork virtualIpNetworkV6, IReadOnlyList<IpNetwork> nonPublicNetworks)
    {
        var dnsServerIpRanges = dnsServers.Select(x => new IpRange(x)).ToOrderedList();

        // assign to workers
        serverHost.NetFilterIncludeIpRanges = netFilterOptions
            .GetFinalIncludeIpRanges()
            .Union(dnsServerIpRanges)
            .ToArray();

        serverHost.NetFilterVpnAdapterIncludeIpRanges = netFilterOptions
            .GetFinalVpnAdapterIncludeIpRanges()
            .Union(dnsServerIpRanges)
            .ToArray();

        serverHost.IsIpV6Supported = isIpV6Supported && !netFilterOptions.BlockIpV6Value;

        var blockedIpRanges = netFilterOptions.GetBlockedIpRanges().Exclude(dnsServerIpRanges);

        // exclude virtual ip if network isolation is enabled
        if (netFilterOptions.NetworkIsolationValue) {
            blockedIpRanges = blockedIpRanges
                .Union(virtualIpNetworkV4.ToIpRange())
                .Union(virtualIpNetworkV6.ToIpRange());
        }

        // The server's own addresses and every network that is not public, not the local networks alone: TCP and
        // UDP forwarding open their sockets from the server's own process, which reaches what listens on its
        // loopback alone and its provider's services, such as a cloud's instance metadata.
        if (!netFilterOptions.IncludeLocalNetworkValue)
            blockedIpRanges = blockedIpRanges
                .Union(privateAddresses.Select(x => new IpRange(x)))
                .Union(nonPublicNetworks.ToIpRanges());

        // log blocked ranges
        VhLogger.Instance.LogDebug("BlockedIpRanges: {BlockedIpRanges}",
            string.Join(",", blockedIpRanges));

        return new StaticIpFilter(ipFilter) {
            BlockedRanges = blockedIpRanges,
            BlockedTcpPorts = netFilterOptions.BlockTcpPortsValue,
            BlockedUdpPorts = netFilterOptions.BlockUdpPortsValue
        };
    }

    private async Task<ServerConfig> ReadConfig(ServerInfo serverInfo, CancellationToken cancellationToken)
    {
        // The reports anonymous where the mode in force or the one this configuration brings says so, a local override's
        // first: the latter is set only once the configuration is taken, so turning the anonymizer on logged the server's
        // addresses and endpoints once more
        var serverConfig = await ReadConfigOrReportInfo(serverInfo, cancellationToken).Vhc();
        serverConfig.ApplyDefaults();
        var isReportAnonymous = VhLogger.IsAnonymousMode ||
                                (_config?.LogAnonymizer ?? serverConfig.LogAnonymizerValue);
        VhLogger.Instance.LogInformation("ServerInfo: {ServerInfo}", GetServerInfoReport(serverInfo, isReportAnonymous));
        VhLogger.Instance.LogInformation("RemoteConfig: {RemoteConfig}",
            GetServerConfigReport(serverConfig, isReportAnonymous));

        if (_config != null) {
            _config.ConfigCode = serverConfig.ConfigCode;
            serverConfig.Merge(_config);
            VhLogger.Instance.LogWarning("Remote configuration has been overwritten by the local settings.");
            VhLogger.Instance.LogInformation("RemoteConfig: {RemoteConfig}",
                GetServerConfigReport(serverConfig, isReportAnonymous));
        }

        // refused rather than applied: every session would connect, then find no way for its TCP
        if (serverConfig.SessionOptions is { AllowTcpPacketValue: false, AllowTcpForwardingValue: false })
            throw new NotSupportedException(
                $"The configuration turns off both {nameof(SessionOptions.AllowTcpPacket)} and " +
                $"{nameof(SessionOptions.AllowTcpForwarding)}, which leaves TCP no way through.");

        // nor TCP as packets alone on a server with no VPN adapter: only the adapter takes a TCP packet out
        if (serverConfig.SessionOptions is { AllowTcpForwardingValue: false } && !SessionManager.HasVpnAdapter)
            throw new NotSupportedException(
                $"The configuration turns off {nameof(SessionOptions.AllowTcpForwarding)} on a server with no VPN " +
                "adapter, which leaves TCP no way through.");

        // override defaults
        return serverConfig;
    }

    // the read, with the server's info reported where it fails, by the mode in force, as the configuration's own mode
    // never came
    private async Task<ServerConfig> ReadConfigOrReportInfo(ServerInfo serverInfo, CancellationToken cancellationToken)
    {
        try {
            return await ReadConfigImpl(serverInfo, cancellationToken).Vhc();
        }
        catch {
            VhLogger.Instance.LogInformation("ServerInfo: {ServerInfo}",
                GetServerInfoReport(serverInfo, VhLogger.IsAnonymousMode));
            throw;
        }
    }

    private static string GetServerInfoReport(ServerInfo serverInfo, bool isAnonymous)
    {
        var json = JsonSerializer.Serialize(serverInfo, new JsonSerializerOptions { WriteIndented = true });
        return isAnonymous
            ? JsonUtils.RedactValue(json, [
                nameof(ServerInfo.PrivateIpAddresses),
                nameof(ServerInfo.PublicIpAddresses)
            ])
            : json;
    }

    internal static string GetServerConfigReport(ServerConfig serverConfig, bool isAnonymous)
    {
        var json = JsonSerializer.Serialize(serverConfig, new JsonSerializerOptions { WriteIndented = true });
        return isAnonymous
            ? JsonUtils.RedactValue(json, [
                nameof(ServerConfig.ServerSecret),
                nameof(ServerConfig.SpeedTestKey),
                nameof(CertificateData.RawData),
                nameof(ServerConfig.TcpEndPoints),
                nameof(ServerConfig.UdpEndPoints),
                nameof(ServerConfig.QuicEndPoints)
            ])
            : JsonUtils.RedactValue(json, [
                nameof(ServerConfig.ServerSecret), // a secret in either mode: a shared log would give it away
                nameof(ServerConfig.SpeedTestKey),
                nameof(CertificateData.RawData) // it will ruin the report and useless to see
            ]);
    }

    private async Task<ServerConfig> ReadConfigImpl(ServerInfo serverInfo, CancellationToken cancellationToken)
    {
        try {
            var serverConfig = await AccessManager.Server_Configure(serverInfo, cancellationToken).Vhc();
            _isRestarted = false; // is restarted should send once
            // replaced whole: a cut write would leave no last config for maintenance
            try {
                await FileUtils.WriteAllTextAtomicAsync(_lastConfigFilePath, JsonSerializer.Serialize(serverConfig),
                    cancellationToken).Vhc();
            }
            catch (OperationCanceledException) {
                throw;
            }
            catch {
                /* Ignore */
            }

            return serverConfig;
        }
        catch (MaintenanceException) {
            // the last config, to report Maintenance mode; a stop's cancellation passes through the read, as the
            // maintenance error rethrown would record a strike
            var lastConfig = await JsonUtils.TryDeserializeFileAsync<ServerConfig>(_lastConfigFilePath,
                cancellationToken).Vhc();
            if (lastConfig == null)
                throw;

            VhLogger.Instance.LogWarning("Last configuration has been loaded to report Maintenance mode.");
            return lastConfig;
        }
    }

    // return true if at least on tcp endpoint is working
    private static bool HasWorkingEndPointsStatus(IReadOnlyList<ServerHostEndPointStatus> endPointStatuses)
    {
        return endPointStatuses.Any(x => x is { Protocol: ChannelProtocol.Tcp, Error: null });
    }

    internal async Task<ServerStatus> GetStatus(CancellationToken cancellationToken)
    {
        var swapMemoryInfo = _osConfigurationService != null
            ? await _osConfigurationService.GetSwapMemoryInfo(cancellationToken).Vhc()
            : null;
        var osStatus = _osConfigurationService != null
            ? await _osConfigurationService.GetOsStatus(cancellationToken).Vhc()
            : null;
        var systemInfo = _systemInfoProvider.GetSystemInfo();
        using var process = Process.GetCurrentProcess();
        var serverStatus = new ServerStatus {
            SessionCount = SessionManager.Sessions.Count(x => !x.Value.IsDisposed),
            TcpConnectionCount = SessionManager.Sessions.Values.Sum(x => x.TcpChannelCount),
            UdpConnectionCount = SessionManager.Sessions.Values.Sum(x => x.UdpConnectionCount),
            ThreadCount = process.Threads.Count,
            AvailableMemory = systemInfo.AvailableMemory,
            TotalSwapMemory = swapMemoryInfo?.TotalSize,
            AvailableSwapMemory = swapMemoryInfo != null ? swapMemoryInfo.TotalSize - swapMemoryInfo.TotalUsed : null,
            TcpCongestionControl = osStatus?.TcpCongestionControl,
            OsStatus = osStatus,
            CpuUsage = systemInfo.CpuUsage,
            UsedMemory = process.WorkingSet64,
            TunnelSpeed = new Traffic {
                Sent = SessionManager.Sessions.Sum(x => x.Value.TrafficMeter.Speed.Sent),
                Received = SessionManager.Sessions.Sum(x => x.Value.TrafficMeter.Speed.Received)
            },
            ConfigCode = _lastConfigCode,
            ConfigError = _lastConfigException?.ToApiError().ToJson(),
            EndPointStatuses = _endPointStatusesSent ? null : _endPointStatuses
        };
        return serverStatus;
    }

    private async Task SendStatusToAccessManager(bool allowConfigure, CancellationToken cancellationToken)
    {
        try {
            var status = await GetStatus(cancellationToken).Vhc();
            VhLogger.Instance.LogDebug("Sending status to Access... ConfigCode: {ConfigCode}", status.ConfigCode);
            var res = await SessionManager.SendStatus(status, cancellationToken).Vhc();

            // reconfigure, but not while shutting down, which lets an upload under way finish. The reporter's send
            // lock is released by now: Configure sends a status of its own
            if (allowConfigure && !_disposing && res.ConfigCode != _lastConfigCode) {
                VhLogger.Instance.LogInformation("Reconfiguration was requested.");
                await Configure(cancellationToken).Vhc();
            }

            // reset last config error if the status is sent successfully and there is no config error
            // if not, then any send status error will remain till next restart
            if (status.ConfigError is null)
                _configErrorTracker.RecordSuccess();

            // mark end point statuses as sent so they won't be re-sent until next reconfigure
            if (status.EndPointStatuses != null)
                _endPointStatusesSent = true;
        }
        // a stop's cancellation is not a configuration error: it passes, and the job swallows it
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        // nor is a refusal once the server's close has begun, as of a reconfiguration this upload started
        catch (ObjectDisposedException) when (_disposing) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not send the server status.");
            await _configErrorTracker.RecordError(ex, cancellationToken).Vhc();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The quick close: it waits for no peer, so the sessions' usage since their last sync is lost, and the host's close
    /// goes on alone. It tries at once to take off the addresses the server added to the machine, logging a failure,
    /// and one being added meanwhile is taken off once added; the access manager is disposed too.
    /// </remarks>
    // It may come while the graceful close runs, so it takes none of its locks, and each part guards its own close; the
    // job's cancels the status upload and configuration that close may wait for. The graceful close ends with it, for
    // what is local
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // a graceful close that came first has logged the start
        using var scope = VhLogger.Instance.BeginScope("Server");
        if (!Interlocked.Exchange(ref _disposing, true))
            VhLogger.Instance.LogInformation("Server is shutting down at once...");

        _configureAndSendStatusJob.Dispose();
        _ = ServerHost.TryDisposeAsync(LogLevel.Warning);
        SessionManager.Dispose();
        _http01ChallengeService.Dispose();
        _reverseProxyTrust.Dispose();
        _osConfigurationService?.Dispose();
        if (_autoDisposeAccessManager)
            AccessManager.Dispose();

        State = ServerState.Disposed;
        VhLogger.Instance.LogInformation("Bye Bye!");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The graceful close: it starts the host's close, gives a status upload under way up to 7 seconds, waits for the
    /// configuration and the upload under way to end, and for the host's close, whose own limit lets it go on alone,
    /// tries a last sync of the sessions' usage, logging a failure and going on, then releases the rest as
    /// <see cref="Dispose"/> does. A second call waits for the first one's end.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        // a second close waits for the first one's end. No early return after it: after a quick close, the steps below
        // only wait for what is already ending
        using var lockResult = await _disposeLock.LockAsync(CancellationToken.None).Vhc();

        // its log scope ends before the quick close, which opens its own
        using (VhLogger.Instance.BeginScope("Server")) {
            // only the first close logs its start
            if (!Interlocked.Exchange(ref _disposing, true))
                VhLogger.Instance.LogInformation("Server is shutting down...");

            // the host's close starts beside a status upload under way, which does not touch it, and a configuration
            // under way, which it lets end first. Its connections' closes may wait for their QUIC peers, so past its
            // limit the close goes on: the last sync and the IP removal fit a service stop's 30 s
            var serverHostDisposeTask =
                ServerHost.TryDisposeAsync(_serverHostDisposeTimeout, LogLevel.Warning).AsTask();

            // a status upload under way may finish, within the last sync's 7 s: cancelled, its usage would be dropped
            await Task.WhenAny(_sendStatusTask, Task.Delay(TimeSpan.FromSeconds(7))).Vhc();

            // dispose update job
            _configureAndSendStatusJob.Dispose();

            // wait for configuration
            await VhInvoker.TryInvokeAsync("finish the configuration under way", LogLevel.Debug,
                () => _configureTask).Vhc();
            await VhInvoker.TryInvokeAsync("finish the status upload under way", LogLevel.Debug,
                () => _sendStatusTask).Vhc();

            // before disposing session manager to prevent recovering sessions
            await serverHostDisposeTask.Vhc();
            await SessionManager.DisposeAsync().Vhc();

            // the machine's addresses here, awaited, where the quick close below would block on their commands; it finds
            // none left then
            if (_osConfigurationService != null)
                await _osConfigurationService.RemoveListenerIpAddresses().Vhc();
        }

        // the rest is local, as in the quick close
        Dispose();
    }
}