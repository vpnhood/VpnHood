using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Api.Billing;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.SplitTunneling;
using VpnHood.AppLogic.App.ApiImpl;
using VpnHood.Core.Common.Exceptions;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class ApiCallFailureTest : TestAppBase
{
    // These threw at the call, before their task existed, which a caller that keeps the task, as one running several
    // calls together does, met before any await; the calls that await give their failures in the task.
    [TestMethod]
    [DoNotParallelize] // clears the process-global AppUiContext; parallel tests restore it
    public async Task A_call_fails_in_its_task_not_at_the_call()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var api = app.Api;
        AppUiContext.Context = null;

        // a getter that throws where the app has no updater, account or store, read inside an async method: a plain
        // return of the call, which ReSharper offers as the await looks redundant, let it out at the call
        await AssertFailsInItsTask<NotSupportedException>(() => api.App.VersionCheck(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.App.VersionCheckPostpone(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.App.StartUpdate(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.App.CompleteUpdate(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.App.GetAutomaticUpdate(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.App.SetAutomaticUpdate(true, TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.Account.Refresh(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.Account.SignOut(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.Account.Delete(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() =>
            api.Billing.Purchase(new PurchaseParams { PlanToken = "a plan" }, TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.Billing.RestorePurchase(TestCt));
        await AssertFailsInItsTask<NotSupportedException>(() => api.Billing.OpenSubscriptionManagement(TestCt));

        // the ad calls, in an app with no ads: no consent to change, no rewarded ad to show
        await AssertFailsInItsTask<InvalidOperationException>(() => api.App.ShowAdPrivacyOptions(TestCt));
        await AssertFailsInItsTask<InvalidOperationException>(() => api.App.ExtendByRewardedAd(TestCt));

        await AssertFailsInItsTask<FormatException>(() => api.App.SetSplitIpsViaApp(
            new SplitIpsViaApp { Includes = "not an address", Excludes = "", Blocks = "" }, TestCt));
        await AssertFailsInItsTask<UiContextNotAvailableException>(() => api.Intents.OpenSettings(TestCt));
        await AssertFailsInItsTask<UiContextNotAvailableException>(() => api.Intents.RequestQuickLaunch(TestCt));
        await AssertFailsInItsTask<UiContextNotAvailableException>(() => api.Intents.RequestNotification(TestCt));
        await AssertFailsInItsTask<UiContextNotAvailableException>(() => api.Intents.RequestLocalNetwork(openSettings: true, TestCt));
        await AssertFailsInItsTask<Exception>(() => api.VpnProfiles.AddByAccessKey("not a key", TestCt));
        await AssertFailsInItsTask<ArgumentException>(() =>
            api.ProxyEndPoints.Parse("", new ProxyEndPointDefaults(), TestCt));
    }

    // a cancel with no token, or one not signaled, faulted the task, where an async method's is canceled
    [TestMethod]
    public async Task A_cancel_is_a_canceled_task_whatever_its_token()
    {
        var tokenless = new OperationCanceledException();
        var task = ApiTask.Run(new Action(() => throw tokenless));
        Assert.IsTrue(task.IsCanceled);
        Assert.AreSame(tokenless, await Assert.ThrowsAsync<OperationCanceledException>(() => task), "its own exception");

        using var cancellationTokenSource = new CancellationTokenSource();
        var unsignaled = new OperationCanceledException(cancellationTokenSource.Token);
        var valueTask = ApiTask.Run(new Func<int>(() => throw unsignaled));
        Assert.IsTrue(valueTask.IsCanceled);
        Assert.AreSame(unsignaled, await Assert.ThrowsAsync<OperationCanceledException>(() => valueTask));
    }

    private static async Task AssertFailsInItsTask<TException>(Func<Task> call) where TException : Exception
    {
        Task task;
        try {
            task = call();
        }
        catch (Exception ex) {
            Assert.Fail($"The call threw before its task existed: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        await Assert.ThrowsAsync<TException>(() => task);
    }
}
