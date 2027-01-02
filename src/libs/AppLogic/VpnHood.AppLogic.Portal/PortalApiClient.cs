using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// The typed stub of the Portal REST API: one method per operation the app calls, named after
/// the operationIds in the portal's openapi.json, so callers never see a path,
/// a verb or a wire shape. Operations meant for an operator rather than an app — /system/status
/// is the only one — have no method here; the app never probes what it is already talking to.
/// All transport comes from the shared ApiClientBase —
/// including failures: the portal's problem+json is recognized there and arrives
/// as the standard ApiException, machine code in Data["Code"]. What the Portal
/// does differently fits in the constructor and one override: resources append
/// to an endpoint script (PATH_INFO), and the wire is camelCase.
/// </summary>
internal class PortalApiClient : ApiClientBase
{
    /// <summary>
    /// The major version every path below hangs off, added to the base address once so the paths
    /// stay bare. A published app can never be force-updated, so when this API has to change
    /// incompatibly the portal serves /v2 beside /v1 and installed apps keep working untouched —
    /// which is why the segment lives in code, not in configuration: which contract a build speaks
    /// is a fact about the build. It tracks the major of the portal's own contract version.
    /// </summary>
    private const string ApiVersion = "v1";

    private readonly IAuthenticationProvider? _authenticationProvider;
    private readonly string? _accessToken;

    /// <param name="httpClient">The HTTP client used to make requests to the portal API.</param>
    /// <param name="authenticationProvider">
    /// Attaches the session credential to every call made through this instance, and invalidates it
    /// when the portal refuses it. Omit it for the resources that take no session — sign-in and the
    /// product catalog — so a 401 from wrong credentials can never be mistaken for a dead session.
    /// </param>
    public PortalApiClient(HttpClient httpClient, IAuthenticationProvider? authenticationProvider = null)
        : base(httpClient)
    {
        _authenticationProvider = authenticationProvider;
        // api.php is an endpoint script that resources append to (PATH_INFO); Uri
        // combining only appends when the base ends with a slash, so normalize it
        // here once and keep every path below bare-relative.
        var baseAddress = httpClient.BaseAddress
            ?? throw new InvalidOperationException("The portal base address has not been set.");
        DefaultBaseAddress = new Uri($"{baseAddress.AbsoluteUri.TrimEnd('/')}/{ApiVersion}/");
        Logger = VhLogger.Instance;
    }

    /// <summary>
    /// Creates a client of one session: every call carries that session's credential, whatever session is current by
    /// the time it is sent.
    /// </summary>
    /// <param name="httpClient">The HTTP client used to make requests to the portal API.</param>
    /// <param name="accessToken">The session's credential.</param>
    /// <remarks>
    /// A refusal invalidates nothing: the session is ending, as at a sign-out, whose revokes must not reach a session
    /// signed in meanwhile, nor ask for one where the portal refused the first.
    /// </remarks>
    public PortalApiClient(HttpClient httpClient, string accessToken)
        : this(httpClient)
    {
        _accessToken = accessToken;
    }

    /// <summary>
    /// Creates a client of one session that goes on, as a purchase's order or a restore key's enrolment: every call
    /// carries that session's credential, and a refusal ends that session alone, never one signed in meanwhile.
    /// </summary>
    /// <param name="httpClient">The HTTP client used to make requests to the portal API.</param>
    /// <param name="accessToken">The session's credential.</param>
    /// <param name="authenticationProvider">The sign-in told of a refusal, by the refused credential.</param>
    public PortalApiClient(HttpClient httpClient, string accessToken, IAuthenticationProvider authenticationProvider)
        : this(httpClient, authenticationProvider)
    {
        _accessToken = accessToken;
    }

    /// <summary>
    /// POST /auth/sessions — sign in with a provider id token. Answers the session, or only a Challenge when a second factor is
    /// due. nonce: what the token of a sign-in on the device has the SHA-256 of; null for the portal's own page.
    /// </summary>
    public Task<PortalSignInResponse> CreateSession(string provider, string idToken, string? nonce, string packageName,
        CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalSignInResponse>("auth/sessions", null,
            new { provider, idToken, nonce, packageName }, cancellationToken);
    }

