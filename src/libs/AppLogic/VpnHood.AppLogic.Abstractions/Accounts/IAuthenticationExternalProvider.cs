using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>
/// Represents a sign-in outside the app's own form, which gives the ID token the account backend verifies: an identity
/// provider's own on the device, as Google's or Apple's, or the account backend's page in the browser.
/// </summary>
public interface IAuthenticationExternalProvider : IDisposable
{
    /// <summary>
    /// The identity provider this implementation drives, self-declared as a free-form string id
    /// (lowercase by convention; see <see cref="AuthProviders"/> for the well-known ones) so nothing downstream
    /// ever hardcodes it: the portal sends it verbatim as the wire discriminator, AppDescriptor reports
    /// it, and the UI picks the matching "Sign in with X" label. A string rather than an enum so a
    /// third-party app on these packages can add its own provider — no library change, no consumer
    /// changes.
    /// </summary>
    public string ProviderId { get; }

    /// <summary>
    /// Gets a value indicating whether the provider can sign a person in here: the portal's sign-in does not offer one
    /// that cannot, as a page where the device has no browser. The default is <see langword="true"/>.
    /// </summary>
    public bool IsSupported => true;

    /// <summary>
    /// Gets a value indicating whether the provider has to be told its client ID (<see cref="ExternalSignInOptions.ClientId"/>), as
    /// Google's in a build without one: it is offered where the account backend tells it. The default is <see langword="false"/>.
    /// </summary>
    public bool NeedsClientId => false;

    /// <summary>
    /// Gets a value indicating whether the app's UI has to open the provider's page
    /// (<see cref="ExternalSignInOptions.OpenPage"/>), as on a computer, where the app may run as a service with no window.
    /// Such a page answers on this very device, so a UI elsewhere, as a paired phone's, can't offer it. The default is
    /// <see langword="false"/>: the provider shows its sign-in itself.
    /// </summary>
    public bool IsPageOpenedByUi => false;

    /// <summary>Gets how long the person has for the sign-in, its prompts together. The default is 5 minutes.</summary>
    public TimeSpan SignInTimeout => TimeSpan.FromMinutes(5);

    /// <summary>Signs the person in with the identity provider.</summary>
    /// <param name="uiContext">The window, or <see langword="null"/> where none is open.</param>
    /// <param name="signInOptions">
    /// What the person chose, and the provider's settings as the account backend tells them.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the identity provider's ID token.</returns>
    /// <exception cref="VpnHood.Core.Common.Exceptions.UiContextNotAvailableException">
    /// <paramref name="uiContext"/> is <see langword="null"/>, and the provider shows a sheet.
    /// </exception>
    /// <exception cref="System.Security.Authentication.AuthenticationException">
    /// The identity provider gave no ID token, as Google's where the device has no Google account. The portal's sign-in then goes on
    /// at the account backend's page, where that has the provider too.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The person canceled the sign-in, or <paramref name="cancellationToken"/> was canceled.
    /// </exception>
    public Task<string> SignIn(IUiContext? uiContext, ExternalSignInOptions signInOptions, CancellationToken cancellationToken);

    /// <summary>
    /// Completes a sign-in that the system interrupted as it ended the app, as Android may while its person reads their mail,
    /// once they have finished it on the provider's page. The default completes none.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is the identity provider's ID token, or <see langword="null"/> where nobody has finished one.
    /// </returns>
    /// <exception cref="System.Security.Authentication.AuthenticationException">The identity provider gave no ID token.</exception>
    /// <exception cref="OperationCanceledException">
    /// The person said no there, or <paramref name="cancellationToken"/> was canceled.
    /// </exception>
    public Task<string?> ResumeSignIn(CancellationToken cancellationToken)
    {
        return Task.FromResult<string?>(null);
    }

    /// <summary>
    /// Forgets the sign-in that <see cref="ResumeSignIn"/> would complete, as its person began another one, or signed out: what
    /// they still do on its page signs nobody in. The default has none to forget.
    /// </summary>
    public void AbandonSignIn()
    {
    }

    /// <summary>Clears the identity provider's sign-in on this device, where it keeps one.</summary>
    /// <param name="uiContext">The window, or <see langword="null"/> where none is open.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="VpnHood.Core.Common.Exceptions.UiContextNotAvailableException">
    /// <paramref name="uiContext"/> is <see langword="null"/>, and the provider needs a window to clear it.
    /// </exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// The platform failed to clear it, as Google's credential manager reports a failure or a cancel.
    /// </exception>
    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken);
}
