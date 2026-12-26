namespace VpnHood.AppLogic.Api.Accounts;

/// <summary>Represents what a sign-in did.</summary>
/// <remarks>
/// With a <see cref="State"/> other than <see cref="SignInState.SignedIn"/>, nobody is signed in yet, and the sign-in is
/// repeated with what the state asks for.
/// </remarks>
public record SignInResult
{
    /// <summary>Gets where the sign-in stands.</summary>
    public required SignInState State { get; init; }

    /// <summary>
    /// Gets the account's new backup code, after a sign-in that used the old one up, or <see langword="null"/>.
    /// </summary>
    /// <remarks>The UI shows it once: nothing shows it again.</remarks>
    public string? NewBackupCode { get; init; }

    /// <summary>
    /// Gets the page of the sign-in that goes on, with <see cref="SignInState.PageRequired"/>; else <see langword="null"/>. The
    /// UI opens it in the person's browser after the first call, and names the sign-in by it in the next ones
    /// (<see cref="SignInOptions.PageUrl"/>).
    /// </summary>
    public Uri? PageUrl { get; init; }
}
