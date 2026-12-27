using System.Text.Json.Serialization;

namespace VpnHood.AppLogic.Api.Accounts;

/// <summary>Specifies what a sign-in did.</summary>
/// <remarks>
/// Anything but <see cref="SignedIn"/> signed nobody in: the account has a second step, and the sign-in is repeated with
/// <see cref="SignInOptions.TwoFactorCode"/>, or it goes on on a page (<see cref="PageRequired"/>). A second step has a member
/// only where the app can answer it, and the sign-in refuses one this build does not know. In JSON it is a name.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<SignInState>))]
public enum SignInState
{
    /// <summary>The person is signed in.</summary>
    SignedIn,

    /// <summary>A code from the authenticator app is due; the account's backup code is taken too.</summary>
    TotpRequired,

    /// <summary>
    /// The sign-in goes on on a page in the person's browser, which the UI opens (<see cref="SignInResult.PageUrl"/>). The
    /// sign-in is repeated with <see cref="SignInOptions.PageUrl"/>, which waits for the page's answer for a minute, and
    /// answers this again, with no page, for as long as none has come. A repeated call that is canceled ends the sign-in. In the
    /// browser of another device the page takes the UI's place, and leads back to it (<see cref="SignInOptions.ReturnUrl"/>).
    /// </summary>
    PageRequired
}
