using System.Web;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Portal.Authentication;

/// <summary>
/// Signs a person in on the portal's own page with the browser of another device, as a TV's person with the phone that is paired
/// with it: the browser goes from the app's page to the portal's, and comes back. One is made for each such sign-in.
/// </summary>
/// <remarks>
/// The browser reaches this device without encryption, so no answer goes that way (RFC 9700, 2.6). It first brings a challenge,
/// which this device alone can meet at the portal, and goes on with the proof: a sign-in that a stranger began and mailed somebody
/// the address of ends there. At last it brings nothing but the sign-in's own state, and this device asks the portal itself.
/// </remarks>
internal sealed class RemotePageProvider(Uri redirectUrl, Uri returnUrl) : IAuthenticationExternalProvider
{
    private readonly TaskCompletionSource _isBack = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OpenIdCodeFlow? _flow;
    private Uri? _pageUri;

    /// <inheritdoc/>
    public string ProviderId => AuthProviders.OpenId;

    /// <inheritdoc/>
    public bool IsPageOpenedByUi => true;

    /// <inheritdoc/>
    public TimeSpan SignInTimeout => OpenIdCodeFlow.Timeout;

    /// <inheritdoc/>
    public async Task<string> SignIn(IUiContext? uiContext, ExternalSignInOptions signInOptions, CancellationToken cancellationToken)
    {
        var flow = OpenIdCodeFlow.Create(signInOptions, redirectUrl);
        var pageUri = await flow.CreatePageUri(signInOptions, returnUrl.Authority, cancellationToken).Vhc();
        _flow = flow;
        _pageUri = pageUri;
        signInOptions.OpenPage(pageUri);

        await _isBack.Task.WaitAsync(cancellationToken).Vhc();
        return await flow.RedeemOnDevice(cancellationToken).Vhc();
    }

    /// <summary>
    /// Whether the browser came back to the UI by this sign-in, whose page has the same word in its own address. Anybody in the
    /// network may open an address of the UI's.
    /// </summary>
    public bool IsReturn(Uri url)
    {
        return url.GetLeftPart(UriPartial.Authority) == returnUrl.GetLeftPart(UriPartial.Authority) && _flow?.IsAnswer(url) == true;
    }

    /// <summary>Takes the address that the browser came back to, one of <see cref="IsReturn"/>.</summary>
    /// <returns>
    /// Where the browser goes on to, or <see langword="null"/> once it is back for good, and the sign-in ends one way or the other.
    /// </returns>
    public async Task<Uri?> TakeReturn(Uri url, CancellationToken cancellationToken)
    {
        if (_flow is not { } flow || _pageUri is not { } pageUri)
            throw new InvalidOperationException("The sign-in has no page yet.");

        if (HttpUtility.ParseQueryString(url.Query)["challenge"] is not { } challenge) {
            _isBack.TrySetResult();
            return null;
        }

        var proof = await flow.GetDeviceProof(challenge, cancellationToken).Vhc();
        return new UriBuilder(pageUri) { Query = $"{pageUri.Query}&device_proof={Uri.EscapeDataString(proof)}" }.Uri;
    }

    /// <inheritdoc/>
    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
