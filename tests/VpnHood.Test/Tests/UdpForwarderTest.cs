using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling.Forwarding;

namespace VpnHood.Test.Tests;

[TestClass]
public class UdpForwarderTest : TestBase
{
    private class MyPacketForwarderCallbacks : IPacketForwarderCallbacks
    {
        // keep all packets, not just the last one; forwarders report their echoes in any
        // order, and a single "last packet" slot loses the awaited echo when another packet
        // arrives after it
        private readonly ConcurrentQueue<IpPacket> _receivedPackets = new();

        public void PacketReceived(object? sender, IpPacket ipPacket)
        {
            _receivedPackets.Enqueue(ipPacket);
        }

        public Task WaitForUdpPacket(IpPacket request, CancellationToken cancellationToken)
        {
            // the request is the test's own, as the pool disposes what it sent, so the test sends copies;
            // matching the payload makes each wait find its own echo even when an older packet with the
            // same address signature is already queued
            var requestUdp = request.ExtractUdp();

            return WaitForUdpPacket(p =>
                    p.DestinationAddress.Equals(request.SourceAddress) &&
                    p.SourceAddress.Equals(request.DestinationAddress) &&
                    p.ExtractUdp().DestinationPort == requestUdp.SourcePort &&
                    p.ExtractUdp().SourcePort == requestUdp.DestinationPort &&
                    p.ExtractUdp().Payload.Span.SequenceEqual(requestUdp.Payload.Span)
                , cancellationToken);
        }

        public async Task WaitForUdpPacket(Func<IpPacket, bool> checkFunc, CancellationToken cancellationToken)
        {
            const int timeoutMs = 5000;
            const int waitTime = 200;
            for (var elapsed = 0; elapsed < timeoutMs; elapsed += waitTime) {
                if (_receivedPackets.Any(checkFunc))
                    return;
                await Task.Delay(waitTime, cancellationToken);
            }

            throw new TimeoutException(
                $"The expected UDP packet was not received. " +
                $"ReceivedPackets: {string.Join(" | ", _receivedPackets)}");
        }

        public void OnConnectionRequested(IpProtocol protocolType, IpEndPointValue remoteEndPoint)
        {
        }

        public void OnConnectionEstablished(IpProtocol protocolType, 
            IpEndPointValue? localEndPoint,
            IpEndPointValue remoteEndPoint,
            bool isNewLocalEndPoint, bool isNewRemoteEndPoint)
        {
        }
    }


    [TestMethod]
    public async Task Multiple_EndPointEx()
    {
        var myPacketForwarderCallbacks = new MyPacketForwarderCallbacks();
        var forwarderPoolOptions = TestHelper.CreateUdpForwarderPoolOptions(myPacketForwarderCallbacks);
        var forwarderPool = new UdpForwarderPool(forwarderPoolOptions);
        forwarderPool.PacketReceived += myPacketForwarderCallbacks.PacketReceived;
        var udpEndPoint = TestHelper.WebServer.LocalEps.UdpEchoEndPoint1;
        var ipPacket = PacketBuilder.BuildUdp(IPEndPoint.Parse("127.0.0.2:2000"), udpEndPoint,
            Guid.NewGuid().ToByteArray());

        // Test
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        await myPacketForwarderCallbacks.WaitForUdpPacket(ipPacket, TestCt);
        Assert.AreEqual(1, forwarderPool.ClientCount);

        // -------------
        // Test
        // -------------
        ipPacket = PacketBuilder.BuildUdp(IPEndPoint.Parse("127.0.0.3:2000"), udpEndPoint,
            Guid.NewGuid().ToByteArray());
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        await myPacketForwarderCallbacks.WaitForUdpPacket(ipPacket, TestCt);
        Assert.AreEqual(2, forwarderPool.ClientCount,
            "New source with a same destination should create a new worker.");

        // -------------
        // Test
        // -------------
        udpEndPoint = TestHelper.WebServer.LocalEps.UdpEchoEndPoint2;
        ipPacket = PacketBuilder.BuildUdp(IPEndPoint.Parse("127.0.0.30:2000"),
            udpEndPoint, Guid.NewGuid().ToByteArray());
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        await myPacketForwarderCallbacks.WaitForUdpPacket(ipPacket, TestCt);
        Assert.AreEqual(2, forwarderPool.ClientCount,
            "New source with a new destination should not create a new worker.");

        // -------------
        // Test
        // -------------
        var udpEndPoint2 = TestHelper.WebServer.LocalEps.UdpEchoEndPoint1;
        ipPacket = PacketBuilder.BuildUdp(IPEndPoint.Parse("127.0.0.3:2000"), udpEndPoint2,
            Guid.NewGuid().ToByteArray());
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        await myPacketForwarderCallbacks.WaitForUdpPacket(ipPacket, TestCt);
        Assert.AreEqual(2, forwarderPool.ClientCount,
            "new destination should not create a worker.");

        // -------------
        // Test: timeout
        // -------------
        forwarderPoolOptions = TestHelper.CreateUdpForwarderPoolOptions(myPacketForwarderCallbacks);
        forwarderPoolOptions.UdpTimeout = TimeSpan.FromSeconds(1);
        forwarderPool = new UdpForwarderPool(forwarderPoolOptions);
        ipPacket = PacketBuilder.BuildUdp(IPEndPoint.Parse("127.0.0.2:2000"), udpEndPoint,
            Guid.NewGuid().ToByteArray());
        forwarderPool.PacketReceived += myPacketForwarderCallbacks.PacketReceived;
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        await myPacketForwarderCallbacks.WaitForUdpPacket(ipPacket, TestCt);
        Assert.AreEqual(1, forwarderPool.ClientCount);
        await VhTestUtil.AssertEqualsWait(0, () => forwarderPool.ClientCount, cancellationToken: TestCt);

        // test ip6
        udpEndPoint = TestHelper.WebServer.LocalEps.UdpEchoEndPoint1V6;
        ipPacket = PacketBuilder.BuildUdp(IPEndPoint.Parse("[::1]:2000"), udpEndPoint,
            Guid.NewGuid().ToByteArray());
        forwarderPool.SendPacketQueued(ipPacket.Clone());
        await myPacketForwarderCallbacks.WaitForUdpPacket(ipPacket, TestCt);
    }

