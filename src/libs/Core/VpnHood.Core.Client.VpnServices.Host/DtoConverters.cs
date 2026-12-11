using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Client.VpnServices.Abstractions;

namespace VpnHood.Core.Client.VpnServices.Host;

internal static class DtoConverters
{
    public static SessionStatus ToDto(this ISessionStatus sessionStatus)
    {
        var ret = new SessionStatus {
            ConnectorStatus = sessionStatus.ConnectorStatus.ToDto(),
            ActiveClientCount = sessionStatus.ActiveClientCount,
            CanExtendByRewardedAd = sessionStatus.CanExtendByRewardedAd,
            ExtendByRewardedAdMinutes = sessionStatus.ExtendByRewardedAdMinutes,
            CycleTraffic = sessionStatus.CycleTraffic,
            PacketChannelCount = sessionStatus.ActivePacketChannelCount,
            SessionExpirationTime = sessionStatus.SessionExpirationTime,
            SessionMaxTraffic = sessionStatus.SessionMaxTraffic,
            SessionTraffic = sessionStatus.SessionTraffic,
            SessionSplitTraffic = sessionStatus.SessionSplitTraffic,
            TotalTraffic = sessionStatus.TotalTraffic,
            Speed = sessionStatus.Speed,
            StreamPassthruCount = sessionStatus.StreamPassthruCount,
            StreamTunnelledCount = sessionStatus.StreamTunnelledCount,
            UnstableCount = sessionStatus.UnstableCount,
            WaitingCount = sessionStatus.WaitingCount,
            UserReviewRecommended = sessionStatus.UserReviewRecommended,
            IsSecureDnsDetected = sessionStatus.IsSecureDnsDetected,
            ChannelProtocol = sessionStatus.ChannelProtocol,
            IsQuicUnreachable = sessionStatus.IsQuicUnreachable,
            IsTcpForwarding = sessionStatus.IsTcpForwarding,
            CanChangeTcpForwarding = sessionStatus.CanChangeTcpForwarding,
            IsDropQuic = sessionStatus.IsDropQuic,
            IsAdapterStarted = sessionStatus.IsAdapterStarted,
            AdRoute = sessionStatus.AdRoute,
            IsLastAdRoute = sessionStatus.IsLastAdRoute,
            Error = sessionStatus.Error
        };

        return ret;
    }

    public static ConnectorStatus ToDto(this ConnectorStat connectorStatus)
    {
        var dto = new ConnectorStatus {
            CreatedConnectionCount = connectorStatus.CreatedConnectionCount,
            FreeConnectionCount = connectorStatus.FreeConnectionCount,
            RequestCount = connectorStatus.RequestCount,
            ReusedConnectionFailedCount = connectorStatus.ReusedConnectionFailedCount,
            ReusedConnectionSucceededCount = connectorStatus.ReusedConnectionSucceededCount
        };

        return dto;
    }
}