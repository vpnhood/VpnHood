using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Core.Server.NetProtection;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Core.Tunneling.Exceptions;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Core.Tunneling.Sockets;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Streams;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Test.Device;
using VpnHood.Test.Extensions;
using VpnHood.Test.Packets;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests.Servers;

// The server's block of BitTorrent: what it knows, and each way its users' traffic leaves the server
[TestClass]
public class BitTorrentBlockTest : TestBase
{
    private const int ForwardedBytesLength = 64;

    // one of a message's fixed bytes changed, and it is another protocol's; the rest is the app's to choose
    [TestMethod]
    public void The_detector_knows_a_message_by_its_fixed_bytes()
    {
        AssertFixedBytes(BitTorrentMessages.PeerHandshake, Enumerable.Range(0, 20).ToArray(), IsTcpMatch);
        AssertFixedBytes(BitTorrentMessages.DhtPing, Enumerable.Range(0, 12).ToArray(), IsUdpMatch);
        AssertFixedBytes(BitTorrentMessages.DhtJoinPing, Enumerable.Range(0, 19).ToArray(), IsUdpMatch);
        AssertFixedBytes(BitTorrentMessages.TrackerConnect, Enumerable.Range(0, 12).ToArray(), IsUdpMatch);
        AssertFixedBytes(BitTorrentMessages.UtpStart, [0, 1, 8, 9, 10, 11, 18, 19], IsUdpMatch);
    }

    // a payload cut short is no message, and only uTP's start has nothing after it
    [TestMethod]
    public void The_detector_knows_a_message_by_its_length()
    {
        AssertLengths(BitTorrentMessages.PeerHandshake, minLength: 20, maxLength: int.MaxValue, IsTcpMatch);
        AssertLengths(BitTorrentMessages.DhtPing, minLength: 12, maxLength: int.MaxValue, IsUdpMatch);
        AssertLengths(BitTorrentMessages.DhtJoinPing, minLength: 19, maxLength: int.MaxValue, IsUdpMatch);
        AssertLengths(BitTorrentMessages.TrackerConnect, minLength: 16, maxLength: int.MaxValue, IsUdpMatch);
        AssertLengths(BitTorrentMessages.UtpStart, minLength: 20, maxLength: 20, IsUdpMatch);
    }

    // a web tracker's request passes too: knowing it would take reading its URL, which the servers never do
    [TestMethod]
    [DataRow("GET / HTTP/1.1\r\nHost: example.com\r\n\r\n")]
    [DataRow("GET /announce?info_hash=%124Vx%9A&peer_id=-LT2090-abcdefghijkl&port=6881 HTTP/1.1\r\n\r\n")]
    [DataRow("SSH-2.0-OpenSSH_9.9\r\n")]
    [DataRow("EHLO example.com\r\n")]
    [DataRow("BitTorrent protocol")]
    public void The_detector_passes_other_tcp_openings(string text)
    {
        Assert.IsFalse(BitTorrentDetector.MatchesTcp(System.Text.Encoding.ASCII.GetBytes(text)));
    }

    [TestMethod]
    [DataRow("12340100000100000000000003777777076578616D706C6503636F6D0000010001", "DNS query")]
    [DataRow("0001000021" + "12A442B7E7A701BC34D686FA87DFAE", "STUN binding request")]
    [DataRow("41000000000000000000000000000000000000000000", "QUIC packet with a short header")]
    [DataRow("C30000000108F067A5502A4262B5000000000000", "QUIC packet with a long header, 20 bytes of it")]
    [DataRow("0100000041000000000000000000000000000000", "WireGuard handshake, 20 bytes of it")]
    [DataRow("16FEFD000000000000000000", "DTLS record")]
    [DataRow("800000000000000000000000", "RTP packet")]
    [DataRow("64313A7264323A696432303A6162636465666768696A", "an answer to a search for peers")]
    [DataRow("410000003F800000000000003F8000003F800000", "five numbers: 8, 1, 0, 1 and 1")]
    [DataRow("4100000000000000000000000000000000000000", "a short text in a field of 20 bytes")]
    public void The_detector_passes_other_udp_messages(string hex, string name)
    {
        Assert.IsFalse(BitTorrentDetector.MatchesUdp(Convert.FromHexString(hex)), name);
    }

    // a thousand of them, as their bytes are chance's
    [TestMethod]
    public void The_detector_knows_an_encrypted_peers_first_message()
    {
        for (var i = 0; i < 1000; i++)
            Assert.IsTrue(BitTorrentDetector.MayBeEncryptedPeer(BitTorrentMessages.CreateEncryptedStart(i % 513).Span));

        Assert.IsFalse(BitTorrentDetector.MayBeEncryptedPeer(BitTorrentMessages.CreateEncryptedStart(0).Span[..95]));
        Assert.IsFalse(BitTorrentDetector.MayBeEncryptedPeer(BitTorrentMessages.CreateEncryptedStart(513).Span));
    }

