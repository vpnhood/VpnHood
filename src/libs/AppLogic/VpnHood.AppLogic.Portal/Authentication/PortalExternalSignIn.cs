using System.Security.Cryptography;
using System.Text;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Portal.Authentication;

/// <summary>
/// One sign-in at an <see cref="IAuthenticationExternalProvider"/>, from its start to its ID token. It outlives the call that
/// began it where the app's UI has to open the provider's page: the calls that follow wait for it, a while each.
/// </summary>
internal sealed class PortalExternalSignIn : IDisposable
{
    private readonly CancellationTokenSource _abandonCts = new();
    private readonly CancellationToken _abandonToken;
    private readonly TaskCompletionSource<Uri> _pageUrl = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly RemotePageProvider? _remotePage;
    private bool _disposed;

    // The provider begins as it is first waited for: whoever may end the sign-in knows of it before its person sees anything
    private readonly Lazy<Task<string>> _idToken;

    /// <summary>What the portal calls the provider, whose ID token it takes.</summary>
    public string ProviderId { get; }

    /// <summary>
    /// What the portal gets beside the ID token of a sign-in on the device: the token has its SHA-256 alone, so a copy of the token
    /// signs nobody in. <see langword="null"/> for the portal's page, whose token is good once.
    /// </summary>
    public string? Nonce { get; }

    /// <summary>Whether the provider failed, and its person didn't give the sign-in up.</summary>
    public bool HasFailed => _idToken is { IsValueCreated: true, Value.IsFaulted: true };

    /// <summary>
    /// The page that the UI has to open, or <see langword="null"/>. Its address is no other sign-in's, so a call names the
    /// sign-in by it.
    /// </summary>
    public Uri? PageUrl => _pageUrl.Task.IsCompletedSuccessfully ? _pageUrl.Task.Result : null;

    /// <param name="provider">Who signs the person in.</param>
    /// <param name="uiContext">The window, or <see langword="null"/> where none is open.</param>
    /// <param name="signInOptions">What the person chose.</param>
    /// <param name="settings">What the portal says of the provider, or <see langword="null"/> for one that can't be asked.</param>
    public PortalExternalSignIn(IAuthenticationExternalProvider provider, IUiContext? uiContext, SignInOptions signInOptions,
        PortalAuthProvider? settings)
    {
        ProviderId = provider.ProviderId;
        Nonce = ProviderId == AuthProviders.OpenId ? null : RandomNumberGenerator.GetHexString(64, lowercase: true);
        _remotePage = provider as RemotePageProvider;
        _abandonToken = _abandonCts.Token;
        _idToken = new Lazy<Task<string>>(() => SignIn(provider, uiContext, new ExternalSignInOptions {
            ProviderId = signInOptions.ProviderId,
            IsSignUp = signInOptions.IsSignUp,
            ClientId = settings?.ClientId,
            Nonce = Nonce == null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Nonce))),
            HidesIdentityProviders = ProviderId == AuthProviders.OpenId && settings?.IdentityProviders?.Count == 0,
            Issuer = settings?.Issuer,
            Scope = settings?.Scope,
            SignedInUrl = settings?.SignedInUrl,
            OpenPage = pageUrl => _pageUrl.TrySetResult(pageUrl)
        }, _abandonToken));
    }

    /// <summary>
    /// Whether a call that goes on with a sign-in means this one: by its page, or by the address that the browser of another device
    /// came back to.
    /// </summary>
    public bool IsOf(Uri pageUrl)
    {
        return PageUrl == pageUrl || _remotePage?.IsReturn(pageUrl) == true;
    }

    /// <summary>
    /// Takes the address that the browser of another device came back to, and gives where it goes on to; <see langword="null"/>
    /// where there is nothing more for a browser to do, as in any other sign-in.
    /// </summary>
    public async Task<Uri?> TakeReturn(Uri pageUrl, CancellationToken cancellationToken)
    {
        if (_remotePage?.IsReturn(pageUrl) != true)
            return null;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _abandonToken);
        return await _remotePage.TakeReturn(pageUrl, linkedCts.Token).Vhc();
    }

    /// <summary>
    /// Waits for the ID token, and gives <see langword="null"/> while the person is on a page that the UI opens.
    /// </summary>
    /// <param name="pageWaitTimeout">
    /// How long to wait for the page once it is open; <see langword="null"/> in the call that began the sign-in, which tells the
    /// UI of the page at once.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public async Task<string?> WaitForIdToken(TimeSpan? pageWaitTimeout, CancellationToken cancellationToken)
    {
        var idToken = _idToken.Value;
        var waitEnd = pageWaitTimeout is { } timeout ? Task.Delay(timeout, cancellationToken) : _pageUrl.Task;
        await Task.WhenAny(idToken, waitEnd).WaitAsync(cancellationToken).Vhc();
        if (idToken.IsCompleted)
            return await idToken.Vhc();

        cancellationToken.ThrowIfCancellationRequested(); // the wait's end may be the cancel's
        return null;
    }

    // The provider's sign-in, waited for to its limit whatever the provider does with the token, as Android's Credential
    // Manager may never answer: an answer after it is dropped, never signed in, and only that limit is a timeout; a cancel
    // stays a cancel
    private static async Task<string> SignIn(IAuthenticationExternalProvider provider, IUiContext? uiContext,
        ExternalSignInOptions options, CancellationToken abandonToken)
    {
        abandonToken.ThrowIfCancellationRequested();
        using var timeoutCts = new CancellationTokenSource(provider.SignInTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(abandonToken, timeoutCts.Token);
        var linkedToken = linkedCts.Token;
        try {
            return await VhInvoker.WaitAsync(provider.SignIn(uiContext, options, linkedToken),
                nameof(IAuthenticationExternalProvider.SignIn), linkedToken).Vhc();
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested && !abandonToken.IsCancellationRequested) {
            throw new TimeoutException("The identity provider's sign-in did not answer in time.", ex);
        }
    }

    /// <summary>Ends the sign-in, if it still goes on: nothing that the provider or its page answers is taken any more.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // a failure that nobody waits for any more goes unseen, as the sign-in was given up
        if (_idToken.IsValueCreated)
            _ = _idToken.Value.ContinueWith(x => x.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        _abandonCts.TryCancel();
        _abandonCts.Dispose();
    }
}
