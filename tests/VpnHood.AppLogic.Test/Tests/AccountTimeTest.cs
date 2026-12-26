using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Test.Providers;

namespace VpnHood.AppLogic.Test.Tests;

// Each UI reads the account again when the state's AccountTime moves, so a sign-in from a paired
// browser reaches the TV's own screen. The time must move on a sign-in and a sign-out, and stay put
// on a plain read, or a UI would read the account at every state.
[TestClass]
public class AccountTimeTest : TestAppBase
{
    [TestMethod]
    public async Task Moves_on_sign_in_and_sign_out_only()
    {
        var accountProvider = new TestAccountProvider {
            Account = new Account {
                UserId = Guid.Empty.ToString(),
                Email = "buyer@example.com",
                Subscription = null,
                AccessCodeInfo = null
            }
        };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [TestAppHelper.CreateOfflineToken().ToAccessKey()];
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var accountService = app.AppServices.AccountService
                             ?? throw new InvalidOperationException("The test app has no account service.");

        var signedOutTime = app.State.AccountTime;
        Assert.IsNotNull(signedOutTime);
        for (var i = 0; i < 3; i++)
            Assert.IsNull(await accountService.GetAccount(TestCt));
        Assert.AreEqual(signedOutTime, app.State.AccountTime, "a signed-out read changes nothing");

        await accountService.AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        var signedInTime = app.State.AccountTime;
        Assert.IsTrue(signedInTime > signedOutTime, "a sign-in moves the time on");

        Assert.IsNotNull(await accountService.GetAccount(TestCt));
        Assert.AreEqual(signedInTime, app.State.AccountTime, "a cached read changes nothing");

        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);
        var signedOutAgainTime = app.State.AccountTime;
        Assert.IsTrue(signedOutAgainTime > signedInTime, "a sign-out moves the time on");

        Assert.IsNull(await accountService.GetAccount(TestCt));
        Assert.AreEqual(signedOutAgainTime, app.State.AccountTime, "a signed-out read changes nothing");
    }

    // Nothing tells a device that its account was deleted on the page of its sign-in, so it asks as the person comes back
    // from there: a UI went on showing somebody who is gone. A person who was never shown the page costs no question.
    [TestMethod]
    public async Task Moves_as_the_person_comes_back_from_deleting_the_account()
    {
        var accountProvider = new TestAccountProvider {
            Account = new Account { UserId = Guid.Empty.ToString(), Email = "buyer@example.com" },
            DeletionUrl = new Uri("https://shop.example/signin/account/delete")
        };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [TestAppHelper.CreateOfflineToken().ToAccessKey()];
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var accountService = app.AppServices.AccountService
                             ?? throw new InvalidOperationException("The test app has no account service.");

        await accountService.AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        var callsBefore = accountProvider.GetAccountCalls;
        AppUiContext.NotifyResumed();
        Assert.AreEqual(callsBefore, accountProvider.GetAccountCalls);

        // looked at the page, and came back with the account as it was
        Assert.AreEqual(accountProvider.DeletionUrl, await app.Api.Account.GetDeletionUrl(TestCt));
        AppUiContext.NotifyResumed();
        await AssertEqualsWait(callsBefore + 1, () => accountProvider.GetAccountCalls);
        Assert.IsNotNull(await accountService.GetHeldAccount(TestCt));

        // went there again and deleted it: the portal knows the session no more
        var time = app.State.AccountTime;
        accountProvider.GetAccountException = new UnauthorizedAccessException();
        accountProvider.TestAuthenticationProvider.InvalidateAccessToken(accountProvider.TestAuthenticationProvider.AccessToken);
        AppUiContext.NotifyResumed();
        await AssertEqualsWait(true, () => app.State.AccountTime > time);
        Assert.IsNull(await app.Api.Account.Get(TestCt));

        // it is gone, so there is nothing left to ask
        var callsAfter = accountProvider.GetAccountCalls;
        AppUiContext.NotifyResumed();
        Assert.AreEqual(callsAfter, accountProvider.GetAccountCalls);
    }

    // Android ends an app while its person is on the sign-in's page in the browser, and starts it anew for the answer, with
    // nobody waiting: the person was signed out still. The app is in front again as the page closes
    [TestMethod]
    public async Task Moves_as_a_page_has_answered_with_nobody_waiting()
    {
        var accountProvider = new TestAccountProvider {
            Account = new Account { UserId = Guid.Empty.ToString(), Email = "buyer@example.com" }
        };

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [TestAppHelper.CreateOfflineToken().ToAccessKey()];
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        // whoever comes back without having signed in there changes nothing
        var time = app.State.AccountTime;
        AppUiContext.NotifyResumed();
        await AssertEqualsWait(true, () => accountProvider.TestAuthenticationProvider.GetSessionCalls > 0);
        Assert.IsNull(await app.Api.Account.Get(TestCt));
        Assert.AreEqual(time, app.State.AccountTime);

        accountProvider.TestAuthenticationProvider.InterruptedUserId = Guid.Empty.ToString();
        AppUiContext.NotifyResumed();
        await AssertEqualsWait(true, () => app.State.AccountTime > time);
        Assert.AreEqual("buyer@example.com", (await app.Api.Account.Get(TestCt))?.Email);
    }

    [TestMethod]
    public async Task Null_in_a_build_with_no_accounts()
    {
        await using var app = TestAppHelper.CreateClientApp();
        Assert.IsNull(app.State.AccountTime);
    }
}
