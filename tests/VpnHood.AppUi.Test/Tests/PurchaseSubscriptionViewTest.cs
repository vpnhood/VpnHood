using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;
using VpnHood.Core.Common.Tokens;
using ApiSignInOptions = VpnHood.AppLogic.Api.Accounts.SignInOptions;

namespace VpnHood.AppUi.Test.Tests;

// The purchase page shows one catalog, its newest, priced for the account it shows: a web plan's prices and checkout
// follow the signed-in person's currency.
[TestClass]
public class PurchaseSubscriptionViewTest : UiTestBase
{
    // A catalog asked for one person and answered once another had signed in was shown to the other, with the first
    // person's prices
    [TestMethod]
    public Task A_catalog_priced_for_the_previous_account_is_never_shown()
    {
        return RunUi(async () => {
            var accountProvider = new TestAccountProvider();
            var app = CreateApp(x => x.AccountProvider = accountProvider);
            var vpnProfileId = ImportProfile(app);
            await SignIn(app, accountProvider, "user-a");
            var vpnProfiles = HeldPurchaseOptionsApi.Create(app.Api.VpnProfiles);
            var host = await StartUi(CreateApi(app, vpnProfiles));
            await VhApp.LoadAccount(false, TestCt);

            // the page's catalog, priced for A, is answered late
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vpnProfiles.HoldNextAnswer = hold.Task;
            var page = new PurchaseSubscriptionView(host, vpnProfileId);
            host.Navigate(page);
            await vpnProfiles.AnswerHeld.Task.WaitAsync(TestCt);

            // B signs in meanwhile, whom the store prices in euros, and the page hears of it: A's late catalog fails
            // the load, a rare race, and the person dismisses the error
            accountProvider.TestBillingProvider.PlanCurrencySymbol = "€";
            accountProvider.TestBillingProvider.PlanCurrencyCode = "EUR";
            await SignIn(app, accountProvider, "user-b");
            await VhApp.LoadAccount(false, TestCt);
            hold.SetResult();
            await WaitUntil(() => host.DialogContent.Content is ErrorDialog);
            host.GoBack();
            await WaitUntil(() => !IsVisible(page, "LoadingPanel"));
            Assert.IsFalse(HasVisiblePrice(page, "$"), "A's prices are shown to B.");

            // the store-unavailable card's Retry loads B's
            ClickButton(page, "RetryButton");
            await WaitUntil(() => HasVisiblePrice(page, "€"));
        });
    }

    // A reprice before a web checkout that failed put the plans back as they were: another person's, with their
    // checkout; once it no longer did, it left a blank page, its Retry hidden with the plans
    [TestMethod]
    public Task A_failed_reprice_never_puts_back_another_persons_plans()
    {
        return RunUi(async () => {
            var accountProvider = new TestAccountProvider {
                TestBillingProvider = { PlanCheckoutUrl = new Uri("https://portal.example/checkout?plan=test_plan_1m") }
            };

            var app = CreateApp(x => x.AccountProvider = accountProvider);
            var vpnProfileId = ImportProfile(app);
            await SignIn(app, accountProvider, "user-a");
            var vpnProfiles = HeldPurchaseOptionsApi.Create(app.Api.VpnProfiles);
            var host = await StartUi(CreateApi(app, vpnProfiles));
            await VhApp.LoadAccount(false, TestCt);
            var page = new PurchaseSubscriptionView(host, vpnProfileId);
            host.Navigate(page);
            await WaitUntil(() => HasVisiblePrice(page, "$"));

            // B signs in, whom the store prices in euros, and the next reprice fails: the checkout's, or the one the
            // page makes as it hears of B, whichever comes first
            accountProvider.TestBillingProvider.PlanCurrencySymbol = "€";
            accountProvider.TestBillingProvider.PlanCurrencyCode = "EUR";
            vpnProfiles.FailingAnswers = 1;
            await SignIn(app, accountProvider, "user-b");
            await VhApp.LoadAccount(false, TestCt);
            ClickButton(page, "PurchaseButton");
            await WaitUntil(() => host.DialogContent.Content is ErrorDialog);
            host.GoBack();
            await WaitUntil(() => !IsVisible(page, "LoadingPanel"));

            Assert.AreEqual(2, vpnProfiles.CallCount);
            Assert.IsFalse(HasVisiblePrice(page, "$"), "A's plans are back, with A's checkout.");

            // the store-unavailable card's Retry, which loads B's
            var retryButton = FindButton(page, "RetryButton");
            Assert.IsTrue(retryButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, "There is no Retry.");
            ClickButton(page, "RetryButton");
            await WaitUntil(() => HasVisiblePrice(page, "€"));
        });
    }

