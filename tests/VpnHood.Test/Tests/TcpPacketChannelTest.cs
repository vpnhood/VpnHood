using System.Net;
using System.Net.Sockets;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Core.Tunneling.DatagramMessaging;

namespace VpnHood.Test.Tests;

[TestClass]
public class TcpPacketChannelTest : TestBase
{
    [TestMethod]
    public void DatagramMessages()
    {
        var ipPacket = PacketMessageHandler.CreateMessage(new ClosePacketMessage());
        Assert.IsTrue(PacketMessageHandler.IsPacketMessage(ipPacket));

        var message = PacketMessageHandler.ReadMessage(ipPacket);
        Assert.IsTrue(message is ClosePacketMessage);
    }

    [TestMethod]
    public async Task AutoCloseChannel()
    {
        // create server tcp listener
        var tcpEndPoint = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback);
        var tcpListener = new TcpListener(tcpEndPoint);
        tcpListener.Start();
        var listenerTask = tcpListener.AcceptTcpClientAsync(TestCt).AsTask();

        // create tcp client and connect
        using var tcpClient = new TcpClient();
        var connectTask = tcpClient.ConnectAsync(tcpEndPoint, TestCt).AsTask();
        await Task.WhenAll(listenerTask, connectTask);

        // create server channel
        var serverTcpClient = await listenerTask;
        await using var serverStream = new TcpStreamConnection(serverTcpClient, connectionName: "tunnel", isServer: true);
        await using var serverChannel = new StreamPacketChannel(new StreamPacketChannelOptions {
            RequestTime = DateTime.UtcNow,
            StreamConnection = serverStream,
            Blocking = false,
            AutoDisposePackets = true,
            Lifespan = null,
            ChannelId = Guid.NewGuid().ToString(),
            TrafficMeter = new TrafficMeter()
        });

        using var serverTunnel = new Tunnel(TestHelper.CreateTunnelOptions());
        serverTunnel.AddChannel(serverChannel);
        IpPacket? lastServerReceivedPacket = null;
        serverTunnel.PacketReceived += (_, ipPacket) => { lastServerReceivedPacket = ipPacket; };

        // create client channel
        await using var connection = new TcpStreamConnection(tcpClient, connectionName: "tunnel", isServer: false);
        await using var clientChannel = new StreamPacketChannel(new StreamPacketChannelOptions {
            RequestTime = DateTime.UtcNow,
            StreamConnection = connection,
            AutoDisposePackets = true,
            Lifespan = TimeSpan.FromMilliseconds(1000),
            Blocking = false,
            ChannelId = Guid.NewGuid().ToString(),
            TrafficMeter = new TrafficMeter()
        });

        using var clientTunnel = new Tunnel(TestHelper.CreateTunnelOptions());
        clientTunnel.AddChannel(clientChannel);

        // -------
        // Check sending packet to server
        // ------
        using var testPacket =
            PacketBuilder.BuildUdp(IPEndPoint.Parse("1.1.1.1:1"), IPEndPoint.Parse("1.1.1.1:2"), [1, 2, 3]);
        clientTunnel.SendPacketQueued(testPacket.Clone());
        await VhTestUtil.AssertEqualsWait(true, () =>
            lastServerReceivedPacket != null &&
            testPacket.Buffer.Span.SequenceEqual(lastServerReceivedPacket.Buffer.Span), cancellationToken: TestCt);
        await VhTestUtil.AssertEqualsWait(0, () => clientTunnel.PacketChannelCount, cancellationToken: TestCt);
        await VhTestUtil.AssertEqualsWait(0, () => serverTunnel.PacketChannelCount, cancellationToken: TestCt);
    }
}