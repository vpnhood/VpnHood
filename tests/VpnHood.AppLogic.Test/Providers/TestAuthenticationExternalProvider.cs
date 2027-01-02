using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>The platform sign-in double: hands out a fixed id token.</summary>
internal class TestAuthenticationExternalProvider(string idToken,
    string providerId = AuthProviders.Google) : IAuthenticationExternalProvider
{
    public string ProviderId => providerId;
    public bool IsSupported { get; init; } = true;
    public bool NeedsClientId { get; init; }

    /// <summary>Set to make the sign-in fail, as Google's in an app that it doesn't know.</summary>
    public Exception? SignInException { get; init; }
    public int SignInCalls { get; private set; }
    public int SignOutCalls { get; private set; }

    /// <summary>Set to make the sign-out fail, as Google's does with no window to clear it in.</summary>
    public Exception? SignOutException { get; init; }

    /// <summary>Set to make the dispose fail, as a head's provider whose close throws.</summary>
    public Exception? DisposeException { get; init; }

    public int DisposeCount { get; private set; }

    /// <summary>
    /// Set to hold each sign-in's sheet until it completes, as a person still choosing; a cancel ends it.
    /// </summary>
    public TaskCompletionSource? SignInGate { get; set; }
    public TaskCompletionSource SignInHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Each sign-in's own task, in order, so a test can wait for a late answer's end.</summary>
    public List<Task<string>> SignInTasks { get; } = [];

    /// <summary>Set to make a held sheet ignore its token, as Android's Credential Manager may never answer.</summary>
    public bool IsCancelIgnored { get; init; }

    public TimeSpan SignInTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>What the last sign-in was given.</summary>
    public ExternalSignInOptions? LastSignInOptions { get; private set; }

    public Task<string> SignIn(IUiContext? uiContext, ExternalSignInOptions signInOptions, CancellationToken cancellationToken)
    {
        LastSignInOptions = signInOptions;
        var task = SignInCore(cancellationToken);
        lock (SignInTasks)
            SignInTasks.Add(task);

        return task;
    }

    private async Task<string> SignInCore(CancellationToken cancellationToken)
    {
        SignInCalls++;
        if (SignInGate is { } gate) {
            SignInHeld.TrySetResult();
            await (IsCancelIgnored ? gate.Task : gate.Task.WaitAsync(cancellationToken));
        }

        return SignInException != null ? throw SignInException : idToken;
    }

    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        SignOutCalls++;
        return SignOutException != null
            ? Task.FromException(SignOutException)
            : Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeCount++;
        if (DisposeException != null)
            throw DisposeException;
    }
}
