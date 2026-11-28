using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App.Services.Proxies;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.AppLogic.App.Services.LocalNetwork;

// The app's own reach of the local network, which Android 17 keeps from an app that targets it until the person allows
// Nearby devices (IDeviceUiProvider): whether it may, and the two questions the app asks by itself - a connect's, where
// what the device reaches first is on it, and the pairing screen's as it opens. Neither opens the system's settings
// where the system no longer asks: only the person's Allow does, through IIntentsApi.RequestLocalNetwork. The traffic of
// the other apps, which the VPN carries or leaves out, is theirs, so the split of the local network asks nothing.
internal sealed class AppLocalNetworkService(
    IDeviceUiProvider deviceUiProvider,
    AppProxyEndPointService proxyEndPointService)
{
    public bool IsAllowed => deviceUiProvider.IsLocalNetworkAllowed;

    // A connect to a first hop on the local network would only time out, as if the server were down: asked before the
    // VPN service tries it. A refusal ends the connect where every hop is there, and leaves the others to the VPN
    // service where some are not.
    public async Task EnsureAllowedForConnect(IUiContext? uiContext, VpnProfileInfo profileInfo, Token token,
        ProxyOptions? proxyOptions, CancellationToken cancellationToken)
    {
        var hops = await GetFirstHops(profileInfo, token, proxyOptions, cancellationToken).Vhc();
        var localHopCount = hops.Count(x => x != null && IpNetwork.LocalNetworks.Any(network => network.Contains(x)));
        if (localHopCount == 0 || IsAllowed)
            return;

        if (deviceUiProvider.IsRequestLocalNetworkSupported && uiContext != null && await uiContext.IsActive().Vhc()) {
            VhLogger.Instance.LogInformation("Asking for the local network, where the server or a proxy is...");
            if (await deviceUiProvider.RequestLocalNetwork(uiContext, openSettings: false, cancellationToken).Vhc())
                return;
        }

        if (localHopCount == hops.Count)
            throw new LocalNetworkNotAllowedException();

        VhLogger.Instance.LogWarning(
            "The local network is not allowed. The connect tries only the server's or the proxies' other addresses.");
    }

    // A phone reaches the pairing screen's app only once the person allows it. Not asked where nobody can answer it -
    // no window, as for a start over the API - nor where it was answered already; a failure to ask leaves the screen
    // to say what is missing.
    public async Task RequestForRemoteAccess(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        if (IsAllowed || !deviceUiProvider.IsRequestLocalNetworkSupported ||
            uiContext == null || !await uiContext.IsActive().Vhc())
            return;

        try {
            await deviceUiProvider.RequestLocalNetwork(uiContext, openSettings: false, cancellationToken).Vhc();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogWarning(ex, "Could not ask for the local network.");
        }
    }

    // The first hop of each way the connect may take, which the device reaches itself: the proxies where the VPN goes
    // through them, else the server's addresses, the person's own where they set them. A null hop is a name, resolved
    // later, which may be anywhere.
    internal async Task<IReadOnlyList<IPAddress?>> GetFirstHops(VpnProfileInfo profileInfo, Token token,
        ProxyOptions? proxyOptions, CancellationToken cancellationToken)
    {
        switch (proxyOptions?.Mode) {
            case ProxyMode.Simple when proxyOptions.ProxyEndPoint is { } proxyEndPoint:
                return [IPAddress.TryParse(proxyEndPoint.Host, out var proxyAddress) ? proxyAddress : null];

            case ProxyMode.Managed:
                var proxyHosts = await proxyEndPointService.GetEnabledHosts(cancellationToken).Vhc();
                return proxyHosts
                    .Select(x => IPAddress.TryParse(x, out var address) ? address : null)
                    .ToArray();
        }

        if (profileInfo is { IsCustomServerEndpointsEnabled: true, CustomServerEndpoints.Length: > 0 })
            return profileInfo.CustomServerEndpoints.Select(x => (IPAddress?)x.Address).ToArray();

        var hops = token.ServerToken.HostEndPoints?.Select(x => (IPAddress?)x.Address).ToList() ?? [];
        if (token.ServerToken.IsValidHostName)
            hops.Add(null);

        return hops;
    }
}
