using System.Diagnostics;
using System.Net.Quic;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Dom;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

// QUIC that does not reach the server, as on a network that blocks UDP, while TCP does: the session takes TCP, and QUIC
// again once a handshake gets through. It stayed connected on QUIC with nothing going through, as a server whose
// provider drops UDP showed
[TestClass]
public class QuicFallbackTest : TestBase
{
    [TestMethod]
    public async Task A_session_takes_TCP_where_QUIC_does_not_reach_its_server_and_QUIC_where_it_does_again()
    {
        RequireQuic();
        var socketFactory = new QuicBlockingSocketFactory { FailQuicConnects = true };
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);
        var client = clientServerDom.Client;

        // the tunnel carries both kinds of traffic, on TCP, and QUIC stays the protocol asked for
        await TestHelper.Test_Https();
        await TestHelper.Test_UdpEcho();
        Assert.AreEqual(ChannelProtocol.Tcp, client.RequiredSession.Status.ChannelProtocol);
        Assert.AreEqual(ChannelProtocol.Quic, client.ChannelProtocol);
        Assert.IsTrue(client.RequiredSession.Status.IsQuicUnreachable);
        Assert.IsGreaterThan(0, socketFactory.FailedQuicConnectCount);
        Assert.AreEqual(ClientState.Connected, client.State);

        // a network that carries QUIC: the handshake the change tries gets through, and the channels go on QUIC
        socketFactory.FailQuicConnects = false;
        clientServerDom.ClientVpnAdapter.SimulatePrimaryNetworkChange();
        await VhTestUtil.AssertEqualsWait(ChannelProtocol.Quic,
            () => client.RequiredSession.Status.ChannelProtocol, cancellationToken: TestCt);
        Assert.IsFalse(client.RequiredSession.Status.IsQuicUnreachable);
        await AssertPacketChannel(client);
        await AssertQuicCarriesRequests(client, socketFactory);

