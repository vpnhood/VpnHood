using System.Net;
using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Authentication;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// Signs in against the Portal API (POST /auth/sessions with a provider id token) and holds the
/// opaque session token, persisted like the Store package's api key. It hands that token out on
/// request; attaching it to a call is the caller's business, so nothing here owns a client anyone
/// else uses.
/// </summary>
public class PortalAuthenticationProvider : IAuthenticationProvider
{
    // The portal's words for a provider's token that the sign-in goes on without: the shop's people took the provider from the
    // app just then, or the account needs something that only the page can ask for
    private static readonly IReadOnlyList<string> PageCodes = [
        "unsupported_provider", "web_sign_in_required", "provider_email_unverified", "account_deletion_pending"
    ];

    private bool _disposed;
    private bool _isEnrolTried; // once a run, and once more after a network change: the session with no restore key
    private bool _isNetworkChangeTaken; // this run's asks again have had their one turn
    private readonly IRestoreCredentialProvider? _restoreCredentialProvider;
    private readonly IReadOnlyList<IAuthenticationExternalProvider> _authenticationExternalProviders;
    private readonly HttpClient _httpClient;
    private readonly string _packageName;
    private readonly PortalSessionStore _sessionStore;
    private readonly PortalRestoreSignIn? _restoreSignIn;

    // The device's credentials change one at a time: a sign-in, from its sheet to its restore key, an enrolment, and a
    // sign-out. So a sign-out's clear never takes a successor's key, and an enrolment under way is done, its key known,
    // before a sign-out retires the session's key
    private readonly AsyncLock _credentialLock = new();
    private PortalPendingChallenge? _pendingChallenge; // under the credential lock
    private PortalExternalSignIn? _externalSignIn; // the one that goes on, also between two calls; begun under the credential lock

    // Each step of a sign-out's own limit, on its own: the wait for a sign-in or enrolment under way, the key's
    // retirement, the session's revoke, and each clear of the device's credentials, which take seconds
    internal TimeSpan SignOutStepTimeout { get; init; } = TimeSpan.FromSeconds(30);

    // an enrolment's own limit, as it holds the device's credentials meanwhile: the platform answers in seconds, and a
    // sign-out waits for it
    internal TimeSpan EnrolTimeout { get; init; } = TimeSpan.FromSeconds(20);

    // the zero-tap restore's limit for the portal's options and the platform's answer, which every signed-out reader
    // waits for
    internal TimeSpan RestoreProbeTimeout { get; init; } = TimeSpan.FromSeconds(30);

    // How long one call waits for a page that the window opened, before it says that none has answered yet: the window calls
    // the app over HTTP, whose calls have a limit of their own, and calls again
    internal TimeSpan PageWaitTimeout { get; init; } = TimeSpan.FromMinutes(1);

    /// <inheritdoc/>
    /// <remarks>
    /// They are the IDs of the external providers that can sign in here
    /// (<see cref="IAuthenticationExternalProvider.IsSupported"/>), in their order, then
    /// <see cref="AuthProviders.Password"/>, the portal's own email and password sign-in. The portal's own page is none of
    /// them, as only the portal can say whether it has one (<see cref="GetSignInMethods"/>), nor is one that has to be told its
    /// client ID (<see cref="IAuthenticationExternalProvider.NeedsClientId"/>).
    /// </remarks>
    public IReadOnlyList<string> ProviderIds { get; }

    /// <inheritdoc/>
    public string? UserId => _sessionStore.Session?.UserId;

