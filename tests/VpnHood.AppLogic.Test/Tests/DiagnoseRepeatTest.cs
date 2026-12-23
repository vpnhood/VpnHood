using System.Net;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Connections;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;
using ClientPolicy = VpnHood.Core.Common.Tokens.ClientPolicy;
using ConnectPlanId = VpnHood.AppLogic.Api.App.ConnectPlanId;

namespace VpnHood.AppLogic.Test.Tests;

// A diagnose tested the free connection after a failed premium trial, whatever had failed: it connects as the last
// connect did, on its plan and to its location, at no cost of its own. Through the API, as every UI asks for it.
[TestClass]
public class DiagnoseRepeatTest : TestAppBase
{
    private const string FreeLocation = "US/California";
    private const string PremiumLocation = "FR/Paris";

    [TestMethod]
    [DataRow(ConnectPlanId.Normal, FreeLocation)]
    [DataRow(ConnectPlanId.PremiumByTrial, PremiumLocation)]
    public async Task A_failed_connect_is_repeated_after_a_restart_too(ConnectPlanId planId, string serverLocation)
    {
        var isTrial = planId == ConnectPlanId.PremiumByTrial;
        var appOptions = TestAppHelper.CreateAppOptions();
        await using (var app = TestAppHelper.CreateClientApp(appOptions)) {
            var token = CreateUnreachableToken();
            var vpnProfileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
            await FailConnect(app, vpnProfileId, serverLocation, planId);
            Assert.AreEqual(isTrial, app.State.HasPremiumTrialFailed);

            // the UI clears the error as it shows it, and only then is Diagnose pressed; a refusal clears the
            // location too
            app.ClearLastError();
            app.VpnProfileService.Update(vpnProfileId,
                new VpnProfileUpdateParams { SelectedLocation = new Patch<string?>(null) });
        }

        await using var restartedApp = TestAppHelper.CreateClientApp(
            TestAppHelper.CreateAppOptions(storagePath: appOptions.StorageFolderPath));

        var failedRequest = ReadLastConnect(restartedApp).Request;
        Assert.AreEqual(planId, failedRequest.PlanId);
        Assert.AreEqual(serverLocation, failedRequest.ServerLocation);

        // the second diagnose repeats the first, the last connect by then
        KeepNetworkCheckLocal(restartedApp);
        for (var i = 0; i < 2; i++) {
            var requestTime = restartedApp.State.ConnectRequestTime;
            await Assert.ThrowsAsync<Exception>(() => restartedApp.Api.App.Diagnose(vpnProfileId: null, TestCt));
            Assert.AreNotEqual(requestTime, restartedApp.State.ConnectRequestTime);
            Assert.AreEqual(failedRequest, ReadLastConnect(restartedApp).Request);
            Assert.AreEqual(serverLocation, restartedApp.State.VpnProfile?.SelectedLocationInfo?.ServerLocation,
                "A connect selects what it connects to, a diagnose too.");

            Assert.IsTrue(restartedApp.State.HasDiagnoseRequested);
            Assert.AreEqual(isTrial, restartedApp.State.HasPremiumTrialFailed);
            restartedApp.ClearLastError();
        }
    }

    // a server's own Diagnose in the list, while the trial failed on another one
    [TestMethod]
    public async Task Another_servers_diagnose_is_an_ordinary_connect_to_it()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfileId = app.VpnProfileService.ImportAccessKey(CreateUnreachableToken().ToAccessKey()).VpnProfileId;
        var otherProfileId = app.VpnProfileService.ImportAccessKey(CreateUnreachableToken().ToAccessKey()).VpnProfileId;
        await FailConnect(app, vpnProfileId, PremiumLocation, ConnectPlanId.PremiumByTrial);

