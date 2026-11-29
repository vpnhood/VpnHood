using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.Abstractions;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Device;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.Sessions;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Net.Toolkit.ApiClients;
using CoreDeviceAppInfo = VpnHood.Core.Client.Devices.Abstractions.DeviceAppInfo;

namespace VpnHood.AppLogic.App.DtoConverters;

internal static class AppDtoConverterExtensions
{
    public static DeviceAppInfo ToAppDto(this CoreDeviceAppInfo deviceAppInfo)
    {
        return new DeviceAppInfo {
            AppId = deviceAppInfo.AppId,
            AppName = deviceAppInfo.AppName,
            IconPng = deviceAppInfo.IconPng
        };
    }

    public static AppConnectorStat ToAppDto(this ConnectorStatus connectorStatus)
    {
        return new AppConnectorStat {
            FreeConnectionCount = connectorStatus.FreeConnectionCount,
            ReusedConnectionFailedCount = connectorStatus.ReusedConnectionFailedCount,
            ReusedConnectionSucceededCount = connectorStatus.ReusedConnectionSucceededCount,
            CreatedConnectionCount = connectorStatus.CreatedConnectionCount,
            RequestCount = connectorStatus.RequestCount
        };
    }

    // the location's regions by the profile's locations, as the state's own copy has them: this one said one region
    // whatever the key held
    public static AppSessionInfo ToAppDto(this SessionInfo sessionInfo, VpnProfileInfo? vpnProfileInfo)
    {
        var serverLocationInfo = sessionInfo.ServerLocationInfo;
        return new AppSessionInfo {
            AccessInfo = sessionInfo.AccessInfo?.ToAppDto(),
            DnsConfig = sessionInfo.DnsConfig.ToAppDto(),
            IsLocalNetworkAllowed = sessionInfo.IsLocalNetworkAllowed,
            IsTrafficSplitByServer = sessionInfo.IsTrafficSplitByServer,
            IsIpV6SupportedByServer = sessionInfo.IsIpV6SupportedByServer,
            ServerLocationInfo = serverLocationInfo?.ToAppDto(
                vpnProfileInfo?.HasMultipleRegion(serverLocationInfo.CountryCode) == true),
            ServerVersion = sessionInfo.ServerVersion,
            IsPremiumSession = sessionInfo.IsPremiumSession,
            SuppressedTo = sessionInfo.SuppressedTo.ToAppDto(),
            ClientPublicIpAddress = sessionInfo.ClientPublicIpAddress,
            CreatedTime = sessionInfo.CreatedTime,
            ChannelProtocols = sessionInfo.ChannelProtocols.Select(x => x.ToAppDto()).ToArray(),
            IsTcpForwardingSupported = sessionInfo.IsTcpForwardingSupported,
            IsTcpPacketSupported = sessionInfo.IsTcpPacketIpV4Supported, // the TCP forwarding switch's, as in StateHelper
            IsTcpForwardingRequired = sessionInfo.IsTcpForwardingRequired,
            IsQuicPacketSupported = sessionInfo.IsQuicPacketSupported,
            IsUdpPacketSupported = sessionInfo.IsUdpPacketSupported
        };
    }

    public static AppSessionStatus ToAppDto(this SessionStatus sessionStatus, bool canExtendByRewardedAd)
    {
        return new AppSessionStatus {
            ConnectorStat = sessionStatus.ConnectorStatus.ToAppDto(),
            Speed = sessionStatus.Speed.ToAppDto(),
            SessionTraffic = sessionStatus.SessionTraffic.ToAppDto(),
            SessionSplitTraffic = sessionStatus.SessionSplitTraffic.ToAppDto(),
            CycleTraffic = sessionStatus.CycleTraffic.ToAppDto(),
            TotalTraffic = sessionStatus.TotalTraffic.ToAppDto(),
            StreamTunnelledCount = sessionStatus.StreamTunnelledCount,
            StreamPassthruCount = sessionStatus.StreamPassthruCount,
            PacketChannelCount = sessionStatus.PacketChannelCount,
            UnstableCount = sessionStatus.UnstableCount,
            WaitingCount = sessionStatus.WaitingCount,
            CanExtendByRewardedAd = canExtendByRewardedAd,
            ExtendByRewardedAdMinutes = sessionStatus.ExtendByRewardedAdMinutes,
            SessionMaxTraffic = sessionStatus.SessionMaxTraffic,
            SessionExpirationTime = sessionStatus.SessionExpirationTime,
            ActiveClientCount = sessionStatus.ActiveClientCount,
            ChannelProtocol = sessionStatus.ChannelProtocol.ToAppDto(),
            IsTcpForwarding = sessionStatus.IsTcpForwarding,
            CanChangeTcpForwarding = sessionStatus.CanChangeTcpForwarding,
            IsDropQuic = sessionStatus.IsDropQuic
        };
    }

