using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Core.Tunneling.Exceptions;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Net.Packets;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.Toolkit.Streams;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests.Servers;

// A session's own part of a new configuration: what it keeps from its hello, and its forwards under way
[TestClass]
public class SessionApplyPolicyTest : TestBase
{
    // The client sends TCP the way its hello told it, so a session keeps its TCP transport across a configuration that
    // turns it the other way: a guard, as reading the policy there would pass the other tests
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_live_session_keeps_the_tcp_transport_its_hello_agreed(bool allowTcpPacket)
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var ipFilter = new RecorderFilter(blocksAll: true);
        using var netFilter = new NetFilter { IpFilter = ipFilter };
        using var session = CreateSession(accessManager, netFilter, CreateTcpOptions(allowTcpPacket));
        await using var channel = new TestPacketChannel();
        session.Tunnel.AddChannel(channel);
        session.ApplyPolicy(new SessionPolicy(netFilter, new NetFilterOptions(), CreateTcpOptions(!allowTcpPacket),
            new TrackingOptions()), []);

        Assert.AreEqual(allowTcpPacket, session.AllowTcpPacket);
        Assert.AreEqual(!allowTcpPacket, session.AllowTcpForwarding);

        // a TCP packet reaches the filter only where the hello took TCP as packets; a UDP one shows it is reached
        channel.Receive(PacketBuilder.BuildTcp(IPEndPoint.Parse("10.10.0.2:5000"), IPEndPoint.Parse("192.0.2.1:80"),
            [], []));

        channel.Receive(PacketBuilder.BuildUdp(session.VirtualIps.IpV4, IPAddress.Parse("192.0.2.1"), 5000, 1234,
            new byte[16]));

        CollectionAssert.AreEqual(allowTcpPacket ? new[] { 80, 1234 } : new[] { 1234 }, ipFilter.Ports);

