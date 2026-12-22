using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.DomainFiltering;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Forwarding;

namespace VpnHood.Core.Client;

internal class ClientSessionStatus(
    ClientSession session,
    Tunnel tunnel,
    TrafficMeter trafficMeter,
    RequestSender requestSender,
    DomainFilteringService domainFilteringService,
    ForwardingManager forwardingManager,
    ClientStreamHandler streamHandler,
    ClientPacketHandler packetHandler,
    AccessUsage accessUsage)
    : ISessionStatus
{
    private AccessUsage _accessUsage = accessUsage;
    internal void Update(AccessUsage? value) => _accessUsage = value ?? _accessUsage;

    public ConnectorStat ConnectorStatus => requestSender.ConnectorService.Stat;
    public Traffic Speed => trafficMeter.Speed;
    public Traffic SessionTraffic => trafficMeter.NetworkTraffic;
    public Traffic SessionSplitTraffic => forwardingManager.Traffic;

    public Traffic CycleTraffic {
        get => field + trafficMeter.NetworkTraffic;
    } = accessUsage.CycleTraffic;

    public Traffic TotalTraffic {
        get => field + trafficMeter.NetworkTraffic;
    } = accessUsage.TotalTraffic;

    public int SessionPacketChannelCount => session.CreatedPacketChannelCount;
    public int StreamTunnelledCount =>
        streamHandler.Stat.TcpTunnelledCount + domainFilteringService.QuicStat.IncludeCount;
    public int StreamPassthruCount =>
        streamHandler.Stat.TcpPassthruCount + domainFilteringService.QuicStat.ExcludeCount;
    // UDP counts as one while it carries the packets, as it did when it was a channel
    public int ActivePacketChannelCount => tunnel.PacketChannelCount + (session.IsUdpOpen ? 1 : 0);
    // This is current, don't use session property; a drop of all UDP drops QUIC too
    public bool IsDropQuic => packetHandler.DropQuic || packetHandler.DropUdp;
    public bool IsTcpForwarding => packetHandler.UseTcpForwardingIpV4; // This is current, don't use session property
    public bool CanChangeTcpForwarding => // the switch acts on IPv4: IPv6 may go by forwarding anyway
        session.Info is { IsTcpForwardingSupported: true, IsTcpPacketIpV4Supported: true } && !domainFilteringService.IsEnabled;
    public ChannelProtocol ChannelProtocol => session.ChannelProtocol;
    public bool IsQuicUnreachable => requestSender.ConnectorService.IsQuicUnreachable;
    public int UnstableCount { get; set; }
    public int WaitingCount { get; set; }
    public bool CanExtendByRewardedAd => _accessUsage.CanExtendByRewardedAd;
    public int? ExtendByRewardedAdMinutes => _accessUsage.ExtendByRewardedAdMinutes;
    public int UserReviewRecommended => _accessUsage.UserReviewRecommended;
    public long SessionMaxTraffic => _accessUsage.MaxTraffic;
    public DateTime? SessionExpirationTime => _accessUsage.ExpirationTime;
    public int? ActiveClientCount => _accessUsage.ActiveClientCount;
    public bool IsSecureDnsDetected => packetHandler.IsSecureDnsDetected;
    public bool IsIpV6SupportedByServer => packetHandler.IsIpV6SupportedByServer;
    public bool IsIpV6SupportedByClient => packetHandler.IsIpV6SupportedByClient;
    public bool IsAdapterStarted => session.IsAdapterStarted;
    public AdRoute? AdRoute => session.AdRoute;
    public bool IsLastAdRoute => session.IsLastAdRoute;
    public ApiError? Error => session.LastException?.ToApiError();
}