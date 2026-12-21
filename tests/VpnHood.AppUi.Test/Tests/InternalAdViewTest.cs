using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;
using VpnHood.Core.Client.Abstractions;

namespace VpnHood.AppUi.Test.Tests;

// The app's own interstitial on the page the UI shows it on: the page follows the app home where the app ended the ad,
// and Back on it closes the ad, keeping the page where the close failed. A release holds Back until the ad has run; a
// Debug build, which the other tests run, lets the page out at once. The ad's video, where the host plays one, runs
// first and ends the ad as the page's own buttons do.
[TestClass]
public class InternalAdViewTest : UiTestBase
{
    private static readonly System.Drawing.Color VideoBackgroundColor = System.Drawing.Color.FromArgb(0x1A, 0x16, 0x34);

    // the page stayed on an ad the app had ended, as a disconnect ends it
    [TestMethod]
    public Task The_page_follows_the_app_home_where_the_app_ended_the_ad()
    {
        return RunUi(async () => {
            var app = CreateAppWithInternalAd();
            using var adCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
            var showAd = await ShowAd(app, adCts.Token);
            var host = await StartUi();
            await WaitForAdPage(host);

            await adCts.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => showAd);
            await VhApp.ReloadState(TestCt);
            Settle();

            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }

    // Back let the page go and left the ad waiting, with no page left to end it
    [TestMethod]
    public Task Back_on_the_page_closes_the_ad()
    {
        return RunUi(async () => {
            var app = CreateAppWithInternalAd();
            var showAd = await ShowAd(app, TestCt);
            var host = await StartUi();
            await WaitForAdPage(host);

            host.GoBack();
            await AssertEqualsWait(false, () => app.AdManager.AdService.IsWaitingForInternalAd,
                "Back left the ad waiting.");

            await showAd.WaitAsync(TestCt);
            Settle();

            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }

    // a close that failed, as a lost request fails, let the page go and left the ad waiting, with no page to end it
    [TestMethod]
    public Task A_close_that_failed_keeps_the_page_for_Back_to_try_again()
    {
        return RunUi(async () => {
            var app = CreateAppWithInternalAd();
            var showAd = await ShowAd(app, TestCt);
            var appApi = FailingAppApi.Create(app.Api.App);
            var host = await StartUi(FailingAppApi.CreateApi(app.Api, appApi));
            var page = await WaitForAdPage(host);

            // the close fails, and says so
            appApi.IsInternalAdDismissFailing = true;
            host.GoBack();
            await AssertEqualsWait(true, () => host.GetVisualDescendants().OfType<ErrorDialog>().Any(),
                "The failed close was not shown.");

            host.GoBack();
            Settle();
            Assert.AreSame(page, host.CurrentPage);
            Assert.IsTrue(app.AdManager.AdService.IsWaitingForInternalAd);

            // Back again, which closes it
            appApi.IsInternalAdDismissFailing = false;
            host.GoBack();
            await AssertEqualsWait(false, () => app.AdManager.AdService.IsWaitingForInternalAd,
                "The second Back left the ad waiting.");

            await showAd.WaitAsync(TestCt);
            Settle();
            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }

    // a release's countdown: Back let out of an ad still running, or never out of one that had run
    [TestMethod]
    public Task A_release_holds_Back_until_the_ad_has_run()
    {
        return RunUi(async () => {
            var app = CreateAppWithInternalAd(isDebugMode: false);
            var showAd = await ShowAd(app, TestCt);
            var host = await StartUi();
            var page = await WaitForAdPage(host);

            // Back while the ad runs: the page and the ad stay
            host.GoBack();
            Settle();
            Assert.AreSame(page, host.CurrentPage);
            Assert.IsTrue(app.AdManager.AdService.IsWaitingForInternalAd);

            // once it has run - its ten seconds counted here - Back closes it, and not a second before
            for (var i = 0; i < 9; i++)
                page.Tick();
            Assert.IsFalse(page.CloseButton.IsEnabled, "The countdown ended before its ten seconds.");
            page.Tick();
            Assert.IsTrue(page.CloseButton.IsEnabled, "The countdown did not end at its ten seconds.");
            host.GoBack();
            await AssertEqualsWait(false, () => app.AdManager.AdService.IsWaitingForInternalAd,
                "Back after the countdown left the ad waiting.");

            await showAd.WaitAsync(TestCt);
            Settle();
            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }

    // Go Premium at the end of the ad's video, which the host played over the page: the ad ends as clicked and the
    // purchase page opens, as the page's own Learn more does, in the UI's words. The video was CONNECT's head's own code,
    // which looked for the home as the window's content, and on a TV, whose content is the home inside its screen fit,
    // opened nothing
    [TestMethod]
    public Task Go_Premium_at_the_end_of_the_ads_video_opens_the_purchase_page()
    {
        return RunUi(async () => {
            var player = new TestAssetVideoPlayer(AssetVideoPlayerResult.Action);
            AvaloniaUiHosting.VideoPlayer = player;
            try {
                var app = CreateAppWithInternalAd(videoAssetPath: "ads/film.mp4");
                var showAd = await ShowAd(app, TestCt);
                var host = await StartUi();
                await AssertEqualsWait(false, () => app.AdManager.AdService.IsWaitingForInternalAd,
                    "The video's Go Premium left the ad waiting.");

                var result = await showAd.WaitAsync(TestCt);
                Settle();
                Assert.IsTrue(result.IsClicked);
                Assert.IsInstanceOfType<PurchaseSubscriptionView>(host.CurrentPage);
                Assert.AreEqual("ads/film.mp4", player.LastParams?.AssetPath);
                Assert.AreEqual(VideoBackgroundColor.ToArgb(), player.LastParams?.BackgroundColor.ToArgb());
                Assert.AreEqual(Strings.Current.Close, player.LastParams?.CloseText);
                Assert.AreEqual(Strings.Current.GoPremium, player.LastParams?.ActionText);
            }
            finally {
                AvaloniaUiHosting.VideoPlayer = null;
            }
        });
    }

    // Close at the end of the ad's video ends the ad as closed and goes home, as the page's own Close does
    [TestMethod]
    public Task Close_at_the_end_of_the_ads_video_goes_home()
    {
        return RunUi(async () => {
            AvaloniaUiHosting.VideoPlayer = new TestAssetVideoPlayer(AssetVideoPlayerResult.Closed);
            try {
                var app = CreateAppWithInternalAd(videoAssetPath: "ads/film.mp4");
                var showAd = await ShowAd(app, TestCt);
                var host = await StartUi();
                await AssertEqualsWait(false, () => app.AdManager.AdService.IsWaitingForInternalAd,
                    "The video's Close left the ad waiting.");

                var result = await showAd.WaitAsync(TestCt);
                Settle();
                Assert.IsFalse(result.IsClicked);
                Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
            }
            finally {
                AvaloniaUiHosting.VideoPlayer = null;
            }
        });
    }

    // with no player, as on a paired phone's browser, or with one the package holds no such video for, as a build made
    // without it, the ad is the page
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task Where_the_host_plays_no_video_the_ad_is_the_page(bool hasPlayer)
    {
        return RunUi(async () => {
            var player = new TestAssetVideoPlayer(AssetVideoPlayerResult.Action, isVideoHeld: false);
            AvaloniaUiHosting.VideoPlayer = hasPlayer ? player : null;
            try {
                var app = CreateAppWithInternalAd(videoAssetPath: "ads/film.mp4");
                var showAd = await ShowAd(app, TestCt);
                var host = await StartUi();
                var page = await WaitForAdPage(host);
                Settle();

                Assert.AreSame(page, host.CurrentPage);
                Assert.IsTrue(app.AdManager.AdService.IsWaitingForInternalAd);
                Assert.IsNull(player.LastParams, "A video the package does not hold was played.");

                // Back closes the page's ad, at once in a Debug build
                host.GoBack();
                await AssertEqualsWait(false, () => app.AdManager.AdService.IsWaitingForInternalAd,
                    "Back left the ad waiting.");

                await showAd.WaitAsync(TestCt);
            }
            finally {
                AvaloniaUiHosting.VideoPlayer = null;
            }
        });
    }

    // the ad's page, which the view shows itself, as it reads the app's state on entering its window
    private async Task<InternalAdView> WaitForAdPage(MainView host)
    {
        await AssertEqualsWait(true, () => host.CurrentPage is InternalAdView, "The ad's page did not show.");
        return (InternalAdView)host.CurrentPage;
    }

    // the page's ad, with a video where the test names one
    private VpnHoodApp CreateAppWithInternalAd(bool isDebugMode = true, string? videoAssetPath = null)
    {
        var adProvider = new InternalInAdProvider {
            VideoAssetPath = videoAssetPath,
            VideoBackgroundColor = VideoBackgroundColor
        };

        return CreateApp(appOptions => appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = adProvider, ProviderName = "TestInternalAdProvider" }
        ], isDebugMode);
    }

    // the ad the app shows, as a connect's is shown, once it waits for the UI's page
    private async Task<Task<AdResult>> ShowAd(VpnHoodApp app, CancellationToken cancellationToken)
    {
        var adService = app.AdManager.AdService;
        var showAd = adService.ShowInterstitialOrInternal(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, cancellationToken);

        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd, "The app did not show its ad.");
        return showAd;
    }
}
