using VpnHood.AppLogic.Api.Starlink;

namespace VpnHood.AppLogic.Api.HttpClients.Starlink;

// IStarlinkApi over HTTP: the routes of StarlinkController, one for one.
internal sealed class StarlinkClient(HttpClient httpClient) : AppApiClientBase(httpClient), IStarlinkApi
{
    private const string BaseUrl = "api/starlink/";

    public Task<StarlinkSettings> GetSettings(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return HttpGetAsync<StarlinkSettings>(BaseUrl + "settings/" + vpnProfileId, null,
            cancellationToken);
    }

    public Task<StarlinkSettings> UpdateSettings(Guid vpnProfileId, StarlinkSettings settings,
        CancellationToken cancellationToken)
    {
        return HttpPutAsync<StarlinkSettings>(BaseUrl + "settings/" + vpnProfileId, null,
            settings, cancellationToken);
    }

    public Task<StarlinkFindResult> FindRouters(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return HttpPostAsync<StarlinkFindResult>(BaseUrl + "find/" + vpnProfileId, null, null,
            cancellationToken);
    }

    public Task<bool> IsRelayReachable(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        return HttpPostAsync<bool>(BaseUrl + "reachable/" + vpnProfileId, null, null, cancellationToken);
    }
}