    // A catalog priced for one person stayed on the page once another signed in on another UI: the next person was
    // shown the first person's web prices until a tap
    [TestMethod]
    public Task Web_prices_follow_the_account_the_page_shows()
    {
        return RunUi(async () => {
            var shell = new LinkRecordingShell();
            AvaloniaUiHosting.Shell = shell;
            try {
                var accountProvider = new TestAccountProvider {
                    TestBillingProvider = { PlanCheckoutUrl = new Uri("https://portal.example/checkout?user=a") }
                };

                var app = CreateApp(x => x.AccountProvider = accountProvider);
                var vpnProfileId = ImportProfile(app);
                await SignIn(app, accountProvider, "user-a");
                var vpnProfiles = HeldPurchaseOptionsApi.Create(app.Api.VpnProfiles);
                var host = await StartUi(CreateApi(app, vpnProfiles));
                await VhApp.LoadAccount(false, TestCt);
                var page = new PurchaseSubscriptionView(host, vpnProfileId);
                host.Navigate(page);
                await WaitUntil(() => HasVisiblePrice(page, "$"));

                // B signs in elsewhere, whom the portal prices in euros, with a checkout of B's; the page hears of it
                // with the app's state, and B's catalog answers late
                accountProvider.TestBillingProvider.PlanCurrencySymbol = "€";
                accountProvider.TestBillingProvider.PlanCurrencyCode = "EUR";
                accountProvider.TestBillingProvider.PlanCheckoutUrl = new Uri("https://portal.example/checkout?user=b");
                var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vpnProfiles.HoldNextAnswer = hold.Task;
                await SignIn(app, accountProvider, "user-b");
                await VhApp.ReloadState(TestCt);

                // A's prices go at once, before B's come
                await vpnProfiles.AnswerHeld.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
                Settle();
                Assert.IsFalse(HasVisiblePrice(page, "$"), "A's prices stay on screen for B.");
                hold.SetResult();
                await WaitUntil(() => HasVisiblePrice(page, "€"));

                // and B's checkout opens
                ClickButton(page, "PurchaseButton");
                await WaitUntil(() => shell.OpenedLinks.Count > 0);
                Assert.AreEqual("https://portal.example/checkout?user=b", shell.OpenedLinks.Single().AbsoluteUri);
            }
            finally {
                AvaloniaUiHosting.Shell = null;
            }
        });
    }

    // A page covered by another went on following the account, loading behind the page shown: the state's event is
    // static, and kept a page dropped without its Dispose alive and loading
    [TestMethod]
    public Task A_covered_page_follows_the_account_only_once_shown_again()
    {
        return RunUi(async () => {
            var accountProvider = new TestAccountProvider {
                TestBillingProvider = { PlanCheckoutUrl = new Uri("https://portal.example/checkout?user=a") }
            };

            var app = CreateApp(x => x.AccountProvider = accountProvider);
            var vpnProfileId = ImportProfile(app);
            await SignIn(app, accountProvider, "user-a");
            var vpnProfiles = HeldPurchaseOptionsApi.Create(app.Api.VpnProfiles);
            var host = await StartUi(CreateApi(app, vpnProfiles));
            await VhApp.LoadAccount(false, TestCt);
            var page = new PurchaseSubscriptionView(host, vpnProfileId);
            host.Navigate(page);
            await WaitUntil(() => HasVisiblePrice(page, "$"));

            // another page covers it, once the transition has taken it off the screen, and B signs in, whom the portal
            // prices in euros
            host.Navigate(new CreditsView(host));
            await WaitUntil(() => TopLevel.GetTopLevel(page) == null);
            accountProvider.TestBillingProvider.PlanCurrencySymbol = "€";
            accountProvider.TestBillingProvider.PlanCurrencyCode = "EUR";
            await SignIn(app, accountProvider, "user-b");
            await VhApp.ReloadState(TestCt);
            Settle();
            Assert.AreEqual(1, vpnProfiles.CallCount, "A covered page loaded the catalog.");

            // shown again, it looks at the account, and A's prices go for B's
            host.GoBack();
            await WaitUntil(() => HasVisiblePrice(page, "€"));
            Assert.AreEqual(2, vpnProfiles.CallCount);
        });
    }

