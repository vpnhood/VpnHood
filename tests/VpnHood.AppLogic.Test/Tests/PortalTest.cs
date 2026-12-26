using System.Globalization;
using System.Security.Authentication;
using System.Text.Json;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test;

namespace VpnHood.AppLogic.Test.Tests;

/// <summary>
/// VpnHood.AppLogic.Portal against a scripted loopback portal: the real HTTP
/// surface (routes, verbs, bodies, bearer headers, session persistence) with
/// no real backend and no store.
/// </summary>
[TestClass]
public class PortalTest
{
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    private class TestUiContext : IUiContext
    {
        public Task<bool> IsDestroyed() => Task.FromResult(false);
        public Task<bool> IsActive() => Task.FromResult(true);
    }

    private const string PackageName = "com.vpnhood.connect.android";
    private const string SignInRoute = "POST /auth/sessions";
    private const string SignOutRoute = "DELETE /auth/sessions/current";
    private const string RestoreOptionsRoute = "POST /auth/restore-credentials/assertion-options";
    private const string RegistrationOptionsRoute = "POST /auth/restore-credentials/registration-options";
    private const string RegistrationRoute = "POST /auth/restore-credentials";
    private const string RetireRoute = "DELETE /auth/restore-credentials";
    private const string PurchaseRoute = "POST /billing/purchases";
    private static readonly Guid ExternalUid = Guid.Parse("c0ffee00-0000-4000-8000-000000000001");
    private static readonly Guid OtherUid = Guid.Parse("c0ffee00-0000-4000-8000-000000000002");

    private TestPortalServer _portal = null!;
    private string _storageFolder = null!;

    [TestInitialize]
    public void Initialize()
    {
        _portal = new TestPortalServer();
        _storageFolder = Path.Combine(TestHelper.AssemblyWorkingPath, "portal", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_storageFolder);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _portal.Dispose();
        if (Directory.Exists(_storageFolder))
            Directory.Delete(_storageFolder, recursive: true);
    }

    /// <summary>The sign-in answer: identity and lifetime only — who the person is comes from GET /account.</summary>
    private static object SignInData(string accessToken = "session-token-1", Guid? userId = null)
    {
        return new {
            accessToken,
            expiresAt = DateTime.UtcNow.AddDays(30).ToString("O"),
            userId = (userId ?? ExternalUid).ToString()
        };
    }

    /// <summary>The GET /account snapshot — the wire maps Account 1:1.</summary>
    private static object SnapshotData(object? accessCodeInfo = null, object? subscription = null, string? name = null)
    {
        return new {
            userId = ExternalUid.ToString(),
            name,
            email = "buyer@example.com",
            accessCodeInfo,
            subscription
        };
    }

