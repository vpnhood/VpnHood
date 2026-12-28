namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>Represents how a person signs in to the app, as its UI offers it.</summary>
public record SignInMethods
{
    /// <summary>Gets the sign-in methods, in the order to show them.</summary>
    public required IReadOnlyList<SignInMethod> Methods { get; init; }

    /// <summary>
    /// Gets the sign-in methods for a UI in the browser of another device, as a paired phone's. The pages of the account backend open
    /// in that browser and come back to the UI, where the backend has a way for that; the device's own sheets open on the device. The
    /// default is <see cref="Methods"/> without those whose page answers on the device alone.
    /// The two lists are independent: a method may be in one alone, or work differently in each.
    /// </summary>
    public IReadOnlyList<SignInMethod> RemoteMethods {
        get => field ?? Methods.Where(x => !x.IsPageOpenedByUi).ToArray();
        init;
    }

    /// <summary>
    /// Gets the page where a new person makes an account, on this device or another, or <see langword="null"/> where the account
    /// backend names none.
    /// </summary>
    public Uri? SignUpUrl { get; init; }
}
