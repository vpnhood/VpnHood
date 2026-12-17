using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.NetProtection;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server;

// A configuration's rules for its sessions, the live ones too; a new configuration brings a new policy. What a session
// reads after its making is taken at the build: the filter, the switches, the limits and a copy of the tracking
// options. The session options stay the configuration's own object, which a session reads at its making only
internal sealed class SessionPolicy(
    NetFilter netFilter,
    NetFilterOptions netFilterOptions,
    SessionOptions sessionOptions,
    TrackingOptions trackingOptions)
{
    private readonly bool _allowUdpPacket = sessionOptions.AllowUdpPacketValue;
    private readonly bool _allowQuicPacket = sessionOptions.AllowQuicPacketValue;

    public NetFilter NetFilter { get; } = netFilter;
    public SessionOptions SessionOptions { get; } = sessionOptions;
    public TrackingOptions TrackingOptions { get; } = CopyTrackingOptions(trackingOptions);
    public NetProtectorOptions NetProtectorOptions { get; } = new() {
        MaxUdpDnsPacketsPerSecond = sessionOptions.MaxUdpDnsPacketsPerSecondValue,
        MaxTcpConnectsPerSecond = sessionOptions.MaxTcpConnectsPerSecondValue,
        NetScanLimit = sessionOptions.NetScanLimit,
        NetScanTimeout = sessionOptions.NetScanTimeout,
        BlockBitTorrent = netFilterOptions.BlockBitTorrentValue
    };

    // the TCP transport a new session takes and keeps (Session.AllowTcpPacket, Session.AllowTcpForwarding)
    public bool AllowTcpPacket { get; } = sessionOptions.AllowTcpPacketValue;
    public bool AllowTcpForwarding { get; } = sessionOptions.AllowTcpForwardingValue;
    public int MaxTcpConnectWaitCount { get; } = sessionOptions.MaxTcpConnectWaitCountValue;
    public int MaxTcpChannelCount { get; } = sessionOptions.MaxTcpChannelCountValue;

    // UDP and QUIC as packets, live; a session that carries TCP as packets, by its own transport, carries them too
    public bool AllowsUdpPacket(bool allowTcpPacket) => allowTcpPacket || _allowUdpPacket;
    public bool AllowsQuicPacket(bool allowTcpPacket) => allowTcpPacket || _allowQuicPacket;

    // judged before the mapper, as the user asked for it
    public bool IsBlocked(IpProtocol protocol, IpEndPointValue destinationEndPoint)
    {
        return NetFilter.IpFilter?.Process(protocol, destinationEndPoint) == FilterAction.Block;
    }

    private static TrackingOptions CopyTrackingOptions(TrackingOptions trackingOptions)
    {
        var copy = new TrackingOptions();
        copy.Merge(trackingOptions);
        return copy;
    }
}
