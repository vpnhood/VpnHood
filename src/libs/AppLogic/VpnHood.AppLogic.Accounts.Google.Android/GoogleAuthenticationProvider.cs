using System.Security.Authentication;
using AndroidX.Credentials;
using AndroidX.Credentials.Exceptions;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using Xamarin.GoogleAndroid.Libraries.Identity.GoogleId;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Accounts.Google.Android;

/// <summary>Provides the sign-in with Google, through Android's Credential Manager, which gives Google's ID token.</summary>
/// <param name="googleSignInClientId">
/// The server's OAuth client ID, which Google issues the ID token for, or <see langword="null"/> where the build has none, so
/// the sign-in is offered where the account backend tells one.
/// </param>
public class GoogleAuthenticationProvider(string? googleSignInClientId) : IAuthenticationExternalProvider
{
    /// <inheritdoc/>
    /// <remarks>It is <see cref="AuthProviders.Google"/>.</remarks>
    public string ProviderId => AuthProviders.Google;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="true"/> in a build without a client ID.</remarks>
    public bool NeedsClientId => googleSignInClientId == null;

    /// <inheritdoc/>
    /// <remarks>
    /// It first asks for a Google ID credential, and shows the "Sign in with Google" sheet where the device offers none. The
    /// client ID that the account backend tells comes before the build's own.
    /// </remarks>
    /// <exception cref="System.Security.Authentication.AuthenticationException">
    /// The device has no Google account, or Google's sign-in failed.
    /// </exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">The Credential Manager failed.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no client ID, the activity has no main executor, or the Credential Manager gave no response, or one
    /// of another type.
    /// </exception>
    public async Task<string> SignIn(IUiContext? uiContext, ExternalSignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        var serverClientId = signInOptions.ClientId ?? googleSignInClientId ??
                             throw new InvalidOperationException("There is no Google sign-in client ID.");

        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var partialActivityScope = AppUiContext.CreatePartialIntentScope();
        using var credentialManager = GoogleCredentialManager.Create(appUiContext.Activity);
        var nonce = signInOptions.Nonce ?? throw new ArgumentException("Google's sign-in needs a nonce.", nameof(signInOptions));

        // the bottom sheet first, with the accounts of the device
        try {
            using var googleIdOption = new GetGoogleIdOption.Builder()
                .SetFilterByAuthorizedAccounts(false)
                .SetServerClientId(serverClientId)
                .SetAutoSelectEnabled(false)
                .SetNonce(nonce)
                .Build();

            using var credentialRequest = new GetCredentialRequest.Builder().AddCredentialOption(googleIdOption).Build();
            using var credentialResponse = await credentialManager
                .GetCredentialAsync(appUiContext.Activity, credentialRequest, cancellationToken)
                .ConfigureAwait(false);
            return GetIdTokenFromCredentialResponse(credentialResponse);
        }
        catch (NoCredentialException) {
            // Use GetSignInWithGoogleOption as fallback to show the interactive sign-in UI
            return await SignInWithGoogle(appUiContext, credentialManager, serverClientId, nonce, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<string> SignInWithGoogle(AndroidUiContext appUiContext,
        GoogleCredentialManager credentialManager, string serverClientId, string nonce,
        CancellationToken cancellationToken)
    {
        try {
            using var signInOption = new GetSignInWithGoogleOption.Builder(serverClientId)
                .SetNonce(nonce)
                .Build();
            using var fallbackRequest =
                new GetCredentialRequest.Builder().AddCredentialOption(signInOption).Build();
            using var fallbackResponse = await credentialManager
                .GetCredentialAsync(appUiContext.Activity, fallbackRequest, cancellationToken)
                .ConfigureAwait(false);
            return GetIdTokenFromCredentialResponse(fallbackResponse);
        }
        catch (NoCredentialException ex) {
            // The sheet had nothing to offer because the device has no Google account at all.
            // Without this, the caller sees a cancellation and stays silent (cancelling is
            // deliberately not reported), so sign-in appears to do nothing on a fresh device.
            throw new AuthenticationException(
                "There is no Google account on this device. Add one in the device settings and try again.", ex);
        }
    }

    /// <inheritdoc/>
    /// <remarks>It clears the Credential Manager's sign-in state for the app.</remarks>
    /// <exception cref="InvalidOperationException">The activity has no main executor.</exception>
    public async Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var credentialManager = GoogleCredentialManager.Create(appUiContext.Activity);
        await credentialManager.ClearCredentialStateAsync(appUiContext.Activity, cancellationToken).ConfigureAwait(false);
    }

    private static string GetIdTokenFromCredentialResponse(GetCredentialResponse credentialResponse)
    {
        var credential = credentialResponse.Credential;
        if (credential is not CustomCredential ||
            credential.Type is not GoogleIdTokenCredential.TypeGoogleIdTokenCredential)
            throw new AuthenticationException("Unexpected type of credential");

        using var googleIdTokenCredential = GoogleIdTokenCredential.CreateFrom(credential.Data);
        return googleIdTokenCredential.IdToken;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}