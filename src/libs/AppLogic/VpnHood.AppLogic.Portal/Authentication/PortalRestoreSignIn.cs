using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Portal.Authentication;

// The one automatic attempt at zero-tap sign-in restoration, made the first time anything asks for a session while
// nobody is signed in. Once per install: a restore key reaches a device only through the device's own restore, before
// the app's first start, so no later start can find one, and asking on each would cost a portal call per start of every
// signed-out install. Only an attempt that got no answer is made again: once more in this run, after a network change
// (PortalAuthenticationProvider.GetSessionAfterNetworkChange), and by the next process. One at a time: a reader that
// comes during it waits for its answer, with or without a window, where it read nobody signed in
internal sealed class PortalRestoreSignIn(
    HttpClient httpClient,
    PortalSessionStore sessionStore,
    Storage accountStorage,
    IRestoreCredentialProvider restoreCredentialProvider,
    string packageName)
{
    // Written once this install has had its final answer to zero-tap restoration. It must live where a device restore
    // never copies it, as the session does: a copied mark would skip the one check that can find a key, on the restored
    // device
    private const string RestoreCheckedFileName = "restoreChecked.txt";

    // the revoke of a session the restore got but may not keep, which takes seconds
    private static readonly TimeSpan RevokeTimeout = TimeSpan.FromSeconds(30);

    private readonly AsyncLock _lock = new();

    // The session this call restored and signed in, or null: no window to start the attempt, no key, no answer, or a
    // sign-in or sign-out first, which win. A caller that gives up leaves the attempt to the next ask. probeTimeout:
    // the time of the portal's options and the platform's answer together, past which the attempt counts as unanswered
    public async Task<PortalSession?> TryRestore(IUiContext? uiContext, TimeSpan probeTimeout,
        CancellationToken cancellationToken)
    {
        // a reader without a window waits for an attempt under way, and its caller reads the answer; only a window
        // starts one
        using var restoreLock = await _lock.LockAsync(cancellationToken).Vhc();
        if (uiContext == null || !sessionStore.TryTakeRestoreTurn(out var revision) ||
            accountStorage.Read(RestoreCheckedFileName) != null)
            return null;

        PortalSession? session;
        try {
            session = await SignInWithRestoreCredentialTwice(uiContext, revision, probeTimeout, cancellationToken)
                .Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            sessionStore.ReturnRestoreTurn(revision);
            throw;
        }
        catch (Exception ex) {
            // the portal's refusal, twice, is final (a retired key, a deleted account): every later start would be
            // refused the same way; no network, a busy portal or a platform that never answered is worth another try
            if (ex is ApiException { StatusCode: (int)HttpStatusCode.Unauthorized })
                MarkChecked();

            VhLogger.Instance.LogWarning(ex, "The restore-credential sign-in did not complete.");
            return null;
        }

        if (session == null) {
            MarkChecked();
            return null;
        }

        // the session first: an app that ended between the two would never ask for its key again
        var restoredSession = sessionStore.TryInstallRestored(session, revision);
        MarkChecked();
        if (restoredSession == null) {
            VhLogger.Instance.LogInformation(
                "The restored credential's session is not kept: a sign-in or sign-out came while it was asked.");

            _ = TryRevoke(session);
            return null;
        }

        VhLogger.Instance.LogInformation("Signed in via the restored credential (zero-tap).");
        return restoredSession;
    }

    // The final answer to zero-tap restoration, recorded, as a deliberate sign-out records it too: no later process of
    // this install asks again. A write that fails is logged, and a later process asks again
    public void MarkChecked()
    {
        try {
            accountStorage.Write(RestoreCheckedFileName, DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not record the zero-tap restore's final answer.");
        }
    }

    // The portal answers a challenge past its ten minutes, as after a suspended app, with the same 401 as a retired
    // key: once more, with fresh options and a fresh assertion, before the refusal counts as final
    private async Task<PortalSession?> SignInWithRestoreCredentialTwice(IUiContext uiContext, int revision,
        TimeSpan probeTimeout, CancellationToken cancellationToken)
    {
        try {
            return await SignInWithRestoreCredential(uiContext, revision, probeTimeout, cancellationToken).Vhc();
        }
        catch (ApiException ex) when (ex.StatusCode == (int)HttpStatusCode.Unauthorized) {
            VhLogger.Instance.LogInformation(ex, "The portal refused the restore credential. Asking once more.");
            return await SignInWithRestoreCredential(uiContext, revision, probeTimeout, cancellationToken).Vhc();
        }
    }

    // The restore-credential ceremony: the portal's request options go to the platform verbatim, its assertion comes
    // back verbatim, and the answer is the session every other form returns, not signed in yet. Null when this device
    // holds no restore credential, or where a sign-in or sign-out came while the platform answered: the portal makes no
    // session the restore may not keep
    private async Task<PortalSession?> SignInWithRestoreCredential(IUiContext uiContext, int revision,
        TimeSpan probeTimeout, CancellationToken cancellationToken)
    {
        // The portal's options and the platform's assertion on one limit, as every signed-out reader waits for them:
        // past it, the attempt counts as unanswered. A network that blocks the portal may hold the request for long
        using var timeoutCancellationTokenSource = new CancellationTokenSource(probeTimeout);
        using var linkedCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeoutCancellationTokenSource.Token);

        // The options take no session: their refusal is no answer about the key, so it counts as no answer, for the
        // next process to ask again, never as the key's refusal that ends the asking for good
        var linkedToken = linkedCancellationTokenSource.Token;
        var apiClient = new PortalApiClient(httpClient);
        var options = await CreateAssertionOptions(apiClient, linkedToken).Vhc();
        var assertionResponseJson = await VhInvoker.WaitAsync(
            restoreCredentialProvider.TryGet(uiContext, options.RequestJson, linkedToken),
            nameof(IRestoreCredentialProvider.TryGet), linkedToken).Vhc();

        if (assertionResponseJson == null || !sessionStore.HoldsRestoreTurn(revision))
            return null;

        var response = await apiClient
            .CreateSessionWithRestoreCredential(assertionResponseJson, packageName, cancellationToken).Vhc();

        return PortalSessionStore.BuildRestoredSession(response);
    }

    private async Task<PortalRestoreCredentialOptions> CreateAssertionOptions(PortalApiClient apiClient,
        CancellationToken cancellationToken)
    {
        try {
            return await apiClient.CreateRestoreCredentialAssertionOptions(packageName, cancellationToken).Vhc();
        }
        catch (ApiException ex) when (ex.StatusCode == (int)HttpStatusCode.Unauthorized) {
            throw new InvalidOperationException("The portal refused the restore's options.", ex);
        }
    }

    // A session the portal made for a restore that may not keep it, revoked by its own credential, never by the session
    // signed in: unrevoked, it stays valid at the portal for good. Best-effort, on a limit of its own
    private async Task TryRevoke(PortalSession session)
    {
        try {
            using var timeoutCancellationTokenSource = new CancellationTokenSource(RevokeTimeout);
            var apiClient = new PortalApiClient(httpClient, session.AccessToken);
            await apiClient.DeleteCurrentSession(timeoutCancellationTokenSource.Token).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not revoke the restored session that was not kept.");
        }
    }
}
