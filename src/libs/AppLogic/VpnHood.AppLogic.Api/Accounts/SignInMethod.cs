namespace VpnHood.AppLogic.Api.Accounts;

/// <summary>Represents a way to sign in that a person may choose.</summary>
public record SignInMethod
{
    /// <summary>
    /// Gets its ID (<see cref="AuthProviders"/>), which <see cref="SignInOptions.ProviderId"/> names it by. How the app goes
    /// about it is the app's: "google" may be Google's own sheet or a page in the browser.
    /// </summary>
    public required string ProviderId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the UI opens its page (<see cref="SignInState.PageRequired"/>), which answers on the app's
    /// own device: the app's web host offers it to no UI elsewhere. The default is <see langword="false"/>.
    /// </summary>
    public bool IsPageOpenedByUi { get; init; }
}
