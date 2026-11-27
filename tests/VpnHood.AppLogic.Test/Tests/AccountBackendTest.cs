using VpnHood.AppLogic.Api.Billing;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class AccountBackendTest : TestAppBase
{
    // a bare Exception, thrown before the call had its task, where the other calls without their backend fault their
    // task with NotSupportedException
    [TestMethod]
    public async Task Without_an_account_backend_the_calls_fail_in_their_task_as_not_supported()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var account = app.Api.Account;
        var billing = app.Api.Billing;

        Task[] calls = [
            account.Refresh(TestCt),
            account.SignOut(TestCt),
            account.Delete(TestCt),
            billing.GetSubscriptionPlans(TestCt),
            billing.Purchase(new PurchaseParams { PlanToken = "plan" }, TestCt),
            billing.RestorePurchase(TestCt),
            billing.OpenSubscriptionManagement(TestCt)
        ];

        foreach (var call in calls)
            await Assert.ThrowsExactlyAsync<NotSupportedException>(() => call);
    }
}