    /// <summary>
    /// POST /auth/sessions, the password form — the account website's own email + password. Answers
    /// the session, or only a Challenge when a second factor is due. Sign-in only: the portal never
    /// creates an account for this form, and an unknown email is indistinguishable from a wrong
    /// password (`invalid_credentials`) by design.
    /// </summary>
    public Task<PortalSignInResponse> CreateSessionWithPassword(string email, string password, string packageName,
        CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalSignInResponse>("auth/sessions", null,
            new { email, password, packageName }, cancellationToken);
    }

    /// <summary>
    /// POST /auth/sessions, the challenge form — completes the second factor of any form with
    /// the authenticator code or the backup code. A spent backup code comes back rotated
    /// (NewBackupCode, shown once). 401 `invalid_code` while attempts remain; `invalid_challenge`
    /// when the token is expired or spent (start over from the password).
    /// </summary>
    public Task<PortalSignInResponse> CompleteSessionChallenge(string challengeToken, string code, string packageName,
        CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalSignInResponse>("auth/sessions", null,
            new { challengeToken, code, packageName }, cancellationToken);
    }

    /// <summary>DELETE /auth/sessions/current — sign out. Idempotent on the portal side.</summary>
    public Task DeleteCurrentSession(CancellationToken cancellationToken)
    {
        return HttpDeleteAsync("auth/sessions/current", null, cancellationToken);
    }

    /// <summary>
    /// GET /auth/providers — how the portal's people sign in, with its sign-in page and the pages where one makes an
    /// account and where one deletes theirs; null for a portal that has no such page and no such call, as WHMCS's. It is
    /// asked each time: a shop may move, and its sign-in with it. The app says which one it is, as a provider's own sign-in on the
    /// device is set up for each app. Public: no session.
    /// </summary>
    public async Task<PortalAuthProviders?> FindAuthProviders(string packageName, CancellationToken cancellationToken)
    {
        try {
            return await HttpGetAsync<PortalAuthProviders>("auth/providers",
                new Dictionary<string, object?> { ["packageName"] = packageName }, cancellationToken).Vhc();
        }
        catch (ApiException ex) when (ex.StatusCode == (int)HttpStatusCode.NotFound) {
            return null;
        }
    }

    /// <summary>
    /// GET /auth/password-reset — the portal website's page for a forgotten password, as that website
    /// builds it. Public: no session.
    /// </summary>
    public Task<PortalPasswordReset> GetPasswordReset(CancellationToken cancellationToken)
    {
        return HttpGetAsync<PortalPasswordReset>("auth/password-reset", null, cancellationToken);
    }

    /// <summary>
    /// POST /auth/sessions, the restore-credential form — a WebAuthn assertion from the restore key
    /// this device carried over from its predecessor (zero-tap sign-in restoration). Sign-in only;
    /// every failure is one neutral 401 `invalid_restore_credential`.
    /// </summary>
    public Task<PortalSignInResponse> CreateSessionWithRestoreCredential(string assertionResponseJson,
        string packageName, CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalSignInResponse>("auth/sessions", null,
            new { assertionResponseJson, packageName }, cancellationToken);
    }

    /// <summary>
    /// POST /auth/restore-credentials/registration-options — WebAuthn creation options for this
    /// device's restore key. Session-authenticated: the session is the trust root of the
    /// registration. The RequestJson goes to the platform credential API verbatim.
    /// </summary>
    public Task<PortalRestoreCredentialOptions> CreateRestoreCredentialRegistrationOptions(
        CancellationToken cancellationToken)
    {
        // data must be an empty object, not null: null serializes to the JSON literal `null`,
        // which the portal rightly refuses as a body
        return HttpPostAsync<PortalRestoreCredentialOptions>("auth/restore-credentials/registration-options",
            null, new { }, cancellationToken);
    }

    /// <summary>
    /// POST /auth/restore-credentials — store the key the platform just registered. Re-registering
    /// an existing credential replaces it in place, so calling this on every sign-in is safe.
    /// </summary>
    public Task<PortalRestoreCredentialRegistered> CreateRestoreCredential(string responseJson,
        CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalRestoreCredentialRegistered>("auth/restore-credentials", null,
            new { responseJson }, cancellationToken);
    }

