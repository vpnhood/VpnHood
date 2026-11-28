using VpnHood.AppLogic.Abstractions;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.App.Services;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.App.Services.LocalNetwork;
using VpnHood.AppLogic.App.Services.Proxies;
using VpnHood.AppLogic.App.Services.Trackers;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.App.Starlink;

namespace VpnHood.AppLogic.App;

// The app's services and the providers it works through, which the app makes and sets once, at its start. A head
// reads them as IAppServices; the working services are the app's own.
internal sealed class AppServices : IAppServices, IDisposable
{
    public required AccountService? AccountService { get; init; } // null for an app with no accounts
    public required AppUpdaterService? UpdaterService { get; init; } // null for an app that looks for no updates
    public required AppProxyEndPointService ProxyEndPointService { get; init; }
    public required AppLocalNetworkService LocalNetworkService { get; init; }
    public required AppStarlinkService StarlinkService { get; init; }
    public required SplitCountryService SplitCountryService { get; init; }
    public required SplitIpViaAppService SplitIpViaAppService { get; init; }
    public required SplitDomainService SplitDomainService { get; init; }
    public required SplitDbPublisherService SplitDbPublisherService { get; init; } // the splits' databases to the service
    public required IDeviceUiProvider DeviceUiProvider { get; init; }
    public required IAppCultureProvider CultureProvider { get; init; }
    public required IAppUserReviewProvider? UserReviewProvider { get; init; }
    public required AppTrackerService TrackerService { get; init; }
    IAppUpdaterService? IAppServices.UpdaterService => UpdaterService;

    // the updates' service is the one service it owns
    public void Dispose()
    {
        UpdaterService?.Dispose();
    }
}
