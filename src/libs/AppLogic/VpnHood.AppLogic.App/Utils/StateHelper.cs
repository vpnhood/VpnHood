using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Api.SplitTunneling;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.AppLogic.App.Premium;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.App.Settings;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Utils;

internal static class StateHelper
{
    public static bool IsLongRunningState([NotNullWhen(true)] ConnectionInfo? connectionInfo)
    {
        return FastDateTime.UtcNow - connectionInfo?.ClientStateChangedTime > TimeSpan.FromMilliseconds(2000);
    }

    // A split's rebuild reads as initializing only beside a connect or a session: a reconfigure rebuilds the splits
    // with neither too, and an idle app then read as busy, its last error hidden and a connect made to disconnect first
    public static bool IsRebuildingSplitsForSession(ClientState clientState, bool isConnecting, bool isSplitDbBusy)
    {
        if (!isConnecting && clientState is ClientState.None or ClientState.Disconnecting or ClientState.Disposed)
            return false;

        return isSplitDbBusy;
    }

    public static int? GetProgress(ConnectionInfo? connectionInfo, AppAdService adService)
    {
        if (!IsLongRunningState(connectionInfo))
            return null;

        // show ad progress if waiting for ad
        if (connectionInfo.ClientState is ClientState.WaitingForAd)
            return adService.LoadAdProgress?.Percentage;

        // show progress only if total is at least 3 to avoid showing 0% and 100% too early
        var progress = connectionInfo.ClientStateProgress;
        if (progress?.Total > 2)
            return progress.Value.Percentage;

        return null;
    }



    public static CurrentServerLocationInfo? GetServerLocationInfo(
        SessionInfo? sessionInfo,
        VpnProfileInfo? vpnProfileInfo)
    {
        // get session server location info
        var sessionServerLocationInfo = sessionInfo?.ServerLocationInfo;
        if (sessionServerLocationInfo != null) {
            return sessionServerLocationInfo.ToAppDto(
                vpnProfileInfo?.HasMultipleRegion(sessionServerLocationInfo.CountryCode) == true);
        }

        // return user selected
        if (vpnProfileInfo?.SelectedLocationInfo is null)
            return null;

        return vpnProfileInfo.SelectedLocationInfo.ToAppDto(
            vpnProfileInfo.HasMultipleRegion(vpnProfileInfo.SelectedLocationInfo.CountryCode));
    }

    // The one place that says why a configured feature is not in effect. The gate itself is silent —
    // it runs on every state poll and every settings resolution — so this line, written once per
    // connection, is the whole story in the log.
    public static void LogPlanDroppedFeatures(UserSettings userSettings, IPremiumFeatureChecker premiumFeatureChecker)
    {
        var splitTunneling = userSettings.SplitTunneling;
        var dropped = new List<AppFeature>();

        if (splitTunneling.UseIpViaApp && !premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.SplitIpViaApp))
            dropped.Add(AppFeature.SplitIpViaApp);

