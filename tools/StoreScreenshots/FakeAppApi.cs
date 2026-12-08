using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.Ads;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Device;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Api.SplitTunneling;
using VpnHood.AppLogic.Api.Updaters;

namespace VpnHood.App.StoreScreenshots;

// The app's own API, answered from the fixture: the configuration and the state are the document,
// the settings are whatever the page last saved, and the installed apps and split lists are the
// fixture's. What a screenshot page never calls is not answered (UnmockedCalls); the calls that
// leave no trace on a screen are accepted and dropped.
internal sealed class FakeAppApi(StoreFixture fixture) : IAppApi
{
    public AppInfo Info { get; private set; } = fixture.Info;

    public Task<AppInfo> Configure(ConfigParams configParams, CancellationToken cancellationToken) => Task.FromResult(Info);
    public Task<AppInfo> GetInfo(CancellationToken cancellationToken) => Task.FromResult(Info);
    public Task<AppState> GetState(CancellationToken cancellationToken) => Task.FromResult(Info.State);
    public Task<IReadOnlyList<DeviceAppInfo>> GetInstalledApps(CancellationToken cancellationToken) => Task.FromResult(fixture.InstalledApps);
    public Task<IReadOnlyList<string>> GetSupportedSplitCountries(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

    // the settings a page saves come back as the app would report them: the same object, unchanged
    public Task SetUserSettings(UserSettings userSettings, CancellationToken cancellationToken)
    {
        Info = new AppInfo {
            Descriptor = Info.Descriptor,
            IntentFeatures = Info.IntentFeatures,
            State = Info.State,
            UserSettings = userSettings,
            VpnProfileInfos = Info.VpnProfileInfos,
            AvailableCultureInfos = Info.AvailableCultureInfos,
            IsRemote = Info.IsRemote
        };
        return Task.CompletedTask;
    }

    // housekeeping a page does on arrival, with nothing to show for it
    public Task ClearLastError(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task ClearReconnectRequired(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task VersionCheckPostpone(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartUpdate(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.StartUpdate");
    public Task CompleteUpdate(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.CompleteUpdate");
    // on, as an install leaves it: the Settings row reads it where the descriptor has automatic updates
    public Task<bool> GetAutomaticUpdate(CancellationToken cancellationToken) => Task.FromResult(true);
    public Task SetAutomaticUpdate(bool value, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.SetAutomaticUpdate");

    // the split lists, empty as on a new install unless the fixture fills them (StoreFixture)
    public Task<SplitIpsViaApp> GetSplitIpsViaApp(CancellationToken cancellationToken) => Task.FromResult(fixture.SplitIpsViaApp);
    public Task SetSplitIpsViaApp(SplitIpsViaApp value, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.SetSplitIpsViaApp");
    public Task<SplitIpsViaDevice> GetSplitIpsViaDevice(CancellationToken cancellationToken) => Task.FromResult(fixture.SplitIpsViaDevice);
    public Task SetSplitIpsViaDevice(SplitIpsViaDevice value, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.SetSplitIpsViaDevice");
    public Task<SplitDomains> GetSplitDomains(CancellationToken cancellationToken) => Task.FromResult(fixture.SplitDomains);
    public Task SetSplitDomains(SplitDomains value, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.SetSplitDomains");
    public Task Connect(Guid? vpnProfileId, string? serverLocation, ConnectPlanId planId, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.Connect");
    public Task Diagnose(Guid? vpnProfileId, string? serverLocation, ConnectPlanId planId, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.Diagnose");
    public Task Disconnect(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.Disconnect");
    public Task<string> Log(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.Log");
    public Task<byte[]> PromotionImage(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.PromotionImage");
    public Task<VersionCheckResult> VersionCheck(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.VersionCheck");
    public Task ExtendByRewardedAd(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.ExtendByRewardedAd");
    public Task ShowAdPrivacyOptions(CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.ShowAdPrivacyOptions");
    public Task SetUserReview(AppUserReview userReview, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.SetUserReview");
    public Task InternalAdDismiss(ShowAdResult result, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.InternalAdDismiss");
    public Task InternalAdError(string errorMessage, CancellationToken cancellationToken) => throw UnmockedCalls.Record("App.InternalAdError");
    // the Remote Access screen (/remote-access): an address of a home network with a made-up
    // pairing token, and no device connected yet, as the screen first shows
    private static readonly RemoteAccessState RemoteAccess = new() {
        IsActive = true,
        IsAlwaysOn = false,
        IsLocalNetworkAllowed = true,
        Urls = [new Uri("http://192.168.1.20:9090/?pair=k7Qm2xVd")],
        ConnectedDevices = []
    };

    public Task<RemoteAccessState> GetRemoteAccess(CancellationToken cancellationToken) => Task.FromResult(RemoteAccess);
    public Task<RemoteAccessState> StartRemoteAccess(CancellationToken cancellationToken) => Task.FromResult(RemoteAccess);
    public Task StopRemoteAccess(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SetRemoteAccessPassword(RemoteAccessPasswordRequest request, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
