using System.Net.Quic;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Test.Dom;
using VpnHood.Test.Providers;
// ReSharper disable ShortLivedHttpClient

namespace VpnHood.Test.Tests;

[TestClass]
public class ClientTunnelTest : TestBase
{
    [TestMethod]
    public async Task TcpChannel()
    {
        await using var clientServerDom = await ClientServerDom.Create(TestHelper);
        await AssertTunnel(clientServerDom);
    }

    [TestMethod]
    public async Task UdpChannel()
    {
        VhLogger.MinLogLevel = LogLevel.Trace;
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Udp);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper, clientOption);

        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Test: Testing by UdpChannel.");
        Assert.AreEqual(ChannelProtocol.Udp, clientServerDom.Client.ChannelProtocol);
        await AssertTunnel(clientServerDom);
    }

    [TestMethod]
    public async Task QuicChannel()
    {
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
            Assert.Inconclusive("QUIC is not supported on this platform.");

        VhLogger.MinLogLevel = LogLevel.Trace;
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper, clientOption);

        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Test: Testing by QuicChannel.");
        Assert.AreEqual(ChannelProtocol.Quic, clientServerDom.Client.ChannelProtocol);
        await AssertTunnel(clientServerDom);
    }


    [TestMethod]
    public async Task UdpChannel_Switch()
    {
        VhLogger.MinLogLevel = LogLevel.Trace;
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Udp);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper, clientOption);

        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Testing by UdpChannel.");
        Assert.AreEqual(ChannelProtocol.Udp, clientServerDom.Client.ChannelProtocol);
        await AssertTunnel(clientServerDom);

        // switch to tcp
        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Switch to TCP PacketChannel.");
        clientServerDom.Client.ChannelProtocol = ChannelProtocol.Tcp;
        await VhTestUtil.AssertEqualsWait(true,
            () => clientServerDom.Client.RequiredSession.Status.ActivePacketChannelCount > 0,
            cancellationToken: TestCt);

        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Checking Tunnel using TCP PacketChannels.");
        await AssertTunnel(clientServerDom);
        await VhTestUtil.AssertEqualsWait(ChannelProtocol.Tcp,
            () => clientServerDom.Client.RequiredSession.Status.ChannelProtocol,
            cancellationToken: TestCt);

        Assert.AreEqual(ChannelProtocol.Tcp, clientServerDom.Client.ChannelProtocol);
        Assert.IsTrue(clientServerDom.Client.RequiredSession.Status.IsTcpForwarding);

        // switch back to udp
        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Switch back to UdpChannel.");
        clientServerDom.Client.ChannelProtocol = ChannelProtocol.Udp;
        await VhTestUtil.AssertEqualsWait(true,
            () => clientServerDom.Client.RequiredSession.Status.ActivePacketChannelCount > 0,
            cancellationToken: TestCt);

        await AssertTunnel(clientServerDom);
        await VhTestUtil.AssertEqualsWait(ChannelProtocol.Udp,
            () => clientServerDom.Client.RequiredSession.Status.ChannelProtocol,
            cancellationToken: TestCt);

        Assert.AreEqual(ChannelProtocol.Udp, clientServerDom.Client.ChannelProtocol);
        Assert.IsTrue(clientServerDom.Client.RequiredSession.Status.IsTcpForwarding);
    }

    [TestMethod]
    public async Task TcpChannel_MultiChannel()
    {
        var clientOption = TestHelper.CreateClientOptions();
        clientOption.MinPacketChannelTimespan = TimeSpan.FromMilliseconds(500);
        clientOption.MaxPacketChannelTimespan = TimeSpan.FromMilliseconds(500);
        clientOption.Transport.MaxPacketChannelCount = 1;
        await using var clientServerDom = await ClientServerDom.Create(TestHelper, clientOption);
        await VhTestUtil.AssertEqualsWait(true, async () => {
            await VhInvoker.TryInvokeAsync("try a UDP echo", LogLevel.Debug,
                () => TestHelper.Test_UdpEcho(timeout: TimeSpan.FromMilliseconds(500))); // just try transfer
            return clientServerDom.Client.RequiredSession.Status.SessionPacketChannelCount >= 3;
        }, timeout: 6000, cancellationToken: TestCt);
    }


    // A channel's age limit was drawn in whole seconds, so one under a second was 0, and the channel closed at its first
    // check. It is drawn by ticks
    [TestMethod]
    public void A_packet_channel_life_under_a_second_is_kept()
    {
        Assert.AreEqual(TimeSpan.FromMilliseconds(500),
            ClientSession.DrawPacketChannelLifespan(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500)));

        var lifespan = ClientSession.DrawPacketChannelLifespan(TimeSpan.FromMilliseconds(200),
            TimeSpan.FromMilliseconds(800));

        Assert.IsTrue(lifespan >= TimeSpan.FromMilliseconds(200) && lifespan < TimeSpan.FromMilliseconds(800),
            $"The life drawn: {lifespan}");
    }

    [TestMethod]
    [DataRow(ChannelProtocol.Tcp)]
    [DataRow(ChannelProtocol.Udp)]
    [DataRow(ChannelProtocol.Quic)]
    public async Task A_network_change_replaces_the_tunnels_connections(ChannelProtocol channelProtocol)
    {
        if (channelProtocol == ChannelProtocol.Quic && (!QuicListener.IsSupported || !QuicConnection.IsSupported))
            Assert.Inconclusive("QUIC is not supported on this platform.");

        var clientOption = TestHelper.CreateClientOptions(channelProtocol: channelProtocol);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper, clientOption);
        await AssertValidUdp(clientServerDom);
        await AssertValidTcp(clientServerDom);
        var createdChannelCount = clientServerDom.Client.RequiredSession.Status.SessionPacketChannelCount;

        clientServerDom.ClientVpnAdapter.SimulatePrimaryNetworkChange();

        // a packet sent before the new channel is up is lost, as on a real network change
        await VhTestUtil.AssertEqualsWait(true,
            () => clientServerDom.Client.RequiredSession.Status.ActivePacketChannelCount > 0,
            cancellationToken: TestCt);

        // both kinds of traffic again, on connections made after the change: TCP by the forwarding channels
        await AssertValidUdp(clientServerDom);
        await AssertValidTcp(clientServerDom);
        if (channelProtocol == ChannelProtocol.Tcp)
            Assert.IsGreaterThan(createdChannelCount, clientServerDom.Client.RequiredSession.Status.SessionPacketChannelCount);
        Assert.AreEqual(ClientState.Connected, clientServerDom.Client.State);
    }

    [TestMethod]
    public async Task A_network_change_cuts_off_a_channel_still_connecting_on_the_old_network()
    {
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
            Assert.Inconclusive("QUIC is not supported on this platform.");

        // a connect timeout the test would never wait out
        var socketFactory = new QuicConnectHoldingSocketFactory();
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        clientOption.Transport.TcpConnectTimeout = TimeSpan.FromSeconds(60);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);
        await AssertValidUdp(clientServerDom);

        // the first change's channel cannot connect: the host has gone on to another network
        socketFactory.HoldConnects = true;
        clientServerDom.ClientVpnAdapter.SimulatePrimaryNetworkChange();
        await VhTestUtil.AssertEqualsWait(true, () => socketFactory.HeldConnectCount > 0, cancellationToken: TestCt);

        // that network's change cuts the connect off, and its own channel comes up at once
        socketFactory.HoldConnects = false;
        clientServerDom.ClientVpnAdapter.SimulatePrimaryNetworkChange();
        await VhTestUtil.AssertEqualsWait(true,
            () => clientServerDom.Client.RequiredSession.Status.ActivePacketChannelCount > 0,
            cancellationToken: TestCt);
        await AssertValidUdp(clientServerDom);
        Assert.AreEqual(ClientState.Connected, clientServerDom.Client.State);
    }

    // A pause's start ends the session when the network has the other IP version alone: no wait would reach the
    // server's address. A network with neither version, or with the server's, keeps it waiting: the server that
    // does not answer may come back.
    [TestMethod]
    [DataRow(false, true, true)]
    [DataRow(true, true, false)]
    [DataRow(false, false, false)]
    public async Task A_network_without_the_servers_ip_version_ends_the_session_at_its_pause(
        bool networkHasServerIpVersion, bool networkHasOtherIpVersion, bool isEnded)
    {
        var clientOption = TestHelper.CreateClientOptions();
        clientOption.Transport.UnstableTimeout = TimeSpan.FromSeconds(1);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper, clientOption);
        var client = clientServerDom.Client;

        var serverIpVersion = ((ClientSession)client.RequiredSession).VpnEndPoint.TcpEndPoint.IpVersion();
        var networkIpVersions = new List<IpVersion>();
        if (networkHasServerIpVersion) networkIpVersions.Add(serverIpVersion);
        if (networkHasOtherIpVersion) networkIpVersions.Add(serverIpVersion == IpVersion.IPv4 ? IpVersion.IPv6 : IpVersion.IPv4);
        clientServerDom.ClientVpnAdapter.NetworkIpVersions = networkIpVersions;
        await clientServerDom.Server.DisposeAsync();

        // the session's requests fail until it pauses, a minute in real life
        var expectedState = isEnded ? ClientState.Disposed : ClientState.Waiting;
        await VhTestUtil.AssertEqualsWait(expectedState, async () => {
            await VhInvoker.TryInvokeAsync("ask the server that is gone", LogLevel.Debug,
                () => client.UpdateSessionStatus(TestCt));
            return client.State;
        }, timeout: 15_000, cancellationToken: TestCt);

        Assert.AreEqual(isEnded, client.LastException is ServerIpVersionUnsupportedException);
    }

    // a sync dispose leaves the session's QUIC connections to close in the background: a close may wait for its peer
    [TestMethod]
    public async Task A_sync_client_dispose_does_not_wait_for_its_quic_connections_to_close()
    {
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
            Assert.Inconclusive("QUIC is not supported on this platform.");

        var socketFactory = new QuicCloseHoldingSocketFactory();
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Quic);
        await using var clientServerDom =
            await ClientServerDom.Create(TestHelper, clientOption, clientSocketFactory: socketFactory);
        try {
            await AssertValidUdp(clientServerDom);

            socketFactory.HoldCloses = true;
            await Task.Run(clientServerDom.Client.Dispose, TestCt).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            await VhTestUtil.AssertEqualsWait(true, () => socketFactory.HeldCloseCount > 0, cancellationToken: TestCt);
        }
        finally {
            socketFactory.ReleaseCloses();
        }
    }

    private async Task AssertInvalidTcpRequest(ClientServerDom clientServer)
    {
        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: Invalid Https request.");
        using var httpClient = new HttpClient();

        // HttpsBlockedUri is faster than HttpsRefusedUri. 
        // In windows HttpsRefusedUri takes 2 seconds to return error
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            httpClient.GetStringAsync(MockEps.HttpBlockedServerUri, TestCt));

        Assert.AreEqual(HttpRequestError.SecureConnectionError, ex.HttpRequestError);
        Assert.AreEqual(ClientState.Unstable, clientServer.Client.State);

        // bring back to normal state
        await TestHelper.Test_Https();
        Assert.AreEqual(ClientState.Connected, clientServer.Client.State);
    }

    private async Task AssertValidTcp(ClientServerDom clientServer)
    {
        clientServer.Collect();

        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: Https");
        await TestHelper.Test_Https();

        await clientServer.AssertTransfer(minTunnelReceivedData: 2000);
    }

    private async Task AssertValidUdp(ClientServerDom clientServer)
    {
        clientServer.Collect();

        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: Udp");
        await TunnelState.Assert(() => TestHelper.Test_UdpEcho(), clientServer.Client, clientServer.Server);

        await clientServer.AssertTransfer();
    }

    private async Task AssertValidPingV4(ClientServerDom clientServer)
    {
        clientServer.Collect();

        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: Ping IPv4");
        await TunnelState.Assert(() => TestHelper.Test_Ping(ipAddress: MockEps.PingV4Address1),
            clientServer.Client, clientServer.Server);

        await clientServer.AssertTransfer();
    }

    private async Task AssertValidPingV6(ClientServerDom clientServer)
    {
        if (!await TestHelper.IsIpV6Supported())
            return;

        clientServer.Collect();

        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: Ping IPv6");
        await TunnelState.Assert(() => TestHelper.Test_Ping(ipAddress: MockEps.PingV6Address1),
            clientServer.Client, clientServer.Server);

        await clientServer.AssertTransfer();
    }

    private async Task AssertValidTcpData(ClientServerDom clientServer)
    {
        clientServer.Collect();

        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: TcpUpload");
        await TestHelper.Test_TcpUpload();

        await clientServer.AssertClientSent();
        await clientServer.AssertServerReceived();

        clientServer.Collect();

        VhLogger.Instance.LogInformation(GeneralEventId.Test, "Test: TcpDownload");
        await TestHelper.Test_TcpDownload();

        await clientServer.AssertClientReceived();
        await clientServer.AssertServerSent();
    }

    private async Task AssertTunnel(ClientServerDom clientServerDom)
    {
        await AssertValidTcp(clientServerDom);
        await AssertValidUdp(clientServerDom);
        await AssertValidPingV4(clientServerDom);
        await AssertValidPingV6(clientServerDom);
        await AssertValidTcpData(clientServerDom);
        await AssertInvalidTcpRequest(clientServerDom);
    }
}