    /// <summary>
    /// POST /auth/restore-credentials/assertion-options — WebAuthn request options for the zero-tap
    /// sign-in. Anonymous by nature (nobody is signed in yet), app-gated like sign-in itself.
    /// </summary>
    public Task<PortalRestoreCredentialOptions> CreateRestoreCredentialAssertionOptions(string packageName,
        CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalRestoreCredentialOptions>("auth/restore-credentials/assertion-options",
            null, new { packageName }, cancellationToken);
    }

    /// <summary>
    /// DELETE /auth/restore-credentials?credentialId=… — retire this device's restore key on
    /// sign-out, alongside clearing it locally. Idempotent on the portal side.
    /// </summary>
    public Task DeleteRestoreCredential(string credentialId, CancellationToken cancellationToken)
    {
        return HttpDeleteAsync("auth/restore-credentials",
            new Dictionary<string, object?> { ["credentialId"] = credentialId }, cancellationToken);
    }

    /// <summary>
    /// GET /account — the complete snapshot, and the wire maps <see cref="Account" /> 1:1, so it
    /// deserializes straight into the app model: identity, THE one access code serving the account
    /// (server-ranked — an active subscription's code outranks the website choice; the app never
    /// picks), and the subscription behind it. Only <see cref="Subscription.Management" /> is absent
    /// on the wire — it is composed by the caller from its own billing provider.
    /// </summary>
    public Task<Account> GetAccount(CancellationToken cancellationToken)
    {
        return HttpGetAsync<Account>("account", null, cancellationToken);
    }

    /// <summary>
    /// DELETE /account: the portal erases the person everywhere (all sessions, all
    /// identities, the account itself). Nothing blocks it — website billing is cancelled at the end
    /// of its paid period portal-side, and a store subscription is deliberately left untouched:
    /// signing in again brings it back by itself.
    /// </summary>
    public Task DeleteAccount(CancellationToken cancellationToken)
    {
        return HttpDeleteAsync("account", null, cancellationToken);
    }

    /// <summary>
    /// PUT /account/access-code — upload a code into the account's ONE slot, or empty it with null.
    /// The portal checks the code's shape but never looks it up to approve it, so there is no
    /// <c>code_not_found</c> to catch here. The answer carries nothing: what the account serves afterwards is read from GET /account, and it
    /// need not be the code just uploaded.
    /// </summary>
    public Task SetAccessCode(string? accessCode, CancellationToken cancellationToken)
    {
        return HttpPutAsync("account/access-code", null, new { accessCode }, cancellationToken);
    }

    /// <summary>
    /// POST /account/access-code/rejected — tell the portal the access server refused the code it
    /// is serving. The code rides in the BODY and never in the path: a URL is logged, cached and
    /// proxied in places a bearer credential must not appear. Answers 204 whether or not the report
    /// still applies, so there is nothing here to inspect.
    /// </summary>
    public Task ReportAccessCodeRejected(string accessCode, CancellationToken cancellationToken)
    {
        return HttpPostAsync("account/access-code/rejected", null,
            new { accessCode }, cancellationToken);
    }

    /// <summary>
    /// GET /billing/products — the store product ids this app may sell in that store, which the app asks its own store to
    /// price. An id with a plan, as "premium:monthly", stands for that plan alone; one without stands for every plan that the
    /// store has of the product.
    /// </summary>
    public Task<IReadOnlyList<string>> ListProducts(string storeId, string packageName,
        CancellationToken cancellationToken)
    {
        // "store" in the query, "storeId" in a body: a query is a filter over a closed vocabulary,
        // beside packageName, while a JSON field names a value on a modelled object.
        return HttpGetAsync<IReadOnlyList<string>>("billing/products",
            new Dictionary<string, object?> { ["store"] = storeId, ["packageName"] = packageName },
            cancellationToken);
    }

    /// <summary>
    /// GET /billing/plans — the priced plans a WEB-distributed app offers, each with a ready-made
    /// checkout URL. The portal refuses store-distributed apps (their store prices their plans),
    /// and prices everything in one currency that each purchase URL pins. The web billing provider
    /// calls it without a session, so the plans come in the portal's default currency.
    /// </summary>
    public Task<IReadOnlyList<PortalPlan>> ListPlans(string storeId, string packageName,
        CancellationToken cancellationToken)
    {
        return HttpGetAsync<IReadOnlyList<PortalPlan>>("billing/plans",
            new Dictionary<string, object?> { ["store"] = storeId, ["packageName"] = packageName },
            cancellationToken);
    }

