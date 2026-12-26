namespace VpnHood.AppLogic.Api.Accounts;

/// <summary>Represents how a person signs in to the app, as the UI offers it (<see cref="IAccountApi.GetSignInMethods"/>).</summary>
public record SignInMethods
{
    /// <summary>Gets the sign-in methods that this UI can offer, in the order to show them.</summary>
    public required IReadOnlyList<SignInMethod> Methods { get; init; }

    /// <summary>
    /// Gets the page where a new person makes an account, on this device or another, or <see langword="null"/> where the account
    /// backend names none. Where <see cref="AuthProviders.OpenId"/> is one of the methods, a sign-in there with
    /// <see cref="SignInOptions.IsSignUp"/> makes one too, and signs its person in.
    /// </summary>
    public Uri? SignUpUrl { get; init; }
}
