using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Core.Server.Platforms.Linux;
using VpnHood.Core.Server.Platforms.Win;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Net.VpnAdapters.LinuxTun;
using VpnHood.Net.VpnAdapters.WinTun;
using VpnHood.Test.Device;

namespace VpnHood.Test.Tests;

// The parse and the base run on any system. The watches of a real NAT need root or an administrator. On Linux they run
// in WSL, in a network namespace of their own, as WSL's distros and Docker share the root one, by a runner that gives no
// TestContext, so the class has no TestBase and keeps its own deadline
[TestClass]
public class NatMappingWatcherTest
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);
    private static readonly IpNetwork TestNetworkV4 = IpNetwork.Parse("10.250.0.0/24");
    private static readonly IpNetwork TestNetworkV6 = IpNetwork.Parse("fd12:250::/64");
    private const string WindowsTraceSessionName = "VhNatTestWatch";

    [TestMethod]
    public void Conntrack_messages_give_the_source_the_NAT_gave_each_TCP_and_UDP_connection()
    {
        var data = Concat(
            ConntrackMessage(0x100, IpProtocol.Tcp, IPEndPoint.Parse("10.240.3.17:40001"),
                IPEndPoint.Parse("198.51.100.9:443"), mapped: IPEndPoint.Parse("203.0.113.7:42736")),
            ConntrackMessage(0x100, IpProtocol.IcmpV4, IPEndPoint.Parse("10.240.3.17:0"),
                IPEndPoint.Parse("198.51.100.9:0"), mapped: IPEndPoint.Parse("203.0.113.7:0"), withPorts: false),
            ConntrackMessage(0x102, IpProtocol.Tcp, IPEndPoint.Parse("10.240.3.18:40002"),
                IPEndPoint.Parse("198.51.100.9:443"), mapped: IPEndPoint.Parse("203.0.113.7:42738")),
            ConntrackMessage(0x100, IpProtocol.Udp, IPEndPoint.Parse("[fd12::5]:5353"),
                IPEndPoint.Parse("[2001:db8::9]:53"), mapped: IPEndPoint.Parse("[2001:db8::7]:61000")),
            ConntrackMessage(0x100, IpProtocol.Tcp, IPEndPoint.Parse("10.240.3.19:40003"),
                IPEndPoint.Parse("198.51.100.9:443"), mapped: IPEndPoint.Parse("203.0.113.7:42739"),
                replySource: IPEndPoint.Parse("198.51.100.10:8443")));
        var time = DateTime.UtcNow;

        var mappings = ConntrackMessageParser.Parse(data, time);

        // the ICMP one has no port, and the other type is a deletion, not a new connection
        Assert.HasCount(3, mappings);
        Assert.AreEqual(new NatMapping(IpProtocol.Tcp,
            SourceEndPoint: IPEndPoint.Parse("10.240.3.17:40001").ToValue(),
            MappedEndPoint: IPEndPoint.Parse("203.0.113.7:42736").ToValue(),
            DestinationEndPoint: IPEndPoint.Parse("198.51.100.9:443").ToValue(),
            CreatedTime: time), mappings[0]);
        Assert.AreEqual(new NatMapping(IpProtocol.Udp,
            SourceEndPoint: IPEndPoint.Parse("[fd12::5]:5353").ToValue(),
            MappedEndPoint: IPEndPoint.Parse("[2001:db8::7]:61000").ToValue(),
            DestinationEndPoint: IPEndPoint.Parse("[2001:db8::9]:53").ToValue(),
            CreatedTime: time), mappings[1]);

        // a connection a host's rule redirected went where its reply comes from
        Assert.AreEqual(IPEndPoint.Parse("198.51.100.10:8443").ToValue(), mappings[2].DestinationEndPoint);

        // a cut message ends the read without a throw
        Assert.HasCount(2, ConntrackMessageParser.Parse(data.AsSpan(0, data.Length - 8), time));
    }

    [TestMethod]
    public void WinNAT_events_give_the_source_the_NAT_gave_a_TCP_or_UDP_session()
    {
        var time = DateTime.UtcNow;
        var data = WinNatSessionEvent(IpProtocol.Udp, IPEndPoint.Parse("10.240.3.17:40001"),
            IPEndPoint.Parse("198.51.100.9:443"), mapped: IPEndPoint.Parse("203.0.113.7:42736"));

        Assert.AreEqual(new NatMapping(IpProtocol.Udp,
            SourceEndPoint: IPEndPoint.Parse("10.240.3.17:40001").ToValue(),
            MappedEndPoint: IPEndPoint.Parse("203.0.113.7:42736").ToValue(),
            DestinationEndPoint: IPEndPoint.Parse("198.51.100.9:443").ToValue(),
            CreatedTime: time), WinNatEventParser.Parse(data, time));

        // another protocol has no mapping, and an event cut short is no WinNAT's
        Assert.IsNull(WinNatEventParser.Parse(WinNatSessionEvent(IpProtocol.IcmpV4, IPEndPoint.Parse("10.240.3.17:0"),
            IPEndPoint.Parse("198.51.100.9:0"), mapped: IPEndPoint.Parse("203.0.113.7:0")), time));
        Assert.ThrowsExactly<InvalidDataException>(() => WinNatEventParser.Parse(data.AsSpan(0, 40), time));
    }

    [TestMethod]
    public async Task The_watcher_tells_only_translated_connections_from_its_networks()
    {
        using var cancellationTokenSource = new CancellationTokenSource(TestTimeout);
        using var watcher = new TestNatMappingWatcher([TestNetworkV4]);
        var told = new ConcurrentQueue<NatMapping>();
        watcher.MappingAdded += (_, mapping) => told.Enqueue(mapping);
        watcher.Start();

        var inside = CreateMapping("10.250.0.2:40001", mapped: "203.0.113.7:42736");
        watcher.Add(CreateMapping("10.251.0.2:40001", mapped: "203.0.113.7:42737"));
        watcher.Add(CreateMapping("10.250.0.2:40002", mapped: "10.250.0.2:40002")); // to the host itself, untranslated
        watcher.Add(inside);

        await VhTestUtil.AssertEqualsWait(1, () => told.Count, cancellationToken: cancellationTokenSource.Token);
        Assert.AreEqual(inside, told.Single());
    }

    [TestMethod]
    public async Task A_failed_watch_starts_again_by_itself()
    {
        using var cancellationTokenSource = new CancellationTokenSource(TestTimeout);
        var cancellationToken = cancellationTokenSource.Token;
        using var watcher = new TestNatMappingWatcher([TestNetworkV4]) { RetryDelay = TimeSpan.FromMilliseconds(50) };
        var told = new ConcurrentQueue<NatMapping>();
        watcher.MappingAdded += (_, mapping) => told.Enqueue(mapping);
        watcher.Start();

        // the server reconfigures only when told to, so nothing else would start it again
        watcher.Fail(new InvalidOperationException("A test's failure."));
        await VhTestUtil.AssertEqualsWait(2, () => watcher.WatchCount, cancellationToken: cancellationToken);
        Assert.IsTrue(watcher.IsStarted);
        watcher.Add(CreateMapping("10.250.0.2:40001", mapped: "203.0.113.7:42736"));
        await VhTestUtil.AssertEqualsWait(1, () => told.Count, cancellationToken: cancellationToken);
    }

    [TestMethod]
    [DoNotParallelize] // reads the track log's NatWatch lines, which every watch writes
    public async Task A_stopped_run_tells_nothing_and_its_Off_comes_before_the_next_On()
    {
        using var cancellationTokenSource = new CancellationTokenSource(TestTimeout);
        var cancellationToken = cancellationTokenSource.Token;
        using var capture = TrackLogCapture.Start("NatWatch");
        using var hold = new SemaphoreSlim(0);
        using var watcher = new TestNatMappingWatcher([TestNetworkV4]) { Hold = hold };
        var told = new ConcurrentQueue<NatMapping>();
        watcher.MappingAdded += (_, mapping) => told.Enqueue(mapping);
        watcher.Start();

        // the first run has read a mapping and not told it yet when the stop comes, and a second run starts
        watcher.Add(CreateMapping("10.250.0.2:40001", mapped: "203.0.113.7:42736"));
        Assert.IsTrue(watcher.Held.Wait(TestTimeout, cancellationToken));
        watcher.Stop();
        Assert.IsFalse(watcher.IsStarted);
        watcher.Hold = null;
        watcher.Start();
        await VhTestUtil.AssertEqualsWait(2, () => watcher.WatchCount, cancellationToken: cancellationToken);

        // the first run's mapping goes on after its stop, and is done before the second run's comes
        hold.Release();
        await VhTestUtil.AssertEqualsWait(1, () => watcher.DispatchCount, cancellationToken: cancellationToken);
        var second = CreateMapping("10.250.0.2:40002", mapped: "203.0.113.7:42737");
        watcher.Add(second);
        await VhTestUtil.AssertEqualsWait(2, () => watcher.DispatchCount, cancellationToken: cancellationToken);
        Assert.AreEqual(second, told.Single());
        CollectionAssert.AreEqual(new[] { "NatWatch\tOn", "NatWatch\tOff", "NatWatch\tOn" }, capture.Lines.ToArray());
    }

    [TestMethod]
    [DoNotParallelize] // a new network adapter is a network change, which other tests' clients answer with new connections
    public async Task Linux_tells_a_datagram_through_the_NAT_with_the_port_it_left_by()
    {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess)
            Assert.Inconclusive("It needs Linux, root and a TUN device.");

        await using var adapter = new LinuxTunVpnAdapter(new LinuxVpnAdapterSettings {
            AdapterName = "vhnattest",
            Blocking = false
        });
        using var watcher = new LinuxNatMappingWatcher([TestNetworkV4, TestNetworkV6]);
        using var cancellationTokenSource = new CancellationTokenSource(TestTimeout);
        await Test_NatMapping(adapter, watcher, forceRemap: true, cancellationTokenSource.Token);
    }

    [TestMethod]
    [DoNotParallelize] // a new network adapter is a network change, which other tests' clients answer with new connections
    public async Task Windows_tells_a_datagram_through_WinNAT_with_the_port_it_left_by()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
            Assert.Inconclusive("It needs Windows and an administrator.");

        await using var adapter = new WinTunVpnAdapter(new WinTunVpnAdapterSettings {
            AdapterName = "VhNatTest",
            Blocking = false
        });
        using var watcher = new WindowsNatMappingWatcher(WindowsTraceSessionName, [TestNetworkV4]);
        using var cancellationTokenSource = new CancellationTokenSource(TestTimeout);
        await Test_NatMapping(adapter, watcher, forceRemap: false, cancellationTokenSource.Token);

        // ETW keeps a trace session after its process, so the stopped watch ends its own
        await VhTestUtil.AssertEqualsWait(false, () => WinNatTraceSession.IsRunning(WindowsTraceSessionName),
            cancellationToken: cancellationTokenSource.Token);
    }

    private static async Task Test_NatMapping(IVpnAdapter adapter, NatMappingWatcher watcher, bool forceRemap,
        CancellationToken cancellationToken)
    {
        await adapter.Start(new VpnAdapterOptions {
            SessionName = "VhNatTest",
            UseNat = true,
            VirtualIpNetworkV4 = TestNetworkV4,
            VirtualIpNetworkV6 = TestNetworkV6
        }, cancellationToken);

        var mappings = new ConcurrentQueue<NatMapping>();
        watcher.MappingAdded += (_, mapping) => mappings.Enqueue(mapping);
        watcher.Start();
        Assert.IsTrue(watcher.IsStarted);

        // the watch begins on its own thread a moment after the start, so a datagram from a virtual IP to the default
        // gateway goes out again, from another port, until one is told; nobody needs to answer it. A NAT keeps an
        // earlier run's mapping of the same datagram for minutes, which is no new one, hence a port of its own each time
        var destination = new IPEndPoint(GetDefaultGatewayV4(), 9);
        while (true) {
            var source = new IPEndPoint(IPAddress.Parse("10.250.0.2"), Random.Shared.Next(20000, 60000));

            // the host's own datagram from that port to the same destination takes the port first, so the NAT must
            // give the connection another, which only the reply's side of a mapping has
            if (forceRemap)
                SendFromHost(source.Port, destination);

            var packet = PacketBuilder.BuildUdp(source, destination, "nat-test"u8);
            packet.UpdateAllChecksums();
            adapter.SendPacketQueued(packet);

            var mapping = await WaitForMapping(mappings, source.ToValue(), cancellationToken);
            if (mapping == null)
                continue;

            Assert.AreEqual(IpProtocol.Udp, mapping.Value.Protocol);
            Assert.AreEqual(destination.ToValue(), mapping.Value.DestinationEndPoint);
            Assert.IsFalse(TestNetworkV4.Contains(mapping.Value.MappedEndPoint.AddressValue));
            Assert.AreNotEqual(0, mapping.Value.MappedEndPoint.Port);
            if (forceRemap)
                Assert.AreNotEqual(source.Port, mapping.Value.MappedEndPoint.Port);

            break;
        }

        watcher.Stop();
        Assert.IsFalse(watcher.IsStarted);
    }

    private static async Task<NatMapping?> WaitForMapping(ConcurrentQueue<NatMapping> mappings,
        IpEndPointValue source, CancellationToken cancellationToken)
    {
        for (var i = 0; i < 40; i++) {
            foreach (var mapping in mappings)
                if (mapping.SourceEndPoint == source)
                    return mapping;

            await Task.Delay(50, cancellationToken);
        }

        return null;
    }

    private static void SendFromHost(int port, IPEndPoint destination)
    {
        using var udpClient = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        udpClient.Send("nat-test"u8.ToArray(), destination);
    }

    private static IPAddress GetDefaultGatewayV4()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
                   .Where(x => x.OperationalStatus == OperationalStatus.Up)
                   .SelectMany(x => x.GetIPProperties().GatewayAddresses)
                   .Select(x => x.Address)
                   .FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork && !x.Equals(IPAddress.Any))
               ?? throw new InvalidOperationException("The host has no IPv4 default gateway.");
    }

    private static NatMapping CreateMapping(string source, string mapped)
    {
        return new NatMapping(IpProtocol.Tcp,
            SourceEndPoint: IPEndPoint.Parse(source).ToValue(),
            MappedEndPoint: IPEndPoint.Parse(mapped).ToValue(),
            DestinationEndPoint: IPEndPoint.Parse("198.51.100.9:443").ToValue(),
            CreatedTime: DateTime.UtcNow);
    }

    // a netlink message of conntrack's, as the kernel sends one: the header, nfgenmsg, then the two tuples
    private static byte[] ConntrackMessage(ushort type, IpProtocol protocol, IPEndPoint source,
        IPEndPoint destination, IPEndPoint mapped, bool withPorts = true, IPEndPoint? replySource = null)
    {
        const ushort nested = 0x8000;
        var body = Concat(
            [source.AddressFamily == AddressFamily.InterNetwork ? (byte)2 : (byte)10, 0, 0, 0],
            Attribute(1 | nested, Tuple(protocol, source, destination, withPorts)),
            Attribute(2 | nested, Tuple(protocol, replySource ?? destination, mapped, withPorts)));
        var header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(header.Length + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), type);
        return Concat(header, body);
    }

    // WinNAT's event of a new session, version 1: two lengths of SOCKADDRs, each before its two addresses, the protocol,
    // the lifetime, the TCP state, then the compartment, which version 0 does not have
    private static byte[] WinNatSessionEvent(IpProtocol protocol, IPEndPoint source, IPEndPoint destination,
        IPEndPoint mapped)
    {
        return Concat(UInt32(16), SockaddrIn(source), SockaddrIn(destination), UInt32(16), SockaddrIn(mapped),
            SockaddrIn(destination), UInt32((uint)protocol), UInt32(120), UInt32(0), UInt32(1));
    }

    private static byte[] SockaddrIn(IPEndPoint endPoint)
    {
        var bytes = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, 2);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)endPoint.Port);
        endPoint.Address.GetAddressBytes().CopyTo(bytes, 4);
        return bytes;
    }

    private static byte[] UInt32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Tuple(IpProtocol protocol, IPEndPoint source, IPEndPoint destination, bool withPorts)
    {
        const ushort nested = 0x8000;
        var isV4 = source.AddressFamily == AddressFamily.InterNetwork;
        var ip = Concat(
            Attribute(isV4 ? (ushort)1 : (ushort)3, source.Address.GetAddressBytes()),
            Attribute(isV4 ? (ushort)2 : (ushort)4, destination.Address.GetAddressBytes()));
        var proto = withPorts
            ? Concat(Attribute(1, [(byte)protocol]), Attribute(2, Port(source.Port)), Attribute(3, Port(destination.Port)))
            : Attribute(1, [(byte)protocol]);
        return Concat(Attribute(1 | nested, ip), Attribute(2 | nested, proto));
    }

    private static byte[] Port(int port)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)port);
        return bytes;
    }

    private static byte[] Attribute(int type, byte[] payload)
    {
        var length = 4 + payload.Length;
        var attribute = new byte[(length + 3) & ~3];
        BinaryPrimitives.WriteUInt16LittleEndian(attribute, (ushort)length);
        BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(2), (ushort)type);
        payload.CopyTo(attribute, 4);
        return attribute;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        return parts.SelectMany(x => x).ToArray();
    }
}
