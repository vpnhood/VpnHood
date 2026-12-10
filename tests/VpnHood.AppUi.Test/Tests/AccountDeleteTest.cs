using VpnHood.AppLogic.Api;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Test.Pages;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// The classic UI's account delete, whose follow-up shows the account gone and the home page
[TestClass]
public class AccountDeleteTest : UiTestBase
{
    // The follow-up took the caller's token: a caller that gave up just after the delete left the page on an account
    // that was gone, as the follow-up's read ended at the cancel
    [TestMethod]
    public Task An_account_delete_goes_home_after_its_caller_gave_up()
    {
        return RunUi(async () => {
            var app = CreateApp();
            using var callerCts = new CancellationTokenSource();
            var api = new VpnHoodApi(TokenHonouringAppApi.Create(app.Api.App), app.Api.VpnProfiles,
                DeleteCancelingAccountApi.Create(app.Api.Account, callerCts), app.Api.Billing, app.Api.Intents,
                app.Api.ProxyEndPoints, app.Api.Starlink);
            var host = await StartUi(api);
            host.Navigate(new TestPage());

            await host.ViewModel.DeleteAccount(callerCts.Token);
            Settle();
            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }
}
