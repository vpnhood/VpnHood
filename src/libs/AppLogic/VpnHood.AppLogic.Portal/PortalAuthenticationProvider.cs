using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Authentication;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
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
    private PortalSignInChallenge? _pendingChallenge; // under the credential lock

    // Each step of a sign-out's own limit, on its own: the wait for a sign-in or enrolment under way, the key's
    // retirement, the session's revoke, and each clear of the device's credentials, which take seconds
    internal TimeSpan SignOutStepTimeout { get; init; } = TimeSpan.FromSeconds(30);

    // an enrolment's own limit, as it holds the device's credentials meanwhile: the platform answers in seconds, and a
    // sign-out waits for it
    internal TimeSpan EnrolTimeout { get; init; } = TimeSpan.FromSeconds(20);

    // the zero-tap restore's limit for the portal's options and the platform's answer, which every signed-out reader
    // waits for
    internal TimeSpan RestoreProbeTimeout { get; init; } = TimeSpan.FromSeconds(30);

    // the identity provider's sheets' limit, its prompts together, as the sign-in holds the device's credentials
    // meanwhile: generous for a person choosing, but a sheet the platform never answers must not hold them for good
    internal TimeSpan ExternalSignInTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <inheritdoc/>
    /// <remarks>
    /// They are the IDs of the external providers that can sign in here
    /// (<see cref="IAuthenticationExternalProvider.IsSupported"/>), in their order, then
    /// <see cref="AuthProviders.Password"/>, the portal's own email and password sign-in; an identity provider's ID
    /// reaches the portal as it is.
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
    /// The identity providers' own sign-ins, as Google's or Apple's; this provider disposes them.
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
    /// <see cref="AuthProviders.Password"/>, the portal's own.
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
        ProviderIds = _authenticationExternalProviders
            .Where(x => x.IsSupported)
            .Select(x => x.ProviderId)
            .Append(AuthProviders.Password)
            .ToArray();
        if (ProviderIds.Distinct().Count() != ProviderIds.Count)
            throw new ArgumentException("Multiple external providers declare the same sign-in method id.",
                nameof(authenticationExternalProviders));

        foreach (var externalProvider in _authenticationExternalProviders.Where(x => !x.IsSupported))
            VhLogger.Instance.LogWarning("The identity provider's sign-in is not offered: it cannot sign in here. " +
                                         "ProviderId: {ProviderId}", externalProvider.ProviderId);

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
    /// It gives the portal's session. Where nobody is signed in, it first tries a zero-tap restore of the sign-in, at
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
        var session = _sessionStore.Session ?? await TryRestoreSignIn(uiContext, cancellationToken).Vhc();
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
    /// The password sign-in goes to the portal itself. Another method asks its identity provider for an ID token, never
    /// silently, and hands it to the portal; the provider's sheets have 5 minutes together, and an answer after them
    /// signs nobody in. A sign-in that passes also tries to register the device's restore credential, which does not
    /// fail the sign-in. A sign-out or another sign-in under way is done first. A password sign-in's second step waits
    /// only until another sign-in passes, a new first step starts, or a sign-out.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A second step's code came with no sign-in waiting for one, or the portal's answer carries no session token or
    /// user ID.
    /// </exception>
    /// <exception cref="TimeoutException">The identity provider's sheets gave no answer in 5 minutes.</exception>
    public async Task<SignInResult> SignIn(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        // Method selects among the wired providers by their self-declared ids — never a hardcoded one.
        var externalProvider = signInOptions.ProviderId == AuthProviders.Password
            ? null
            : FindExternalProvider(signInOptions.ProviderId) ?? throw new NotSupportedException(
                $"Sign-in provider is not supported. ProviderId: {signInOptions.ProviderId}");

        using var credentialLock = await _credentialLock.LockAsync(cancellationToken).Vhc();
        if (externalProvider == null)
            return await SignInWithPassword(uiContext, signInOptions, cancellationToken).Vhc();

        var idToken = await SignInExternal(externalProvider, uiContext, cancellationToken).Vhc();
        var session = await SignInToPortal(externalProvider, idToken, cancellationToken).Vhc();

        // a password sign-in's second step from before is another sign-in's, which must not complete over this one
        _pendingChallenge = null;
        await TryRegisterRestoreCredential(session, uiContext, cancellationToken).Vhc();
        return new SignInResult { State = SignInState.SignedIn };
    }

    // The identity provider's sign-in, waited for to its limit whatever the provider does with the token, as Android's
    // Credential Manager may never answer: an answer after it is dropped, never signed in, and only that limit is a
    // timeout; the caller's cancel stays a cancel
    private async Task<string> SignInExternal(IAuthenticationExternalProvider externalProvider, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        using var timeoutCancellationTokenSource = new CancellationTokenSource(ExternalSignInTimeout);
        using var linkedCancellationTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCancellationTokenSource.Token);

        var linkedToken = linkedCancellationTokenSource.Token;
        try {
            return await VhInvoker.WaitAsync(externalProvider.SignIn(uiContext, false, linkedToken),
                nameof(IAuthenticationExternalProvider.SignIn), linkedToken).Vhc();
        }
        catch (OperationCanceledException ex) when (timeoutCancellationTokenSource.IsCancellationRequested &&
                                                    !cancellationToken.IsCancellationRequested) {
            throw new TimeoutException("The identity provider's sign-in did not answer in time.", ex);
        }
    }

    /// <summary>
    /// The portal's own credential form (the account website's email + password) — two calls when
    /// the account uses a second factor: the first returns the challenge, the repeat carries only
    /// TwoFactorCode and completes the challenge held here. The portal never creates an account for
    /// this method, and its 401 is one answer for unknown email and wrong password alike. Under the credential lock.
    /// </summary>
    private async Task<SignInResult> SignInWithPassword(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        var apiClient = new PortalApiClient(_httpClient);
        PortalSignInResponse response;

        if (!string.IsNullOrEmpty(signInOptions.TwoFactorCode)) {
            var pendingChallenge = _pendingChallenge
                ?? throw new InvalidOperationException("There is no sign-in challenge to complete.");
            response = await apiClient.CompleteSessionChallenge(pendingChallenge.Token,
                signInOptions.TwoFactorCode, _packageName, cancellationToken).Vhc();
        }
        else {
            if (string.IsNullOrEmpty(signInOptions.UserName) || string.IsNullOrEmpty(signInOptions.Password))
                throw new ArgumentException("The password sign-in needs the email and the password.",
                    nameof(signInOptions));

            // a new first step: the second step waiting from before is no longer this sign-in's
            _pendingChallenge = null;
            response = await apiClient.CreateSessionWithPassword(signInOptions.UserName,
                signInOptions.Password, _packageName, cancellationToken).Vhc();
        }

        // the password was right but a second factor is due: hold the challenge, sign nothing in.
        // A kind this build cannot prompt for is refused here — holding it would strand the person
        // on a dialog that can only ask the wrong question.
        if (response.Challenge != null) {
            var state = response.Challenge.Type switch {
                PortalSignInChallenge.TypeTotp => SignInState.TotpRequired,
                _ => throw UnsupportedTwoFactor(response.Challenge.Type)
            };
            _pendingChallenge = response.Challenge;
            return new SignInResult { State = state };
        }

        _pendingChallenge = null;
        var session = _sessionStore.Install(response, AuthProviders.Password);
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
    /// It waits for a sign-in or a restore key's enrolment under way, so the key that enrolment made is the one
    /// retired, at most 30 seconds, and throws <see cref="TimeoutException"/> past them, having changed nothing. Then
    /// it records that no zero-tap restore signs the person back in on this install, and drops a password sign-in's
    /// second step waiting. It asks the portal to retire the device's restore key, then to revoke the session, each on
    /// its own, logging a failure; both carry that session's credential. Then it forgets the session, clears the
    /// device's restore credential, and signs out of the session's identity provider, or of every one where there was
    /// no session, logging their failures too; no sign-in comes in between. Each of those steps has 30 seconds of its
    /// own, a platform that never answers included; they run to their end, and a cancel comes back after them.
    /// </remarks>
    /// <exception cref="TimeoutException">A sign-in under way kept the credentials for 30 seconds.</exception>
    public async Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // on a limit of its own, not the caller's, as every step below: a sign-out canceled halfway left a key that
        // signs the person back in, or the session valid at the portal for good
        using var credentialLock = await LockCredentialsForSignOut().Vhc();

        // No zero-tap restore signs the person back in from here on: not one under way, nor one of a later process
        // where the steps below fail to retire or clear the key. A second step waiting is the person's signed out
        var session = _sessionStore.BeginSignOut();
        _restoreSignIn?.MarkChecked();
        _pendingChallenge = null;
        if (session != null)
            await RevokeSession(session).Vhc();

        _sessionStore.Forget();
        await ClearDeviceCredentials(uiContext, session).Vhc();

        // the local part done, a caller's cancel comes back as it came
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<AsyncLock.ILockAsyncResult> LockCredentialsForSignOut()
    {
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

    private async Task<PortalSession> SignInToPortal(IAuthenticationExternalProvider externalProvider,
        string idToken, CancellationToken cancellationToken)
    {
        // The wire discriminator tells the portal which IdP's keys verify this idToken. It is the
        // external provider's self-declared method id, sent VERBATIM — no mapping, no enumeration, so
        // a new provider (first- or third-party) needs no change here. Unknown ids are the portal's
        // to reject (fail-closed).
        var apiClient = new PortalApiClient(_httpClient);
        var response = await apiClient
            .CreateSession(externalProvider.ProviderId, idToken, _packageName, cancellationToken).Vhc();

        return _sessionStore.Install(response, externalProvider.ProviderId);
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

        _restoreCredentialProvider.TryDispose(LogLevel.Warning);
        _httpClient.Dispose();
    }
}
