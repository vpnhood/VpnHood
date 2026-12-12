namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>
/// Represents the signed-in account with the credential that proves it, read together: a request made with
/// <see cref="AccessToken"/> acts for <see cref="UserId"/>, whoever signs in afterwards.
/// </summary>
public class AuthenticationSession
{
    /// <summary>Gets the signed-in account's ID.</summary>
    public required string UserId { get; init; }

    /// <summary>Gets the session's credential, which a request to the account backend carries.</summary>
    public required string AccessToken { get; init; }
}
