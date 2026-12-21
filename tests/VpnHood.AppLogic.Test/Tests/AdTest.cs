using System.Text.Json;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.Test.Dom;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using ConnectPlanId = VpnHood.AppLogic.Api.App.ConnectPlanId;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.Test.AccessManagers;
using VpnHood.Test.Device;
using VpnHood.Test.Providers;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Core.Client.VpnServices.Manager;
using AdResult = VpnHood.Core.Client.Abstractions.AdResult;
using AdRoute = VpnHood.Core.Client.Abstractions.AdRoute;
using SessionInfo = VpnHood.Core.Client.Abstractions.SessionInfo;
using TestAppUiContext = VpnHood.Test.TestHelper.TestAppUiContext;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class AdTest : TestAppBase
{
    [TestMethod]
    public async Task flexible_ad_should_not_close_session_if_load_ad_failed()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // create access item
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);

        // create client app
        var appOptions = TestAppHelper.CreateAppOptions();
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var adProviderItem = new AppAdProviderItem { AdProvider = adProvider, ProviderName = "UnitTestAd" };
        appOptions.AdProviderItems = [adProviderItem];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        adProvider.FailLoad = true;
        adProvider.FailShow = true; // should not reach this state

        // connect
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
    }

    [TestMethod]
    [DoNotParallelize] // clears the process-global AppUiContext; parallel tests restore it
    public async Task flexible_ad_should_close_session_if_display_ad_failed()
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper, adProviderAdType: AdType.InterstitialAd);
        var app = appDom.App;
        AppUiContext.Context = null;

        // connect
        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await Assert.ThrowsExactlyAsync<ShowAdNoUiException>(()
            => app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));
        await app.WaitForState(AppConnectionState.None, TestCt);
    }

    [TestMethod]
    [DoNotParallelize] // clears the process-global AppUiContext; parallel tests restore it
    public async Task flexible_ad_should_not_be_displayed_on_trial()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // create client app
        var appOptions = TestAppHelper.CreateAppOptions();
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        AppUiContext.Context = null;
        //adProviderItem.FailShow = true;

        // connect
        var token = await accessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, planId: ConnectPlanId.PremiumByTrial);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
    }

    [TestMethod]
    [DoNotParallelize] // clears the process-global AppUiContext; parallel tests restore it
    public async Task Session_must_be_closed_after_few_minutes_if_ad_is_not_accepted()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // create client app
        var appOptions = TestAppHelper.CreateAppOptions();
        var adProviderItem = new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) };
        appOptions.AdProviderItems = [adProviderItem];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        AppUiContext.Context = null;
        //adProviderItem.FailShow = true;

        // connect
        var token = await accessManager.CreateToken(TestCt);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await Assert.ThrowsExactlyAsync<ShowAdNoUiException>(() => app.Connect(uiContext: null, new ConnectOptions {
            VpnProfileId = vpnProfile.VpnProfileId,
            PlanId = ConnectPlanId.PremiumByRewardedAd
        }, TestCt));

        await app.WaitForState(AppConnectionState.None, TestCt);
    }

    [TestMethod]
    [DoNotParallelize] // clears the process-global AppUiContext; parallel tests restore it
    public async Task An_app_without_ads_refuses_an_ad_server_with_no_window_too()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // a build with no ad network, as the desktop service runs it: with no window
        await using var app = TestAppHelper.CreateClientApp();
        AppUiContext.Context = null;

        // the reason is the app's, not a window that is not open
        var token = await accessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var exception = await Assert.ThrowsExactlyAsync<AdException>(() =>
            app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));
        StringAssert.Contains(exception.Message, "does not support servers that require ads");
        await app.WaitForState(AppConnectionState.None, TestCt);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RewardedAd_expiration_must_be_increased_by_plan_id(bool acceptAd)
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper);

        // create server
        appDom.AccessManager.CanExtendPremiumByAd = true;
        appDom.AccessManager.RejectAllAds = !acceptAd;

        // connect
        if (acceptAd) {
            await appDom.Connect(ConnectPlanId.PremiumByRewardedAd);
            Assert.IsNull(appDom.App.State.SessionStatus?.SessionExpirationTime);
        }
        else {
            var ex = await Assert.ThrowsExactlyAsync<SessionException>(() =>
                appDom.Connect(ConnectPlanId.PremiumByRewardedAd));
            Assert.AreEqual(SessionErrorCode.AdError, ex.SessionResponse.ErrorCode);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NormalByRewardedAd_must_require_rewarded_ad(bool acceptAd)
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper);

        // create server
        appDom.AccessManager.CanExtendPremiumByAd = true;
        appDom.AccessManager.RejectAllAds = !acceptAd;

        // connect: NormalByRewardedAd grants a (free) session in exchange for a rewarded ad
        if (acceptAd) {
            await appDom.Connect(ConnectPlanId.NormalByRewardedAd);
            Assert.IsNull(appDom.App.State.SessionStatus?.SessionExpirationTime);
        }
        else {
            var ex = await Assert.ThrowsExactlyAsync<SessionException>(() =>
                appDom.Connect(ConnectPlanId.NormalByRewardedAd));
            Assert.AreEqual(SessionErrorCode.AdError, ex.SessionResponse.ErrorCode);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RewardedAd_expiration_must_be_increased_by_user(bool acceptAd)
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;
        accessManager.RejectAllAds = !acceptAd;

        // create client app
        var appOptions = TestAppHelper.CreateAppOptions();
        var adProviderItem = new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) };
        appOptions.AdProviderItems = [adProviderItem];
        var device = TestHelper.CreateNullDevice();
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);

        // create access token
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;

        // connect
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);

        // assert
        Assert.IsNotNull(app.State.SessionStatus?.SessionExpirationTime);

        // show ad
        if (acceptAd) {
            await app.Api.App.ExtendByRewardedAd(TestCt);
            Assert.IsNull(app.State.SessionStatus?.SessionExpirationTime);
        }
        else {
            var ex = await Assert.ThrowsExactlyAsync<SessionException>(() =>
                app.Api.App.ExtendByRewardedAd(TestCt));
            Assert.AreEqual(SessionErrorCode.RewardedAdRejected, ex.SessionResponse.ErrorCode);
            await Task.Delay(500, TestCt);
            await app.WaitForState(AppConnectionState.Connected, TestCt);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RewardedAd_should_toggle_by_access_manager(bool enable)
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = enable;
        int? minutes = enable ? 30 : null;
        accessManager.ExtendByRewardedAdMinutes = minutes;

        // create client app
        var appOptions = TestAppHelper.CreateAppOptions();
        var adProviderItem = new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) };
        appOptions.AdProviderItems = [adProviderItem];
        var device = TestHelper.CreateNullDevice();
        await using var app = TestAppHelper.CreateClientApp(device: device, appOptions: appOptions);

        // create token
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;

        // connect
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);

        // asserts: whether an ad extends the session, and by how much, as the access manager tells
        Assert.AreEqual(enable, app.State.SessionStatus?.CanExtendByRewardedAd);
        Assert.AreEqual(minutes, app.State.SessionStatus?.ExtendByRewardedAdMinutes);
    }

    [TestMethod]
    public async Task ShowAd_must_change_state_to_WaitingForAd()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // create access item
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var token = accessManager.GetToken(accessToken);

        // configure client app for ad
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdOptions.LoadAdPostDelay = TimeSpan.FromSeconds(60);
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var adProviderItem = new AppAdProviderItem { AdProvider = adProvider };
        appOptions.AdProviderItems = [adProviderItem];

        // create client app
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);

        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var isAdLoadingStatusMet = false;
        app.ConnectionStateChanged += (_, _) => {
            if (app.ConnectionState == AppConnectionState.WaitingForAd)
                isAdLoadingStatusMet = true;
        };

        // connect
        _ = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt); // don't await as it will wait for ad to load
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        await AssertEqualsWait(true, () => isAdLoadingStatusMet);
    }

    [TestMethod]
    [DoNotParallelize] // reads the process-global test tracker, which every tracker creation clears
    [DataRow(1, "info")]
    [DataRow(5, "warning")]
    public async Task Cancelled_connect_is_info_when_quick_and_a_warning_when_late(int waitSeconds,
        string errorLevel)
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // the ad's post-load delay keeps the connect waiting
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var token = accessManager.GetToken(accessToken);
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false); // a Debug build uses no tracker
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdOptions.LoadAdPostDelay = TimeSpan.FromSeconds(60);
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) }
        ];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        app.UserSettings.IsLicenseAccepted = true; // as the first-run page does, so the tracker reports
        app.SettingsService.Save();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // the person gives up after waiting
        var connectTask = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        await Task.Delay(TimeSpan.FromSeconds(waitSeconds), TestCt);
        await app.Disconnect();
        await Assert.ThrowsExactlyAsync<UserCanceledException>(() => connectTask);

        // one factory, so the app's tracker is the one it made
        var tracker = (TestTracker)app.AppServices.TrackerService.Tracker;
        var trackEvent = tracker.FindEvent("vh_exception", "error_type", nameof(UserCanceledException));
        Assert.IsNotNull(trackEvent);
        Assert.AreEqual(errorLevel, trackEvent.Parameters["error_level"]);
        Assert.IsGreaterThanOrEqualTo(waitSeconds, trackEvent.Parameters["elapsed_seconds"] as int? ?? 0);
    }

    [TestMethod]
    public async Task SplitAll_must_on_while_playing_ad_ex()
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);

        // create the server
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var token = accessManager.GetToken(accessToken);

        // add provider
        var showAdCompletionSource = new TaskCompletionSource<ShowAdResult>();
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        adProvider.ShowAdCompletionSource = showAdCompletionSource;
        adProvider.LoadAdCallback = () => {
            if (adProvider.LoadAdCount == 1) // fail first time to use after adapter load
                throw new LoadAdException("Test load failed.");
            return Task.CompletedTask;
        };
        var adProviderItem = new AppAdProviderItem { AdProvider = adProvider };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.ShowAdPostDelay = TimeSpan.FromSeconds(1);
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [adProviderItem];

        // create the app
        var device = TestAppHelper.CreateDevice();
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // we add to exclude but all ip should be split by ad
        _ = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        await AssertEqualsWait(2, () => adProvider.LoadAdCount);

        // all included ips should be split now
        await FilteringTest.IpFilters_AssertExclude(TestHelper, app, null, MockEps.HttpsUrl1);
        await FilteringTest.IpFilters_AssertInclude(TestHelper, app, MockEps.UdpNsEchoEndPoint1, null);

        // finish showing ad
        // the app deliberately reports Connected during the ad post-delay while the client is still
        // in ad-split mode, so Connected + a fixed delay is not enough; wait for the post-delay to
        // actually end — AdManager clears the flag only after AdOk has been sent to the service
        showAdCompletionSource.SetResult(ShowAdResult.Closed);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await AssertEqualsWait(false, () => app.AdManager.IsWaitingForPostDelay);

        // all included ips should not be split now
        await FilteringTest.IpFilters_AssertInclude(TestHelper, app, MockEps.UdpNsEchoEndPoint1, MockEps.HttpsUrl1);

    }

    // A connect's ad: before the VPN, then around the tunnel, then through it where a network can show over the VPN.
    // Only such networks load through the tunnel, and the internal ad only on the last route
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_connects_ad_tries_its_routes_in_order_each_with_its_networks(bool isMarked)
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var token = accessManager.GetToken(accessToken);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        // the paid networks fail; the internal ad shows
        var unmarkedRoutes = new List<AdRoute?>();
        var markedRoutes = new List<AdRoute?>();
        var internalRoutes = new List<AdRoute?>();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, unmarkedRoutes, () => client, canShow: false),
                ProviderName = "unmarked"
            },
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, markedRoutes, () => client, canShow: false),
                ProviderName = "marked",
                CanShowOverVpn = isMarked
            },
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, internalRoutes, () => client, canShow: true,
                    isInternal: true),
                ProviderName = "internal",
                CanShowOverVpn = true
            }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);

        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.BeforeVpn, AdRoute.Passthrough }, unmarkedRoutes);
        if (isMarked) {
            CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.BeforeVpn, AdRoute.Passthrough, AdRoute.OverVpn },
                markedRoutes);

            CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.OverVpn }, internalRoutes);
        }
        else {
            CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.BeforeVpn, AdRoute.Passthrough }, markedRoutes);
            CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.Passthrough }, internalRoutes);
        }
    }

    // An internal ad goes through the tunnel only where it is marked, as any network: an unmarked one, as a fork's own
    // may be, loaded there on the last try
    [TestMethod]
    public async Task An_internal_ad_goes_through_the_tunnel_only_where_marked()
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        var markedRoutes = new List<AdRoute?>();
        var internalRoutes = new List<AdRoute?>();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, markedRoutes, () => client, canShow: false),
                ProviderName = "marked",
                CanShowOverVpn = true
            },
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, internalRoutes, () => client, canShow: true,
                    isInternal: true),
                ProviderName = "internal"
            }
        ];

        // the flexible ad's last try, through the tunnel, finds no network: the connect goes on without it
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);

        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.BeforeVpn, AdRoute.Passthrough, AdRoute.OverVpn },
            markedRoutes);

        Assert.IsEmpty(internalRoutes);
    }

    // An ad tries the tunnel only where a network for that kind of ad can show there, where the person is: one marked
    // network of any kind gave every ad a try through the tunnel, an empty one, so the try around it was not its last
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public async Task An_ad_tries_the_tunnel_only_where_a_network_for_it_can_show_there(bool isMarked,
        bool isExcludedHere)
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Rewarded);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        // the rewarded networks fail; one records each try's route and whether it is the last
        var routes = new List<AdRoute?>();
        var lastRoutes = new List<bool>();
        var recordingProvider = new TestAdProvider(accessManager);
        recordingProvider.LoadAdCallback = () => {
            var status = client?.Session?.Status;
            routes.Add(status?.AdRoute);
            lastRoutes.Add(status?.IsLastAdRoute ?? false);
            throw new LoadAdException("The load fails for the test.");
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd),
                ProviderName = "interstitial",
                CanShowOverVpn = true
            },
            new AppAdProviderItem { AdProvider = recordingProvider, ProviderName = "recording" },
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager) { FailLoad = true },
                ProviderName = "rewarded",
                CanShowOverVpn = isMarked,
                ExcludeCountryCodes = isExcludedHere ? [AppRegionInfo.CurrentRegion.Name] : []
            }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        var ex = await Assert.ThrowsAsync<Exception>(() =>
            app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));

        var isTunnelTried = isMarked && !isExcludedHere;
        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.BeforeVpn, AdRoute.Passthrough }, routes);
        CollectionAssert.AreEqual(new[] { false, !isTunnelTried }, lastRoutes);

        // the session's last failure comes back as the app's own exception, where it was the service's ApiException,
        // with the networks' own errors
        Assert.AreEqual(typeof(LoadAdException), ex.GetType());
        StringAssert.Contains(ex.Message, isTunnelTried ? "rewarded:" : "recording:");
    }

    // A network whose ad loaded but did not show took every try, the networks after it never asked
    [TestMethod]
    public async Task A_network_whose_ad_does_not_show_gives_its_turn_to_the_next()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var failingProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) { FailShow = true };
        var nextProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = failingProvider, ProviderName = "failing" },
            new AppAdProviderItem { AdProvider = nextProvider, ProviderName = "next" }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);

        // the first try, before the VPN, shows the next network's ad
        Assert.AreEqual(1, failingProvider.LoadAdCount);
        Assert.AreEqual(1, nextProvider.LoadAdCount);
    }

    // A preloaded ad serves the connect: it was loaded again where the test network gave its load time in local time,
    // which on a host west of UTC read as long past
    [TestMethod]
    public async Task A_preloaded_ad_serves_the_connect_without_a_second_load()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = true;
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];

        // the app's own preload at a window may hold the loader, which a second preload leaves to it
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        await app.AdManager.PreloadAd(AppUiContext.RequiredContext, TestCt);
        await AssertEqualsWait(true, () => adProvider.AdLoadedTime != null);
        Assert.AreEqual(1, adProvider.LoadAdCount);
        Assert.AreEqual(DateTimeKind.Utc, adProvider.AdLoadedTime?.Kind, "the contract's load time is in UTC");

        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        Assert.AreEqual(1, adProvider.LoadAdCount);
    }

    // The ad network's start held up the page's first frame on a slow phone
    [TestMethod]
    [DoNotParallelize] // the process-global AppUiContext: a parallel test's window has this app preload too
    public async Task A_preload_waits_until_the_window_is_fully_drawn()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) {
            AdLifeSpan = TimeSpan.Zero // each preload loads anew
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = true;
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];

        // the app's own preload, at the test app's window, first
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        await AssertEqualsWait(true, () => adProvider.AdLoadedTime != null);

        var fullyDrawn = new TaskCompletionSource();
        var uiContext = new TestWindowUiContext { FullyDrawn = fullyDrawn.Task };
        var preload = app.AdManager.PreloadAd(uiContext, TestCt);
        await Task.Delay(200, TestCt);
        Assert.AreEqual(1, adProvider.LoadAdCount);

        fullyDrawn.SetResult();
        await preload;
        Assert.AreEqual(2, adProvider.LoadAdCount);
    }

    // Where the person opens the app to watch the ad a session waits for, they see the app first
    [TestMethod]
    [DoNotParallelize] // sets the process-global AppUiContext
    public async Task An_ad_a_session_waits_for_shows_once_the_window_is_fully_drawn()
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper, adProviderAdType: AdType.InterstitialAd);
        var app = appDom.App;
        var fullyDrawn = new TaskCompletionSource();
        AppUiContext.Context = new TestWindowUiContext { FullyDrawn = fullyDrawn.Task };

        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var connect = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        await Task.Delay(300, TestCt);
        Assert.AreEqual(0, appDom.TestAdProvider.ShowAdCount);

        fullyDrawn.SetResult();
        await connect;
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(1, appDom.TestAdProvider.ShowAdCount);
    }

    // The internal ad, listed before a paid network, took the last try before it
    [TestMethod]
    public async Task The_internal_ad_comes_after_the_paid_networks_wherever_the_head_lists_it()
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        var internalRoutes = new List<AdRoute?>();
        var paidRoutes = new List<AdRoute?>();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, internalRoutes, () => client, canShow: true,
                    isInternal: true),
                ProviderName = "internal"
            },
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, paidRoutes, () => client, canShow: false),
                ProviderName = "paid"
            }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);

        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.BeforeVpn, AdRoute.Passthrough }, paidRoutes);
        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.Passthrough }, internalRoutes);
    }

    // The extension was offered where no rewarded network serves the person's country, and failed there every time
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task The_extension_is_offered_only_where_a_rewarded_network_serves_the_person(bool isExcludedHere)
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager),
                ExcludeCountryCodes = isExcludedHere ? [AppRegionInfo.CurrentRegion.Name] : []
            }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: TestHelper.CreateNullDevice());
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the server offers it in both: the network alone decides
        Assert.AreEqual(!isExcludedHere, app.State.SessionStatus?.CanExtendByRewardedAd);
    }

    // An extension's ad whose window went during its try left the session waiting, its new traffic around the tunnel:
    // nothing shows an extension's ad later
    [TestMethod]
    public async Task A_window_gone_during_an_extensions_ad_ends_its_wait()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;

        var adProvider = new TestAdProvider(accessManager);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the person leaves the app while the ad loads
        adProvider.LoadAdCallback = () => throw new UiContextNotAvailableException();
        await Assert.ThrowsExactlyAsync<ShowAdNoUiException>(() => app.Api.App.ExtendByRewardedAd(TestCt));
        var session = (ClientSession)(client?.Session ?? throw new InvalidOperationException("No session."));
        Assert.IsFalse(session.AdHandler.IsWaitingForAd);
        Assert.IsFalse(session.PassthroughState.PassthroughForAd);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
    }

    // Two extensions asked together both passed the look at a show under way before either marked it, and showed two
    // ads, each with a wait of its own
    [TestMethod]
    public async Task Two_extensions_asked_together_show_one_ad()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;
        var adProvider = new TestAdProvider(accessManager);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        HoldingMessageClient? messageClient = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient ?? throw new InvalidOperationException("No channel yet.")
        };

        messageClient = new HoldingMessageClient(new TcpMessageClient(device.VpnServiceConfigFolder));
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the first's ask for the session's wait held before the service has it: the session still reads connected
        messageClient.Hold(nameof(ApiSetWaitForAdRequest));
        var firstExtension = app.Api.App.ExtendByRewardedAd(TestCt);

        // refused at once by the show under way, not by the session's state; the first let go either way
        try {
            await messageClient.Held.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                app.Api.App.ExtendByRewardedAd(TestCt).WaitAsync(TimeSpan.FromSeconds(10), TestCt));

            Assert.AreEqual("An ad is already being shown.", exception.Message);
        }
        finally {
            messageClient.Release();
        }

        await firstExtension;
        Assert.AreEqual(1, adProvider.LoadAdCount);
        Assert.IsNull(app.State.SessionStatus?.SessionExpirationTime, "The reward must be granted.");
    }

    // A show the session's state set off during an extension's ad failed for the show under way, and the app ended
    // the connection for that failure
    [TestMethod]
    public async Task An_automatic_show_during_an_extension_leaves_the_wait_to_it()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;
        var adProvider = new TestAdProvider(accessManager);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper,
            _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);
        var sessionInfo = WithAdRequirement(
            client?.Session?.Info ?? throw new InvalidOperationException("No session."), AdRequirement.Rewarded);

        adProvider.LoadAdCompletionSource =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        var automaticShow = app.AdManager.ShowAd(AppUiContext.RequiredContext, sessionInfo, TestCt);

        // answered at once, while the extension's ad still loads; the load let go either way
        try {
            Assert.IsNull(await automaticShow.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        }
        finally {
            adProvider.LoadAdCompletionSource.TrySetResult();
        }

        await extension;
        Assert.AreEqual(1, adProvider.LoadAdCount);
        Assert.IsNull(app.State.SessionStatus?.SessionExpirationTime, "The reward must be granted.");
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // an app over a server that extends a session by a rewarded ad, its network the given one
    // An extension's request for its session's wait, held before the service had it, reached the session the service
    // made since in that one's place, whose traffic then went around the tunnel for an ad no one would show
    [TestMethod]
    public async Task A_delayed_extension_wait_cannot_put_a_replacement_session_in_passthrough()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager);
        HoldingMessageClient? messageClient = null;
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient ?? throw new InvalidOperationException("No channel yet."),
            ClientCreated = x => client = x
        };

        messageClient = new HoldingMessageClient(new TcpMessageClient(device.VpnServiceConfigFolder));
        await using var app = CreateExtendableApp(accessManager, adProvider, device);
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);
        var firstClient = client;

        // the extension's ask for its session's wait held before the service has it, while the service makes the
        // session again by itself, the app's connection untouched
        messageClient.Hold(nameof(ApiSetWaitForAdRequest));
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        try {
            await messageClient.Held.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            var vpnService = device.VpnService ?? throw new InvalidOperationException("No VPN service.");
            Assert.IsTrue(await vpnService.Connect(forceReconnect: true), "The service did not connect again.");
            Assert.AreNotSame(firstClient, client, "The service kept its client.");
        }
        finally {
            messageClient.Release();
        }

        // the old wait refused, or its show ended with its session: its own end, never the test's deadline
        await AssertEnds(extension, TimeSpan.FromSeconds(20));
        var ex = await Assert.ThrowsAsync<Exception>(() => extension);
        Assert.IsTrue(ex is InvalidOperationException or OperationCanceledException, $"Another failure: {ex}");
        var session = client?.Session ?? throw new InvalidOperationException("No session.");
        Assert.IsFalse(session.AdHandler.IsWaitingForAd, "The old ad's wait reached the session made since.");
    }

    // Two servers whose access managers both gave session 1: the next session's ad was taken for the earlier session's
    // show still on screen, so it never showed, and the old ad's result went to the new session's wait
    [TestMethod]
    public async Task A_new_connect_with_the_same_session_number_gets_its_own_ad()
    {
        using var firstAccessManager = await TestHelper.CreateAccessManager();
        await using var firstServer = await TestHelper.CreateServer(firstAccessManager);
        using var secondAccessManager = await TestHelper.CreateAccessManager();
        await using var secondServer = await TestHelper.CreateServer(secondAccessManager);
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var rewardedAdProvider = new TestAdProvider(firstAccessManager) {
            ShowAdCompletionSource = showCompletionSource,
            IsCancelIgnored = true
        };

        var interstitialAdProvider = new TestAdProvider(firstAccessManager, AdType.InterstitialAd);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ClientCreated = x => client = x };
        firstAccessManager.CanExtendPremiumByAd = true;
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = rewardedAdProvider },
            new AppAdProviderItem { AdProvider = interstitialAdProvider }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var firstProfileId = await ImportPublicToken(app, firstAccessManager);
        var secondToken = await secondAccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var secondProfileId = app.VpnProfileService.ImportAccessKey(secondToken.ToAccessKey()).VpnProfileId;
        await app.Connect(firstProfileId, TestCt, ConnectPlanId.PremiumByTrial);
        var firstSessionId = client?.Session?.Info.SessionId;

        // the extension's ad stays on screen past the disconnect; the other server's session asks for an ad
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        await AssertEqualsWait(1, () => rewardedAdProvider.ShowAdCount);
        await app.Disconnect();
        var connect = app.Connect(secondProfileId, TestCt);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        Assert.AreEqual(firstSessionId, client?.Session?.Info.SessionId, "The servers gave different numbers.");

        // the old ad closes: the new session's own ad has its turn
        showCompletionSource.SetResult(ShowAdResult.Closed);
        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            extension.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        Assert.AreEqual(1, interstitialAdProvider.ShowAdCount, "The new session's ad was never shown.");
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // A connect's ad that ignored the disconnect's cancel held the app's one try at a time, so the next connect's ad,
    // asked while it was still on screen, was dropped, and that session waited for an ad no one would show
    [TestMethod]
    public async Task A_connect_ad_that_ignores_its_cancel_leaves_the_next_connect_its_ad()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) {
            ShowAdCompletionSource = showCompletionSource,
            IsCancelIgnored = true
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions,
            device: TestHelper.CreateNullDevice());

        var token = await accessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var profileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;

        // the first connect's ad stays on screen past the disconnect, as a network's that takes no cancel
        var firstConnect = app.Connect(profileId, TestCt);
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        await app.Disconnect();
        await AssertEnds(firstConnect, TimeSpan.FromSeconds(10));
        await Assert.ThrowsExactlyAsync<UserCanceledException>(() => firstConnect);
        var connect = app.Connect(profileId, TestCt);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);

        // the old ad closes: the new session's own ad has its turn
        showCompletionSource.SetResult(ShowAdResult.Closed);
        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        Assert.AreEqual(2, adProvider.ShowAdCount, "The new session's ad was never shown.");
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // The post delay was the ad manager's, not its show's session's: a session the service made in that one's place
    // during the delay read as connected, and never got its own ad
    [TestMethod]
    public async Task A_session_made_again_during_the_post_delay_gets_its_own_ad()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.ShowAdPostDelay = TimeSpan.FromSeconds(3);
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ClientCreated = x => client = x };
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var profileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;

        // the first session's ad has shown, its post delay under way
        var connect = app.Connect(profileId, TestCt);
        await AssertEqualsWait(true, () => app.AdManager.IsWaitingForPostDelay);
        var firstClient = client;

        // the service makes the session again by itself: its own ad comes, after the first one's delay
        var vpnService = device.VpnService ?? throw new InvalidOperationException("No VPN service.");
        var reconnect = vpnService.Connect(forceReconnect: true);
        await AssertEqualsWait(2, () => adProvider.ShowAdCount, "The new session's ad was never shown.",
            timeout: 20_000);

        Assert.IsTrue(await reconnect.WaitAsync(TimeSpan.FromSeconds(20), TestCt),
            "The service did not connect again.");

        // its own post delay over, it is connected, its wait ended
        Assert.AreNotSame(firstClient, client, "The service kept its client.");
        await AssertEqualsWait(false, () => client?.Session?.AdHandler.IsWaitingForAd ?? true,
            "The new session still waits for its ad.", timeout: 20_000);

        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        await AssertEqualsWait(AppConnectionState.Connected, () => app.State.ConnectionState);
        Assert.AreEqual(2, adProvider.ShowAdCount, "An ad more than the two sessions' own showed.");
    }

    // A session the service made in another's place, waiting for its ad on the same route as the one before, was no
    // change to the app, which never asked for its ad: the earlier session's held ad ended, and the new one waited for
    // good. The session's identity counts for a waiting session
    [TestMethod]
    public async Task A_session_made_in_anothers_place_waiting_on_the_same_route_gets_its_ad()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) {
            ShowAdCompletionSource = showCompletionSource
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ClientCreated = x => client = x };
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var profileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;

        // the first session's ad on screen, the service makes the session again by itself, waiting on the same route
        var connect = app.Connect(profileId, TestCt);
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        var firstClient = client;
        var vpnService = device.VpnService ?? throw new InvalidOperationException("No VPN service.");
        var reconnect = vpnService.Connect(forceReconnect: true);
        await AssertEqualsWait(true, () => client != firstClient && client?.Session?.AdHandler.IsWaitingForAd == true,
            "The service did not make the session again.");

        // the old ad closes: the new session's own ad comes
        showCompletionSource.SetResult(ShowAdResult.Closed);
        await AssertEqualsWait(2, () => adProvider.ShowAdCount, "The new session's ad was never shown.",
            timeout: 20_000);

        Assert.IsTrue(await reconnect.WaitAsync(TimeSpan.FromSeconds(20), TestCt),
            "The service did not connect again.");

        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        await AssertEqualsWait(AppConnectionState.Connected, () => app.State.ConnectionState);
    }

    // An automatic show reserved the turn before it looked at its session, so one for a session the service had
    // replaced took it, and the current session's show, finding a show under way, left that session's wait with none.
    // An automatic show is admitted only for the session of the moment, under the reservation's lock
    [TestMethod]
    public async Task An_automatic_show_for_a_session_no_longer_the_services_is_not_admitted()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ClientCreated = x => client = x };
        await using var app = CreateExtendableApp(accessManager, adProvider, device);
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);

        // a session the service had before, by its server's ID and a local ID of its own
        var currentInfo = client?.Session?.Info ?? throw new InvalidOperationException("No session.");
        var node = JsonSerializer.SerializeToNode(WithAdRequirement(currentInfo, AdRequirement.Rewarded)) ??
                   throw new InvalidOperationException("The session info has no JSON.");

        node[nameof(SessionInfo.LocalSessionId)] = "a session made before";
        var oldInfo = node.Deserialize<SessionInfo>() ?? throw new InvalidOperationException("No session info.");

        Assert.IsNull(await app.AdManager.ShowAd(AppUiContext.RequiredContext, oldInfo, TestCt));
        Assert.AreEqual(0, adProvider.ShowAdCount);
    }

    // A show whose session the service made again took its own result's refusal for a failed try, read the new
    // session's route and went on with another ad for its own session there. A show reads only its own session's words,
    // and ends at once, as at its session's end; the new session, waiting on another route, gets its own ad. It is
    // made on the service's side alone before the held result goes: a look of the app's at it may wait for the channel
    // that result holds
    [TestMethod]
    public async Task A_show_whose_session_was_made_again_ends_at_its_refused_result()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager);
        var interstitialProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        HoldingMessageClient? messageClient = null;
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient ?? throw new InvalidOperationException("No channel yet."),
            ClientCreated = x => client = x
        };

        messageClient = new HoldingMessageClient(new TcpMessageClient(device.VpnServiceConfigFolder));
        await using var app = CreateExtendableApp(accessManager, adProvider, device, interstitialProvider);
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the extension's ad shown on its route around the tunnel, its result held before the service has it
        messageClient.Hold(nameof(ApiSetAdOkRequest));
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        var reconnect = await MakeSessionAgainWhileResultHeld(messageClient, device, accessManager, () => client);

        // the refusal ends the show as its session's end, with no other ad of its own; the new session gets its own
        await AssertEnds(extension, TimeSpan.FromSeconds(20));
        await Assert.ThrowsAsync<OperationCanceledException>(() => extension);
        Assert.IsTrue(await reconnect.WaitAsync(TimeSpan.FromSeconds(20), TestCt), "The new session did not connect.");
        Assert.AreEqual(1, adProvider.ShowAdCount, "Another rewarded ad was shown for the session gone.");
        Assert.AreEqual(1, interstitialProvider.ShowAdCount, "The new session's own ad was not shown once.");
    }

    // The service makes the session again by itself while the show's result is held, and the new session waits for an
    // ad of its own before its VPN; the result goes once the service shows it so
    private async Task<Task<bool>> MakeSessionAgainWhileResultHeld(HoldingMessageClient messageClient,
        TestDevice device, TestAccessManager accessManager, Func<VpnHoodClient?> getClient)
    {
        try {
            await messageClient.Held.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            var firstClient = getClient();
            accessManager.SessionAdRequirement = AdRequirement.Flexible;
            var vpnService = device.VpnService ?? throw new InvalidOperationException("No VPN service.");
            var reconnect = vpnService.Connect(forceReconnect: true);
            await AssertEqualsWait(true, () => getClient() is { } client && client != firstClient &&
                                               client.Session?.Status.AdRoute == AdRoute.BeforeVpn,
                "The service did not make the session again, waiting for its own ad before its VPN.");

            return reconnect;
        }
        finally {
            messageClient.Release();
        }
    }

    // A rewarded result that named its session but carried no ad data took the session's wait for done even where the
    // session waited for no ad, which the manager's word says is refused. A named rewarded result needs the wait,
    // with its data or without
    [TestMethod]
    public async Task A_named_rewarded_result_without_data_needs_its_sessions_wait()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ClientCreated = x => client = x };
        await using var app = CreateExtendableApp(accessManager, adProvider, device);
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the session up, waiting for no ad; a manager of its own sends the result, as another app part's would
        var session = client?.Session ?? throw new InvalidOperationException("No session.");
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null);
        var adResult = new AdResult { AdData = null, IsClicked = false, NetworkName = "test" };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.SetAdOk(session.Info.LocalSessionId, adResult, isRewarded: true, TestCt));
    }

    // a task's own end within the time given, so an assertion on how it ended never takes the test's deadline for it
    private static async Task AssertEnds(Task task, TimeSpan timeout)
    {
        var ended = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
        Assert.AreSame(task, ended, "The task did not end in time.");
    }

    // the session as the service shows it, but asking for the ad given, as a server's word would
    private static SessionInfo WithAdRequirement(SessionInfo sessionInfo, AdRequirement adRequirement)
    {
        var node = JsonSerializer.SerializeToNode(sessionInfo) ??
                   throw new InvalidOperationException("The session info has no JSON.");

        node[nameof(SessionInfo.AdRequirement)] = JsonSerializer.SerializeToNode(adRequirement);
        return node.Deserialize<SessionInfo>() ?? throw new InvalidOperationException("The session info is gone.");
    }

    private VpnHoodApp CreateExtendableApp(TestAccessManager accessManager, TestAdProvider adProvider,
        TestDevice device, TestAdProvider? interstitialProvider = null)
    {
        accessManager.CanExtendPremiumByAd = true;
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = interstitialProvider == null
            ? [new AppAdProviderItem { AdProvider = adProvider }]
            : [
                new AppAdProviderItem { AdProvider = adProvider },
                new AppAdProviderItem { AdProvider = interstitialProvider }
            ];

        return TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
    }

    // the server's public key in the app: the profile its connects use
    private async Task<Guid> ImportPublicToken(VpnHoodApp app, TestAccessManager accessManager)
    {
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        return app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
    }

    // An extension's ad, on its caller's token, outlived the disconnect: the person waited on it after the session it
    // was for had ended
    [TestMethod]
    public async Task A_disconnect_ends_an_extensions_ad()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager) {
            ShowAdCompletionSource = new TaskCompletionSource<ShowAdResult>(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };

        await using var app = CreateExtendableApp(accessManager, adProvider, TestHelper.CreateNullDevice());
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the extension's ad is on screen as the person disconnects
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        await app.Disconnect();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            extension.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
    }

    // An extension's ad that closed after a disconnect and a new connect told its result to the new session, which took
    // the old session's reward
    [TestMethod]
    public async Task Extension_completion_cannot_reward_a_reconnected_session()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adProvider = new TestAdProvider(accessManager) {
            ShowAdCompletionSource = showCompletionSource,
            IsCancelIgnored = true
        };

        await using var app = CreateExtendableApp(accessManager, adProvider, TestHelper.CreateNullDevice());
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the extension's ad stays on screen while the person disconnects and connects again
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        await app.Disconnect();
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);
        Assert.IsNotNull(app.State.SessionStatus?.SessionExpirationTime);

        // then the old ad closes, its reward earned
        showCompletionSource.SetResult(ShowAdResult.Closed);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            extension.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        await app.ForceUpdateState(TestCt);
        Assert.IsNotNull(app.State.SessionStatus?.SessionExpirationTime, "The new session took the old ad's reward.");
    }

    // A connect's ad that met an earlier session's extension still on screen was left to it: nothing showed the new
    // session its own ad, and the old ad's result ended its wait
    [TestMethod]
    public async Task A_new_connect_gets_its_ad_after_the_previous_show_ends()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adProvider = new TestAdProvider(accessManager) {
            ShowAdCompletionSource = showCompletionSource,
            IsCancelIgnored = true
        };

        await using var app = CreateExtendableApp(accessManager, adProvider, TestHelper.CreateNullDevice());
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);

        // the extension's ad stays on screen past the disconnect; the next connect asks for a rewarded ad
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        await app.Disconnect();
        var connect = app.Connect(profileId, TestCt, ConnectPlanId.PremiumByRewardedAd);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);

        // the old ad closes: the new session's own ad has its turn
        showCompletionSource.SetResult(ShowAdResult.Closed);
        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            extension.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        Assert.AreEqual(2, adProvider.ShowAdCount, "The new session's ad was never shown.");
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // An earlier session's extension that failed after a new connect moved the new session's wait to its next route, so
    // the new session's ad skipped the route it waited on
    [TestMethod]
    public async Task Old_failure_cannot_advance_the_next_route()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adProvider = new TestAdProvider(accessManager) {
            ShowAdCompletionSource = showCompletionSource,
            IsCancelIgnored = true
        };

        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ClientCreated = x => client = x };
        await using var app = CreateExtendableApp(accessManager, adProvider, device);
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        await app.Disconnect();
        var connect = app.Connect(profileId, TestCt, ConnectPlanId.PremiumByRewardedAd);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        var waitedRoute = client?.Session?.Status.AdRoute ?? throw new InvalidOperationException("No ad route.");

        // the routes the loads from here on are on; then the old ad fails, its later ads show at once
        List<AdRoute?> loadRoutes = [];
        adProvider.LoadAdCallback = () => {
            loadRoutes.Add(client?.Session?.Status.AdRoute);
            return Task.CompletedTask;
        };

        adProvider.ShowAdCompletionSource = null;
        showCompletionSource.SetException(new ShowAdException("The old ad failed for the test."));
        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            extension.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        CollectionAssert.AreEqual(new AdRoute?[] { waitedRoute }, loadRoutes, "The old failure moved the new route.");
    }

    // An earlier session's extension whose window went after a new connect stopped the new session's wait as its own
    // cleanup, and the new connect failed
    [TestMethod]
    public async Task Lost_extension_start_cleanup_cannot_stop_the_next_wait()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var loadCompletionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adProvider = new TestAdProvider(accessManager) {
            LoadAdCompletionSource = loadCompletionSource,
            IsCancelIgnored = true
        };

        await using var app = CreateExtendableApp(accessManager, adProvider, TestHelper.CreateNullDevice());
        var profileId = await ImportPublicToken(app, accessManager);
        await app.Connect(profileId, TestCt, ConnectPlanId.PremiumByTrial);
        var extension = app.Api.App.ExtendByRewardedAd(TestCt);
        await AssertEqualsWait(1, () => adProvider.LoadAdCount);
        await app.Disconnect();
        var connect = app.Connect(profileId, TestCt, ConnectPlanId.PremiumByRewardedAd);
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);

        // the old ad's window goes, so it ends its wait; the new session's ad then loads at once
        adProvider.LoadAdCompletionSource = null;
        loadCompletionSource.SetException(new UiContextNotAvailableException());
        await connect.WaitAsync(TimeSpan.FromSeconds(20), TestCt);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            extension.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // A preload during a show, as in the wait between its load and its show, cleared the item the show was to show, or
    // loaded over it: the loader is the show's from its load to its end
    [TestMethod]
    public async Task A_preload_during_a_show_leaves_its_ad_alone()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var showCompletionSource =
            new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) {
            ShowAdCompletionSource = showCompletionSource
        };

        // a window of its own: no app here sets the process's
        var uiContext = new TestAppUiContext();
        var compositeAdService = new AppCompositeAdService([new AppAdProviderItem { AdProvider = adProvider }],
            loadAdTimeout: TimeSpan.FromSeconds(30), tracker: null);

        var show = compositeAdService.LoadAndShowAd(uiContext, customData: "", countryCode: null, AdRoute.Passthrough,
            loadAdPostDelay: TimeSpan.Zero, TestCt);

        // the show holds its ad on screen, and a preload's load would fail
        await AssertEqualsWait(1, () => adProvider.ShowAdCount);
        adProvider.FailLoad = true;
        await compositeAdService.PreloadAd(uiContext, countryCode: null, AdRoute.BeforeVpn, TestCt);

        showCompletionSource.SetResult(ShowAdResult.Closed);
        var result = await show;
        Assert.AreEqual(ShowAdResult.Closed, result.ShowAdResult);
        Assert.AreEqual(1, adProvider.LoadAdCount);
    }

    // A cancel a network answered with an error of its own was tracked and counted as the network's failed load
    [TestMethod]
    public async Task A_cancel_answered_with_a_networks_error_tracks_no_failed_load()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var tracker = new TestTracker { IsEnabled = true };
        var uiContext = new TestAppUiContext(); // a window of its own: no app here sets the process's
        var compositeAdService = new AppCompositeAdService([new AppAdProviderItem { AdProvider = adProvider }],
            loadAdTimeout: TimeSpan.FromMilliseconds(200), tracker);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        adProvider.LoadAdCallback = () => {
            cancellationTokenSource.Cancel();
            throw new LoadAdException("Test: the network's own error, as the caller gave up.");
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => compositeAdService.PreloadAd(
            uiContext, countryCode: null, AdRoute.BeforeVpn, cancellationTokenSource.Token));

        Assert.IsFalse(tracker.TrackEvents.Any(x => x.EventName == "vh_ad_load_failed"));

        // a network's own timeout is a failed load all the same
        adProvider.LoadAdCallback = () => Task.Delay(Timeout.InfiniteTimeSpan, TestCt);
        await Assert.ThrowsAsync<LoadAdException>(() => compositeAdService.PreloadAd(
            uiContext, countryCode: null, AdRoute.BeforeVpn, TestCt));

        Assert.ContainsSingle(tracker.TrackEvents.Where(x => x.EventName == "vh_ad_load_failed"));
    }

    // A start without the app ran on options an older build saved, whose flexible ad's last try went through the
    // tunnel, where none of the app's networks may show: the internal ad had its turn there, not on the route before
    // it, which it shows on
    [TestMethod]
    public async Task A_tunnel_route_the_app_no_longer_fills_leaves_the_internal_ad_its_turn_before_it()
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        VpnHoodClient? client = null;
        var clientCount = 0;
        var device = new TestDevice(TestAppHelper,
            _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => {
                client = x;
                Interlocked.Increment(ref clientCount);
            }
        };

        var networkRoutes = new List<AdRoute?>();
        var internalRoutes = new List<AdRoute?>();
        var consentRoutes = new List<AdRoute?>();
        var passthroughIsLastRoutes = new List<bool>();
        var appOptions = CreateRouteRecordingAppOptions(accessManager, () => client, AdType.InterstitialAd,
            canShowInternalAd: true, networkRoutes, internalRoutes, consentRoutes, passthroughIsLastRoutes);

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.Disconnect();
        await MarkSavedAdsOverVpn(app, device, isRewarded: false);
        networkRoutes.Clear();
        internalRoutes.Clear();
        consentRoutes.Clear();
        passthroughIsLastRoutes.Clear();
        Volatile.Write(ref clientCount, 0);

        // a start from them without the app, as Android's always-on after an update
        await device.StartVpnService(TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 30000);

        AssertTunnelRouteOffered(passthroughIsLastRoutes);
        Assert.AreEqual(1, Volatile.Read(ref clientCount), "The session must be kept.");
        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.Passthrough }, internalRoutes);
        CollectionAssert.DoesNotContain(networkRoutes, AdRoute.OverVpn);
        CollectionAssert.DoesNotContain(consentRoutes, AdRoute.OverVpn);
    }

    // The same for an extension's rewarded ad on such a session: its internal ad had no route it could show on, and the
    // reward was lost
    [TestMethod]
    public async Task An_extensions_tunnel_route_the_app_no_longer_fills_leaves_the_internal_ad_its_turn_before_it()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;
        VpnHoodClient? client = null;
        var clientCount = 0;
        var device = new TestDevice(TestAppHelper,
            _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => {
                client = x;
                Interlocked.Increment(ref clientCount);
            }
        };

        var networkRoutes = new List<AdRoute?>();
        var internalRoutes = new List<AdRoute?>();
        var consentRoutes = new List<AdRoute?>();
        var passthroughIsLastRoutes = new List<bool>();
        var appOptions = CreateRouteRecordingAppOptions(accessManager, () => client, AdType.RewardedAd,
            canShowInternalAd: true, networkRoutes, internalRoutes, consentRoutes, passthroughIsLastRoutes);

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);
        await app.Disconnect();
        await MarkSavedAdsOverVpn(app, device, isRewarded: true);
        Volatile.Write(ref clientCount, 0);
        await device.StartVpnService(TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        networkRoutes.Clear();
        internalRoutes.Clear();
        consentRoutes.Clear();
        passthroughIsLastRoutes.Clear();

        await app.Api.App.ExtendByRewardedAd(TestCt);

        AssertTunnelRouteOffered(passthroughIsLastRoutes);
        Assert.AreEqual(1, Volatile.Read(ref clientCount), "The session must be kept.");
        CollectionAssert.AreEqual(new AdRoute?[] { AdRoute.Passthrough }, internalRoutes);
        CollectionAssert.DoesNotContain(networkRoutes, AdRoute.OverVpn);
        CollectionAssert.DoesNotContain(consentRoutes, AdRoute.OverVpn);
        Assert.IsNull(app.State.SessionStatus?.SessionExpirationTime, "The reward must be granted.");
    }

    // The tunnel's try on such a session asked for the consent form and loaded, where nothing of the app's may show
    [TestMethod]
    public async Task A_tunnel_route_the_app_does_not_fill_fails_before_a_consent_form_or_a_load()
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        await using var server = await TestAppHelper.CreateServer(accessManager: accessManager);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        VpnHoodClient? client = null;
        var clientCount = 0;
        var device = new TestDevice(TestAppHelper,
            _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => {
                client = x;
                Interlocked.Increment(ref clientCount);
            }
        };

        var networkRoutes = new List<AdRoute?>();
        var internalRoutes = new List<AdRoute?>();
        var consentRoutes = new List<AdRoute?>();
        var passthroughIsLastRoutes = new List<bool>();
        var appOptions = CreateRouteRecordingAppOptions(accessManager, () => client, AdType.InterstitialAd,
            canShowInternalAd: false, networkRoutes, internalRoutes, consentRoutes, passthroughIsLastRoutes);

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(accessManager.GetToken(accessToken).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.Disconnect();
        await MarkSavedAdsOverVpn(app, device, isRewarded: false);
        networkRoutes.Clear();
        internalRoutes.Clear();
        consentRoutes.Clear();
        passthroughIsLastRoutes.Clear();
        Volatile.Write(ref clientCount, 0);

        // the flexible connect goes on without its ad, on the same session
        await device.StartVpnService(TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 30000);

        AssertTunnelRouteOffered(passthroughIsLastRoutes);
        Assert.AreEqual(1, Volatile.Read(ref clientCount), "The session must be kept.");
        CollectionAssert.Contains(internalRoutes, AdRoute.Passthrough);
        CollectionAssert.DoesNotContain(internalRoutes, AdRoute.OverVpn);
        CollectionAssert.DoesNotContain(networkRoutes, AdRoute.OverVpn);
        CollectionAssert.DoesNotContain(consentRoutes, AdRoute.OverVpn);
    }

    // An extension on such a session whose Passthrough try failed, its networks' and its internal ad's, went on to the
    // tunnel route the app does not fill, and threw that route's failure in place of the ad's own
    [TestMethod]
    public async Task An_extensions_blocked_tunnel_route_reports_the_failure_of_the_route_before_it()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper,
            _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        var networkRoutes = new List<AdRoute?>();
        var internalRoutes = new List<AdRoute?>();
        var consentRoutes = new List<AdRoute?>();
        var passthroughIsLastRoutes = new List<bool>();
        var appOptions = CreateRouteRecordingAppOptions(accessManager, () => client, AdType.RewardedAd,
            canShowInternalAd: false, networkRoutes, internalRoutes, consentRoutes, passthroughIsLastRoutes);

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);
        await app.Disconnect();
        await MarkSavedAdsOverVpn(app, device, isRewarded: true);
        await device.StartVpnService(TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        passthroughIsLastRoutes.Clear();

        var exception = await Assert.ThrowsExactlyAsync<LoadAdException>(() =>
            app.Api.App.ExtendByRewardedAd(TestCt));

        AssertTunnelRouteOffered(passthroughIsLastRoutes);
        Assert.IsFalse(exception.Message.Contains("through the VPN"),
            "The tunnel route's failure took the ad's place.");
    }

    // A network that may not show the ad and the internal ad, each recording the route of its loads, with a consent
    // form recording the route of each ask; passthroughIsLastRoutes: the session's own word, at each Passthrough load
    // of the network, on whether a route follows it
    private AppOptions CreateRouteRecordingAppOptions(TestAccessManager accessManager, Func<VpnHoodClient?> getClient,
        AdType adType, bool canShowInternalAd, List<AdRoute?> networkRoutes, List<AdRoute?> internalRoutes,
        List<AdRoute?> consentRoutes, List<bool> passthroughIsLastRoutes)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdOptions.ConsentProvider = new TestAdConsentProvider {
            GatherCallback = () => consentRoutes.Add(getClient()?.Session?.Status.AdRoute)
        };

        var networkProvider = CreateRouteRecordingAdProvider(accessManager, networkRoutes, getClient, canShow: false,
            adType: adType);

        var recordLoad = networkProvider.LoadAdCallback;
        networkProvider.LoadAdCallback = () => {
            if (getClient()?.Session?.Status is { AdRoute: AdRoute.Passthrough } status)
                passthroughIsLastRoutes.Add(status.IsLastAdRoute);

            return recordLoad();
        };

        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = networkProvider, ProviderName = "network" },
            new AppAdProviderItem {
                AdProvider = CreateRouteRecordingAdProvider(accessManager, internalRoutes, getClient,
                    canShow: canShowInternalAd, isInternal: true, adType: adType),
                ProviderName = "internal"
            }
        ];

        return appOptions;
    }

    // the premise of a test of a session from options an older build saved: the session itself offered the tunnel
    // route after Passthrough
    private static void AssertTunnelRouteOffered(List<bool> passthroughIsLastRoutes)
    {
        Assert.IsTrue(passthroughIsLastRoutes.Count > 0 && passthroughIsLastRoutes.All(x => !x),
            "The session did not offer the tunnel route after Passthrough.");
    }

    // The saved options as an older build saved them, whose networks could show that kind of ad through the tunnel;
    // after the reconfigures the connect set off, which write them again
    private async Task MarkSavedAdsOverVpn(VpnHoodApp app, TestDevice device, bool isRewarded)
    {
        using var reconfigureLock = await app.ReconfigureLock.LockAsync(TestCt);
        var serviceOptionsFile = new VpnServiceOptionsFile(device.VpnServiceConfigFolder);
        var serviceOptions = await serviceOptionsFile.Read(TestCt);
        if (isRewarded)
            serviceOptions.ClientOptions.CanShowRewardedAdOverVpn = true;
        else
            serviceOptions.ClientOptions.CanShowFlexibleAdOverVpn = true;

        await serviceOptionsFile.Write(serviceOptions, TestCt);
    }

    // A reward the server refused before the VPN was followed by a second rewarded ad once the VPN was up
    [TestMethod]
    public async Task A_reward_the_server_refuses_asks_for_no_second_ad()
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper);
        appDom.AccessManager.CanExtendPremiumByAd = true;
        appDom.AccessManager.RejectAllAds = true;

        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() =>
            appDom.Connect(ConnectPlanId.NormalByRewardedAd));

        Assert.AreEqual(SessionErrorCode.AdError, ex.SessionResponse.ErrorCode);
        Assert.AreEqual(1, appDom.TestAdProvider.LoadAdCount);
    }

    // A rewarded ad the person closed before its reward ends the wait for it: it read as the network's failure, and
    // the next network, then the next route, showed them another rewarded ad
    [TestMethod]
    public async Task A_rewarded_ad_closed_before_its_reward_asks_for_no_second_ad()
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper);
        appDom.AccessManager.CanExtendPremiumByAd = true;
        appDom.TestAdProvider.ShowAdError = new RewardNotEarnedException("Test: the ad closed before its reward.");

        var ex = await Assert.ThrowsAsync<Exception>(() => appDom.Connect(ConnectPlanId.NormalByRewardedAd));
        Assert.IsInstanceOfType<RewardNotEarnedException>(ex, ex.ToString());
        Assert.AreEqual(1, appDom.TestAdProvider.LoadAdCount);
    }

    // A cancel the network answers with an error of its own is the caller's cancel: it read as the load's failure
    [TestMethod]
    public async Task A_cancel_a_network_answers_with_its_own_error_stays_a_cancel()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var adProvider = new TestAdProvider(accessManager, AdType.InterstitialAd);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false; // the app's own preload, at its window, would have loaded it first
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        adProvider.LoadAdCallback = () => {
            cancellationTokenSource.Cancel();
            throw new LoadAdException("Test: the network's own error, as the caller gave up.");
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            app.AdManager.AdService.LoadInterstitialAd(AppUiContext.RequiredContext, cancellationTokenSource.Token));
    }

    // A rewarded connect's ad that failed before the VPN made the app disconnect, while the session went on to try it
    // once the VPN was up: the person never got the next try. The session alone decides what a failure means
    [TestMethod]
    public async Task A_rewarded_connects_ad_that_fails_before_the_VPN_is_tried_again_after_it()
    {
        await using var appDom = await AppClientServerDom.Create(TestAppHelper);
        appDom.AccessManager.CanExtendPremiumByAd = true;
        var adProvider = appDom.TestAdProvider;
        adProvider.LoadAdCallback = () => adProvider.LoadAdCount == 1
            ? throw new LoadAdException("The first load fails for the test.")
            : Task.CompletedTask;

        await appDom.Connect(ConnectPlanId.PremiumByRewardedAd);
        Assert.AreEqual(2, adProvider.LoadAdCount);
        Assert.IsNull(appDom.App.State.SessionStatus?.SessionExpirationTime, "The reward must be granted.");
    }

    // An ad blocker the app refuses, met by an ad during a session, left the session waiting for the ad, its new
    // traffic around the tunnel. No route helps it, so the wait ends at once
    [TestMethod]
    public async Task An_ad_blocker_met_during_a_session_ends_its_wait_for_the_ad()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        accessManager.CanExtendPremiumByAd = true;

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) { FailLoad = true } }
        ];
        appOptions.DeviceUiProvider = new TestDeviceUiProvider {
            SystemPrivateDns = new PrivateDns { Provider = "adblocker.test", IsActive = true }
        };

        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        var token = await accessManager.CreateToken(TestCt);
        token.IsPublic = true;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);

        await Assert.ThrowsExactlyAsync<AdBlockerException>(() => app.Api.App.ExtendByRewardedAd(TestCt));
        var session = (ClientSession)(client?.Session ?? throw new InvalidOperationException("No session."));
        Assert.IsFalse(session.AdHandler.IsWaitingForAd);
        Assert.IsFalse(session.PassthroughState.PassthroughForAd);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
    }

    [TestMethod]
    public async Task The_ads_over_the_VPN_follow_the_networks_the_app_started_with()
    {
        // The builder's list loses its one network that can show over the VPN after the start: the loaders still have
        // it, from their own copies, so the session is still told an ad can go through the tunnel
        using var accessManager = await TestAppHelper.CreateAccessManager();
        var markedItem = new AppAdProviderItem {
            AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd),
            CanShowOverVpn = true
        };

        var adProviderItems = new List<AppAdProviderItem> {
            new() { AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) },
            markedItem
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = adProviderItems;
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);

        adProviderItems.Remove(markedItem);
        Assert.IsTrue(app.AdManager.AdService.CanNetworkShowInterstitial(AdRoute.OverVpn));
    }

    // the internal ad, though it may show over the VPN, is no paid ad to try the tunnel for: its provider says so, with
    // no mark of the head's
    [TestMethod]
    public async Task An_internal_ad_alone_is_no_reason_to_try_the_tunnel()
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) },
            // a name of its own, as the app turns one named InternalAd off where its remote settings show none
            new AppAdProviderItem {
                AdProvider = new InternalInAdProvider(),
                ProviderName = "TestInternalAdProvider",
                CanShowOverVpn = true
            }
        ];

        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        Assert.IsFalse(app.AdManager.AdService.CanNetworkShowInterstitial(AdRoute.OverVpn));
    }

    // A white-label app's owner names the networks that show over the VPN in the app's remote settings, in place of the
    // head's marks: one the head left out, or none, even where the head marked one
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task The_remote_settings_name_the_networks_that_show_over_the_VPN_in_place_of_the_heads_marks(
        bool isMarked, bool isNamed)
    {
        using var accessManager = await TestAppHelper.CreateAccessManager();
        var item = new AppAdProviderItem {
            AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd),
            ProviderName = "network",
            CanShowOverVpn = isMarked
        };

        // the copy the app downloaded at an earlier start; their address answers nothing, so no download replaces it
        var appOptions = TestAppHelper.CreateAppOptions();
        Directory.CreateDirectory(appOptions.StorageFolderPath);
        File.WriteAllText(Path.Combine(appOptions.StorageFolderPath, "remote_settings.json"),
            JsonSerializer.Serialize(new RemoteSettings { OverVpnAdProviders = isNamed ? ["network"] : [] }));

        appOptions.RemoteSettingsUrl = new Uri("http://127.0.0.1:9/remote_settings.json");
        appOptions.AdProviderItems = [item];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        Assert.AreEqual(isNamed, app.AdManager.AdService.CanNetworkShowInterstitial(AdRoute.OverVpn));
        Assert.AreEqual(isNamed, item.CanShowOverVpn, "The loaders read the mark on the route through the tunnel.");
    }

    // A private DNS the app does not allow fails the ad as an ad blocker's: the connect ends at the first failed load,
    // with no preload and no second load whose own connection a TLS failure elsewhere could break
    [TestMethod]
    public async Task Adblocker_exception()
    {
        // create client app
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.DeviceUiProvider = new TestDeviceUiProvider {
            SystemPrivateDns = new PrivateDns {
                Provider = "adblocker.test", //this would be failed
                IsActive = true
            }
        };

        await using var appDom = await AppClientServerDom.Create(TestAppHelper,
            adProviderAdType: AdType.InterstitialAd, appOptions: appOptions);

        var adProvider = appDom.TestAdProvider;
        adProvider.FailLoad = true;

        // connect: the failed load is the ad blocker's, which ends the connect
        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = appDom.App.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await Assert.ThrowsExactlyAsync<AdBlockerException>(() =>
            appDom.App.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));

        Assert.AreEqual(1, adProvider.LoadAdCount);
        Assert.AreEqual(AppConnectionState.None, appDom.App.State.ConnectionState);
        Assert.AreEqual(nameof(AdBlockerException), appDom.App.State.LastError?.TypeName);
    }

    // With no list of allowed providers, none is allowed: a private DNS that does not block ads still fails the ad as
    // an ad blocker's; the known list lets it through, and the flexible ad's failure leaves the connect to go on. A
    // null list once let every provider through, so refusing ad blockers took a list to do anything
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task With_no_allowed_list_every_private_DNS_is_an_ad_blocker(bool isKnownListGiven)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdOptions.AllowedPrivateDnsProviders = isKnownListGiven ? AppAdOptions.NonAdBlockingDnsProviders : null;
        appOptions.DeviceUiProvider = new TestDeviceUiProvider {
            SystemPrivateDns = new PrivateDns { Provider = "dns.google", IsActive = true }
        };

        await using var appDom = await AppClientServerDom.Create(TestAppHelper,
            adProviderAdType: AdType.InterstitialAd, appOptions: appOptions);

        appDom.TestAdProvider.FailLoad = true;
        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = appDom.App.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        if (!isKnownListGiven) {
            await Assert.ThrowsExactlyAsync<AdBlockerException>(() =>
                appDom.App.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));
            return;
        }

        await appDom.App.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await appDom.App.WaitForState(AppConnectionState.Connected, TestCt);
    }

    // A route before the last that no network fills, as on a TV, whose only ad is the app's own, fails at once: no load
    // fails there, so no private DNS is blamed as an ad blocker, and the app's own ad shows on the last route. The load
    // failed, and a private DNS outside the allowed list stopped the free connect. Where the app's own ad is left out
    // too, the last route shows nothing, which no blocker kept away either: the flexible connect goes on. No route asks
    // for the networks' consent, which no ad there needs, and which waited out its timeout where Google is out of reach
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_route_no_network_fills_blames_no_ad_blocker(bool isOwnAdHere)
    {
        // the provider's own access manager, which a flexible ad's show never asks
        using var adAccessManager = await TestHelper.CreateAccessManager();
        var ownAd = new TestAdProvider(adAccessManager, AdType.InterstitialAd) { IsInternal = true };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = ownAd,
                ExcludeCountryCodes = isOwnAdHere ? [] : [AppRegionInfo.CurrentRegion.Name]
            }
        ];
        var consentProvider = new TestAdConsentProvider();
        appOptions.AdOptions.ConsentProvider = consentProvider;
        appOptions.DeviceUiProvider = new TestDeviceUiProvider {
            SystemPrivateDns = new PrivateDns { Provider = "adblocker.test", IsActive = true }
        };

        await using var appDom = await AppClientServerDom.Create(TestAppHelper,
            adProviderAdType: AdType.InterstitialAd, appOptions: appOptions);

        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = appDom.App.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await appDom.App.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await appDom.App.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(isOwnAdHere ? 1 : 0, ownAd.ShowAdCount);
        Assert.IsFalse(consentProvider.IsGathered, "A route no network fills asked for the networks' consent.");
    }

    [TestMethod]
    public async Task Consent_form_does_not_count_toward_the_ad_load_limit()
    {
        // the person reads the form for longer than the app waits for an ad to load
        var consentProvider = new TestAdConsentProvider { ReadingTime = TimeSpan.FromSeconds(3) };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.LoadAdTimeout = TimeSpan.FromSeconds(1);
        appOptions.AdOptions.ConsentProvider = consentProvider;
        await using var appDom = await AppClientServerDom.Create(TestAppHelper,
            adProviderAdType: AdType.InterstitialAd, appOptions: appOptions);

        var adProvider = appDom.TestAdProvider;
        var isLoadedAfterConsent = false;
        adProvider.LoadAdCallback = () => {
            isLoadedAfterConsent = consentProvider.IsGathered;
            return Task.CompletedTask;
        };

        // the ad loads once, after the answer
        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = appDom.App.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await appDom.App.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        Assert.IsTrue(isLoadedAfterConsent);
        Assert.AreEqual(1, adProvider.LoadAdCount);
    }

    // A provider or a consent form that cannot work on the device, as AdMob's on a TV, is left out at the start: the
    // app offers no ad it could not show and has no form to ask. The TV's heads used to leave AdMob out themselves
    [TestMethod]
    public async Task What_the_device_cannot_show_is_left_out()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.ConsentProvider = new TestAdConsentProvider { IsSupported = false };
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) { IsSupported = false }
            },
            new AppAdProviderItem {
                AdProvider = new TestAdProvider(accessManager, AdType.RewardedAd) { IsSupported = false }
            }
        ];
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        Assert.IsFalse(app.Descriptor.IsAdSupported);
        Assert.IsFalse(app.Descriptor.IsRewardedAdSupported);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            app.AdManager.ShowAdPrivacyOptions(AppUiContext.RequiredContext, TestCt));
    }

    // A preload with no network to fill it, as on a TV whose only ad is the app's own, loads nothing, where it threw
    // that its route had no provider at each window
    [TestMethod]
    public async Task A_preload_with_no_network_loads_nothing()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = true;
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = new InternalInAdProvider() }];
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        await app.AdManager.PreloadAd(AppUiContext.RequiredContext, TestCt);
    }

    [TestMethod]
    public async Task Rewarded_ad_load_has_no_app_time_limit()
    {
        // the person asked to watch it, so a load slower than the app's limit still shows
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.LoadAdTimeout = TimeSpan.FromSeconds(1);
        await using var appDom = await AppClientServerDom.Create(TestAppHelper, appOptions: appOptions);
        appDom.TestAdProvider.LoadAdCallback = () => Task.Delay(TimeSpan.FromSeconds(3), TestCt);

        await appDom.Connect(ConnectPlanId.PremiumByRewardedAd);
        Assert.AreEqual(1, appDom.TestAdProvider.LoadAdCount);
        Assert.IsNull(appDom.App.State.SessionStatus?.SessionExpirationTime, "The reward must be granted.");
    }

    [TestMethod]
    public async Task Flexible_ad_load_keeps_the_app_time_limit()
    {
        // a Free Server's ad: past the limit, the person connects without it
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.LoadAdTimeout = TimeSpan.FromSeconds(1);
        await using var appDom = await AppClientServerDom.Create(TestAppHelper,
            adProviderAdType: AdType.InterstitialAd, appOptions: appOptions);
        appDom.TestAdProvider.LoadAdCallback = () => Task.Delay(TimeSpan.FromSeconds(10), TestCt);

        var token = await appDom.AccessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = appDom.App.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await appDom.App.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        Assert.AreEqual(2, appDom.TestAdProvider.LoadAdCount, "Once before the tunnel is up and once after.");
    }

    // the internal provider waits for the last route with no mark of the head's, the failing network tried on each
    [TestMethod]
    public async Task An_unmarked_internal_ad_shows_on_the_last_route()
    {
        // create server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // create access item
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);
        var token = accessManager.GetToken(accessToken);

        // configure client app for ad
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdOptions.LoadAdPostDelay = TimeSpan.Zero;
        var testAdProvider = new TestAdProvider(accessManager, AdType.InterstitialAd) {
            FailLoad = true
        };
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = testAdProvider
            },
            new AppAdProviderItem {
                AdProvider = new InternalInAdProvider(),
                ProviderName = "TestInternalAdProvider"
            }
        ];

        // create client app
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);

        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        // connect
        _ = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt); // don't await as it will wait for ad to load
        await app.WaitForState(AppConnectionState.WaitingForAd, TestCt);
        await AssertEqualsWait(true, () => app.State.IsWaitingForInternalAd);
        await AssertEqualsWait(2, () => testAdProvider.LoadAdCount,
            "two times must be tried to reach the internal ad.");

        app.AdManager.AdService.InternalAdDismiss(ShowAdResult.Clicked);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
    }

    // The app's own ad starts with the person in front of the app: for one who left while it connected, its page counted
    // its time down behind another app, and its video was skipped. They may come back to a window Android made again
    [TestMethod]
    [DoNotParallelize] // sets the process-global AppUiContext
    [DataRow(false)]
    [DataRow(true)]
    public async Task The_internal_ad_waits_for_the_person_to_come_back(bool isWindowMadeAgain)
    {
        var window = new TestWindowUiContext { IsInFront = false };
        await RunInternalAdConnect(window, async (app, connect) => {
            await Task.Delay(500, TestCt);
            Assert.IsFalse(app.State.IsWaitingForInternalAd, "The ad started with the person away.");

            if (isWindowMadeAgain) {
                window.IsGone = true;
                AppUiContext.Context = new TestWindowUiContext();
            }
            else
                window.IsInFront = true;

            await AssertEqualsWait(true, () => app.State.IsWaitingForInternalAd);
            app.AdManager.AdService.InternalAdDismiss(ShowAdResult.Closed);
            await connect;
            await app.WaitForState(AppConnectionState.Connected, TestCt);
        });
    }

    // A person who left right after the app's own ad, as by Home at its video's end, had watched it and lost the
    // connection
    [TestMethod]
    [DoNotParallelize] // sets the process-global AppUiContext
    public async Task A_person_who_leaves_after_the_internal_ad_still_connects()
    {
        var window = new TestWindowUiContext();
        await RunInternalAdConnect(window, async (app, connect) => {
            await AssertEqualsWait(true, () => app.State.IsWaitingForInternalAd);
            window.IsInFront = false;
            app.AdManager.AdService.InternalAdDismiss(ShowAdResult.Closed);
            await connect;
            await app.WaitForState(AppConnectionState.Connected, TestCt);
        });
    }

    // a disconnect meanwhile, as from the notification, leaves no ad to meet the person as they come back
    [TestMethod]
    [DoNotParallelize] // sets the process-global AppUiContext
    public async Task A_disconnect_ends_the_internal_ads_wait_for_the_person()
    {
        var window = new TestWindowUiContext { IsInFront = false };
        await RunInternalAdConnect(window, async (app, connect) => {
            await app.Disconnect();
            await Assert.ThrowsExactlyAsync<UserCanceledException>(() => connect);

            window.IsInFront = true;
            await Task.Delay(500, TestCt);
            Assert.IsFalse(app.State.IsWaitingForInternalAd, "The ad of the ended connect started.");
        });
    }

    // A free connect whose only ad is the app's own, as on a TV, in a window the test moves; act runs once the session
    // waits for that ad
    private async Task RunInternalAdConnect(TestWindowUiContext window, Func<VpnHoodApp, Task, Task> act)
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        VpnHoodClient? client = null;
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestAppHelper.CreateTestVpnAdapterOptions())) {
            ClientCreated = x => client = x
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdOptions.PreloadAd = false;
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = new InternalInAdProvider() }];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: device);
        AppUiContext.Context = window;

        var token = await accessManager.CreateToken(TestCt, adRequirement: AdRequirement.Flexible);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var connect = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await AssertEqualsWait(AdRoute.Passthrough, () => client?.Session?.Status.AdRoute);
        await act(app, connect);
    }

    // a network that records the route of each of its loads, which fail where it may not show
    private static TestAdProvider CreateRouteRecordingAdProvider(TestAccessManager accessManager,
        List<AdRoute?> routes, Func<VpnHoodClient?> getClient, bool canShow, bool isInternal = false,
        AdType adType = AdType.InterstitialAd)
    {
        var adProvider = new TestAdProvider(accessManager, adType) { IsInternal = isInternal };
        adProvider.LoadAdCallback = () => {
            routes.Add(getClient()?.Session?.Status.AdRoute);
            return canShow ? Task.CompletedTask : throw new LoadAdException("The load fails for the test.");
        };

        return adProvider;
    }
}