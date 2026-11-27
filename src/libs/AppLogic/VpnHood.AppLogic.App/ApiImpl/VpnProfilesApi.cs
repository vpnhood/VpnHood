using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.Api;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App.ApiImpl;

internal sealed class VpnProfilesApi(VpnHoodApp app) : IVpnProfilesApi
{
    // each failure in the task, as a call that awaits gives its own
    public Task<VpnProfileInfo> AddByAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.VpnProfileService.ImportAccessKey(accessKey).ToInfo(app.Descriptor));
    }

    public Task<VpnProfileInfo> Get(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.VpnProfileService.Get(vpnProfileId).ToInfo(app.Descriptor));
    }

    public Task<string> GetAccessCode(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.VpnProfileService.Get(vpnProfileId).AccessCode ?? string.Empty);
    }

    public Task<VpnProfileInfo> Update(Guid vpnProfileId, VpnProfileUpdateParams updateParams,
        CancellationToken cancellationToken)
    {
        return app.UpdateVpnProfile(vpnProfileId, updateParams, cancellationToken);
    }

    public async Task Delete(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        // refused before the disconnect, which a built-in profile's delete went through for nothing
        app.VpnProfileService.ThrowIfNotDeletable(vpnProfileId);
        if (!app.IsIdle && vpnProfileId == app.CurrentVpnProfileInfo?.VpnProfileId)
            await app.Disconnect().Vhc();

        app.VpnProfileService.Delete(vpnProfileId);
    }

    public Task<AppPurchaseOptions> GetPurchaseOptions(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return app.GetPurchaseOptions(vpnProfileId, cancellationToken);
    }
}