        if (splitTunneling.UseIpViaDevice && !premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.SplitIpViaDevice))
            dropped.Add(AppFeature.SplitIpViaDevice);

        if (splitTunneling.UseDomain && !premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.SplitDomain))
            dropped.Add(AppFeature.SplitDomain);

        if (splitTunneling.CountryMode is not SplitCountryMode.IncludeAll &&
            !premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.SplitCountry))
            dropped.Add(AppFeature.SplitCountry);

        if (userSettings.DnsMode is DnsMode.AdapterDns && !VhUtils.IsNullOrEmpty(userSettings.DnsServers) &&
            !premiumFeatureChecker.IsPremiumFeatureAllowed(AppFeature.CustomDns))
            dropped.Add(AppFeature.CustomDns);

        if (dropped.Count > 0)
            VhLogger.Instance.LogWarning(
                "Some features are configured but not applied, because the current plan does not include them. Features: {Features}",
                string.Join(", ", dropped));
    }

    public static TcpForwardingLockReason GetTcpForwardingLockReason(
        UserSettings userSettings,
        SessionInfo? sessionInfo,
        IPremiumFeatureChecker premiumFeatureChecker)
    {
        // server requires TcpForwarding because it cannot deliver raw TCP packets (IPv4's: the switch acts on it,
        // while IPv6 may go by forwarding anyway)
        if (sessionInfo is { IsTcpPacketIpV4Supported: false })
            return TcpForwardingLockReason.ServerRequiredOn;

        // server does not support TcpForwarding
        if (sessionInfo is { IsTcpForwardingSupported: false })
            return TcpForwardingLockReason.ServerRequiredOff;

        // split-by-domain requires TcpForwarding for SNI stream interception (effective: a split the
        // toggle silenced or the plan withheld is never applied, so it must not force forwarding)
        if (userSettings.SplitTunneling.ToEffective(premiumFeatureChecker).UseDomain)
            return TcpForwardingLockReason.SplitDomainRequiredOn;

        return TcpForwardingLockReason.None;
    }

    // The EFFECTIVE split picture: every flag answers "is this split actually open in the CURRENT
    // state", which ToEffective already decides — the super toggle silences them all (except the
    // exempt pair) and the plan withholds what it does not include, so the UI holds no logic and
    // this method adds no gate of its own. The server's word counts only while the effective
    // unsupported-ip mode lets destinations out, and only when a session has revealed a declaration
    // that leaves public destinations out.
    public static SplitTunnelingState GetSplitTunnelingState(
        UserSettings userSettings,
        SessionInfo? sessionInfo,
        IPremiumFeatureChecker premiumFeatureChecker)
    {
        // both gates are already resolved here, so every flag below is a plain read
        var splitTunneling = userSettings.SplitTunneling.ToEffective(premiumFeatureChecker);

        // an empty exclude list excludes nothing; an include list leaves everything else outside
        var isAppSplit = splitTunneling.AppMode switch {
            SplitAppMode.Exclude => splitTunneling.Apps.Count > 0,
            SplitAppMode.Include => true,
            _ => false
        };

        var isCountrySplit = splitTunneling.CountryMode switch {
            SplitCountryMode.ExcludeMyCountry => true,
            SplitCountryMode.ExcludeList => splitTunneling.Countries.Count > 0,
            SplitCountryMode.IncludeList => true,
            _ => false
        };

        var isIpV6Split = splitTunneling.UnsupportedIpV6Mode is Core.Client.Abstractions.SplitUnsupportedIpMode.Exclude &&
                          sessionInfo?.IsIpV6SupportedByServer == false;

        // the server's word only splits while the effective mode lets unsupported destinations out —
        // the toggle forces Block, and a power user may have chosen Block even while splitting is allowed
        var isSplitByServer = splitTunneling.UnroutedIpMode is Core.Client.Abstractions.SplitUnsupportedIpMode.Exclude &&
                              sessionInfo?.IsTrafficSplitByServer == true;

        // SplitDnsMode is deliberately not a split of its own: DefaultRoute only lets DNS follow the
        // splits, so it can never leak unless one of the splits below is already open — and each of
        // those reports itself, DNS included. Two flags are reported for their pages but never join
        // IsSplittingTraffic, because neither exposes the public IP of the traffic that stays inside:
        // IsLocalNetworkSplit (LAN traffic stays on-link) and IsAppSplit (a per-app opt-out the user
        // chose app by app, leaving every other app's traffic in the tunnel).
        return new SplitTunnelingState {
            IsEnabled = splitTunneling.Enabled,
            IsAppSplit = isAppSplit,
            IsCountrySplit = isCountrySplit,
            IsIpViaAppSplit = splitTunneling.UseIpViaApp,
            IsIpViaDeviceSplit = splitTunneling.UseIpViaDevice,
            IsDomainSplit = splitTunneling.UseDomain,
            IsLocalNetworkSplit = splitTunneling.UseLocalNetwork,
            IsIpV6Split = isIpV6Split,
            IsSplitByServer = isSplitByServer,
            CountryMode = splitTunneling.CountryMode,
            Countries = splitTunneling.Countries,
            DnsMode = splitTunneling.DnsMode.ToAppDto(),
            UnsupportedIpV6Mode = splitTunneling.UnsupportedIpV6Mode.ToAppDto(),
            IsSplittingTraffic = isCountrySplit ||
                                 splitTunneling.UseIpViaApp || splitTunneling.UseIpViaDevice ||
                                 splitTunneling.UseDomain || isIpV6Split || isSplitByServer
        };
    }
}