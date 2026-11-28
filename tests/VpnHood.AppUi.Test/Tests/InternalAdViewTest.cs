using Avalonia.VisualTree;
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
// and Back on it closes the ad, keeping the page where the close failed. A Debug build lets the page out at once.
[TestClass]
public class InternalAdViewTest : UiTestBase
{
    // the page stayed on an ad the app had ended, as a disconnect ends it
    [TestMethod]
    public Task The_page_follows_the_app_home_where_the_app_ended_the_ad()
    {
        return RunUi(async () => {
            var app = CreateAppWithInternalAd();
            using var adCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
            var showAd = await ShowAd(app, adCts.Token);
            var host = await StartUi();
            host.Navigate(new InternalAdView(host));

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
            host.Navigate(new InternalAdView(host));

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
            var page = new InternalAdView(host);
            host.Navigate(page);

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

    private VpnHoodApp CreateAppWithInternalAd()
    {
        return CreateApp(appOptions => appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = new InternalInAdProvider(), ProviderName = "TestInternalAdProvider" }
        ]);
    }

    // the ad the app shows, as a connect's is shown, once it waits for the UI's page
    private async Task<Task<AdResult>> ShowAd(VpnHoodApp app, CancellationToken cancellationToken)
    {
        var adService = app.AdManager.AdService;
        var showAd = adService.ShowInterstitial(AppUiContext.RequiredContext, sessionId: "test-session",
            AdRoute.Passthrough, isLastRoute: true, cancellationToken);

        await AssertEqualsWait(true, () => adService.IsWaitingForInternalAd, "The app did not show its ad.");
        return showAd;
    }
}
