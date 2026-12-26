namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>Represents how a person signs in to the app, as its UI offers it.</summary>
public record SignInMethods
{
    /// <summary>Gets the sign-in methods, in the order to show them.</summary>
    public required IReadOnlyList<SignInMethod> Methods { get; init; }

    /// <summary>
    /// Gets the page where a new person makes an account, on this device or another, or <see langword="null"/> where the account
    /// backend names none.
    /// </summary>
    public Uri? SignUpUrl { get; init; }
}
