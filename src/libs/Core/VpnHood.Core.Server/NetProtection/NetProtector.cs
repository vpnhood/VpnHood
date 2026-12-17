using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Server.NetProtection;

// A session's limits on what its client sends, and its block of BitTorrent; the server's NetFilter is the same for every
// session, and judges a flow by where it goes, never by what it carries
internal sealed class NetProtector(NetProtectorOptions options, LogScope logScope, INetProtectorCallbacks callbacks)
    : IDisposable
{
    private const byte TcpSynFlag = 0b0000_0010;
    private const byte TcpAckFlag = 0b0001_0000;

    private readonly Lock _optionsLock = new(); // a configuration's new limits and the close, one at a time
    private NetProtectorOptions _options = options;
    private bool _disposed;

    private readonly WindowRateLimiter _udpDnsLimiter = new(options.MaxUdpDnsPacketsPerSecond, TimeSpan.FromSeconds(1));

    private readonly EventReporter _udpDnsLimitReporter = new(
        "Some DNS packets have been dropped by MaxUdpDnsPacketsPerSecond.", GeneralEventId.NetProtect, logScope);

    private readonly WindowRateLimiter _tcpConnectLimiter = new(options.MaxTcpConnectsPerSecond, TimeSpan.FromSeconds(1));

    private readonly EventReporter _tcpConnectLimitReporter = new(
        "Some TCP connections have been refused by MaxTcpConnectsPerSecond.", GeneralEventId.NetProtect, logScope);

    // replaced where a configuration changes its timeout or turns it on or off; a check reads it once
    private NetScanDetector? _netScanDetector = CreateNetScanDetector(options);

    private readonly EventReporter _netScanReporter = new(
        "NetScan protector does not allow this request.", GeneralEventId.NetProtect, logScope);

    private readonly EventReporter _unreadableReporter = new(
        "Some fragments and IPv6 packets with unread extension headers have been dropped.", GeneralEventId.NetProtect,
        logScope);

    // made where a configuration first blocks BitTorrent, as most never do; a later one turns it off and on
    private BitTorrentBlocker? _bitTorrentBlocker =
        options.BlockBitTorrent ? new BitTorrentBlocker(logScope, callbacks) : null;

    // its reporter takes each refusal once
    public int NetScanErrorCount => _netScanReporter.TotalEventCount;

    // false for a packet whose upper layer the checks cannot read, while it reaches a host all the same: a fragment,
    // which the kernel reassembles, or an IPv6 packet stopped at an extension header, as a Routing header that has
    // segments left, whose upper layer goes on to the destination it names
    public bool VerifyReadable(IpPacket ipPacket)
    {
        if (!ipPacket.IsFragment && ipPacket is not IpV6Packet { HasUnreadExtensionHeader: true })
            return true;

        _unreadableReporter.Raise();
        return false;
    }

    // false for a packet over its limit, or of BitTorrent where the server blocks it
    public bool VerifyPacket(IpPacket ipPacket, IpProtocol protocol, IpEndPointValue destinationEndPoint)
    {
        // the header is the one the destination was read from
        return protocol switch {
            IpProtocol.Tcp => VerifyTcpPacket(ipPacket.PayloadPacket as TcpPacket ?? ipPacket.ExtractTcp(),
                destinationEndPoint),
            IpProtocol.Udp => VerifyUdpPacket(ipPacket.PayloadPacket as UdpPacket ?? ipPacket.ExtractUdp(),
                destinationEndPoint),
            _ => true
        };
    }

    private bool VerifyTcpPacket(TcpPacket tcpPacket, IpEndPointValue destinationEndPoint)
    {
        // a TCP connection's first packet, SYN without ACK, as the TUN takes it; a request for TCP forwarding is checked
        // where the session takes it
        if ((tcpPacket.Flags & (TcpSynFlag | TcpAckFlag)) == TcpSynFlag && !VerifyTcpConnect(destinationEndPoint))
            return false;

        // last, as it notes each connection that begins: one refused above never does
        var bitTorrentBlocker = Volatile.Read(ref _bitTorrentBlocker);
        return bitTorrentBlocker == null || bitTorrentBlocker.VerifyTcpPacket(tcpPacket, destinationEndPoint);
    }

    private bool VerifyUdpPacket(UdpPacket udpPacket, IpEndPointValue destinationEndPoint)
    {
        var bitTorrentBlocker = Volatile.Read(ref _bitTorrentBlocker);
        if (bitTorrentBlocker != null && !bitTorrentBlocker.VerifyUdpPacket(udpPacket, destinationEndPoint))
            return false;

        // DNS over UDP, whatever sends it, the adapter or the forwarders: a flood of it gets the server's address reported
        return !DnsPorts.IsDnsPort(destinationEndPoint.Port) || TryAcquire(_udpDnsLimiter, _udpDnsLimitReporter);
    }

    // a forwarded connection's way to its destination, as its channel takes it
    public IStreamConnection ProtectHostConnection(IStreamConnection hostConnection)
    {
        return Volatile.Read(ref _bitTorrentBlocker)?.ProtectHostConnection(hostConnection) ?? hostConnection;
    }

    // false while its network's endpoints are over NetScanLimit; a refused endpoint counts too, until it expires
    public bool VerifyNetScan(IpEndPointValue remoteEndPoint)
    {
        var netScanDetector = Volatile.Read(ref _netScanDetector);
        if (netScanDetector == null || netScanDetector.Verify(remoteEndPoint))
            return true;

        _netScanReporter.Raise();
        return false;
    }

    // false for a new TCP connection over MaxTcpConnectsPerSecond
    public bool TryAcquireTcpConnect()
    {
        return TryAcquire(_tcpConnectLimiter, _tcpConnectLimitReporter);
    }

    public int? GetNetScanBurstCount(IpEndPointValue remoteEndPoint)
    {
        return Volatile.Read(ref _netScanDetector)?.GetBurstCount(remoteEndPoint);
    }

    // A later configuration's limits. The rates and NetScan keep what they have counted, so the same limits again buy
    // no fresh burst; NetScan starts afresh only where its timeout changes or it is turned on or off
    public void ApplyOptions(NetProtectorOptions newOptions)
    {
        lock (_optionsLock) {
            if (_disposed)
                return;

            _udpDnsLimiter.MaxCount = newOptions.MaxUdpDnsPacketsPerSecond;
            _tcpConnectLimiter.MaxCount = newOptions.MaxTcpConnectsPerSecond;

            if (_bitTorrentBlocker != null)
                _bitTorrentBlocker.IsEnabled = newOptions.BlockBitTorrent;
            else if (newOptions.BlockBitTorrent)
                Volatile.Write(ref _bitTorrentBlocker, new BitTorrentBlocker(logScope, callbacks));

            // a replaced detector is left to the collector, not disposed: a check that read it before the swap may
            // still use it, and it holds nothing but memory
            if (_netScanDetector != null && newOptions.NetScanLimit is { } netScanLimit &&
                newOptions.NetScanTimeout == _options.NetScanTimeout) {
                _netScanDetector.ItemLimit = netScanLimit;
            }
            else if (newOptions.NetScanLimit != _options.NetScanLimit ||
                     newOptions.NetScanTimeout != _options.NetScanTimeout) {
                Volatile.Write(ref _netScanDetector, CreateNetScanDetector(newOptions));
            }

            _options = newOptions;
        }
    }

    private static NetScanDetector? CreateNetScanDetector(NetProtectorOptions netProtectorOptions)
    {
        return netProtectorOptions is { NetScanLimit: { } netScanLimit, NetScanTimeout: { } netScanTimeout }
            ? new NetScanDetector(netScanLimit, netScanTimeout)
            : null;
    }

    // the cheap rate first, so a flood over it costs NetScan's lookups nothing
    private bool VerifyTcpConnect(IpEndPointValue destinationEndPoint)
    {
        return TryAcquireTcpConnect() && VerifyNetScan(destinationEndPoint);
    }

    private static bool TryAcquire(WindowRateLimiter limiter, EventReporter limitReporter)
    {
        if (limiter.TryAcquire())
            return true;

        limitReporter.Raise();
        return false;
    }

    public void Dispose()
    {
        // under the lock, so a configuration that comes meanwhile makes no detector after this close
        lock (_optionsLock)
            _disposed = true;

        _udpDnsLimitReporter.Dispose();
        _tcpConnectLimitReporter.Dispose();
        _netScanReporter.Dispose();
        _unreadableReporter.Dispose();
        _bitTorrentBlocker?.Dispose();
        _netScanDetector?.Dispose();
    }
}
