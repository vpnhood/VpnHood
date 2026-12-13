using Ga4.Trackers;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Proxies.Management;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Core.Proxies.Management.Sqlite;
using VpnHood.Net.Quic.MsQuic;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers;
using VpnHood.Core.Server.OsConfiguration;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Forwarding;
using VpnHood.Core.Tunneling.Sockets;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Test.AccessManagers;
using VpnHood.Test.Device;
using VpnHood.Test.Providers;
using VpnHood.Core.Common.Configuration;

namespace VpnHood.Test;

public class TestHelper : IDisposable
{
    // all test temp lives under %TEMP%\vh: one folder to clean
    public static string AssemblyWorkingPath = Path.Combine(Path.GetTempPath(), "vh", "VpnHood.Test");

    // The tests' servers stand in for public hosts at addresses that are not public, which a server blocks by
    // default: the benchmarking network and the documentation prefix.
    public static IReadOnlyList<IpNetwork> ServerNonPublicNetworks { get; } = IpNetwork.NonPublicNetworks
        .ToIpRanges()
        .Exclude(IpNetwork.Parse("198.18.0.0/15").ToIpRange())
        .Exclude(IpNetwork.Parse("2001:db8::/32").ToIpRange())
        .ToIpNetworks()
        .ToArray();

    public class TestAppUiContext : IUiContext
    {
        public Task<bool> IsActive() => Task.FromResult(true);
        public Task<bool> IsDestroyed() => Task.FromResult(false);
    }

    public TestIps TestIps { get; } = new();
    public string WorkingPath { get; } = Path.Combine(AssemblyWorkingPath, Guid.CreateVersion7().ToString());
    public TestWebServer WebServer { get; }
    public NetFilter ClientNetFilter { get; }
    public NetFilter ServerNetFilter { get; }

    // the test's own: a helper lives as long as its test, so every wait it makes ends with the test
    public CancellationToken TestCt { get; }
    private bool? _isIpV6Supported;
    private int _accessTokenIndex;

    // the sink is the process's, once; the level and the redaction are set again for each test
    static TestHelper()
    {
        VhLogger.AddProvider(new ConsoleLoggerProvider());
    }

    public TestHelper(CancellationToken testCt)
    {
        TestCt = testCt;
        TransportDefaults.TcpGracefulTimeout = TimeSpan.FromSeconds(10);
        VhLogger.MinLogLevel = LogLevel.Debug;
        VhLogger.IsAnonymousMode = false;
        WebServer = TestWebServer.Create(TestIps);
        ClientNetFilter = new NetFilter {
            IpFilter = new StaticIpFilter(null) {
                BlockedRanges = new[] { WebServer.MockEps.HttpV4EndPointBlockedClient.Address }.ToOrderedIpRanges()
            },
            IpMapper = new TestIpMapper(TestIps)
        };
        ServerNetFilter = new NetFilter {
            IpFilter = new StaticIpFilter(null) {
                BlockedRanges = new[] { WebServer.MockEps.HttpV4EndPointBlockedServer.Address }.ToOrderedIpRanges()
            },
            IpMapper = new TestIpMapper(TestIps)
        };

        FastDateTime.Precision = TimeSpan.FromMilliseconds(1);
        TransportDefaults.MaxSpeedBurst = 16 * 1024; // a throttled test's few hundred KB then run at its limit
        JobOptions.DefaultInterval = TimeSpan.FromMilliseconds(1000);
        JobRunner.SlowInstance.Interval = TimeSpan.FromMilliseconds(200);
        JobRunner.FastInstance.Interval = TimeSpan.FromMilliseconds(200);
    }

    public async Task<bool> IsIpV6Supported()
    {
        _isIpV6Supported ??= await IPAddressUtil.IsIpv6Supported(TestCt);
        return _isIpV6Supported.Value;
    }

    public async Task<Token> CreateAccessToken(FileAccessManager fileAccessManager,
        int maxClientCount = 1, int maxTrafficByteCount = 0, DateTime? expirationTime = null, Traffic? maxSpeedMbps = null)
    {
        var accessToken = await fileAccessManager.AccessTokenService.Create(TestCt,
            tokenName: $"Test Server {++_accessTokenIndex}",
            maxClientCount: maxClientCount,
            maxTrafficByteCount: maxTrafficByteCount,
            expirationTime: expirationTime,
            maxSpeedMbps: maxSpeedMbps
        );

        return fileAccessManager.GetToken(accessToken);
    }

