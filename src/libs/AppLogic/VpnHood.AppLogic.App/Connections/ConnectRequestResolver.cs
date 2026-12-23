using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;

namespace VpnHood.AppLogic.App.Connections;

// Decides what a connect asks for, from its options and its VPN profile. A diagnose asks again for what the last
// connect did, where that was to the same profile: an ordinary connection tells nothing about a trial that failed
internal sealed class ConnectRequestResolver(AppPersistState persistState)
{
    public ConnectRequest Resolve(ConnectOptions connectOptions, VpnProfileInfo profileInfo)
    {
        if (connectOptions.IsDiagnose && persistState.LastConnect is { } lastConnect &&
            lastConnect.Request.VpnProfileId == profileInfo.VpnProfileId)
            return Repeat(lastConnect, profileInfo);

        return new ConnectRequest {
            VpnProfileId = profileInfo.VpnProfileId,
            ServerLocation = connectOptions.ServerLocation ?? profileInfo.SelectedLocationInfo?.ServerLocation,
            PlanId = connectOptions.PlanId
        };
    }

    // The rewarded ad of a free connection pays for that connection alone, so one that came up is repeated on the
    // ordinary plan, where the location has it: the same free servers with no second rewarded ad. The other plans keep
    // what they gave: a trial counts the time connected, and the reward of premium's ad goes on in the next session
    private static ConnectRequest Repeat(LastConnect lastConnect, VpnProfileInfo profileInfo)
    {
        var request = lastConnect.Request;
        if (lastConnect is not { HasConnected: true, Request.PlanId: ConnectPlanId.NormalByRewardedAd })
            return request;

        var location = profileInfo.LocationInfos.FirstOrDefault(x => x.ServerLocation == request.ServerLocation);
        return location?.Options.Normal != null
            ? request with { PlanId = ConnectPlanId.Normal }
            : request;
    }
}
