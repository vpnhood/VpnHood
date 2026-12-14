using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Common.Configuration;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Core.Server.OsConfiguration;
using VpnHood.Core.Server.Utils;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Core.Tunneling.Utils;
using VpnHood.Test.AccessManagers;
using VpnHood.Test.Device;
using VpnHood.Test.Extensions;
using VpnHood.Test.Providers;
// ReSharper disable ShortLivedHttpClient

// ReSharper disable DisposeOnUsingVariable

namespace VpnHood.Test.Tests.Servers;

[TestClass]
public class ServerTest : TestBase
{
    [TestMethod]
    public async Task Configure()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        Assert.IsNotNull(accessManager.LastServerInfo);
        Assert.IsGreaterThan(0, accessManager.LastServerInfo.FreeUdpPortV4);
        Assert.IsTrue(
            accessManager.LastServerInfo.PrivateIpAddresses.All(x => x.IsV4) ||
            accessManager.LastServerInfo?.FreeUdpPortV6 > 0);
    }

    [TestMethod]
    public async Task Configure_refuses_options_that_leave_tcp_no_way()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.SessionOptions.AllowTcpPacket = false;
        accessManager.ServerConfig.SessionOptions.AllowTcpForwarding = false;

        // autoStart: false, as the server never becomes ready
        await using var server = await TestHelper.CreateServer(accessManager, autoStart: false);
        await server.Start(TestCt);

        Assert.AreEqual(ServerState.Waiting, server.State);
        Assert.IsNotNull(accessManager.LastServerStatus?.ConfigError);
    }

    // With no VPN adapter, TCP as packets has no way out: a configuration that turned off TCP forwarding there passed,
    // and every session then found no way for its TCP
    [TestMethod]
    public async Task Configure_refuses_tcp_as_packets_alone_on_a_server_with_no_vpn_adapter()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.SessionOptions.AllowTcpForwarding = false;

        // no adapter, as a test server has none
        await using var server = await TestHelper.CreateServer(accessManager, autoStart: false);
        await server.Start(TestCt);

        Assert.AreEqual(ServerState.Waiting, server.State);
        Assert.IsNotNull(accessManager.LastServerStatus?.ConfigError);
    }

    // A cancel of the start during the server's first configuration left it Configuring, which no later run took up,
    // and the start returned as if it had gone well
    [TestMethod]
    public async Task A_start_canceled_during_its_configuration_leaves_the_server_to_configure_again()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ConfigureHold.IsHeld = true;
        await using var server = await TestHelper.CreateServer(accessManager, autoStart: false);
        using var startCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var start = server.Start(startCts.Token);
        await VhTestUtil.AssertEqualsWait(1, () => accessManager.ConfigureHold.HeldCount,
            "The configuration should be under way.", cancellationToken: TestCt);

        // the start's cancel ends the access manager's call under way
        startCts.Cancel();
        accessManager.ServerConfigureException = new OperationCanceledException(startCts.Token);
        accessManager.ConfigureHold.IsHeld = false;
        accessManager.ConfigureHold.Release();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start);
        Assert.AreEqual(ServerState.Waiting, server.State);

        // the next run configures it
        accessManager.ServerConfigureException = null;
        await server.ConfigureAndSendStatus(TestCt);
        await VhTestUtil.AssertEqualsWait(ServerState.Ready, () => server.State, cancellationToken: TestCt);
    }

    // A cancel that came once the server was ready, during the status it sends then, put it back to Waiting, so its
    // next run configured it again
    [TestMethod]
    public async Task A_start_canceled_once_the_server_is_ready_leaves_it_ready()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.StatusUpdateHold.IsHeld = true;
        await using var server = await TestHelper.CreateServer(accessManager, autoStart: false);
        using var startCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var start = server.Start(startCts.Token);
        await VhTestUtil.AssertEqualsWait(1, () => accessManager.StatusUpdateHold.HeldCount,
            "The status after the configuration should be under way.", cancellationToken: TestCt);
        Assert.AreEqual(ServerState.Ready, server.State);

        // the start's cancel ends the access manager's call under way
        startCts.Cancel();
        accessManager.StatusUpdateException = new OperationCanceledException(startCts.Token);
        accessManager.StatusUpdateHold.IsHeld = false;
        accessManager.StatusUpdateHold.Release();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start);
        Assert.AreEqual(ServerState.Ready, server.State);
    }

    // the anonymous report of the configuration hid the TCP and UDP endpoints, not the QUIC ones
    [TestMethod]
    public void The_anonymous_configuration_report_hides_every_endpoint()
    {
        var serverConfig = new ServerConfig {
            TcpEndPoints = [IPEndPoint.Parse("203.0.113.1:443")],
            UdpEndPoints = [IPEndPoint.Parse("203.0.113.2:443")],
            QuicEndPoints = [IPEndPoint.Parse("203.0.113.3:443")]
        };

        var report = VpnHoodServer.GetServerConfigReport(serverConfig, isAnonymous: true);
        Assert.IsFalse(report.Contains("203.0.113.", StringComparison.Ordinal), report);
    }

    // A session's reply went to the client by its runtime type, the access manager's own answer until the first usage
    // answer, and so did an error the server passed on: it carried what only the server needs, its data for the
    // session, the session's ID and key, the GA measurement. The client's part alone goes, as a plain reply would
    [TestMethod]
    public async Task An_access_managers_answer_goes_to_the_client_as_its_part_alone()
    {
        var responseEx = new SessionResponseEx {
            ErrorCode = SessionErrorCode.AccessExpired,
            ErrorMessage = "Access Expired.",
            ClientCountry = "CA",
            SessionId = 5,
            SessionKey = [1, 2, 3],
            ExtraData = "the server's own",
            GaMeasurementId = "G-TEST",
            ProtocolVersion = 15
        };
        var clientsPart = new SessionResponse {
            ErrorCode = SessionErrorCode.AccessExpired,
            ErrorMessage = "Access Expired.",
            ClientCountry = "CA"
        };

        Assert.AreEqual(await WriteResponse(clientsPart), await WriteResponse(responseEx));
    }

    // what the server's writer sends for a reply, its frame and all
    private async Task<string> WriteResponse(SessionResponse sessionResponse)
    {
        var stream = new MemoryStream();
        await using var connection = new TestStreamConnection(stream);
        await connection.WriteResponseAsync(sessionResponse, TestCt);
        return Convert.ToHexString(stream.ToArray());
    }

    // the server's secret was hidden in the anonymous report alone, so with LogAnonymizer off each configuration
    // logged it
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void The_configuration_report_hides_the_server_secret(bool isAnonymous)
    {
        var serverConfig = new ServerConfig { ServerSecret = VhUtils.GenerateKey() };

        var report = VpnHoodServer.GetServerConfigReport(serverConfig, isAnonymous);
        Assert.IsFalse(report.Contains(Convert.ToBase64String(serverConfig.ServerSecret), StringComparison.Ordinal),
            report);
    }

    // three of the session's timeouts read only the text form, so a number of seconds, as their siblings take, failed
    // the whole configuration's read
    [TestMethod]
    public void The_session_timeouts_read_a_number_of_seconds()
    {
        var sessionOptions = JsonSerializer.Deserialize<SessionOptions>(
                                 """{ "TcpConnectTimeout": 30, "ChannelIdleTimeout": 40, "NetScanTimeout": 50 }""") ??
                             throw new InvalidOperationException("No options were read.");

        Assert.AreEqual(TimeSpan.FromSeconds(30), sessionOptions.TcpConnectTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(40), sessionOptions.ChannelIdleTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(50), sessionOptions.NetScanTimeout);
    }

    // TimeSpan.Parse read a number in quotes as days, so "30" was 30 days, and from "50" every connection failed
    [TestMethod]
    public void A_session_time_in_quotes_reads_as_seconds_or_its_text_form()
    {
        var json = """
                   { "TcpConnectTimeout": "30", "ChannelIdleTimeout": "00:00:40", "Timeout": "1.5" }
                   """;

        var sessionOptions = JsonSerializer.Deserialize<SessionOptions>(json) ??
                             throw new InvalidOperationException("No options were read.");

        Assert.AreEqual(TimeSpan.FromSeconds(30), sessionOptions.TcpConnectTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(40), sessionOptions.ChannelIdleTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(1.5), sessionOptions.Timeout);
    }

    // a VPN adapter whose NAT translates no IPv4 threw InvalidProgramException, the runtime's type for invalid code
    [TestMethod]
    public async Task A_vpn_adapter_without_ipv4_nat_is_an_argument_error()
    {
        using var vpnAdapter = new TestNoNatVpnAdapter();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            TestHelper.CreateServer(TestHelper.CreateFileAccessManagerOptions(), autoStart: false,
                vpnAdapter: vpnAdapter));
    }

    [TestMethod]
    public async Task Add_IpAddress_ToSystem()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.AddListenerIpsToNetwork = "*";

        var osConfigurationProvider = new TestOsConfigurationProvider();
        await using var server =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);

        var interfaceNames = await osConfigurationProvider.GetInterfaceNames(TestCt);
        CollectionAssert.AreEqual(interfaceNames.ToArray(), accessManager.LastServerInfo?.NetworkInterfaceNames);
        Assert.HasCount(1, osConfigurationProvider.IpAddresses);
        Assert.AreEqual(osConfigurationProvider.IpAddresses.Single().Key,
            accessManager.ServerConfig.TcpEndPointsValue.First().Address);
        Assert.AreEqual(osConfigurationProvider.IpAddresses.Single().Value, interfaceNames.First());

        await server.DisposeAsync();
        Assert.IsEmpty(osConfigurationProvider.IpAddresses);
    }

    [TestMethod]
    public async Task A_listener_address_the_OS_refuses_is_reported_and_the_rest_still_changes()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.AddListenerIpsToNetwork = "*";
        var osConfigurationProvider = new TestOsConfigurationProvider {
            AddIpAddressException = new ExternalException("Operation not permitted")
        };
        await using var server =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);

        // the address is left and told to the access manager; the settings after it change
        var address = accessManager.ServerConfig.TcpEndPointsValue.Single().Address;
        Assert.IsEmpty(osConfigurationProvider.IpAddresses);
        Assert.AreEqual("bbr", osConfigurationProvider.TcpCongestionControl);
        var osStatus = accessManager.LastServerStatus?.OsStatus ??
                       throw new InvalidOperationException("No OS status was sent.");
        CollectionAssert.AreEqual(
            new[] { $"{nameof(OsOptions.AddListenerIpsToNetwork)}: {address}: Operation not permitted" },
            osStatus.Errors.ToArray());
    }

    [TestMethod]
    public async Task A_server_host_close_past_its_limit_leaves_the_rest_of_the_close_to_run()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.AddListenerIpsToNetwork = "*";
        var osConfigurationProvider = new TestOsConfigurationProvider();
        var quicServer = new QuicListenerCloseHoldingServer();
        var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            QuicServer = quicServer,
            OsConfigurationProvider = osConfigurationProvider,
            IsPrivilegedProcess = true,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false,
            ServerHostDisposeTimeout = TimeSpan.FromSeconds(1)
        });
        await server.Start(TestCt);
        Assert.HasCount(1, server.ServerHost.QuicEndPoints);
        Assert.HasCount(1, osConfigurationProvider.IpAddresses);

        // the QUIC listener's close never ends on its own
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(1, quicServer.HeldCloseCount);
        Assert.AreEqual(ServerState.Disposed, server.State);
        Assert.IsEmpty(osConfigurationProvider.IpAddresses);
        quicServer.ReleaseCloses();
    }

    [TestMethod]
    public async Task A_quick_close_ends_a_server_whose_graceful_close_is_held()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.AddListenerIpsToNetwork = "*";
        var osConfigurationProvider = new TestOsConfigurationProvider();
        var quicServer = new QuicListenerCloseHoldingServer();
        var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            QuicServer = quicServer,
            OsConfigurationProvider = osConfigurationProvider,
            IsPrivilegedProcess = true,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false,
            ServerHostDisposeTimeout = Timeout.InfiniteTimeSpan
        });
        await server.Start(TestCt);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));
        var session = server.SessionManager.GetSessionById(client.SessionId);
        Assert.IsNotNull(session);

        // the graceful close waits for the QUIC listener's close, which is held
        var gracefulClose = server.DisposeAsync().AsTask();
        await VhTestUtil.AssertEqualsWait(1, () => Volatile.Read(ref quicServer.HeldCloseCount),
            "The graceful close should wait for the QUIC listener's close.", cancellationToken: TestCt);

        await Task.Run(server.Dispose, TestCt).WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        Assert.AreEqual(ServerState.Disposed, server.State);
        Assert.IsTrue(session.IsDisposed);
        Assert.IsEmpty(osConfigurationProvider.IpAddresses);

        // released, the graceful close finds the rest closed
        quicServer.ReleaseCloses();
        await gracefulClose.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    [TestMethod]
    public async Task A_graceful_close_after_a_quick_close_waits_for_the_hosts_close()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var quicServer = new QuicListenerCloseHoldingServer();
        var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            QuicServer = quicServer,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false,
            ServerHostDisposeTimeout = Timeout.InfiniteTimeSpan
        });
        await server.Start(TestCt);

        // the quick close leaves the host's close running, held at the QUIC listener
        server.Dispose();
        await VhTestUtil.AssertEqualsWait(1, () => Volatile.Read(ref quicServer.HeldCloseCount),
            "The quick close should start the host's close.", cancellationToken: TestCt);

        var gracefulClose = server.DisposeAsync().AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestCt);
        Assert.IsFalse(gracefulClose.IsCompleted, "The graceful close should wait for the host's close.");

        quicServer.ReleaseCloses();
        await gracefulClose.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    [TestMethod]
    public async Task The_host_closes_beside_a_status_upload_under_way()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var quicServer = new QuicListenerCloseHoldingServer();
        var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            QuicServer = quicServer,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false,
            ServerHostDisposeTimeout = Timeout.InfiniteTimeSpan
        });
        await server.Start(TestCt);

        // a status upload under way, held at the access manager
        accessManager.StatusUpdateHold.IsHeld = true;
        var statusUpload = server.ConfigureAndSendStatus(TestCt).AsTask();
        await VhTestUtil.AssertEqualsWait(1, () => accessManager.StatusUpdateHold.HeldCount,
            "The status upload should be under way.", cancellationToken: TestCt);

        var close = server.DisposeAsync().AsTask();
        await VhTestUtil.AssertEqualsWait(1, () => Volatile.Read(ref quicServer.HeldCloseCount),
            "The host's close should start beside the upload.", timeout: 3000, cancellationToken: TestCt);

        accessManager.StatusUpdateHold.Release();
        quicServer.ReleaseCloses();
        await Task.WhenAll(statusUpload, close).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    [TestMethod]
    public async Task A_host_configuration_under_way_ends_before_the_hosts_close_and_none_starts_after()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var quicServer = new QuicListenerCloseHoldingServer();
        quicServer.ReleaseCloses();
        quicServer.ListenHold.IsHeld = true;
        await using var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            QuicServer = quicServer,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false
        });
        var configuration = new ServerHostConfiguration {
            TcpEndPoints = [IPEndPoint.Parse("127.0.0.1:0")],
            UdpEndPoints = [],
            QuicEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
            DnsServers = null,
            Certificates = [accessManager.DefaultCert],
            UdpChannelBufferSize = null,
            SpeedTestKey = null
        };

        // a configuration under way, held in its listen
        var configure = server.ServerHost.Configure(configuration, TestCt);
        await VhTestUtil.AssertEqualsWait(1, () => quicServer.ListenHold.HeldCount,
            "The configuration should be listening.", cancellationToken: TestCt);

        // the close lets it end, and closes the listener it added
        var close = server.ServerHost.DisposeAsync().AsTask();
        quicServer.ListenHold.Release();
        await Task.WhenAll(configure, close).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(1, Volatile.Read(ref quicServer.HeldCloseCount));

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => server.ServerHost.Configure(configuration, TestCt));
    }

    [TestMethod]
    public async Task A_configuration_the_close_interrupts_applies_nothing_and_records_no_error()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.AddListenerIpsToNetwork = "*";
        accessManager.ConfigureHold.IsHeld = true;
        var osConfigurationProvider = new TestOsConfigurationProvider();
        var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            OsConfigurationProvider = osConfigurationProvider,
            IsPrivilegedProcess = true,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false
        });

        // a configuration under way, held at the access manager, when the close begins
        var start = server.Start(TestCt);
        await VhTestUtil.AssertEqualsWait(1, () => accessManager.ConfigureHold.HeldCount,
            "The configuration should be under way.", cancellationToken: TestCt);
        var close = server.DisposeAsync().AsTask();

        // held and released at once, the adds are counted but not stopped
        osConfigurationProvider.AddHold.IsHeld = true;
        osConfigurationProvider.AddHold.Release();
        accessManager.ConfigureHold.Release();

        // it adds no IP, and records no strike, which would keep the next start from configuring
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => start);
        await close.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(0, osConfigurationProvider.AddHold.HeldCount);
        Assert.IsFalse(File.Exists(Path.Combine(TestHelper.WorkingPath, ConfigErrorTracker.StrikeFileName)));
    }

    [TestMethod]
    public async Task An_address_added_after_the_close_is_removed_at_once()
    {
        var osConfigurationProvider = new TestOsConfigurationProvider { AddHold = { IsHeld = true } };
        var listenerIpAddresses = new ListenerIpAddresses(osConfigurationProvider);

        // an add under way, held at the provider, when the close runs
        var add = listenerIpAddresses.Add(IPAddress.Parse("10.10.0.1"), "eth0", TestCt);
        await VhTestUtil.AssertEqualsWait(1, () => osConfigurationProvider.AddHold.HeldCount,
            "The add should be under way.", cancellationToken: TestCt);
        listenerIpAddresses.Dispose();
        osConfigurationProvider.AddHold.Release();

        await add.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        Assert.IsEmpty(osConfigurationProvider.IpAddresses);
    }

    [TestMethod]
    public async Task A_second_close_of_the_sessions_waits_for_the_first()
    {
        // traffic that stays unreported until the close, so its last sync has usage to send
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.SessionOptions.SyncCacheSize = 1_000_000_000;
        using var accessManager = await TestHelper.CreateAccessManager(options);
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));
        await TestHelper.Test_Https();

        // the first close's last sync, held at the access manager
        accessManager.UsageHold.IsHeld = true;
        var firstClose = server.SessionManager.DisposeAsync().AsTask();
        await VhTestUtil.AssertEqualsWait(1, () => accessManager.UsageHold.HeldCount,
            "The last sync should be under way.", cancellationToken: TestCt);

        var secondClose = server.SessionManager.DisposeAsync().AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestCt);
        Assert.IsFalse(secondClose.IsCompleted, "The second close should wait for the first.");

        accessManager.UsageHold.Release();
        await Task.WhenAll(firstClose, secondClose).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    [TestMethod]
    public async Task A_quick_close_of_the_sessions_ends_their_last_sync_at_once()
    {
        // traffic that stays unreported until the close, so its last sync has usage to send
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.SessionOptions.SyncCacheSize = 1_000_000_000;
        using var accessManager = await TestHelper.CreateAccessManager(options);
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));
        await TestHelper.Test_Https();

        // the graceful close's last sync, held at the access manager, which lets it wait for 7 s
        accessManager.UsageHold.IsHeld = true;
        var close = server.SessionManager.DisposeAsync().AsTask();
        await VhTestUtil.AssertEqualsWait(1, () => accessManager.UsageHold.HeldCount,
            "The last sync should be under way.", cancellationToken: TestCt);

        server.SessionManager.Dispose();
        await close.WaitAsync(TimeSpan.FromSeconds(2), TestCt);
        accessManager.UsageHold.Release();
    }


    [TestMethod]
    public async Task Auto_sync_sessions_by_interval()
    {
        // Create Server
        var serverOptions = TestHelper.CreateFileAccessManagerOptions();
        serverOptions.SessionOptions.SyncCacheSize = 10;
        serverOptions.SessionOptions.SyncInterval = TimeSpan.FromMilliseconds(200);
        serverOptions.UpdateStatusInterval = TimeSpan.FromMilliseconds(200);
        var accessManager = await TestHelper.CreateAccessManager(serverOptions);
        await using var server = await TestHelper.CreateServer(accessManager);

        // Create client
        var token = await TestHelper.CreateAccessToken(server);
        await using var client =
            await TestHelper.CreateClient(clientOptions: TestHelper.CreateClientOptions(token,
                channelProtocol: ChannelProtocol.Udp));

        // check usage when usage should be 0
        var sessionResponseEx = await accessManager.Session_Get(
            client.SessionId, client.RequiredSession.Config.HostTcpEndPoint!, null, TestCt);
        Assert.AreEqual(0, sessionResponseEx.AccessUsage!.CycleTraffic.Received);

        // lets do transfer
        await TestHelper.Test_Https();

        // check usage should still not be 0 after interval
        await VhTestUtil.AssertEqualsWait(true, async () => {
            sessionResponseEx = await accessManager.Session_Get(
                client.SessionId, client.RequiredSession.Config.HostTcpEndPoint!, null, TestCt);
            return sessionResponseEx.AccessUsage!.CycleTraffic.Received > 0;
        }, cancellationToken: TestCt);
    }

    [TestMethod]
    public async Task Reconfigure_Listeners()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.UpdateStatusInterval = TimeSpan.FromMilliseconds(300);
        await using var server = await TestHelper.CreateServer(accessManager);

        // change tcp end points
        var newTcpEndPoint = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback);
        VhLogger.Instance.LogDebug(GeneralEventId.Test,
            "Test: Changing access server TcpEndPoint. TcpEndPoint: {TcpEndPoint}", newTcpEndPoint);
        accessManager.ServerConfig.TcpEndPoints = [newTcpEndPoint];
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await VhTestUtil.AssertEqualsWait(accessManager.ServerConfig.ConfigCode,
            () => accessManager.LastServerStatus!.ConfigCode, cancellationToken: TestCt);
        Assert.AreNotEqual(
            VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback, accessManager.ServerConfig.TcpEndPoints[0].Port),
            accessManager.ServerConfig.TcpEndPoints[0]);

        // change udp end points
        var newUdpEndPoint = VhUtils.GetFreeUdpEndPoint(IPAddress.Loopback);
        VhLogger.Instance.LogDebug(GeneralEventId.Test,
            "Test: Changing access server UdpEndPoint. UdpEndPoint: {UdpEndPoint}", newUdpEndPoint);
        accessManager.ServerConfig.UdpEndPoints = [newUdpEndPoint];
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await VhTestUtil.AssertEqualsWait(accessManager.ServerConfig.ConfigCode,
            () => accessManager.LastServerStatus!.ConfigCode, cancellationToken: TestCt);

        Assert.AreNotEqual(
            VhUtils.GetFreeUdpEndPoint(IPAddress.Loopback, accessManager.ServerConfig.UdpEndPoints[0].Port),
            accessManager.ServerConfig.UdpEndPoints[0]);
    }

    [TestMethod]
    public async Task Reconfigure()
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        using var accessManager = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        var serverConfig = accessManager.ServerConfig;
        serverConfig.UpdateStatusInterval = TimeSpan.FromMilliseconds(500);
        serverConfig.TrackingOptions.TrackClientIp = true;
        serverConfig.TrackingOptions.TrackLocalPort = true;
        serverConfig.SessionOptions.TcpIdleTimeout = TimeSpan.FromSeconds(2070);
        serverConfig.SessionOptions.UdpTimeout = TimeSpan.FromSeconds(2071);
        serverConfig.SessionOptions.IcmpTimeout = TimeSpan.FromSeconds(2072);
        serverConfig.SessionOptions.Timeout = TimeSpan.FromSeconds(2073);
        serverConfig.SessionOptions.MaxPacketChannelCount = 2074;
        serverConfig.SessionOptions.SyncCacheSize = 2075;
        serverConfig.SessionOptions.StreamForwardingBufferSize = new TransferBufferSize(2076, 2077);
        serverConfig.SessionOptions.UdpForwardingBufferSize = new TransferBufferSize(4001, 4002);
        serverConfig.SessionOptions.UdpChannelBufferSize = new TransferBufferSize(5001, 5002);
        serverConfig.ServerSecret = VhUtils.GenerateKey();

        var dateTime = DateTime.Now;
        await using var server = await TestHelper.CreateServer(accessManager);
        Assert.IsTrue(accessManager.LastConfigureTime > dateTime);
        Assert.IsTrue(accessManager.LastServerInfo?.IsRestarted);

        dateTime = DateTime.Now;
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await VhTestUtil.AssertEqualsWait(accessManager.ServerConfig.ConfigCode,
            () => accessManager.LastServerStatus!.ConfigCode, cancellationToken: TestCt);

        CollectionAssert.AreEqual(serverConfig.ServerSecret, server.SessionManager.ServerSecret);
        Assert.IsTrue(accessManager.LastConfigureTime > dateTime);
        Assert.IsTrue(server.SessionManager.TrackingOptions.TrackClientIp);
        Assert.IsTrue(server.SessionManager.TrackingOptions.TrackLocalPort);
        Assert.AreEqual(serverConfig.TrackingOptions.TrackClientIp,
            server.SessionManager.TrackingOptions.TrackClientIp);
        Assert.AreEqual(serverConfig.TrackingOptions.TrackLocalPort,
            server.SessionManager.TrackingOptions.TrackLocalPort);
        Assert.AreEqual(serverConfig.SessionOptions.TcpIdleTimeout, server.SessionManager.SessionOptions.TcpIdleTimeout);
        Assert.AreEqual(serverConfig.SessionOptions.IcmpTimeout, server.SessionManager.SessionOptions.IcmpTimeout);
        Assert.AreEqual(serverConfig.SessionOptions.UdpTimeout, server.SessionManager.SessionOptions.UdpTimeout);
        Assert.AreEqual(serverConfig.SessionOptions.Timeout, server.SessionManager.SessionOptions.Timeout);
        Assert.AreEqual(serverConfig.SessionOptions.MaxPacketChannelCount,
            server.SessionManager.SessionOptions.MaxPacketChannelCount);
        Assert.AreEqual(serverConfig.SessionOptions.SyncCacheSize, server.SessionManager.SessionOptions.SyncCacheSize);
        Assert.AreEqual(serverConfig.SessionOptions.StreamForwardingBufferSize,
            server.SessionManager.SessionOptions.StreamForwardingBufferSize);
        Assert.AreEqual(serverConfig.SessionOptions.UdpForwardingBufferSize,
            server.SessionManager.SessionOptions.UdpForwardingBufferSize);
        Assert.AreEqual(serverConfig.SessionOptions.UdpChannelBufferSize,
            server.SessionManager.SessionOptions.UdpChannelBufferSize);
        Assert.IsFalse(accessManager.LastServerInfo?.IsRestarted);
    }

    [TestMethod]
    public async Task Close_session_by_client_disconnect()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // create client
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(token, vpnAdapter: new TestNullVpnAdapter());
        Assert.IsTrue(accessManager.SessionService.Sessions.TryGetValue(client.SessionId, out var session));
        await client.DisposeAsync();

        await client.WaitForState(ClientState.Disposed, TestCt);
        await VhTestUtil.AssertEqualsWait(false, () => session?.IsAlive, cancellationToken: TestCt);
    }

    [TestMethod]
    public async Task Restore_session_after_restarting_server()
    {
        // create server
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        using var accessManager1 = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server1 = await TestHelper.CreateServer(accessManager1);

        // create client
        var token = await TestHelper.CreateAccessToken(server1);
        await using var client = await TestHelper.CreateClient(token);
        Assert.AreEqual(ClientState.Connected, client.State);
        await TestHelper.Test_Https();

        // restart server and access manager
        await server1.DisposeAsync();
        accessManager1.Dispose();
        accessManager1.Dispose();
        using var accessManager2 =
            await TestHelper.CreateAccessManager(fileAccessManagerOptions, accessManager1.StoragePath);
        await using var server2 = await TestHelper.CreateServer(accessManager2);

        VhLogger.Instance.LogInformation("Test: Sending another HTTP Request...");
        await TestHelper.Test_Https();
        Assert.AreEqual(ClientState.Connected, client.State);
        await client.DisposeAsync(); //dispose before server2
    }

    [TestMethod]
    public async Task Recover_should_call_access_server_only_once()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // Create Client
        var token1 = await TestHelper.CreateAccessToken(accessManager);
        await using var client = await TestHelper.CreateClient(token1);

        await server.DisposeAsync();
        await using var server2 = await TestHelper.CreateServer(accessManager);
        await Task.WhenAll(
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false),
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false),
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false),
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false)
        );

        Assert.AreEqual(0, accessManager.SessionGetCounter, "session must be loaded in startup.");

        // remove session from access server
        await server2.SessionManager.RemoveSession(server2.SessionManager.GetSessionById(client.SessionId)!, TestCt);

        // try using recovery
        await Task.WhenAll(
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false),
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false),
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false),
            TestHelper.Test_Https(timeout: TimeSpan.FromSeconds(10), throwError: false)
        );

        Assert.AreEqual(1, accessManager.SessionGetCounter, "session must be recovered once.");
    }

    // A recovery that failed for any reason removed the session's record, so one request the access manager failed, or
    // one with the session's ID and a wrong key, ended the session for good
    [TestMethod]
    public async Task A_session_recovers_after_its_access_manager_failed_a_recovery()
    {
        using var accessManager = TestHttpAccessManager.Create(await TestHelper.CreateAccessManager());
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);

        // the server lets the session go, as its idle removal does, and its access manager fails the first recovery
        // with an error of its own, which leaves the client's session open, as maintenance would not
        await server.SessionManager.RemoveSession(server.GetSession(client), TestCt);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<Exception>(() => client.UpdateSessionStatus(TestCt));

        // the next request recovers it
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;
        await client.UpdateSessionStatus(TestCt);
        Assert.IsNotNull(server.SessionManager.GetSessionById(client.SessionId));
    }

    // The access manager's answer that a session is gone carries no key, so a key check before its verdict kept the
    // record, and each later request asked the access manager again for a session it had ended
    [TestMethod]
    public async Task A_session_its_access_manager_ended_is_refused_without_asking_it_again()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // the access manager has the session no more, and the server lets it go, as its idle removal does
        accessManager.SessionService.Sessions.TryRemove(session.SessionId, out _);
        await server.SessionManager.RemoveSession(session, TestCt);

        var request = new SessionStatusRequest {
            RequestId = UniqueIdFactory.Create(),
            SessionId = session.SessionId,
            SessionKey = session.SessionKey
        };
        var endPoints = new IPEndPointPair(IPEndPoint.Parse("127.0.0.1:443"), IPEndPoint.Parse("127.0.0.2:5000"));
        await Assert.ThrowsAsync<SessionException>(() => server.SessionManager.GetSession(request, endPoints, TestCt));
        await Assert.ThrowsAsync<SessionException>(() => server.SessionManager.GetSession(request, endPoints, TestCt));
        Assert.AreEqual(1, accessManager.SessionGetCounter);
    }

    [TestMethod]
    public async Task Request_during_an_idle_removal_recovers_the_session()
    {
        await using var server = await TestHelper.CreateServer();
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());
        var removedSession = server.GetSession(client);

        // an idle removal has stopped the session, still open, and its IPs went back with it; it is still listed
        server.SessionManager.DisposeSession(removedSession);
        Assert.IsNull(server.SessionManager.GetSessionByVirtualIp(removedSession.VirtualIps.IpV4.ToValue()));

        // the client comes back now: the session is recovered, with its IPs, rather than reported closed
        await client.UpdateSessionStatus(TestCt);
        var recoveredSession = server.GetSession(client);
        Assert.AreNotSame(removedSession, recoveredSession);
        Assert.AreSame(recoveredSession, server.SessionManager.GetSessionByVirtualIp(removedSession.VirtualIps.IpV4.ToValue()));

        // the removal then finishes and leaves the recovered session alone
        await server.SessionManager.RemoveSession(removedSession, TestCt);
        Assert.AreSame(recoveredSession, server.GetSession(client));
        Assert.AreSame(recoveredSession, server.SessionManager.GetSessionByVirtualIp(removedSession.VirtualIps.IpV4.ToValue()));
    }

    [TestMethod]
    public async Task Virtual_ips_are_released_only_by_the_session_that_holds_them()
    {
        await using var server = await TestHelper.CreateServer();
        await using var client1 = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());
        await using var client2 = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());
        var session1 = server.GetSession(client1);
        var session2 = server.GetSession(client2);
        var virtualIpManager = new VirtualIpManager(IpNetwork.Parse("10.10.0.0/16"), IpNetwork.Parse("fd00::/112"),
            Path.Combine(TestHelper.WorkingPath, "last_virtual_ips.json"));
        var virtualIps = await virtualIpManager.Allocate(TestCt);

        // a session keeps its IPs until it releases them
        virtualIpManager.Add(virtualIps, session1);
        Assert.ThrowsExactly<SessionException>(() => virtualIpManager.Add(virtualIps, session2));
        virtualIpManager.Release(virtualIps, session1);
        Assert.IsNull(virtualIpManager.FindSession(virtualIps.IpV4.ToValue()));

        // once another session holds them, a late release by the first leaves them alone
        virtualIpManager.Add(virtualIps, session2);
        virtualIpManager.Release(virtualIps, session1);
        Assert.AreSame(session2, virtualIpManager.FindSession(virtualIps.IpV4.ToValue()));
        Assert.AreSame(session2, virtualIpManager.FindSession(virtualIps.IpV6.ToValue()));

        // a failed add leaves nothing behind: an IPv4 taken before its IPv6 is refused goes back
        var conflictingIps = new VirtualIpBundle {
            IpV4 = (await virtualIpManager.Allocate(TestCt)).IpV4, IpV6 = virtualIps.IpV6
        };
        Assert.ThrowsExactly<SessionException>(() => virtualIpManager.Add(conflictingIps, session1));
        Assert.IsNull(virtualIpManager.FindSession(conflictingIps.IpV4.ToValue()));
    }

    [TestMethod]
    public async Task Old_session_records_go_unless_their_session_is_in_memory()
    {
        await using var server = await TestHelper.CreateServer();
        await using var client1 = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());
        await using var client2 = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());
        var liveSession = server.GetSession(client1);
        var goneSession = server.GetSession(client2);

        // only the first session is in memory; both records were last written 8 days ago
        var storagePath = Path.Combine(TestHelper.WorkingPath, "session-records");
        var liveRecordPath = Path.Combine(storagePath, $"{liveSession.SessionId}.session");
        var goneRecordPath = Path.Combine(storagePath, $"{goneSession.SessionId}.session");
        using var sessionLocalService = new SessionLocalService(storagePath,
            new Dictionary<ulong, Session> { [liveSession.SessionId] = liveSession });
        await sessionLocalService.Update(liveSession, TestCt);
        await sessionLocalService.Update(goneSession, TestCt);
        var oldTime = DateTime.UtcNow.AddDays(-8);
        File.SetLastWriteTimeUtc(liveRecordPath, oldTime);
        File.SetLastWriteTimeUtc(goneRecordPath, oldTime);
        await sessionLocalService.CleanupSessionFiles(TestCt);

        // the live session keeps its record, refreshed, so a restart can recover it; the other's is gone
        Assert.IsGreaterThan(oldTime.AddDays(7), File.GetLastWriteTimeUtc(liveRecordPath));
        Assert.IsFalse(File.Exists(goneRecordPath));

        // a record written lately stays, though its session is not in memory: its client may come back
        await sessionLocalService.Update(goneSession, TestCt);
        await sessionLocalService.CleanupSessionFiles(TestCt);
        Assert.IsTrue(File.Exists(goneRecordPath));
    }

    [TestMethod]
    public async Task Sessions_created_at_once_get_different_virtual_ips()
    {
        Directory.CreateDirectory(TestHelper.WorkingPath);
        var virtualIpManager = new VirtualIpManager(IpNetwork.Parse("10.10.0.0/16"), IpNetwork.Parse("fd00::/112"),
            Path.Combine(TestHelper.WorkingPath, "last_virtual_ips.json"));

        // the first session has not added its IPs yet when the second one allocates
        var virtualIps1 = await virtualIpManager.Allocate(TestCt);
        var virtualIps2 = await virtualIpManager.Allocate(TestCt);
        Assert.AreNotEqual(virtualIps1.IpV4, virtualIps2.IpV4);
        Assert.AreNotEqual(virtualIps1.IpV6, virtualIps2.IpV6);
    }

    [TestMethod]
    public async Task Unauthorized_response_is_expected_for_unknown_request()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        var handler = new HttpClientHandler();
        handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        var client = new HttpClient(handler);
        var url = $"https://{token.ServerToken.HostEndPoints!.First()}";

        var ex = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetStringAsync(url, TestCt));
        Assert.AreEqual(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    // written by hand, with our version header, as a scan that knows it sends them
    [TestMethod]
    [DataRow("GET", "X-BinaryStream: None\r\n")]
    [DataRow("POST", "Upgrade: websocket\r\nConnection: Upgrade\r\nContent-Length: 0\r\n")]
    [DataRow("GET", "X-BinaryStream: WebSocketNoHandshake\r\n")]
    public async Task A_request_no_client_of_ours_sends_gets_the_401_of_a_scan(string method, string headers)
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        var request =
            $"{method} /{Guid.NewGuid()} HTTP/1.1\r\n" +
            $"Host: {token.ServerToken.HostName}\r\n" +
            $"X-ProtocolVersion: {VpnHoodClientConfig.MaxProtocolVersion}\r\n" +
            headers +
            "\r\n";
        Assert.AreEqual(HttpStatusCode.Unauthorized, await SendRawRequest(token, request));
    }

    [TestMethod]
    public async Task Server_should_close_session_if_it_does_not_exist_in_access_server()
    {
        // create server
        var serverOptions = TestHelper.CreateFileAccessManagerOptions();
        serverOptions.SessionOptions.SyncCacheSize = 10;
        serverOptions.SessionOptions.SyncInterval = TimeSpan.FromMilliseconds(200);
        using var accessManager = await TestHelper.CreateAccessManager(serverOptions);
        await using var server = await TestHelper.CreateServer(accessManager);

        // create client
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(token);

        Log("Clearing all sessions...");
        accessManager.SessionService.Sessions.Clear();

        Log("Waiting for the client disposal...");
        await VhTestUtil.AssertEqualsWait(ClientState.Disposed, async () => {
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100));
            return client.State;
        }, cancellationToken: TestCt);
        Assert.AreEqual(SessionErrorCode.AccessError, client.GetSessionErrorCode());
    }

    [TestMethod]
    [DataRow(null, ServerHost.MinProtocolVersion)]
    [DataRow(ServerHost.MinProtocolVersion - 1, ServerHost.MinProtocolVersion)]
    [DataRow(1000, 1000)]
    public async Task The_setting_only_raises_the_servers_own_minimum_protocol(int? minClientProtocolVersion,
        int expectedMinClientProtocolVersion)
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.SessionOptions.MinClientProtocolVersion = minClientProtocolVersion;
        await using var server = await TestHelper.CreateServer(fileAccessManagerOptions);
        Assert.AreEqual(expectedMinClientProtocolVersion, server.ServerHost.MinClientProtocolVersion);
    }

    [TestMethod]
    [DataRow(null, ServerHost.MinProtocolVersion, true)]
    [DataRow(14, 14, true)]
    [DataRow(15, 15, false)]
    public async Task A_server_below_the_proofs_protocol_warns_that_probe_resistance_is_off(int? minClientProtocolVersion,
        int effectiveVersion, bool expectedWarning)
    {
        var logCapture = TestLogCapture.Instance; // before the server logs
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.SessionOptions.MinClientProtocolVersion = minClientProtocolVersion;
        await using var server = await TestHelper.CreateServer(fileAccessManagerOptions);

        var isWarned = logCapture.GetWarnings().Any(x => x.StartsWith(
            $"Advanced probe resistance is off: MinClientProtocolVersion is {effectiveVersion}.", StringComparison.Ordinal));
        Assert.AreEqual(expectedWarning, isWarned);
    }

    // An override's null for the congestion control, which puts back the OS's own, was dropped by the merge; and the
    // defaults marked the setting as set, so options made with them overrode another's
    [TestMethod]
    public void An_os_override_of_null_puts_back_the_oss_own_and_defaults_override_nothing()
    {
        var remote = new OsOptions { TcpCongestionControl = "cubic" };
        var local = JsonSerializer.Deserialize<OsOptions>("""{ "TcpCongestionControl": null }""") ??
                    throw new InvalidOperationException("No options were read.");
        remote.Merge(local);
        Assert.IsNull(remote.TcpCongestionControl);

        var defaulted = new OsOptions();
        defaulted.ApplyDefaults();
        var other = new OsOptions { TcpCongestionControl = "cubic" };
        other.Merge(defaulted);
        Assert.AreEqual("cubic", other.TcpCongestionControl);
    }

    [TestMethod]
    public void Merge_config()
    {
        var oldServerConfig = new ServerConfig();
        var newServerConfig = new ServerConfig {
            LogAnonymizer = true,
            UpdateStatusInterval = TimeSpan.FromHours(11),
            OsOptions = new OsOptions {
                TcpCongestionControl = "cubic",
                ConnectionTrackingMax = 12,
                ConnectionTrackingTcpIdleTimeout = TimeSpan.FromMinutes(13),
                SwapMemorySizeMb = 14,
                AddListenerIpsToNetwork = "eth1"
            },
            NetFilterOptions = new NetFilterOptions {
                BlockIpV6 = true,
                ExcludeIpRanges = [IpRange.Parse("1.1.1.1-1.1.1.2")],
                IncludeIpRanges = [IpRange.Parse("1.1.1.1-1.1.1.3")],
                VpnAdapterExcludeIpRanges = [IpRange.Parse("1.1.1.1-1.1.1.4")],
                VpnAdapterIncludeIpRanges = [IpRange.Parse("1.1.1.1-1.1.1.5")],
                IncludeLocalNetwork = false
            },
            TcpEndPoints = [IPEndPoint.Parse("2.2.2.2:4433")],
            UdpEndPoints = [IPEndPoint.Parse("3.3.3.3:5533")],
            ReverseProxyProviders = [ReverseProxyProvider.CloudFront],
            ReverseProxyIpRanges = [IpRange.Parse("4.4.4.0-4.4.4.255")],
            TrackingOptions = new TrackingOptions {
                TrackClientIp = true,
                TrackDestinationIp = false,
                TrackDestinationPort = true,
                TrackIcmp = false,
                TrackLocalPort = true,
                TrackTcp = false,
                TrackUdp = true
            },
            SessionOptions = new SessionOptions {
                IcmpTimeout = TimeSpan.FromMinutes(50),
                MaxPacketChannelCount = 13,
                MaxTcpChannelCount = 14,
                MaxTcpConnectWaitCount = 16,
                MaxUdpClientCount = 17,
                NetScanLimit = 18,
                NetScanTimeout = TimeSpan.FromMinutes(51),
                SyncCacheSize = 19,
                SyncInterval = TimeSpan.FromMinutes(52),
                StreamForwardingBufferSize = new TransferBufferSize(9000, 90001),
                TcpConnectTimeout = TimeSpan.FromMinutes(53),
                TcpIdleTimeout = TimeSpan.FromMinutes(54),
                Timeout = TimeSpan.FromMinutes(55),
                UdpTimeout = TimeSpan.FromMinutes(56),
                MinClientProtocolVersion = 57
            }
        };

        oldServerConfig.Merge(newServerConfig);
        Assert.AreEqual(JsonSerializer.Serialize(oldServerConfig), JsonSerializer.Serialize(newServerConfig));
    }

    // servers before the Os group read these settings by their old names, and older settings files hold them there
    [TestMethod]
    public void Os_settings_load_from_their_old_names_and_go_out_by_them_too()
    {
        var oldJson = """
                      {
                        "TcpCongestionControl": "cubic",
                        "SwapMemorySizeMb": 14,
                        "AddListenerIpsToNetwork": "eth1",
                        "Os": { "ConnectionTrackingMax": 12 }
                      }
                      """;
        var serverConfig = JsonSerializer.Deserialize<ServerConfig>(oldJson) ??
                           throw new InvalidOperationException("No configuration was read.");
        Assert.AreEqual("cubic", serverConfig.OsOptions.TcpCongestionControl);
        Assert.AreEqual(14, serverConfig.OsOptions.SwapMemorySizeMb);
        Assert.AreEqual("eth1", serverConfig.OsOptions.AddListenerIpsToNetwork);
        Assert.AreEqual(12, serverConfig.OsOptions.ConnectionTrackingMax);

        var json = JsonSerializer.SerializeToNode(new ServerConfig {
            OsOptions = { TcpCongestionControl = "reno", SwapMemorySizeMb = 15, AddListenerIpsToNetwork = "eth2" }
        }) ?? throw new InvalidOperationException("No JSON was written.");
        Assert.AreEqual("reno", json["TcpCongestionControl"]?.GetValue<string>());
        Assert.AreEqual(15, json["SwapMemorySizeMb"]?.GetValue<int>());
        Assert.AreEqual("eth2", json["AddListenerIpsToNetwork"]?.GetValue<string>());
        Assert.AreEqual(15, json["Os"]?["SwapMemorySizeMb"]?.GetValue<int>());
    }

    // older settings files hold the I/O completion threads' settings, gone as .NET ignores them
    [TestMethod]
    public void A_settings_file_with_the_io_thread_settings_still_loads()
    {
        var oldJson = """
                      {
                        "MinCompletionPortThreads": 30,
                        "MaxCompletionPortThreads": 65535,
                        "LogAnonymizer": false
                      }
                      """;

        var serverConfig = JsonSerializer.Deserialize<ServerConfig>(oldJson) ??
                           throw new InvalidOperationException("No configuration was read.");

        Assert.IsFalse(serverConfig.LogAnonymizer);
    }

    [TestMethod]
    [DoNotParallelize] // listens on the fixed well-known port 80
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task AcmeHttp01Challenge(bool absoluteForm, bool query)
    {
        VhLogger.IsAnonymousMode = true;

        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.AcmeHttp01KeyToken = Guid.NewGuid().ToString();
        accessManager.AcmeHttp01KeyAuthorization = Guid.NewGuid().ToString();
        accessManager.ServerConfig.UpdateStatusInterval = TimeSpan.FromMilliseconds(300);
        accessManager.ServerConfig.EnableHttp01Challenge = true;
        accessManager.ServerConfig.TcpEndPoints = [VhUtils.GetFreeTcpEndPoint(IPAddress.Parse("127.90.91.92"))];
        await using var server = await TestHelper.CreateServer(accessManager);

        // server should listen to port 80 for HTTP-01 challenge
        using var httpClient = new HttpClient();
        var address = accessManager.ServerConfig.TcpEndPointsValue[0].Address;
        var path = $"/.well-known/acme-challenge/{accessManager.AcmeHttp01KeyToken}" + (query ? "?x=1" : "");
        var target = absoluteForm ? $"http://{address}{path}" : path;
        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(address, 80, TestCt);
        var stream = tcpClient.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: {address}\r\n\r\n"), TestCt);
        using var reader = new StreamReader(stream);
        var response = await reader.ReadToEndAsync(TestCt);
        StringAssert.StartsWith(response, "HTTP/1.1 200 ");
        StringAssert.EndsWith(response, accessManager.AcmeHttp01KeyAuthorization);
    }

    // as anything but a challenge: what HTTPS redirection answers, to the server's TLS port
    [TestMethod]
    [DoNotParallelize] // listens on the fixed well-known port 80
    public async Task Http01Challenge_redirects_a_token_it_doesnt_know_to_https()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.AcmeHttp01KeyToken = Guid.NewGuid().ToString();
        accessManager.AcmeHttp01KeyAuthorization = Guid.NewGuid().ToString();
        accessManager.ServerConfig.UpdateStatusInterval = TimeSpan.FromMilliseconds(300);
        accessManager.ServerConfig.EnableHttp01Challenge = true;
        accessManager.ServerConfig.TcpEndPoints = [VhUtils.GetFreeTcpEndPoint(IPAddress.Parse("127.90.91.92"))];
        await using var server = await TestHelper.CreateServer(accessManager);

        using var httpClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var tlsEndPoint = accessManager.ServerConfig.TcpEndPointsValue[0];
        var path = $"/.well-known/acme-challenge/{Guid.NewGuid()}";
        var response = await httpClient.GetAsync(new Uri($"http://{tlsEndPoint.Address}:80{path}"), TestCt);
        Assert.AreEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.AreEqual(new Uri($"https://{tlsEndPoint}{path}"), response.Headers.Location);
    }

    // many of a VPN's connections end without a close, and the OS's own tracking of them fills its NAT's table
    [TestMethod]
    public async Task Os_settings_take_their_defaults_or_the_access_managers_values()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var osConfigurationProvider = new TestOsConfigurationProvider();
        await using var server =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);
        Assert.AreEqual("bbr", osConfigurationProvider.TcpCongestionControl);
        Assert.AreEqual(1_048_576, osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromHours(1), osConfigurationProvider.ConnectionTrackingTcpIdleTimeout);
        Assert.AreEqual("bbr", accessManager.LastServerStatus?.TcpCongestionControl);
        var osStatus = accessManager.LastServerStatus?.OsStatus ??
                       throw new InvalidOperationException("No OS status was sent.");
        Assert.AreEqual(1_048_576, osStatus.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromHours(1), osStatus.ConnectionTrackingTcpIdleTimeout);
        Assert.IsEmpty(osStatus.Errors);

        // the access manager's
        accessManager.ServerConfig.OsOptions.TcpCongestionControl = "reno";
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 2_000_000;
        accessManager.ServerConfig.OsOptions.ConnectionTrackingTcpIdleTimeout = TimeSpan.FromMinutes(20);
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual("reno", osConfigurationProvider.TcpCongestionControl);
        Assert.AreEqual(2_000_000, osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromMinutes(20), osConfigurationProvider.ConnectionTrackingTcpIdleTimeout);

        // never below the OS's own
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 1000;
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual(262_144, osConfigurationProvider.ConnectionTrackingMax);
    }

    // a value set by mistake is undone by taking the setting off, and a restart of the server keeps the OS's own known
    [TestMethod]
    public async Task Os_settings_taken_off_put_back_the_OSs_own_after_a_restart_of_the_server_too()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 2_000_000;
        var osConfigurationProvider = new TestOsConfigurationProvider();
        var server = await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);
        Assert.AreEqual(2_000_000, osConfigurationProvider.ConnectionTrackingMax);
        await server.DisposeAsync();

        // the next server finds the settings off, and the OS still holding its values
        accessManager.ServerConfig.OsOptions.TcpCongestionControl = "*";
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 0;
        accessManager.ServerConfig.OsOptions.ConnectionTrackingTcpIdleTimeout = TimeSpan.Zero;
        await using var server2 =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);
        Assert.AreEqual("cubic", osConfigurationProvider.TcpCongestionControl);
        Assert.AreEqual(262_144, osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromDays(5), osConfigurationProvider.ConnectionTrackingTcpIdleTimeout);
    }

    // as after an admin's change, or a restart of the machine, which puts back the OS's own by itself
    [TestMethod]
    public async Task A_value_the_server_did_not_set_is_the_OSs_own()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 2_000_000;
        var osConfigurationProvider = new TestOsConfigurationProvider();
        await using var server =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);
        osConfigurationProvider.TcpCongestionControl = "reno";
        osConfigurationProvider.ConnectionTrackingMax = 500_000;
        osConfigurationProvider.ConnectionTrackingTcpIdleTimeout = TimeSpan.FromMinutes(30);

        accessManager.ServerConfig.OsOptions.TcpCongestionControl = "*";
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 0;
        accessManager.ServerConfig.OsOptions.ConnectionTrackingTcpIdleTimeout = TimeSpan.Zero;
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual("reno", osConfigurationProvider.TcpCongestionControl);
        Assert.AreEqual(500_000, osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromMinutes(30), osConfigurationProvider.ConnectionTrackingTcpIdleTimeout);
    }

    [TestMethod]
    public async Task Without_admin_rights_the_server_changes_nothing_on_the_OS_and_still_reports_it()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.OsOptions.AddListenerIpsToNetwork = "*";
        accessManager.ServerConfig.OsOptions.SwapMemorySizeMb = 2500;
        var osConfigurationProvider = new TestOsConfigurationProvider();
        await using var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            OsConfigurationProvider = osConfigurationProvider,
            IsPrivilegedProcess = false,
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false
        });
        await server.Start(TestCt);
        Assert.AreEqual(ServerState.Ready, server.State);

        Assert.AreEqual(0, osConfigurationProvider.ChangeCount);
        Assert.AreEqual("cubic", accessManager.LastServerStatus?.TcpCongestionControl);
        CollectionAssert.AreEqual(new[] { "eth0", "eth1" }, accessManager.LastServerInfo?.NetworkInterfaceNames);
        var osStatus = accessManager.LastServerStatus?.OsStatus ??
                       throw new InvalidOperationException("No OS status was sent.");
        Assert.AreEqual(262_144, osStatus.ConnectionTrackingMax);
        Assert.HasCount(1, osStatus.Errors);
    }

    // a wrong value, then 0, as an admin may set by mistake
    [TestMethod]
    public async Task A_change_that_fails_keeps_the_OSs_own_to_put_back()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var osConfigurationProvider = new TestOsConfigurationProvider();
        await using var server =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);

        accessManager.ServerConfig.OsOptions.TcpCongestionControl = "bbr2";
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = -5;
        accessManager.ServerConfig.OsOptions.ConnectionTrackingTcpIdleTimeout = TimeSpan.FromMilliseconds(500);
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual("bbr", osConfigurationProvider.TcpCongestionControl);
        Assert.AreEqual(1_048_576, osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromHours(1), osConfigurationProvider.ConnectionTrackingTcpIdleTimeout);
        Assert.HasCount(3, accessManager.LastServerStatus?.OsStatus?.Errors ?? []);

        accessManager.ServerConfig.OsOptions.TcpCongestionControl = "*";
        accessManager.ServerConfig.OsOptions.ConnectionTrackingMax = 0;
        accessManager.ServerConfig.OsOptions.ConnectionTrackingTcpIdleTimeout = TimeSpan.Zero;
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual("cubic", osConfigurationProvider.TcpCongestionControl);
        Assert.AreEqual(262_144, osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(TimeSpan.FromDays(5), osConfigurationProvider.ConnectionTrackingTcpIdleTimeout);
        Assert.IsEmpty(accessManager.LastServerStatus?.OsStatus?.Errors ?? ["no status"]);
    }

    // a server's own settings file may hold a few settings over the access manager's
    [TestMethod]
    public void A_local_configuration_that_leaves_TcpCongestionControl_out_keeps_the_access_managers()
    {
        var serverConfig = new ServerConfig { OsOptions = { TcpCongestionControl = "reno" } };
        var localConfig = JsonSerializer.Deserialize<ServerConfig>("""{ "Os": { "ConnectionTrackingMax": 12 } }""") ??
                          throw new InvalidOperationException("No configuration was read.");
        serverConfig.Merge(localConfig);
        Assert.AreEqual("reno", serverConfig.OsOptions.TcpCongestionControl);
        Assert.AreEqual(12, serverConfig.OsOptions.ConnectionTrackingMax);

        // one it sets wins, by its old name too
        localConfig = JsonSerializer.Deserialize<ServerConfig>("""{ "TcpCongestionControl": "cubic" }""") ??
                      throw new InvalidOperationException("No configuration was read.");
        serverConfig.Merge(localConfig);
        Assert.AreEqual("cubic", serverConfig.OsOptions.TcpCongestionControl);
    }

    [TestMethod]
    public async Task A_setting_the_OS_lacks_leaves_the_others()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var osConfigurationProvider = new TestOsConfigurationProvider { ConnectionTrackingMax = null };
        await using var server =
            await TestHelper.CreateServer(accessManager, osConfigurationProvider: osConfigurationProvider);

        Assert.AreEqual("bbr", osConfigurationProvider.TcpCongestionControl);
        Assert.IsNull(osConfigurationProvider.ConnectionTrackingMax);
        Assert.AreEqual(ServerState.Ready, server.State);

        // the access manager hears which ones, and the max and the timeout as unknown
        var osStatus = accessManager.LastServerStatus?.OsStatus ??
                       throw new InvalidOperationException("No OS status was sent.");
        Assert.AreEqual("bbr", osStatus.TcpCongestionControl);
        Assert.IsNull(osStatus.ConnectionTrackingMax);
        Assert.HasCount(2, osStatus.Errors);
    }

    [TestMethod]
    public async Task SwapMemory_Status()
    {
        // create server
        var swapMemoryProvider = new TestOsConfigurationProvider {
            AppSize = 100 * VhUtils.Megabytes,
            AppUsed = 10 * VhUtils.Megabytes,
            OtherSize = 200 * VhUtils.Megabytes,
            OtherUsed = 20 * VhUtils.Megabytes
        };

        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager,
            osConfigurationProvider: swapMemoryProvider);

        // check initial status. AppSize should be 0
        swapMemoryProvider.AppUsed = 0;
        await server.ConfigureAndSendStatus(TestCt);
        var serverStatus = accessManager.LastServerStatus;
        Assert.AreEqual(swapMemoryProvider.OtherSize, swapMemoryProvider.Info.TotalSize);
        Assert.AreEqual(0, swapMemoryProvider.Info.AppSize);
        Assert.AreEqual(swapMemoryProvider.OtherSize - swapMemoryProvider.OtherUsed, serverStatus?.AvailableSwapMemory);
        Assert.AreEqual(swapMemoryProvider.Info.TotalSize, serverStatus?.TotalSwapMemory);
        Assert.AreEqual(swapMemoryProvider.Info.TotalSize - swapMemoryProvider.Info.TotalUsed,
            serverStatus?.AvailableSwapMemory);

        // check status after setting app swap memory
        swapMemoryProvider.AppSize = 50 * VhUtils.Megabytes;
        swapMemoryProvider.AppUsed = 10 * VhUtils.Megabytes;

        await server.ConfigureAndSendStatus(TestCt);
        serverStatus = accessManager.LastServerStatus;
        Assert.AreEqual(swapMemoryProvider.Info.TotalSize, accessManager.LastServerStatus?.TotalSwapMemory);
        Assert.AreEqual(swapMemoryProvider.Info.TotalSize - swapMemoryProvider.Info.TotalUsed,
            serverStatus?.AvailableSwapMemory);

        // configure by access manager
        accessManager.ServerConfig.OsOptions.SwapMemorySizeMb = 2500;
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        swapMemoryProvider.AppUsed = 100 * VhUtils.Megabytes;
        await server.ConfigureAndSendStatus(TestCt);
        serverStatus = accessManager.LastServerStatus;
        Assert.AreEqual(2500 * VhUtils.Megabytes, swapMemoryProvider.Info.TotalSize);
        Assert.AreEqual(swapMemoryProvider.Info.TotalSize, accessManager.LastServerStatus?.TotalSwapMemory);
        Assert.AreEqual(swapMemoryProvider.Info.TotalSize - swapMemoryProvider.Info.TotalUsed,
            serverStatus?.AvailableSwapMemory);
    }

    [TestMethod]
    public async Task BadEndPoint_reported_for_invalid_endpoint()
    {
        // Arrange: occupy a port so the server can't bind to it
        using var accessManager = await TestHelper.CreateAccessManager();
        using var blocker = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var occupiedEndPoint = (IPEndPoint)blocker.LocalEndpoint;
        accessManager.ServerConfig.TcpEndPoints = [occupiedEndPoint];

        // autoStart: false because the server won't reach Ready state with a bad endpoint
        await using var server = await TestHelper.CreateServer(accessManager, autoStart: false);
        await server.Start(TestCt);

        // wait for bad config
        await VhTestUtil.AssertEqualsWait(ServerState.BadConfig, ()=>server.State, cancellationToken: TestCt);

        // the state flips to BadConfig before the status carrying EndPointStatuses reaches
        // the access manager, so wait for the report instead of reading it immediately
        await VhTestUtil.AssertEqualsWait(true, () => accessManager.LastEndPointStatuses != null,
            "EndPointStatuses should be reported", cancellationToken: TestCt);

        // Assert: the status reported to access manager contains EndPointStatuses with an error for the occupied endpoint
        var endPointStatuses = accessManager.LastEndPointStatuses;
        Assert.IsNotNull(endPointStatuses, "EndPointStatuses should be reported");
        Assert.IsNotEmpty(endPointStatuses, "EndPointStatuses should have at least one entry");

        var endPointError = endPointStatuses.FirstOrDefault(x =>
            x.Protocol == ChannelProtocol.Tcp && x.EndPoint.Equals(occupiedEndPoint));
        Assert.IsNotNull(endPointError, "EndPointStatuses should contain an entry for the occupied TCP endpoint");
        Assert.IsNotNull(endPointError.Error, "The occupied endpoint entry should have a non-null error");
        Assert.IsNotNull(accessManager.LastServerStatus?.ConfigError, "No TCP EndPoint error reported in ConfigError");
    }

    [TestMethod]
    public async Task Bad_Quic_endpoint_should_not_halt_configuration()
    {
        // Arrange: occupy a UDP port and point QUIC at it so the listener fails to bind.
        // A single bad endpoint must be recorded per-endpoint and must NOT fail the whole
        // server configuration. (Port 0 can't be used here: the access manager treats port 0
        // as "auto-assign" and replaces it with a free port.)
        using var accessManager = await TestHelper.CreateAccessManager();
        using var blocker = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var occupiedEndPoint = (IPEndPoint)blocker.Client.LocalEndPoint!;
        accessManager.ServerConfig.QuicEndPoints = [occupiedEndPoint];

        await using var server = await TestHelper.CreateServer(accessManager);

        // Assert: the server still reaches Ready (TCP works); it must NOT halt on the bad QUIC endpoint.
        Assert.AreEqual(ServerState.Ready, server.State);

        // the state flips to Ready before the status carrying EndPointStatuses reaches
        // the access manager, so wait for the report instead of reading it immediately
        await VhTestUtil.AssertEqualsWait(true, () => accessManager.LastEndPointStatuses != null,
            "EndPointStatuses should be reported", cancellationToken: TestCt);

        // and configuration as a whole must not be reported as failed
        Assert.IsNull(accessManager.LastServerStatus?.ConfigError,
            "A bad QUIC endpoint must not fail the whole server configuration.");

        // Assert: the QUIC endpoint is reported as an errored endpoint in status (ignored, but surfaced).
        var endPointStatuses = accessManager.LastEndPointStatuses;
        Assert.IsNotNull(endPointStatuses, "EndPointStatuses should be reported");

        var quicStatus = endPointStatuses.FirstOrDefault(x => x.Protocol == ChannelProtocol.Quic);
        Assert.IsNotNull(quicStatus, "EndPointStatuses should contain an entry for the QUIC endpoint");
        Assert.IsNotNull(quicStatus.Error, "The bad QUIC endpoint should report a non-null error");

        // a working TCP endpoint must still be present and error-free
        Assert.Contains(x => x is { Protocol: ChannelProtocol.Tcp, Error: null }, endPointStatuses,
            "A working TCP endpoint should still be configured.");
    }

    // a closed session stays listed a while, so a UDP datagram its client still sends reaches it: its keys are gone, and
    // the datagram changes nothing
    [TestMethod]
    public async Task A_closed_session_takes_no_udp_datagram()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(token);
        var session = server.GetSession(client);
        using var listener = new TestUdpListener();

        session.Dispose();
        Assert.IsFalse(session.ReceiveUdp(listener.Transmitter, UdpTestUtil.CreateForgedDatagram(session.SessionId),
            listener.LocalEndPoint));
        Assert.IsFalse(session.Tunnel.UseUdp);
    }

    // Compatibility (2026-10): a session below protocol 14 has the legacy UDP, which an old client's datagram turns on;
    // a client of protocol 14 takes no UDP from it
    [TestMethod]
    public async Task An_older_protocol_session_has_legacy_udp()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.SessionProtocolVersion = UdpDatagram.MinProtocolVersion - 1;
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(token);
        var session = server.GetSession(client);
        using var listener = new TestUdpListener();

        Assert.IsNull(client.RequiredSession.Config.HostUdpEndPoint);
        var datagram = UdpTestUtil.SealLegacyDatagram(session.SessionId, session.SessionKey,
            UdpTestUtil.GetRandomSequenceNumber(), []);
        Assert.IsTrue(session.ReceiveUdp(listener.Transmitter, datagram, listener.LocalEndPoint));
        Assert.IsTrue(session.Tunnel.UseUdp);
    }

    // a UDP listener that cannot bind fails alone: the server starts, and its client connects over TCP and is offered
    // no UDP
    [TestMethod]
    public async Task Udp_listener_that_cannot_bind_leaves_the_server_on_tcp()
    {
        using var portHolder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.UdpEndPoints = [portHolder.Client.GetLocalEndPoint()];
        using var accessManager = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(token);

        Assert.IsNull(client.RequiredSession.Config.HostUdpEndPoint);
        await TestHelper.Test_Https();
    }

    // Compatibility (2026-10): a session below the legacy UDP's protocol has no UDP, as before protocol 14: its client
    // speaks an older one, so even a datagram sealed the legacy way makes nothing
    [TestMethod]
    public async Task A_session_below_the_legacy_protocol_has_no_udp()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.SessionProtocolVersion = UdpDatagram.MinLegacyProtocolVersion - 1;
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(token);
        var session = server.GetSession(client);
        using var listener = new TestUdpListener();

        Assert.IsNull(session.UdpChannel);
        var datagram = UdpTestUtil.SealLegacyDatagram(session.SessionId, session.SessionKey,
            UdpTestUtil.GetRandomSequenceNumber(), []);
        Assert.IsFalse(session.ReceiveUdp(listener.Transmitter, datagram, listener.LocalEndPoint));
    }

    // a recovered session takes its protocol from the server's own record of it, not from the access manager, which
    // here kept the hello's
    [TestMethod]
    public async Task A_recovered_session_keeps_its_protocol()
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        using var accessManager1 = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        accessManager1.SessionProtocolVersion = UdpDatagram.MinProtocolVersion - 1;
        await using var server1 = await TestHelper.CreateServer(accessManager1);
        var token = await TestHelper.CreateAccessToken(server1);
        await using var client = await TestHelper.CreateClient(token);
        Assert.AreEqual(UdpDatagram.MinProtocolVersion - 1, server1.GetSession(client).ProtocolVersion);

        await server1.DisposeAsync();
        accessManager1.Dispose();
        using var accessManager2 =
            await TestHelper.CreateAccessManager(fileAccessManagerOptions, accessManager1.StoragePath);
        await using var server2 = await TestHelper.CreateServer(accessManager2);
        await TestHelper.Test_Https();

        Assert.AreEqual(UdpDatagram.MinProtocolVersion - 1, server2.GetSession(client).ProtocolVersion);
        await client.DisposeAsync(); // before server2
    }

    private async Task<HttpStatusCode> SendRawRequest(Token token, string request)
    {
        var serverEndPoint = token.ServerToken.HostEndPoints?.First()
                             ?? throw new InvalidOperationException("The token has no endpoint.");
        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(serverEndPoint, TestCt);
        await using var sslStream = new SslStream(tcpClient.GetStream());
        await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost = token.ServerToken.HostName,
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        }, TestCt);

        await sslStream.WriteAsync(Encoding.UTF8.GetBytes(request), TestCt);
        await sslStream.FlushAsync(TestCt);
        var response = await HttpUtils.ReadResponse(sslStream, TestCt);
        return response.StatusCode;
    }
}
