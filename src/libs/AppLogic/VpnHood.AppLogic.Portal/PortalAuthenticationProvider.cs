using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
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
    /// <summary>
    /// The method id a restore-credential session is recorded under. Local bookkeeping only - it is
    /// never a wire discriminator (the restore form has its own request shape) and never a UI
    /// choice, so it deliberately does not appear in AuthProviders.
    /// </summary>
    private const string RestoreCredentialMethodId = "restorecredential";
    private const string SessionFileName = "portalSession.json";

    /// <summary>
    /// Written once this install has had its final answer to zero-tap restoration. It must live where
    /// a device restore never copies it, as the session does: a copied mark would skip the one check
    /// that can find a key, on the restored device.
    /// </summary>
    private const string RestoreCheckedFileName = "restoreChecked.txt";

    private bool _disposed;
    private bool _restoreSignInAttempted;
    private bool _restoreEnrolAttempted;
    private Task? _restoreEnrolTask;
    private readonly IRestoreCredentialProvider? _restoreCredentialProvider;
    private readonly IReadOnlyList<IAuthenticationExternalProvider> _authenticationExternalProviders;
    private readonly Storage _accountStorage;
    private readonly HttpClient _httpClient;
    private readonly string _packageName;
    private readonly Lock _sessionLock = new();

    // a sign-out's own limit for its revokes and for its device's credentials, each of which takes seconds
    private static readonly TimeSpan SignOutStepTimeout = TimeSpan.FromSeconds(30);
    private PortalSession? _session;
    private PortalSignInChallenge? _pendingChallenge;

    /// <inheritdoc/>
    /// <remarks>
    /// They are the external providers' own IDs, in their order, then <see cref="AuthProviders.Password"/>, the portal's
    /// own email and password sign-in; an identity provider's ID reaches the portal as it is.
    /// </remarks>
    public IReadOnlyList<string> ProviderIds { get; }

    /// <inheritdoc/>
    public string? UserId => Session?.UserId;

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
        _accountStorage = storage.OpenStorage("account");
        _packageName = packageName;
        _authenticationExternalProviders = authenticationExternalProviders;
        _restoreCredentialProvider = restoreCredentialProvider;
        ProviderIds = authenticationExternalProviders.Select(x => x.ProviderId)
            .Append(AuthProviders.Password)
            .ToArray();
        if (ProviderIds.Distinct().Count() != ProviderIds.Count)
            throw new ArgumentException("Multiple external providers declare the same sign-in method id.",
                nameof(authenticationExternalProviders));

        // Its own client, for its own calls (sign in, revoke, the password-reset page) — never handed out.
        var handler = new HttpClientHandler();
        if (ignoreSslVerification) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        _httpClient = new HttpClient(handler) { BaseAddress = portalBaseUrl };

        _session = _accountStorage.TryReadJson<PortalSession>(SessionFileName, logger: VhLogger.Instance);
    }

    private PortalSession? Session {
        get => _session;
        set {
            // the file and the field must not disagree: a rejected session can now be dropped from an
            // in-flight request while the UI thread is signing in or out
            lock (_sessionLock) {
                _session = value;
                if (value == null)
                    _accountStorage.Delete(SessionFileName);
                else
                    _accountStorage.Write(SessionFileName, JsonSerializer.Serialize(value));
            }
        }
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
        lock (_sessionLock) {
            // a sign-in may have replaced the session while that request was in flight; only the
            // session the portal actually rejected is dropped
            if (_session == null || _session.AccessToken != accessToken)
                return;

            VhLogger.Instance.LogWarning(
                "The portal no longer accepts this session. Signing out on this device.");
            Session = null;
        }
    }

    private async Task<PortalSession?> TryGetSession(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // nobody is signed in: the one chance for zero-tap sign-in restoration - a restored
        // device may hold a credential that signs back in with no interaction at all
        if (Session == null)
            return await TryRestoreSignIn(uiContext, cancellationToken).Vhc();

        // opportunistic enrolment for sessions that predate zero-tap restoration: a device that is
        // already signed in never signs in again, so this is its only chance to grow a restore key.
        // Once per process, fire-and-forget - enrolment is silent and must never delay a caller.
        if (Session.RestoreCredentialId == null && !_restoreEnrolAttempted &&
            _restoreCredentialProvider != null && uiContext != null) {
            _restoreEnrolAttempted = true;
            _ = TryRegisterRestoreCredential(uiContext, CancellationToken.None);
        }

        // Never renewed: a session has no time limit at the portal and lasts until the portal refuses
        // it (InvalidateAccessToken). A silent sign-in here would make a new account for a person who
        // deleted theirs on another device.
        return Session;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It gives the portal's session token. Where nobody is signed in, it first tries a zero-tap restore of the
    /// sign-in, at most once per run, and only with a restore credential provider, a window, and no final answer
    /// recorded in an earlier run; it gives <see langword="null"/> where that fails, and throws for a caller's cancel,
    /// which leaves the try to the next ask. Sign-in itself must not go through here: its 401 means "wrong
    /// credentials", not "dead session".
    /// </remarks>
    public async Task<string?> GetAccessToken(CancellationToken cancellationToken)
    {
        // The one window read below the API: every portal request asks for the token, and none of
        // their callers holds a window to pass. Only a zero-tap restore or a restore-credential
        // enrolment uses it.
        var session = await TryGetSession(AppUiContext.Context, cancellationToken).Vhc();
        return session?.AccessToken;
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
    /// silently, and hands it to the portal. A sign-in that passes also tries to register the device's restore
    /// credential, which does not fail the sign-in.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A second step's code came with no sign-in waiting for one, or the portal's answer carries no session token or
    /// user ID.
    /// </exception>
    public async Task<SignInResult> SignIn(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        if (signInOptions.ProviderId == AuthProviders.Password)
            return await SignInWithPassword(uiContext, signInOptions, cancellationToken).Vhc();

        // Method selects among the wired providers by their self-declared ids — never a hardcoded one.
        var externalProvider = FindExternalProvider(signInOptions.ProviderId)
            ?? throw new NotSupportedException($"Sign-in provider is not supported. ProviderId: {signInOptions.ProviderId}");

        var idToken = await externalProvider.SignIn(uiContext, false, cancellationToken).Vhc();
        await SignInToPortal(externalProvider, idToken, cancellationToken).Vhc();
        await TryRegisterRestoreCredential(uiContext, cancellationToken).Vhc();
        return new SignInResult { State = SignInState.SignedIn };
    }

    /// <summary>
    /// The portal's own credential form (the account website's email + password) — two calls when
    /// the account uses a second factor: the first returns the challenge, the repeat carries only
    /// TwoFactorCode and completes the challenge held here. The portal never creates an account for
    /// this method, and its 401 is one answer for unknown email and wrong password alike.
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
        Session = BuildSession(response, AuthProviders.Password);
        await TryRegisterRestoreCredential(uiContext, cancellationToken).Vhc();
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
    /// It asks the portal to retire the device's restore key, then to revoke the session, each on its own, logging a
    /// failure; both carry that session's credential, whatever is signed in by then. Then it forgets that session, not
    /// one signed in meanwhile, clears the device's restore credential, and signs out of the session's identity
    /// provider, or of every one where there was no session, logging their failures too; those local steps run to
    /// their end, and a cancel comes back after them.
    /// </remarks>
    public async Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // Best-effort server-side revoke; local sign-out must succeed regardless. By the session's own credential: the
        // current one is a sign-in's made meanwhile, or none once the portal refused the first call, which asked a
        // zero-tap restore for the second
        var session = Session;
        if (session != null) {
            // on a limit of their own, not the caller's: a sign-out canceled halfway forgot the session here and left
            // it valid at the portal for good
            var apiClient = new PortalApiClient(_httpClient, session.AccessToken);
            using var revokeCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
            var revokeToken = revokeCancellationTokenSource.Token;

            // retire this device's restore key first - it needs the session that is about to die; a key the portal
            // fails to retire must not keep the session alive there
            if (session.RestoreCredentialId != null) {
                try {
                    await apiClient.DeleteRestoreCredential(session.RestoreCredentialId, revokeToken).Vhc();
                }
                catch (Exception ex) {
                    VhLogger.Instance.LogWarning(ex, "Could not retire the device's restore key at the portal.");
                }
            }

            try {
                await apiClient.DeleteCurrentSession(revokeToken).Vhc();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not revoke the portal session.");
            }
        }

        // That session forgotten, by its credential, as a restore key's enrolment meanwhile renews the session's
        // object with the same one; the setter deletes the session file. A sign-in made during the revokes is
        // another's, which keeps the device's credentials too
        bool isForgotten;
        lock (_sessionLock) {
            // none by now, as when a refused request dropped it, is no successor either
            isForgotten = _session == null || _session.AccessToken == session?.AccessToken;
            if (isForgotten)
                Session = null;
        }

        if (isForgotten)
            await ClearDeviceCredentials(uiContext, session).Vhc();

        // the local part done, a caller's cancel comes back as it came
        cancellationToken.ThrowIfCancellationRequested();
    }

    // The device's credentials, after a sign-out, cleared on a limit of their own, not the caller's: one stopped halfway
    // would leave a key that signs the person back in. Each step is quick, and logged where it fails or times out
    private async Task ClearDeviceCredentials(IUiContext? uiContext, PortalSession? session)
    {
        using var clearCancellationTokenSource = new CancellationTokenSource(SignOutStepTimeout);
        var clearToken = clearCancellationTokenSource.Token;

        // the device-held restore key must not outlive a deliberate sign-out: it would silently
        // sign the person back in on the next restored device
        if (_restoreCredentialProvider != null) {
            try {
                await _restoreCredentialProvider.Clear(uiContext, clearToken).Vhc();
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
                await externalProvider.SignOut(uiContext, clearToken).Vhc();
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

        var session = BuildSession(response, externalProvider.ProviderId);
        Session = session;
        return session;
    }

    /// <summary>A sign-in answer that must BE a session (never a challenge) becomes the persisted one.</summary>
    private static PortalSession BuildSession(PortalSignInResponse response, string providerId)
    {
        return new PortalSession {
            AccessToken = response.AccessToken
                ?? throw new InvalidOperationException("The portal sign-in answer carries no session token."),
            UserId = response.UserId
                ?? throw new InvalidOperationException("The portal sign-in answer carries no user id."),
            ProviderId = providerId
        };
    }

    /// <summary>
    /// The one automatic attempt at zero-tap sign-in restoration, made the first time anything asks
    /// for a session while nobody is signed in. Once per install: a restore key reaches a device only
    /// through the device's own restore, before the app's first start, so no later start can find one,
    /// and asking on each would cost a portal call per start of every signed-out install. Only an
    /// attempt that got no answer is made again, by the next process. A person who signed out
    /// deliberately must stay signed out: the sign-out cleared the key.
    /// </summary>
    private async Task<PortalSession?> TryRestoreSignIn(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        if (_restoreSignInAttempted || _restoreCredentialProvider == null || uiContext == null)
            return null;
        _restoreSignInAttempted = true;

        if (_accountStorage.Read(RestoreCheckedFileName) != null)
            return null;

        try {
            PortalSession? session;
            try {
                session = await SignInWithRestoreCredential(uiContext, cancellationToken).Vhc();
            }
            // The portal answers a challenge past its ten minutes, as after a suspended app, with the same 401 as a
            // retired key: once more, with fresh options and a fresh assertion, before the refusal counts as final
            catch (ApiException ex) when (ex.StatusCode == (int)HttpStatusCode.Unauthorized) {
                VhLogger.Instance.LogInformation(ex, "The portal refused the restore credential. Asking once more.");
                session = await SignInWithRestoreCredential(uiContext, cancellationToken).Vhc();
            }

            _accountStorage.Write(RestoreCheckedFileName, DateTime.UtcNow.ToString("O"));
            if (session != null)
                VhLogger.Instance.LogInformation("Signed in via the restored credential (zero-tap).");
            return session;
        }
        // a caller that gave up leaves the attempt to the next ask, where it spent the run's only one
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            _restoreSignInAttempted = false;
            throw;
        }
        catch (Exception ex) {
            // the portal's refusal, twice, is final (a retired key, a deleted account): every later start
            // would be refused the same way; no network or a busy portal is worth another try
            if (ex is ApiException { StatusCode: (int)HttpStatusCode.Unauthorized })
                _accountStorage.Write(RestoreCheckedFileName, DateTime.UtcNow.ToString("O"));

            VhLogger.Instance.LogWarning(ex, "The restore-credential sign-in did not complete.");
            return null;
        }
    }

    /// <summary>
    /// The restore-credential ceremony: the portal's request options go to the platform verbatim,
    /// its assertion comes back verbatim, and the answer is the same session every other form
    /// returns. Null when this device holds no restore credential.
    /// </summary>
    private async Task<PortalSession?> SignInWithRestoreCredential(IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        if (_restoreCredentialProvider == null)
            return null;

        // The options take no session: their refusal is no answer about the key, so it counts as no answer, for the
        // next process to ask again, never as the key's refusal that ends the asking for good
        var apiClient = new PortalApiClient(_httpClient);
        PortalRestoreCredentialOptions options;
        try {
            options = await apiClient.CreateRestoreCredentialAssertionOptions(_packageName, cancellationToken).Vhc();
        }
        catch (ApiException ex) when (ex.StatusCode == (int)HttpStatusCode.Unauthorized) {
            throw new InvalidOperationException("The portal refused the restore's options.", ex);
        }
        var assertionResponseJson = await _restoreCredentialProvider
            .TryGet(uiContext, options.RequestJson, cancellationToken).Vhc();
        if (assertionResponseJson == null)
            return null;

        var response = await apiClient
            .CreateSessionWithRestoreCredential(assertionResponseJson, _packageName, cancellationToken).Vhc();
        Session = BuildSession(response, RestoreCredentialMethodId);

        // re-register so the chain continues from THIS device - and so the session learns the
        // credential id it must retire on sign-out
        await TryRegisterRestoreCredential(uiContext, cancellationToken).Vhc();
        return Session;
    }

    /// <summary>
    /// Register (or silently replace) this device's restore credential for the signed-in session -
    /// what makes the NEXT device's zero-tap sign-in possible. Best-effort by design: a person who
    /// just signed in must never be signed out again because a background enrolment failed.
    /// </summary>
    private Task TryRegisterRestoreCredential(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // Single-flight: the zero-tap path and the opportunistic path can both ask for enrolment in
        // the same startup, and each platform Create mints a NEW key - two racing enrolments leave a
        // dead credential row behind. One at a time, and a session that already carries its
        // credential id needs nothing.
        lock (_sessionLock) {
            if (_restoreEnrolTask is { IsCompleted: false })
                return _restoreEnrolTask;
            if (_restoreCredentialProvider == null || Session == null || Session.RestoreCredentialId != null)
                return Task.CompletedTask;
            // before the core runs: its own authenticated calls re-enter TryGetSession on this very
            // thread (the lock is reentrant), and without the flag the opportunistic trigger there
            // would start a SECOND enrolment before this one's task is even assigned
            _restoreEnrolAttempted = true;
            _restoreEnrolTask = RegisterRestoreCredentialCore(uiContext, cancellationToken);
            return _restoreEnrolTask;
        }
    }

    private async Task RegisterRestoreCredentialCore(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var session = Session;
        if (_restoreCredentialProvider == null || session == null)
            return;

        try {
            var apiClient = new PortalApiClient(_httpClient, this);
            var options = await apiClient.CreateRestoreCredentialRegistrationOptions(cancellationToken).Vhc();
            var responseJson = await _restoreCredentialProvider
                .Create(uiContext, options.RequestJson, cancellationToken).Vhc();
            var registered = await apiClient.CreateRestoreCredential(responseJson, cancellationToken).Vhc();

            lock (_sessionLock) {
                // a sign-in may have replaced the session while the enrolment was in flight; the
                // credential id belongs only to the session it was registered under
                if (_session?.AccessToken == session.AccessToken)
                    Session = new PortalSession {
                        AccessToken = session.AccessToken,
                        UserId = session.UserId,
                        ProviderId = session.ProviderId,
                        RestoreCredentialId = registered.CredentialId
                    };
            }
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex,
                "Could not register the restore credential. Zero-tap sign-in restoration will not cover this device.");
        }
    }

    private IAuthenticationExternalProvider? FindExternalProvider(string providerId)
    {
        return _authenticationExternalProviders.FirstOrDefault(x => x.ProviderId == providerId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It disposes the identity providers, the restore credential's provider and its HTTP client; a second call does
    /// nothing.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        foreach (var externalProvider in _authenticationExternalProviders)
            externalProvider.Dispose();
        _restoreCredentialProvider?.Dispose();
        _httpClient.Dispose();
    }
}