    /// <summary>Initializes a new instance of the <see cref="PortalAuthenticationProvider"/> class.</summary>
    /// <param name="storage">
    /// The app's storage, whose <c>account</c> folder keeps the session and the mark of the zero-tap restore's final
    /// answer. It must be one no device backup or transfer copies: a copied mark skips the zero-tap restore on the new
    /// device.
    /// </param>
    /// <param name="portalBaseUrl">The portal's address.</param>
    /// <param name="packageName">The app's package name, which the portal knows the app by.</param>
    /// <param name="authenticationExternalProviders">
    /// The sign-ins outside the app's own form, as Google's, Apple's, and the portal's own page
    /// (<see cref="AuthProviders.OpenId"/>); this provider disposes them.
    /// </param>
    /// <param name="restoreCredentialProvider">
    /// The device's restore credential, for the zero-tap restore of a sign-in, or <see langword="null"/>; this provider
    /// disposes it.
    /// </param>
    /// <param name="ignoreSslVerification">
    /// <see langword="true"/> to accept any server certificate, as a development portal's.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Two of <paramref name="authenticationExternalProviders"/> declare the same ID, or one declares
    /// <see cref="AuthProviders.Password"/>, the portal's own form.
    /// </exception>
    public PortalAuthenticationProvider(
        Storage storage,
        Uri portalBaseUrl,
        string packageName,
        IReadOnlyList<IAuthenticationExternalProvider> authenticationExternalProviders,
        IRestoreCredentialProvider? restoreCredentialProvider = null,
        bool ignoreSslVerification = false)
    {
        var accountStorage = storage.OpenStorage("account");
        _packageName = packageName;

        // a copy: the caller's list, changed later, changes neither the methods offered nor what is disposed
        _authenticationExternalProviders = authenticationExternalProviders.ToArray();
        _restoreCredentialProvider = restoreCredentialProvider;
        var identityProviders = _authenticationExternalProviders.Where(x => x.ProviderId != AuthProviders.OpenId).ToArray();
        ProviderIds = identityProviders
            .Where(x => x is { IsSupported: true, NeedsClientId: false })
            .Select(x => x.ProviderId)
            .Append(AuthProviders.Password)
            .ToArray();

        var allIds = _authenticationExternalProviders.Select(x => x.ProviderId).Append(AuthProviders.Password).ToArray();
        if (allIds.Distinct().Count() != allIds.Length)
            throw new ArgumentException("Multiple external providers declare the same sign-in method id.",
                nameof(authenticationExternalProviders));

        foreach (var identityProvider in identityProviders.Where(x => !ProviderIds.Contains(x.ProviderId)))
            VhLogger.Instance.LogInformation(
                "The build can't offer the identity provider's sign-in by itself. ProviderId: {ProviderId}, IsSupported: {IsSupported}",
                identityProvider.ProviderId, identityProvider.IsSupported);

        // Its own client, for its own calls (sign in, revoke, the password-reset page) — never handed out.
        var handler = new HttpClientHandler();
        if (ignoreSslVerification) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        _httpClient = new HttpClient(handler) { BaseAddress = portalBaseUrl };

        _sessionStore = new PortalSessionStore(accountStorage);
        _restoreSignIn = restoreCredentialProvider != null
            ? new PortalRestoreSignIn(_httpClient, _sessionStore, accountStorage, restoreCredentialProvider,
                packageName)
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The portal answered 401: it does not know this session any more. There is no refresh token to
    /// fall back on, so the only honest local state is signed-out — the account was deleted, or its
    /// sessions revoked, somewhere else. Dropping the session here is what stops this device from
    /// showing a person the server has already forgotten.
    /// <para>
    /// The external identity provider is deliberately left signed in: revoking it needs a UI context
    /// no HTTP response handler has, and the next deliberate sign-in re-establishes everything anyway.
    /// </para>
    /// A session with another token than the refused one is kept.
    /// </remarks>
    public void InvalidateAccessToken(string accessToken)
    {
        // a sign-in may have replaced the session while that request was in flight; only the session the portal
        // actually rejected is dropped
        if (_sessionStore.TryForget(accessToken))
            VhLogger.Instance.LogWarning("The portal no longer accepts this session. Signing out on this device.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It gives the portal's session. Where nobody is signed in, it first completes a sign-in that the system interrupted
    /// before this run, once its person has finished it in the browser
    /// (<see cref="IAuthenticationExternalProvider.ResumeSignIn"/>); then it tries a zero-tap restore of the sign-in, at
    /// most once per run, and once more by <see cref="GetSessionAfterNetworkChange"/>, and only with a restore
    /// credential provider, a window, and no final answer recorded in an earlier run or by a sign-out; a caller that
    /// comes during that restore waits for its answer, with or without a window. It gives <see langword="null"/> where
    /// that fails, and throws for a caller's cancel, which leaves the try to the next ask, or, once the restore has
    /// signed in, keeps its session for the next. Sign-in itself must not go through here: its 401 means "wrong
    /// credentials", not "dead session".
    /// </remarks>
    public async Task<AuthenticationSession?> GetSession(CancellationToken cancellationToken)
    {
        // The one window read below the API: every portal request asks for the session, and none of their callers holds
        // a window to pass. Only a zero-tap restore or a restore-credential enrolment uses it.
        var uiContext = AppUiContext.Context;
        var session = _sessionStore.Session ??
                      await TryResumeSignIn(uiContext, cancellationToken).Vhc() ??
                      await TryRestoreSignIn(uiContext, cancellationToken).Vhc();

        if (session == null)
            return null;

        TryStartEnrolment(session, uiContext);

        // Never renewed: a session has no time limit at the portal and lasts until the portal refuses it
        // (InvalidateAccessToken). A silent sign-in here would make a new account for a person who deleted theirs on
        // another device.
        return new AuthenticationSession { UserId = session.UserId, AccessToken = session.AccessToken };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The zero-tap restore that got no answer has one more try, and so has the registration of a restore key this
    /// device still lacks, at the first call of a run alone: a portal that keeps failing is asked no more.
    /// </remarks>
    public Task<AuthenticationSession?> GetSessionAfterNetworkChange(CancellationToken cancellationToken)
    {
        if (!Interlocked.Exchange(ref _isNetworkChangeTaken, true)) {
            _sessionStore.RenewRestoreTurn();
            Volatile.Write(ref _isEnrolTried, false);
        }

        return GetSession(cancellationToken);
    }

    // The session of a sign-in that the system interrupted, as Android may end the app while its person is on a page, and that
    // its person has finished there since. Best-effort: one that fails leaves the person to begin again.
    private async Task<PortalSession?> TryResumeSignIn(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        try {
            // a sign-in that goes on now is the one that counts, and a reader never waits for its person
            using var credentialLock = await _credentialLock.LockAsync(TimeSpan.Zero, cancellationToken).Vhc();
            if (!credentialLock.Succeeded)
                return null;

            foreach (var externalProvider in _authenticationExternalProviders) {
                if (await externalProvider.ResumeSignIn(cancellationToken).Vhc() is not { } idToken)
                    continue;

                await SignInWithIdToken(externalProvider.ProviderId, idToken, nonce: null, uiContext, cancellationToken).Vhc();
                return _sessionStore.Session;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not complete the sign-in that the system had interrupted.");
        }

        return null;
    }

    // The session signed in once the zero-tap restore has answered: the restored one where it won, or a sign-in's made
    // meanwhile
    private async Task<PortalSession?> TryRestoreSignIn(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        if (_restoreSignIn == null)
            return null;

        // a session restored only where a window started the restore
        var restoredSession = await _restoreSignIn.TryRestore(uiContext, RestoreProbeTimeout, cancellationToken).Vhc();
        if (restoredSession != null && uiContext != null) {
            // Re-register so the chain continues from THIS device, and so the session learns the key a sign-out
            // retires. The restored session stays for the next caller, whatever this one's cancel
            await Enrol(restoredSession, uiContext, cancellationToken).Vhc();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return _sessionStore.Session;
    }

    // The portal names its own page: only its website knows its address and URL scheme.
    /// <inheritdoc/>
    /// <remarks>The portal tells it, for a request without a session.</remarks>
    public async Task<Uri?> GetPasswordResetUrl(CancellationToken cancellationToken)
    {
        var apiClient = new PortalApiClient(_httpClient);
        var passwordReset = await apiClient.GetPasswordReset(cancellationToken).Vhc();
        return passwordReset.Url;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The portal tells them, for a request without a session: which of the build's own it takes, what its page has beside them,
    /// and the page itself, where the build and the device can show it. A portal that can't be asked, as WHMCS's, has no page,
    /// and takes the build's own.
    /// </remarks>
    public async Task<SignInMethods> GetSignInMethods(CancellationToken cancellationToken)
    {
        var authProviders = await new PortalApiClient(_httpClient).FindAuthProviders(_packageName, cancellationToken).Vhc();
        var ownIds = _authenticationExternalProviders
            .Select(x => x.ProviderId)
            .Where(x => x != AuthProviders.OpenId)
            .Append(AuthProviders.Password)
            .Where(x => IsOwnTaken(x, authProviders))
            .ToArray();

        var methods = ownIds.Select(x => new SignInMethod { ProviderId = x }).ToList();

        var page = authProviders?.Find(AuthProviders.OpenId);
        var pageIds = page == null ? [] : (page.IdentityProviders ?? []).Append(AuthProviders.OpenId).ToArray();
        if (FindExternalProvider(AuthProviders.OpenId) is { } pageProvider)
            methods.AddRange(pageIds
                .Except(ownIds)
                .Select(x => new SignInMethod { ProviderId = x, HasPage = true, IsPageOpenedByUi = pageProvider.IsPageOpenedByUi }));

        var signInMethods = new SignInMethods { Methods = methods, SignUpUrl = authProviders?.SignUpUrl };
        if (page?.DeviceRedirectUrl == null)
            return signInMethods;

        // whoever is at another device's browser has their accounts there, also where this device has a sheet of the same provider
        return signInMethods with {
            RemoteMethods = ownIds.Except(pageIds)
                .Select(x => new SignInMethod { ProviderId = x })
                .Concat(pageIds.Select(x => new SignInMethod { ProviderId = x, HasPage = true, IsPageOpenedByUi = true }))
                .ToArray()
        };
    }

    // Whether the build signs a person in that way by itself, and the portal takes it: a portal that can't be asked takes what
    // the build has with no word of the portal's.
    private bool IsOwnTaken(string providerId, PortalAuthProviders? authProviders)
    {
        if (authProviders == null)
            return ProviderIds.Contains(providerId);

        return authProviders.Find(providerId) is { } authProvider &&
               (ProviderIds.Contains(providerId) || (authProvider.ClientId != null && FindExternalProvider(providerId) != null));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The password sign-in goes to the portal itself. Another method is an external provider's: the build's own for it where
    /// the portal takes that, else the portal's page, where the page has it, as Google's on a computer. The
    /// provider gives an ID token, never silently, for the portal, in the time that it has
    /// (<see cref="IAuthenticationExternalProvider.SignInTimeout"/>); an answer after that signs nobody in. Where the build's own
    /// fails, or the portal refuses its token, the sign-in goes on at the portal's page, where that has the provider too. A
    /// sign-in that passes
    /// also tries to register the device's restore credential, which does not fail the sign-in. One sign-in goes on at a time: a
    /// new one, whether it passes or not, or a sign-out ends the one before it, with its open page or its second step, and
    /// waits only for what the portal or the device is asked just then.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A second step's code came with no sign-in waiting for one, the sign-in of the page to wait for is over, or the portal's
    /// answer carries no session token or user ID.
    /// </exception>
    /// <exception cref="TimeoutException">The provider gave no answer in its time.</exception>
    public async Task<SignInResult> SignIn(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        // the second step goes on with the sign-in that waits for it, whichever that is
        if (!string.IsNullOrEmpty(signInOptions.TwoFactorCode))
            return await CompleteChallenge(uiContext, signInOptions.TwoFactorCode, cancellationToken).Vhc();

        if (signInOptions.ProviderId == AuthProviders.Password)
            return await SignInWithPassword(uiContext, signInOptions, cancellationToken).Vhc();

        return signInOptions.PageUrl != null
            ? await ContinueSignInOnPage(signInOptions.PageUrl, uiContext, cancellationToken).Vhc()
            : await SignInExternal(uiContext, signInOptions, cancellationToken).Vhc();
    }

    // Outside the app's own form. The portal is asked each time, as a shop may move, and its sign-in with it; and before the
    // credentials are taken, as its answer may take long.
    private async Task<SignInResult> SignInExternal(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        var authProviders = await new PortalApiClient(_httpClient).FindAuthProviders(_packageName, cancellationToken).Vhc();
        using var credentialLock = await LockCredentialsForNewSignIn(cancellationToken).Vhc();
        var externalSignIn = CreateExternalSignIn(authProviders, uiContext, signInOptions);
        _externalSignIn = externalSignIn;
        try {
            return await WaitForExternalSignIn(externalSignIn, pageWaitTimeout: null, uiContext, cancellationToken).Vhc();
        }
        catch (Exception ex) when (IsRefusedOnDevice(externalSignIn, ex) &&
                                   FindPage(signInOptions.ProviderId, authProviders) is { } page &&
                                   FindExternalProvider(AuthProviders.OpenId) is { } pageProvider) {
            // Its set-up is at the provider, as the key that the app is signed with, and what is wrong there is seen on people's
            // devices alone: the same press goes on at the page
            VhLogger.Instance.LogWarning(ex, "The provider's sign-in on the device failed. Going on at the portal's page. ProviderId: {ProviderId}",
                signInOptions.ProviderId);

            _externalSignIn = new PortalExternalSignIn(pageProvider, uiContext, signInOptions, page);
            return await WaitForExternalSignIn(_externalSignIn, pageWaitTimeout: null, uiContext, cancellationToken).Vhc();
        }
    }

    // whether a provider's own sign-in on the device failed, or the portal refused its token or sends its person to the page, and
    // nobody gave it up
    private static bool IsRefusedOnDevice(PortalExternalSignIn externalSignIn, Exception exception)
    {
        return externalSignIn.ProviderId != AuthProviders.OpenId &&
               exception is not (OperationCanceledException or TimeoutException or UiContextNotAvailableException) &&
               (externalSignIn.HasFailed || exception is ApiException { StatusCode: (int)HttpStatusCode.Unauthorized } ||
                (exception.Data["Code"] is string code && PageCodes.Contains(code)));
    }

    // Where the UI has to open the provider's page, the call that began the sign-in answers with the page, and each that
    // follows names the sign-in by it, and waits for the page a while.
    private async Task<SignInResult> ContinueSignInOnPage(Uri pageUrl, IUiContext? uiContext, CancellationToken cancellationToken)
    {
        using var credentialLock = await _credentialLock.LockAsync(cancellationToken).Vhc();
        if (_externalSignIn is not { } externalSignIn || !externalSignIn.IsOf(pageUrl))
            throw new InvalidOperationException("The sign-in on that page is over.");

        // the browser of another device brought a question of the page's here, and goes on there with the answer
        if (await externalSignIn.TakeReturn(pageUrl, cancellationToken).Vhc() is { } nextUrl)
            return new SignInResult { State = SignInState.PageRequired, PageUrl = nextUrl };

        return await WaitForExternalSignIn(externalSignIn, PageWaitTimeout, uiContext, cancellationToken).Vhc();
    }

    private async Task<SignInResult> WaitForExternalSignIn(PortalExternalSignIn externalSignIn, TimeSpan? pageWaitTimeout,
        IUiContext? uiContext, CancellationToken cancellationToken)
    {
        string? idToken;
        try {
            idToken = await externalSignIn.WaitForIdToken(pageWaitTimeout, cancellationToken).Vhc();
        }
        catch {
            AbandonExternalSignIn(); // it failed, or its person gave it up
            throw;
        }

        if (idToken == null)
            return new SignInResult { State = SignInState.PageRequired, PageUrl = externalSignIn.PageUrl };

        AbandonExternalSignIn(); // the provider's part is done
        return await SignInWithIdToken(externalSignIn.ProviderId, idToken, externalSignIn.Nonce, uiContext, cancellationToken).Vhc();
    }

    // By the build's own provider for what the person chose, where the portal takes it, else by the portal's page, where that has
    // it; and for a person at the browser of another device by the page first, in that browser.
    private PortalExternalSignIn CreateExternalSignIn(PortalAuthProviders? authProviders, IUiContext? uiContext,
        SignInOptions signInOptions)
    {
        var providerId = signInOptions.ProviderId;
        var isOwn = IsOwnTaken(providerId, authProviders);
        var page = FindPage(providerId, authProviders);
        if (signInOptions.ReturnUrl is { } returnUrl && page?.DeviceRedirectUrl is { } deviceRedirectUrl)
            return new PortalExternalSignIn(new RemotePageProvider(deviceRedirectUrl, returnUrl), uiContext, signInOptions, page);

        var provider = isOwn ? FindExternalProvider(providerId) : page != null ? FindExternalProvider(AuthProviders.OpenId) : null;
        if (provider == null)
            throw new NotSupportedException($"Sign-in provider is not supported. ProviderId: {providerId}");

        return new PortalExternalSignIn(provider, uiContext, signInOptions, isOwn ? authProviders?.Find(providerId) : page);
    }

    // the portal's page, where it has what the person chose
    private static PortalAuthProvider? FindPage(string providerId, PortalAuthProviders? authProviders)
    {
        var page = authProviders?.Find(AuthProviders.OpenId);
        return providerId == AuthProviders.OpenId || page?.IdentityProviders?.Contains(providerId) == true ? page : null;
    }

    // the one that goes on ends first, as it keeps the credentials for as long as its person takes; then whatever waits
    private async Task<AsyncLock.ILockAsyncResult> LockCredentialsForNewSignIn(CancellationToken cancellationToken)
    {
        AbandonExternalSignIn();
        var credentialLock = await _credentialLock.LockAsync(cancellationToken).Vhc();
        AbandonSignIns();
        return credentialLock;
    }

    // also beside the credential lock, which the one that goes on may hold: it ends, and lets the lock go
    private void AbandonExternalSignIn()
    {
        Interlocked.Exchange(ref _externalSignIn, null)?.Dispose();
    }

    // Another sign-in begins, or a sign-out: whatever waits from before, in this run or in the one that the system ended, is
    // another sign-in's, which must not complete over it. Under the credential lock.
    private void AbandonSignIns()
    {
        _pendingChallenge = null;
        AbandonExternalSignIn();
        foreach (var externalProvider in _authenticationExternalProviders)
            VhInvoker.TryInvoke("forget the sign-in that the system had interrupted", LogLevel.Warning, externalProvider.AbandonSignIn);
    }

    // The wire discriminator tells the portal which IdP's keys verify this idToken. It is the external provider's
    // self-declared method id, sent VERBATIM — no mapping, no enumeration, so a new provider (first- or third-party) needs no
    // change here. Unknown ids are the portal's to reject (fail-closed).
    private async Task<SignInResult> SignInWithIdToken(string providerId, string idToken, string? nonce, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        var response = await new PortalApiClient(_httpClient)
            .CreateSession(providerId, idToken, nonce, _packageName, cancellationToken).Vhc();

        return await TakeAnswer(response, providerId, uiContext, cancellationToken).Vhc();
    }

    /// <summary>
    /// The portal's own credential form (the account website's email + password). The portal never creates an account for
    /// this method, and its 401 is one answer for unknown email and wrong password alike.
    /// </summary>
    private async Task<SignInResult> SignInWithPassword(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        using var credentialLock = await LockCredentialsForNewSignIn(cancellationToken).Vhc();
        if (string.IsNullOrEmpty(signInOptions.UserName) || string.IsNullOrEmpty(signInOptions.Password))
            throw new ArgumentException("The password sign-in needs the email and the password.", nameof(signInOptions));

        var response = await new PortalApiClient(_httpClient).CreateSessionWithPassword(signInOptions.UserName,
            signInOptions.Password, _packageName, cancellationToken).Vhc();

        return await TakeAnswer(response, AuthProviders.Password, uiContext, cancellationToken).Vhc();
    }

    // the second step of the sign-in that waits for one, by the password or by a provider: its call carries the code alone
    private async Task<SignInResult> CompleteChallenge(IUiContext? uiContext, string code, CancellationToken cancellationToken)
    {
        using var credentialLock = await _credentialLock.LockAsync(cancellationToken).Vhc();
        var pendingChallenge = _pendingChallenge
            ?? throw new InvalidOperationException("There is no sign-in challenge to complete.");

        var response = await new PortalApiClient(_httpClient)
            .CompleteSessionChallenge(pendingChallenge.Challenge.Token, code, _packageName, cancellationToken).Vhc();

        return await TakeAnswer(response, pendingChallenge.ProviderId, uiContext, cancellationToken).Vhc();
    }

    // The portal's answer to any of the forms, under the credential lock: the session, or a second factor that is due, whose
    // challenge is held and nothing signed in. A kind this build cannot prompt for is refused here — holding it would strand
    // the person on a dialog that can only ask the wrong question.
    private async Task<SignInResult> TakeAnswer(PortalSignInResponse response, string providerId, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        if (response.Challenge != null) {
            var state = response.Challenge.Type switch {
                PortalSignInChallenge.TypeTotp => SignInState.TotpRequired,
                _ => throw UnsupportedTwoFactor(response.Challenge.Type)
            };
            _pendingChallenge = new PortalPendingChallenge { Challenge = response.Challenge, ProviderId = providerId };
            return new SignInResult { State = state };
        }

        _pendingChallenge = null;
        var session = _sessionStore.Install(response, providerId);
        await TryRegisterRestoreCredential(session, uiContext, cancellationToken).Vhc();
        return new SignInResult {
            State = SignInState.SignedIn,
            NewBackupCode = response.NewBackupCode
        };
    }

    /// <summary>
    /// A second factor no dialog here can prompt for — an older build meeting a newer account. It
    /// travels with the same machine code the portal's own refusals use (Data["Code"], the UI's
    /// contract), because to the person it is the same kind of answer: this app cannot go on.
    /// </summary>
    private static NotSupportedException UnsupportedTwoFactor(string challengeType)
    {
        // ReSharper disable once UseObjectOrCollectionInitializer
        var exception = new NotSupportedException(
            $"This app cannot answer the account's second factor. Type: {challengeType}");
        exception.Data["Code"] = "unsupported_two_factor";
        return exception;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It ends a sign-in that waits for its person, as on an open page. It waits for one that the portal is asked just
    /// then, or for a restore key's enrolment under way, so the key that enrolment made is the one retired, at most 30
    /// seconds, and throws <see cref="TimeoutException"/> past them, having changed nothing. Then it records that no
    /// zero-tap restore signs the person back in on this install, and drops a password sign-in's second step waiting.
    /// It asks the portal to retire the device's restore key, then to revoke the session, each on
    /// its own, logging a failure; both carry that session's credential. Then it forgets the session, clears the
    /// device's restore credential, and signs out of the session's identity provider, or of every one where there was
    /// no session, logging their failures too; no sign-in comes in between. Each of those steps has 30 seconds of its
    /// own, a platform that never answers included; they run to their end, and a cancel comes back after them.
    /// </remarks>
    /// <exception cref="TimeoutException">The portal or the device kept the credentials for 30 seconds.</exception>
    public async Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // on a limit of its own, not the caller's, as every step below: a sign-out canceled halfway left a key that
        // signs the person back in, or the session valid at the portal for good
        using var credentialLock = await LockCredentialsForSignOut().Vhc();

        // No zero-tap restore signs the person back in from here on: not one under way, nor one of a later process
        // where the steps below fail to retire or clear the key. A second step waiting is the person's signed out
        var session = _sessionStore.BeginSignOut();
        _restoreSignIn?.MarkChecked();
        AbandonSignIns();
        if (session != null)
            await RevokeSession(session).Vhc();

        _sessionStore.Forget();
        await ClearDeviceCredentials(uiContext, session).Vhc();

        // the local part done, a caller's cancel comes back as it came
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<AsyncLock.ILockAsyncResult> LockCredentialsForSignOut()
    {
        AbandonExternalSignIn(); // it keeps the credentials for as long as its person takes
        using var lockCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
        try {
            return await _credentialLock.LockAsync(lockCancellationTokenSource.Token).Vhc();
        }
        catch (OperationCanceledException ex) {
            throw new TimeoutException("A sign-in under way kept the device's credentials; the sign-out did not start.",
                ex);
        }
    }

    // Best-effort server-side revoke; the local sign-out goes on regardless. By the session's own credential, each
    // request on a limit of its own: a sign-out canceled halfway left the session valid at the portal for good, and a
    // retirement that used up a shared limit left the revoke none
    private async Task RevokeSession(PortalSession session)
    {
        var apiClient = new PortalApiClient(_httpClient, session.AccessToken);

        // retire this device's restore key first - it needs the session that is about to die; a key the portal fails to
        // retire must not keep the session alive there
        if (session.RestoreCredentialId != null) {
            try {
                using var retireCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
                await apiClient.DeleteRestoreCredential(session.RestoreCredentialId,
                    retireCancellationTokenSource.Token).Vhc();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not retire the device's restore key at the portal.");
            }
        }

        try {
            using var revokeCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
            await apiClient.DeleteCurrentSession(revokeCancellationTokenSource.Token).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not revoke the portal session.");
        }
    }

    // The device's credentials, after a sign-out, cleared on limits of their own, not the caller's: one stopped halfway
    // would leave a key that signs the person back in. Each step is quick, has its own limit, a platform that never
    // answers included, and is logged where it fails or times out
    private async Task ClearDeviceCredentials(IUiContext? uiContext, PortalSession? session)
    {
        // the device-held restore key must not outlive a deliberate sign-out: it would silently
        // sign the person back in on the next restored device
        if (_restoreCredentialProvider != null) {
            try {
                using var clearCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
                var clearToken = clearCancellationTokenSource.Token;
                await VhInvoker.WaitAsync(_restoreCredentialProvider.Clear(uiContext, clearToken),
                    nameof(IRestoreCredentialProvider.Clear), clearToken).Vhc();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not clear the device's restore credential.");
            }
        }

        // Sign out the provider that established the session. With no session there is nothing to
        // target, so every provider is cleared instead — a local sign-out must leave no cached
        // credential behind, whatever state this device was in. Best-effort like the steps above:
        // the session is gone already, and a provider with no window to clear it in must not turn
        // that into a failed sign-out.
        var externalProviders = _authenticationExternalProviders
            .Where(x => session == null || x.ProviderId == session.ProviderId);
        foreach (var externalProvider in externalProviders) {
            try {
                using var signOutCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
                var signOutToken = signOutCancellationTokenSource.Token;
                await VhInvoker.WaitAsync(externalProvider.SignOut(uiContext, signOutToken),
                    nameof(IAuthenticationExternalProvider.SignOut), signOutToken).Vhc();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not sign out of the identity provider. ProviderId: {ProviderId}",
                    externalProvider.ProviderId);
            }
        }
    }

    // Opportunistic enrolment for a session from before zero-tap restoration: a device that is already signed in never
    // signs in again, so this is its only chance to grow a restore key. Once per process, and once more after a network
    // change, fire-and-forget - enrolment is silent and must never delay a caller
    private void TryStartEnrolment(PortalSession session, IUiContext? uiContext)
    {
        if (session.RestoreCredentialId != null || _restoreCredentialProvider == null || uiContext == null ||
            Interlocked.Exchange(ref _isEnrolTried, true))
            return;

        _ = Enrol(session, uiContext, CancellationToken.None);
    }

    // Behind the sign-in or sign-out under way, which may have replaced the session, and a sign-in's sheet may keep the
    // credentials for long: its wait has a limit of its own. Best-effort, as the registration
    private async Task Enrol(PortalSession session, IUiContext uiContext, CancellationToken cancellationToken)
    {
        try {
            using var timeoutCancellationTokenSource = new CancellationTokenSource(EnrolTimeout);
            using var linkedCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCancellationTokenSource.Token);

            using var credentialLock = await _credentialLock.LockAsync(linkedCancellationTokenSource.Token).Vhc();
            await TryRegisterRestoreCredential(session, uiContext, cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogInformation("The restore credential's registration was canceled.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not start the restore credential's registration.");
        }
    }

    /// <summary>
    /// Register (or silently replace) this device's restore credential for the session, under the credential lock -
    /// what makes the NEXT device's zero-tap sign-in possible. Only the session signed in now, by its own credential,
    /// and its key's ID recorded against it alone: a successor enrols its own. Best-effort by design: a person who just
    /// signed in must never be signed out again because a background enrolment failed.
    /// </summary>
    private async Task TryRegisterRestoreCredential(PortalSession session, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        var restoreCredentialProvider = _restoreCredentialProvider;
        if (restoreCredentialProvider == null)
            return;

        Volatile.Write(ref _isEnrolTried, true);
        if (_sessionStore.Session is not { RestoreCredentialId: null } currentSession ||
            currentSession.AccessToken != session.AccessToken)
            return;

        // on a limit of its own too, a platform that never answers included: the credentials wait for it
        using var timeoutCancellationTokenSource = new CancellationTokenSource(EnrolTimeout);
        using var linkedCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeoutCancellationTokenSource.Token);

        var linkedToken = linkedCancellationTokenSource.Token;
        try {
            // its own client never asks for the session, so it neither reaches a session signed in later nor starts
            // another enrolment
            var apiClient = new PortalApiClient(_httpClient, session.AccessToken, this);
            var options = await apiClient.CreateRestoreCredentialRegistrationOptions(linkedToken).Vhc();
            var responseJson = await VhInvoker.WaitAsync(
                restoreCredentialProvider.Create(uiContext, options.RequestJson, linkedToken),
                nameof(IRestoreCredentialProvider.Create), linkedToken).Vhc();

            var registered = await apiClient.CreateRestoreCredential(responseJson, linkedToken).Vhc();
            _sessionStore.TrySetRestoreCredentialId(session, registered.CredentialId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the caller's cancel, which the caller takes back; the next run tries again
            VhLogger.Instance.LogInformation("The restore credential's registration was canceled.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex,
                "Could not register the restore credential. Zero-tap sign-in restoration will not cover this device.");
        }
    }

    private IAuthenticationExternalProvider? FindExternalProvider(string providerId)
    {
        return _authenticationExternalProviders.FirstOrDefault(x => x.IsSupported && x.ProviderId == providerId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It disposes the identity providers, the restore credential's provider and its HTTP client, each on its own, a
    /// failure logged; a second call does nothing.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // the head's parts, each on its own: one whose close throws leaves none of the others open
        foreach (var externalProvider in _authenticationExternalProviders)
            externalProvider.TryDispose(LogLevel.Warning);

        AbandonExternalSignIn();
        _restoreCredentialProvider.TryDispose(LogLevel.Warning);
        _httpClient.Dispose();
    }
}
