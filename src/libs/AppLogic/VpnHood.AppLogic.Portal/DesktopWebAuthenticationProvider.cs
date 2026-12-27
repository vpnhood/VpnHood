using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Authentication;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// Provides the sign-in on the portal's own page on a computer, in any browser, by every way that the page offers; new people
/// make their account there too.
/// </summary>
/// <remarks>
/// The app's window opens the page, as the app itself may run as a service with no window, and the page answers at a loopback
/// address of this computer.
/// </remarks>
public sealed class DesktopWebAuthenticationProvider : IAuthenticationExternalProvider
{
    /// <inheritdoc/>
    /// <remarks>It is <see cref="AuthProviders.OpenId"/>.</remarks>
    public string ProviderId => AuthProviders.OpenId;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="true"/>.</remarks>
    public bool IsPageOpenedByUi => true;

    /// <inheritdoc/>
    /// <remarks>It is half an hour: a new person makes an account on the page, and waits for the mail with its code.</remarks>
    public TimeSpan SignInTimeout => OpenIdCodeFlow.Timeout;

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">The portal told no page.</exception>
    public async Task<string> SignIn(IUiContext? uiContext, ExternalSignInOptions signInOptions, CancellationToken cancellationToken)
    {
        using var pageListener = new LoopbackPageListener();
        var flow = OpenIdCodeFlow.Create(signInOptions, pageListener.CallbackUri);
        var pageUri = await flow.CreatePageUri(signInOptions, deviceAddress: null, cancellationToken).Vhc();
        pageListener.Start(flow.IsAnswer, signInOptions.SignedInUrl);
        signInOptions.OpenPage(pageUri);

        var answer = await pageListener.Answer.WaitAsync(cancellationToken).Vhc();
        return await flow.Redeem(answer, cancellationToken).Vhc();
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: the sign-in at the page is the browser's own, and the portal's session revoke is the sign-out.</remarks>
    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
