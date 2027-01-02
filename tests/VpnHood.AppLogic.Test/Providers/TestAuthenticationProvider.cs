using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

internal class TestAuthenticationProvider : IAuthenticationProvider
{
    public IReadOnlyList<string> ProviderIds { get; set; } = [AuthProviders.Google];

    /// <summary>Set to make the read of the signed-in user fail, as a provider whose store cannot be read.</summary>
    public Exception? UserIdException { get; set; }

    public string? UserId {
        get => UserIdException is { } userIdException ? throw userIdException : field;
        private set;
    }

    /// <summary>The user the next sign-in signs in, as another person signing in on the same device.</summary>
    public string NextUserId { get; set; } = Guid.Empty.ToString();

    /// <summary>The session's credential: a sign-in of the same person makes a new one, as a test sets.</summary>
    public string AccessToken { get; set; } = "test-access-token";

    /// <summary>Set to make the dispose fail, as a head's provider whose close throws.</summary>
    public Exception? DisposeException { get; init; }

    public int DisposeCount { get; private set; }

    /// <summary>
    /// Set to make the sign-out fail before it begins, as a provider whose credentials a sign-in keeps.
    /// </summary>
    public Exception? SignOutException { get; set; }

    /// <summary>The times the app asked for the session, a provider's cue to register a restore credential.</summary>
    public int GetSessionCalls => _getSessionCalls;
    private int _getSessionCalls;

    /// <summary>
    /// The user a zero-tap restore signs in once the network has changed, as from one that blocks the backend, or null
    /// for none.
    /// </summary>
    public string? UserIdAfterNetworkChange { get; set; }

    public Task<AuthenticationSession?> GetSessionAfterNetworkChange(CancellationToken cancellationToken)
    {
        if (UserIdAfterNetworkChange != null)
            UserId ??= UserIdAfterNetworkChange;

        return GetSession(cancellationToken);
    }

    /// <summary>
    /// The user of a sign-in that the system interrupted, and that its person has finished in the browser since, or null for
    /// none: the next ask for the session completes it.
    /// </summary>
    public string? InterruptedUserId { get; set; }

    public Task<AuthenticationSession?> GetSession(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _getSessionCalls);
        UserId ??= InterruptedUserId;
        InterruptedUserId = null;
        return Task.FromResult(UserId is { } userId
            ? new AuthenticationSession { UserId = userId, AccessToken = AccessToken }
            : null);
    }

    public Task<Uri?> GetPasswordResetUrl(CancellationToken cancellationToken)
    {
        return Task.FromResult<Uri?>(null);
    }

    /// <summary>What the backend offers, or null for one that can't be asked, which takes the build's own.</summary>
    public SignInMethods? SignInMethods { get; set; }

    /// <summary>The answer of the backend's page, which the test completes, cancels or fails, as its person does.</summary>
    public TaskCompletionSource PageAnswer { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The page's address, which a UI that opens the page itself is given.</summary>
    public static Uri PageUrl { get; } = new("https://shop.example/signin/connect/authorize?state=test");

    /// <summary>
    /// The page with the app's answer to what it asked by a browser of another device, or null where the app has no answer.
    /// </summary>
    public Uri? AnsweredPageUrl { get; set; }

    /// <summary>The sign-ins that were asked for, in their order.</summary>
    public IReadOnlyList<SignInOptions> SignInCalls => _signInCalls.ToArray();
    private readonly List<SignInOptions> _signInCalls = [];

    /// <summary>Set to make a sign-in fail, as one that the backend refuses.</summary>
    public Exception? SignInException { get; set; }

    /// <summary>Set to have the account ask for a second factor before each sign-in is done.</summary>
    public bool HasSecondFactor { get; set; }

    public Task<SignInMethods> GetSignInMethods(CancellationToken cancellationToken)
    {
        return Task.FromResult(SignInMethods ?? new SignInMethods {
            Methods = ProviderIds.Select(x => new SignInMethod { ProviderId = x }).ToArray()
        });
    }

    // only the session the backend refused, as the portal's provider does: one signed in since stays
    public void InvalidateAccessToken(string accessToken)
    {
        if (accessToken == AccessToken)
            UserId = null;
    }

    public async Task<SignInResult> SignIn(IUiContext? uiContext, SignInOptions signInOptions,
        CancellationToken cancellationToken)
    {
        _signInCalls.Add(signInOptions);
        if (signInOptions.TwoFactorCode != null)
            return SignInUser();

        var methods = signInOptions.ReturnUrl != null ? SignInMethods?.RemoteMethods : SignInMethods?.Methods;
        var isPageOpenedByUi = methods?.Any(x => x.ProviderId == signInOptions.ProviderId && x.IsPageOpenedByUi) == true;
        if (isPageOpenedByUi || !ProviderIds.Contains(signInOptions.ProviderId)) {
            if (signInOptions.PageUrl?.Query.Contains("challenge=") == true)
                return AnsweredPageUrl != null
                    ? new SignInResult { State = SignInState.PageRequired, PageUrl = AnsweredPageUrl }
                    : throw new InvalidOperationException("The sign-in on that page is over.");

            // the page is the UI's to open first, as on a computer
            if (isPageOpenedByUi && signInOptions.PageUrl == null)
                return new SignInResult { State = SignInState.PageRequired, PageUrl = PageUrl };

            await PageAnswer.Task.WaitAsync(cancellationToken);
        }

        return HasSecondFactor ? new SignInResult { State = SignInState.TotpRequired } : SignInUser();
    }

    private SignInResult SignInUser()
    {
        if (SignInException != null)
            throw SignInException;

        UserId = NextUserId;
        return new SignInResult { State = SignInState.SignedIn };
    }

    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        if (SignOutException != null)
            return Task.FromException(SignOutException);

        UserId = null;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeCount++;
        if (DisposeException != null)
            throw DisposeException;
    }
}
