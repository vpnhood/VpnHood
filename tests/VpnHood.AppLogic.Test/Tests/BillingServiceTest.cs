using System.Net;
using System.Net.Http.Headers;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.HttpClients;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.UiContexts;
using ApiSessionErrorCode = VpnHood.AppLogic.Api.Sessions.SessionErrorCode;
using ApiSignInOptions = VpnHood.AppLogic.Api.Accounts.SignInOptions;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class BillingServiceTest : TestAppBase
{
    private static Token CreateToken()
    {
        var randomId = Guid.NewGuid();
        var token = new Token {
            Name = "Default Test Server",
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

        return token;
    }

    private VpnHoodApp CreateAppWithAccount(TestAccountProvider accountProvider)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [CreateToken().ToAccessKey()];
        return TestAppHelper.CreateClientApp(appOptions);
    }

    private static BillingService GetBillingService(VpnHoodApp app)
    {
        return app.AppServices.AccountService?.BillingService
               ?? throw new InvalidOperationException("BillingService is not available in the test app.");
    }

    private static AccountService GetAccountService(VpnHoodApp app)
    {
        return app.AppServices.AccountService
               ?? throw new InvalidOperationException("AccountService is not available in the test app.");
    }

    /// <summary>The account the backend serves once the store payment has been turned into an entitlement.</summary>
    private Account CreateSubscribedAccount(DateTime expirationTime, bool isAutoRenew)
    {
        return new Account {
            UserId = Guid.Empty.ToString(),
            Email = "buyer@example.com",
            // the snapshot arrives with the code the subscription delivers, in the same answer
            AccessCodeInfo = new AccessCodeInfo { AccessCode = TestAppHelper.BuildAccessCode() },
            Subscription = new Subscription {
                StoreId = "googleplay",
                CreatedTime = DateTime.UtcNow.AddDays(-2),
                ExpirationTime = expirationTime,
                PriceAmount = 9,
                PriceCurrency = "USD",
                BillingPeriod = "P1M",
                IsAutoRenew = isAutoRenew
            }
        };
    }

    private Task SignIn(AccountService accountService)
    {
        return accountService.AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
    }

    // A buyer signed in at the provider: the service's own sign-in starts a store restore it does not wait for, which a
    // purchase's state would then see
    private Task SignInAtProvider(TestAccountProvider accountProvider)
    {
        return accountProvider.TestAuthenticationProvider.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
    }

    // The plans the billing API gave named no account they were priced for, outside the purchase page's check that
    // shows only plans priced for the account it shows: each names it, nobody for anonymous pricing, in process and
    // over HTTP, from the one read of the session the pricing makes
    [TestMethod]
    [DoNotParallelize] // the web host follows the process-wide AppUiContext
    public async Task Direct_subscription_plans_identify_the_account_that_requested_the_prices()
    {
        var accountProvider = new TestAccountProvider();
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false);
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [CreateToken().ToAccessKey()];
        appOptions.WebHostFactory = new VpnHoodAppWebHostFactory();
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip("web-root-test");
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        using var http = await CreateLocalHttpClient(app);
        var httpBilling = VpnHoodApiHttpFactory.Create(http).Billing;

        // anonymous pricing names nobody
        foreach (var billing in new[] { app.Api.Billing, httpBilling }) {
            var plans = await billing.GetSubscriptionPlans(TestCt);
            Assert.IsNotEmpty(plans);
            Assert.IsTrue(plans.All(x => x.UserId == null), "Anonymous prices named an account.");
        }

        // a signed-in account's prices name it
        accountProvider.TestAuthenticationProvider.NextUserId = "user-a";
        await SignInAtProvider(accountProvider);
        foreach (var billing in new[] { app.Api.Billing, httpBilling }) {
            var plans = await billing.GetSubscriptionPlans(TestCt);
            Assert.IsNotEmpty(plans);
            Assert.IsTrue(plans.All(x => x.UserId == "user-a"), "The prices did not name their account.");
        }
    }

    // the local web host's address with the token it carries, as the web view calls the API
    private async Task<HttpClient> CreateLocalHttpClient(VpnHoodApp app)
    {
        var localHost = app.LocalWebHost ?? throw new InvalidOperationException("The app has no local web host.");
        var localUrl = await localHost.EnsureStarted(TestCt);
        var http = new HttpClient { BaseAddress = new Uri(localUrl.GetLeftPart(UriPartial.Authority) + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            LocalApiToken.Read(localUrl) ?? throw new InvalidOperationException("The local address carries no token."));

        return http;
    }

    [TestMethod]
    public async Task GetSubscriptionPlans_prices_exactly_what_the_account_provider_sells()
    {
        var accountProvider = new TestAccountProvider {
            ProductIds = ["premium_1m", "premium_1y"]
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);

        // the seam: the account backend answers WHICH products, the store only prices them
        await billingService.GetSubscriptionPlans(TestCt);

        CollectionAssert.AreEqual(new[] { "premium_1m", "premium_1y" },
            accountProvider.TestBillingProvider.LastRequestedProductIds?.ToArray());
    }

    [TestMethod]
    public async Task Purchase_uses_processor_attribution_and_completes_order()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        var purchaseParams = new PurchaseParams { PlanToken = "test_plan_1m" };

        await billingService.Purchase(AppUiContext.RequiredContext, purchaseParams, TestCt);

        // the store is told whose account pays, and the order processor is the only one who says so
        var lastAttribution = accountProvider.TestBillingProvider.LastAttribution
                              ?? throw new InvalidOperationException("Billing provider did not receive an attribution.");
        Assert.AreSame(accountProvider.TestOrderProcessor.LastAttribution, lastAttribution);
        Assert.AreEqual(accountProvider.TestAuthenticationProvider.UserId, lastAttribution.UserId);

        // the store's proof is what reaches the backend — and it never travels back to the caller
        Assert.HasCount(1, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual("test_purchase_data", accountProvider.TestOrderProcessor.CompletedOrders[0].Value);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);

        // and once the backend has it, the store is told it is delivered
        Assert.HasCount(1, accountProvider.TestBillingProvider.FinishedPurchases);
        Assert.AreSame(accountProvider.TestOrderProcessor.CompletedOrders[0],
            accountProvider.TestBillingProvider.FinishedPurchases[0]);
    }

    [TestMethod]
    public async Task Purchase_stays_open_at_the_store_when_the_backend_does_not_redeem_it()
    {
        var accountProvider = new TestAccountProvider {
            TestOrderProcessor = { OnCompleteOrder = _ => throw new HttpRequestException("The portal is down.") }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            billingService.Purchase(AppUiContext.RequiredContext,
                new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt));

        // StoreKit keeps an unfinished purchase, so Restore can still present it to the backend
        Assert.IsEmpty(accountProvider.TestBillingProvider.FinishedPurchases,
            "a purchase the backend has not redeemed must not be closed at the store");
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    [TestMethod]
    public async Task Purchase_succeeds_when_the_store_cannot_be_told_it_is_delivered()
    {
        var accountProvider = new TestAccountProvider {
            TestBillingProvider = { FinishException = new InvalidOperationException("StoreKit call failed.") }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        // the money has moved and the account has the purchase: the person sees no error for it
        await billingService.Purchase(AppUiContext.RequiredContext,
            new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt);

        Assert.HasCount(1, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    [TestMethod]
    public async Task Purchase_is_not_redeemed_when_the_account_changed_while_the_store_answered()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        var billingService = GetBillingService(app);

        // Signed in at the provider: the service's own sign-in starts a store restore it does not wait for, which on a
        // loaded machine took the store after the purchase, and the state read below was that restore's (Started)
        await SignInAtProvider(accountProvider);

        // the store's sheet outlives the session that opened it: someone signs out mid-purchase.
        // Whoever is signed in when the store finally answers is not who bought, so the proof must
        // NOT be redeemed here — it stays valid, and Restore presents it again under the right one.
        accountProvider.TestBillingProvider.WhileStoreIsAnswering = () =>
            accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            billingService.Purchase(AppUiContext.RequiredContext,
                new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt));

        Assert.IsEmpty(accountProvider.TestOrderProcessor.CompletedOrders,
            "paid access must never land in a stranger's account");
        Assert.IsEmpty(accountProvider.TestBillingProvider.FinishedPurchases,
            "an unredeemed purchase stays open at the store");
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    // A purchase that waited for the store behind a silent restore was prepared for whoever was signed in once the
    // store came free: one person's tap opened the store's sheet for the next person's account
    [TestMethod]
    public async Task A_purchase_waiting_for_the_store_never_opens_for_the_next_person()
    {
        var accountProvider = new TestAccountProvider();
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignInAtProvider(accountProvider);

        // a silent restore keeps the store, and A asks for a purchase behind it
        var restoreGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accountProvider.TestBillingProvider.RestoreGate = restoreGate;
        var restore = billingService.RestorePurchase(AppUiContext.RequiredContext, TestCt);
        await accountProvider.TestBillingProvider.RestoreHeld.Task.WaitAsync(TestCt);
        var purchase = billingService.Purchase(AppUiContext.RequiredContext,
            new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt);

        // B signs in before the store comes free
        authenticationProvider.NextUserId = "user-b";
        await SignInAtProvider(accountProvider);
        restoreGate.SetResult();
        await restore;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => purchase);
        Assert.AreEqual(0, accountProvider.TestBillingProvider.PurchaseCount, "The store's sheet opened for B.");
    }

    // No subscription is nothing for a store to manage: a stale page that still asked for a free account was handed to
    // the store, which the contract says is only ever asked for a subscription it billed
    [TestMethod]
    public async Task OpenSubscriptionManagement_is_refused_for_an_account_with_no_subscription()
    {
        var accountProvider = new TestAccountProvider {
            Account = new Account { UserId = Guid.Empty.ToString() }
        };

        await using var app = CreateAppWithAccount(accountProvider);
        await GetAccountService(app).AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            GetBillingService(app).OpenSubscriptionManagement(AppUiContext.RequiredContext, TestCt));

        Assert.IsFalse(accountProvider.TestBillingProvider.WasSubscriptionManagementOpened);
    }

    // The caller's cancel is no store error: it came back as a store that could not sell, with its retry card
    [TestMethod]
    public async Task GetStoreInfo_passes_the_callers_cancel_through()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            billingService.GetStoreInfo(cancellationTokenSource.Token));
    }

    // A store that prices for the person signed in, as the web store does in their currency, had its plans taken for
    // whoever was signed in once they came: the catalog says whose prices it holds, the person's signed in as it is asked
    [TestMethod]
    public async Task A_catalog_says_whose_prices_it_holds()
    {
        var accountProvider = new TestAccountProvider();
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);
        var storeInfo = await billingService.GetStoreInfo(TestCt);
        Assert.AreEqual(authenticationProvider.UserId, storeInfo.UserId);

        // another person signs in, and the next catalog is theirs, asked once
        authenticationProvider.NextUserId = "user-b";
        await SignInAtProvider(accountProvider);
        storeInfo = await billingService.GetStoreInfo(TestCt);
        Assert.AreEqual("user-b", storeInfo.UserId);
        Assert.AreEqual(2, accountProvider.TestBillingProvider.PricingCount);
    }

    // A backend that cannot be asked is no answer to whether the account is served: the free account held here went on
    // to the store, though it may have been served since on another device, and its person paid twice
    [TestMethod]
    public async Task Purchase_stops_before_the_store_when_the_backend_cannot_be_asked()
    {
        var accountProvider = new TestAccountProvider {
            Account = new Account { UserId = Guid.Empty.ToString() }
        };

        await using var app = CreateAppWithAccount(accountProvider);
        await SignIn(GetAccountService(app));
        accountProvider.GetAccountException = new HttpRequestException("Test: the backend cannot be reached.");

        await Assert.ThrowsAsync<HttpRequestException>(() => GetBillingService(app).Purchase(
            AppUiContext.RequiredContext, new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt));

        Assert.IsNull(accountProvider.TestBillingProvider.LastPurchaseParams, "the store must never be asked");
    }

    // The money has moved once the store answers: a caller that gives up then no longer cuts the redemption short,
    // which left the person charged and not served until a Restore
    [TestMethod]
    public async Task A_purchase_the_store_completed_is_redeemed_though_the_caller_gave_up()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        accountProvider.TestBillingProvider.WhileStoreIsAnswering = () => {
            cancellationTokenSource.Cancel();
            return Task.CompletedTask;
        };

        await billingService.Purchase(AppUiContext.RequiredContext, new PurchaseParams { PlanToken = "test_plan_1m" },
            cancellationTokenSource.Token);

        Assert.HasCount(1, accountProvider.TestOrderProcessor.CompletedOrders);
    }

    [TestMethod]
    public async Task OpenSubscriptionManagement_is_refused_when_the_store_cannot_show_it()
    {
        // The UI withholds the control in this state, but withholding is not enforcement: a stale
        // page or a fork's own UI can still ask, and the answer must be a refusal with a reason —
        // not a call into a store that opens nothing and reports success.
        var accountProvider = new TestAccountProvider {
            TestBillingProvider = { IsSubscriptionManagementSupported = false }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            billingService.OpenSubscriptionManagement(AppUiContext.RequiredContext, TestCt));

        Assert.IsFalse(accountProvider.TestBillingProvider.WasSubscriptionManagementOpened,
            "the store must never be asked once the app has said it cannot show it");
    }

    [TestMethod]
    public async Task OpenSubscriptionManagement_is_refused_for_a_subscription_another_store_billed()
    {
        // Bought in another store, as on an iPhone and now signed in on Android: this store's surface shows nothing of
        // it, so a stale page that still asks is refused before any store is
        var accountProvider = new TestAccountProvider {
            Account = new Account {
                UserId = Guid.Empty.ToString(),
                Subscription = new Subscription { StoreId = StoreIds.AppStore }
            }
        };

        await using var app = CreateAppWithAccount(accountProvider);
        await GetAccountService(app).AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        var billingService = GetBillingService(app);
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            billingService.OpenSubscriptionManagement(AppUiContext.RequiredContext, TestCt));

        Assert.IsFalse(accountProvider.TestBillingProvider.WasSubscriptionManagementOpened);
    }

    [TestMethod]
    public async Task Purchase_rejects_when_already_premium()
    {
        var accountProvider = new TestAccountProvider {
            Account = new Account { UserId = Guid.Empty.ToString(), Subscription = new Subscription { StoreId = "googleplay" } }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = app.AppServices.AccountService
                             ?? throw new InvalidOperationException("AccountService is not available in the test app.");

        // sign in so the account (with its active subscription) becomes visible
        await accountService.AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        var billingService = GetBillingService(app);
        var purchaseParams = new PurchaseParams { PlanToken = "test_plan_1m" };

        await Assert.ThrowsExactlyAsync<AlreadyExistsException>(() =>
            billingService.Purchase(AppUiContext.RequiredContext, purchaseParams, TestCt));

        Assert.HasCount(0, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    [TestMethod]
    public async Task Purchase_is_prevented_when_the_account_is_served_by_its_code()
    {
        // The website customer who signs in mid-purchase (lifecycle §8): no store subscription,
        // but the backend serves the account's chosen code — so the account is already premium.
        var accountProvider = new TestAccountProvider {
            Account = new Account {
                UserId = Guid.Empty.ToString(),
                Subscription = null,
                AccessCodeInfo = new AccessCodeInfo { AccessCode = TestAppHelper.BuildAccessCode() }
            }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        var billingService = GetBillingService(app);
        var purchaseParams = new PurchaseParams { PlanToken = "test_plan_1m" };

        await Assert.ThrowsExactlyAsync<AlreadyExistsException>(() =>
            billingService.Purchase(AppUiContext.RequiredContext, purchaseParams, TestCt));

        // The claim that matters is WHERE it stopped: before the store's payment sheet. After the
        // sheet the money has moved, and on at least one store nothing refunds it automatically.
        Assert.IsNull(accountProvider.TestBillingProvider.LastPurchaseParams,
            "the store's payment sheet must never open for a served account");
        Assert.HasCount(0, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    [TestMethod]
    public async Task Purchase_failure_resets_state_and_skips_order_completion()
    {
        var accountProvider = new TestAccountProvider {
            TestBillingProvider = {
                PurchaseException = new Exception("The store rejected the purchase.")
            }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        var purchaseParams = new PurchaseParams { PlanToken = "test_plan_1m" };
        await Assert.ThrowsExactlyAsync<Exception>(() =>
            billingService.Purchase(AppUiContext.RequiredContext, purchaseParams, TestCt));

        Assert.HasCount(0, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    [TestMethod]
    public async Task RestorePurchase_reports_nothing_when_store_owns_nothing()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        var restored = await billingService.RestorePurchase(AppUiContext.RequiredContext, TestCt);

        Assert.IsFalse(restored);
        Assert.HasCount(0, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }

    [TestMethod]
    public async Task RestorePurchase_hands_the_store_the_attribution_the_backend_prepared()
    {
        // a store that proves a purchase with a key it makes for an account, as the Microsoft Store, makes it on a
        // restore too: for the account restoring, with the backend's ticket
        var accountProvider = new TestAccountProvider {
            TestBillingProvider = { RestoreResult = new PurchaseProof { Value = "restored_purchase_data" } },
            TestOrderProcessor = { ServiceTicket = "ticket-1" }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        await billingService.RestorePurchase(AppUiContext.RequiredContext, TestCt);

        Assert.AreSame(accountProvider.TestOrderProcessor.LastAttribution,
            accountProvider.TestBillingProvider.LastRestoreAttribution);

        Assert.AreEqual("ticket-1", accountProvider.TestBillingProvider.LastRestoreAttribution?.ServiceTicket);
    }

    [TestMethod]
    public async Task RestorePurchase_completes_restored_order()
    {
        var accountProvider = new TestAccountProvider {
            TestBillingProvider = { RestoreResult = new PurchaseProof { Value = "restored_purchase_data" } }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        var restored = await billingService.RestorePurchase(AppUiContext.RequiredContext, TestCt);

        Assert.IsTrue(restored);
        Assert.HasCount(1, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual("restored_purchase_data", accountProvider.TestOrderProcessor.CompletedOrders[0].Value);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);

        // a purchase whose first redeeming failed is closed at the store when Restore redeems it
        Assert.HasCount(1, accountProvider.TestBillingProvider.FinishedPurchases);
        Assert.AreEqual("restored_purchase_data", accountProvider.TestBillingProvider.FinishedPurchases[0].Value);
    }

    [TestMethod]
    [DoNotParallelize] // clears the process-global AppUiContext; parallel tests restore it
    public async Task The_api_signs_in_restores_and_signs_out_with_no_window()
    {
        // subscribed, so the silent restore after the sign-in stays out of the count
        var accountProvider = new TestAccountProvider {
            Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(30), isAutoRenew: true),
            TestBillingProvider = { RestoreResult = new PurchaseProof { Value = "restored_purchase_data" } }
        };
        await using var app = CreateAppWithAccount(accountProvider);

        // the desktop service: its window is another process, so this one has none
        AppUiContext.Context = null;

        await app.Api.Account.SignIn(new ApiSignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        Assert.IsNotNull(await app.Api.Account.Get(TestCt));

        Assert.IsTrue(await app.Api.Billing.RestorePurchase(TestCt));
        Assert.HasCount(1, accountProvider.TestOrderProcessor.CompletedOrders);

        await app.Api.Account.SignOut(TestCt);
        Assert.IsNull(await app.Api.Account.Get(TestCt));
    }

    [TestMethod]
    public async Task Purchase_grants_premium_and_delivers_the_access_code()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        var billingService = GetBillingService(app);
        await SignInAtProvider(accountProvider);

        // the store bills, then the backend turns the verified order into the entitlement
        accountProvider.TestOrderProcessor.OnCompleteOrder = _ => {
            accountProvider.Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(30), isAutoRenew: true);
            return Task.CompletedTask;
        };

        Assert.IsFalse(await accountService.HasSubscription(useCache: false, TestCt),
            "nothing is bought yet");

        await billingService.Purchase(AppUiContext.RequiredContext,
            new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt);

        Assert.IsTrue(await accountService.HasSubscription(useCache: true, TestCt),
            "the purchase must be visible without another round trip");

        // the purchase carries its billing terms, or the UI cannot say what is charged, per what, and when
        var account = await accountService.GetAccount(TestCt);
        Assert.IsNotNull(account);
        Assert.AreEqual(9m, account.Subscription?.PriceAmount);
        Assert.AreEqual("USD", account.Subscription?.PriceCurrency);
        Assert.AreEqual("P1M", account.Subscription?.BillingPeriod);
        Assert.AreEqual(true, account.Subscription?.IsAutoRenew);

        // and the entitlement reaches the connection itself, as an account-sourced access code
        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNotNull(profile.AccessCode, "the subscription's own code is what the backend ranked first");
        Assert.IsTrue(profile.IsPremium);
    }

    [TestMethod]
    public async Task Cancelled_subscription_stays_premium_until_the_expiry_date()
    {
        // The buyer cancelled in the store: auto-renew is off, but the paid period has NOT run out. The account is the
        // backend's before the sign-in: the sign-in's store restore, which it does not wait for, then finds the
        // subscription and asks nothing, where its own account read landed among the reads counted below
        var expirationTime = DateTime.UtcNow.AddDays(12);
        var accountProvider = new TestAccountProvider {
            Account = CreateSubscribedAccount(expirationTime, isAutoRenew: false)
        };

        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        Assert.IsTrue(await accountService.HasSubscription(useCache: false, TestCt),
            "a cancelled subscription is still paid for until it expires");

        var account = await accountService.GetAccount(TestCt);
        Assert.IsNotNull(account);
        Assert.AreEqual(false, account.Subscription?.IsAutoRenew, "the UI must be able to say 'ends on', not 'renews on'");
        Assert.AreEqual(expirationTime, account.Subscription?.ExpirationTime);
        Assert.AreEqual("googleplay", account.Subscription?.StoreId);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsTrue(profile.IsPremium, "cancelling must not take away the period already bought");

        // ...and it survives an unreachable backend: the cache is trusted while its own expiry is ahead
        var callsBefore = accountProvider.GetAccountCalls;
        accountProvider.GetAccountException = new HttpRequestException("Test: the backend cannot be reached.");
        Assert.IsTrue(await accountService.HasSubscription(useCache: true, TestCt));
        Assert.AreEqual(callsBefore, accountProvider.GetAccountCalls,
            "an unexpired account must not need the network to stay premium");
    }

    [TestMethod]
    public async Task A_cancel_is_not_an_outage_that_serves_the_cached_account()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);
        accountProvider.Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(12), isAutoRenew: true);
        Assert.IsTrue(await accountService.HasSubscription(useCache: false, TestCt));

        // a portal that times out, which HttpClient reports as a cancel of its own: the cached account stands
        accountProvider.GetAccountException = new TaskCanceledException("The request timed out.");
        Assert.IsTrue(await accountService.HasSubscription(useCache: false, TestCt));

        // a caller that gives up while the portal is slow gets its cancel back
        accountProvider.GetAccountException = null;
        accountProvider.GetAccountEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var hasSubscriptionTask = accountService.HasSubscription(useCache: false, cancellationTokenSource.Token);
        await accountProvider.GetAccountHeld.Task.WaitAsync(TestCt);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => hasSubscriptionTask);
    }

    [TestMethod]
    public async Task Expired_subscription_leaves_its_code_for_the_server_to_refuse()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        accountProvider.Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(12), isAutoRenew: false);
        Assert.IsTrue(await accountService.HasSubscription(useCache: false, TestCt));

        // the paid period runs out; with auto-renew off the backend has no entitlement left to serve
        accountProvider.Account = new Account {
            UserId = Guid.Empty.ToString(),
            Email = "buyer@example.com",
            Subscription = null
        };

        Assert.IsFalse(await accountService.HasSubscription(useCache: false, TestCt),
            "an expired subscription is not premium");

        var account = await accountService.GetAccount(TestCt);
        Assert.IsNotNull(account, "the person is still signed in, they just have no subscription");
        Assert.IsNull(account.Subscription);
        Assert.IsNull(account.Subscription?.ExpirationTime);

        // The spent code STAYS. Taking it off here would drop VpnProfile.IsPremium and demote the
        // build to its own free edition — premium locations gone, promotion banner back — with nobody
        // told and nobody having chosen it (keyring plan §8). The account is still here; it simply has
        // nothing ranked, which is not the same as being gone.
        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNotNull(profile.AccessCode, "an expired subscription must not silently disarm premium");
        Assert.IsTrue(profile.IsPremium);

        // Leaving it costs nothing, because the access server is the real gate: the spent code is
        // refused at connect time, and THAT is what the person is told — the same road a refusal
        // already takes, with Restore Premium and (where the build allows codes) Change code.
        app.VpnProfileService.MarkAccessCodeRefused(profile.VpnProfileId, SessionErrorCode.AccessExpired);

        profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.AreEqual(ApiSessionErrorCode.AccessExpired,
            profile.AccessCodeRefusal?.ErrorCode,
            "the refusal is the record that premium ended; no second flag carries the same news");
    }

    [TestMethod]
    public async Task Signing_out_takes_the_account_access_code_with_it()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        accountProvider.Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(30), isAutoRenew: true);
        await accountService.Refresh(TestCt);
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode);

        // the user's own choice, and a reversible one: signing in again fetches the code back, while
        // keeping it would carry paid access into whatever account signs in next
        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        Assert.IsNull(app.CurrentVpnProfileInfo?.AccessCode);
    }

    [TestMethod]
    public async Task An_account_that_disappears_takes_its_access_code_with_it()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        accountProvider.Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(30), isAutoRenew: true);
        await accountService.Refresh(TestCt);
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode);

        // the account was deleted on ANOTHER device. A signed-in device holds only account state, so
        // premium stops here too — the entitlement still exists at the store and comes back with
        // Restore Purchase onto a new account.
        accountProvider.Account = null;
        await accountService.Refresh(TestCt);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNull(profile.AccessCode, "premium must not outlive the account that granted it");
    }

    [TestMethod]
    public async Task Deleting_the_account_takes_premium_with_it()
    {
        var accountProvider = new TestAccountProvider();
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        accountProvider.Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(30), isAutoRenew: true);
        await accountService.Refresh(TestCt);
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode);

        await accountService.DeleteAccount(AppUiContext.RequiredContext, TestCt);

        Assert.AreEqual(1, accountProvider.DeleteAccountCalls);
        Assert.IsNull(await accountService.GetAccount(TestCt));
        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNull(profile.AccessCode, "'delete my account' must not leave premium running");
    }

    [TestMethod]
    public async Task Deleting_the_account_takes_a_code_it_had_taken()
    {
        var accountProvider = new TestAccountProvider { Account = new Account { UserId = Guid.Empty.ToString() } };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // A code uploaded while signed in became the account's (keyring plan §6), so there is nothing
        // to keep back — the person still has it wherever it reached them from. Only a code the
        // account never took stays behind, and this one was taken.
        // Address the profile directly: CurrentVpnProfileInfo needs UserSettings.VpnProfileId,
        // which a freshly built test app may not have set yet, while AccountService falls back to the
        // first profile — so asking the app makes this test race its own startup.
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        app.VpnProfileService.Update(profileId,
            new VpnProfileUpdateParams { AccessCode = new Patch<string?>(TestAppHelper.BuildAccessCode()) });
        await accountService.Refresh(TestCt);
        Assert.IsNotNull(app.VpnProfileService.Get(profileId).AccessCode);
        Assert.IsTrue(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);

        await accountService.DeleteAccount(AppUiContext.RequiredContext, TestCt);

        Assert.IsNull(app.VpnProfileService.Get(profileId).AccessCode,
            "the account is gone, and a code it had taken goes with it");
    }

    [TestMethod]
    public async Task Purchase_is_refused_while_a_cancelled_subscription_has_not_expired()
    {
        // the account is the backend's before the sign-in, as in the expiry test: the sign-in's store restore, which it
        // does not wait for, then finds the subscription and takes no store lock that the state read below could see
        var accountProvider = new TestAccountProvider {
            Account = CreateSubscribedAccount(DateTime.UtcNow.AddDays(12), isAutoRenew: false)
        };

        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        var billingService = GetBillingService(app);
        await SignIn(accountService);

        // the period is still running, so the store would refuse a second subscription anyway
        await Assert.ThrowsExactlyAsync<AlreadyExistsException>(() =>
            billingService.Purchase(AppUiContext.RequiredContext,
                new PurchaseParams { PlanToken = "test_plan_1m" }, TestCt));

        Assert.HasCount(0, accountProvider.TestOrderProcessor.CompletedOrders);
        Assert.AreEqual(PurchaseState.None, billingService.PurchaseState);
    }
}