    private static FileAccessManager GetFileAccessManagerFromServer(VpnHoodServer server)
    {
        var accessManager = server.AccessManager;
        return accessManager switch {
            FileAccessManager fileAccessManager => fileAccessManager,
            TestHttpAccessManager {
                HttpAccessManagerServer.BaseAccessManager: FileAccessManager fileAccessManager
            } => fileAccessManager,
            _ => throw new InvalidOperationException("Could not get FileAccessManager from the server.")
        };
    }

    public Task<Token> CreateAccessToken(VpnHoodServer server,
        int maxClientCount = 1, int maxTrafficByteCount = 0, DateTime? expirationTime = null,
        Traffic? maxSpeedMbps = null)
    {
        var fileAccessManager = GetFileAccessManagerFromServer(server);
        return CreateAccessToken(fileAccessManager, maxClientCount, maxTrafficByteCount, expirationTime, maxSpeedMbps);
    }

    public string CreateAccessManagerWorkingDir()
    {
        return Path.Combine(WorkingPath, $"AccessManager_{Guid.NewGuid()}");
    }

    // One self-signed certificate for every fresh access manager of the test process, each loading its own copy and
    // making a secret of its own: the process's TLS credential cache, which .NET shrinks as certificates pile up, keeps
    // one entry for them. A test of certificates gives its own storage or its own password
    private static readonly Lazy<byte[]> SharedDefaultCertificate = new(() => {
        using var certificate = CertificateUtil.CreateSelfSigned();
        return certificate.Export(X509ContentType.Pfx, string.Empty);
    });

    public async Task<TestAccessManager> CreateAccessManager(
        FileAccessManagerOptions? options = null,
        string? storagePath = null,
        string? serverLocation = null)
    {
        options ??= CreateFileAccessManagerOptions();
        if (storagePath == null) {
            storagePath = CreateAccessManagerWorkingDir();
            if (options.SslCertificatesPassword == null) {
                var certificatesPath = Path.Combine(storagePath, "certificates");
                Directory.CreateDirectory(certificatesPath);
                await File.WriteAllBytesAsync(Path.Combine(certificatesPath, "default.pfx"),
                    SharedDefaultCertificate.Value, TestCt);
            }
        }

        if (!string.IsNullOrEmpty(serverLocation)) {
            Directory.CreateDirectory(storagePath);
            await File.WriteAllTextAsync(Path.Combine(storagePath, "server_location"), serverLocation, TestCt);
        }

        return await TestAccessManager.Create(storagePath, options, TestCt);
    }