    /// <summary>
    /// POST /billing/purchases — redeem a store purchase. The answer is the state alone: once
    /// provisioned, the caller refreshes GET /account, which is where the delivered code and the
    /// subscription live. Each store proves a purchase its own way — Play hands out a purchase
    /// token, StoreKit 2 a signed transaction, Samsung IAP a purchase ID, the Microsoft Store a
    /// purchase Store ID key the app made with a service ticket — and that wire knowledge
    /// lives here so callers pass the raw purchase data and nothing else. The proof is only a
    /// pointer: the portal re-fetches the purchase from the store.
    /// </summary>
    public Task<PortalPurchaseState> CreatePurchase(string storeId, string packageName, PurchaseProof purchaseProof,
        CancellationToken cancellationToken)
    {
        object proof = storeId switch {
            StoreIds.AppStore => new { jws = purchaseProof.Value },
            StoreIds.GalaxyStore => new { purchaseId = purchaseProof.Value },
            // the key names the buyer: the product bought says which subscription, none on a restore
            StoreIds.Microsoft => new { storeIdKey = purchaseProof.Value, productId = purchaseProof.ProductId },
            _ => new { purchaseToken = purchaseProof.Value }
        };

        return HttpPostAsync<PortalPurchaseState>("billing/purchases", null,
            new { storeId, packageName, proof }, cancellationToken);
    }

    /// <summary>
    /// POST /billing/service-tickets — what a Microsoft Store purchase needs before it is proven: the app makes a
    /// purchase Store ID key with the ticket and the account's id, and sends the key as the proof. The portal
    /// refuses every other store.
    /// </summary>
    public Task<PortalServiceTicket> CreateServiceTicket(string storeId, string packageName,
        CancellationToken cancellationToken)
    {
        return HttpPostAsync<PortalServiceTicket>("billing/service-tickets", null,
            new { storeId, packageName }, cancellationToken);
    }

    /// <summary>
    /// The portal's wire is camelCase; the toolkit default is PascalCase and
    /// case-sensitive, which would bind nothing at all.
    /// </summary>
    protected override JsonSerializerOptions CreateSerializerSettings()
    {
        return new JsonSerializerOptions(JsonSerializerDefaults.Web);
    }

    /// <summary>
    /// Every call names the app's language (Accept-Language), so what the portal writes to the
    /// person — the website account it creates, and so its mail — can be in it.
    /// The session credential travels twice on purpose: as the standard bearer, and as X-Portal-Token
    /// for the proxies that strip Authorization. A 401 is the portal saying "this token is not a
    /// session" — never a transport failure, which throws instead of answering, and never a
    /// permission problem, which answers 403 — so reporting it here cannot sign anyone out over an
    /// outage.
    /// </summary>
    protected override async Task<HttpResponseMessage> HttpClientSendAsync(HttpClient client,
        HttpRequestMessage request, HttpCompletionOption responseHeadersRead,
        CancellationToken cancellationToken)
    {
        // the app sets its UI culture for every thread; the invariant one names no language
        var language = CultureInfo.CurrentUICulture.Name;
        if (language != "")
            request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(language));

        var accessToken = await GetAccessToken(cancellationToken).Vhc();
        if (accessToken != null)
            SetAccessToken(request, accessToken);

        // the refused credential alone ends: a sign-out's own client, given no sign-in, ends nothing
        var response = await base.HttpClientSendAsync(client, request, responseHeadersRead, cancellationToken).Vhc();
        if (accessToken != null && response.StatusCode == HttpStatusCode.Unauthorized)
            _authenticationProvider?.InvalidateAccessToken(accessToken);

        return response;
    }

    // the client's own session's credential, else the one signed in at the call, or none for an anonymous call
    private async Task<string?> GetAccessToken(CancellationToken cancellationToken)
    {
        if (_accessToken != null || _authenticationProvider == null)
            return _accessToken;

        var session = await _authenticationProvider.GetSession(cancellationToken).Vhc();
        return session?.AccessToken;
    }

    private static void SetAccessToken(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Remove("X-Portal-Token");
        request.Headers.Add("X-Portal-Token", accessToken);
    }
}
