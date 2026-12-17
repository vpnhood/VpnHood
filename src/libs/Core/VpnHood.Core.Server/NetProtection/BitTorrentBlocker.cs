using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Net.Packets;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Server.NetProtection;

// A session's block of BitTorrent, made on: each packet by its first bytes, and a forwarded connection by its app's. An
// encrypted peer's are random, as another app's may be, so they count only while the session shows BitTorrent besides, as a
// torrent app does for as long as it looks for peers
internal sealed class BitTorrentBlocker(LogScope logScope, INetProtectorCallbacks callbacks) : IDisposable
{
    private const int FirstPeerPort = 1024; // a torrent app listens from here up; mail, the web and SSH are below

    // How many of the latest connections to keep, until the session shows BitTorrent and from then on. Eight torrent apps at
    // once began 106 in their busiest second, and at most 262 others between a connection's start and its first data, which
    // comes again and again where it is refused
    private const int ConnectionCapacity = 128;
    private const int TorrentConnectionCapacity = 1024;

    private readonly RecentTcpConnections _tcpConnections = new(); // to the ports a peer may have
    private readonly Lock _reportLock = new(); // a refusal and the close, one at a time
    private EventReporter? _reporter; // made at the first refusal, as its job would cost every session
    private bool _disposed;
    private long _lastSignTickCount; // when the session last showed what is surely BitTorrent; 0 for never

    // a configuration changes it while packets pass; turned off, the block forgets what the session showed
    public bool IsEnabled {
        get => Volatile.Read(ref field);
        set {
            Volatile.Write(ref field, value);
            if (!value)
                Volatile.Write(ref _lastSignTickCount, 0);
        }
    } = true;

    // how long after its last sign the session still shows BitTorrent: an app's searches come far more often
    public TimeSpan SignLifetime { get; init; } = TimeSpan.FromMinutes(10);

    private bool IsShown => Volatile.Read(ref _lastSignTickCount) is var tickCount and not 0 &&
                            Environment.TickCount64 - tickCount < SignLifetime.TotalMilliseconds;

    // False for a packet of BitTorrent. Each packet on its own, the SYN too, as following every connection would cost each
    // packet a lookup: a handshake split over two packets passes
    public bool VerifyTcpPacket(TcpPacket tcpPacket, IpEndPointValue destinationEndPoint)
    {
        if (!IsEnabled)
            return true;

        if (BitTorrentDetector.MatchesTcp(tcpPacket.Payload.Span)) {
            ReportSign(IpProtocol.Tcp, destinationEndPoint);
            return false;
        }

        if (destinationEndPoint.Port < FirstPeerPort)
            return true;

        // kept before the session shows BitTorrent too: a torrent app that runs as the VPN connects begins its connections
        // in the same moment as it first shows itself
        if (tcpPacket is { Synchronize: true, Acknowledgment: false }) {
            _tcpConnections.Add(tcpPacket, IsShown ? TorrentConnectionCapacity : ConnectionCapacity);
            return true;
        }

        if (!IsEncryptedPeer(tcpPacket))
            return true;

        Report(IpProtocol.Tcp, destinationEndPoint);
        return false;
    }

    // false for a packet of BitTorrent, whatever its port: a peer may listen on DNS's too
    public bool VerifyUdpPacket(UdpPacket udpPacket, IpEndPointValue destinationEndPoint)
    {
        if (!IsEnabled || !BitTorrentDetector.MatchesUdp(udpPacket.Payload.Span))
            return true;

        ReportSign(IpProtocol.Udp, destinationEndPoint);
        return false;
    }

    // false for a forwarded connection whose app's first bytes are an encrypted peer's
    public bool VerifyFirstBytes(ReadOnlySpan<byte> bytes, IpEndPointValue destinationEndPoint)
    {
        if (!IsShown || destinationEndPoint.Port < FirstPeerPort || !BitTorrentDetector.MayBeEncryptedPeer(bytes))
            return true;

        Report(IpProtocol.Tcp, destinationEndPoint);
        return false;
    }

    // A forwarded connection's way to its destination, which ends at the app's first bytes where they are BitTorrent's. One
    // made while the block is off is never judged, like those open already
    public IStreamConnection ProtectHostConnection(IStreamConnection hostConnection)
    {
        if (!IsEnabled)
            return hostConnection;

        return new StreamConnectionDecorator(hostConnection,
            new BitTorrentBlockingStream(hostConnection.Stream, this, hostConnection.RemoteEndPoint.ToValue()));
    }

    // What is surely BitTorrent. An encrypted peer is none: it may be another app, whose tries would keep the session
    // showing BitTorrent for ever
    public void ReportSign(IpProtocol protocol, IpEndPointValue destinationEndPoint)
    {
        Volatile.Write(ref _lastSignTickCount, Environment.TickCount64);
        Report(protocol, destinationEndPoint);
    }

    // each is counted, and the session hears of the first since the last report
    private void Report(IpProtocol protocol, IpEndPointValue destinationEndPoint)
    {
        lock (_reportLock) {
            if (_disposed)
                return;

            _reporter ??= new EventReporter(
                "Some BitTorrent traffic has been blocked.", GeneralEventId.NetProtect, logScope);

            if (!_reporter.Raise())
                return;
        }

        callbacks.OnBitTorrentBlocked(protocol, destinationEndPoint);
    }

    // whether the packet holds a connection's first data, sent again too, and an encrypted peer's, while the session shows
    // BitTorrent; the list comes last, as few packets look so
    private bool IsEncryptedPeer(TcpPacket tcpPacket)
    {
        return IsShown &&
               BitTorrentDetector.MayBeEncryptedPeer(tcpPacket.Payload.Span) &&
               _tcpConnections.IsFirstData(tcpPacket);
    }

    public void Dispose()
    {
        lock (_reportLock)
            _disposed = true;

        _reporter?.Dispose();
    }
}
