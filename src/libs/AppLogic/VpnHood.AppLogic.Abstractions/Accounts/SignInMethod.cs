namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>Represents a way to sign in that a person may choose.</summary>
public record SignInMethod
{
    /// <summary>
    /// Gets its ID (<see cref="AuthProviders"/>), which <see cref="SignInOptions.ProviderId"/> names it by. How the app goes
    /// about it is the app's: "google" may be Google's own sheet or a page in the browser.
    /// </summary>
    public required string ProviderId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the app's UI opens its page (<see cref="SignInState.PageRequired"/>): in the browser of this
    /// very device, where alone it answers, or, as one of <see cref="SignInMethods.RemoteMethods"/>, in the browser of another device,
    /// as a paired phone's, that the UI is in. The default is <see langword="false"/>.
    /// </summary>
    public bool IsPageOpenedByUi { get; init; }
}