        await TestHelper.Test_Https();
        await TestHelper.Test_UdpEcho();
    }

    // a mark that one failed handshake made where QUIC works, as after an outage, is taken back by the handshake tried
    // at once, without a network change
    [TestMethod]
    public async Task A_mark_that_QUIC_does_not_bear_out_is_taken_back_at_once()
    {
        RequireQuic();
        var socketFactory = new QuicBlockingSocketFactory { FailNextQuicConnects = 1 };
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);
        var client = clientServerDom.Client;

        await VhTestUtil.AssertEqualsWait(ChannelProtocol.Quic,
            () => client.RequiredSession.Status.ChannelProtocol, cancellationToken: TestCt);
        await AssertPacketChannel(client);
        await AssertQuicCarriesRequests(client, socketFactory);
        await TestHelper.Test_Https();
        await TestHelper.Test_UdpEcho();
        Assert.AreEqual(1, socketFactory.FailedQuicConnectCount);
    }

    // a network change keeps the mark and tries a handshake beside the traffic: where QUIC still does not get through,
    // the channel comes up on TCP at once, with no wait for QUIC's limit
    [TestMethod]
    public async Task A_network_change_keeps_the_session_on_TCP_without_a_wait_for_QUIC()
    {
        RequireQuic();
        var socketFactory = new QuicBlockingSocketFactory { FailQuicConnects = true };
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);
        var client = clientServerDom.Client;
        await TestHelper.Test_Https();
        Assert.AreEqual(ChannelProtocol.Tcp, client.RequiredSession.Status.ChannelProtocol);

        // QUIC now waits for good, as where UDP is dropped: a channel made on it would wait out the 10 seconds
        socketFactory.FailQuicConnects = false;
        socketFactory.HoldQuicConnects = true;
        var changeTime = Stopwatch.GetTimestamp();
        clientServerDom.ClientVpnAdapter.SimulatePrimaryNetworkChange();
        await AssertPacketChannel(client);
        Assert.IsLessThan(TimeSpan.FromSeconds(5), Stopwatch.GetElapsedTime(changeTime));
        Assert.AreEqual(ChannelProtocol.Tcp, client.RequiredSession.Status.ChannelProtocol);
        await TestHelper.Test_Https();
        await VhTestUtil.AssertEqualsWait(true, () => socketFactory.HeldQuicConnectCount > 0, cancellationToken: TestCt);
    }

    // a QUIC connect that nothing answers, as on a platform whose QUIC waits for good where UDP is dropped, ends at
    // the client's limit, early enough for TCP to take its place within the request's own time
    [TestMethod]
    public async Task A_QUIC_connect_that_nothing_answers_ends_at_its_limit()
    {
        RequireQuic();
        var socketFactory = new QuicBlockingSocketFactory { HoldQuicConnects = true };
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        clientOption.Transport.QuicConnectTimeout = TimeSpan.FromSeconds(1);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);

        await TestHelper.Test_Https();
        await TestHelper.Test_UdpEcho();
        Assert.AreEqual(ChannelProtocol.Tcp, clientServerDom.Client.RequiredSession.Status.ChannelProtocol);
        Assert.IsGreaterThan(0, socketFactory.HeldQuicConnectCount);

        // the client's limit, not the default's 10 seconds
        Assert.IsLessThan(TimeSpan.FromSeconds(5), socketFactory.LastQuicHoldTime ?? TimeSpan.MaxValue);
    }

    // a QUIC failure met on the old network marks nothing on the new one: the network changed while the TCP that took
    // its request's place connected
    [TestMethod]
    public async Task A_QUIC_failure_from_the_old_network_marks_nothing_on_the_new_one()
    {
        RequireQuic();
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var socketFactory = new QuicBlockingSocketFactory();
        var signer = QuicRequestRecoveryTest.CreateSigner(token);
        await using var sender = new RequestSender(
            QuicRequestRecoveryTest.CreateConnector(server, token, signer, socketFactory, useWebSocket: false), signer);
        var session = await QuicRequestRecoveryTest.CreateSession(sender, token, TestCt);
        sender.ConnectorService.UseQuic = true;

        // the request's QUIC fails, and its TCP waits while the network changes; on a thread of its own, as the wait
        // blocks its thread
        socketFactory.FailQuicConnects = true;
        socketFactory.HoldTcpConnects();
        try {
            var request = Task.Run(() => QuicRequestRecoveryTest.SendStatus(sender, session, TestCt), TestCt);
            await VhTestUtil.AssertEqualsWait(true, () => socketFactory.HeldTcpConnectCount > 0,
                cancellationToken: TestCt);
            sender.ConnectorService.DropConnections();
            socketFactory.ReleaseTcpConnects();
            await request;
        }
        finally {
            socketFactory.ReleaseTcpConnects();
        }

        Assert.IsFalse(sender.ConnectorService.IsQuicUnreachable);
    }

    // QUIC and TCP failing alike is a network that is down, not one that blocks QUIC: QUIC stays, and carries the
    // requests once the network is back
    [TestMethod]
    public async Task QUIC_stays_where_TCP_does_not_reach_the_server_either()
    {
        RequireQuic();
        var socketFactory = new QuicBlockingSocketFactory();
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        clientOption.Transport.QuicConnectTimeout = TimeSpan.FromSeconds(2);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);
        var client = clientServerDom.Client;
        await TestHelper.Test_UdpEcho();
        Assert.AreEqual(ChannelProtocol.Quic, client.RequiredSession.Status.ChannelProtocol);

        // the network goes down: the channel the change asks for fails on QUIC, then on TCP
        socketFactory.FailQuicConnects = true;
        socketFactory.FailTcpConnects = true;
        clientServerDom.ClientVpnAdapter.SimulatePrimaryNetworkChange();
        await VhTestUtil.AssertEqualsWait(true,
            () => socketFactory.FailedQuicConnectCount > 0 && socketFactory.FailedTcpConnectCount > 0,
            cancellationToken: TestCt);
        Assert.AreEqual(ChannelProtocol.Quic, client.RequiredSession.Status.ChannelProtocol);

        // the network is back: the requests take QUIC again, once the moment after the failed handshake, when they take
        // TCP at once, has passed
        var quicConnectCount = socketFactory.QuicConnectCount;
        socketFactory.FailQuicConnects = false;
        socketFactory.FailTcpConnects = false;
        await VhTestUtil.AssertEqualsWait(true, async () => {
            await VhInvoker.TryInvokeAsync("ask the server", LogLevel.Debug,
                () => client.UpdateSessionStatus(TestCt));
            return socketFactory.QuicConnectCount > quicConnectCount;
        }, timeout: 30_000, cancellationToken: TestCt);

        // the channel's own tries wait out their backoff from the failures
        await AssertPacketChannel(client, timeout: 30_000);
        await TestHelper.Test_UdpEcho();
        Assert.AreEqual(ChannelProtocol.Quic, client.RequiredSession.Status.ChannelProtocol);
    }

    private static void RequireQuic()
    {
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
            Assert.Inconclusive("QUIC is not supported on this platform.");
    }

    // a stream opened on QUIC, as a request makes, not the probe's handshake alone
    private async Task AssertQuicCarriesRequests(VpnHoodClient client, QuicBlockingSocketFactory socketFactory)
    {
        var quicStreamOpenCount = Volatile.Read(ref socketFactory.QuicStreamOpenCount);
        await VhTestUtil.AssertEqualsWait(true, async () => {
            await VhInvoker.TryInvokeAsync("ask the server", LogLevel.Debug, () => client.UpdateSessionStatus(TestCt));
            return Volatile.Read(ref socketFactory.QuicStreamOpenCount) > quicStreamOpenCount;
        }, cancellationToken: TestCt);
    }

    // a packet channel up, with UDP echoes to ask for it
    private async Task AssertPacketChannel(VpnHoodClient client, int timeout = 5000)
    {
        await VhTestUtil.AssertEqualsWait(true, async () => {
            await VhInvoker.TryInvokeAsync("try a UDP echo", LogLevel.Debug,
                () => TestHelper.Test_UdpEcho(timeout: TimeSpan.FromMilliseconds(500)));
            return client.RequiredSession.Status.ActivePacketChannelCount > 0;
        }, timeout: timeout, cancellationToken: TestCt);
    }
}
