using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

internal class TestAuthenticationProvider : IAuthenticationProvider
{
    public IReadOnlyList<string> ProviderIds => [AuthProviders.Google];
    /// <summary>Set to make the read of the signed-in user fail, as a provider whose store cannot be read.</summary>
    public Exception? UserIdException { get; set; }

    public string? UserId {
        get => UserIdException is { } userIdException ? throw userIdException : field;
        private set;
    }

    /// <summary>The user the next sign-in signs in, as another person signing in on the same device.</summary>
    public string NextUserId { get; set; } = Guid.Empty.ToString();

    public Task<string?> GetAccessToken(CancellationToken cancellationToken)
    {
        return Task.FromResult(UserId == null ? null : "test-access-token");
    }

    public Task<Uri?> GetPasswordResetUrl(CancellationToken cancellationToken)
    {
        return Task.FromResult<Uri?>(null);
    }

    public void InvalidateAccessToken(string accessToken)
    {
        UserId = null;
    }

    public Task<SignInResult> SignIn(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        UserId = NextUserId;
        return Task.FromResult(new SignInResult { State = SignInState.SignedIn });
    }

    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        UserId = null;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}