        KeepNetworkCheckLocal(app);
        await Assert.ThrowsAsync<Exception>(() => app.Api.App.Diagnose(otherProfileId, TestCt));
        var request = ReadLastConnect(app).Request;
        Assert.AreEqual(otherProfileId, request.VpnProfileId);
        Assert.AreEqual(ConnectPlanId.Normal, request.PlanId);
        Assert.IsFalse(app.State.HasPremiumTrialFailed);
    }

    // the error on the screen is the last connect's, whoever made it, and that is what a diagnose repeats
    [TestMethod]
    public async Task A_reconnect_nobody_asked_for_takes_the_failed_trials_place()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfileId = app.VpnProfileService.ImportAccessKey(CreateUnreachableToken().ToAccessKey()).VpnProfileId;
        await FailConnect(app, vpnProfileId, PremiumLocation, ConnectPlanId.PremiumByTrial);

        // as after a wake
        await Assert.ThrowsAsync<Exception>(() =>
            app.Connect(uiContext: null, new ConnectOptions { IsRetried = true }, TestCt));
        Assert.IsFalse(app.State.HasPremiumTrialFailed);

        KeepNetworkCheckLocal(app);
        await Assert.ThrowsAsync<Exception>(() => app.Api.App.Diagnose(vpnProfileId: null, TestCt));
        Assert.AreEqual(ConnectPlanId.Normal, ReadLastConnect(app).Request.PlanId);
    }

    // A UI clears the error it has shown when it gets to it, which may be while the diagnose waits at a prompt: the
    // diagnose went on as an ordinary connect, and checked nothing
    [TestMethod]
    public async Task A_diagnose_stays_one_when_the_error_is_cleared_meanwhile()
    {
        await using var server = await TestHelper.CreateServer();
        await using var app = TestAppHelper.CreateClientApp();
        var token = await TestHelper.CreateAccessToken(server);
        var vpnProfileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
        KeepNetworkCheckLocal(app);

        var window = new HeldUiContext();
        try {
            var diagnose = app.Connect(window, new ConnectOptions { VpnProfileId = vpnProfileId, IsDiagnose = true },
                TestCt);

            await window.Asked.WaitAsync(TimeSpan.FromSeconds(30), TestCt);
            app.ClearLastError();
            window.Release();
            await Assert.ThrowsExactlyAsync<NoStableVpnException>(() => diagnose);
        }
        finally {
            window.Release();
        }
    }

    [TestMethod]
    public async Task A_trial_that_connected_is_diagnosed_as_a_trial_and_did_not_fail()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var app = TestAppHelper.CreateClientApp();
        var token = await TestHelper.CreateAccessToken(server);
        var vpnProfileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
        await app.Connect(vpnProfileId, TestCt, ConnectPlanId.PremiumByTrial);
        Assert.IsNotNull(app.State.SessionStatus?.SessionExpirationTime);

        // the check of the tunnel fails after the trial connected, which is no failed trial
        accessManager.LastPlanId = null;
        KeepNetworkCheckLocal(app);
        await Assert.ThrowsExactlyAsync<NoStableVpnException>(() => app.Api.App.Diagnose(vpnProfileId: null, TestCt));
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.AreEqual(ConnectPlanId.PremiumByTrial.ToEngine(), accessManager.LastPlanId);
        Assert.IsFalse(app.State.HasPremiumTrialFailed);
    }

    // The ad paid for the connection that came up, and the server asks for another at each connect: the ordinary plan
    // diagnoses the same free servers without one. Where the location has no such plan the ad is all there is
    [TestMethod]
    [DataRow(60, ConnectPlanId.Normal)]
    [DataRow(null, ConnectPlanId.NormalByRewardedAd)]
    public async Task A_free_connection_an_ad_paid_for_asks_for_no_second_ad(int? normalMinutes, ConnectPlanId expected)
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var adProvider = new TestAdProvider(accessManager);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [new AppAdProviderItem { AdProvider = adProvider }];
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        app.UpdateClientCountry("US");

        var token = await TestHelper.CreateAccessToken(server);
        SetPolicy(token, normalMinutes);
        var vpnProfileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
        await app.Connect(vpnProfileId, TestCt, ConnectPlanId.NormalByRewardedAd);
        Assert.AreEqual(1, adProvider.ShowAdCount);

        // the test server's answer brings its own key, with no policy: the server's own again
        app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        accessManager.LastPlanId = null;
        KeepNetworkCheckLocal(app);
        await Assert.ThrowsExactlyAsync<NoStableVpnException>(() => app.Api.App.Diagnose(vpnProfileId: null, TestCt));
        Assert.AreEqual(expected.ToEngine(), accessManager.LastPlanId);
        Assert.AreEqual(expected == ConnectPlanId.Normal ? 1 : 2, adProvider.ShowAdCount);
    }

    private async Task FailConnect(VpnHoodApp app, Guid vpnProfileId, string serverLocation, ConnectPlanId planId)
    {
        await Assert.ThrowsAsync<Exception>(() => app.Api.App.Connect(vpnProfileId, serverLocation, planId, TestCt));
        Assert.IsNotNull(app.State.LastError);
    }

    // as the app has saved it, so what its last connect really asked for
    private static LastConnect ReadLastConnect(VpnHoodApp app)
    {
        var storage = new Storage(new FileSystemStorageProvider(), app.StorageFolderPath);
        return AppPersistState.Load(storage).LastConnect ??
               throw new InvalidOperationException("No connect was saved.");
    }

    // This machine answers a ping and nothing else, whatever its network: the check before the connect needs one answer
    // and passes, and the tunnel's needs them all and fails
    private static void KeepNetworkCheckLocal(VpnHoodApp app)
    {
        var closedEndPoint = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback);
        app.Diagnoser.TestPingIpAddresses = [IPAddress.Loopback];
        app.Diagnoser.TestNsIpEndPoints = [closedEndPoint];
        app.Diagnoser.TestHttpUris = [new Uri($"http://{closedEndPoint}/")];
    }

    private static void SetPolicy(Token token, int? normalMinutes)
    {
        token.IsPublic = true;
        token.ServerToken.ServerLocations = [FreeLocation, $"{PremiumLocation} [#premium]"];
        token.ClientPolicies = [
            new ClientPolicy {
                ClientCountries = ["*"],
                Normal = normalMinutes,
                NormalByRewardedAd = 180,
                PremiumByTrial = 10,
                PremiumByRewardedAd = 60
            }
        ];
    }

    // a server nobody answers for, so a connect fails at once
    private static Token CreateUnreachableToken()
    {
        var token = TestAppHelper.CreateOfflineToken();
        token.ServerToken.HostEndPoints = [VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback)];
        SetPolicy(token, normalMinutes: 60);
        return token;
    }
}
