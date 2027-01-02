using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// Account facade over the Portal API. One read (GET /account) answers the whole account —
/// identity, THE one access code serving it and the store subscription behind it — because the
/// portal ranks and chooses server-side; no device walks a list, and no backend id is ever on
/// the wire.
/// </summary>
public class PortalAccountProvider : IAccountProvider, IDisposable
{
    private bool _disposed;
    private readonly IAuthenticationProvider _authenticationProvider;
    private readonly IBillingProvider? _billingProvider;
    private readonly string _packageName;

    // Which store this build sells through, taken from the billing provider rather than passed in
    // beside it: the provider cannot be wrong about which store it is, and a second statement of
    // the same fact is one that can disagree. Null means this build has no store at all.
    private readonly string? _storeId;

    // This provider owns its transport: base address, TLS policy and lifetime are decided here, and
    // the credential is asked for per call. Handing a ready-made client between components is what
    // used to make those three someone else's decision.
    private readonly HttpClient _httpClient;

    /// <summary>Initializes a new instance of the <see cref="PortalAccountProvider"/> class.</summary>
    /// <param name="authenticationProvider">
    /// The sign-in, whose credential goes with each authenticated call; this provider disposes it.
    /// </param>
    /// <param name="billingProvider">
    /// The store this build sells through, or <see langword="null"/> where it sells nothing; this provider disposes it.
    /// </param>
    /// <param name="portalBaseUrl">The portal's address.</param>
    /// <param name="packageName">The app's package name, which the portal knows the app by.</param>
    /// <param name="ignoreSslVerification">
    /// <see langword="true"/> to accept any server certificate, as a development portal's.
    /// </param>
    public PortalAccountProvider(
        IAuthenticationProvider authenticationProvider,
        IBillingProvider? billingProvider,
        Uri portalBaseUrl,
        string packageName,
        bool ignoreSslVerification = false)
    {
        _authenticationProvider = authenticationProvider;
        _billingProvider = billingProvider;
        _storeId = billingProvider?.ProviderId;
        _packageName = packageName;

        var handler = new HttpClientHandler();
        if (ignoreSslVerification) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        _httpClient = new HttpClient(handler) { BaseAddress = portalBaseUrl };

        Billing = billingProvider != null
            ? new AppBilling {
                Provider = billingProvider,
                OrderProcessor = new PortalOrderProcessor(_httpClient, authenticationProvider,
                    billingProvider.ProviderId, packageName)
            }
            : null;
    }

    /// <summary>Creates an app's account at the portal, with the portal's sign-in and the build's store.</summary>
    /// <param name="options">What the app gives for it; the provider created disposes the providers in it.</param>
    /// <returns>
    /// The provider, or <see langword="null"/> where the build has no portal
    /// (<see cref="PortalAccountOptions.PortalBaseUrl"/>), so its app has no account.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> names both a store and the portal's web checkout, or two identity providers of the same
    /// ID.
    /// </exception>
    public static PortalAccountProvider? Create(PortalAccountOptions options)
    {
        if (options is { UseWebBilling: true, BillingProvider: not null })
            throw new ArgumentException("A build sells through its store or on the portal's web checkout, not both.",
                nameof(options));

        if (options.PortalBaseUrl is not { } portalBaseUrl) {
            VhLogger.Instance.LogWarning("The build has no portal, so the app has no account.");
            return null;
        }

        var authenticationProvider = new PortalAuthenticationProvider(options.Storage, portalBaseUrl, options.PackageName,
            options.AuthenticationExternalProviders, options.RestoreCredentialProvider, options.IgnoreSslVerification);

        var billingProvider = options.UseWebBilling
            ? new PortalWebBillingProvider(portalBaseUrl, options.PackageName, options.IgnoreSslVerification,
                authenticationProvider)
            : options.BillingProvider;

        return new PortalAccountProvider(authenticationProvider, billingProvider, portalBaseUrl, options.PackageName,
            options.IgnoreSslVerification);
    }

    /// <inheritdoc/>
    public IAuthenticationProvider AuthenticationProvider => _authenticationProvider;

    /// <inheritdoc/>
    /// <remarks>
    /// It is <see langword="null"/> where no billing provider is given; its order processor redeems purchases at the
    /// portal.
    /// </remarks>
    public AppBilling? Billing { get; }

