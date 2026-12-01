using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Test;

namespace VpnHood.AppLogic.Test.Tests;

// The app's own interstitial, which the UI shows and ends: while it waits the state says so, and a page finds it to
// end it.
[TestClass]
public class InternalAdTest : TestAppBase
{
    // a cancel ended only the wait, and the ad's own task stayed pending, so the state said the ad waited on
    [TestMethod]
    public async Task A_canceled_internal_ad_no_longer_waits()
    {
        var adProvider = new InternalInAdProvider();
        using var cts = new CancellationTokenSource();
        var showAd = adProvider.ShowAd(new TestHelper.TestAppUiContext(), customData: null, cts.Token);
        Assert.IsTrue(adProvider.IsWaitingForAd);

        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => showAd);
        Assert.IsFalse(adProvider.IsWaitingForAd);

        // one canceled before it began waits neither
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            adProvider.ShowAd(new TestHelper.TestAppUiContext(), customData: null, new CancellationToken(true)));
        Assert.IsFalse(adProvider.IsWaitingForAd);
    }

    // the loaders kept a copy of the head's list and the lookups read the list itself, so an ad the loader showed
    // could not be found by the page once the head changed its list
    [TestMethod]
    public async Task A_page_finds_the_internal_ad_after_the_head_changed_its_list()
    {
        var adProviderItems = new List<AppAdProviderItem> {
            new() { AdProvider = new InternalInAdProvider(), ProviderName = "TestInternalAdProvider" }
        };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = adProviderItems;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        adProviderItems.Clear();

        var adService = app.AdManager.AdService;
        var showAd = adService.ShowInterstitial(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, isLastRoute: true, TestCt);
        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd,
            "The page should find the internal ad the loader shows.");

        adService.InternalAdDismiss(ShowAdResult.Closed);
        await showAd.WaitAsync(TestCt);
    }

    // only the remote settings' false turns the app's own ad off: a run with no copy of them read, as a first run,
    // showed no ad at all where every network failed
    [TestMethod]
    [DataRow(null, true)]
    [DataRow("{}", true)]
    [DataRow("{\"ShowInternalAd\":true}", true)]
    [DataRow("{\"ShowInternalAd\":false}", false)]
    public async Task Only_the_remote_settings_turn_the_apps_own_ad_off(string? savedRemoteSettings, bool isShown)
    {
        // the copy an earlier start saved, if any; their address answers nothing, so no download replaces it
        var appOptions = TestAppHelper.CreateAppOptions();
        if (savedRemoteSettings != null) {
            Directory.CreateDirectory(appOptions.StorageFolderPath);
            await File.WriteAllTextAsync(Path.Combine(appOptions.StorageFolderPath, "remote_settings.json"),
                savedRemoteSettings, TestCt);
        }

        appOptions.RemoteSettingsUrl = new Uri("http://127.0.0.1:9/remote_settings.json");
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = new InternalInAdProvider(), ProviderName = "InternalAd" }
        ];
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        var adService = app.AdManager.AdService;
        var showAd = adService.ShowInterstitial(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, isLastRoute: true, TestCt);
        if (!isShown) {
            await Assert.ThrowsAsync<Exception>(() => showAd);
            return;
        }

        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd);
        adService.InternalAdDismiss(ShowAdResult.Closed);
        await showAd.WaitAsync(TestCt);
    }

    // a cancel during the ad's show, as a disconnect's, came out as the network's failure to show it, and was
    // reported as a failed ad
    [TestMethod]
    public async Task A_cancel_during_an_ads_show_is_a_cancel()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = new InternalInAdProvider(), ProviderName = "TestInternalAdProvider" }
        ];
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        var adService = app.AdManager.AdService;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var showAd = adService.ShowInterstitial(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, isLastRoute: true, cts.Token);
        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd);

        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => showAd);
    }
}
