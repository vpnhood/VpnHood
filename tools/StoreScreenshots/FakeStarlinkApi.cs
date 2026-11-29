using VpnHood.AppLogic.Api.Starlink;

namespace VpnHood.App.StoreScreenshots;

// No screenshot opens the Starlink relay.
internal sealed class FakeStarlinkApi : IStarlinkApi
{
    public Task<StarlinkSettings> GetSettings(Guid vpnProfileId, CancellationToken cancellationToken) => throw UnmockedCalls.Record("Starlink.GetSettings");
    public Task<StarlinkSettings> UpdateSettings(Guid vpnProfileId, StarlinkSettings settings, CancellationToken cancellationToken) => throw UnmockedCalls.Record("Starlink.UpdateSettings");
    public Task<StarlinkFindResult> FindRouters(Guid vpnProfileId, CancellationToken cancellationToken) => throw UnmockedCalls.Record("Starlink.FindRouters");
    public Task<bool> IsRelayReachable(Guid vpnProfileId, CancellationToken cancellationToken) => throw UnmockedCalls.Record("Starlink.IsRelayReachable");
}
