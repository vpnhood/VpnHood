using AndroidX.Core.Content;
using AndroidX.Credentials;
using Java.Util.Concurrent;

namespace VpnHood.AppLogic.Accounts.Google.Android;

// The callback objects handed to Credential Manager are deliberately NOT disposed here. Android
// keeps calling them on the main executor for as long as it holds them, and disposing the managed
// peer first forces .NET to re-create it on the next call — which fails (no activation
// constructor) and crashes the process. The GC bridge releases them once the Java side lets go.
// Each wait ends on the token too: Credential Manager may never call back once its signal is canceled, and a caller
// waits under a lock its credentials' other calls take.
internal class GoogleCredentialManager(ICredentialManager credentialManager) : IDisposable
{
    public static GoogleCredentialManager Create(Activity activity)
    {
        var manager = ICredentialManager.Create(activity);
        return new GoogleCredentialManager(manager);
    }

    public async Task<GetCredentialResponse> GetCredentialAsync(Activity activity,
        GetCredentialRequest credentialRequest, CancellationToken cancellationToken)
    {
        var mainExecutor = GetMainExecutor(activity);
        var credentialManagerCallback = new CredentialManagerCallback();
        var cancellationSignal = cancellationToken.ToCancellationSignal(); // do not dispose this
        credentialManager.GetCredentialAsync(activity, credentialRequest, cancellationSignal,
            mainExecutor, credentialManagerCallback);

        var credentialResponse = await credentialManagerCallback.GetResultAsync()
            .WaitAsync(cancellationToken).ConfigureAwait(false);

        return credentialResponse;
    }

    public async Task<CreateCredentialResponse> CreateCredentialAsync(Activity activity,
        CreateCredentialRequest credentialRequest, CancellationToken cancellationToken)
    {
        var mainExecutor = GetMainExecutor(activity);
        var createCredentialCallback = new CreateCredentialCallback();
        var cancellationSignal = cancellationToken.ToCancellationSignal(); // do not dispose this
        credentialManager.CreateCredentialAsync(activity, credentialRequest, cancellationSignal,
            mainExecutor, createCredentialCallback);

        var credentialResponse = await createCredentialCallback.GetResultAsync()
            .WaitAsync(cancellationToken).ConfigureAwait(false);

        return credentialResponse;
    }

    public async Task ClearCredentialStateAsync(Activity activity, CancellationToken cancellationToken)
    {
        using var request = new ClearCredentialStateRequest();
        await ClearCredentialStateAsync(activity, request, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearCredentialStateAsync(Activity activity, ClearCredentialStateRequest request,
        CancellationToken cancellationToken)
    {
        var mainExecutor = GetMainExecutor(activity);
        var clearCredentialCallback = new ClearCredentialStateCallback();
        var cancellationSignal = cancellationToken.ToCancellationSignal(); // do not dispose this
        credentialManager.ClearCredentialStateAsync(request, cancellationSignal,
            mainExecutor, clearCredentialCallback);

        await clearCredentialCallback.GetResultAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // AndroidX's, as Android has its own only from 9: on 7 and 8 each call failed, and nobody signed in with Google
    private static IExecutor GetMainExecutor(Activity activity)
    {
        return ContextCompat.GetMainExecutor(activity) ??
               throw new InvalidOperationException("Activity has no main executor.");
    }

    public void Dispose()
    {
        credentialManager.Dispose();
    }
}