    public static ApiError ToAppDto(this ApiError apiError)
    {
        apiError = (ApiError)apiError.Clone();

        // remove sensitive info like access key 
        apiError.Data.Remove(nameof(SessionResponse));

        return apiError;
    }

    public static AppProxyConnectorStatus ToAppDto(this ProxyConnectorStatus status)
    {
        return new AppProxyConnectorStatus {
            SessionStatus = status.SessionStatus.ToAppDto(),
            SucceededServerCount = status.SucceededServerCount,
            FailedServerCount = status.FailedServerCount,
            UnknownServerCount = status.UnknownServerCount,
            DisabledServerCount = status.DisabledServerCount
        };
    }

    // The shape a UI reads a location as; the UI names the country from its code.
    public static CurrentServerLocationInfo ToAppDto(this ServerLocationInfo value, bool hasMultipleRegions)
    {
        return new CurrentServerLocationInfo {
            CountryCode = value.CountryCode,
            RegionName = value.RegionName,
            ServerLocation = value.ServerLocation,
            CountryName = value.CountryName,
            IsAuto = value.IsAuto,
            HasRegion = value.HasRegion,
            HasMultipleRegions = hasMultipleRegions
        };
    }

    // The same location, already in the contract's shape: the profile's list is built once and the
    // state points at one of its entries, so nothing is re-derived and no engine type is needed.
    public static CurrentServerLocationInfo ToAppDto(this ServerLocationItem value, bool hasMultipleRegions)
    {
        return new CurrentServerLocationInfo {
            CountryCode = value.CountryCode,
            RegionName = value.RegionName,
            ServerLocation = value.ServerLocation,
            CountryName = value.CountryName,
            IsAuto = value.IsAuto,
            HasRegion = value.HasRegion,
            HasMultipleRegions = hasMultipleRegions
        };
    }

    // What the device can open or ask for, read off the providers the head supplied. The shape is
    // the contract's; asking a provider is the app's.
    public static DeviceIntentFeatures ToIntentFeatures(this IDeviceUiProvider? uiProvider,
        IAppUserReviewProvider? userReviewProvider)
    {
        return new DeviceIntentFeatures {
            IsUserReviewSupported = userReviewProvider != null,
            IsWebBrowserSupported = uiProvider?.IsWebBrowserSupported ?? false,
            IsQuickLaunchSupported = uiProvider?.IsQuickLaunchSupported ?? false,
            IsRequestQuickLaunchSupported = uiProvider?.IsRequestQuickLaunchSupported ?? false,
            IsRequestNotificationSupported = uiProvider?.IsRequestNotificationSupported ?? false,
            IsRequestLocalNetworkSupported = uiProvider?.IsRequestLocalNetworkSupported ?? false,
            IsPrivateDnsSettingsSupported = uiProvider?.IsPrivateDnsSettingsSupported ?? false,
            IsKillSwitchSettingsSupported = uiProvider?.IsKillSwitchSettingsSupported ?? false,
            IsSettingsSupported = uiProvider?.IsSettingsSupported ?? false,
            IsAppSettingsSupported = uiProvider?.IsAppSettingsSupported ?? false,
            IsShareSupported = uiProvider?.IsShareSupported ?? false,
            IsAppNotificationSettingsSupported = uiProvider?.IsAppNotificationSettingsSupported ?? false
        };
    }
}