    // A refusal of an account already premium took the page away, and the page's token with it, so the message that
    // said why never opened
    [TestMethod]
    public Task An_already_premium_refusal_shows_its_message_on_the_account_page()
    {
        return RunUi(async () => {
            var accountProvider = new TestAccountProvider();
            var app = CreateApp(x => x.AccountProvider = accountProvider);
            var vpnProfileId = ImportProfile(app);
            await SignIn(app, accountProvider, "user-a");
            var host = await StartUi();
            await VhApp.LoadAccount(false, TestCt);
            var page = new PurchaseSubscriptionView(host, vpnProfileId);
            host.Navigate(page);
            await WaitUntil(() => HasVisiblePrice(page, "$"));

            // the account is served since the page read it, by a code given elsewhere
            accountProvider.Account = new Account {
                UserId = "user-a",
                AccessCodeInfo = new AccessCodeInfo { AccessCode = TestAppHelper.BuildAccessCode() }
            };

            ClickButton(page, "PurchaseButton");
            await WaitUntil(() => host.DialogContent.Content is ErrorDialog);
            Assert.IsInstanceOfType<AccountView>(host.CurrentPage);
        });
    }

    private static VpnHoodApi CreateApi(VpnHoodApp app, HeldPurchaseOptionsApi vpnProfiles)
    {
        return new VpnHoodApi(app.Api.App, vpnProfiles.Api, app.Api.Account, app.Api.Billing, app.Api.Intents,
            app.Api.ProxyEndPoints, app.Api.Starlink);
    }

    // the person signs in on the app, as on any of its UIs, with an account of their own
    private async Task SignIn(VpnHoodApp app, TestAccountProvider accountProvider, string userId)
    {
        accountProvider.TestAuthenticationProvider.NextUserId = userId;
        accountProvider.TestAuthenticationProvider.AccessToken = $"token-{userId}";
        accountProvider.Account = new Account { UserId = userId };
        await app.Api.Account.SignIn(new ApiSignInOptions { ProviderId = AuthProviders.Google }, TestCt);
    }

    private static Guid ImportProfile(VpnHoodApp app)
    {
        var randomId = Guid.NewGuid();
        var token = new Token {
            Name = "Test Server",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            ServerToken = new ServerToken {
                HostEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
                CertificateHash = randomId.ToByteArray(),
                HostName = randomId.ToString(),
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow,
                IsValidHostName = false
            }
        };

        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
        app.SettingsService.Save();
        return vpnProfile.VpnProfileId;
    }

    // the page's work on the UI thread, done, until the condition holds
    private async Task WaitUntil(Func<bool> condition)
    {
        using var timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        timeoutCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(10));
        while (true) {
            Settle();
            if (condition())
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(20), timeoutCancellationTokenSource.Token);
        }
    }

    private static Button FindButton(Control page, string name)
    {
        return page.FindControl<Button>(name) ?? throw new InvalidOperationException($"The page has no {name}.");
    }

    private static void ClickButton(Control page, string name)
    {
        FindButton(page, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static bool IsVisible(Control page, string name)
    {
        return page.FindControl<Control>(name)?.IsVisible == true;
    }

    private static bool HasVisiblePrice(Visual page, string currencySymbol)
    {
        return page.GetVisualDescendants()
            .OfType<TextBlock>()
            .Any(x => x.IsEffectivelyVisible && x.Text?.Contains(currencySymbol) == true);
    }
}
