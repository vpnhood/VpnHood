namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>
/// What a SignIn call accomplished. See <see cref="SignInState"/>: anything but SignedIn means
/// nothing is signed in yet and the caller must repeat SignIn, with what the state asks for.
/// </summary>
public record SignInResult
{
    /// <summary>Gets where the sign-in stands.</summary>
    public required SignInState State { get; init; }

    /// <summary>
    /// Only with <see cref="SignInState.SignedIn"/>, and only after a completion that spent the
    /// backup code: the replacement. The UI must show it once — nothing ever shows it again.
    /// </summary>
    public string? NewBackupCode { get; init; }

    /// <summary>
    /// Gets the page of the sign-in that goes on, with <see cref="SignInState.PageRequired"/>; else <see langword="null"/>. The
    /// UI opens it in the person's browser after the first call, and names the sign-in by it in the next ones
    /// (<see cref="SignInOptions.PageUrl"/>).
    /// </summary>
    public Uri? PageUrl { get; init; }
}
