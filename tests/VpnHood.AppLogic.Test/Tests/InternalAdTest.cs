using System.Drawing;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test.Providers;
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
        // the ad waits for the app's window, which the tests that make an app set: this one may run before them all
        AppUiContext.Context = new TestHelper.TestAppUiContext();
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
        var showAd = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, TestCt);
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
        var showAd = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, TestCt);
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
        var showAd = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, cts.Token);
        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd);

        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => showAd);
    }

    // An internal ad that a canceled try had loaded stayed in the one loader the networks shared with it, so the
    // route's next try took it before any network: a paid ad got no turn. The networks and the app's own ad have a
    // loader each
    [TestMethod]
    public async Task A_canceled_try_leaves_the_networks_the_next_turn()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var network = new TestAdProvider(accessManager, AdType.InterstitialAd) { FailLoad = true };
        var internalAd = new InternalInAdProvider();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdOptions.LoadAdPostDelay = TimeSpan.FromSeconds(60);
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = network },
            new AppAdProviderItem { AdProvider = internalAd, ProviderName = "TestInternalAdProvider" }
        ];
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var adService = app.AdManager.AdService;

        // the network fails, the internal ad loads, and the try is canceled in the wait between its load and its show
        using var firstCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var firstShow = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, firstCts.Token);
        await AssertEqualsWait(true, () => internalAd.AdLoadedTime != null, "The internal ad did not load.");
        await firstCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => firstShow);
        Assert.AreEqual(1, network.LoadAdCount, "The network was tried other than once.");

        // the next try gives the network, which now fills, its turn first
        network.FailLoad = false;
        using var nextCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var nextShow = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, nextCts.Token);
        await AssertEqualsWait(2, () => network.LoadAdCount, "The network got no turn before the internal ad.");
        await nextCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => nextShow);
    }

    // where the networks and the internal ad both fail, the try's error keeps the reasons of both
    [TestMethod]
    public async Task A_failed_internal_ad_keeps_the_networks_errors()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) { FailLoad = true },
                ProviderName = "network"
            },
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) {
                    FailLoad = true,
                    IsInternal = true
                },
                ProviderName = "internal"
            }
        ];
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        var ex = await Assert.ThrowsAsync<LoadAdException>(() => app.AdManager.AdService.ShowInterstitialOrInternal(
            AppUiContext.RequiredContext, sessionId: "test-session", AdRoute.Passthrough, TestCt));

        StringAssert.Contains(ex.Message, "network:");
        StringAssert.Contains(ex.Message, "internal:");
    }

    // The UI plays the waiting ad's video before its page, as the state gives it: the video was CONNECT's head's own
    // code, which opened the purchase page in the UI itself and found no page on a TV
    [TestMethod]
    public async Task The_state_gives_the_UI_the_video_of_the_ad_that_waits()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = new InternalInAdProvider {
                    VideoAssetPath = "ads/film.mp4",
                    VideoBackgroundColor = Color.Navy
                }
            }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions);
        Assert.IsNull(app.State.InternalAdVideo, "A video without an ad waiting.");

        var adService = app.AdManager.AdService;
        var showAd = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, TestCt);

        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd);
        Assert.AreEqual("ads/film.mp4", app.State.InternalAdVideo?.AssetPath);
        Assert.AreEqual(Color.Navy.ToArgb(), app.State.InternalAdVideo?.BackgroundColor);

        adService.InternalAdDismiss(ShowAdResult.Clicked);
        var result = await showAd.WaitAsync(TestCt);
        Assert.IsTrue(result.IsClicked);
        Assert.IsNull(app.State.InternalAdVideo, "The video outlived its ad.");
    }
}