    [TestMethod]
    public async Task Stray_packet_should_not_kill_worker_receive_loop()
    {
        var myPacketForwarderCallbacks = new MyPacketForwarderCallbacks();
        var forwarderPool = new UdpForwarderPool(TestHelper.CreateUdpForwarderPoolOptions(myPacketForwarderCallbacks));
        forwarderPool.PacketReceived += myPacketForwarderCallbacks.PacketReceived;

        // the test owns the remote peer, so it can see the worker's endpoint and reply on demand
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
        var sourceEndPoint = IPEndPoint.Parse("127.0.0.2:2000");

        // establish the flow and prove the reply path works
        forwarderPool.SendPacketQueued(PacketBuilder.BuildUdp(sourceEndPoint, peerEndPoint,
            Guid.NewGuid().ToByteArray()));
        var request = await peer.ReceiveAsync(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        await peer.SendAsync(request.Buffer, request.RemoteEndPoint, TestCt);
        await myPacketForwarderCallbacks.WaitForUdpPacket(p =>
            p.ExtractUdp().Payload.Span.SequenceEqual(request.Buffer), TestCt);

        // blast a stray datagram at the worker from a foreign socket; the worker must drop it
        // and keep receiving for the flows that share its socket
        using var stray = new UdpClient(AddressFamily.InterNetwork);
        await stray.SendAsync(Guid.NewGuid().ToByteArray(), request.RemoteEndPoint, TestCt);
        await Task.Delay(500, TestCt); // let the worker process the stray packet

        // the same flow must still receive replies
        forwarderPool.SendPacketQueued(PacketBuilder.BuildUdp(sourceEndPoint, peerEndPoint,
            Guid.NewGuid().ToByteArray()));
        var request2 = await peer.ReceiveAsync(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        var reply = Guid.NewGuid().ToByteArray();
        await peer.SendAsync(reply, request2.RemoteEndPoint, TestCt);
        await myPacketForwarderCallbacks.WaitForUdpPacket(p =>
            p.ExtractUdp().Payload.Span.SequenceEqual(reply), TestCt);

        forwarderPool.Dispose();
    }

    [TestMethod]
    public async Task Reply_after_outbound_only_period_should_be_forwarded()
    {
        // a flow that keeps sending but receives nothing must keep its reply mapping alive;
        // the mapping used to be refreshed only by inbound packets, so it expired after
        // UdpTimeout and every later reply was dropped
        var myPacketForwarderCallbacks = new MyPacketForwarderCallbacks();
        var forwarderPoolOptions = TestHelper.CreateUdpForwarderPoolOptions(myPacketForwarderCallbacks);
        forwarderPoolOptions.UdpTimeout = TimeSpan.FromSeconds(2);
        var forwarderPool = new UdpForwarderPool(forwarderPoolOptions);
        forwarderPool.PacketReceived += myPacketForwarderCallbacks.PacketReceived;

        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
        var sourceEndPoint = IPEndPoint.Parse("127.0.0.2:2000");

        // send outbound-only traffic for longer than UdpTimeout
        for (var i = 0; i < 16; i++) {
            forwarderPool.SendPacketQueued(PacketBuilder.BuildUdp(sourceEndPoint, peerEndPoint,
                Guid.NewGuid().ToByteArray()));
            await Task.Delay(200, TestCt);
        }

        // the peer finally replies; the packet must still reach the source
        var request = await peer.ReceiveAsync(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        var reply = Guid.NewGuid().ToByteArray();
        await peer.SendAsync(reply, request.RemoteEndPoint, TestCt);
        await myPacketForwarderCallbacks.WaitForUdpPacket(p =>
            p.DestinationAddress.Equals(sourceEndPoint.Address) &&
            p.ExtractUdp().DestinationPort == sourceEndPoint.Port &&
            p.ExtractUdp().Payload.Span.SequenceEqual(reply), TestCt);

        forwarderPool.Dispose();
    }

    [TestMethod]
    public async Task DontFragment_transitions_should_not_break_sending()
    {
        // the DF flag maps to a per-socket setsockopt that used to be dead code; exercise both
        // transitions through a shared worker to prove activating it does not break this platform
        var myPacketForwarderCallbacks = new MyPacketForwarderCallbacks();
        var forwarderPool = new UdpForwarderPool(TestHelper.CreateUdpForwarderPoolOptions(myPacketForwarderCallbacks));
        forwarderPool.PacketReceived += myPacketForwarderCallbacks.PacketReceived;

        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint!;
        var sourceEndPoint = IPEndPoint.Parse("127.0.0.2:2000");

        foreach (var dontFragment in new[] { true, false, true }) {
            var ipPacket = PacketBuilder.BuildUdp(sourceEndPoint, peerEndPoint, Guid.NewGuid().ToByteArray());
            ((IpV4Packet)ipPacket).DontFragment = dontFragment;
            forwarderPool.SendPacketQueued(ipPacket);

            var request = await peer.ReceiveAsync(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestCt);
            var reply = Guid.NewGuid().ToByteArray();
            await peer.SendAsync(reply, request.RemoteEndPoint, TestCt);
            await myPacketForwarderCallbacks.WaitForUdpPacket(p =>
                p.ExtractUdp().Payload.Span.SequenceEqual(reply), TestCt);
        }

        forwarderPool.Dispose();
    }

    [TestMethod]
    public async Task Max_UdpClients()
    {
        const int maxUdpCount = 3;

        // Create Server
        var accessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        accessManagerOptions.SessionOptions.MaxUdpClientCount = maxUdpCount;

        await using var server = await TestHelper.CreateServer(accessManagerOptions);
        var token = await TestHelper.CreateAccessToken(server);

        // Create Client
        await using var client =
            await TestHelper.CreateClient(clientOptions: TestHelper.CreateClientOptions(token, channelProtocol:
                ChannelProtocol.Udp));

        // create udpClients and send packets
        var udpClients = new List<UdpClient>();
        var tasks = new List<Task>();
        for (var i = 0; i < maxUdpCount + 1; i++) {
            var udpClient = new UdpClient(AddressFamily.InterNetwork);
            udpClients.Add(udpClient);
            tasks.Add(TestHelper.Test_UdpEcho(udpClient, timeout: TimeSpan.FromSeconds(2)));
        }

        // wait for tasks to complete and not throw exceptions
        await VhInvoker.TryInvokeAsync("wait for the UDP echoes", LogLevel.Debug, () => Task.WhenAll(tasks));

        // Check succeeded Udp
        Assert.AreEqual(maxUdpCount, tasks.Count(x => x.IsCompletedSuccessfully));
        Assert.AreEqual(1, tasks.Count(x => x.IsFaulted || x.IsCanceled));

        // clean up
        foreach (var udpClient in udpClients)
            udpClient.Dispose();
    }
}