    private PortalAuthenticationProvider CreateAuthenticationProvider(
        params IAuthenticationExternalProvider[] externalProviders)
    {
        return new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder),
            _portal.BaseUrl,
            PackageName,
            externalProviders.Length > 0
                ? externalProviders
                : [new TestAuthenticationExternalProvider("google-id-token")]);
    }

    [TestMethod]
    public async Task SignIn_posts_the_id_token_and_persists_the_session()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        using var authenticationProvider = CreateAuthenticationProvider();

        Assert.IsNull(authenticationProvider.UserId, "no session before sign-in");
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        Assert.AreEqual(ExternalUid.ToString(), authenticationProvider.UserId);
        var request = _portal.Requests.Single(x => x.Route == SignInRoute);
        Assert.AreEqual("google", request.Body.GetProperty("provider").GetString());
        Assert.AreEqual("google-id-token", request.Body.GetProperty("idToken").GetString());
        Assert.AreEqual(PackageName, request.Body.GetProperty("packageName").GetString());

        // session file persisted → a NEW provider instance is already signed in
        using var reloadedProvider = CreateAuthenticationProvider();
        Assert.AreEqual(ExternalUid.ToString(), reloadedProvider.UserId, "session must survive restarts");
    }

    [TestMethod]
    public async Task Forgot_password_opens_the_page_the_portal_names()
    {
        // the portal's own address, whatever its scheme: the app never builds it
        const string pageUrl = "https://account.example.com/billing/index.php?rp=/password/reset";
        _portal.Enqueue("GET /auth/password-reset", new { url = pageUrl });
        using var authenticationProvider = CreateAuthenticationProvider();

        var url = await authenticationProvider.GetPasswordResetUrl(TestCt);

        Assert.AreEqual(pageUrl, url?.AbsoluteUri);
        var request = _portal.Requests.Single(x => x.Route == "GET /auth/password-reset");
        Assert.IsNull(request.Authorization, "the page is public: no session is sent");
    }

    [TestMethod]
    public async Task Requests_carry_the_app_language()
    {
        // the portal gives it to the website account it creates, which its mail follows
        _portal.Enqueue("GET /auth/password-reset", new { url = "https://account.example.com/password/reset" });
        using var authenticationProvider = CreateAuthenticationProvider();
        var uiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("fa");
        try {
            await authenticationProvider.GetPasswordResetUrl(TestCt);
        }
        finally {
            CultureInfo.CurrentUICulture = uiCulture;
        }

        var request = _portal.Requests.Single(x => x.Route == "GET /auth/password-reset");
        Assert.AreEqual("fa", request.AcceptLanguage);
    }

    [TestMethod]
    public async Task Requests_carry_the_session_as_bearer_and_portal_token()
    {
        _portal.Enqueue(SignInRoute, SignInData(accessToken: "tok-abc"));
        _portal.Enqueue("GET /account", SnapshotData());

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);
        var account = await accountProvider.GetAccount(TestCt);

        Assert.IsNotNull(account);
        Assert.AreEqual("buyer@example.com", account.Email);
        Assert.IsNull(account.Subscription, "nothing store-billed → no subscription");

        var request = _portal.Requests.Single(x => x.Route == "GET /account");
        Assert.AreEqual("Bearer tok-abc", request.Authorization);
        Assert.AreEqual("tok-abc", request.PortalToken);
    }

    [TestMethod]
    public async Task GetAccount_maps_the_snapshot_one_to_one()
    {
        var expiresAt = DateTime.UtcNow.AddDays(30);
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("GET /account", SnapshotData(
            name: "Alex Smith",
            accessCodeInfo: new { accessCode = "12345678901234567890", expirationTime = expiresAt.ToString("O") },
            subscription: new {
                storeId = StoreIds.GooglePlay,
                createdTime = DateTime.UtcNow.AddDays(-2).ToString("O"),
                expirationTime = expiresAt.ToString("O"),
                priceAmount = 9.99,
                priceCurrency = "USD",
                billingPeriod = "P1M",
                isAutoRenew = true
            }));

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);

        // one wire read IS the app model — nothing is re-ranked or re-assembled on this side
        var account = await accountProvider.GetAccount(TestCt);
        Assert.IsNotNull(account);
        Assert.AreEqual(ExternalUid.ToString(), account.UserId);
        Assert.AreEqual("Alex Smith", account.Name);
        Assert.AreEqual("buyer@example.com", account.Email);
        Assert.AreEqual("12345678901234567890", account.AccessCodeInfo?.AccessCode,
            "THE one ranked code rides along with the account — one read, not two");
        Assert.IsNotNull(account.AccessCodeInfo?.ExpirationTime, "the code carries its own clock");
        Assert.AreEqual(StoreIds.GooglePlay, account.Subscription?.StoreId);
        Assert.AreEqual(9.99m, account.Subscription?.PriceAmount);
        Assert.AreEqual("USD", account.Subscription?.PriceCurrency);
        Assert.AreEqual("P1M", account.Subscription?.BillingPeriod);
        Assert.AreEqual(true, account.Subscription?.IsAutoRenew);
        Assert.IsNotNull(account.Subscription?.ExpirationTime);
        Assert.IsNotNull(account.Subscription?.CreatedTime);
        Assert.AreEqual(SubscriptionManagement.AnotherStore, account.Subscription?.Management,
            "no billing provider → nothing here can manage it, and no store may be named");
    }

    [TestMethod]
    public async Task OrderProcessor_prepares_attribution_and_verifies_the_purchase()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        // the purchase answer IS the state — the delivered code lives on GET /account
        _portal.Enqueue("POST /billing/purchases", "provisioned");

        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider,
            new TestBillingProvider(), _portal.BaseUrl, PackageName);
        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");

        // not signed in → PreparePurchase refuses
        await Assert.ThrowsExactlyAsync<AuthenticationException>(() =>
            orderProcessor.PreparePurchase(TestCt));

        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        var order = await orderProcessor.PreparePurchase(TestCt);
        // one value for every store: the portal's uid, a UUID so Apple can take it as its
        // appAccountToken without the abstraction carrying a field per store
        Assert.AreEqual(ExternalUid.ToString(), order.Attribution.UserId);
        Assert.IsTrue(Guid.TryParse(order.Attribution.UserId, out _), "every store needs it parseable as a UUID");

        await order.CompleteOrder(new PurchaseProof { Value = "purchase-token-xyz" }, TestCt);

        var request = _portal.Requests.Single(x => x.Route == "POST /billing/purchases");
        Assert.AreEqual(StoreIds.GooglePlay, request.Body.GetProperty("storeId").GetString());
        Assert.AreEqual(PackageName, request.Body.GetProperty("packageName").GetString());
        Assert.AreEqual("purchase-token-xyz",
            request.Body.GetProperty("proof").GetProperty("purchaseToken").GetString());
    }

    [TestMethod]
    public async Task OrderProcessor_gets_the_Microsoft_Store_a_service_ticket_and_sends_its_key()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("POST /billing/service-tickets",
            new { serviceTicket = "ticket-xyz", expiresAt = DateTime.UtcNow.AddHours(1).ToString("O") });
        _portal.Enqueue("POST /billing/purchases", "provisioned");

        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider,
            new TestBillingProvider { ProviderId = StoreIds.Microsoft }, _portal.BaseUrl, PackageName);
        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        // the Microsoft Store gives no receipt: the app makes the proof from the portal's ticket
        var order = await orderProcessor.PreparePurchase(TestCt);
        Assert.AreEqual(ExternalUid.ToString(), order.Attribution.UserId);
        Assert.AreEqual("ticket-xyz", order.Attribution.ServiceTicket);
        var ticketRequest = _portal.Requests.Single(x => x.Route == "POST /billing/service-tickets");
        Assert.AreEqual(StoreIds.Microsoft, ticketRequest.Body.GetProperty("storeId").GetString());
        Assert.AreEqual(PackageName, ticketRequest.Body.GetProperty("packageName").GetString());

        // the key names the buyer: the product bought says which of their subscriptions it is
        await order.CompleteOrder(new PurchaseProof { Value = "store-id-key", ProductId = "9NMONTHLY" }, TestCt);
        var purchase = _portal.Requests.Single(x => x.Route == "POST /billing/purchases");
        var proof = purchase.Body.GetProperty("proof");
        Assert.AreEqual("store-id-key", proof.GetProperty("storeIdKey").GetString());
        Assert.AreEqual("9NMONTHLY", proof.GetProperty("productId").GetString());
    }

    [TestMethod]
    public async Task OrderProcessor_asks_no_ticket_for_a_store_that_hands_a_receipt()
    {
        _portal.Enqueue(SignInRoute, SignInData());

        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider,
            new TestBillingProvider(), _portal.BaseUrl, PackageName);
        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        var order = await orderProcessor.PreparePurchase(TestCt);
        Assert.IsNull(order.Attribution.ServiceTicket);
        Assert.IsFalse(_portal.Requests.Any(x => x.Route == "POST /billing/service-tickets"));
    }

    [TestMethod]
    public async Task A_problem_response_becomes_the_standard_ApiException()
    {
        _portal.Enqueue(SignInRoute, new TestPortalServer.ErrorScript {
            Code = "invalid_id_token",
            Detail = "Invalid sign-in token.",
            StatusCode = 401
        });
        using var authenticationProvider = CreateAuthenticationProvider();

        var exception = await Assert.ThrowsExactlyAsync<ApiException>(() =>
            authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
                TestCt));
        Assert.AreEqual(401, exception.StatusCode, "the real HTTP status, not ApiError's 400 default");
        Assert.AreEqual("invalid_id_token", exception.Data["Code"], "clients branch on the machine code");
        Assert.AreEqual("Invalid sign-in token.", exception.Message, "the problem detail, no raw response appended");
    }

    [TestMethod]
    public async Task SignOut_revokes_the_session_and_deletes_the_file()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);

        var externalProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var authenticationProvider = CreateAuthenticationProvider(externalProvider);
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        Assert.IsNotNull(authenticationProvider.UserId);

        await authenticationProvider.SignOut(new TestUiContext(), TestCt);

        Assert.IsNull(authenticationProvider.UserId);
        Assert.AreEqual(1, externalProvider.SignOutCalls);
        var signOut = _portal.Requests.Single(x => x.Route == SignOutRoute);
        Assert.AreEqual(JsonValueKind.Undefined, signOut.Body.ValueKind,
            "a DELETE must not carry a body — some servers and proxies reject one");
        using var reloadedProvider = CreateAuthenticationProvider();
        Assert.IsNull(reloadedProvider.UserId, "the session file must be gone");
    }

    [TestMethod]
    public async Task The_password_form_signs_in_and_out_with_no_window()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);

        // the desktop service: no window, and no provider that would need one
        using var authenticationProvider = new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder), _portal.BaseUrl,
            PackageName, authenticationExternalProviders: []);

        var result = await authenticationProvider.SignIn(null,
            new SignInOptions {
                ProviderId = AuthProviders.Password,
                UserName = "buyer@example.com",
                Password = "the-password"
            }, TestCt);

        Assert.AreEqual(SignInState.SignedIn, result.State);
        Assert.AreEqual(ExternalUid.ToString(), authenticationProvider.UserId);

        await authenticationProvider.SignOut(null, TestCt);
        Assert.IsNull(authenticationProvider.UserId);
        Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == SignOutRoute));
    }

    [TestMethod]
    public async Task SignOut_completes_when_the_identity_provider_has_no_window_to_clear_in()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);

        // Google clears its credential only in a window: a TV driven by its paired phone may have none
        var externalProvider = new TestAuthenticationExternalProvider("google-id-token") {
            SignOutException = new UiContextNotAvailableException()
        };
        using var authenticationProvider = CreateAuthenticationProvider(externalProvider);
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        await authenticationProvider.SignOut(null, TestCt);

        Assert.IsNull(authenticationProvider.UserId);
        Assert.AreEqual(1, externalProvider.SignOutCalls);
    }

    [TestMethod]
    public async Task DeleteAccount_erases_the_account()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("DELETE /account", TestPortalServer.NoContent);

        var externalProvider = new TestAuthenticationExternalProvider("google-id-token");
        var authenticationProvider = CreateAuthenticationProvider(externalProvider);
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);
        await accountProvider.DeleteAccount(TestCt);

        Assert.IsNotNull(_portal.Requests.SingleOrDefault(x => x.Route == "DELETE /account"));
        // signing this device out is AccountService's half of the act — see
        // AccountAccessCodeTest.Deletion_signs_this_device_out; the provider only erases the person,
        // so a refusal (below) can leave the session exactly as it found it
        Assert.IsNotNull(authenticationProvider.UserId);
        Assert.AreEqual(0, externalProvider.SignOutCalls);
    }

    [TestMethod]
    public async Task A_session_past_its_old_expiry_is_used_without_a_silent_sign_in()
    {
        // a session from before the portal's sessions lost their time limit: a silent sign-in would
        // make a new account for a person who deleted theirs on another device
        var accountFolder = Path.Combine(_storageFolder, "account");
        Directory.CreateDirectory(accountFolder);
        await File.WriteAllTextAsync(Path.Combine(accountFolder, "portalSession.json"), JsonSerializer.Serialize(new {
            AccessToken = "old-session-token",
            UserId = ExternalUid.ToString(),
            ExpiresAt = DateTime.UtcNow.AddDays(-1),
            ProviderId = AuthProviders.Google
        }), TestCt);
        _portal.Enqueue(SignInRoute, SignInData(accessToken: "new-account-token"));
        var externalProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var authenticationProvider = CreateAuthenticationProvider(externalProvider);

        var session = await authenticationProvider.GetSession(TestCt);

        Assert.AreEqual("old-session-token", session?.AccessToken);
        Assert.AreEqual(0, externalProvider.SignInCalls);
        Assert.IsFalse(_portal.Requests.Any(x => x.Route == SignInRoute));
    }

    [TestMethod]
    public async Task SetAccessCode_uses_one_put_for_a_code_and_null_removal()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        // the answer carries nothing: what the account serves afterwards is read from GET /account
        _portal.Enqueue("PUT /account/access-code", new { });
        _portal.Enqueue("PUT /account/access-code", new { });

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);

        await accountProvider.SetAccessCode("TEST-CODE", TestCt);
        await accountProvider.SetAccessCode(null, TestCt);

        var requests = _portal.Requests.Where(x => x.Route == "PUT /account/access-code").ToArray();
        Assert.AreEqual("TEST-CODE", requests[0].Body.GetProperty("accessCode").GetString());
        Assert.AreEqual(JsonValueKind.Null, requests[1].Body.GetProperty("accessCode").ValueKind,
            "null is the resource's explicit empty value; there is no separate remove endpoint");
        Assert.IsFalse(requests[0].Body.TryGetProperty("modifiedTime", out _),
            "nothing is ordered by time: whichever upload arrives last wins, and that is the whole protocol");
    }

    [TestMethod]
    public async Task ReportAccessCodeRejected_sends_the_code_in_the_body_and_nothing_else()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("POST /account/access-code/rejected", new { });

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);

        await accountProvider.ReportAccessCodeRejected("12345678901234567890", TestCt);

        var request = _portal.Requests.Single(x => x.Route == "POST /account/access-code/rejected");
        Assert.AreEqual("12345678901234567890", request.Body.GetProperty("accessCode").GetString());
        Assert.DoesNotContain("12345678901234567890", request.Route,
            "a bearer credential must never appear in a path: URLs are logged, cached and proxied");
        foreach (var absent in new[] { "expirationTime", "reason", "errorCode", "observedTime", "revision" })
            Assert.IsFalse(request.Body.TryGetProperty(absent, out _),
                $"eligibility is one bit: '{absent}' is exactly the machinery this replaced");
    }

    [TestMethod]
    public async Task DeleteAccount_blocked_by_web_services_keeps_the_session()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("DELETE /account", new TestPortalServer.ErrorScript {
            Code = "deletion_blocked",
            Detail = "This account has active web services. Cancel them in the web client area first, then delete the account.",
            StatusCode = 409
        });

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);

        var exception = await Assert.ThrowsExactlyAsync<ApiException>(() =>
            accountProvider.DeleteAccount(TestCt));

        Assert.AreEqual(409, exception.StatusCode);
        Assert.AreEqual("deletion_blocked", exception.Data["Code"], "clients branch on the machine code");
        Assert.IsNotNull(authenticationProvider.UserId,
            "a refused deletion must leave the session intact — the user needs it to come back and retry");
    }

    [TestMethod]
    public async Task A_rejected_session_signs_this_device_out()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        // the account was deleted — or its sessions revoked — on another device, so the token this
        // device still holds matches no session row any more
        _portal.Enqueue("GET /account", new TestPortalServer.ErrorScript {
            Code = "unauthorized",
            Detail = "Unauthorized.",
            StatusCode = 401
        });

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);

        var exception = await Assert.ThrowsExactlyAsync<ApiException>(() =>
            accountProvider.GetAccount(TestCt));

        Assert.AreEqual(401, exception.StatusCode);
        Assert.IsNull(authenticationProvider.UserId,
            "there is no refresh token, so a rejected session is gone for good");
        using var reloadedProvider = CreateAuthenticationProvider();
        Assert.IsNull(reloadedProvider.UserId, "the session file must be gone, not just the field");
    }

    [TestMethod]
    public async Task A_failing_portal_keeps_the_session()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("GET /account", new TestPortalServer.ErrorScript {
            Code = "internal_error",
            Detail = "Something went wrong.",
            StatusCode = 500
        });

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, null,
            _portal.BaseUrl, PackageName);

        await Assert.ThrowsExactlyAsync<ApiException>(() => accountProvider.GetAccount(TestCt));

        Assert.AreEqual(ExternalUid.ToString(), authenticationProvider.UserId,
            "only 401 means 'this is not a session'; a broken backend must never sign anyone out");
    }

    [TestMethod]
    public async Task GetAccount_offers_to_manage_only_when_this_store_billed_it_and_can_show_it()
    {
        object SubscribedSnapshot(string storeId) => SnapshotData(
            accessCodeInfo: new { accessCode = "12345678901234567890", expirationTime = (string?)null },
            subscription: new {
                storeId,
                createdTime = (string?)null,
                expirationTime = DateTime.UtcNow.AddDays(30).ToString("O"),
                priceAmount = (double?)null,
                priceCurrency = (string?)null,
                billingPeriod = (string?)null,
                isAutoRenew = true
            });
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("GET /account", SubscribedSnapshot(StoreIds.GooglePlay));
        _portal.Enqueue("GET /account", SubscribedSnapshot(StoreIds.AppStore));
        _portal.Enqueue("GET /account", SubscribedSnapshot(StoreIds.GooglePlay));

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        var billingProvider = new TestBillingProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider, billingProvider,
            _portal.BaseUrl, PackageName);

        // this build's store billed the subscription, and it can show the screen → offered
        var account = await accountProvider.GetAccount(TestCt);
        Assert.AreEqual(SubscriptionManagement.Available, account?.Subscription?.Management);

        // another store billed it → premium still works, but nothing here can manage it
        account = await accountProvider.GetAccount(TestCt);
        Assert.IsNotNull(account);
        Assert.AreEqual(StoreIds.AppStore, account.Subscription?.StoreId,
            "a cross-store subscription must stay premium, and must name the store that billed it");
        Assert.AreEqual(SubscriptionManagement.AnotherStore, account.Subscription?.Management,
            "a store this build does not ship to must not be named");

        // the right store, on a device that cannot show its screen — a TV. Distinct from the case
        // above: OUR store billed it, so the UI may name it and send the person to another device.
        billingProvider.IsSubscriptionManagementSupported = false;
        account = await accountProvider.GetAccount(TestCt);
        Assert.AreEqual(StoreIds.GooglePlay, account?.Subscription?.StoreId);
        Assert.AreEqual(SubscriptionManagement.NotOnThisDevice, account?.Subscription?.Management);
    }

    [TestMethod]
    public async Task GetAccount_maps_a_cancelled_subscription_as_premium_until_it_expires()
    {
        var expiresAt = DateTime.UtcNow.AddDays(12);
        _portal.Enqueue(SignInRoute, SignInData());
        // the store reports the cancellation as isAutoRenew=false; the subscription stands until it expires
        _portal.Enqueue("GET /account", SnapshotData(
            accessCodeInfo: new { accessCode = "12345678901234567890", expirationTime = expiresAt.ToString("O") },
            subscription: new {
                storeId = StoreIds.GooglePlay,
                createdTime = DateTime.UtcNow.AddDays(-18).ToString("O"),
                expirationTime = expiresAt.ToString("O"),
                priceAmount = 9.99,
                priceCurrency = "USD",
                billingPeriod = "P1M",
                isAutoRenew = false
            }));

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        var account = await accountProvider.GetAccount(TestCt);

        Assert.IsNotNull(account);
        Assert.AreEqual(StoreIds.GooglePlay, account.Subscription?.StoreId,
            "a cancelled but unexpired subscription is still a subscription");
        Assert.AreEqual(false, account.Subscription?.IsAutoRenew, "the UI must show 'ends on', not 'renews on'");
        Assert.AreEqual(expiresAt.ToString("O"), account.Subscription?.ExpirationTime?.ToUniversalTime().ToString("O"));
        Assert.AreEqual(9.99m, account.Subscription?.PriceAmount);
        Assert.AreEqual("USD", account.Subscription?.PriceCurrency);
        Assert.AreEqual("P1M", account.Subscription?.BillingPeriod);
        Assert.AreEqual(SubscriptionManagement.Available, account.Subscription?.Management,
            "the buyer must still be able to reach the store screen to resubscribe");
    }

    [TestMethod]
    public async Task GetAccount_drops_the_subscription_once_the_portal_serves_none()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        // after the cancelled period ran out the snapshot carries no subscription and no code
        _portal.Enqueue("GET /account", SnapshotData());

        using var authenticationProvider = CreateAuthenticationProvider();
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        var account = await accountProvider.GetAccount(TestCt);

        Assert.IsNotNull(account, "the person is still signed in");
        Assert.IsNull(account.Subscription, "the expired subscription must not linger");
        Assert.IsNull(account.Subscription?.ExpirationTime);
        Assert.IsNull(account.Subscription?.IsAutoRenew);
    }

    [TestMethod]
    public async Task SignIn_selects_the_external_provider_by_the_method_id()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);

        var googleProvider = new TestAuthenticationExternalProvider("google-id-token");
        var appleProvider = new TestAuthenticationExternalProvider("apple-id-token", AuthProviders.Apple);
        using var authenticationProvider = CreateAuthenticationProvider(googleProvider, appleProvider);

        CollectionAssert.AreEqual(new[] { AuthProviders.Google, AuthProviders.Apple, AuthProviders.Password },
            authenticationProvider.ProviderIds.ToArray(),
            "every wired provider must be advertised, in order — and the portal's own password form is always appended last");

        // an id no wired provider declares is refused before any token or portal call
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = "github" },
                TestCt));

        await authenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Apple }, TestCt);

        Assert.AreEqual(0, googleProvider.SignInCalls, "only the selected provider may be asked for a token");
        Assert.AreEqual(1, appleProvider.SignInCalls);
        var request = _portal.Requests.Single(x => x.Route == SignInRoute);
        Assert.AreEqual("apple", request.Body.GetProperty("provider").GetString());
        Assert.AreEqual("apple-id-token", request.Body.GetProperty("idToken").GetString());

        // sign-out targets the provider that established the session, not the bystanders
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);
        Assert.AreEqual(0, googleProvider.SignOutCalls);
        Assert.AreEqual(1, appleProvider.SignOutCalls);
    }

    [TestMethod]
    public async Task SignIn_with_password_reports_the_second_factor_then_completes_it()
    {
        // the same route answers all three password-form calls, in order
        _portal.Enqueue(SignInRoute, new { challenge = new { token = "challenge-1", type = "totp" } });
        _portal.Enqueue(SignInRoute, new {
            accessToken = "session-token-1",
            expiresAt = DateTime.UtcNow.AddDays(30).ToString("O"),
            userId = ExternalUid.ToString(),
            newBackupCode = "backup-2"
        });

        using var authenticationProvider = CreateAuthenticationProvider();

        var challenged = await authenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions {
                ProviderId = AuthProviders.Password,
                UserName = "buyer@example.com",
                Password = "the-password"
            }, TestCt);

        Assert.AreEqual(SignInState.TotpRequired, challenged.State);
        Assert.IsNull(challenged.NewBackupCode, "a challenge carries no backup code");
        Assert.IsNull(authenticationProvider.UserId, "a challenge signs NOTHING in");

        // the repeat carries only the code — the provider holds the challenge token
        var completed = await authenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Password, TwoFactorCode = "123456" },
            TestCt);

        Assert.AreEqual(SignInState.SignedIn, completed.State);
        Assert.AreEqual("backup-2", completed.NewBackupCode, "a spent backup code comes back rotated, shown once");
        Assert.AreEqual(ExternalUid.ToString(), authenticationProvider.UserId);

        var completion = _portal.Requests.Last(x => x.Route == SignInRoute);
        Assert.AreEqual("challenge-1", completion.Body.GetProperty("challengeToken").GetString());
        Assert.AreEqual("123456", completion.Body.GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task SignIn_with_password_refuses_a_second_factor_this_build_cannot_ask_for()
    {
        _portal.Enqueue(SignInRoute, new { challenge = new { token = "challenge-1", type = "webauthn" } });
        using var authenticationProvider = CreateAuthenticationProvider();

        // a kind no dialog here can prompt for is refused; the alternative is a person stranded on
        // a screen asking the wrong question
        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            authenticationProvider.SignIn(new TestUiContext(),
                new SignInOptions {
                    ProviderId = AuthProviders.Password,
                    UserName = "buyer@example.com",
                    Password = "the-password"
                }, TestCt));

        // the machine code is the UI's contract: without it the dialog can only show raw English
        Assert.AreEqual("unsupported_two_factor", exception.Data["Code"]);

        Assert.IsNull(authenticationProvider.UserId);

        // and the unanswerable challenge was never held
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            authenticationProvider.SignIn(new TestUiContext(),
                new SignInOptions { ProviderId = AuthProviders.Password, TwoFactorCode = "123456" },
                TestCt));
    }

    [TestMethod]
    public async Task GetProductIds_asks_the_portal_for_the_store_products()
    {
        // a whole product, and one plan of another: each goes to the store as the portal names it
        _portal.Enqueue("GET /billing/products", new[] { "premium", "premium_plus:monthly" });

        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        var productIds = await accountProvider.GetProductIds(TestCt);
        CollectionAssert.AreEqual(new[] { "premium", "premium_plus:monthly" }, productIds.ToArray());

        // the catalog is public: it is read without a session, and the app+store select the rows
        var request = _portal.Requests.Single(x => x.Route == "GET /billing/products");
        Assert.IsNull(request.Authorization, "the plans page renders before anyone signs in");
        StringAssert.Contains(request.Query, $"store={StoreIds.GooglePlay}");
        StringAssert.Contains(request.Query, $"packageName={PackageName}");
    }

    [TestMethod]
    public async Task GetProductIds_fails_loudly_when_the_portal_cannot_answer()
    {
        _portal.Enqueue("GET /billing/products",
            new TestPortalServer.ErrorScript { Code = "not_found", Detail = "no portal here", StatusCode = 404 });

        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        // No embedded stand-in: a purchase started against ids the portal cannot confirm would still
        // charge at the store and then have nowhere to be redeemed. The UI turns this into "the store
        // is unavailable, try again", which is the only honest offer while the backend is down.
        await Assert.ThrowsExactlyAsync<ApiException>(() => accountProvider.GetProductIds(TestCt));

        // ...but an answer of "nothing is sellable" is an answer, not a failure
        _portal.Enqueue("GET /billing/products", Array.Empty<string>());
        Assert.AreEqual(0, (await accountProvider.GetProductIds(TestCt)).Count);
    }

    // the token a request would carry, as the provider gives it with its account
    private static async Task<string?> GetAccessToken(IAuthenticationProvider authenticationProvider,
        CancellationToken cancellationToken)
    {
        var session = await authenticationProvider.GetSession(cancellationToken);
        return session?.AccessToken;
    }

    private PortalAuthenticationProvider CreateRestoringProvider(string? assertionResponseJson)
    {
        return CreateRestoringProvider(new TestRestoreCredentialProvider(assertionResponseJson));
    }

    private PortalAuthenticationProvider CreateRestoringProvider(
        TestRestoreCredentialProvider restoreCredentialProvider,
        TestAuthenticationExternalProvider? externalProvider = null)
    {
        return new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder), _portal.BaseUrl, PackageName,
            [externalProvider ?? new TestAuthenticationExternalProvider("google-id-token")],
            restoreCredentialProvider: restoreCredentialProvider);
    }

    // a provider whose own limits are short, for a test of what comes past them
    private PortalAuthenticationProvider CreateProviderWithLimits(
        TestRestoreCredentialProvider? restoreCredentialProvider, TimeSpan limit,
        TestAuthenticationExternalProvider? externalProvider = null)
    {
        return new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder), _portal.BaseUrl, PackageName,
            [externalProvider ?? new TestAuthenticationExternalProvider("google-id-token")],
            restoreCredentialProvider: restoreCredentialProvider) {
            SignOutStepTimeout = limit,
            EnrolTimeout = limit,
            RestoreProbeTimeout = limit
        };
    }

    private Task SignInWithGoogle(IAuthenticationProvider authenticationProvider)
    {
        return authenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
    }

    // a sign-in's answer with the enrolment of the device's key that follows it
    private void EnqueueSignInWithEnrolment(string accessToken, Guid userId, string credentialId)
    {
        _portal.Enqueue(SignInRoute, SignInData(accessToken, userId));
        _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(RegistrationRoute, new { credentialId });
    }

    // The zero-tap check takes the app's window, which is process-wide: never beside a test that clears it.
    [TestMethod]
    [DoNotParallelize]
    public async Task Zero_tap_restoration_is_asked_once_per_install()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });

        // no key on this device, a final answer: the next process asks nothing
        using var firstProcess = CreateRestoringProvider(assertionResponseJson: null);
        Assert.IsNull(await firstProcess.GetSession(TestCt));
        using var secondProcess = CreateRestoringProvider(assertionResponseJson: null);
        Assert.IsNull(await secondProcess.GetSession(TestCt));

        // nor does it once connected, which has one more try for no answer alone
        Assert.IsNull(await secondProcess.GetSessionAfterNetworkChange(TestCt));
        Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == RestoreOptionsRoute));
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task Zero_tap_restoration_is_asked_again_after_no_answer()
    {
        AppUiContext.Context = new TestUiContext();

        // nothing scripted, so the portal answers 500: the next process asks again
        using var firstProcess = CreateRestoringProvider(assertionResponseJson: null);
        Assert.IsNull(await firstProcess.GetSession(TestCt));
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        using var secondProcess = CreateRestoringProvider(assertionResponseJson: null);
        Assert.IsNull(await secondProcess.GetSession(TestCt));

        Assert.AreEqual(2, _portal.Requests.Count(x => x.Route == RestoreOptionsRoute));
    }

    // On a network that blocks the portal, a new device asked before its connection, got no answer, and asked no more
    // in that run: run after run, its key never signed anybody in
    [TestMethod]
    [DoNotParallelize]
    public async Task Zero_tap_restoration_is_asked_once_more_over_the_vpn()
    {
        AppUiContext.Context = new TestUiContext();
        using var authenticationProvider = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");

        // nothing scripted, so the portal answers 500; a later ask before the connection tries nothing
        Assert.IsNull(await authenticationProvider.GetSession(TestCt));
        Assert.IsNull(await authenticationProvider.GetSession(TestCt));
        Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == RestoreOptionsRoute));

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        EnqueueSignInWithEnrolment("restored-token", ExternalUid, "key-2");
        var session = await authenticationProvider.GetSessionAfterNetworkChange(TestCt);
        Assert.AreEqual("restored-token", session?.AccessToken);
    }

    // Each later connection would ask a portal that keeps failing. A run with no ask before the connection has that one
    // alone
    [TestMethod]
    [DataRow(true, 2)]
    [DataRow(false, 1)]
    [DoNotParallelize]
    public async Task Zero_tap_restoration_has_one_try_a_run_over_the_vpn(bool isAskedBefore, int expectedTries)
    {
        AppUiContext.Context = new TestUiContext();
        using var authenticationProvider = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");

        // nothing scripted: every ask gets 500
        if (isAskedBefore)
            Assert.IsNull(await authenticationProvider.GetSession(TestCt));

        for (var i = 0; i < 3; i++)
            Assert.IsNull(await authenticationProvider.GetSessionAfterNetworkChange(TestCt));

        Assert.AreEqual(expectedTries, _portal.Requests.Count(x => x.Route == RestoreOptionsRoute));
    }

    // a blocked portal may hold the first try for long, and the person connects meanwhile
    [TestMethod]
    [DoNotParallelize]
    public async Task A_restore_under_way_at_the_connection_is_followed_by_one_more()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-1"}""") {
            TryGetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        EnqueueSignInWithEnrolment("restored-token", ExternalUid, "key-2");
        using var authenticationProvider = CreateProviderWithLimits(restoreCredentialProvider,
            limit: TimeSpan.FromSeconds(1));

        // the first try ends at its limit, with no answer, and the connection's ask has waited for it
        var firstRead = GetAccessToken(authenticationProvider, TestCt);
        await restoreCredentialProvider.TryGetHeld.Task.WaitAsync(TestCt);
        restoreCredentialProvider.TryGetGate = null;
        var session = await authenticationProvider.GetSessionAfterNetworkChange(TestCt);
        Assert.AreEqual("restored-token", session?.AccessToken);

        await firstRead;
        Assert.AreEqual(2, restoreCredentialProvider.TryGetCount);
    }

    // The key of somebody signed in had one try a run too, which a network that blocks the portal failed before the
    // connection
    [TestMethod]
    [DoNotParallelize]
    public async Task A_failed_registration_of_the_key_is_tried_once_more_over_the_vpn()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(SignInRoute, SignInData());
        using var authenticationProvider = CreateRestoringProvider(assertionResponseJson: null);

        // nothing scripted for the key, so the portal answers 500; a later ask before the connection tries nothing
        await SignInWithGoogle(authenticationProvider);
        Assert.IsNotNull(await authenticationProvider.GetSession(TestCt));
        Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == RegistrationOptionsRoute));

        _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(RegistrationRoute, new { credentialId = "key-1" });
        Assert.IsNotNull(await authenticationProvider.GetSessionAfterNetworkChange(TestCt));
        await VhTestUtil.AssertEqualsWait(1, () => _portal.Requests.Count(x => x.Route == RegistrationRoute),
            "The key was not registered over the VPN.", cancellationToken: TestCt);
    }

    // The final answer was recorded before the session it brought was saved: an app that ended between the two asked
    // for its key no more, and the device stayed signed out
    [TestMethod]
    [DoNotParallelize]
    public async Task A_restore_whose_session_was_not_saved_is_asked_again()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, SignInData("lost-token"));
        using (var firstProcess = new PortalAuthenticationProvider(
                   new Storage(new FailingWriteStorageProvider("portalSession.json"), _storageFolder), _portal.BaseUrl,
                   PackageName, [new TestAuthenticationExternalProvider("google-id-token")],
                   new TestRestoreCredentialProvider("""{"id":"key-1"}""")))
            await Assert.ThrowsExactlyAsync<IOException>(() => firstProcess.GetSession(TestCt));

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        EnqueueSignInWithEnrolment("restored-token", ExternalUid, "key-2");
        using var nextProcess = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");
        Assert.AreEqual("restored-token", await GetAccessToken(nextProcess, TestCt));
    }

    private static TestPortalServer.ErrorScript RestoreRefusal()
    {
        return new TestPortalServer.ErrorScript {
            Code = "invalid_restore_credential", Detail = "The restore credential is not valid.", StatusCode = 401
        };
    }

    // refused, and refused again with fresh options: final, as for a retired key
    [TestMethod]
    [DoNotParallelize]
    public async Task Zero_tap_restoration_stops_once_the_portal_refuses_the_key()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, RestoreRefusal());
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, RestoreRefusal());

        using var firstProcess = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");
        Assert.IsNull(await firstProcess.GetSession(TestCt));
        using var secondProcess = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");
        Assert.IsNull(await secondProcess.GetSession(TestCt));

        Assert.AreEqual(2, _portal.Requests.Count(x => x.Route == RestoreOptionsRoute));
        Assert.AreEqual(2, _portal.Requests.Count(x => x.Route == SignInRoute));
    }

    // A challenge past its ten minutes, as after a suspended app, gets the same 401 as a retired key: the restore asks
    // once more with fresh options, where it took the first refusal as final and never asked again
    [TestMethod]
    [DoNotParallelize]
    public async Task Zero_tap_restoration_asks_once_more_after_a_refusal()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, RestoreRefusal());
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, SignInData());

        using var authenticationProvider = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");
        Assert.AreEqual("session-token-1", await GetAccessToken(authenticationProvider, TestCt));
        Assert.AreEqual(2, _portal.Requests.Count(x => x.Route == RestoreOptionsRoute));
    }

    // A restore key the portal fails to retire left the session alive at the portal: the sign-out's two revokes went in
    // one try, and the first one's failure skipped the second
    [TestMethod]
    [DoNotParallelize]
    public async Task SignOut_revokes_the_session_when_the_restore_key_is_not_retired()
    {
        // a zero-tap restore, which enrolls the device's key, so the session has one to retire
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("POST /auth/restore-credentials/registration-options", new { requestJson = "{}" });
        _portal.Enqueue("POST /auth/restore-credentials", new { credentialId = "key-1" });
        using var authenticationProvider = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");
        Assert.AreEqual("session-token-1", await GetAccessToken(authenticationProvider, TestCt));

        _portal.Enqueue("DELETE /auth/restore-credentials", new TestPortalServer.ErrorScript {
            Code = "internal_error", Detail = "The portal could not retire the key.", StatusCode = 500
        });
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);

        var signOut = _portal.Requests.Single(x => x.Route == SignOutRoute);
        Assert.AreEqual("Bearer session-token-1", signOut.Authorization);
        Assert.IsNull(authenticationProvider.UserId);
    }

    // The web plans in the signed-in person's own currency: asked with the session, by which the portal prices its
    // client, where they were always asked without one, so in the portal's default currency
    [TestMethod]
    public async Task Web_plans_are_asked_with_the_session_of_the_person_signed_in()
    {
        var planData = new {
            planId = "premium_1m", billingPeriod = "P1M", priceAmount = "4.99", priceCurrency = "EUR",
            priceCurrencySymbol = "€", purchaseUrl = "https://portal.example/checkout?plan=premium_1m"
        };

        _portal.Enqueue("GET /billing/plans", new[] { planData });
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("GET /billing/plans", new[] { planData });

        using var authenticationProvider = CreateAuthenticationProvider();
        using var billingProvider = new PortalWebBillingProvider(_portal.BaseUrl, PackageName,
            authenticationProvider: authenticationProvider);

        // nobody signed in: no session to ask with; then the person's
        await billingProvider.GetSubscriptionPlans(["premium_1m"], TestCt);
        await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);
        var plans = await billingProvider.GetSubscriptionPlans(["premium_1m"], TestCt);

        var requests = _portal.Requests.Where(x => x.Route == "GET /billing/plans").ToArray();
        Assert.IsNull(requests[0].Authorization);
        Assert.AreEqual("Bearer session-token-1", requests[1].Authorization);
        Assert.AreEqual("EUR", plans.Single().CurrencyCode);
    }

    // what a head gives for the app's account, each named as the option it is
    private PortalAccountOptions CreateAccountOptions(IBillingProvider? billingProvider = null,
        bool useWebBilling = false, bool isExternalSignInSupported = true)
    {
        return new PortalAccountOptions {
            PortalBaseUrl = _portal.BaseUrl,
            PackageName = PackageName,
            Storage = new Storage(new FileSystemStorageProvider(), _storageFolder),
            AuthenticationExternalProviders = [
                new TestAuthenticationExternalProvider("google-id-token") { IsSupported = isExternalSignInSupported }
            ],
            BillingProvider = billingProvider,
            UseWebBilling = useWebBilling
        };
    }

    [TestMethod]
    public void A_build_without_a_portal_has_no_account()
    {
        var accountProvider = PortalAccountProvider.Create(new PortalAccountOptions {
            PortalBaseUrl = null,
            PackageName = PackageName,
            Storage = new Storage(new FileSystemStorageProvider(), _storageFolder),
            BillingProvider = new TestBillingProvider()
        });

        Assert.IsNull(accountProvider);
    }

    [TestMethod]
    public async Task An_account_sells_through_the_builds_store()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        var billingProvider = new TestBillingProvider();
        using var accountProvider = PortalAccountProvider.Create(CreateAccountOptions(billingProvider));

        Assert.IsNotNull(accountProvider);
        Assert.AreSame(billingProvider, accountProvider.Billing?.Provider);
        CollectionAssert.AreEqual(new[] { AuthProviders.Google, AuthProviders.Password },
            accountProvider.AuthenticationProvider.ProviderIds.ToArray());

        await accountProvider.AuthenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        Assert.AreEqual(PackageName,
            _portal.Requests.Single(x => x.Route == SignInRoute).Body.GetProperty("packageName").GetString());
    }

    // The portal's web checkout prices its plans for the person signed in to the same account
    [TestMethod]
    public async Task An_account_sells_on_the_portals_web_checkout()
    {
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue("GET /billing/plans", Array.Empty<object>());
        using var accountProvider = PortalAccountProvider.Create(CreateAccountOptions(useWebBilling: true));

        Assert.IsNotNull(accountProvider?.Billing);
        Assert.AreEqual(StoreIds.Web, accountProvider.Billing.Provider.ProviderId);

        await accountProvider.AuthenticationProvider.SignIn(new TestUiContext(),
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        await accountProvider.Billing.Provider.GetSubscriptionPlans(["premium_1m"], TestCt);
        Assert.AreEqual("Bearer session-token-1",
            _portal.Requests.Single(x => x.Route == "GET /billing/plans").Authorization);
    }

    [TestMethod]
    public void An_account_with_no_store_sells_nothing()
    {
        using var accountProvider = PortalAccountProvider.Create(CreateAccountOptions());
        Assert.IsNotNull(accountProvider);
        Assert.IsNull(accountProvider.Billing);
    }

    [TestMethod]
    public void An_account_with_a_store_and_the_web_checkout_is_rejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            PortalAccountProvider.Create(CreateAccountOptions(new TestBillingProvider(), useWebBilling: true)));
    }

    // An identity provider that cannot sign in here, as Google's in a build without its client ID, is not offered; the
    // portal's own sign-in still is
    [TestMethod]
    public async Task A_sign_in_that_is_not_supported_is_not_offered()
    {
        using var accountProvider = PortalAccountProvider.Create(CreateAccountOptions(isExternalSignInSupported: false));

        Assert.IsNotNull(accountProvider);
        CollectionAssert.AreEqual(new[] { AuthProviders.Password },
            accountProvider.AuthenticationProvider.ProviderIds.ToArray());
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => SignInWithGoogle(accountProvider.AuthenticationProvider));
        Assert.IsFalse(_portal.Requests.Any(x => x.Route == SignInRoute));
    }

    [TestMethod]
    public void Providers_with_duplicate_method_ids_are_rejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => {
            using var _ = CreateAuthenticationProvider(
                new TestAuthenticationExternalProvider("token-1"),
                new TestAuthenticationExternalProvider("token-2"));
        });
    }

    // A zero-tap restore that answered after a sign-in put its own session in the sign-in's place; once it no longer
    // could, it still had the portal make one, never revoked
    [TestMethod]
    [DoNotParallelize]
    public async Task An_interactive_sign_in_wins_over_a_late_zero_tap_restore()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-1"}""") {
            TryGetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider);
        var read = GetAccessToken(authenticationProvider, TestCt);
        await restoreCredentialProvider.TryGetHeld.Task.WaitAsync(TestCt);

        // the person signs in while the platform answers the restore
        EnqueueSignInWithEnrolment("interactive-token", OtherUid, "key-2");
        await SignInWithGoogle(authenticationProvider);
        _portal.Enqueue(SignInRoute, SignInData("restored-token"));
        restoreCredentialProvider.TryGetGate.SetResult();

        Assert.AreEqual("interactive-token", await read);
        Assert.AreEqual(OtherUid.ToString(), authenticationProvider.UserId);
        using var reloadedProvider = CreateAuthenticationProvider();
        Assert.AreEqual(OtherUid.ToString(), reloadedProvider.UserId);
        Assert.AreEqual("Bearer interactive-token",
            _portal.Requests.Single(x => x.Route == RegistrationRoute).Authorization);

        // the restore, its turn lost, asked the portal for no session it could not keep
        Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == SignInRoute));
    }

    // A reader during the zero-tap restore read nobody signed in, as the restore's turn was taken before its answer;
    // one without a window did not even wait for it
    [TestMethod]
    [DoNotParallelize]
    public async Task Readers_during_a_zero_tap_restore_share_its_answer()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-1"}""") {
            TryGetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider);
        var firstRead = GetAccessToken(authenticationProvider, TestCt);
        await restoreCredentialProvider.TryGetHeld.Task.WaitAsync(TestCt);

        // the window goes, as an Android activity between two; a second reader waits for the answer all the same, and a
        // third gives up its wait. The window comes back as the test ends, for the tests after it
        AppUiContext.Context = null;
        try {
            var secondRead = GetAccessToken(authenticationProvider, TestCt);
            using var thirdCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
            var thirdRead = GetAccessToken(authenticationProvider, thirdCancellationTokenSource.Token);
            await thirdCancellationTokenSource.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => thirdRead);

            EnqueueSignInWithEnrolment("session-token-1", ExternalUid, "key-1");
            restoreCredentialProvider.TryGetGate.SetResult();

            Assert.AreEqual("session-token-1", await firstRead);
            Assert.AreEqual("session-token-1", await secondRead);
            Assert.AreEqual(1, restoreCredentialProvider.TryGetCount);
            Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == SignInRoute));
        }
        finally {
            AppUiContext.Context = new TestUiContext();
        }
    }

    // A sign-in and sign-out during the zero-tap restore were followed by the restore's own sign-in: a person who
    // signed out deliberately was signed back in
    [TestMethod]
    [DoNotParallelize]
    public async Task A_sign_out_during_a_zero_tap_restore_keeps_the_device_signed_out()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-1"}""") {
            TryGetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider);
        var read = GetAccessToken(authenticationProvider, TestCt);
        await restoreCredentialProvider.TryGetHeld.Task.WaitAsync(TestCt);

        EnqueueSignInWithEnrolment("interactive-token", ExternalUid, "key-2");
        await SignInWithGoogle(authenticationProvider);
        _portal.Enqueue(RetireRoute, TestPortalServer.NoContent);
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);

        _portal.Enqueue(SignInRoute, SignInData("restored-token"));
        restoreCredentialProvider.TryGetGate.SetResult();

        Assert.IsNull(await read);
        Assert.IsNull(authenticationProvider.UserId);
        using var reloadedProvider = CreateAuthenticationProvider();
        Assert.IsNull(reloadedProvider.UserId, "the session file must be gone");
    }

    // A caller that gave up during the restored session's enrolment got the token all the same, its cancel absorbed;
    // the session stays for the next ask, which asks the restore nothing again
    [TestMethod]
    [DoNotParallelize]
    public async Task A_cancel_during_the_restores_enrolment_keeps_the_session_and_ends_the_wait()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-1"}""") {
            CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, SignInData());
        _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var read = GetAccessToken(authenticationProvider, cancellationTokenSource.Token);
        await restoreCredentialProvider.CreateHeld.Task.WaitAsync(TestCt);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => read);

        Assert.AreEqual("session-token-1", await GetAccessToken(authenticationProvider, TestCt));
        Assert.AreEqual(1, restoreCredentialProvider.TryGetCount);
        Assert.ContainsSingle(_portal.Requests.Where(x => x.Route == RestoreOptionsRoute));
    }

    // A sign-in during a sign-out's clear of the device's key made its own key first, which that clear then took
    [TestMethod]
    [DoNotParallelize]
    public async Task A_sign_in_during_a_sign_outs_clear_keeps_its_own_key()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider(null);
        var externalProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider, externalProvider);
        EnqueueSignInWithEnrolment("token-a", ExternalUid, "key-a");
        await SignInWithGoogle(authenticationProvider);

        // the device's key takes its time to clear, and another person signs in meanwhile
        restoreCredentialProvider.ClearGate =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _portal.Enqueue(RetireRoute, TestPortalServer.NoContent);
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        var signOut = authenticationProvider.SignOut(new TestUiContext(), TestCt);
        await restoreCredentialProvider.ClearHeld.Task.WaitAsync(TestCt);
        EnqueueSignInWithEnrolment("token-b", OtherUid, "key-b");
        var signIn = SignInWithGoogle(authenticationProvider);

        // the sign-in waits for the clear, its sheet not opened yet
        Assert.AreEqual(1, externalProvider.SignInCalls, "The sign-in went beside the sign-out's clear.");
        restoreCredentialProvider.ClearGate.SetResult();
        await signOut;
        await signIn;

        CollectionAssert.AreEqual(
            new[] { TestRestoreCredentialProvider.CreateCall, TestRestoreCredentialProvider.ClearCall,
                TestRestoreCredentialProvider.CreateCall },
            restoreCredentialProvider.EndedCalls.ToArray());

        Assert.AreEqual(OtherUid.ToString(), authenticationProvider.UserId);
    }

    // A sign-out during the device key's enrolment read the session before the key's ID came, so the key it should
    // retire stayed valid at the portal, and on the device, for a later restore to sign the person back in
    [TestMethod]
    [DoNotParallelize]
    public async Task A_sign_out_retires_the_key_whose_enrolment_was_under_way()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider(null) {
            CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider);
        EnqueueSignInWithEnrolment("token-a", ExternalUid, "key-a");
        var signIn = SignInWithGoogle(authenticationProvider);
        await restoreCredentialProvider.CreateHeld.Task.WaitAsync(TestCt);

        _portal.Enqueue(RetireRoute, TestPortalServer.NoContent);
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        var signOut = authenticationProvider.SignOut(new TestUiContext(), TestCt);
        restoreCredentialProvider.CreateGate.SetResult();
        await signIn;
        await signOut;

        var retire = _portal.Requests.Single(x => x.Route == RetireRoute);
        StringAssert.Contains(retire.Query, "credentialId=key-a");
        Assert.AreEqual("Bearer token-a", retire.Authorization);
        Assert.IsNull(authenticationProvider.UserId);
    }

    // The enrolment asked for the session at each request, so a sign-in during it registered one person's key under
    // the next person's session
    [TestMethod]
    [DoNotParallelize]
    public async Task An_enrolment_registers_its_key_by_its_own_session()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider(null) {
            CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        var externalProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var authenticationProvider = CreateRestoringProvider(restoreCredentialProvider, externalProvider);
        _portal.Enqueue(SignInRoute, SignInData("token-a"));
        _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
        var firstSignIn = SignInWithGoogle(authenticationProvider);
        await restoreCredentialProvider.CreateHeld.Task.WaitAsync(TestCt);

        // another person signs in while the first person's key is made, and waits for it, its sheet not opened yet
        _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid));
        var secondSignIn = SignInWithGoogle(authenticationProvider);
        Assert.AreEqual(1, externalProvider.SignInCalls, "The sign-in went beside the enrolment.");
        _portal.Enqueue(RegistrationRoute, new { credentialId = "key-a" });
        _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(RegistrationRoute, new { credentialId = "key-b" });
        restoreCredentialProvider.CreateGate.SetResult();
        await firstSignIn;
        await secondSignIn;

        var registrations = _portal.Requests.Where(x => x.Route == RegistrationRoute).ToArray();
        Assert.HasCount(2, registrations);
        Assert.AreEqual("Bearer token-a", registrations[0].Authorization);
        Assert.AreEqual("Bearer token-b", registrations[1].Authorization);
        Assert.AreEqual(OtherUid.ToString(), authenticationProvider.UserId);
    }

    // A key's retirement that used up the sign-out's one limit left the session's revoke none: the session stayed valid
    // at the portal
    [TestMethod]
    public async Task A_timed_out_key_retirement_still_revokes_the_session()
    {
        using var authenticationProvider = CreateProviderWithLimits(new TestRestoreCredentialProvider(null),
            limit: TimeSpan.FromSeconds(3));

        EnqueueSignInWithEnrolment("token-a", ExternalUid, "key-a");
        await SignInWithGoogle(authenticationProvider);

        // the portal answers the retirement past its limit, then the revoke at once
        _portal.Enqueue(RetireRoute, TestPortalServer.NoContent, delay: TimeSpan.FromSeconds(4));
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);

        Assert.AreEqual("Bearer token-a", _portal.Requests.Single(x => x.Route == SignOutRoute).Authorization);
        Assert.IsNull(authenticationProvider.UserId);
    }

    // A sign-out whose key's retirement and device clear both failed left the key, which the next process restored the
    // person with
    [TestMethod]
    [DoNotParallelize]
    public async Task A_sign_out_whose_cleanup_failed_is_not_undone_by_a_later_restore()
    {
        AppUiContext.Context = new TestUiContext();
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-a"}""") {
            ClearException = new InvalidOperationException("Test: the platform cannot clear the key.")
        };

        using var firstProcess = CreateRestoringProvider(restoreCredentialProvider);
        EnqueueSignInWithEnrolment("token-a", ExternalUid, "key-a");
        await SignInWithGoogle(firstProcess);

        // nothing scripted: the portal fails the key's retirement and the session's revoke
        await firstProcess.SignOut(new TestUiContext(), TestCt);

        // the next process, whose platform still holds the key, and a portal that would take it
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, SignInData("restored-token"));
        using var secondProcess = CreateRestoringProvider(new TestRestoreCredentialProvider("""{"id":"key-a"}"""));
        Assert.IsNull(await secondProcess.GetSession(TestCt));
        Assert.IsEmpty(_portal.Requests.Where(x => x.Route == RestoreOptionsRoute));
    }

    // A sign-out that could not take the device's credentials from a sign-in that the portal is slow to answer gives up at its
    // limit, having changed nothing
    [TestMethod]
    public async Task A_sign_out_that_cannot_take_the_credentials_throws_its_own_timeout_and_changes_nothing()
    {
        using var authenticationProvider = CreateProviderWithLimits(restoreCredentialProvider: null,
            limit: TimeSpan.FromSeconds(1));

        _portal.Enqueue(SignInRoute, SignInData("token-a"));
        await SignInWithGoogle(authenticationProvider);

        // another sign-in keeps the credentials while the portal is asked
        var isAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid), delay: TimeSpan.FromSeconds(3));
        _portal.RequestRecorded = request => {
            if (request.Route == SignInRoute)
                isAsked.TrySetResult();
        };

        var signIn = SignInWithGoogle(authenticationProvider);
        await isAsked.Task.WaitAsync(TestCt);

        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            authenticationProvider.SignOut(new TestUiContext(), TestCt));

        Assert.AreEqual(ExternalUid.ToString(), authenticationProvider.UserId);
        Assert.IsEmpty(_portal.Requests.Where(x => x.Route == SignOutRoute));
        await signIn;
        Assert.AreEqual(OtherUid.ToString(), authenticationProvider.UserId);
    }

    // A sign-in that waited for its person, who may take half an hour on a page, kept every other one waiting, and a sign-out
    // timed out behind it
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_sign_in_that_waits_for_its_person_ends_as_a_sign_out_or_another_one_begins(bool isSignOut)
    {
        var externalProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var authenticationProvider = CreateProviderWithLimits(restoreCredentialProvider: null,
            limit: TimeSpan.FromSeconds(30), externalProvider);

        _portal.Enqueue(SignInRoute, SignInData("token-a"));
        await SignInWithGoogle(authenticationProvider);

        externalProvider.SignInGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = SignInWithGoogle(authenticationProvider);
        await externalProvider.SignInHeld.Task.WaitAsync(TestCt);

        if (isSignOut) {
            _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
            await authenticationProvider.SignOut(new TestUiContext(), TestCt).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        }
        else {
            _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid));
            await authenticationProvider.SignIn(new TestUiContext(), new SignInOptions {
                ProviderId = AuthProviders.Password, UserName = "buyer@example.com", Password = "the-password"
            }, TestCt).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        Assert.AreEqual(isSignOut ? null : OtherUid.ToString(), authenticationProvider.UserId);
    }

    // A sheet the platform never answered held the device's credentials until the process ended: every later sign-in
    // waited for good, and every sign-out timed out
    [TestMethod]
    public async Task Unanswered_interactive_sign_in_releases_credentials_and_ignores_a_late_answer()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var externalProvider = new TestAuthenticationExternalProvider("google-id-token") {
            SignInGate = gate,
            IsCancelIgnored = true,
            SignInTimeout = TimeSpan.FromSeconds(1)
        };

        using var authenticationProvider = new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder), _portal.BaseUrl, PackageName, [externalProvider]);

        // a hang ends as a cancel, never as the timeout asserted
        using var guardCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        guardCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(20));
        var guardToken = guardCancellationTokenSource.Token;
        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            SignInWithGoogle(authenticationProvider).WaitAsync(guardToken));

        // the first sheet still unanswered, a sign-in and a sign-out take the credentials at once
        externalProvider.SignInGate = null;
        _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid));
        await SignInWithGoogle(authenticationProvider).WaitAsync(guardToken);
        Assert.AreEqual(OtherUid.ToString(), authenticationProvider.UserId);

        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        await authenticationProvider.SignOut(new TestUiContext(), guardToken);
        Assert.IsNull(authenticationProvider.UserId);
        Assert.IsFalse(gate.Task.IsCompleted, "The first sheet was answered before the sign-in after it.");

        // the first sheet answers late, and signs nobody in
        gate.TrySetResult();
        await externalProvider.SignInTasks[0].WaitAsync(guardToken);
        Assert.IsNull(authenticationProvider.UserId);
        Assert.HasCount(1, _portal.Requests.Where(x => x.Route == SignInRoute), "The late answer signed in.");
    }

    // A platform that never answered a canceled enrolment kept the device's credentials for the rest of the run: every
    // later sign-in waited for good, and every sign-out timed out
    [TestMethod]
    public async Task An_enrolment_that_never_answers_frees_the_credentials_at_its_limit()
    {
        var createGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoreCredentialProvider = new TestRestoreCredentialProvider(null) {
            CreateGate = createGate,
            IsCancelIgnored = true
        };

        using var authenticationProvider = CreateProviderWithLimits(restoreCredentialProvider,
            limit: TimeSpan.FromSeconds(1));

        try {
            _portal.Enqueue(SignInRoute, SignInData("token-a"));
            _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
            await SignInWithGoogle(authenticationProvider).WaitAsync(TimeSpan.FromSeconds(10), TestCt);

            // the next sign-in goes through, its own enrolment ended at its limit too
            _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid));
            _portal.Enqueue(RegistrationOptionsRoute, new { requestJson = "{}" });
            await SignInWithGoogle(authenticationProvider).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            Assert.AreEqual(OtherUid.ToString(), authenticationProvider.UserId);
        }
        finally {
            createGate.TrySetResult();
        }
    }

    // A platform that never answered the restore's ask kept its readers waiting for good: every signed-out read with a
    // window, an account's, a store's or a purchase's, where it used to read nobody signed in at once
    [TestMethod]
    [DoNotParallelize]
    public async Task A_restore_that_never_answers_frees_its_readers_at_its_limit()
    {
        AppUiContext.Context = new TestUiContext();
        var tryGetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoreCredentialProvider = new TestRestoreCredentialProvider("""{"id":"key-1"}""") {
            TryGetGate = tryGetGate,
            IsCancelIgnored = true
        };

        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        using var authenticationProvider = CreateProviderWithLimits(restoreCredentialProvider,
            limit: TimeSpan.FromSeconds(1));

        try {
            var firstRead = GetAccessToken(authenticationProvider, TestCt);
            await restoreCredentialProvider.TryGetHeld.Task.WaitAsync(TestCt);
            var secondRead = GetAccessToken(authenticationProvider, TestCt);

            Assert.IsNull(await firstRead.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
            Assert.IsNull(await secondRead.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        }
        finally {
            tryGetGate.TrySetResult();
        }

        // no answer, so the next process asks again
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        using var nextProcess = CreateRestoringProvider(assertionResponseJson: null);
        Assert.IsNull(await nextProcess.GetSession(TestCt));
        Assert.AreEqual(2, _portal.Requests.Count(x => x.Route == RestoreOptionsRoute));
    }

    // A restore whose session the portal was making when a sign-out came dropped that session unrevoked: valid at the
    // portal for good
    [TestMethod]
    [DoNotParallelize]
    public async Task A_restored_session_that_lost_to_a_sign_out_is_revoked_by_its_own_token()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        _portal.Enqueue(SignInRoute, SignInData("restored-token"));
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        using var authenticationProvider = CreateRestoringProvider(assertionResponseJson: """{"id":"key-1"}""");

        // the person signs out while the portal makes the restore's session; nobody is signed in, so the sign-out
        // asks the portal nothing. The revoke that follows is fire-and-forget: the portal's record of it says it came
        var revoke = new TaskCompletionSource<TestPortalServer.RecordedRequest>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        _portal.RequestRecorded = request => {
            if (request.Route == SignInRoute)
                authenticationProvider.SignOut(new TestUiContext(), TestCt).GetAwaiter().GetResult();
            else if (request.Route == SignOutRoute)
                revoke.TrySetResult(request);
        };

        Assert.IsNull(await GetAccessToken(authenticationProvider, TestCt));
        var revokeRequest = await revoke.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual("Bearer restored-token", revokeRequest.Authorization);
        Assert.IsNull(authenticationProvider.UserId);
    }

    // A restore whose final answer could not be recorded dropped the session it got, valid at the portal for good
    [TestMethod]
    [DoNotParallelize]
    public async Task A_restore_whose_answer_cannot_be_recorded_keeps_its_session()
    {
        AppUiContext.Context = new TestUiContext();
        _portal.Enqueue(RestoreOptionsRoute, new { requestJson = "{}" });
        EnqueueSignInWithEnrolment("restored-token", ExternalUid, "key-1");
        using var authenticationProvider = new PortalAuthenticationProvider(
            new Storage(new FailingWriteStorageProvider("restoreChecked.txt"), _storageFolder), _portal.BaseUrl,
            PackageName, [new TestAuthenticationExternalProvider("google-id-token")],
            new TestRestoreCredentialProvider("""{"id":"key-1"}"""));

        Assert.AreEqual("restored-token", await GetAccessToken(authenticationProvider, TestCt));
    }

    // A password sign-in's second step from before completed over another sign-in, or after a sign-out: an earlier
    // person's sign-in finished on this device
    [TestMethod]
    public async Task An_old_second_step_cannot_complete_after_another_sign_in_or_a_sign_out()
    {
        using var authenticationProvider = CreateAuthenticationProvider();
        var firstStep = new SignInOptions {
            ProviderId = AuthProviders.Password, UserName = "buyer@example.com", Password = "the-password"
        };

        var secondStep = new SignInOptions { ProviderId = AuthProviders.Password, TwoFactorCode = "123456" };

        // a challenge waits, and another person's sign-in passes
        _portal.Enqueue(SignInRoute, new { challenge = new { token = "challenge-1", type = "totp" } });
        await authenticationProvider.SignIn(new TestUiContext(), firstStep, TestCt);
        _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid));
        await SignInWithGoogle(authenticationProvider);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            authenticationProvider.SignIn(new TestUiContext(), secondStep, TestCt));

        // a challenge waits, and the person signs out
        _portal.Enqueue(SignInRoute, new { challenge = new { token = "challenge-2", type = "totp" } });
        await authenticationProvider.SignIn(new TestUiContext(), firstStep, TestCt);
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            authenticationProvider.SignIn(new TestUiContext(), secondStep, TestCt));

        // refused here, never asked of the portal
        Assert.IsFalse(_portal.Requests.Any(x => x.Body.ValueKind == JsonValueKind.Object &&
                                                 x.Body.TryGetProperty("challengeToken", out _)));
    }

    // The identity providers' list was the caller's own: changed later, it changed what the provider disposed
    [TestMethod]
    public void A_later_change_to_the_identity_providers_list_changes_nothing()
    {
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token");
        var identityProviders = new List<IAuthenticationExternalProvider> { googleProvider };
        var authenticationProvider = new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder), _portal.BaseUrl, PackageName,
            identityProviders);

        identityProviders.Clear();
        authenticationProvider.Dispose();

        Assert.AreEqual(1, googleProvider.DisposeCount);
        CollectionAssert.AreEqual(new[] { AuthProviders.Google, AuthProviders.Password },
            authenticationProvider.ProviderIds.ToArray());
    }

    // An identity provider whose dispose threw left the rest of the sign-in's parts open, for good
    [TestMethod]
    public void A_throwing_identity_provider_leaves_none_of_the_others_open()
    {
        var throwingProvider = new TestAuthenticationExternalProvider("google-id-token") {
            DisposeException = new InvalidOperationException("Test: the provider's close fails.")
        };

        var otherProvider = new TestAuthenticationExternalProvider("apple-id-token", AuthProviders.Apple);
        var restoreCredentialProvider = new TestRestoreCredentialProvider(null);
        var authenticationProvider = new PortalAuthenticationProvider(
            new Storage(new FileSystemStorageProvider(), _storageFolder), _portal.BaseUrl, PackageName,
            [throwingProvider, otherProvider], restoreCredentialProvider);

        authenticationProvider.Dispose();
        authenticationProvider.Dispose();

        Assert.AreEqual(1, throwingProvider.DisposeCount);
        Assert.AreEqual(1, otherProvider.DisposeCount);
        Assert.AreEqual(1, restoreCredentialProvider.DisposeCount);
    }

    // A billing provider whose dispose threw left the sign-in open, and a second dispose closed the parts again
    [TestMethod]
    public void A_throwing_billing_provider_leaves_the_sign_in_to_be_closed()
    {
        var authenticationProvider = new TestAuthenticationProvider();
        var billingProvider = new TestBillingProvider {
            DisposeException = new InvalidOperationException("Test: the store's close fails.")
        };

        var accountProvider = new PortalAccountProvider(authenticationProvider, billingProvider, _portal.BaseUrl,
            PackageName);

        accountProvider.Dispose();
        accountProvider.Dispose();

        Assert.AreEqual(1, billingProvider.DisposeCount);
        Assert.AreEqual(1, authenticationProvider.DisposeCount);
    }

    // The order asked for the session at each request, so another person signed in before the store answered took the
    // purchase into their account, by their bearer
    [TestMethod]
    public async Task An_order_never_redeems_by_another_persons_bearer()
    {
        _portal.Enqueue(SignInRoute, SignInData("token-a"));
        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        await SignInWithGoogle(authenticationProvider);
        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");

        var order = await orderProcessor.PreparePurchase(TestCt);

        // another person signs in before the store answers
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        _portal.Enqueue(SignInRoute, SignInData("token-b", OtherUid));
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);
        await SignInWithGoogle(authenticationProvider);
        _portal.Enqueue(PurchaseRoute, "provisioned");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            order.CompleteOrder(new PurchaseProof { Value = "purchase-token-xyz" }, TestCt));

        Assert.IsFalse(_portal.Requests.Any(x => x.Route == PurchaseRoute), "another person took the purchase");
    }

    // The order's retry after a pending answer went by the session it was prepared with, where the same person had
    // signed in again since: the session the portal had ended
    [TestMethod]
    public async Task An_orders_retry_goes_by_the_buyers_session_as_it_stands()
    {
        var authenticationProvider = new TestAuthenticationProvider { AccessToken = "token-1" };
        await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");

        var order = await orderProcessor.PreparePurchase(TestCt);
        _portal.Enqueue(PurchaseRoute, "pending");
        _portal.Enqueue(PurchaseRoute, "provisioned");

        // the person signs in again while the store settles the payment
        _portal.RequestRecorded = request => {
            if (request.Route == PurchaseRoute)
                authenticationProvider.AccessToken = "token-2";
        };

        await order.CompleteOrder(new PurchaseProof { Value = "purchase-token-xyz" }, TestCt);

        var purchases = _portal.Requests.Where(x => x.Route == PurchaseRoute).ToArray();
        CollectionAssert.AreEqual(new[] { "Bearer token-1", "Bearer token-2" },
            purchases.Select(x => x.Authorization).ToArray());
    }

    // The Microsoft Store's ticket was asked by one person's session and the purchase redeemed by whichever came after
    // it, another person's too
    [TestMethod]
    public async Task A_Microsoft_purchase_is_never_redeemed_by_another_persons_session()
    {
        var authenticationProvider = new TestAuthenticationProvider { AccessToken = "token-1" };
        await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        using var accountProvider = new PortalAccountProvider(authenticationProvider,
            new TestBillingProvider { ProviderId = StoreIds.Microsoft }, _portal.BaseUrl, PackageName);

        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");

        _portal.Enqueue("POST /billing/service-tickets",
            new { serviceTicket = "ticket-xyz", expiresAt = DateTime.UtcNow.AddHours(1).ToString("O") });

        var order = await orderProcessor.PreparePurchase(TestCt);

        // another person signs in before the store answers
        authenticationProvider.NextUserId = OtherUid.ToString();
        authenticationProvider.AccessToken = "token-2";
        await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        _portal.Enqueue(PurchaseRoute, "provisioned");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            order.CompleteOrder(new PurchaseProof { Value = "store-id-key", ProductId = "9NMONTHLY" }, TestCt));

        Assert.AreEqual("Bearer token-1",
            _portal.Requests.Single(x => x.Route == "POST /billing/service-tickets").Authorization);

        Assert.IsFalse(_portal.Requests.Any(x => x.Route == PurchaseRoute), "another person took the purchase");
    }

    // A refused redemption signed out the session signed in by the time the portal answered, not the one it went by
    [TestMethod]
    public async Task A_refused_redemption_signs_out_only_the_session_it_went_by()
    {
        var authenticationProvider = new TestAuthenticationProvider { AccessToken = "token-1" };
        await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");

        var order = await orderProcessor.PreparePurchase(TestCt);

        // the portal refuses the session the redemption goes by, while the person signs in again
        _portal.Enqueue(PurchaseRoute,
            new TestPortalServer.ErrorScript { Code = "unauthorized", Detail = "Unauthorized.", StatusCode = 401 });

        _portal.RequestRecorded = request => {
            if (request.Route == PurchaseRoute)
                authenticationProvider.AccessToken = "token-2";
        };

        await Assert.ThrowsExactlyAsync<ApiException>(() =>
            order.CompleteOrder(new PurchaseProof { Value = "purchase-token-xyz" }, TestCt));

        Assert.AreEqual("Bearer token-1", _portal.Requests.Single(x => x.Route == PurchaseRoute).Authorization);
        Assert.IsNotNull(authenticationProvider.UserId, "The session signed in since was signed out.");
    }

    // The order went by the session it was prepared with, where the same person signed out and in again while the
    // store's sheet was up: the portal refused the ended session, and the purchase waited for a Restore
    [TestMethod]
    public async Task An_order_redeems_by_the_buyers_new_session()
    {
        _portal.Enqueue(SignInRoute, SignInData("token-1"));
        using var authenticationProvider = CreateAuthenticationProvider();
        using var accountProvider = new PortalAccountProvider(authenticationProvider, new TestBillingProvider(),
            _portal.BaseUrl, PackageName);

        await SignInWithGoogle(authenticationProvider);
        var orderProcessor = accountProvider.Billing?.OrderProcessor
            ?? throw new InvalidOperationException("Billing must exist when a provider is given.");

        var order = await orderProcessor.PreparePurchase(TestCt);

        // the person signs out and in again while the store's sheet is up
        _portal.Enqueue(SignOutRoute, TestPortalServer.NoContent);
        _portal.Enqueue(SignInRoute, SignInData("token-2"));
        await authenticationProvider.SignOut(new TestUiContext(), TestCt);
        await SignInWithGoogle(authenticationProvider);
        _portal.Enqueue(PurchaseRoute, "provisioned");

        await order.CompleteOrder(new PurchaseProof { Value = "purchase-token-xyz" }, TestCt);

        Assert.AreEqual("Bearer token-2", _portal.Requests.Single(x => x.Route == PurchaseRoute).Authorization);
    }
}