    /// <inheritdoc/>
    /// <remarks>
    /// The sellable products according to the portal (GET /billing/products), which is where the
    /// mapping from a store product to a plan already lives: a product the portal does not map
    /// cannot be redeemed, so asking it — rather than trusting the build's own list — is what keeps
    /// a purchase from landing on a plan the backend has never heard of. Read anonymously: the
    /// resource takes no session, and a plans page renders before anyone signs in.
    /// <para>
    /// A portal that cannot answer is a failure, not an empty catalog, and it is deliberately not
    /// softened with the build's own ids: the payment sheet would still open, the store would still
    /// charge, and the proof would then have nowhere to be redeemed. The UI turns this into "the
    /// store is unavailable, try again", which is the only honest offer while the backend is down.
    /// An answered-but-empty catalog is a different thing and is honoured as given — the portal
    /// saying "nothing is sellable here" is an answer.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The app has no store, so it sells nothing.</exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">The portal refused the request.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<IReadOnlyList<string>> GetProductIds(CancellationToken cancellationToken)
    {
        var storeId = _storeId
            ?? throw new InvalidOperationException("This build has no store, so it sells nothing.");

        // no authentication provider passed: the catalog takes no session, so no token is fetched
        // and no 401 here could ever be mistaken for a dead one
        var apiClient = new PortalApiClient(_httpClient);
        var productIds = await apiClient.ListProducts(storeId, _packageName, cancellationToken).Vhc();
        if (productIds.Count == 0)
            VhLogger.Instance.LogWarning(
                "The portal maps no sellable product for this app. StoreId: {StoreId}, PackageName: {PackageName}",
                storeId, _packageName);

        return productIds;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Where nobody is signed in, it gives <see langword="null"/> without asking the portal. The portal's answer comes
    /// ranked; only whether this device can manage the subscription is worked out here, from the billing provider.
    /// </remarks>
    public async Task<Account?> GetAccount(CancellationToken cancellationToken)
    {
        if (AuthenticationProvider.UserId == null)
            return null;

        // The wire maps the app model 1:1 and arrives fully ranked (the portal chose THE one access
        // code, the app never picks). The single fact the portal cannot know is composed here:
        // whether this device can manage the subscription, which needs both that this build's store
        // billed it and that the store app on this device can show the screen — a cross-store
        // subscription is managed where it was bought, and the UI says so.
        var apiClient = new PortalApiClient(_httpClient, _authenticationProvider);
        var account = await apiClient.GetAccount(cancellationToken).Vhc();
        if (account.Subscription != null)
            account.Subscription.Management = ResolveManagement(account.Subscription.StoreId);
        return account;
    }

    private SubscriptionManagement ResolveManagement(string subscriptionStoreId)
    {
        // A store this build does not ship to billed it — bought on Android, now signed in on an
        // iPhone. Nothing here can manage it, and nothing may name the store that can.
        if (_billingProvider == null || subscriptionStoreId != _billingProvider.ProviderId)
            return SubscriptionManagement.AnotherStore;

        return _billingProvider.IsSubscriptionManagementSupported
            ? SubscriptionManagement.Available
            : SubscriptionManagement.NotOnThisDevice;
    }

    /// <inheritdoc/>
    public async Task SetAccessCode(string? accessCode, CancellationToken cancellationToken)
    {
        // One read of the session, whose credential alone the request carries: one read as the request is sent could be
        // another person's, signed in or restored meanwhile, and none at all sent the code with no credential
        var session = await _authenticationProvider.GetSession(cancellationToken).Vhc() ??
                      throw new InvalidOperationException(
                          "Nobody is signed in, so the access code goes to no account; nothing was sent.");

        var apiClient = new PortalApiClient(_httpClient, session.AccessToken, _authenticationProvider);
        await apiClient.SetAccessCode(accessCode, cancellationToken).Vhc();
    }

    /// <inheritdoc/>
    public Task ReportAccessCodeRejected(string accessCode, CancellationToken cancellationToken)
    {
        var apiClient = new PortalApiClient(_httpClient, _authenticationProvider);
        return apiClient.ReportAccessCodeRejected(accessCode, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The portal names it where a person deletes their account on a page of its own; it is <see langword="null"/> for any
    /// other portal, which deletes an account by its session.
    /// </remarks>
    public async Task<Uri?> GetDeletionUrl(CancellationToken cancellationToken)
    {
        var authProviders = await new PortalApiClient(_httpClient).FindAuthProviders(_packageName, cancellationToken).Vhc();
        return authProviders?.AccountDeletionUrl;
    }

    /// <inheritdoc/>
    public Task DeleteAccount(CancellationToken cancellationToken)
    {
        // The portal erases the person and every session with them; this device is signed out by
        // AccountService once this returns, which is also what drops the external IdP's cached
        // credential so the next sign-in is a deliberate act creating a brand-new account.
        var apiClient = new PortalApiClient(_httpClient, _authenticationProvider);
        return apiClient.DeleteAccount(cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It disposes the billing provider, the sign-in and its HTTP client, each on its own, a failure logged; a second
    /// call does nothing.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // the head's parts, each on its own: one whose close throws leaves none of the others open
        _billingProvider.TryDispose(LogLevel.Warning);
        _authenticationProvider.TryDispose(LogLevel.Warning);
        _httpClient.Dispose();
    }
}