    // messages of that length: TLS's hello, a text in base64, which has the most letters a text can have, and fields
    [TestMethod]
    public void The_detector_passes_other_first_messages_as_long_as_an_encrypted_peers()
    {
        var hello = BitTorrentMessages.CreateEncryptedStart().ToArray();
        hello[0] = 0x16;
        hello[1] = 0x03;
        var text = System.Text.Encoding.ASCII.GetBytes(
            Convert.ToBase64String(BitTorrentMessages.CreateEncryptedStart().Span));

        var fields = Enumerable.Range(0, 50).SelectMany(x => new byte[] { 0, 0, 1, (byte)x }).ToArray();
        Assert.IsFalse(BitTorrentDetector.MayBeEncryptedPeer(hello));
        Assert.IsFalse(BitTorrentDetector.MayBeEncryptedPeer(text));
        Assert.IsFalse(BitTorrentDetector.MayBeEncryptedPeer(fields));
    }

    // its first bytes are random, as another app's may be: they go only where the session shows BitTorrent besides
    [TestMethod]
    public void An_encrypted_peer_is_blocked_only_beside_BitTorrent()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true);
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1000, isSyn: true));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1001, isRandom: true));

        // once it does, a new connection's first data is refused, and so is the app's TCP sending it again
        BlockSearch(netProtector);
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: uint.MaxValue, isSyn: true));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: 0));
        Assert.IsFalse(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: 0, isRandom: true));
        Assert.IsFalse(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: 0, isRandom: true));

        // not what a connection sends later, nor one to a port of the web's
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: 500, isRandom: true));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.3:443", sequenceNumber: 2000, isSyn: true));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.3:443", sequenceNumber: 2001, isRandom: true));
    }

    // a torrent app that runs as the VPN connects begins its connections and shows itself in the same moment, and their
    // first data comes a round trip later
    [TestMethod]
    public void An_encrypted_peer_begun_just_before_the_session_shows_BitTorrent_is_blocked()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true, maxTcpConnectsPerSecond: int.MaxValue);
        for (var i = 0; i < 120; i++)
            Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000, isSyn: true));

        BlockSearch(netProtector);
        for (var i = 120; i < 1024; i++)
            Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000, isSyn: true));

        for (var i = 0; i < 1024; i++)
            Assert.IsFalse(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000 + 1, isRandom: true));
    }

    // Linux and Android give two connections to different destinations one source port, so a torrent app's unanswered
    // connection may share its port with another app's that is open: what that one goes on sending is its own
    [TestMethod]
    public void An_open_connection_that_shares_its_source_port_with_a_peers_goes_on()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true);
        BlockSearch(netProtector);
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:5228", sequenceNumber: 1000, isSyn: true));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:5228", sequenceNumber: 1001));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: 70_000, isSyn: true));
        for (var i = 1u; i <= 100; i++)
            Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:5228", sequenceNumber: 1001 + i * 196, isRandom: true));

        // and the peer's is still known
        Assert.IsFalse(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: 70_001, isRandom: true));
    }

    // One peer that gets through is enough for a whole download. A torrent app tries hundreds of them at once, and its TCP
    // sends each unanswered SYN again and again: none of that may push a connection out before its first data comes
    [TestMethod]
    public void An_encrypted_peer_is_known_among_thousands_of_tries()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true, maxTcpConnectsPerSecond: int.MaxValue);
        BlockSearch(netProtector);
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1000, isSyn: true));
        for (var i = 0; i < 4000; i++)
            Assert.IsTrue(SendTcp(netProtector, "192.0.2.2:40000", sequenceNumber: (uint)(i % 500 + 2) * 1000, isSyn: true));

        Assert.IsFalse(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1001, isRandom: true));
    }

    // a session that runs for long keeps its latest connections, and those it has once it shows BitTorrent
    [TestMethod]
    public void The_latest_connections_stay_known_once_the_session_shows_BitTorrent()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true, maxTcpConnectsPerSecond: int.MaxValue);
        for (var i = 0; i < 300; i++)
            Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000, isSyn: true));

        BlockSearch(netProtector);
        for (var i = 300; i < 1196; i++)
            Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000, isSyn: true));

        // the 128 before the sign and the 896 after it
        for (var i = 172; i < 1196; i++)
            Assert.IsFalse(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000 + 1, isRandom: true));
    }

    // a SYN over the session's limit never leaves the server, so it is no connection to remember
    [TestMethod]
    public void An_encrypted_peer_is_known_after_a_flood_of_refused_connects()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true, maxTcpConnectsPerSecond: 1);
        BlockSearch(netProtector);
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1000, isSyn: true));
        for (var i = 2; i < 3000; i++)
            SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: (uint)i * 1000, isSyn: true);

        Assert.IsFalse(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1001, isRandom: true));
    }

    // a refused one is no sign of BitTorrent: another app that goes on trying gets through once the torrent app is gone
    [TestMethod]
    public async Task An_encrypted_peer_passes_once_the_session_has_shown_no_BitTorrent_for_a_while()
    {
        using var bitTorrentBlocker = new BitTorrentBlocker(new LogScope(), new TestNetProtectorCallbacks()) {
            SignLifetime = TimeSpan.FromMilliseconds(500)
        };

        var destinationEndPoint = IPEndPoint.Parse("192.0.2.1:6881").ToValue();
        var encryptedStart = BitTorrentMessages.CreateEncryptedStart();
        using var synPacket = BuildTcp("10.10.0.2:5001", "192.0.2.1:6881", ReadOnlyMemory<byte>.Empty);
        synPacket.ExtractTcp().SequenceNumber = 1000;
        synPacket.ExtractTcp().Synchronize = true;
        using var dataPacket = BuildTcp("10.10.0.2:5001", "192.0.2.1:6881", encryptedStart);
        dataPacket.ExtractTcp().SequenceNumber = 1001;

        // a forwarded one, and one sent as packets
        bitTorrentBlocker.ReportSign(IpProtocol.Udp, destinationEndPoint);
        Assert.IsTrue(bitTorrentBlocker.VerifyTcpPacket(synPacket.ExtractTcp(), destinationEndPoint));
        Assert.IsFalse(bitTorrentBlocker.VerifyTcpPacket(dataPacket.ExtractTcp(), destinationEndPoint));
        Assert.IsFalse(bitTorrentBlocker.VerifyFirstBytes(encryptedStart.Span, destinationEndPoint));
        await AssertEqualsWait(true, () => bitTorrentBlocker.VerifyFirstBytes(encryptedStart.Span, destinationEndPoint));
        Assert.IsTrue(bitTorrentBlocker.VerifyTcpPacket(dataPacket.ExtractTcp(), destinationEndPoint));
    }

    // turned off and on again, the block starts afresh
    [TestMethod]
    public void A_block_turned_off_forgets_what_the_session_showed()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true);
        BlockSearch(netProtector);
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1000, isSyn: true));
        Assert.IsFalse(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1001, isRandom: true));
        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: false));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1001, isRandom: true));
        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: true));
        Assert.IsTrue(SendTcp(netProtector, "192.0.2.1:40000", sequenceNumber: 1001, isRandom: true));
    }

    [TestMethod]
    public void A_net_protector_blocks_BitTorrent_only_while_it_is_told_to()
    {
        var callbacks = new TestNetProtectorCallbacks();
        using var netProtector = CreateNetProtector(blockBitTorrent: false, callbacks);
        AssertPackets(netProtector, isPassed: true);
        Assert.AreEqual(0, callbacks.BitTorrentCount);

        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: true));
        AssertPackets(netProtector, isPassed: false);
        Assert.AreNotEqual(0, callbacks.BitTorrentCount);

        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: false));
        AssertPackets(netProtector, isPassed: true);
    }

    // a SYN that carries data, and a packet whose IPv6 header is not the only one before its message
    [TestMethod]
    public void A_net_protector_finds_the_handshake_in_any_packet_that_carries_it()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true);
        using var synPacket = BuildTcp("10.10.0.2:5000", "192.0.2.1:6881", BitTorrentMessages.PeerHandshake);
        synPacket.ExtractTcp().Synchronize = true;
        Assert.IsFalse(Verify(netProtector, synPacket));

        using var ipV6Packet = BuildTcp("[2001:db8::1]:5000", "[2001:db8::2]:6881", BitTorrentMessages.PeerHandshake);
        Assert.IsFalse(Verify(netProtector, ipV6Packet));

        using var extendedPacket = IpV6ExtensionHeaderBuilder.Insert(ipV6Packet,
            IpV6ExtensionHeaderBuilder.Options(IpProtocol.IPv6HopByHopOptions));

        Assert.IsTrue(netProtector.VerifyReadable(extendedPacket));
        Assert.IsFalse(Verify(netProtector, extendedPacket));
    }

    // a peer may listen on DNS's port, where its messages are still BitTorrent's and spend none of DNS's budget
    [TestMethod]
    public void A_net_protector_blocks_BitTorrent_on_the_dns_port_and_leaves_dns_its_budget()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true, maxUdpDnsPacketsPerSecond: 1);
        for (var i = 0; i < 10; i++) {
            using var ipPacket = BuildUdp("10.10.0.2:5000", "192.0.2.1:53", BitTorrentMessages.DhtPing);
            Assert.IsFalse(Verify(netProtector, ipPacket));
        }

        using var dnsPacket = PacketBuilder.BuildDns(IPEndPoint.Parse("10.10.0.2:5000"), IPEndPoint.Parse("192.0.2.1:53"),
            "example.com");

        Assert.IsTrue(Verify(netProtector, dnsPacket));
    }

    // A torrent app sends its searches many times a second: the session, which writes a line of its track log for each
    // call, hears of the first since the last report alone
    [TestMethod]
    [DoNotParallelize] // at the log's Debug level, which is the process's, every event is a report
    public async Task A_net_protector_tells_its_session_once_a_report()
    {
        var minLogLevel = VhLogger.MinLogLevel;
        try {
            VhLogger.MinLogLevel = LogLevel.Information;
            var callbacks = new TestNetProtectorCallbacks();
            using var netProtector = CreateNetProtector(blockBitTorrent: true, callbacks);
            for (var i = 0; i < 1000; i++)
                BlockSearch(netProtector);

            // a second one where a report came meanwhile, and one more after the next report
            var count = callbacks.BitTorrentCount;
            Assert.IsTrue(count is 1 or 2, $"Count: {count}");
            await AssertEqualsWait(true, () => {
                BlockSearch(netProtector);
                return callbacks.BitTorrentCount > count;
            });
        }
        finally {
            VhLogger.MinLogLevel = minLogLevel;
        }
    }

    // a packet that comes as its session closes is refused still, and tells the session nothing more
    [TestMethod]
    public void A_closed_net_protector_refuses_BitTorrent_in_silence()
    {
        var callbacks = new TestNetProtectorCallbacks();
        var netProtector = CreateNetProtector(blockBitTorrent: true, callbacks);
        netProtector.Dispose();
        BlockSearch(netProtector);
        Assert.AreEqual(0, callbacks.BitTorrentCount);
    }

    // a session's packets through the server's VPN adapter, each from a port of its own, so what comes out tells which
    // went through
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_session_keeps_BitTorrent_packets_from_the_way_out(bool blockBitTorrent)
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        await using var vpnAdapter = new RecordingVpnAdapter();
        await vpnAdapter.Start(new VpnAdapterOptions {
            SessionName = null,
            VirtualIpNetworkV4 = IpNetwork.Parse("10.10.0.1/16"),
            DnsServers = []
        }, TestCt);

        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent), vpnAdapter);
        await using var channel = new TestPacketChannel();
        session.Tunnel.AddChannel(channel);
        channel.Receive(BuildTcp("10.10.0.2:5001", "192.0.2.1:6881", BitTorrentMessages.PeerHandshake));
        channel.Receive(BuildUdp("10.10.0.2:5002", "192.0.2.1:6881", BitTorrentMessages.DhtPing));
        channel.Receive(BuildUdp("10.10.0.2:5003", "192.0.2.1:6969", BitTorrentMessages.TrackerConnect));
        channel.Receive(BuildUdp("10.10.0.2:5004", "192.0.2.1:443", BitTorrentMessages.UtpStart));
        channel.Receive(BuildTcp("10.10.0.2:5005", "192.0.2.1:6881", "SSH-2.0-OpenSSH_9.9\r\n"u8.ToArray()));
        channel.Receive(BuildUdp("10.10.0.2:5006", "192.0.2.1:6881", new byte[20]));

        // the adapter takes them in their order, so the last one out ends the wait
        await AssertEqualsWait(5006, () => vpnAdapter.SourcePorts.LastOrDefault());
        CollectionAssert.AreEqual(
            blockBitTorrent ? new[] { 5005, 5006 } : new[] { 5001, 5002, 5003, 5004, 5005, 5006 },
            vpnAdapter.SourcePorts.ToArray());
    }

    // the same where the server has no VPN adapter and forwards the packets by its own sockets
    [TestMethod]
    public async Task A_session_keeps_BitTorrent_packets_from_its_forwarders()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent: true));
        await using var channel = new TestPacketChannel();
        session.Tunnel.AddChannel(channel);

        // the first datagram to arrive is the last one sent
        using var destination = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var destinationEndPoint = $"127.0.0.1:{((IPEndPoint?)destination.Client.LocalEndPoint)?.Port}";
        ReadOnlyMemory<byte> otherMessage = "another app's"u8.ToArray();
        channel.Receive(BuildUdp("10.10.0.2:5001", destinationEndPoint, BitTorrentMessages.DhtPing));
        channel.Receive(BuildUdp("10.10.0.2:5001", destinationEndPoint, BitTorrentMessages.TrackerConnect));
        channel.Receive(BuildUdp("10.10.0.2:5001", destinationEndPoint, BitTorrentMessages.UtpStart));
        channel.Receive(BuildUdp("10.10.0.2:5001", destinationEndPoint, otherMessage));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        var result = await destination.ReceiveAsync(timeoutCts.Token);
        CollectionAssert.AreEqual(otherMessage.ToArray(), result.Buffer);
    }

    [TestMethod]
    public async Task A_forwarded_peer_is_cut_off_before_its_destination_hears_it()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent: true));
        using var connection = await Forward(session);
        var trackText = $"DstPort {connection.DestinationEndPoint.Port,-5}";
        TestLogCapture.Instance.CaptureTrackLines(trackText);

        await connection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        AssertShortOfHandshake(await ReadToEnd(connection.DestinationStream));
        Assert.IsEmpty(await ReadToEnd(connection.AppStream));
        await AssertEqualsWait(0, () => session.TcpChannelCount);

        // the track log tells it, for an abuse report's time and session, after the connection's own line
        var trackLines = TestLogCapture.Instance.GetTrackLines(trackText);
        Assert.HasCount(1, trackLines);
        StringAssert.Contains(trackLines[0], "BitTorrent");
    }

    // each piece goes on as it comes, and the handshake still ends short
    [TestMethod]
    public async Task A_forwarded_handshake_in_pieces_is_cut_off_before_its_last_byte()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent: true));
        using var connection = await Forward(session);

        await connection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake[..7], TestCt);
        await AssertArrives(connection.DestinationStream, BitTorrentMessages.PeerHandshake[..7]);
        await connection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake[7..], TestCt);
        AssertShortOfHandshake(await ReadToEnd(connection.DestinationStream), arrivedBefore: 7);
        Assert.IsEmpty(await ReadToEnd(connection.AppStream));
    }

    // With SSH, SMTP or FTP the destination speaks first: a block that waited for the app's first bytes would hang there
    [TestMethod]
    public async Task A_forwarded_connection_whose_destination_speaks_first_goes_on()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent: true));
        using var connection = await Forward(session);

        ReadOnlyMemory<byte> banner = "220 example.com ready\r\n"u8.ToArray();
        await connection.DestinationStream.WriteAsync(banner, TestCt);
        await AssertArrives(connection.AppStream, banner);

        // the handshake's own bytes pass too, where they are not the app's first
        ReadOnlyMemory<byte> greeting = "EHLO example.com\r\n"u8.ToArray();
        await connection.AppStream.WriteAsync(greeting, TestCt);
        await AssertArrives(connection.DestinationStream, greeting);
        await connection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        await AssertArrives(connection.DestinationStream, BitTorrentMessages.PeerHandshake);
        Assert.AreEqual(1, session.TcpChannelCount);
    }

    [TestMethod]
    public async Task A_forwarded_encrypted_peer_is_cut_off_only_beside_BitTorrent()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent: true));
        var encryptedStart = BitTorrentMessages.CreateEncryptedStart();
        using var connection = await Forward(session);
        await connection.AppStream.WriteAsync(encryptedStart, TestCt);
        await AssertArrives(connection.DestinationStream, encryptedStart);

        // the app's search for peers goes by UDP, as packets
        await using var channel = new TestPacketChannel();
        session.Tunnel.AddChannel(channel);
        channel.Receive(BuildUdp("10.10.0.2:5001", "192.0.2.1:6881", BitTorrentMessages.DhtPing));
        using var peerConnection = await Forward(session);
        await peerConnection.AppStream.WriteAsync(encryptedStart, TestCt);
        Assert.IsEmpty(await ReadToEnd(peerConnection.DestinationStream));
        Assert.IsEmpty(await ReadToEnd(peerConnection.AppStream));

        // another app's connection goes on meanwhile, whatever it sends after its first bytes
        using var otherConnection = await Forward(session);
        ReadOnlyMemory<byte> greeting = "GET / HTTP/1.1\r\n\r\n"u8.ToArray();
        await otherConnection.AppStream.WriteAsync(greeting, TestCt);
        await AssertArrives(otherConnection.DestinationStream, greeting);
        await otherConnection.AppStream.WriteAsync(encryptedStart, TestCt);
        await AssertArrives(otherConnection.DestinationStream, encryptedStart);
    }

    // a connection open already goes on, as the block judges only its first bytes; the next one is judged
    [TestMethod]
    public async Task A_new_block_takes_a_live_sessions_next_forwarded_connection()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        using var netFilter = new NetFilter();
        using var session = CreateSession(accessManager, CreatePolicy(netFilter, blockBitTorrent: false));
        using var openConnection = await Forward(session);

        session.ApplyPolicy(CreatePolicy(netFilter, blockBitTorrent: true), []);
        using var blockedConnection = await Forward(session);
        await blockedConnection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        AssertShortOfHandshake(await ReadToEnd(blockedConnection.DestinationStream));
        await openConnection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        await AssertArrives(openConnection.DestinationStream, BitTorrentMessages.PeerHandshake);

        session.ApplyPolicy(CreatePolicy(netFilter, blockBitTorrent: false), []);
        using var nextConnection = await Forward(session);
        await nextConnection.AppStream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        await AssertArrives(nextConnection.DestinationStream, BitTorrentMessages.PeerHandshake);
    }

    // An app's connection through a client and a server: the handshake and more are on their way before the server answers,
    // and what the refusal leaves unread must not reach the next request, which takes the same tunnel connection
    [TestMethod]
    [DoNotParallelize] // asserts exact connection-reuse counts
    public async Task A_refused_peer_leaves_its_tunnel_connection_to_the_next_request()
    {
        var accessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        accessManagerOptions.NetFilterOptions.BlockBitTorrent = true;
        await using var server = await TestHelper.CreateServer(accessManagerOptions);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(
            TestHelper.CreateClientOptions(token, useTcpForwarding: true));

        var localEndPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(TestHelper.TestIps.LocalTestIps[2]);
        using var destinationListener = new TcpListener(localEndPoint);
        destinationListener.Start();
        await SendRefusedPeer(destinationListener);
        await AssertEqualsWait(true, () => GetConnectorStatus(client).FreeConnectionCount > 0);
        var createdCount = GetConnectorStatus(client).CreatedConnectionCount;
        var reusedCount = GetConnectorStatus(client).ReusedConnectionSucceededCount;

        // another refused one, then an ordinary request
        await SendRefusedPeer(destinationListener);
        await AssertEqualsWait(true, () => GetConnectorStatus(client).FreeConnectionCount > 0);
        Assert.AreEqual(reusedCount + 1, GetConnectorStatus(client).ReusedConnectionSucceededCount);
        await TestHelper.Test_Https();
        Assert.AreEqual(reusedCount + 2, GetConnectorStatus(client).ReusedConnectionSucceededCount);
        Assert.AreEqual(createdCount, GetConnectorStatus(client).CreatedConnectionCount);
        await AssertEqualsWait(0, () => server.GetSession(client).Tunnel.StreamForwardingChannelCount);
        Assert.AreEqual(ClientState.Connected, client.State);
    }

    // with the block off, the connection is the one the session made, with nothing over it
    [TestMethod]
    public void A_net_protector_leaves_a_connection_as_it_is_while_the_block_is_off()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: false);
        using var hostConnection = new TestStreamConnection(new WriteRecordingStream([]));
        Assert.AreSame(hostConnection, netProtector.ProtectHostConnection(hostConnection));

        // and once it was on
        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: true));
        Assert.AreNotSame(hostConnection, netProtector.ProtectHostConnection(hostConnection));
        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: false));
        Assert.AreSame(hostConnection, netProtector.ProtectHostConnection(hostConnection));
    }

    // a byte at a time, the last one of the pattern is refused, and so is everything after it
    [TestMethod]
    public async Task A_protected_connection_refuses_the_handshakes_last_byte_and_all_after_it()
    {
        var callbacks = new TestNetProtectorCallbacks();
        using var netProtector = CreateNetProtector(blockBitTorrent: true, callbacks);
        var stream = new WriteRecordingStream([]);
        await using var hostConnection = netProtector.ProtectHostConnection(new TestStreamConnection(stream));
        for (var i = 0; i < 19; i++)
            await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake.Slice(i, 1), TestCt);

        Assert.HasCount(19, stream.Writes);
        Assert.AreEqual(0, callbacks.BitTorrentCount);
        await Assert.ThrowsExactlyAsync<NetFilterException>(async () =>
            await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake.Slice(19, 1), TestCt));

        Assert.AreEqual(1, callbacks.BitTorrentCount);
        await Assert.ThrowsExactlyAsync<NetFilterException>(async () =>
            await hostConnection.Stream.WriteAsync("more"u8.ToArray(), TestCt));

        Assert.HasCount(19, stream.Writes);
    }

    // the block turned off before the app has sent the whole handshake leaves the connection alone, turned on again too
    [TestMethod]
    public async Task A_protected_connection_that_writes_while_the_block_is_off_is_judged_no_more()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true);
        var stream = new WriteRecordingStream([]);
        await using var hostConnection = netProtector.ProtectHostConnection(new TestStreamConnection(stream));
        await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake[..7], TestCt);
        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: false));
        await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake[7..], TestCt);
        netProtector.ApplyOptions(CreateNetProtectorOptions(blockBitTorrent: true));
        await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        Assert.HasCount(3, stream.Writes);
    }

    // 7 bytes of the handshake and then another protocol's: what comes after is never compared with its start again
    [TestMethod]
    public async Task A_protected_connection_passes_bytes_that_only_begin_like_the_handshake()
    {
        using var netProtector = CreateNetProtector(blockBitTorrent: true);
        var stream = new WriteRecordingStream([]);
        await using var hostConnection = netProtector.ProtectHostConnection(new TestStreamConnection(stream));
        await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake[..7], TestCt);
        await hostConnection.Stream.WriteAsync("other"u8.ToArray(), TestCt);
        await hostConnection.Stream.WriteAsync(BitTorrentMessages.PeerHandshake, TestCt);
        Assert.HasCount(3, stream.Writes);
    }

    // a packet of a connection from one source port: its SYN, an ACK with nothing, or random bytes as an encrypted peer's
    private static bool SendTcp(NetProtector netProtector, string destinationEndPoint, uint sequenceNumber,
        bool isSyn = false, bool isRandom = false)
    {
        using var ipPacket = BuildTcp("10.10.0.2:5001", destinationEndPoint,
            isRandom ? BitTorrentMessages.CreateEncryptedStart() : ReadOnlyMemory<byte>.Empty);

        var tcpPacket = ipPacket.ExtractTcp();
        tcpPacket.SequenceNumber = sequenceNumber;
        tcpPacket.Synchronize = isSyn;
        tcpPacket.Acknowledgment = !isSyn;
        return Verify(netProtector, ipPacket);
    }

    private static ConnectorStat GetConnectorStatus(VpnHoodClient client)
    {
        return client.RequiredSession.Status.ConnectorStatus;
    }

    // an app's handshake and 20 KB after it, to a destination of the test's own
    private async Task SendRefusedPeer(TcpListener destinationListener)
    {
        using var app = new TcpClient();
        await app.ConnectAsync(TestHelper.TestIps.MapToRemote((IPEndPoint)destinationListener.LocalEndpoint), TestCt);
        await app.GetStream().WriteAsync(
            BitTorrentMessages.PeerHandshake.ToArray().Concat(new byte[20_000]).ToArray(), TestCt);

        using var destination = await destinationListener.AcceptTcpClientAsync(TestCt);
        AssertShortOfHandshake(await ReadToEnd(destination.GetStream()));
        Assert.IsEmpty(await ReadToEnd(app.GetStream()));
    }

    private static void BlockSearch(NetProtector netProtector)
    {
        using var ipPacket = BuildUdp("10.10.0.2:5000", "192.0.2.1:6881", BitTorrentMessages.DhtPing);
        Assert.IsFalse(Verify(netProtector, ipPacket));
    }

    // What a destination got of a handshake the server cut off: the server may read the app's bytes in pieces, each of
    // which goes on until the one that completes the 20 it knows the handshake by
    private static void AssertShortOfHandshake(IReadOnlyList<byte> arrived, int arrivedBefore = 0)
    {
        Assert.IsLessThan(20, arrivedBefore + arrived.Count);
        CollectionAssert.AreEqual(BitTorrentMessages.PeerHandshake.Slice(arrivedBefore, arrived.Count).ToArray(),
            arrived.ToArray());
    }

    private static bool IsTcpMatch(ReadOnlyMemory<byte> payload) => BitTorrentDetector.MatchesTcp(payload.Span);
    private static bool IsUdpMatch(ReadOnlyMemory<byte> payload) => BitTorrentDetector.MatchesUdp(payload.Span);

    private static void AssertFixedBytes(ReadOnlyMemory<byte> message, IReadOnlyList<int> fixedIndexes,
        Func<ReadOnlyMemory<byte>, bool> isMatch)
    {
        Assert.IsTrue(isMatch(message));
        for (var i = 0; i < message.Length; i++) {
            var changedMessage = message.ToArray();
            changedMessage[i] ^= 0xFF;
            Assert.AreEqual(!fixedIndexes.Contains(i), isMatch(changedMessage), $"Byte {i}");
        }
    }

    private static void AssertLengths(ReadOnlyMemory<byte> message, int minLength, int maxLength,
        Func<ReadOnlyMemory<byte>, bool> isMatch)
    {
        var longMessage = message.ToArray().Concat(new byte[10]).ToArray();
        for (var length = 0; length <= longMessage.Length; length++)
            Assert.AreEqual(length >= minLength && length <= maxLength, isMatch(longMessage[..length]), $"Length {length}");
    }

    // each message in a packet of its own
    private static void AssertPackets(NetProtector netProtector, bool isPassed)
    {
        using var handshakePacket = BuildTcp("10.10.0.2:5000", "192.0.2.1:6881", BitTorrentMessages.PeerHandshake);
        using var dhtPacket = BuildUdp("10.10.0.2:5000", "192.0.2.1:6881", BitTorrentMessages.DhtPing);
        using var trackerPacket = BuildUdp("10.10.0.2:5000", "192.0.2.1:6969", BitTorrentMessages.TrackerConnect);
        using var utpPacket = BuildUdp("10.10.0.2:5000", "192.0.2.1:443", BitTorrentMessages.UtpStart);
        Assert.AreEqual(isPassed, Verify(netProtector, handshakePacket));
        Assert.AreEqual(isPassed, Verify(netProtector, dhtPacket));
        Assert.AreEqual(isPassed, Verify(netProtector, trackerPacket));
        Assert.AreEqual(isPassed, Verify(netProtector, utpPacket));

        // the rest passes either way
        using var tcpPacket = BuildTcp("10.10.0.2:5000", "192.0.2.1:6881", "GET / HTTP/1.1\r\n"u8.ToArray());
        using var emptyTcpPacket = BuildTcp("10.10.0.2:5000", "192.0.2.1:6881", ReadOnlyMemory<byte>.Empty);
        using var emptyUdpPacket = BuildUdp("10.10.0.2:5000", "192.0.2.1:6881", ReadOnlyMemory<byte>.Empty);
        using var pingPacket = PacketBuilder.BuildIcmpEchoRequest(IPAddress.Parse("10.10.0.2"),
            IPAddress.Parse("192.0.2.1"), BitTorrentMessages.DhtPing.Span);

        Assert.IsTrue(Verify(netProtector, tcpPacket));
        Assert.IsTrue(Verify(netProtector, emptyTcpPacket));
        Assert.IsTrue(Verify(netProtector, emptyUdpPacket));
        Assert.IsTrue(Verify(netProtector, pingPacket));
    }

    private static bool Verify(NetProtector netProtector, IpPacket ipPacket)
    {
        return netProtector.VerifyPacket(ipPacket, ipPacket.Protocol, ipPacket.GetDestinationEndPoint());
    }

    private static IpPacket BuildTcp(string sourceEndPoint, string destinationEndPoint, ReadOnlyMemory<byte> payload)
    {
        return PacketBuilder.BuildTcp(IPEndPoint.Parse(sourceEndPoint), IPEndPoint.Parse(destinationEndPoint), [],
            payload.Span);
    }

    private static IpPacket BuildUdp(string sourceEndPoint, string destinationEndPoint, ReadOnlyMemory<byte> payload)
    {
        return PacketBuilder.BuildUdp(IPEndPoint.Parse(sourceEndPoint), IPEndPoint.Parse(destinationEndPoint),
            payload.Span);
    }

    private static NetProtector CreateNetProtector(bool blockBitTorrent, INetProtectorCallbacks? callbacks = null,
        int maxUdpDnsPacketsPerSecond = 1000, int maxTcpConnectsPerSecond = 1000)
    {
        return new NetProtector(
            CreateNetProtectorOptions(blockBitTorrent, maxUdpDnsPacketsPerSecond, maxTcpConnectsPerSecond), new LogScope(),
            callbacks ?? new TestNetProtectorCallbacks());
    }

    private static NetProtectorOptions CreateNetProtectorOptions(bool blockBitTorrent,
        int maxUdpDnsPacketsPerSecond = 1000, int maxTcpConnectsPerSecond = 1000)
    {
        return new NetProtectorOptions {
            MaxUdpDnsPacketsPerSecond = maxUdpDnsPacketsPerSecond,
            MaxTcpConnectsPerSecond = maxTcpConnectsPerSecond,
            NetScanLimit = null,
            NetScanTimeout = null,
            BlockBitTorrent = blockBitTorrent
        };
    }

    private static SessionPolicy CreatePolicy(NetFilter netFilter, bool blockBitTorrent)
    {
        return new SessionPolicy(netFilter, new NetFilterOptions { BlockBitTorrent = blockBitTorrent },
            new SessionOptions(), new TrackingOptions { TrackTcp = true, TrackUdp = true, TrackDestinationPort = true });
    }

    private static Session CreateSession(IAccessManager accessManager, SessionPolicy policy,
        IVpnAdapter? vpnAdapter = null)
    {
        // each socket bound, as the server's are: its UDP forwarders listen on theirs before they send
        return new Session(accessManager, vpnAdapter, new BindingSocketFactory(new TestSocketFactory()),
            new SessionResponseEx { ErrorCode = SessionErrorCode.Ok, SessionId = 1, SessionKey = new byte[16] },
            policy, new SessionExtraData(),
            new VirtualIpBundle { IpV4 = IPAddress.Parse("10.10.0.2"), IpV6 = IPAddress.Parse("fd00::2") },
            allowTcpPacket: true, allowTcpForwarding: true, startPadding: null);
    }

    // opens a connection through the session to a destination of its own, and reads the server's word that it is through
    private async Task<ForwardedConnection> Forward(Session session)
    {
        using var destinationListener = new TcpListener(IPAddress.Loopback, 0);
        destinationListener.Start();
        var destinationEndPoint = (IPEndPoint)destinationListener.LocalEndpoint;
        var destinationTask = destinationListener.AcceptTcpClientAsync(TestCt).AsTask();

        using var tunnelListener = new TcpListener(IPAddress.Loopback, 0);
        tunnelListener.Start();
        var tunnelTask = tunnelListener.AcceptTcpClientAsync(TestCt).AsTask();
        var app = new TcpClient();
        await app.ConnectAsync((IPEndPoint)tunnelListener.LocalEndpoint, TestCt);

        await session.ProcessTcpForwardingChannelRequest(new TcpForwardingChannelRequest {
            RequestId = "forward",
            SessionId = session.SessionId,
            SessionKey = session.SessionKey,
            DestinationEndPoint = destinationEndPoint
        }, new TcpStreamConnection(await tunnelTask, connectionName: "tunnel", isServer: true), TestCt);

        var response = await StreamUtils.ReadObjectAsync<SessionResponse>(app.GetStream(), TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, response.ErrorCode);
        return new ForwardedConnection(app, await destinationTask, destinationEndPoint);
    }

    private async Task AssertArrives(Stream stream, ReadOnlyMemory<byte> expected)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        var arrived = new byte[expected.Length];
        await stream.ReadExactlyAsync(arrived, timeoutCts.Token);
        CollectionAssert.AreEqual(expected.ToArray(), arrived);
    }

    // what arrives until the connection ends, which a reset may do
    private async Task<IReadOnlyList<byte>> ReadToEnd(Stream stream)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        var arrived = new List<byte>();
        var buffer = new byte[ForwardedBytesLength];
        try {
            while (await stream.ReadAsync(buffer, timeoutCts.Token) is var count and > 0)
                arrived.AddRange(buffer[..count]);
        }
        catch (IOException ex) when (VhLogger.IsSocketCloseException(ex) && !timeoutCts.IsCancellationRequested) {
            // the reset
        }

        return arrived;
    }

    // a forwarded connection with both its ends: the app's, which here is the tunnel's, and its destination's
    private sealed class ForwardedConnection(TcpClient app, TcpClient destination, IPEndPoint destinationEndPoint)
        : IDisposable
    {
        public NetworkStream AppStream { get; } = app.GetStream();
        public NetworkStream DestinationStream { get; } = destination.GetStream();
        public IPEndPoint DestinationEndPoint => destinationEndPoint;

        public void Dispose()
        {
            app.Dispose();
            destination.Dispose();
        }
    }

    // the server's VPN adapter, which keeps the source port of each packet sent out through it
    private sealed class RecordingVpnAdapter : TestNullVpnAdapter
    {
        private readonly ConcurrentQueue<int> _sourcePorts = new();
        public IReadOnlyCollection<int> SourcePorts => _sourcePorts;
        public override bool IsIpVersionSupported(IpVersion ipVersion) => true;

        protected override bool WritePacket(IpPacket ipPacket)
        {
            _sourcePorts.Enqueue(ipPacket.GetSourceEndPoint().Port);
            return true;
        }
    }
}
