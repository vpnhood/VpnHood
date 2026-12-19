using AndroidX.Credentials;
using AndroidX.Credentials.Exceptions;
using AndroidX.Credentials.Exceptions.RestoreCredential;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Accounts.Google.Android;

/// <summary>
/// Android Restore Credentials (zero-tap sign-in restoration, a Play requirement for sign-in apps
/// from April 2027): a Credential Manager key pair that follows the person through device-to-device
/// transfer and cloud restore. Every options/response JSON passes through VERBATIM — the portal is
/// the relying party and owns the ceremony; this class only drives the platform API.
/// </summary>
public class GoogleRestoreCredentialProvider : IRestoreCredentialProvider
{
    /// <inheritdoc/>
    /// <remarks>
    /// The key also goes into the device's encrypted cloud backup, which needs a Google account, a screen lock and
    /// Android's backup turned on. A device without that backup still gets a key, which reaches a new device only in a
    /// device-to-device transfer.
    /// </remarks>
    /// <exception cref="ApiException">The Credential Manager failed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The activity has no main executor, or the platform gave no response, or one of another type.
    /// </exception>
    public async Task<string> Create(IUiContext? uiContext, string requestJson, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var credentialManager = GoogleCredentialManager.Create(appUiContext.Activity);
        try {
            return await CreateCredential(appUiContext, credentialManager, requestJson, isCloudBackupEnabled: true,
                cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.Is<E2eeUnavailableException>()) {
            // Android then refuses the key itself, not its backup alone: without a second try the device has none
            VhLogger.Instance.LogInformation(
                "The device has no encrypted backup. Asking for a credential that only moves device to device.");

            return await CreateCredential(appUiContext, credentialManager, requestJson, isCloudBackupEnabled: false,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<string> CreateCredential(AndroidUiContext appUiContext,
        GoogleCredentialManager credentialManager, string requestJson, bool isCloudBackupEnabled,
        CancellationToken cancellationToken)
    {
        using var request = new CreateRestoreCredentialRequest(requestJson, isCloudBackupEnabled);
        using var response = await credentialManager
            .CreateCredentialAsync(appUiContext.Activity, request, cancellationToken)
            .ConfigureAwait(false);

        if (response is not CreateRestoreCredentialResponse restoreResponse)
            throw new InvalidOperationException(
                $"Credential manager returned an unexpected response type: {response.Type}");
        return restoreResponse.ResponseJson;
    }

    /// <inheritdoc/>
    /// <exception cref="ApiException">The Credential Manager failed.</exception>
    /// <exception cref="System.Security.Authentication.AuthenticationException">Google's restore failed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The activity has no main executor, or the platform gave no credential, or one of another type.
    /// </exception>
    public async Task<string?> TryGet(IUiContext? uiContext, string requestJson, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var credentialManager = GoogleCredentialManager.Create(appUiContext.Activity);
        using var restoreOption = new GetRestoreCredentialOption(requestJson);
        using var credentialRequest = new GetCredentialRequest.Builder().AddCredentialOption(restoreOption).Build();

        try {
            using var credentialResponse = await credentialManager
                .GetCredentialAsync(appUiContext.Activity, credentialRequest, cancellationToken)
                .ConfigureAwait(false);

            if (credentialResponse.Credential is not RestoreCredential restoreCredential)
                throw new InvalidOperationException(
                    $"Credential manager returned an unexpected credential type: {credentialResponse.Credential.Type}");

            return restoreCredential.AuthenticationResponseJson;
        }
        catch (NoCredentialException) {
            // a fresh install that was never restored — the caller signs in interactively instead
            return null;
        }
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The activity has no main executor.</exception>
    public async Task Clear(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var credentialManager = GoogleCredentialManager.Create(appUiContext.Activity);
        using var request = new ClearCredentialStateRequest(ClearCredentialStateRequest.TypeClearRestoreCredential);
        await credentialManager.ClearCredentialStateAsync(appUiContext.Activity, request, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
