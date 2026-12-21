using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.AppLogic.App.Premium;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.App.Services.KillSwitch;
using VpnHood.AppLogic.App.Services.Proxies;
using VpnHood.AppLogic.App.Services.Trackers;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.App.Starlink;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Connections;

// The options a VPN service runs with, made from the current settings for a server: the app's own connect starts the
// service with them, and each reconfigure makes them again for the saved ones a start without the app runs with. What
// only a connect knows - its plan, and whether always on made it - only the connect's build takes.
internal sealed class VpnServiceOptionsBuilder(
    AppSettingsService settingsService,
    IPremiumFeatureChecker premiumFeatureChecker,
    VpnHoodAppConfig config,
    AppDescriptor descriptor,
    VpnEngineInfo vpnEngineInfo,
    AppResources resources,
    string userAgent, // the server's: the trackers' without the device's model
    AppProxyEndPointService proxyEndPointService,
    AppStarlinkService starlinkService,
    AppTrackerService trackerService,
    AppAdService adService,
    AppKillSwitchService? killSwitchService)
{
    // read at each use: a UI's save puts new ones in place
    private UserSettings UserSettings => settingsService.UserSettings;

    public async Task<VpnServiceOptions> BuildForConnect(VpnProfileInfo profileInfo, Token token,
        string? serverLocation, string? accessCode, Api.App.ConnectPlanId planId, bool isAlwaysOn,
        CancellationToken cancellationToken)
    {
        var serviceOptions = await Build(profileInfo, token, serverLocation, accessCode, cancellationToken).Vhc();
        serviceOptions.ClientOptions.PlanId = planId.ToEngine();
        serviceOptions.ClientOptions.IsAlwaysOn = isAlwaysOn;
        return serviceOptions;
    }

    // the saved options keep the plan and always on's mark of the connect that saved them
    public Task<VpnServiceOptions> BuildForReconfigure(VpnProfileInfo profileInfo, Token token,
        string? serverLocation, string? accessCode, CancellationToken cancellationToken)
    {
        return Build(profileInfo, token, serverLocation, accessCode, cancellationToken);
    }

    // What the adapter's routes take, by the person's IP-via-device list; the kill switch's block lets out the rest.
    public static IpRangeOrderedList GetIncludeIpRangesByDevice(EffectiveSplitTunnelingSettings splitTunneling,
        SplitIpViaDeviceSettings splitIpViaDeviceSettings)
    {
        var vpnAdapterIpRanges = IpNetwork.All.ToIpRanges();
        if (splitTunneling.UseIpViaDevice) {
            vpnAdapterIpRanges = vpnAdapterIpRanges.Intersect(
                IpRangeTextFileParser.ParseIncludes(splitIpViaDeviceSettings.Includes));

            vpnAdapterIpRanges = vpnAdapterIpRanges.Exclude(
                IpRangeTextFileParser.ParseExcludes(splitIpViaDeviceSettings.Excludes));
        }

        return vpnAdapterIpRanges;
    }

    private async Task<VpnServiceOptions> Build(VpnProfileInfo profileInfo, Token token, string? serverLocation,
        string? accessCode, CancellationToken cancellationToken)
    {
        // all split decisions act on the effective copy: the super toggle and the premium plan
        // are both resolved here, once, for everything below
        var splitTunneling = UserSettings.SplitTunneling.ToEffective(premiumFeatureChecker);
        var vpnAdapterIpRanges = GetIncludeIpRangesByDevice(splitTunneling, settingsService.SplitIpViaDeviceSettings);

        // use default DNS servers if not premium account
        var dnsServers =
            UserSettings.DnsMode is DnsMode.AdapterDns &&
            !VhUtils.IsNullOrEmpty(UserSettings.DnsServers) &&
            premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.CustomDns)
                ? UserSettings.DnsServers
                : null;

        // create clientOptions
        var proxyOptions = await proxyEndPointService.GetProxyOptions(cancellationToken).Vhc();
        var isTrackerAllowed = trackerService.IsVpnServiceTrackerAllowed;
        var clientOptions = new ClientOptions {
            AdapterName = config.AdapterName,
            AppId = descriptor.AppId,
            AppIdBase = config.AppIdBase,
            BillingStoreId = descriptor.BillingStoreId,
            ClientId = descriptor.ClientId,
            AccessKey = token.ToAccessKey(),
            Transport = config.Transport,
            SplitLocalNetwork = splitTunneling.UseLocalNetwork,
            SplitDnsMode = splitTunneling.DnsMode,
            UnroutedIpMode = splitTunneling.UnroutedIpMode,
            UnsupportedIpV6Mode = splitTunneling.UnsupportedIpV6Mode,
            IncludeIpRangesByDevice = [.. vpnAdapterIpRanges],
            UseNullCapture = UserSettings.HasDebugCommand(DebugCommands.NullCapture),
            UseTcpForwarding = UserSettings.UseTcpForwarding,
            DropQuic = UserSettings.DropQuic,
            DropUdp = UserSettings.DropUdp,
            ChannelProtocol = UserSettings.ChannelProtocol.ToEngine(),
            ServerLocation = ServerLocationInfo.IsAutoLocation(serverLocation) ? null : serverLocation,
            AccessCode = accessCode,
            CanShowFlexibleAdOverVpn = adService.CanNetworkShowInterstitial(AdRoute.OverVpn),
            CanShowRewardedAdOverVpn = adService.CanNetworkShowRewarded(AdRoute.OverVpn),
            AllowAnonymousTracker = isTrackerAllowed,
            AllowEndPointTracker = isTrackerAllowed && config.AllowEndPointTracker,
            AllowChannelReuse = !UserSettings.HasDebugCommand(DebugCommands.NoChannelReuse),
            ExcludeApps = splitTunneling.AppMode == SplitAppMode.Exclude && descriptor.IsExcludeAppsSupported
                ? [.. splitTunneling.Apps]
                : null,
            IncludeApps = splitTunneling.AppMode == SplitAppMode.Include && descriptor.IsIncludeAppsSupported
                ? [.. splitTunneling.Apps]
                : null,
            DnsServers = dnsServers,
            LogServiceOptions = UserSettings.GetLogOptions(config.LogServiceOptions, descriptor.IsDebugMode),
            TrackerFactoryInfos = trackerService.TrackerFactoryInfos
                .Where(x => vpnEngineInfo.Features.TrackerKinds.Contains(x.Kind))
                .ToArray(),
            TrackerUserAgent = trackerService.UserAgent,
            TrackerClientVersion = descriptor.Version,
            UserAgent = userAgent,
            EndPointStrategy = descriptor.AllowEndPointStrategy
                ? UserSettings.EndPointStrategy.ToEngine()
                : Core.Common.Tokens.EndPointStrategy.Auto,
            DebugData1 = UserSettings.DebugData1,
            DebugData2 = UserSettings.DebugData2,
            // A profile is the person's own only where keys are added. A single-profile app's may
            // come from another provider, so it names none: the system's VPN dialog, the tile and the
            // notification show the app's name instead.
            SessionName = descriptor.IsAddAccessKeySupported ? profileInfo.VpnProfileName : null,
            CustomServerEndpoints = starlinkService.GetServerEndPoints(profileInfo, token) ??
                                    (profileInfo.IsCustomServerEndpointsEnabled ? profileInfo.CustomServerEndpoints : null),
            AllowAlwaysOn = vpnEngineInfo.Features.AlwaysOn &&
                            premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.AlwaysOn),
            UseKillSwitch = killSwitchService?.IsOn ?? false,
            UserReview = settingsService.Settings.UserReview
        };

        // what the VpnService must resolve into services itself; the client only gets ClientOptions
        // (the split filter dbs travel through the folder manifests, not here)
        return new VpnServiceOptions {
            ContractVersion = VpnServiceContract.Negotiate(vpnEngineInfo),
            ClientOptions = clientOptions,
            ProxyOptions = descriptor.IsProxySupported ? proxyOptions : null,
            Localization = new VpnServiceLocalization {
                Manage = resources.Strings.Manage,
                Disconnect = resources.Strings.Disconnect,
                ClientStates = resources.GetClientStateTexts()
            }
        };
    }
}
