using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers;
using VpnHood.Core.Server.NetProtection;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Core.Tunneling.Utils;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.AccessManagers;
using VpnHood.Test.Device;
using VpnHood.Test.Extensions;
using VpnHood.Test.Packets;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests.Servers;

// A configuration reached only the sessions made after it: an operator's block, after an abuse report say, and the
// abuse limits missed the users already connected for as long as their sessions lasted
[TestClass]
public class SessionPolicyTest : TestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_new_block_reaches_a_live_session_and_its_lift_lets_it_through_again(bool byPort)
    {
        var udpEndPoint = MockEps.UdpV4EndPoint1;
        var tcpEndPoint = MockEps.TcpUploadEndPoint1;
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));

        // one socket throughout, so its UDP keeps its worker on the server
        using var udpClient = new UdpClient(AddressFamily.InterNetwork);
        await TestHelper.Test_UdpEcho(udpClient, udpEndPoint);
        await TestHelper.Test_TcpUpload(tcpEndPoint: tcpEndPoint);

        // the session made before the block gets no answer
        var netFilterOptions = accessManager.ServerConfig.NetFilterOptions;
        if (byPort) {
            netFilterOptions.BlockTcpPorts = [new PortRange(tcpEndPoint.Port)];
            netFilterOptions.BlockUdpPorts = [new PortRange(udpEndPoint.Port)];
        }
        else
            netFilterOptions.ExcludeIpRanges = [new IpRange(tcpEndPoint.Address), new IpRange(udpEndPoint.Address)];

        await Reconfigure(server, accessManager);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            TestHelper.Test_UdpEcho(udpClient, udpEndPoint, timeout: TimeSpan.FromSeconds(1)));

        await Assert.ThrowsAsync<Exception>(() =>
            TestHelper.Test_TcpUpload(tcpEndPoint: tcpEndPoint, timeout: TimeSpan.FromSeconds(3)));

        // the block's lift lets it through again
        netFilterOptions.BlockTcpPorts = null;
        netFilterOptions.BlockUdpPorts = null;
        netFilterOptions.ExcludeIpRanges = null;
        await Reconfigure(server, accessManager);
        await TestHelper.Test_UdpEcho(udpClient, udpEndPoint);
        await TestHelper.Test_TcpUpload(tcpEndPoint: tcpEndPoint);
        Assert.AreEqual(ClientState.Connected, client.State);
    }

    // the same for BitTorrent, by its messages rather than where they go: the rest of the user's traffic goes on
    [TestMethod]
    public async Task A_new_block_of_BitTorrent_reaches_a_live_session_and_its_lift_lets_it_through_again()
    {
        var udpEndPoint = MockEps.UdpV4EndPoint1;
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));
        using var udpClient = new UdpClient(AddressFamily.InterNetwork);
        Assert.IsTrue(await IsEchoed(udpClient, udpEndPoint, BitTorrentMessages.DhtPing));

        accessManager.ServerConfig.NetFilterOptions.BlockBitTorrent = true;
        await Reconfigure(server, accessManager);
        Assert.IsFalse(await IsEchoed(udpClient, udpEndPoint, BitTorrentMessages.DhtPing));
        Assert.IsFalse(await IsEchoed(udpClient, udpEndPoint, BitTorrentMessages.TrackerConnect));
        Assert.IsFalse(await IsEchoed(udpClient, udpEndPoint, BitTorrentMessages.UtpStart));
        await TestHelper.Test_UdpEcho(udpClient, udpEndPoint);
        await TestHelper.Test_Https();

        accessManager.ServerConfig.NetFilterOptions.BlockBitTorrent = null;
        await Reconfigure(server, accessManager);
        Assert.IsTrue(await IsEchoed(udpClient, udpEndPoint, BitTorrentMessages.DhtPing));
        Assert.AreEqual(ClientState.Connected, client.State);
    }

    // A forwarded connection carries its bytes with no further look at the filter, so an open one to a destination
    // blocked after it lasted as long as its user wished
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_new_block_closes_an_open_forwarded_connection_to_it_and_leaves_the_others(bool byPort)
    {
        var blockedEndPoint = MockEps.TcpUploadEndPoint1;
        var openEndPoint = MockEps.HttpV4EndPoint2;
        if (blockedEndPoint.Port == openEndPoint.Port || blockedEndPoint.Address.Equals(openEndPoint.Address))
            Assert.Inconclusive("The test servers took the same address or port.");

        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;

        // a connection to each, open through the server; the upload host waits for its data
        await using var blockedConnection = await OpenForwardedConnection(session, blockedEndPoint);
        await using var openConnection = await OpenForwardedConnection(session, openEndPoint);

        // the block is of the destination as the client asked for it, before the server's mapper
        if (byPort)
            accessManager.ServerConfig.NetFilterOptions.BlockTcpPorts = [new PortRange(blockedEndPoint.Port)];
        else
            accessManager.ServerConfig.NetFilterOptions.ExcludeIpRanges = [new IpRange(blockedEndPoint.Address)];

        await Reconfigure(server, accessManager);

        // the blocked one ends; the other still carries its bytes both ways
        Assert.IsTrue(await IsEnded(blockedConnection.StreamConnection.Stream),
            "The connection to the blocked destination is still open.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        var stream = openConnection.StreamConnection.Stream;
        await stream.WriteAsync("GET /file2 HTTP/1.1\r\nHost: test\r\n\r\n"u8.ToArray(), timeoutCts.Token);
        var reply = new byte[8];
        await stream.ReadExactlyAsync(reply, timeoutCts.Token);
        Assert.AreEqual("HTTP/1.1", Encoding.ASCII.GetString(reply));
    }

    // A configuration that threw once a session had taken a blocked forwarded channel out of its record, at that
    // channel's log line or at a later session, left the channel open: no record held it, so the configuration tried
    // again found nothing to close
    [TestMethod]
    [DoNotParallelize] // fails a line of the process's log
    public async Task A_configuration_that_fails_still_closes_the_forwarded_connection_it_blocked()
    {
        var blockedEndPoint = MockEps.TcpUploadEndPoint1;
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        // a connection open through the server; the upload host waits for its data
        var session = (ClientSession)client.RequiredSession;
        await using var blockedConnection = await OpenForwardedConnection(session, blockedEndPoint);

        // the configuration that blocks it fails at the channel's closing line, as a log that cannot write does. The
        // server names a forwarded channel by its connection, whose text is its type's name
        var logCapture = TestLogCapture.Instance;
        logCapture.FailingDebugMessage = "Closing a StreamForwardingChannel, as its destination is blocked now. " +
                                         $"SessionId: {client.SessionId}, ChannelId: {typeof(ServerStreamConnection)}";

        try {
            accessManager.ServerConfig.NetFilterOptions.BlockTcpPorts = [new PortRange(blockedEndPoint.Port)];
            accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
            await server.ConfigureAndSendStatus(TestCt);
            StringAssert.Contains(accessManager.LastServerStatus?.ConfigError, "Test: the sink could not write.",
                "The configuration did not fail.");
        }
        finally {
            logCapture.FailingDebugMessage = null;
        }

        // tried again, it goes through, and the connection has ended
        await Reconfigure(server, accessManager);
        Assert.IsTrue(await IsEnded(blockedConnection.StreamConnection.Stream),
            "The connection to the blocked destination is still open.");
    }

    // the abuse limits reach the users already connected: a net scan limit counts from its coming
    [TestMethod]
    public async Task A_new_limit_reaches_a_live_session()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;
        await using (await OpenForwardedConnection(session, MockEps.TcpDataEndPoint1)) {
        }

        await using (await OpenForwardedConnection(session, MockEps.TcpUploadEndPoint1)) {
        }

        // one endpoint of a network at most: the session's next one passes, and the one after it is refused
        accessManager.ServerConfig.SessionOptions.NetScanLimit = 1;
        accessManager.ServerConfig.SessionOptions.NetScanTimeout = TimeSpan.FromHours(1);
        await Reconfigure(server, accessManager);
        await using (await OpenForwardedConnection(session, MockEps.TcpDownloadEndPoint1)) {
        }

        await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, MockEps.HttpV4EndPoint1));
        Assert.AreEqual(1, server.GetSession(client).NetScanErrorCount);
    }

    // a guard: each configuration brings its limits again, and the same ones must buy no fresh budget
    [TestMethod]
    public async Task The_same_limits_again_leave_a_spent_budget_spent()
    {
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.SessionOptions.NetScanLimit = 2;
        options.SessionOptions.NetScanTimeout = TimeSpan.FromHours(1);
        using var accessManager = await TestHelper.CreateAccessManager(options);
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;

        // two endpoints of a network spend it: a third one is refused
        await using (await OpenForwardedConnection(session, MockEps.TcpDataEndPoint1)) {
        }

        await using (await OpenForwardedConnection(session, MockEps.TcpUploadEndPoint1)) {
        }

        await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, MockEps.TcpDownloadEndPoint1));

        // the same configuration again leaves it spent
        await Reconfigure(server, accessManager);
        await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, MockEps.HttpV4EndPoint1));
        Assert.AreEqual(2, server.GetSession(client).NetScanErrorCount);
        await client.UpdateSessionStatus(TestCt);
    }

    // A configuration tried again after an interrupted one reached only the sessions made after it: those the first try
    // recovered at a restart kept its rules for as long as they lasted
    [TestMethod]
    public async Task A_configuration_tried_again_reaches_the_sessions_an_interrupted_one_recovered()
    {
        var blockedEndPoint = MockEps.TcpUploadEndPoint1;
        var openEndPoint = MockEps.TcpDownloadEndPoint1;
        if (blockedEndPoint.Port == openEndPoint.Port)
            Assert.Inconclusive("The test servers took the same port.");

        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.OsOptions.AddListenerIpsToNetwork = "*";
        using var accessManager1 = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server1 = await TestHelper.CreateServer(accessManager1);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server1),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;

        // the server restarts: its first configuration recovers the session, then stops at the OS's settings
        await server1.DisposeAsync();
        accessManager1.Dispose();
        using var accessManager2 =
            await TestHelper.CreateAccessManager(fileAccessManagerOptions, accessManager1.StoragePath);

        var osConfigurationProvider = new TestOsConfigurationProvider { AddHold = { IsHeld = true } };
        await using var server2 = await TestHelper.CreateServer(accessManager2, autoStart: false,
            osConfigurationProvider: osConfigurationProvider);

        using var startCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var start = server2.Start(startCts.Token);
        await AssertEqualsWait(1, () => osConfigurationProvider.AddHold.HeldCount,
            "The OS's settings should be under way.");

        Assert.IsNotNull(server2.SessionManager.GetSessionById(session.Config.SessionId));
        startCts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start);

        // the configuration tried again blocks a port
        accessManager2.ServerConfig.NetFilterOptions.BlockTcpPorts = [new PortRange(blockedEndPoint.Port)];
        osConfigurationProvider.AddHold.IsHeld = false;
        await server2.ConfigureAndSendStatus(TestCt);
        await AssertEqualsWait(ServerState.Ready, () => server2.State);

        // the session the first try recovered keeps to it
        await using (await OpenForwardedConnection(session, openEndPoint)) {
        }

        await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, blockedEndPoint));
    }

    // The UDP switch reached only the sessions made after it. A session that carries TCP by forwarding takes it at
    // once, DNS aside; one that carries TCP as packets keeps its UDP until it connects again, as packet mode carries
    // everything, whichever way the new configuration gives TCP
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task The_udp_switch_reaches_a_live_session_by_its_own_tcp_transport(bool allowTcpPacket)
    {
        var udpEndPoint = MockEps.UdpV4EndPoint1;
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.SessionOptions.AllowTcpPacket = allowTcpPacket;
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));

        // one socket throughout, so its UDP keeps its worker on the server
        using var udpClient = new UdpClient(AddressFamily.InterNetwork);
        await TestHelper.Test_UdpEcho(udpClient, udpEndPoint);

        accessManager.ServerConfig.SessionOptions.AllowUdpPacket = false;
        accessManager.ServerConfig.SessionOptions.AllowTcpPacket = !allowTcpPacket;
        await Reconfigure(server, accessManager);
        if (allowTcpPacket)
            await TestHelper.Test_UdpEcho(udpClient, udpEndPoint);
        else
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                TestHelper.Test_UdpEcho(udpClient, udpEndPoint, timeout: TimeSpan.FromSeconds(1)));

        // DNS passes either way
        await TestHelper.Test_UdpEcho(MockEps.UdpNsEchoEndPoint1);
        Assert.AreEqual(ClientState.Connected, client.State);
    }

    // A lowered MaxTcpChannelCount reached only the sessions made after it: one over it went on opening connections
    [TestMethod]
    public async Task A_lowered_tcp_channel_limit_reaches_a_live_session()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;

        // a connection the session keeps, as the upload host waits for its data
        await using var openConnection = await OpenForwardedConnection(session, MockEps.TcpUploadEndPoint1);

        // a limit the session has reached refuses its next connection, and the old limit lets it through again
        accessManager.ServerConfig.SessionOptions.MaxTcpChannelCount = 1;
        await Reconfigure(server, accessManager);
        var ex = await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, MockEps.TcpDataEndPoint1));
        Assert.IsNotInstanceOfType<OperationCanceledException>(ex, "The request was canceled, not refused.");

        accessManager.ServerConfig.SessionOptions.MaxTcpChannelCount = null;
        await Reconfigure(server, accessManager);
        await using (await OpenForwardedConnection(session, MockEps.TcpDataEndPoint1)) {
        }
    }

    // New tracking options reached only the sessions made after them: a port taken out of the track log stayed in it
    // for the users already connected
    [TestMethod]
    public async Task New_tracking_options_reach_a_live_session()
    {
        // a destination the server blocks: its track line names it as the client asked for it, by this test's address
        var blockedEndPoint = MockEps.HttpV4EndPointBlockedServer;
        var trackText = $"DstIp {Redactor.Always.RedactIpAddress(blockedEndPoint.Address)}";
        var logCapture = TestLogCapture.Instance;
        logCapture.CaptureTrackLines(trackText);

        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;

        // its port shows, then a star once the configuration takes the port out
        await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, blockedEndPoint));
        accessManager.ServerConfig.TrackingOptions.TrackDestinationPort = false;
        await Reconfigure(server, accessManager);
        await Assert.ThrowsAsync<Exception>(() => OpenForwardedConnection(session, blockedEndPoint));

        await AssertEqualsWait(2, () => logCapture.GetTrackLines(trackText).Count);
        var trackLines = logCapture.GetTrackLines(trackText);
        StringAssert.Contains(trackLines[0], $"DstPort {blockedEndPoint.Port}");
        StringAssert.Contains(trackLines[1], "DstPort *");
    }

    // A recovered session took the TCP transport and padding of the configuration in force, though its client, given no
    // new hello, went on as its hello told it: a session idle half an hour, and every one after a restart, threw at its
    // TCP packets or refused its forwards. These servers have a VPN adapter, so they take either way of TCP off
    [TestMethod]
    public async Task A_session_recovered_after_an_idle_removal_keeps_its_hellos_tcp_transport_and_padding()
    {
        await using var vpnAdapter = new TestUdpServerVpnAdapter();
        using var accessManager = await TestHelper.CreateAccessManager();
        SetTcpTerms(accessManager.ServerConfig.SessionOptions, allowTcpPacket: false);
        await using var server = await TestHelper.CreateServer(accessManager, vpnAdapter: vpnAdapter);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        var session = (ClientSession)client.RequiredSession;

        // a configuration that turns each the other way: the live session still forwards its TCP
        SetTcpTerms(accessManager.ServerConfig.SessionOptions, allowTcpPacket: true);
        await Reconfigure(server, accessManager);
        await using (await OpenForwardedConnection(session, MockEps.TcpDataEndPoint1)) {
        }

        // the server lets the session go, as its idle removal does, and the client's next request recovers it
        await server.SessionManager.RemoveSession(server.GetSession(client), TestCt);
        await using (await OpenForwardedConnection(session, MockEps.TcpDataEndPoint1)) {
        }

        AssertTcpTerms(server.GetSession(client), allowTcpPacket: false);
    }

    [TestMethod]
    public async Task A_session_recovered_at_a_restart_keeps_its_hellos_tcp_transport_and_padding()
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        SetTcpTerms(fileAccessManagerOptions.SessionOptions, allowTcpPacket: true);
        await using var vpnAdapter1 = new TestUdpServerVpnAdapter();
        using var accessManager1 = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server1 = await TestHelper.CreateServer(accessManager1, vpnAdapter: vpnAdapter1);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server1),
            vpnAdapter: new TestNullVpnAdapter());

        // the server restarts with a configuration that turns each the other way, and recovers the session at its start
        await server1.DisposeAsync();
        accessManager1.Dispose();
        using var accessManager2 =
            await TestHelper.CreateAccessManager(fileAccessManagerOptions, accessManager1.StoragePath);

        SetTcpTerms(accessManager2.ServerConfig.SessionOptions, allowTcpPacket: false);
        await using var vpnAdapter2 = new TestUdpServerVpnAdapter();
        await using var server2 = await TestHelper.CreateServer(accessManager2, vpnAdapter: vpnAdapter2);

        var recoveredSession = server2.SessionManager.GetSessionById(client.SessionId);
        Assert.IsNotNull(recoveredSession);
        AssertTcpTerms(recoveredSession, allowTcpPacket: true);
    }

    // A record written before the hello's terms were kept took its configuration's terms at a restart's recovery, and
    // stayed without them: the next restart, under another configuration, chose again, though the client went on as the
    // first one had it
    [TestMethod]
    public async Task A_record_without_its_hellos_terms_keeps_those_its_first_restart_chose()
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        await using var vpnAdapter = new TestUdpServerVpnAdapter();
        using var accessManager = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server = await TestHelper.CreateServer(accessManager, vpnAdapter: vpnAdapter);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        // the server stops, and its record of the session is one written before the terms were kept
        await server.DisposeAsync();
        accessManager.Dispose();
        RemoveHelloTerms(client.SessionId);

        // a restart recovers the session with its configuration's terms, and the next, under the other ones, keeps them
        var firstRecovered = await RecoverAtRestart(fileAccessManagerOptions, accessManager.StoragePath,
            client.SessionId, allowTcpPacket: true);

        AssertTcpTerms(firstRecovered, allowTcpPacket: true);
        var secondRecovered = await RecoverAtRestart(fileAccessManagerOptions, accessManager.StoragePath,
            client.SessionId, allowTcpPacket: false);

        AssertTcpTerms(secondRecovered, allowTcpPacket: true);
    }

    // A restarted server's recovery skipped each session listed, as one a run a cancel ended had recovered: one an idle
    // removal had stopped since, still open, stayed stopped
    [TestMethod]
    public async Task A_restarted_servers_recovery_replaces_a_listed_session_an_idle_removal_stopped()
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        using var accessManager1 = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server1 = await TestHelper.CreateServer(accessManager1);
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server1),
            vpnAdapter: new TestNullVpnAdapter());

        var request = CreateStatusRequest(server1.GetSession(client));

        // the server restarts; before its start's recovery, a request lists the session and an idle removal stops it
        await server1.DisposeAsync();
        accessManager1.Dispose();
        using var accessManager2 =
            await TestHelper.CreateAccessManager(fileAccessManagerOptions, accessManager1.StoragePath);

        await using var server2 = await TestHelper.CreateServer(accessManager2, autoStart: false);
        var stoppedSession = await server2.SessionManager.GetSession(request, RequestEndPoints, TestCt);
        server2.SessionManager.DisposeSession(stoppedSession);

        // the start's recovery replaces it
        await server2.Start(TestCt);
        var recoveredSession = server2.SessionManager.GetSessionById(client.SessionId);
        Assert.IsNotNull(recoveredSession);
        Assert.AreNotSame(stoppedSession, recoveredSession);
        Assert.IsFalse(recoveredSession.IsDisposed);
    }

    // A session made once the manager's quick close had run its loop was listed all the same, and never closed
    [TestMethod]
    public async Task A_closed_session_manager_lists_no_recovered_session()
    {
        await using var server = await TestHelper.CreateServer();
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server),
            vpnAdapter: new TestNullVpnAdapter());

        // the server lets the session go, as its idle removal does, and its manager closes
        var session = server.GetSession(client);
        await server.SessionManager.RemoveSession(session, TestCt);
        server.SessionManager.Dispose();

        // a request that comes after the close recovers nothing
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            server.SessionManager.GetSession(CreateStatusRequest(session), RequestEndPoints, TestCt));

        Assert.IsNull(server.SessionManager.GetSessionById(session.SessionId));
    }

    // a policy reads its tracking options at each track line, and the configuration's object is its owner's to change
    [TestMethod]
    public void A_policy_keeps_the_tracking_options_it_was_built_with()
    {
        var trackingOptions = new TrackingOptions { TrackDestinationPort = true };
        using var netFilter = new NetFilter();
        var policy = new SessionPolicy(netFilter, new NetFilterOptions(), new SessionOptions(), trackingOptions);

        trackingOptions.TrackDestinationPort = false;
        Assert.IsTrue(policy.TrackingOptions.TrackDestinationPortValue);
    }

    [TestMethod]
    public void A_rate_limiter_takes_a_new_limit_in_the_window_under_way()
    {
        // a window longer than any uptime, so the test cannot span a window's turn
        var windowRateLimiter = new WindowRateLimiter(2, TimeSpan.FromDays(100_000));
        Assert.IsTrue(windowRateLimiter.TryAcquire());
        Assert.IsTrue(windowRateLimiter.TryAcquire());
        Assert.IsFalse(windowRateLimiter.TryAcquire());

        // the same limit again buys no fresh burst, a higher one passes the difference, and a lower one holds at once
        windowRateLimiter.MaxCount = 2;
        Assert.IsFalse(windowRateLimiter.TryAcquire());
        windowRateLimiter.MaxCount = 3;
        Assert.IsTrue(windowRateLimiter.TryAcquire());
        Assert.IsFalse(windowRateLimiter.TryAcquire());
        windowRateLimiter.MaxCount = 1;
        Assert.IsFalse(windowRateLimiter.TryAcquire());
    }

    [TestMethod]
    public void The_same_limits_again_leave_a_net_protectors_spent_budgets_spent()
    {
        // a second's budget, spent; a check that spans a second's turn has two budgets, so it is tried again
        while (true) {
            using var netProtector = new NetProtector(CreateNetProtectorOptions(), new LogScope(),
                new TestNetProtectorCallbacks());

            var windowIndex = Environment.TickCount64 / 1000;
            Assert.IsTrue(netProtector.TryAcquireTcpConnect());
            Assert.IsTrue(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.1:80").ToValue()));
            Assert.IsFalse(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.2:80").ToValue()));

            netProtector.ApplyOptions(CreateNetProtectorOptions());
            var tcpConnectPassed = netProtector.TryAcquireTcpConnect();
            var netScanPassed = netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.3:80").ToValue());
            if (Environment.TickCount64 / 1000 != windowIndex)
                continue;

            Assert.IsFalse(tcpConnectPassed);
            Assert.IsFalse(netScanPassed);
            return;
        }
    }

    // A changed NetScan limit started the count afresh, so a scanner over the old limit had a fresh burst at once
    [TestMethod]
    public void A_changed_net_scan_limit_keeps_the_endpoints_counted()
    {
        using var netProtector = new NetProtector(CreateNetProtectorOptions(netScanLimit: 2), new LogScope(),
            new TestNetProtectorCallbacks());

        Assert.IsTrue(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.1:80").ToValue()));
        Assert.IsTrue(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.2:80").ToValue()));

        // a lower limit holds at once over the two counted, and a higher one passes the difference
        netProtector.ApplyOptions(CreateNetProtectorOptions(netScanLimit: 1));
        Assert.IsFalse(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.3:80").ToValue()));
        netProtector.ApplyOptions(CreateNetProtectorOptions(netScanLimit: 4));
        Assert.IsTrue(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.4:80").ToValue()));
        Assert.IsFalse(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.5:80").ToValue()));

        // a changed timeout starts afresh
        netProtector.ApplyOptions(CreateNetProtectorOptions(netScanLimit: 1, netScanTimeout: TimeSpan.FromHours(2)));
        Assert.IsTrue(netProtector.VerifyNetScan(IPEndPoint.Parse("10.10.10.6:80").ToValue()));
    }

    // one TCP connect a second, and one endpoint of a network unless given
    private static NetProtectorOptions CreateNetProtectorOptions(int netScanLimit = 1, TimeSpan? netScanTimeout = null)
    {
        return new NetProtectorOptions {
            MaxUdpDnsPacketsPerSecond = 1000,
            MaxTcpConnectsPerSecond = 1,
            NetScanLimit = netScanLimit,
            NetScanTimeout = netScanTimeout ?? TimeSpan.FromHours(1),
            BlockBitTorrent = false
        };
    }

    // TCP as packets alone and unpadded, or by forwarding alone and padded
    private static void SetTcpTerms(SessionOptions sessionOptions, bool allowTcpPacket)
    {
        sessionOptions.AllowTcpPacket = allowTcpPacket;
        sessionOptions.AllowTcpForwarding = !allowTcpPacket;
        sessionOptions.StartPadding = !allowTcpPacket;
    }

    private static void AssertTcpTerms(Session session, bool allowTcpPacket)
    {
        Assert.AreEqual(allowTcpPacket, session.AllowTcpPacket);
        Assert.AreEqual(!allowTcpPacket, session.AllowTcpForwarding);
        Assert.AreEqual(!allowTcpPacket, session.StartPadding);
    }

    // rewrites a session's record as one written before the hello's terms were kept
    private void RemoveHelloTerms(ulong sessionId)
    {
        var recordPath = Path.Combine(TestHelper.WorkingPath, "sessions", $"{sessionId}.session");
        var record = JsonSerializer.Deserialize<SessionLocalData>(File.ReadAllText(recordPath)) ??
                     throw new InvalidOperationException("The session's record is empty.");

        File.WriteAllText(recordPath, JsonSerializer.Serialize(new SessionLocalData {
            SessionId = record.SessionId,
            ProtocolVersion = record.ProtocolVersion,
            VirtualIps = record.VirtualIps
        }));
    }

    // the session as a restart under the terms given recovers it at its start; the server stops again after
    private async Task<Session> RecoverAtRestart(FileAccessManagerOptions fileAccessManagerOptions,
        string accessManagerStoragePath, ulong sessionId, bool allowTcpPacket)
    {
        using var accessManager =
            await TestHelper.CreateAccessManager(fileAccessManagerOptions, accessManagerStoragePath);

        SetTcpTerms(accessManager.ServerConfig.SessionOptions, allowTcpPacket);
        await using var vpnAdapter = new TestUdpServerVpnAdapter();
        await using var server = await TestHelper.CreateServer(accessManager, vpnAdapter: vpnAdapter);
        return server.SessionManager.GetSessionById(sessionId) ??
               throw new InvalidOperationException("The restart did not recover the session.");
    }

    private static IPEndPointPair RequestEndPoints =>
        new(IPEndPoint.Parse("127.0.0.1:443"), IPEndPoint.Parse("127.0.0.2:5000"));

    private static SessionStatusRequest CreateStatusRequest(Session session)
    {
        return new SessionStatusRequest {
            RequestId = UniqueIdFactory.Create(),
            SessionId = session.SessionId,
            SessionKey = session.SessionKey
        };
    }

    // the server takes the access manager's configuration as it is now, as it does when its status brings a new code
    private async Task Reconfigure(VpnHoodServer server, TestAccessManager accessManager)
    {
        var configCode = Guid.NewGuid().ToString();
        accessManager.ServerConfig.ConfigCode = configCode;
        await AssertEqualsWait(configCode, async () => {
            await server.ConfigureAndSendStatus(TestCt);
            return accessManager.LastServerStatus?.ConfigCode;
        }, timeout: 30_000);
    }

    private Task<ConnectorRequestResult<SessionResponse>> OpenForwardedConnection(ClientSession session,
        IPEndPoint destinationEndPoint)
    {
        var request = new TcpForwardingChannelRequest {
            RequestId = UniqueIdFactory.Create(),
            SessionId = session.Config.SessionId,
            SessionKey = session.Config.SessionKey,
            DestinationEndPoint = destinationEndPoint
        };

        return session.SendRequest<SessionResponse>(request, TestCt);
    }

    // whether the echo server's answer to the datagram comes back within two seconds
    private async Task<bool> IsEchoed(UdpClient udpClient, IPEndPoint udpEndPoint, ReadOnlyMemory<byte> datagram)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
        await udpClient.SendAsync(datagram, udpEndPoint, timeoutCts.Token);
        try {
            var result = await udpClient.ReceiveAsync(timeoutCts.Token);
            return datagram.Span.SequenceEqual(result.Buffer);
        }
        catch (OperationCanceledException) when (!TestCt.IsCancellationRequested) {
            return false;
        }
    }

    // true where the stream ends within a few seconds, by its end or an error; a read that waits that long finds it open
    private async Task<bool> IsEnded(Stream stream)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        try {
            return await stream.ReadAsync(new byte[1], timeoutCts.Token) == 0;
        }
        catch (OperationCanceledException) when (!TestCt.IsCancellationRequested) {
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            return true;
        }
    }
}
