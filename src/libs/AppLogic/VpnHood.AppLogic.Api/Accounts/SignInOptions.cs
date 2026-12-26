namespace VpnHood.AppLogic.Api.Accounts;

/// <summary>Represents a sign-in: its method, with the credentials or the second step's code.</summary>
public record SignInOptions
{
    /// <summary>
    /// Gets the sign-in method that the person chose, one of <see cref="IAccountApi.GetSignInMethods"/>
    /// (<see cref="AuthProviders"/>).
    /// </summary>
    public required string ProviderId { get; init; }

    /// <summary>Gets the email address, for the password sign-in's first step, or <see langword="null"/>.</summary>
    public string? UserName { get; init; }

    /// <summary>Gets the password, for the password sign-in's first step, or <see langword="null"/>.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// Gets the second step's code, the authenticator app's or the account's backup code, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// It goes alone, without <see cref="UserName"/> and <see cref="Password"/>, with the same <see cref="ProviderId"/>,
    /// after a sign-in whose state was not <see cref="SignInState.SignedIn"/>.
    /// </remarks>
    public string? TwoFactorCode { get; init; }

    /// <summary>
    /// Gets a value indicating whether the person wants to make an account, for the sign-in on the account backend's own page,
    /// which opens where one does. The default is <see langword="false"/>.
    /// </summary>
    public bool IsSignUp { get; init; }

    /// <summary>
    /// Gets the page that is open for the sign-in that this call goes on with, as its first call's result named it
    /// (<see cref="SignInResult.PageUrl"/>): the call waits for the page's answer. <see langword="null"/> begins a new sign-in.
    /// </summary>
    public Uri? PageUrl { get; init; }
}
