using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test.Providers;

namespace VpnHood.AppLogic.Test.Tests;

// The app's two closes on a connected app: the graceful one disconnects first (the test app's DisconnectOnDispose),
// the quick one does not wait.
[TestClass]
public class AppCloseTest : TestAppBase
{
    [TestMethod]
    public async Task A_second_graceful_close_waits_for_the_first_ones_end()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // the second close comes while the first disconnects
        var firstClose = app.DisposeAsync().AsTask();
        // ReSharper disable once DisposeOnUsingVariable
        await app.DisposeAsync();
        Assert.IsTrue(firstClose.IsCompleted, "The second close should end after the first one.");
    }

    // as the desktop daemon's stop deadline does
    [TestMethod]
    public async Task A_quick_close_ends_a_graceful_ones_wait_for_the_vpn_service()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // the graceful close waits for the VPN service to stop when the quick one comes
        var gracefulClose = app.DisposeAsync().AsTask();
        // ReSharper disable once DisposeOnUsingVariable
        app.Dispose();

        // well before the stop's own wait gives up, after 5 s
        await gracefulClose.WaitAsync(TimeSpan.FromSeconds(3), TestCt);
    }

    // A graceful close after a quick one returned at once, while a reconfigure the quick close does not wait for still
    // wrote the split dbs in the storage, which the next app there may take
    [TestMethod]
    public async Task A_graceful_close_after_a_quick_one_waits_for_a_reconfigure_under_way()
    {
        await using var app = TestAppHelper.CreateClientApp();
        Task gracefulClose;
        using (await app.ReconfigureLock.LockAsync(TestCt)) {
            // ReSharper disable once DisposeOnUsingVariable
            app.Dispose();
            gracefulClose = app.DisposeAsync().AsTask();
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestCt);
            Assert.IsFalse(gracefulClose.IsCompleted, "The graceful close ended before the reconfigure under way.");
        }

        await gracefulClose.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
    }

    // Nobody disposed the head's account and ad providers, so an app made again in the process left the old ones open:
    // the app closes each once, one that several items share, a disabled one and the account's too, whatever another's
    // close throws, and a start that fails closes what it took
    [TestMethod]
    public async Task App_disposes_each_owned_provider_once_even_if_one_throws()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var throwingAdProvider = new TestAdProvider(accessManager) {
            DisposeException = new InvalidOperationException("The test's network refuses its close.")
        };

        var sharedAdProvider = new TestAdProvider(accessManager);
        var disabledAdProvider = new TestAdProvider(accessManager);
        var accountProvider = new TestAccountProvider();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = throwingAdProvider, ProviderName = "throwing" },
            new AppAdProviderItem { AdProvider = sharedAdProvider, ProviderName = "shared-a" },
            new AppAdProviderItem { AdProvider = sharedAdProvider, ProviderName = "shared-b" },
            new AppAdProviderItem { AdProvider = disabledAdProvider, ProviderName = "disabled", IsEnabled = false }
        ];

        var app = TestAppHelper.CreateClientApp(appOptions);
        await app.DisposeAsync();
        await app.DisposeAsync();
        Assert.AreEqual(1, throwingAdProvider.DisposeCount);
        Assert.AreEqual(1, sharedAdProvider.DisposeCount);
        Assert.AreEqual(1, disabledAdProvider.DisposeCount);
        Assert.AreEqual(1, accountProvider.DisposeCount);
    }

    // The app disposed the head's providers at its close without the head's say: a head that keeps them says so
    // (AppOptions.DisposeProviders), and the app's close leaves each of them to it
    [TestMethod]
    public async Task A_head_that_keeps_its_providers_has_them_open_after_the_apps_close()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var adProvider = new TestAdProvider(accessManager);
        var accountProvider = new TestAccountProvider();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.DisposeProviders = false;
        appOptions.AccountProvider = accountProvider;
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];

        var app = TestAppHelper.CreateClientApp(appOptions);
        await app.DisposeAsync();
        Assert.AreEqual(0, adProvider.DisposeCount, "The app's close disposed the head's ad provider.");
        Assert.AreEqual(0, accountProvider.DisposeCount, "The app's close disposed the head's account provider.");
    }

    // A start that failed closed the head's providers, which the head's next start with the same options then used
    // closed: they are the app's only once it is made
    [TestMethod]
    public async Task A_failed_start_leaves_the_providers_to_the_head_for_its_next_start()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var adProvider = new TestAdProvider(accessManager);
        var accountProvider = new TestAccountProvider();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = ["not an access key"];
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];

        Assert.Throws<Exception>(() => TestAppHelper.CreateClientApp(appOptions));
        Assert.AreEqual(0, adProvider.DisposeCount, "A failed start closed the head's ad provider.");
        Assert.AreEqual(0, accountProvider.DisposeCount, "A failed start closed the head's account provider.");

        // the head's next start, the same providers with its options put right, owns them
        appOptions.AccessKeys = [];
        var app = TestAppHelper.CreateClientApp(appOptions);
        await app.DisposeAsync();
        Assert.AreEqual(1, adProvider.DisposeCount);
        Assert.AreEqual(1, accountProvider.DisposeCount);
    }
}
