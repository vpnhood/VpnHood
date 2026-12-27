namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>Represents a sign-in: its method, with the credentials or the second step's code.</summary>
public record SignInOptions
{
    /// <summary>
    /// The sign-in method that the person chose — one of <see cref="IAuthenticationProvider.GetSignInMethods"/> (see
    /// <see cref="AuthProviders"/>).
    /// </summary>
    public required string ProviderId { get; init; }
    /// <summary>
    /// Gets the email address, for the password sign-in's first step, or <see langword="null"/>.
    /// </summary>
    public string? UserName { get; init; }

    /// <summary>Gets the password, for the password sign-in's first step, or <see langword="null"/>.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// The second-step answer when the previous SignIn returned a state other than SignedIn: the
    /// authenticator code or the account's backup code. Sent alone (no UserName/Password) with the
    /// same ProviderId — the provider holds the pending challenge.
    /// </summary>
    public string? TwoFactorCode { get; init; }

    /// <summary>
    /// Gets a value indicating whether the person wants to make an account, for the sign-in on the backend's own page, which
    /// opens where one does. The default is <see langword="false"/>.
    /// </summary>
    public bool IsSignUp { get; init; }

    /// <summary>
    /// Gets the page that is open for the sign-in that this call goes on with, as its first call's result named it
    /// (<see cref="SignInResult.PageUrl"/>): the call waits for the page's answer. For a sign-in with a <see cref="ReturnUrl"/> it
    /// is the address that the browser came back to. <see langword="null"/> begins a new sign-in.
    /// </summary>
    public Uri? PageUrl { get; init; }

    /// <summary>
    /// Gets the UI's own page, for a UI in the browser of another device, as a paired phone's: a page that the sign-in needs opens in
    /// that very browser (<see cref="SignInState.PageRequired"/>), and leads back to an address beside this one. The default is
    /// <see langword="null"/>, for a UI on the app's own device.
    /// </summary>
    public Uri? ReturnUrl { get; init; }
}
