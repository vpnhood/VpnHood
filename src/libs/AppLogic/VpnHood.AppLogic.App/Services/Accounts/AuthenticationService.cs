using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Services.Accounts;

// The account provider's sign-in, which its provider owns and disposes
internal class AuthenticationService(
    AccountService accountService,
    IAuthenticationProvider accountProvider)
{
    public IReadOnlyList<string> ProviderIds => accountProvider.ProviderIds;
    public string? UserId => accountProvider.UserId;

    public Task<Uri?> GetPasswordResetUrl(CancellationToken cancellationToken)
    {
        return accountProvider.GetPasswordResetUrl(cancellationToken);
    }

    public Task<SignInMethods> GetSignInMethods(CancellationToken cancellationToken)
    {
        return accountProvider.GetSignInMethods(cancellationToken);
    }

    /// <summary>
    /// Zero-tap sign-in restoration probe: when nobody is signed in, asking the provider for an
    /// access token is its cue to try re-establishing a session silently (a restored device may
    /// hold a credential that signs back in with no interaction, and a page in the browser may have
    /// answered a sign-in whose app the system had ended). Cheap after the first call - the
    /// provider attempts a restore once per process, and once more by <see cref="GetSessionAfterNetworkChange"/>.
    /// True when a session exists afterwards.
    /// </summary>
    public async Task<bool> TryRestoreSession(CancellationToken cancellationToken)
    {
        if (UserId != null)
            return true;
        var session = await accountProvider.GetSession(cancellationToken).Vhc();
        return session != null;
    }

    /// <summary>
    /// The session, asked for once the VPN is connected, so a backend the network blocks is in reach: the provider
    /// asks again what got no answer before, a new device's restore where nobody is signed in, and the registration of
    /// the restore credential where somebody is. The account is read from its file here while nothing it holds has
    /// expired, so the provider might never be asked otherwise.
    /// </summary>
    public Task<AuthenticationSession?> GetSessionAfterNetworkChange(CancellationToken cancellationToken)
    {
        return accountProvider.GetSessionAfterNetworkChange(cancellationToken);
    }

    // the signed-in account with its credential, read together, or null
    public Task<AuthenticationSession?> GetSession(CancellationToken cancellationToken)
    {
        return accountProvider.GetSession(cancellationToken);
    }

    public async Task<SignInResult> SignIn(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        var result = await SignInProvider(uiContext, signInOptions, cancellationToken).Vhc();

        // anything but SignedIn means NOTHING is signed in yet — the caller repeats SignIn with the
        // second-factor code; refreshing or querying the store now would be work for nobody
        if (result.State != SignInState.SignedIn)
            return result;

        await accountService.Refresh(cancellationToken).Vhc();

        // The quiet half of "coming back" (lifecycle §7): right after the session is established,
        // ask the store what this store account owns and present anything the backend does not
        // already know. Fire-and-forget by design — sign-in never waits for it, its failure never
        // fails the sign-in, presenting a known purchase is an idempotent no-op backend-side, and
        // the visible Restore control stays as the retry. It must be the SILENT kind of store
        // query (both providers read what the device already knows; nothing may prompt for store
        // credentials on every sign-in), and it is skipped only when a store subscription is
        // already known — a code-served account still asks, because the home store's subscription
        // outranks the code (lifecycle §8).
        _ = TrySilentRestore(uiContext, CancellationToken.None);
        return result;
    }

    // The provider's sign-in, an account switch too, once the upload under way has stopped and every code not uploaded
    // yet is the device's, under the upload lock until the session has changed (AccountService.BeginSessionChange).
    // Admitted, it releases the codes whatever follows; canceled before its turn, it changes nothing
    private async Task<SignInResult> SignInProvider(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        using var sessionChange = await accountService.BeginSessionChange(cancellationToken).Vhc();
        return await accountProvider.SignIn(uiContext, signInOptions, cancellationToken).Vhc();
    }

    // the provider's sign-out, as SignInProvider makes its sign-in, whose turn its caller's cancel never ends: the
    // device's part of a sign-out is made whatever the caller's wait
    private async Task SignOutProvider(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        using var sessionChange = await accountService.BeginSessionChange(CancellationToken.None).Vhc();
        await accountProvider.SignOut(uiContext, cancellationToken).Vhc();
    }

    private async Task TrySilentRestore(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        try {
            var billingService = accountService.BillingService;
            if (billingService is null ||
                await accountService.HasSubscription(useCache: true, cancellationToken).Vhc())
                return;

            await billingService.RestorePurchase(uiContext, cancellationToken).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "The silent post-sign-in store query restored nothing.");
        }
    }

    // the refresh after a sign-out reads no account, as nobody is signed in: seconds, kept apart from the caller's wait
    private static readonly TimeSpan SignOutRefreshTimeout = TimeSpan.FromSeconds(30);

    public async Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        try {
            await SignOutProvider(uiContext, cancellationToken).Vhc();
        }
        catch (TimeoutException) {
            // the provider, or another sign-in's change of session, held the sign-out off, and nothing changed: a
            // refresh would only hide why
            throw;
        }
        catch (Exception) {
            await RefreshAfterSignOut().Vhc();
            throw;
        }

        await RefreshAfterSignOut().Vhc();
    }

    // The refresh finds no account and takes the account-sourced access code with it: to its end, on a limit of its
    // own, also after a canceled sign-out, whose provider has forgotten the session by then. On the caller's token it
    // was cut short, and the device kept using the account's premium code
    private async Task RefreshAfterSignOut()
    {
        using var refreshCancellationTokenSource = new CancellationTokenSource(SignOutRefreshTimeout);
        await accountService.Refresh(refreshCancellationTokenSource.Token).Vhc();
    }
}
