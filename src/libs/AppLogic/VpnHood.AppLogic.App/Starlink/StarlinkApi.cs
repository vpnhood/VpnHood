using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Starlink;
using VpnHood.AppLogic.App.ApiImpl;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Starlink;

internal sealed class StarlinkApi(VpnHoodApp app) : IStarlinkApi
{
    private AppStarlinkService StarlinkService => app.AppServices.StarlinkService;

    public Task<StarlinkSettings> GetSettings(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => StarlinkService.GetSettings(vpnProfileId));
    }

    // the saved options follow, as for a profile's change, for a start without the app
    public async Task<StarlinkSettings> UpdateSettings(Guid vpnProfileId, StarlinkSettings settings,
        CancellationToken cancellationToken)
    {
        var res = await ApiTask.Run(() => StarlinkService.UpdateSettings(vpnProfileId, settings)).Vhc();
        _ = VhInvoker.TryInvokeAsync("reconfigure the VPN service after a Starlink change", LogLevel.Warning,
            () => app.ReconfigureVpnService(CancellationToken.None));
        return res;
    }

    public async Task<StarlinkFindResult> FindRouters(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return await StarlinkService.FindRouters(vpnProfileId, cancellationToken).Vhc();
    }

    // the relay stands for the server, so an address with no port is tried on the server's
    public async Task<bool> IsRelayReachable(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        var token = app.VpnProfileService.Get(vpnProfileId).Token;
        return await StarlinkService.IsRelayReachable(vpnProfileId, token, cancellationToken).Vhc();
    }
}