        // and a forward only where the hello took TCP by forwarding
        if (allowTcpPacket) {
            await using var streamConnection = new TestStreamConnection(new Pipe().Reader.AsStream());
            await Assert.ThrowsAsync<SessionException>(() => session.ProcessTcpForwardingChannelRequest(
                CreateForwardingRequest(session, IPEndPoint.Parse("192.0.2.1:80")), streamConnection, TestCt));
        }
    }

    // The QUIC switch reached only the sessions made after it. A session that carries TCP by forwarding takes it at once,
    // on its UDP to the QUIC port alone, and its lift lets that UDP through again. Beside the UDP switch's test, which
    // goes end to end: the test's servers have no UDP on ports 80 and 443
    [TestMethod]
    [DataRow(80)]
    [DataRow(443)]
    public async Task The_quic_switch_reaches_a_live_forwarding_session(int quicPort)
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var ipFilter = new RecorderFilter(blocksAll: true);
        using var netFilter = new NetFilter { IpFilter = ipFilter };
        using var session = CreateSession(accessManager, netFilter, CreateTcpOptions(allowTcpPacket: false));
        await using var channel = new TestPacketChannel();
        session.Tunnel.AddChannel(channel);

        // switched off, the UDP to the port goes no further than the session, and other UDP still reaches the filter
        session.ApplyPolicy(new SessionPolicy(netFilter, new NetFilterOptions(), CreateQuicOptions(allowQuicPacket: false),
            new TrackingOptions()), []);

        channel.Receive(BuildUdp(session, quicPort));
        channel.Receive(BuildUdp(session, 1234));
        CollectionAssert.AreEqual(new[] { 1234 }, ipFilter.Ports);

        // switched on again, it reaches the filter
        session.ApplyPolicy(new SessionPolicy(netFilter, new NetFilterOptions(), CreateQuicOptions(allowQuicPacket: true),
            new TrackingOptions()), []);

        channel.Receive(BuildUdp(session, quicPort));
        CollectionAssert.AreEqual(new[] { 1234, quicPort }, ipFilter.Ports);
    }

    // A block that came while a forward was under way: the server dialed its destination and told the client it was
    // through, and refused its channel only as it was added. Now a block before the dial refuses it with no dial, one
    // during the dial refuses it before the reply, and one during the reply refuses the channel
    [TestMethod]
    [DataRow("mapping", false, false)]
    [DataRow("dialing", true, false)]
    [DataRow("replying", true, true)]
    public async Task A_block_that_comes_while_a_forward_is_under_way_refuses_it(string blockedWhile, bool isDialed,
        bool isReplied)
    {
        using var destination = new TcpListener(IPAddress.Loopback, 0);
        destination.Start();
        var destinationEndPoint = (IPEndPoint)destination.LocalEndpoint;

        using var accessManager = await TestHelper.CreateAccessManager();
        var ipMapper = new HookMapper();
        using var netFilter = new NetFilter { IpMapper = ipMapper };
        using var blockingNetFilter = new NetFilter {
            IpFilter = new StaticIpFilter(null) {
                BlockedRanges = new[] { destinationEndPoint.Address }.ToOrderedIpRanges()
            },
            IpMapper = ipMapper
        };

        var socketFactory = new HookSocketFactory();
        using var session = CreateSession(accessManager, netFilter, socketFactory: socketFactory);
        using var tunnelClient = new TcpClient();
        var tunnelConnection = await Accept(tunnelClient);
        var tunnelStream = new HookStream(tunnelConnection.Stream);
        await using var streamConnection = new StreamConnectionDecorator(tunnelConnection, tunnelStream);

        // the configuration comes at one step of the forward
        var blockingPolicy = new SessionPolicy(blockingNetFilter, new NetFilterOptions(), new SessionOptions(),
            new TrackingOptions());

        Action block = () => session.ApplyPolicy(blockingPolicy, []);
        switch (blockedWhile) {
            case "mapping":
                ipMapper.OnToHost = block;
                break;
            case "dialing":
                socketFactory.OnCreateTcpClient = block;
                break;
            default:
                tunnelStream.OnWrite = block;
                break;
        }

        await Assert.ThrowsAsync<NetFilterException>(() => session.ProcessTcpForwardingChannelRequest(
            CreateForwardingRequest(session, destinationEndPoint), streamConnection, TestCt));

        Assert.AreEqual(isDialed, destination.Pending(), "Whether the server dialed the destination.");
        Assert.AreEqual(isReplied, tunnelStream.WriteCount > 0, "Whether the server told the client it was through.");
        Assert.AreEqual(0, session.TcpChannelCount);
        Assert.AreEqual(0, session.TcpConnectWaitCount);
    }

    // A forward that no new configuration met ran the filter twice: at its start, and as its channel was added
    [TestMethod]
    public async Task A_forward_runs_the_filter_once_where_no_new_policy_comes()
    {
        using var destination = new TcpListener(IPAddress.Loopback, 0);
        destination.Start();

        using var accessManager = await TestHelper.CreateAccessManager();
        var ipFilter = new RecorderFilter(blocksAll: false);
        using var netFilter = new NetFilter { IpFilter = ipFilter };
        using var session = CreateSession(accessManager, netFilter);
        using var tunnelClient = new TcpClient();
        await using var streamConnection = await Accept(tunnelClient);
        await session.ProcessTcpForwardingChannelRequest(
            CreateForwardingRequest(session, (IPEndPoint)destination.LocalEndpoint), streamConnection, TestCt);

        Assert.AreEqual(1, session.TcpChannelCount);
        Assert.HasCount(1, ipFilter.Ports);
    }

    // An ended forwarded channel stayed in its session's record until a later add or configuration swept it, with its
    // connections and buffers: up to twice a past peak's count
    [TestMethod]
    public void An_ended_forwarded_channel_is_left_to_the_collector()
    {
        var forwardingChannels = new ForwardingChannels();
        var channelReference = AddChannel(forwardingChannels);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.IsFalse(channelReference.IsAlive, "The record holds an ended channel.");
        GC.KeepAlive(forwardingChannels);
    }

    // a sweep takes out a blocked channel under way, once, and skips an ended one
    [TestMethod]
    public void A_sweep_takes_out_the_blocked_channels_under_way()
    {
        var blockedEndPoint = IPEndPoint.Parse("192.0.2.1:80");
        using var netFilter = new NetFilter {
            IpFilter = new StaticIpFilter(null) {
                BlockedRanges = new[] { blockedEndPoint.Address }.ToOrderedIpRanges()
            }
        };

        var policy = new SessionPolicy(netFilter, new NetFilterOptions(), new SessionOptions(), new TrackingOptions());
        var forwardingChannels = new ForwardingChannels();
        var blockedChannel = new FakeForwardingChannel();
        var endedChannel = new FakeForwardingChannel { State = PacketChannelState.Disposed };
        var openChannel = new FakeForwardingChannel();
        forwardingChannels.Add(blockedChannel, blockedEndPoint.ToValue());
        forwardingChannels.Add(endedChannel, blockedEndPoint.ToValue());
        forwardingChannels.Add(openChannel, IPEndPoint.Parse("192.0.2.2:80").ToValue());

        CollectionAssert.AreEqual(new[] { blockedChannel }, forwardingChannels.RemoveBlocked(policy).ToArray());
        Assert.IsEmpty(forwardingChannels.RemoveBlocked(policy));
        GC.KeepAlive(endedChannel);
        GC.KeepAlive(openChannel);
    }

    // made here, so nothing of the test's own holds the channel once this returns
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddChannel(ForwardingChannels forwardingChannels)
    {
        var channel = new FakeForwardingChannel { State = PacketChannelState.Disposed };
        forwardingChannels.Add(channel, IPEndPoint.Parse("192.0.2.1:80").ToValue());
        return new WeakReference(channel);
    }

    private static SessionOptions CreateTcpOptions(bool allowTcpPacket)
    {
        return new SessionOptions { AllowTcpPacket = allowTcpPacket, AllowTcpForwarding = !allowTcpPacket };
    }

    // TCP by forwarding, with QUIC as packets or not
    private static SessionOptions CreateQuicOptions(bool allowQuicPacket)
    {
        return new SessionOptions { AllowTcpPacket = false, AllowTcpForwarding = true, AllowQuicPacket = allowQuicPacket };
    }

    // a datagram of the session's client to the port given
    private static IpPacket BuildUdp(Session session, int destinationPort)
    {
        return PacketBuilder.BuildUdp(session.VirtualIps.IpV4, IPAddress.Parse("192.0.2.1"), 5000, destinationPort,
            new byte[16]);
    }

    private static Session CreateSession(IAccessManager accessManager, NetFilter netFilter,
        SessionOptions? options = null, ISocketFactory? socketFactory = null)
    {
        return new Session(accessManager, vpnAdapter: null, socketFactory ?? new TestSocketFactory(),
            new SessionResponseEx { ErrorCode = SessionErrorCode.Ok, SessionId = 1, SessionKey = new byte[16] },
            new SessionPolicy(netFilter, new NetFilterOptions(), options ?? new SessionOptions(), new TrackingOptions()),
            new SessionExtraData(),
            new VirtualIpBundle { IpV4 = IPAddress.Parse("10.10.0.2"), IpV6 = IPAddress.Parse("fd00::2") },
            allowTcpPacket: null, allowTcpForwarding: null, startPadding: null);
    }

    private static TcpForwardingChannelRequest CreateForwardingRequest(Session session, IPEndPoint destinationEndPoint)
    {
        return new TcpForwardingChannelRequest {
            RequestId = "forward",
            SessionId = session.SessionId,
            SessionKey = session.SessionKey,
            DestinationEndPoint = destinationEndPoint
        };
    }

    // connects the client over loopback and returns the server's end
    private async Task<TcpStreamConnection> Accept(TcpClient client)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var acceptTask = listener.AcceptTcpClientAsync(TestCt).AsTask();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestCt);
        return new TcpStreamConnection(await acceptTask, connectionName: "tunnel", isServer: true);
    }

    // records the port of each destination it judges, and blocks them all where told to, so nothing leaves the test
    private sealed class RecorderFilter(bool blocksAll) : IIpFilter
    {
        public List<int> Ports { get; } = [];
        public event EventHandler? Changed { add { } remove { } }
        public Task Reconfigure(CancellationToken cancellationToken) => Task.CompletedTask;
        public bool IsEmpty => false;

        public FilterAction Process(IpProtocol protocol, IpEndPointValue endPoint)
        {
            Ports.Add(endPoint.Port);
            return blocksAll ? FilterAction.Block : FilterAction.Default;
        }

        public void Dispose() { }
    }

    // runs its hook at its first mapping, the forward's after its first check; it maps nothing
    private sealed class HookMapper : IIpMapper
    {
        public Action? OnToHost { get; set; }

        public bool ToHost(IpProtocol protocol, IpEndPointValue hostEndPoint, out IpEndPointValue newEndPoint)
        {
            var onToHost = OnToHost;
            OnToHost = null;
            onToHost?.Invoke();
            newEndPoint = default;
            return false;
        }

        public bool FromHost(IpProtocol protocol, IpEndPointValue hostEndPoint, out IpEndPointValue newEndPoint)
        {
            newEndPoint = default;
            return false;
        }

        public void Dispose() { }
    }

    // runs its hook as the forward's socket is made, before its dial
    private sealed class HookSocketFactory : TestSocketFactory
    {
        public Action? OnCreateTcpClient { get; set; }

        public override TcpClient CreateTcpClient(IPEndPoint ipEndPoint, TcpClientOptions? options = null)
        {
            var onCreateTcpClient = OnCreateTcpClient;
            OnCreateTcpClient = null;
            onCreateTcpClient?.Invoke();
            return base.CreateTcpClient(ipEndPoint, options);
        }
    }

    // runs its hook at its first write, the forward's reply, and counts the writes
    private sealed class HookStream(Stream sourceStream) : StreamDecoratorAsync(sourceStream, leaveOpen: true)
    {
        public Action? OnWrite { get; set; }
        public int WriteCount { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var onWrite = OnWrite;
            OnWrite = null;
            onWrite?.Invoke();
            WriteCount++;
            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    private sealed class FakeForwardingChannel : IStreamForwardingChannel
    {
        public string ChannelId => "fake";
        public DateTime LastActivityTime => DateTime.UtcNow;
        public Traffic Traffic => new();
        public PacketChannelState State { get; init; } = PacketChannelState.Connected;
        public void Start() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => default;
    }
}
