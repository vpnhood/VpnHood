using Avalonia.Controls;
using Avalonia.Interactivity;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Pages;
using VpnHood.AppUi.Test.Providers;
using ApiSignInOptions = VpnHood.AppLogic.Api.Accounts.SignInOptions;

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

    // An account whose sign-in is a page of its own is deleted there, where the page says what goes and asks. The app opens
    // it, and says itself only what that page can't know: that a subscription at an app store goes on
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task An_account_with_a_sign_in_page_is_deleted_there(bool hasSubscription)
    {
        return RunUi(async () => {
            var shell = new LinkRecordingShell();
            AvaloniaUiHosting.Shell = shell;
            try {
                var accountProvider = new TestAccountProvider {
                    Account = new Account {
                        UserId = Guid.Empty.ToString(),
                        Subscription = hasSubscription ? new Subscription { StoreId = "googleplay" } : null
                    },
                    DeletionUrl = new Uri("https://shop.example/signin/account/delete")
                };

                var app = CreateApp(x => x.AccountProvider = accountProvider);
                ImportProfile(app);
                var host = await StartUi();
                await app.Api.Account.SignIn(new ApiSignInOptions { ProviderId = AuthProviders.Google }, TestCt);
                await VhApp.LoadAccount(false, TestCt);
                var page = new AccountView(host);
                host.Navigate(page);
                Click(page, "DeleteButton");
                if (hasSubscription) {
                    await SettleUntil(() => host.DialogContent.Content is ConfirmDialog, "Nothing is said of the subscription.");
                    Assert.IsEmpty(shell.OpenedLinks);
                    Click(Assert.IsInstanceOfType<ConfirmDialog>(host.DialogContent.Content), "YesButton");
                }

                await SettleUntil(() => shell.OpenedLinks.Count > 0, "The page does not open.");
                Assert.AreEqual(accountProvider.DeletionUrl, shell.OpenedLinks.Single());
                Assert.AreEqual(0, accountProvider.DeleteAccountCalls);

                // the person deletes it there, and comes back: the app shows nobody any more
                Assert.AreSame(page, host.CurrentPage);
                accountProvider.TestAuthenticationProvider.InvalidateAccessToken(accountProvider.TestAuthenticationProvider.AccessToken);
                AppUiContext.NotifyResumed();
                await SettleUntil(() => host.CurrentPage is HomeView, "The page of an account that is gone stays.");
                Assert.IsNull(VhApp.Account);
            }
            finally {
                AvaloniaUiHosting.Shell = null;
            }
        });
    }

    // A session that ended elsewhere, as by a new password, is found out as the page opens: the page stayed, and offered to
    // remove the code that had gone with the account
    [TestMethod]
    public Task An_account_whose_session_has_ended_leaves_its_page()
    {
        return RunUi(async () => {
            var accountProvider = new TestAccountProvider { Account = new Account { UserId = Guid.Empty.ToString() } };
            var app = CreateApp(x => x.AccountProvider = accountProvider);
            ImportProfile(app);
            var host = await StartUi();
            await app.Api.Account.SignIn(new ApiSignInOptions { ProviderId = AuthProviders.Google }, TestCt);
            await VhApp.LoadAccount(false, TestCt);
            Assert.IsNotNull(VhApp.Account);

            accountProvider.TestAuthenticationProvider.InvalidateAccessToken(accountProvider.TestAuthenticationProvider.AccessToken);
            host.Navigate(new AccountView(host));
            await SettleUntil(() => host.CurrentPage is HomeView, "The page of an account that is gone stays.");
            Assert.IsNull(VhApp.Account);
        });
    }

    private static void Click(Control page, string buttonName)
    {
        var button = page.FindControl<Button>(buttonName) ?? throw new InvalidOperationException($"There is no {buttonName}.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
