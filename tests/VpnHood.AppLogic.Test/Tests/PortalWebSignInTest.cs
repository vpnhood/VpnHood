using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Test;

namespace VpnHood.AppLogic.Test.Tests;

/// <summary>
/// The sign-in on a portal's own page, in a browser, which is one of the build's providers as Google's is: the app asks the
/// portal where the page is, takes its answer to its own question alone, and brings the ID token to the portal.
/// </summary>
[TestClass]
public class PortalWebSignInTest
{
    private const string SignInRoute = "POST /auth/sessions";
    private const string ProvidersRoute = "GET /auth/providers";
    private const string DeletionUrl = "https://falcon.example.com/signin/account/delete";
    private const string SignUpUrl = "https://falcon.example.com/signin/account/sign-up";
    private const string SignedInUrl = "https://falcon.example.com/signin/account/application-ready?client_id=app";
    private static readonly Guid UserId = Guid.Parse("c0ffee00-0000-4000-8000-000000000001");

    private readonly TestPortalServer _portal = new();
    private readonly TestOpenIdIssuer _issuer = new();
    private readonly string _storageFolder = Path.Combine(TestHelper.AssemblyWorkingPath, "portal", Guid.NewGuid().ToString("N"));

    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    [TestInitialize]
    public void Initialize()
    {
        Directory.CreateDirectory(_storageFolder);
        _portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken: false));
        _portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
    }

    [TestCleanup]
    public void Cleanup()
    {
        _portal.Dispose();
        _issuer.Dispose();
        Directory.Delete(_storageFolder, recursive: true);
    }

    [TestMethod]
    public async Task Person_signs_in_on_the_portals_page()
    {
        var uiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fa");
        try {
            var pageProvider = CreatePage(SayYes);
            using var accountProvider = CreateAccountProvider(pageProvider);
            await SignIn(accountProvider);
            Assert.AreEqual(UserId.ToString(), accountProvider.AuthenticationProvider.UserId);

            // the page is asked for the app, in its language, with a secret of this sign-in alone
            Assert.AreEqual(("app", "openid email", "fa"),
                (pageProvider.GetParameter("client_id"), pageProvider.GetParameter("scope"), pageProvider.GetParameter("ui_locales")));
            Assert.AreEqual(TestWebAuthenticationProvider.Callback, pageProvider.GetParameter("redirect_uri"));
            Assert.AreEqual(TestWebAuthenticationProvider.Callback, _issuer.LastTokenRequest["redirect_uri"]);
            Assert.DoesNotContain(_issuer.LastTokenRequest["code_verifier"], pageProvider.OpenedUri?.AbsoluteUri ?? "");

            // the portal gets the page's ID token, under the name it gave the page's sign-in
            var request = _portal.Requests.Single(x => x.Route == SignInRoute);
            Assert.AreEqual("openid", request.Body.GetProperty("provider").GetString());
            Assert.AreEqual(pageProvider.GetParameter("nonce"),
                TestOpenIdIssuer.ReadNonce(request.Body.GetProperty("idToken").GetString() ?? ""));
        }
        finally {
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }

    // each sign-in has secrets of its own
    [TestMethod]
    public async Task No_two_sign_ins_share_a_secret()
    {
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        await SignIn(accountProvider);
        var first = new[] { "state", "nonce", "code_challenge" }.Select(pageProvider.GetParameter).ToArray();
        Initialize();
        await SignIn(accountProvider);
        Assert.IsFalse(first.Intersect(new[] { "state", "nonce", "code_challenge" }.Select(pageProvider.GetParameter)).Any());
    }

    // The page is an extra: the app's own sign-in stays, with the build's identity provider and the form, and one list has them
    // with what the page adds.
    [TestMethod]
    [DataRow(true, "google,password,apple,openid")]
    [DataRow(false, "password,google,apple,openid", DisplayName = "The portal takes no Google of the build's own")]
    public async Task One_list_has_every_way_to_sign_in(bool isGoogleTaken, string expectedIds)
    {
        using var portal = new TestPortalServer();
        portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken));
        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        using var accountProvider = CreateAccountProvider([
            new TestAuthenticationExternalProvider("google-id-token"), CreatePage(SayYes)
        ], portal.BaseUrl);

        // what the build has by itself is known with no call, and the page is no part of it
        var authenticationProvider = accountProvider.AuthenticationProvider;
        CollectionAssert.AreEqual(new[] { AuthProviders.Google, AuthProviders.Password }, authenticationProvider.ProviderIds.ToArray());
        Assert.IsEmpty(portal.Requests);

        var signInMethods = await authenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual(expectedIds, FormatIds(signInMethods));
        Assert.IsFalse(signInMethods.Methods.Any(x => x.IsPageOpenedByUi));
        Assert.AreEqual(SignUpUrl, signInMethods.SignUpUrl?.AbsoluteUri);
        Assert.IsNull(portal.Requests.Single().Authorization);

        await SignInWithPassword(authenticationProvider);
        Assert.AreEqual(UserId.ToString(), authenticationProvider.UserId);
        Assert.AreEqual("secret", portal.Requests.Single(x => x.Route == SignInRoute).Body.GetProperty("password").GetString());
    }

    // "Sign in with Google" is one choice of a person's: the build's own sheet where the portal takes its token, which gets what
    // the portal says of the app there, else the page, which goes straight to Google
    [TestMethod]
    [DataRow(true, true, "google")]
    [DataRow(false, true, "openid")]
    [DataRow(true, false, "openid")]
    public async Task Same_choice_is_the_builds_own_or_the_pages(bool isGoogleTaken, bool hasGoogle, string expectedProviderId)
    {
        using var portal = new TestPortalServer();
        portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken));
        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token");
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(hasGoogle ? [googleProvider, pageProvider] : [pageProvider], portal.BaseUrl);
        await SignIn(accountProvider, AuthProviders.Google);

        Assert.AreEqual(expectedProviderId, portal.Requests.Single(x => x.Route == SignInRoute).Body.GetProperty("provider").GetString());
        if (expectedProviderId == "google") {
            Assert.AreEqual("google-client", googleProvider.LastSignInOptions?.ClientId);
            Assert.IsNull(pageProvider.OpenedUri);
        }
        else {
            Assert.AreEqual("google", pageProvider.GetParameter("idp_hint"));
            Assert.AreEqual(0, googleProvider.SignInCalls);
        }
    }

    // A shop's app has no client ID of Google's in its build: the shop tells one, for this app alone, and Google's own sheet shows
    // where it does. The token gets the print of a secret that the portal gets beside it.
    [TestMethod]
    public async Task Sheet_that_needs_a_client_shows_where_the_portal_tells_one()
    {
        using var portal = new TestPortalServer();
        foreach (var isGoogleTaken in new[] { false, true, true })
            portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken));

        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token") { NeedsClientId = true };
        using var accountProvider = CreateAccountProvider([googleProvider, CreatePage(SayYes)], portal.BaseUrl);
        var authenticationProvider = accountProvider.AuthenticationProvider;
        Assert.AreEqual(AuthProviders.Password, authenticationProvider.ProviderIds.Single());

        var byPage = await authenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual("password,google,apple,openid", FormatIds(byPage));
        Assert.IsTrue(byPage.Methods.Single(x => x.ProviderId == AuthProviders.Google).HasPage);
        Assert.AreEqual("?packageName=com.example.shop", portal.Requests.Single().Query);

        var bySheet = await authenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual("google,password,apple,openid", FormatIds(bySheet));
        Assert.IsFalse(bySheet.Methods.Single(x => x.ProviderId == AuthProviders.Google).HasPage);

        await SignIn(accountProvider, AuthProviders.Google);
        var body = portal.Requests.Single(x => x.Route == SignInRoute).Body;
        Assert.AreEqual("google-client", googleProvider.LastSignInOptions?.ClientId);
        var nonce = body.GetProperty("nonce").GetString() ?? "";
        Assert.AreEqual(64, nonce.Length);
        Assert.AreEqual(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(nonce))), googleProvider.LastSignInOptions?.Nonce);
    }

    // What Google or Apple don't know of the app is set up where nobody sees that it is wrong: the same press goes on at the page.
    // Whoever says no is asked nothing more.
    [TestMethod]
    [DataRow("the sheet fails", true, true)]
    [DataRow("the portal refuses the token", true, true)]
    [DataRow("the portal sends the person to the page", true, true)]
    [DataRow("the person says no", true, false)]
    [DataRow("the sheet fails", false, false, DisplayName = "The page has no Google")]
    public async Task Sheet_that_fails_goes_on_at_the_page(string what, bool hasPageGoogle, bool isOnPage)
    {
        using var portal = new TestPortalServer();
        portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken: true, pageProviderIds: hasPageGoogle ? ["google"] : []));
        if (what == "the portal refuses the token")
            portal.Enqueue(SignInRoute, new TestPortalServer.ErrorScript { Code = "invalid_id_token", Detail = "No.", StatusCode = 401 });
        if (what == "the portal sends the person to the page")
            portal.Enqueue(SignInRoute, new TestPortalServer.ErrorScript { Code = "web_sign_in_required", Detail = "No.", StatusCode = 403 });

        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token") {
            SignInException = what switch {
                "the sheet fails" => new AuthenticationException("Google doesn't know the app."),
                "the person says no" => new UserCanceledException("No."),
                _ => null
            }
        };

        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider([googleProvider, pageProvider], portal.BaseUrl);
        if (isOnPage) {
            await SignIn(accountProvider, AuthProviders.Google);
            Assert.AreEqual("google", pageProvider.GetParameter("idp_hint"));
            Assert.AreEqual(UserId.ToString(), accountProvider.AuthenticationProvider.UserId);
            Assert.AreEqual("openid", portal.Requests.Last(x => x.Route == SignInRoute).Body.GetProperty("provider").GetString());
        }
        else {
            var exception = await Assert.ThrowsAsync<Exception>(() => SignIn(accountProvider, AuthProviders.Google));
            Assert.AreEqual(googleProvider.SignInException, exception);
            Assert.IsNull(pageProvider.OpenedUri);
            Assert.IsNull(accountProvider.AuthenticationProvider.UserId);
        }
    }

    // an account's second factor comes after Google too, and the session is Google's all the same: the sign-out ends its sheet's
    [TestMethod]
    public async Task Second_factor_comes_after_a_provider()
    {
        using var portal = new TestPortalServer();
        portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken: true));
        portal.Enqueue(SignInRoute, new { challenge = new { token = "challenge-1", type = "totp" } });
        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        portal.Enqueue("DELETE /auth/sessions/current", TestPortalServer.NoContent);
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token");
        var appleProvider = new TestAuthenticationExternalProvider("apple-id-token", AuthProviders.Apple);
        using var accountProvider = CreateAccountProvider([googleProvider, appleProvider, CreatePage(SayYes)], portal.BaseUrl);
        var authenticationProvider = accountProvider.AuthenticationProvider;
        var first = await authenticationProvider.SignIn(new TestWindowUiContext(), new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
        Assert.AreEqual(SignInState.TotpRequired, first.State);
        Assert.IsNull(authenticationProvider.UserId);

        // the window's box for the code knows of no provider
        var second = await authenticationProvider.SignIn(uiContext: null,
            new SignInOptions { ProviderId = AuthProviders.Password, TwoFactorCode = "123456" }, TestCt);

        Assert.AreEqual(SignInState.SignedIn, second.State);
        Assert.AreEqual(UserId.ToString(), authenticationProvider.UserId);
        Assert.AreEqual("challenge-1", portal.Requests.Last(x => x.Route == SignInRoute).Body.GetProperty("challengeToken").GetString());
        await authenticationProvider.SignOut(new TestWindowUiContext(), TestCt);
        Assert.AreEqual((1, 0), (googleProvider.SignOutCalls, appleProvider.SignOutCalls));
    }

    // an iPhone's app may show no Google where there is no Apple: the page is asked for neither
    [TestMethod]
    public async Task Page_shows_no_provider_where_the_portal_names_none()
    {
        using var portal = new TestPortalServer();
        portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken: false, pageProviderIds: []));
        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider([pageProvider], portal.BaseUrl);
        await SignIn(accountProvider);
        Assert.AreEqual("none", pageProvider.GetParameter("idp_hint"));
    }

    // WHMCS has no such page and no such call: the app is as it was there, and deletes an account by itself.
    [TestMethod]
    public async Task Portal_without_a_page_changes_nothing()
    {
        using var portal = new TestPortalServer();
        using var accountProvider = CreateAccountProvider([
            new TestAuthenticationExternalProvider("google-id-token"), CreatePage(SayYes)
        ], portal.BaseUrl);

        var signInMethods = await accountProvider.AuthenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual("google,password", FormatIds(signInMethods));
        Assert.IsNull(signInMethods.SignUpUrl);
        Assert.IsNull(await accountProvider.GetDeletionUrl(TestCt));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => SignIn(accountProvider));

        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        await SignIn(accountProvider, AuthProviders.Google);
        Assert.AreEqual("google", portal.Requests.Single(x => x.Route == SignInRoute).Body.GetProperty("provider").GetString());
    }

    // An Android TV has no browser: its person makes an account on their phone, and types the password in the app.
    [TestMethod]
    public async Task Device_without_a_browser_still_says_where_an_account_is_made()
    {
        using var accountProvider = CreateAccountProvider(new TestWebAuthenticationProvider(SayYes) { HasBrowser = false });
        var signInMethods = await accountProvider.AuthenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual("password", FormatIds(signInMethods));
        Assert.AreEqual(SignUpUrl, signInMethods.SignUpUrl?.AbsoluteUri);

        Initialize(); // the portal answers once more
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => SignIn(accountProvider));
    }

    // The app's own buttons lead straight on: to Google, or to where an account is made.
    [TestMethod]
    [DataRow("openid", false, null, null)]
    [DataRow("google", false, "google", "select_account")]
    [DataRow("openid", true, null, "create")]
    public async Task Page_opens_where_the_button_says(string providerId, bool isSignUp, string? hint, string? prompt)
    {
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        await accountProvider.AuthenticationProvider.SignIn(new TestWindowUiContext(),
            new SignInOptions { ProviderId = providerId, IsSignUp = isSignUp }, TestCt);

        Assert.AreEqual((hint, prompt), (pageProvider.GetParameter("idp_hint"), pageProvider.GetParameter("prompt")));
    }

    // A phone may end the app while its person reads the mail with the page's code. The next process gets the page's answer, and
    // completes the sign-in as the app next asks who is signed in.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Sign_in_goes_on_in_the_next_process(bool isAnswerFirst)
    {
        var answer = await LeavePageOpen();
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        var authenticationProvider = accountProvider.AuthenticationProvider;
        if (!isAnswerFirst)
            Assert.IsNull(await authenticationProvider.GetSession(TestCt));

        pageProvider.LateAnswer = answer;
        Assert.IsNull(authenticationProvider.UserId);
        var session = await authenticationProvider.GetSession(TestCt);
        Assert.AreEqual(UserId.ToString(), session?.UserId);
        Assert.AreEqual(UserId.ToString(), authenticationProvider.UserId);
        Assert.IsFalse(HasStoredSignIn());

        // once: the answer sent again finds no sign-in
        authenticationProvider.InvalidateAccessToken(session?.AccessToken ?? "");
        pageProvider.LateAnswer = answer;
        Assert.IsNull(await authenticationProvider.GetSession(TestCt));
    }

    // The person came back without the page's answer, and began another sign-in, or signed out. A page that is still open in the
    // browser would sign its own account in over theirs, or after them, whenever they get to it: in this process, or in one after
    // it, which knows of none of this.
    [TestMethod]
    [DataRow("signed in")]
    [DataRow("signed in and out")]
    [DataRow("signed out")]
    [DataRow("signed out after the answer")]
    [DataRow("failed to sign in")]
    public async Task Page_that_was_left_open_signs_nobody_in_later(string what)
    {
        var answer = await LeavePageOpen();
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        var authenticationProvider = accountProvider.AuthenticationProvider;
        if (what == "signed out after the answer")
            pageProvider.LateAnswer = answer;

        if (what == "failed to sign in")
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => SignInWithPassword(authenticationProvider, password: ""));
        else if (what is "signed in" or "signed in and out")
            await SignInWithPassword(authenticationProvider);

        if (what is "signed in and out" or "signed out" or "signed out after the answer")
            await authenticationProvider.SignOut(uiContext: null, TestCt);

        pageProvider.LateAnswer = answer;
        var session = await authenticationProvider.GetSession(TestCt);

        var nextPageProvider = CreatePage(SayYes);
        using var nextAccountProvider = CreateAccountProvider(nextPageProvider);
        nextPageProvider.LateAnswer = answer;
        var nextSession = await nextAccountProvider.AuthenticationProvider.GetSession(TestCt);

        var userId = what == "signed in" ? UserId.ToString() : null;
        Assert.AreEqual((userId, userId), (session?.UserId, nextSession?.UserId));
        Assert.HasCount(what is "signed in" or "signed in and out" ? 1 : 0, _portal.Requests.Where(x => x.Route == SignInRoute));
    }

    // A sign-in that was given up may end after the next one began: what the next one keeps for another process stays.
    [TestMethod]
    public async Task Sign_in_that_ends_late_leaves_what_the_next_one_keeps()
    {
        using var pageProvider = CreatePage(SayYes);
        var options = new ExternalSignInOptions {
            ProviderId = AuthProviders.OpenId, Issuer = _issuer.Issuer, ClientId = "app", OpenPage = _ => { }
        };

        var firstGate = pageProvider.PageGate = new TaskCompletionSource();
        var first = pageProvider.SignIn(new TestWindowUiContext(), options, TestCt);
        await pageProvider.PageHeld.Task.WaitAsync(TestCt);

        var nextGate = pageProvider.PageGate = new TaskCompletionSource();
        pageProvider.PageHeld = new TaskCompletionSource();
        var next = pageProvider.SignIn(new TestWindowUiContext(), options, TestCt);
        await pageProvider.PageHeld.Task.WaitAsync(TestCt);

        firstGate.SetResult();
        await first;
        Assert.IsTrue(HasStoredSignIn());

        nextGate.SetResult();
        await next;
        Assert.IsFalse(HasStoredSignIn());
    }

    // The page's answer may never come: what the process before kept for it goes, once it is too old to be good.
    [TestMethod]
    [DataRow(31, false)]
    [DataRow(29, true)]
    public async Task What_an_open_page_left_goes_once_it_is_too_old(int minutes, bool isKept)
    {
        await LeavePageOpen();
        AgeStoredSignIn(TimeSpan.FromMinutes(minutes));
        using var accountProvider = CreateAccountProvider(CreatePage(SayYes));
        Assert.IsNull(await accountProvider.AuthenticationProvider.GetSession(TestCt));
        Assert.AreEqual(isKept, HasStoredSignIn());
    }

    // Anybody can open the app's address with anything in it: an answer that is none of the sign-in's changes nothing.
    [TestMethod]
    [DataRow("another state")]
    [DataRow("no state")]
    [DataRow("too late")]
    public async Task Late_answer_of_another_is_nobodys(string what)
    {
        var answer = await LeavePageOpen();
        if (what == "too late")
            AgeStoredSignIn(TimeSpan.FromMinutes(31));

        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        pageProvider.LateAnswer = what switch {
            "another state" => new Uri($"{TestWebAuthenticationProvider.Callback}?code=a-code&state=another"),
            "no state" => new Uri($"{TestWebAuthenticationProvider.Callback}?code=a-code"),
            _ => answer
        };

        Assert.IsNull(await accountProvider.AuthenticationProvider.GetSession(TestCt));
        Assert.IsFalse(_portal.Requests.Any(x => x.Route == SignInRoute));

        // what is too late is no good any more; the others leave the sign-in as it was
        Assert.AreEqual(what != "too late", HasStoredSignIn());
        if (what == "too late")
            return;

        pageProvider.LateAnswer = answer;
        Assert.IsNotNull(await accountProvider.AuthenticationProvider.GetSession(TestCt));
    }

    // whoever reads who is signed in, as the app does all along, never waits for a person who is on the page
    [TestMethod]
    public async Task Reader_never_waits_for_a_sign_in_that_goes_on()
    {
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token") { SignInGate = new TaskCompletionSource() };
        using var portal = new TestPortalServer();
        using var accountProvider = CreateAccountProvider([googleProvider], portal.BaseUrl);
        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        var signIn = SignIn(accountProvider, AuthProviders.Google);
        await googleProvider.SignInHeld.Task.WaitAsync(TestCt);
        Assert.IsNull(await accountProvider.AuthenticationProvider.GetSession(TestCt).WaitAsync(TimeSpan.FromSeconds(5), TestCt));

        googleProvider.SignInGate.SetResult();
        await signIn;
        Assert.IsNotNull(await accountProvider.AuthenticationProvider.GetSession(TestCt));
    }

    // the portal may take long to say which ways in there are, and nobody else waits for that
    [TestMethod]
    public async Task Sign_out_never_waits_while_a_sign_in_asks_the_portal()
    {
        using var portal = new TestPortalServer();
        var isAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken: false), delay: TimeSpan.FromSeconds(3));
        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        portal.RequestRecorded = _ => isAsked.TrySetResult();

        using var accountProvider = CreateAccountProvider([CreatePage(SayYes)], portal.BaseUrl);
        var signIn = SignIn(accountProvider);
        await isAsked.Task.WaitAsync(TestCt);
        await accountProvider.AuthenticationProvider.SignOut(uiContext: null, TestCt);
        Assert.IsFalse(signIn.IsCompleted);

        await signIn;
        Assert.AreEqual(UserId.ToString(), accountProvider.AuthenticationProvider.UserId);
    }

    // A TV has no browser for the page. Its person's phone, which shows the TV's own UI, opens the page in the phone's browser. That
    // brings the TV a question of the page's first, and at last that it is back, never an answer: the TV gets that from the issuer.
    [TestMethod]
    [DataRow("openid", null)]
    [DataRow("google", "google", DisplayName = "Also where the TV has a sheet of Google's by itself")]
    public async Task TV_is_signed_in_with_its_phones_browser(string providerId, string? hint)
    {
        using var portal = CreateDevicePortal(isGoogleTaken: true);
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var accountProvider = CreateAccountProvider([googleProvider], portal.BaseUrl);
        var authenticationProvider = accountProvider.AuthenticationProvider;
        var pageUrl = await OpenPageOnPhone(authenticationProvider, providerId);
        var parameters = HttpUtility.ParseQueryString(pageUrl.Query);
        Assert.AreEqual((_issuer.DeviceRedirectUrl, "192.168.1.23:51234", hint),
            (parameters["redirect_uri"], parameters["device"], parameters["idp_hint"]));

        // the browser goes on with the answer to the very page that it came from
        var answered = await SignInOnPhone(authenticationProvider, $"?state={GetState(pageUrl)}&challenge={_issuer.CreateDeviceChallenge(pageUrl)}");
        Assert.AreEqual(SignInState.PageRequired, answered.State);
        Assert.StartsWith($"{pageUrl.AbsoluteUri}&device_proof=", answered.PageUrl?.AbsoluteUri ?? "");
        Assert.AreEqual("a proof/+=", HttpUtility.ParseQueryString(answered.PageUrl?.Query ?? "")["device_proof"]);

        _issuer.KeepDeviceCode(pageUrl);
        Assert.AreEqual(SignInState.SignedIn, (await SignInOnPhone(authenticationProvider, $"?state={GetState(pageUrl)}")).State);
        Assert.AreEqual(UserId.ToString(), authenticationProvider.UserId);
        Assert.AreEqual("openid", portal.Requests.Single(x => x.Route == SignInRoute).Body.GetProperty("provider").GetString());
        Assert.AreEqual((GetState(pageUrl), _issuer.DeviceRedirectUrl), (_issuer.LastTokenRequest["code"], _issuer.LastTokenRequest["redirect_uri"]));
        Assert.DoesNotContain(_issuer.LastTokenRequest["code_verifier"], pageUrl.AbsoluteUri);
        Assert.AreEqual(0, googleProvider.SignInCalls);

        // once: the browser that comes back again finds no sign-in
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SignInOnPhone(authenticationProvider, $"?state={GetState(pageUrl)}"));
    }

    // Whoever says no on the page is back at the TV's own with nobody signed in, and that is no error to tell them about, as any other
    // refusal is
    [TestMethod]
    [DataRow(null, typeof(UserCanceledException))]
    [DataRow("invalid_client", typeof(AuthenticationException))]
    public async Task Person_who_says_no_on_the_phone_signs_nobody_in(string? tokenError, Type exceptionType)
    {
        _issuer.TokenError = tokenError;
        using var portal = CreateDevicePortal();
        using var accountProvider = CreateAccountProvider([], portal.BaseUrl);
        var pageUrl = await OpenPageOnPhone(accountProvider.AuthenticationProvider);
        var exception = await Assert.ThrowsAsync<Exception>(() =>
            SignInOnPhone(accountProvider.AuthenticationProvider, $"?state={GetState(pageUrl)}"));

        Assert.IsInstanceOfType(exception, exceptionType);
        Assert.IsNull(accountProvider.AuthenticationProvider.UserId);
        Assert.IsFalse(portal.Requests.Any(x => x.Route == SignInRoute));
    }

    // The page's own address has the sign-in's word too, and is none that the browser came back to: whoever asks by it waits for the
    // person, who isn't done yet
    [TestMethod]
    public async Task Page_itself_is_no_return()
    {
        using var portal = CreateDevicePortal();
        using var authenticationProvider = CreateAuthenticationProvider(portal.BaseUrl, []);
        var pageUrl = await OpenPageOnPhone(authenticationProvider);
        Assert.AreEqual(SignInState.PageRequired, (await authenticationProvider.SignIn(uiContext: null, PageIsOpen(pageUrl), TestCt)).State);

        _issuer.KeepDeviceCode(pageUrl);
        Assert.AreEqual(SignInState.SignedIn, (await SignInOnPhone(authenticationProvider, $"?state={GetState(pageUrl)}")).State);
    }

    // a sign-out ends the sign-in that the issuer is asked for just then, and waits for no answer
    [TestMethod]
    public async Task Sign_out_never_waits_for_the_answer_to_the_page()
    {
        _issuer.ProofGate = new TaskCompletionSource();
        using var portal = CreateDevicePortal();
        using var accountProvider = CreateAccountProvider([], portal.BaseUrl);
        var pageUrl = await OpenPageOnPhone(accountProvider.AuthenticationProvider);
        var answer = SignInOnPhone(accountProvider.AuthenticationProvider, $"?state={GetState(pageUrl)}&challenge={_issuer.CreateDeviceChallenge(pageUrl)}");
        await _issuer.ProofHeld.Task.WaitAsync(TestCt);
        await accountProvider.AuthenticationProvider.SignOut(uiContext: null, TestCt).WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        await Assert.ThrowsAsync<OperationCanceledException>(() => answer);
        _issuer.ProofGate.SetResult();
    }

    // the TV brings its secret to the issuer alone, whatever the portal calls the address for that
    [TestMethod]
    public async Task Address_of_another_issuer_gets_nothing()
    {
        using var portal = CreateDevicePortal(isGoogleTaken: false, "https://evil.example.com/connect/device");
        using var accountProvider = CreateAccountProvider([], portal.BaseUrl);
        await Assert.ThrowsExactlyAsync<AuthenticationException>(() => OpenPageOnPhone(accountProvider.AuthenticationProvider));
    }

    // Anybody may lead the phone's browser to the TV with anything in the address: what is none of the sign-in's ends nothing. Nor
    // does a question that the page never asked get an answer.
    [TestMethod]
    [DataRow("?state=another", typeof(InvalidOperationException))]
    [DataRow("", typeof(InvalidOperationException))]
    [DataRow("?state={state}&challenge=another", typeof(AuthenticationException))]
    public async Task Return_of_another_sign_in_ends_nothing(string query, Type exceptionType)
    {
        using var portal = CreateDevicePortal();
        using var accountProvider = CreateAccountProvider([], portal.BaseUrl);
        var pageUrl = await OpenPageOnPhone(accountProvider.AuthenticationProvider);
        var exception = await Assert.ThrowsAsync<Exception>(() =>
            SignInOnPhone(accountProvider.AuthenticationProvider, query.Replace("{state}", GetState(pageUrl))));

        Assert.IsInstanceOfType(exception, exceptionType);
        _issuer.KeepDeviceCode(pageUrl);
        Assert.AreEqual(SignInState.SignedIn,
            (await SignInOnPhone(accountProvider.AuthenticationProvider, $"?state={GetState(pageUrl)}")).State);
    }

    // The phone is offered every way of the page's, in its own browser, and the TV's own beside them, which opens on the TV: Google
    // alone where the page has no way back to a TV.
    [TestMethod]
    [DataRow(true, "password", "google,apple,openid")]
    [DataRow(false, "google,password", "")]
    public async Task Phone_is_offered_the_pages_ways_in_its_own_browser(bool hasDevicePage, string expectedOnTv, string expectedOnPhone)
    {
        using var portal = CreateDevicePortal(isGoogleTaken: true, hasDevicePage ? _issuer.DeviceRedirectUrl : null);
        var googleProvider = new TestAuthenticationExternalProvider("google-id-token");
        using var accountProvider = CreateAccountProvider([googleProvider], portal.BaseUrl);
        var signInMethods = await accountProvider.AuthenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual("google,password", FormatIds(signInMethods));

        var remoteMethods = signInMethods.RemoteMethods.ToLookup(x => x.IsPageOpenedByUi, x => x.ProviderId);
        Assert.AreEqual((expectedOnTv, expectedOnPhone), (string.Join(',', remoteMethods[false]), string.Join(',', remoteMethods[true])));

        if (hasDevicePage)
            return;

        await accountProvider.AuthenticationProvider.SignIn(new TestWindowUiContext(), OnPhone(AuthProviders.Google), TestCt);
        Assert.AreEqual(1, googleProvider.SignInCalls);
    }

    // On a computer the window opens the page in any browser, and the page answers at a port of the computer's own.
    [TestMethod]
    public async Task Computers_browser_brings_the_answer_to_the_app()
    {
        using var authenticationProvider = CreateComputersProvider();
        var signInMethods = await authenticationProvider.GetSignInMethods(TestCt);
        Assert.AreEqual("password,google,apple,openid", FormatIds(signInMethods));

        // the page answers on this computer: a paired phone's UI is offered the form alone
        Assert.AreEqual("password", string.Join(',', signInMethods.RemoteMethods.Select(x => x.ProviderId)));

        Initialize(); // the portal answers once more
        var pageUrl = await OpenPage(authenticationProvider);
        var callbackUrl = HttpUtility.ParseQueryString(pageUrl.Query)["redirect_uri"] ?? "";
        Assert.MatchesRegex(@"^http://127\.0\.0\.1:\d+/signed-in$", callbackUrl);

        // nobody has answered yet: the window is told so, and asks again
        var waiting = await authenticationProvider.SignIn(uiContext: null, PageIsOpen(pageUrl), TestCt);
        Assert.AreEqual(SignInState.PageRequired, waiting.State);
        Assert.AreEqual(pageUrl, waiting.PageUrl);

        // whatever else calls there finds nothing, and ends nothing
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        foreach (var address in new[] {
                     $"{callbackUrl}?code=a-code&state=another", callbackUrl, callbackUrl.Replace("/signed-in", "/favicon.ico"),
                     callbackUrl.Replace("/signed-in", $"/?{SayYes(pageUrl)}")
                 }) {
            using var response = await browser.GetAsync(address, TestCt);
            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode, address);
        }

        var signIn = authenticationProvider.SignIn(uiContext: null, PageIsOpen(pageUrl), TestCt);
        using (var answered = await browser.GetAsync($"{callbackUrl}?{SayYes(pageUrl)}", TestCt)) {
            // the browser goes on to the portal's page that sends its person back to the app
            Assert.AreEqual(HttpStatusCode.Found, answered.StatusCode);
            Assert.AreEqual(SignedInUrl, answered.Headers.Location?.AbsoluteUri);
        }

        Assert.AreEqual(SignInState.SignedIn, (await signIn).State);
        Assert.AreEqual(UserId.ToString(), authenticationProvider.UserId);
        Assert.AreEqual(callbackUrl, _issuer.LastTokenRequest["redirect_uri"]);

        Assert.IsFalse(await IsAnswerTaken($"{callbackUrl}?{SayYes(pageUrl)}"));
    }

    // The person gave it up in the app, began another one, or signed in another way, or tried to: the page before answers nobody,
    // and whoever waited for it hears so, and takes nothing of the next one's.
    [TestMethod]
    [DataRow("canceled")]
    [DataRow("another page")]
    [DataRow("another way")]
    [DataRow("another way that failed")]
    public async Task Computers_page_that_was_given_up_answers_nobody(string what)
    {
        using var authenticationProvider = CreateComputersProvider();
        var pageUrl = await OpenPage(authenticationProvider);
        if (what == "canceled") {
            using var cts = new CancellationTokenSource();
            var signIn = authenticationProvider.SignIn(uiContext: null, PageIsOpen(pageUrl), cts.Token);
            await cts.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => signIn);
        }
        else if (what == "another page") {
            Initialize();
            var nextPageUrl = await OpenPage(authenticationProvider);
            using var nextBrowser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            (await nextBrowser.GetAsync($"{GetCallbackUrl(nextPageUrl)}?{SayYes(nextPageUrl)}", TestCt)).Dispose();
        }
        else if (what == "another way that failed")
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => SignInWithPassword(authenticationProvider, password: ""));
        else
            await SignInWithPassword(authenticationProvider);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            authenticationProvider.SignIn(uiContext: null, PageIsOpen(pageUrl), TestCt));

        Assert.IsFalse(await IsAnswerTaken($"{GetCallbackUrl(pageUrl)}?{SayYes(pageUrl)}"));
        Assert.AreEqual(what == "another way" ? UserId.ToString() : null, authenticationProvider.UserId);
    }

    // A browser that is gone before it has its page has brought the answer all the same.
    [TestMethod]
    public async Task Computers_browser_that_leaves_at_once_has_answered()
    {
        using var authenticationProvider = CreateComputersProvider();
        var pageUrl = await OpenPage(authenticationProvider);
        var callbackUrl = new Uri($"{GetCallbackUrl(pageUrl)}?{SayYes(pageUrl)}");
        using (var client = new TcpClient()) {
            await client.ConnectAsync(IPAddress.Loopback, callbackUrl.Port, TestCt);
            client.LingerState = new LingerOption(true, 0); // gone at once, with whatever is still on its way
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"GET {callbackUrl.PathAndQuery} HTTP/1.1\r\n\r\n"), TestCt);
            await Task.Delay(200, TestCt);
        }

        Assert.AreEqual(SignInState.SignedIn, (await authenticationProvider.SignIn(uiContext: null, PageIsOpen(pageUrl), TestCt)).State);
    }

    // The issuer's document may send nobody anywhere but over https. The issuer here is this machine, which is let off.
    [TestMethod]
    [DataRow("http://evil.example.com/authorize", null)]
    [DataRow("file:///authorize", null)]
    [DataRow(null, "http://evil.example.com/token")]
    public async Task Address_that_is_not_https_is_never_opened(string? page, string? tokenEndpoint)
    {
        _issuer.OtherPage = page;
        _issuer.OtherTokenEndpoint = tokenEndpoint;
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        await Assert.ThrowsAsync<AuthenticationException>(() => SignIn(accountProvider));
        Assert.IsNull(pageProvider.OpenedUri);
    }

    // a page whose address has a query of its own keeps it, as those of a provider with several sign-in policies do
    [TestMethod]
    public async Task Page_keeps_the_query_of_its_own()
    {
        _issuer.OtherPage = $"{_issuer.Issuer}/connect/authorize?p=policy";
        var pageProvider = CreatePage(SayYes);
        using var accountProvider = CreateAccountProvider(pageProvider);
        await SignIn(accountProvider);
        Assert.AreEqual(("policy", "app"), (pageProvider.GetParameter("p"), pageProvider.GetParameter("client_id")));
    }

    // Another app may have opened the page, or claimed this one's address: its answer is none of this sign-in's.
    [TestMethod]
    [DataRow("state")]
    [DataRow("issuer")]
    [DataRow("nonce")]
    [DataRow("discovery")]
    [DataRow("code")]
    public async Task Answer_of_another_sign_in_is_refused(string what)
    {
        if (what == "nonce")
            _issuer.OtherNonce = "another";

        if (what == "discovery")
            _issuer.OtherIssuer = "https://evil.example.com/";

        var pageProvider = CreatePage(page => what switch {
            "state" => SayYes(page, state: "another"),
            "issuer" => SayYes(page, issuer: "https://evil.example.com/"),
            "code" => SayYes(new Uri(page.AbsoluteUri.Replace("code_challenge=", "code_challenge=x"))),
            _ => SayYes(page)
        });

        using var accountProvider = CreateAccountProvider(pageProvider);
        await Assert.ThrowsAsync<AuthenticationException>(() => SignIn(accountProvider));
        Assert.IsNull(accountProvider.AuthenticationProvider.UserId);
        Assert.IsFalse(_portal.Requests.Any(x => x.Route == SignInRoute));

        // the device's browser is told what no answer of this sign-in is, so whatever opens the app's address leaves its page
        if (what is "state" or "code")
            Assert.AreEqual(what == "code", pageProvider.IsAnswerTaken);
    }

    // The person says no on the page: that is no error to tell them about.
    [TestMethod]
    public async Task Person_who_says_no_is_not_signed_in()
    {
        using var accountProvider = CreateAccountProvider(CreatePage(page =>
            $"error=access_denied&state={GetState(page)}&iss={Uri.EscapeDataString(_issuer.Issuer)}"));

        await Assert.ThrowsAsync<UserCanceledException>(() => SignIn(accountProvider));
        Assert.IsNull(accountProvider.AuthenticationProvider.UserId);
    }

    [TestMethod]
    public async Task Account_is_deleted_on_the_portals_page()
    {
        using var accountProvider = CreateAccountProvider(CreatePage(SayYes));
        Assert.AreEqual(DeletionUrl, (await accountProvider.GetDeletionUrl(TestCt))?.AbsoluteUri);
        Assert.IsNull(_portal.Requests.Single(x => x.Route == ProvidersRoute).Authorization);
    }

    // The app opens the page and ends, as where the system needs its memory; what the page answers, for the next process.
    private async Task<Uri> LeavePageOpen()
    {
        var signInFile = "";
        var signInText = "";
        var pageProvider = CreatePage(page => {
            signInFile = Directory.EnumerateFiles(_storageFolder, "webSignIn.json", SearchOption.AllDirectories).Single();
            signInText = File.ReadAllText(signInFile);
            throw new OperationCanceledException(page.AbsoluteUri);
        });

        using var accountProvider = CreateAccountProvider(pageProvider);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SignIn(accountProvider));
        Assert.IsFalse(HasStoredSignIn());

        // a process that ends cleans nothing up
        await File.WriteAllTextAsync(signInFile, signInText, TestCt);
        return new Uri($"{TestWebAuthenticationProvider.Callback}?{SayYes(pageProvider.OpenedUri ?? throw new InvalidOperationException("No page was opened."))}");
    }

    // a portal whose page has a way back to a TV
    private TestPortalServer CreateDevicePortal(bool isGoogleTaken = false)
    {
        return CreateDevicePortal(isGoogleTaken, _issuer.DeviceRedirectUrl);
    }

    private TestPortalServer CreateDevicePortal(bool isGoogleTaken, string? deviceRedirectUrl)
    {
        var portal = new TestPortalServer();
        for (var i = 0; i < 2; i++)
            portal.Enqueue(ProvidersRoute, CreateProviders(isGoogleTaken, deviceRedirectUrl));

        portal.Enqueue(SignInRoute, new { accessToken = "session-token-1", userId = UserId.ToString() });
        return portal;
    }

    // what the TV's web host adds for a browser of another device
    private static SignInOptions OnPhone(string providerId, string? returnQuery = null)
    {
        var uiUrl = new Uri("http://192.168.1.23:51234/");
        return new SignInOptions {
            ProviderId = providerId,
            ReturnUrl = uiUrl,
            PageUrl = returnQuery != null ? new Uri(uiUrl, $"/sign-in-return{returnQuery}") : null
        };
    }

    private async Task<Uri> OpenPageOnPhone(IAuthenticationProvider authenticationProvider, string providerId = AuthProviders.OpenId)
    {
        var result = await authenticationProvider.SignIn(uiContext: null, OnPhone(providerId), TestCt);
        Assert.AreEqual(SignInState.PageRequired, result.State);
        return result.PageUrl ?? throw new InvalidOperationException("The phone gets no page to open.");
    }

    // the phone's browser is back, with this in its address
    private Task<SignInResult> SignInOnPhone(IAuthenticationProvider authenticationProvider, string returnQuery)
    {
        return authenticationProvider.SignIn(uiContext: null, OnPhone(AuthProviders.OpenId, returnQuery), TestCt);
    }

    // the call that goes on with the sign-in of an open page
    private static SignInOptions PageIsOpen(Uri pageUrl)
    {
        return new SignInOptions { ProviderId = AuthProviders.OpenId, PageUrl = pageUrl };
    }

    private static string GetCallbackUrl(Uri pageUrl)
    {
        return HttpUtility.ParseQueryString(pageUrl.Query)["redirect_uri"] ?? throw new InvalidOperationException("The page leads nowhere.");
    }

    // Whether what the browser brings to an address of the computer is taken there. Nothing listens at one that is over, or
    // another test's server by now, which has no such page
    private async Task<bool> IsAnswerTaken(string url)
    {
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        try {
            using var response = await browser.GetAsync(url, TestCt);
            return response.StatusCode == HttpStatusCode.Found;
        }
        catch (HttpRequestException) {
            return false;
        }
    }

    private bool HasStoredSignIn()
    {
        return Directory.EnumerateFiles(_storageFolder, "webSignIn*", SearchOption.AllDirectories).Any();
    }

    private void AgeStoredSignIn(TimeSpan age)
    {
        var file = Directory.EnumerateFiles(_storageFolder, "webSignIn.json", SearchOption.AllDirectories).Single();
        var signIn = JsonNode.Parse(File.ReadAllText(file)) ?? throw new InvalidOperationException("The sign-in is not kept.");
        signIn["StartTime"] = DateTime.UtcNow - age;
        File.WriteAllText(file, signIn.ToJsonString());
    }

    // The app of a computer, whose window opens the page in the person's browser.
    private PortalAuthenticationProvider CreateComputersProvider()
    {
        return CreateAuthenticationProvider(_portal.BaseUrl, [new DesktopWebAuthenticationProvider()]);
    }

    // one that waits for a page no longer than a test can
    private PortalAuthenticationProvider CreateAuthenticationProvider(Uri portalBaseUrl, IReadOnlyList<IAuthenticationExternalProvider> providers)
    {
        return new PortalAuthenticationProvider(new Storage(new FileSystemStorageProvider(), _storageFolder), portalBaseUrl,
            "com.example.shop", providers) { PageWaitTimeout = TimeSpan.FromMilliseconds(300) };
    }

    private async Task<Uri> OpenPage(PortalAuthenticationProvider authenticationProvider)
    {
        var result = await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.OpenId }, TestCt);
        Assert.AreEqual(SignInState.PageRequired, result.State);
        return result.PageUrl ?? throw new InvalidOperationException("The window gets no page to open.");
    }

    // the page on a phone, whose app keeps the sign-in while it is open
    private TestWebAuthenticationProvider CreatePage(Func<Uri, string> answerPage)
    {
        return new TestWebAuthenticationProvider(answerPage, new Storage(new FileSystemStorageProvider(), _storageFolder));
    }

    private PortalAccountProvider CreateAccountProvider(TestWebAuthenticationProvider pageProvider)
    {
        return CreateAccountProvider([pageProvider], _portal.BaseUrl);
    }

    private PortalAccountProvider CreateAccountProvider(IReadOnlyList<IAuthenticationExternalProvider> providers, Uri portalBaseUrl)
    {
        var accountProvider = PortalAccountProvider.Create(new PortalAccountOptions {
            PortalBaseUrl = portalBaseUrl,
            PackageName = "com.example.shop",
            Storage = new Storage(new FileSystemStorageProvider(), _storageFolder),
            AuthenticationExternalProviders = providers
        });

        return accountProvider ?? throw new InvalidOperationException("The build has a portal.");
    }

    private Task SignIn(PortalAccountProvider accountProvider, string providerId = AuthProviders.OpenId)
    {
        return accountProvider.AuthenticationProvider.SignIn(new TestWindowUiContext(), new SignInOptions { ProviderId = providerId }, TestCt);
    }

    private Task SignInWithPassword(IAuthenticationProvider authenticationProvider, string password = "secret")
    {
        return authenticationProvider.SignIn(uiContext: null,
            new SignInOptions { ProviderId = AuthProviders.Password, UserName = "someone@example.com", Password = password }, TestCt);
    }

    // what the portal says of its ways in; "google" among them for the build's own
    private object CreateProviders(bool isGoogleTaken, string? deviceRedirectUrl = null, IReadOnlyList<string>? pageProviderIds = null)
    {
        var providers = new List<object> {
            new {
                id = "openid", issuer = _issuer.Issuer, clientId = "app", scope = "openid email",
                identityProviders = pageProviderIds ?? ["google", "apple"], signedInUrl = SignedInUrl,
                deviceRedirectUrl
            },
            new { id = "password" }
        };

        if (isGoogleTaken)
            providers.Add(new { id = "google", clientId = "google-client" });

        return new { providers, signUpUrl = SignUpUrl, accountDeletionUrl = DeletionUrl };
    }

    private static string FormatIds(SignInMethods signInMethods)
    {
        return string.Join(',', signInMethods.Methods.Select(x => x.ProviderId));
    }

    private string SayYes(Uri page)
    {
        return SayYes(page, state: null);
    }

    private string SayYes(Uri page, string? state = null, string? issuer = null)
    {
        return $"code={_issuer.CreateCode(page)}&state={state ?? GetState(page)}&iss={Uri.EscapeDataString(issuer ?? _issuer.Issuer)}";
    }

    private static string? GetState(Uri page)
    {
        return HttpUtility.ParseQueryString(page.Query)["state"];
    }
}
