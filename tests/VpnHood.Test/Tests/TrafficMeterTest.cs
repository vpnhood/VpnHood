using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using VpnHood.Core.Common.Configuration;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Dom;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

[TestClass]
public class TrafficMeterTest : TestBase
{
    [TestMethod]
    public async Task Tunnel_tracks_sent_and_received()
    {
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Tcp);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper,
            clientOption);
        await Task.WhenAll(
            TestHelper.Test_TcpUpload(100_000),
            TestHelper.Test_TcpDownload(60_0000));
        
        Assert.IsGreaterThanOrEqualTo(100_000, clientServerDom.Client.Session!.Status.SessionTraffic.Sent,
            "TrafficMeter should track sent bytes.");
        Assert.IsGreaterThan(60_000, clientServerDom.Client.Session.Status.SessionTraffic.Received,
            "TrafficMeter should track received bytes.");
    }


    [TestMethod]
    public void Network_traffic_has_the_overhead()
    {
        using var trafficMeter = new TrafficMeter { OverheadFactor = 1.12 };
        trafficMeter.OnSent(1000);
        trafficMeter.OnReceived(2000);
        Assert.AreEqual(new Traffic(1000, 2000), trafficMeter.Traffic);
        Assert.AreEqual(new Traffic(1120, 2240), trafficMeter.NetworkTraffic);
    }

    [TestMethod]
    public async Task Throttles_max_speed()
    {
        using var trafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(sent: 1000, received: 0), // 1000 bytes/sec send limit
            MaxSpeedBurst = new Traffic()
        };

        // 1000 bytes with no burst: a second at the limit
        var stopwatch = Stopwatch.StartNew();
        await trafficMeter.ThrottleSendAsync(1000, TestCt);
        stopwatch.Stop();

        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900), stopwatch.Elapsed,
            $"ThrottleSendAsync should have delayed about 1 second. Elapsed: {stopwatch.Elapsed.TotalSeconds:F2}s");
    }

    // The direction with no limit never waits, however much has passed, while the limited one does: the channels'
    // tests time only the limited direction, as an unlimited transfer's time is the machine's load
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Unlimited_direction_never_schedules_a_throttle_wait(bool isSendLimited)
    {
        using var trafficMeter = new TrafficMeter {
            MaxSpeed = isSendLimited ? new Traffic(sent: 1000, received: 0) : new Traffic(sent: 0, received: 1000),
            MaxSpeedBurst = new Traffic()
        };

        for (var i = 0; i < 100; i++) {
            trafficMeter.OnSent(1_000_000);
            trafficMeter.OnReceived(1_000_000);
            var unlimited = isSendLimited
                ? trafficMeter.ThrottleReceiveAsync(1_000_000, TestCt)
                : trafficMeter.ThrottleSendAsync(1_000_000, TestCt);

            Assert.IsTrue(unlimited.IsCompletedSuccessfully, "The unlimited direction waited.");
            await unlimited;
        }

        using var limitedCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var limited = isSendLimited
            ? trafficMeter.ThrottleSendAsync(1_000_000, limitedCancellationTokenSource.Token)
            : trafficMeter.ThrottleReceiveAsync(1_000_000, limitedCancellationTokenSource.Token);

        Assert.IsFalse(limited.IsCompleted, "The limited direction did not wait.");
        await limitedCancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await limited);
    }

    [TestMethod]
    public async Task A_pause_saves_at_most_the_burst()
    {
        using var trafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(sent: 100_000, received: 0),
            MaxSpeedBurst = new Traffic(sent: 50_000, received: 0)
        };

        // past the burst, then a pause that would save 150 KB had nothing capped it
        await trafficMeter.ThrottleSendAsync(100_000, TestCt);
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestCt);

        // the burst passes at once, and the next bytes wait for the limit
        var stopwatch = Stopwatch.StartNew();
        await trafficMeter.ThrottleSendAsync(50_000, TestCt);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(100), stopwatch.Elapsed, $"Burst: {stopwatch.Elapsed}");

        stopwatch.Restart();
        await trafficMeter.ThrottleSendAsync(50_000, TestCt);
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(400), stopwatch.Elapsed, $"Past it: {stopwatch.Elapsed}");
    }

    [TestMethod]
    public void Receive_police_drops_past_the_burst()
    {
        // 10 KB/s with a 3 KB burst; the police also lets through 100 ms of the limit as debt, 1 KB
        using var trafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(sent: 0, received: 10_000),
            MaxSpeedBurst = new Traffic(sent: 0, received: 3_000)
        };

        var accepted = 0;
        for (var i = 0; i < 10; i++)
            if (!trafficMeter.ShouldThrottleReceive(1000))
                accepted++;

        Assert.IsTrue(accepted is >= 4 and <= 5, $"Accepted: {accepted}");
    }

    [TestMethod]
    public async Task Throttled_tunnel_paces_its_packets_without_holding_the_sender()
    {
        // a tunnel throttled to 1 Mbps, with one packet channel over loopback
        var tcpEndPoint = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback);
        var tcpListener = new TcpListener(tcpEndPoint);
        tcpListener.Start();
        var listenerTask = tcpListener.AcceptTcpClientAsync(TestCt).AsTask();
        using var tcpClient = new TcpClient();
        await Task.WhenAll(listenerTask, tcpClient.ConnectAsync(tcpEndPoint, TestCt).AsTask());
        using var serverTcpClient = await listenerTask;
        tcpListener.Stop();

        await using var serverConnection = new TcpStreamConnection(serverTcpClient, connectionName: "tunnel", isServer: true);
        await using var serverChannel = new StreamPacketChannel(new StreamPacketChannelOptions {
            RequestTime = DateTime.UtcNow,
            StreamConnection = serverConnection,
            Blocking = false,
            AutoDisposePackets = true,
            Lifespan = null,
            ChannelId = Guid.NewGuid().ToString(),
            TrafficMeter = new TrafficMeter()
        });

        const long maxSpeed = 125_000;
        using var trafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(sent: maxSpeed, received: 0),
            MaxSpeedBurst = new Traffic(sent: 16 * 1024, received: 0)
        };
        using var tunnel = new ThrottledTunnel(new TunnelOptions {
            MaxPacketChannelCount = 1,
            Mtu = TransportDefaults.MtuClient
        }, trafficMeter);
        await using var clientConnection = new TcpStreamConnection(tcpClient, connectionName: "tunnel", isServer: false);
        tunnel.AddChannel(new StreamPacketChannel(new StreamPacketChannelOptions {
            RequestTime = DateTime.UtcNow,
            StreamConnection = clientConnection,
            Blocking = false,
            AutoDisposePackets = true,
            Lifespan = null,
            ChannelId = Guid.NewGuid().ToString(),
            TrafficMeter = trafficMeter
        }), disposeIfFailed: true);

        const int quietPort = 1001;
        long receivedBytes = 0;
        var quietPacketsReceived = 0;
        serverChannel.PacketReceived += (_, ipPacket) => {
            Interlocked.Add(ref receivedBytes, ipPacket.PacketLength);
            if (ipPacket.ExtractUdp().SourcePort == quietPort)
                Interlocked.Increment(ref quietPacketsReceived);

            ipPacket.Dispose();
        };
        serverChannel.Start();

        // an upload at several times the limit beside a quiet flow, a small packet every 20 ms: no send waits,
        // the limit holds the speed, the tunnel's queue drops the excess, and the quiet flow is not caught in it
        var longestSend = TimeSpan.Zero;
        var quietPacketsSent = 0;
        var nextQuietTime = TimeSpan.Zero;
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; stopwatch.Elapsed < TimeSpan.FromSeconds(2); i++) {
            var ipPacket = PacketBuilder.BuildUdp(IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.0.0.3"),
                1000, 2000, new byte[1200]);
            var sendStopwatch = Stopwatch.StartNew();
            tunnel.SendPacketQueued(ipPacket);
            if (sendStopwatch.Elapsed > longestSend)
                longestSend = sendStopwatch.Elapsed;

            if (stopwatch.Elapsed >= nextQuietTime) {
                tunnel.SendPacketQueued(PacketBuilder.BuildUdp(IPAddress.Parse("10.0.0.2"),
                    IPAddress.Parse("10.0.0.3"), quietPort, 2000, new byte[100]));
                quietPacketsSent++;
                nextQuietTime += TimeSpan.FromMilliseconds(20);
            }

            if (i % 10 == 0)
                await Task.Delay(1, TestCt);
        }

        var speed = Interlocked.Read(ref receivedBytes) / stopwatch.Elapsed.TotalSeconds;
        Assert.IsLessThan(TimeSpan.FromMilliseconds(100), longestSend, $"Longest send: {longestSend}");
        Assert.IsTrue(speed is > maxSpeed * 0.5 and < maxSpeed * 1.5, $"Speed: {speed:F0} B/s");
        Assert.IsGreaterThan(0, tunnel.QueueDroppedPackets, "The tunnel's queue should drop the excess.");
        await AssertEqualsWait(true, () => Volatile.Read(ref quietPacketsReceived) >= quietPacketsSent * 0.9,
            "The quiet flow should not lose its packets to the flood.");
    }

    [TestMethod]
    public async Task Packets_together_get_a_streams_share_beside_busy_streams()
    {
        // a tunnel throttled to 1 Mbps with no burst: a turn at the limit is 2.5 KB, and a stream reads 8 KB
        const long maxSpeed = 125_000;
        using var trafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(sent: maxSpeed, received: 0),
            MaxSpeedBurst = new Traffic(sent: 0, received: 0)
        };
        using var tunnel = new ThrottledTunnel(new TunnelOptions {
            MaxPacketChannelCount = 1,
            Mtu = TransportDefaults.MtuClient
        }, trafficMeter);
        var packetChannel = new TestPacketChannel();
        tunnel.AddChannel(packetChannel, disposeIfFailed: true);

        // four forwarding streams on the tunnel's meter, each always with bytes to send
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var cancellationToken = cancellationTokenSource.Token;
        var disposables = new List<IDisposable>();
        long streamBytes = 0;
        try {
            for (var i = 0; i < 4; i++) {
                var (hostWriter, hostEnd) = await ConnectLoopbackAsync();
                var (tunnelEnd, tunnelReader) = await ConnectLoopbackAsync();
                var streamForwardingChannel = new StreamForwardingChannel($"stream{i}",
                    new TcpStreamConnection(hostEnd, connectionName: "host", isServer: true),
                    new TcpStreamConnection(tunnelEnd, connectionName: "tunnel", isServer: true),
                    ServerTransportDefaults.StreamForwardingBufferSize, trafficMeter);
                disposables.AddRange([streamForwardingChannel, hostWriter, hostEnd, tunnelEnd, tunnelReader]);
                streamForwardingChannel.Start();
                _ = FloodAsync(hostWriter.GetStream(), cancellationToken);
                _ = DrainAsync(tunnelReader.GetStream(), bytes => Interlocked.Add(ref streamBytes, bytes),
                    cancellationToken);
            }

            // a packet flood beside them, faster than the limit; measured after the first half second
            var stopwatch = Stopwatch.StartNew();
            await FloodPacketsAsync(tunnel, stopwatch, TimeSpan.FromSeconds(0.5));
            var packetBytesAtStart = packetChannel.SentBytes;
            var streamBytesAtStart = Interlocked.Read(ref streamBytes);
            var measureStopwatch = Stopwatch.StartNew();
            await FloodPacketsAsync(tunnel, stopwatch, TimeSpan.FromSeconds(3));
            var packetBytes = packetChannel.SentBytes - packetBytesAtStart;
            var allBytes = packetBytes + Interlocked.Read(ref streamBytes) - streamBytesAtStart;

            // the packets together get one stream's share, about a fifth, and the limit holds. A queue that waits
            // after each packet gets 13% here, and 4% beside streams that pay a whole read at once
            var share = (double)packetBytes / allBytes;
            var speed = allBytes / measureStopwatch.Elapsed.TotalSeconds;
            Assert.IsTrue(share is > 0.17 and < 0.35, $"Packets' share: {share:P0}");
            Assert.IsTrue(speed is > maxSpeed * 0.6 and < maxSpeed * 1.4, $"Speed: {speed:F0} B/s");
        }
        finally {
            await cancellationTokenSource.CancelAsync();
            foreach (var disposable in disposables)
                disposable.Dispose();
        }
    }

    // sends UDP packets through the tunnel, faster than any limit here, until the stopwatch reaches the time
    private async Task FloodPacketsAsync(Tunnel tunnel, Stopwatch stopwatch, TimeSpan until)
    {
        for (var i = 0; stopwatch.Elapsed < until; i++) {
            tunnel.SendPacketQueued(PacketBuilder.BuildUdp(IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.0.0.3"),
                1000, 2000, new byte[1200]));
            if (i % 10 == 0)
                await Task.Delay(1, TestCt);
        }
    }

    // the two ends of a loopback TCP connection
    private async Task<(TcpClient Client, TcpClient Server)> ConnectLoopbackAsync()
    {
        var tcpListener = new TcpListener(IPAddress.Loopback, 0);
        tcpListener.Start();
        try {
            var listenerTask = tcpListener.AcceptTcpClientAsync(TestCt).AsTask();
            var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync((IPEndPoint)tcpListener.LocalEndpoint, TestCt);
            return (tcpClient, await listenerTask);
        }
        finally {
            tcpListener.Stop();
        }
    }

    // writes into the stream until cancelled
    private static async Task FloodAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        try {
            while (true)
                await stream.WriteAsync(buffer, cancellationToken);
        }
        catch when (cancellationToken.IsCancellationRequested) {
            // the test is over
        }
    }

    // reads the stream until cancelled, reporting each read's byte count
    private static async Task DrainAsync(Stream stream, Action<int> onRead, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        try {
            while (await stream.ReadAsync(buffer, cancellationToken) is var bytesRead and > 0)
                onRead(bytesRead);
        }
        catch when (cancellationToken.IsCancellationRequested) {
            // the test is over
        }
    }

    // We use QUIC to make sure packet channel is used
    [TestMethod]
    [DataRow(ChannelProtocol.Tcp)]
    [DataRow(ChannelProtocol.Udp)]
    public async Task PacketChannel_max_upload(ChannelProtocol channelProtocol)
    {
        var clientOption = TestHelper.CreateClientOptions(channelProtocol: channelProtocol);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper,
            clientOption, maxSpeedMbps: new Traffic(sent: 1, received: 0));
        AssertServerLimits(clientServerDom, isUploadLimited: true);

        // Upload is throttled at 1 Mbps; sending 100 KB should take well over 500 ms
        var uploadStopwatch = Stopwatch.StartNew();
        await TestHelper.Test_QuicUpload(100_000);
        uploadStopwatch.Stop();
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(500), uploadStopwatch.Elapsed,
            $"Upload should be throttled (>500 ms). Elapsed: {uploadStopwatch.Elapsed.TotalMilliseconds:F0} ms");

        // Download has no limit (above), which never waits (Unlimited_direction_never_schedules_a_throttle_wait)
        await TestHelper.Test_QuicDownload(100_000);
    }

    // We use QUIC to make sure packet channel is used
    [TestMethod]
    [DataRow(ChannelProtocol.Tcp)]
    [DataRow(ChannelProtocol.Udp)]
    public async Task PacketChannel_max_download(ChannelProtocol channelProtocol)
    {
        // Note: in tests the IsProxyMode is always true

        var clientOption = TestHelper.CreateClientOptions(channelProtocol: channelProtocol);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper,
            clientOption, maxSpeedMbps: new Traffic(sent: 0, received: 1));
        AssertServerLimits(clientServerDom, isUploadLimited: false);

        // Upload has no limit (above), which never waits (Unlimited_direction_never_schedules_a_throttle_wait)
        await TestHelper.Test_QuicUpload(100_000);

        // Download is throttled at 1 Mbps; receiving 100 KB should take well over 500 ms
        var downloadStopwatch = Stopwatch.StartNew();
        await TestHelper.Test_QuicDownload(100_000);
        downloadStopwatch.Stop();
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(500), downloadStopwatch.Elapsed,
            $"Download should be throttled (>500 ms). Elapsed: {downloadStopwatch.Elapsed.TotalMilliseconds:F0} ms");
    }


    [TestMethod]
    public async Task StreamForwardingChannel_max_upload()
    {
        // Note: in tests the IsProxyMode is always true

        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Tcp);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper,
            clientOption, maxSpeedMbps: new Traffic(sent: 1, received: 0));
        AssertServerLimits(clientServerDom, isUploadLimited: true);

        // Upload is throttled at 1 Mbps; sending 100 KB should take well over 500 ms
        var uploadStopwatch = Stopwatch.StartNew();
        await TestHelper.Test_TcpUpload(100_000);
        uploadStopwatch.Stop();
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(500), uploadStopwatch.Elapsed,
            $"Upload should be throttled (>500 ms). Elapsed: {uploadStopwatch.Elapsed.TotalMilliseconds:F0} ms");

        // Download has no limit (above), which never waits (Unlimited_direction_never_schedules_a_throttle_wait)
        await TestHelper.Test_TcpDownload(100_000);
    }

    [TestMethod]
    public async Task StreamForwardingChannel_max_download()
    {
        // Note: in tests the IsProxyMode is always true

        var clientOption = TestHelper.CreateClientOptions(channelProtocol: ChannelProtocol.Tcp);
        await using var clientServerDom = await ClientServerDom.Create(TestHelper,
            clientOption, maxSpeedMbps: new Traffic(sent: 0, received: 1));
        AssertServerLimits(clientServerDom, isUploadLimited: false);

        // Upload has no limit (above), which never waits (Unlimited_direction_never_schedules_a_throttle_wait)
        await TestHelper.Test_TcpUpload(100_000);

        // Download is throttled at 1 Mbps; receiving 100 KB should take well over 500 ms
        var downloadStopwatch = Stopwatch.StartNew();
        await TestHelper.Test_TcpDownload(100_000);
        downloadStopwatch.Stop();
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(500), downloadStopwatch.Elapsed,
            $"Download should be throttled (>500 ms). Elapsed: {downloadStopwatch.Elapsed.TotalMilliseconds:F0} ms");
    }

    // The server session's meter, by the access key's limit: its send, the client's download, shaped at the limit, and
    // its receive, the upload, enforced a little looser. The direction with no limit has none, which never waits: the
    // tests time only the limited one
    private static void AssertServerLimits(ClientServerDom clientServerDom, bool isUploadLimited)
    {
        var maxSpeed = clientServerDom.ServerSession.TrafficMeter.MaxSpeed;
        if (isUploadLimited) {
            Assert.AreEqual(0L, maxSpeed.Sent, "The download has a limit.");
            Assert.IsGreaterThanOrEqualTo(1_000_000L / 8, maxSpeed.Received, "The upload has no limit.");
            return;
        }

        Assert.AreEqual(1_000_000L / 8, maxSpeed.Sent, "The download has another limit.");
        Assert.AreEqual(0L, maxSpeed.Received, "The upload has a limit.");
    }
}
