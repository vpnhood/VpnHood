using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Server;
using VpnHood.Net.Toolkit.Utils;
using ApiSignInOptions = VpnHood.AppLogic.Api.Accounts.SignInOptions;

namespace VpnHood.AppLogic.Test.Tests;

// A signed-in device reads its account from its own file, so nothing asked its provider for the session at a start, and
// one with no restore credential, signed in before it could hold one, never got it. The first connection asks, as the
// portal may be out of reach before it.
[TestClass]
[DoNotParallelize] // the app's window is the process's one
public class RestoreCredentialTest : TestAppBase
{
    private static Account CreateFreeAccount() => new() {
        UserId = Guid.Empty.ToString(),
        Email = "buyer@example.com",
        Subscription = null,
        AccessCodeInfo = null
    };

    // an app on a running server, with the account provider the test reads
    private async Task<VpnHoodApp> CreateApp(VpnHoodServer server, TestAccountProvider accountProvider)
    {
        var token = await TestHelper.CreateAccessToken(server);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [token.ToAccessKey()];
        return TestAppHelper.CreateClientApp(appOptions);
    }

    private async Task SignIn(VpnHoodApp app)
    {
        await app.Api.Account.SignIn(new ApiSignInOptions { ProviderId = AuthProviders.Google }, TestCt);
    }

    [TestMethod]
    public async Task A_connection_asks_for_the_session_of_someone_signed_in()
    {
        await using var server = await TestHelper.CreateServer();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = await CreateApp(server, accountProvider);
        await SignIn(app);

        // the account is held here and nothing in it expires: reading it asks the provider nothing
        var calls = accountProvider.TestAuthenticationProvider.GetSessionCalls;
        Assert.IsNotNull(await app.Api.Account.Get(TestCt));
        Assert.AreEqual(calls, accountProvider.TestAuthenticationProvider.GetSessionCalls);

        await app.Connect(app.VpnProfileService.List().First().VpnProfileId, TestCt);
        await VhTestUtil.AssertEqualsWait(true,
            () => accountProvider.TestAuthenticationProvider.GetSessionCalls > calls, "The connection did not ask.",
            cancellationToken: TestCt);
    }

    [TestMethod]
    public async Task A_connection_without_a_window_asks_once_the_window_comes()
    {
        await using var server = await TestHelper.CreateServer();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = await CreateApp(server, accountProvider);
        await SignIn(app);

        // as the tile or always-on connects: a platform's credentials need a window, so nothing is asked yet
        var window = AppUiContext.Context;
        AppUiContext.Context = null;
        var calls = accountProvider.TestAuthenticationProvider.GetSessionCalls;
        await app.Connect(app.VpnProfileService.List().First().VpnProfileId, TestCt);
        Assert.AreEqual(calls, accountProvider.TestAuthenticationProvider.GetSessionCalls);

        AppUiContext.Context = window;
        await VhTestUtil.AssertEqualsWait(true,
            () => accountProvider.TestAuthenticationProvider.GetSessionCalls > calls, "The window did not ask.",
            cancellationToken: TestCt);
    }

    // A new device on a network that blocks the portal got no answer before its connection, and stayed signed out: the
    // connection has one more try, and the account it signs in to is read at once, as it brings its premium
    [TestMethod]
    public async Task A_connection_restores_the_sign_in_and_reads_its_account()
    {
        await using var server = await TestHelper.CreateServer();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        accountProvider.TestAuthenticationProvider.UserIdAfterNetworkChange = Guid.Empty.ToString();
        await using var app = await CreateApp(server, accountProvider);
        Assert.IsNull(await app.Api.Account.Get(TestCt));

        // what tells a page to read the account again
        var accountTime = app.State.AccountTime;
        await app.Connect(app.VpnProfileService.List().First().VpnProfileId, TestCt);
        await VhTestUtil.AssertEqualsWait(true, () => app.State.AccountTime > accountTime,
            "The restored account was not read.", cancellationToken: TestCt);
        Assert.AreEqual("buyer@example.com", (await app.Api.Account.Get(TestCt))?.Email);
    }
}