    public FileAccessManagerOptions CreateFileAccessManagerOptions()
    {
        var options = new FileAccessManagerOptions {
            IsUnitTest = true,
            PublicEndPoints = null, // use TcpEndPoints
            TcpEndPoints = [TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback)],
            QuicEndPoints = [TestWebServerLocalEps.AllocateFreeUdpEndPoint(IPAddress.Loopback)],
            UdpEndPoints = [new IPEndPoint(IPAddress.Loopback, 0)],
            ReverseProxyProviders = [], // no fetch of the providers' lists from the internet
            TrackingOptions = new TrackingOptions {
                TrackClientIp = true,
                TrackDestinationIp = true,
                TrackDestinationPort = true,
                TrackLocalPort = true
            },
            NetFilterOptions = new NetFilterOptions {
                IncludeLocalNetwork = false
            },
            // the test-unique NS echo IP, never a public resolver: the WinDivert capture filter is
            // built from the adapter include ranges, and tunneling a public DNS ip would steal the
            // machine's and parallel tests' DNS traffic into this test's session
            DnsServers = [TestIps.RemoteNsTestIp],
            SessionOptions = {
                SyncCacheSize = 50
            },
            LogAnonymizer = false,
            UseExternalLocationService = false
        };
        return options;
    }

    public Task<VpnHoodServer> CreateServer(
        IAccessManager? accessManager = null,
        bool autoStart = true,
        TimeSpan? configureInterval = null,
        bool useHttpAccessManager = true,
        IOsConfigurationProvider? osConfigurationProvider = null,
        ISocketFactory? socketFactory = null,
        IVpnAdapter? vpnAdapter = null,
        NatMappingWatcher? natMappingWatcher = null,
        string? downloadsPath = null)
    {
        return CreateServer(accessManager, null,
            autoStart: autoStart,
            configureInterval: configureInterval,
            useHttpAccessManager: useHttpAccessManager,
            osConfigurationProvider: osConfigurationProvider,
            vpnAdapter: vpnAdapter,
            socketFactory: socketFactory,
            natMappingWatcher: natMappingWatcher,
            downloadsPath: downloadsPath);
    }

    public Task<VpnHoodServer> CreateServer(
        FileAccessManagerOptions? options,
        bool autoStart = true,
        TimeSpan? configureInterval = null,
        bool useHttpAccessManager = true,
        IVpnAdapter? vpnAdapter = null,
        ISocketFactory? socketFactory = null)
    {
        return CreateServer(
            accessManager: null,
            fileAccessManagerOptions: options,
            autoStart: autoStart,
            configureInterval: configureInterval,
            useHttpAccessManager: useHttpAccessManager,
            vpnAdapter: vpnAdapter,
            socketFactory: socketFactory);
    }

    private async Task<VpnHoodServer> CreateServer(IAccessManager? accessManager,
        FileAccessManagerOptions? fileAccessManagerOptions,
        bool autoStart = true, TimeSpan? configureInterval = null, bool useHttpAccessManager = true,
        IOsConfigurationProvider? osConfigurationProvider = null,
        IVpnAdapter? vpnAdapter = null,
        ISocketFactory? socketFactory = null,
        NatMappingWatcher? natMappingWatcher = null,
        string? downloadsPath = null)
    {
        if (accessManager != null && fileAccessManagerOptions != null)
            throw new InvalidOperationException(
                $"Could not set both {nameof(accessManager)} and {nameof(fileAccessManagerOptions)}.");

        var autoDisposeAccessManager = false;
        if (accessManager == null) {
            accessManager = await CreateAccessManager(fileAccessManagerOptions);
            autoDisposeAccessManager = true;
        }

        // use HttpAccessManager 
        if (useHttpAccessManager && accessManager is not TestHttpAccessManager) {
            accessManager =
                TestHttpAccessManager.Create(accessManager, autoDisposeBaseAccessManager: autoDisposeAccessManager);
            autoDisposeAccessManager = true; //Delegate dispose control to TestHttpAccessManager
        }

        // ser server options
        var serverOptions = new ServerOptions {
            SocketFactory = socketFactory ?? new TestSocketFactory(),
            QuicServer = MsQuicServer.IsSupported ? new MsQuicServer() : null,
            ConfigureInterval = configureInterval ?? new ServerOptions().ConfigureInterval,
            AutoDisposeAccessManager = autoDisposeAccessManager,
            StoragePath = WorkingPath,
            NetFilter = ServerNetFilter,
            NonPublicNetworks = ServerNonPublicNetworks,
            OsConfigurationProvider = osConfigurationProvider,
            IsPrivilegedProcess = true, // a test's provider changes nothing real
            VpnAdapter = vpnAdapter,
            NatMappingWatcher = natMappingWatcher,
            PublicIpDiscovery = false, //it slows down our tests
            Http01ChallengeThrottling = false, //avoid throttling concurrent challenge requests in tests
            DownloadsPath = downloadsPath
        };

        // Create server
        var server = new VpnHoodServer(accessManager, serverOptions);
        if (autoStart) {
            await server.Start(TestCt);
            Assert.AreEqual(ServerState.Ready, server.State);
        }

        return server;
    }

    public ISocketFactory CreateTestSocketFactory(IVpnAdapter? vpnAdapter = null)
    {
        return vpnAdapter != null
            ? new AdapterSocketFactory(new TestSocketFactory(), vpnAdapter)
            : new TestSocketFactory();
    }

    public TestVpnAdapterOptions CreateTestVpnAdapterOptions()
    {
        return new TestVpnAdapterOptions();
    }

    public TestVpnAdapter CreateTestVpnAdapter(TestVpnAdapterOptions? options = null)
    {
        options ??= CreateTestVpnAdapterOptions();
        return new TestVpnAdapter(options);
    }


    public TestDevice CreateDevice(TestVpnAdapterOptions? testVpnAdapterOptions = null)
    {
        testVpnAdapterOptions ??= CreateTestVpnAdapterOptions();
        return new TestDevice(this, _ => new TestVpnAdapter(testVpnAdapterOptions));
    }

    public TestDevice CreateNullDevice(ITracker? tracker = null)
    {
        return new TestDevice(this, _ => new TestNullVpnAdapter());
    }

    internal UdpForwarderPoolOptions CreateUdpForwarderPoolOptions(IPacketForwarderCallbacks callbacks)
    {
        var forwarderPool = new UdpForwarderPoolOptions {
            PacketForwarderCallbacks = callbacks,
            SocketFactory = new BindingSocketFactory(new TestSocketFactory()),
            UdpTimeout = TransportDefaults.UdpTimeout,
            MaxClientCount = 10,
            PacketQueueCapacity = TransportDefaults.PacketForwardingQueueCapacity,
            BufferSize = null,
            LogScope = null
        };

        return forwarderPool;
    }

    public TunnelOptions CreateTunnelOptions(IPacketChannel? udpChannel = null)
    {
        var tunnelOptions = new TunnelOptions {
            MaxPacketChannelCount = TransportDefaults.MaxPacketChannelCount,
            Mtu = TransportDefaults.MtuClient,
            UdpChannel = udpChannel
        };
        return tunnelOptions;
    }


    public ClientOptions CreateClientOptions(Token? token = null,
        ChannelProtocol channelProtocol = ChannelProtocol.Tcp,
        string? clientId = null,
        bool useTcpForwarding = true)
    {
        return new ClientOptions {
            AdapterName = "VpnHoodTester",
            SessionName = "UnitTestSession",
            ClientId = clientId ?? Guid.NewGuid().ToString(),
            AllowAnonymousTracker = true,
            AllowEndPointTracker = true,
            IncludeIpRangesByDevice = TestIps.AllRemoteTestIps.ToIpRanges().ToArray(),
            Transport = new ClientTransportOptions {
                TcpConnectTimeout = TimeSpan.FromSeconds(3),
                MaxPacketChannelCount = 1
            },
            ChannelProtocol = channelProtocol,
            UseTcpForwarding = useTcpForwarding,
            AccessKey = token?.ToAccessKey() ?? "" // set it later
        };
    }

    // mirrors VpnServiceHost.CreateProxyConnector so tests exercise the same wiring as production.
    // proxyOptions is a service-level concern, so it is passed beside ClientOptions, not inside it.
    private async Task<IProxyConnector?> CreateProxyConnector(ClientOptions clientOptions,
        ProxyOptions? proxyOptions)
    {
        proxyOptions ??= new ProxyOptions();
        return proxyOptions.Mode switch {
            ProxyMode.Simple when proxyOptions.ProxyEndPoint != null =>
                new SimpleProxyConnector(proxyOptions.ProxyEndPoint),
            ProxyMode.Managed => await ManagedProxyConnector.Create(
                proxyOptions: proxyOptions,
                store: new ProxyEndPointStore(Path.Combine(WorkingPath, "ClientCore", "proxies", "proxies.db")),
                socketFactory: new TestSocketFactory(),
                serverCheckTimeout: clientOptions.Transport.ServerQueryTimeout,
                cancellationToken: TestCt),
            _ => null
        };
    }

    public Task<VpnHoodClient> CreateClient(Token token,
        IVpnAdapter? vpnAdapter = null,
        string? clientId = null,
        bool autoConnect = true)
    {
        var clientOptions = CreateClientOptions(token, clientId: clientId);
        return CreateClient(clientOptions, vpnAdapter, autoConnect);
    }

    public async Task<VpnHoodClient> CreateClient(
        ClientOptions clientOptions,
        IVpnAdapter? vpnAdapter = null,
        bool autoConnect = true,
        ProxyOptions? proxyOptions = null,
        IClientSocketFactory? socketFactory = null,
        string? workingFolder = null,
        NetFilter? netFilter = null,
        IProxyConnector? proxyConnector = null)
    {
        vpnAdapter ??= new TestVpnAdapter(new TestVpnAdapterOptions());
        var client = new VpnHoodClient(vpnAdapter,
            socketFactory: socketFactory ?? new TestSocketFactory(),
            netFilter: netFilter ?? ClientNetFilter,
            proxyConnector: proxyConnector ?? await CreateProxyConnector(clientOptions, proxyOptions),
            new TestTracker { IsEnabled = clientOptions.AllowAnonymousTracker },
            workingFolder: workingFolder ?? Path.Combine(WorkingPath, $"Client_{Guid.NewGuid()}"),
            clientOptions);

        // test starting the client
        if (autoConnect)
            await client.Connect(TestCt);

        return client;
    }


    public string GetParentDirectory(string path, int level = 1)
    {
        for (var i = 0; i < level; i++)
            path = Path.GetDirectoryName(path) ?? throw new Exception("Invalid path");

        return path;
    }

    public virtual void Dispose()
    {
        WebServer.Dispose();
        try {
            if (Directory.Exists(WorkingPath))
                Directory.Delete(WorkingPath, true);
        }
        catch {
            // ignored
        }
    }

    public static void AssemblyCleanup()
    {
        try {
            if (Directory.Exists(AssemblyWorkingPath))
                Directory.Delete(AssemblyWorkingPath, true);
        }
        catch {
            // ignored
        }
    }
}