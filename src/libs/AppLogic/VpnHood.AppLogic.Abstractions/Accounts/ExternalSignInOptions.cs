namespace VpnHood.AppLogic.Abstractions.Accounts;

/// <summary>
/// Represents what a sign-in at an <see cref="IAuthenticationExternalProvider"/> is given: what the person chose, and the
/// provider's settings as the account backend tells them.
/// </summary>
public sealed class ExternalSignInOptions
{
    /// <summary>
    /// Gets the sign-in method that the person chose: the provider's own ID, or that of an identity provider that it leads to,
    /// as the account backend's page may have Google's sign-in too.
    /// </summary>
    public required string ProviderId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the person wants to make an account. The default is <see langword="false"/>.
    /// </summary>
    public bool IsSignUp { get; init; }

    /// <summary>
    /// Gets what the provider knows the app by, or <see langword="null"/> where the account backend doesn't tell, and the build's
    /// own holds.
    /// </summary>
    public string? ClientId { get; init; }

    /// <summary>
    /// Gets the nonce to ask the identity provider for its ID token with, by which the account backend knows the token as this
    /// sign-in's own, or <see langword="null"/> for a provider that makes its own, as the backend's page.
    /// </summary>
    public string? Nonce { get; init; }

    /// <summary>
    /// Gets a value indicating whether such a page shows none of the identity providers it has, as an app of the App Store may not
    /// have Google's sign-in where there is none of Apple's. The default is <see langword="false"/>.
    /// </summary>
    public bool HidesIdentityProviders { get; init; }

    /// <summary>
    /// Gets the issuer of a provider that is an OpenID Connect page, exactly as its ID tokens name it, or <see langword="null"/>.
    /// </summary>
    public string? Issuer { get; init; }

    /// <summary>Gets what to ask such a page for, or <see langword="null"/> for the ID token alone.</summary>
    public string? Scope { get; init; }

    /// <summary>
    /// Gets where a computer's browser goes on to once it has brought the page's answer to the app: a page that sends its person
    /// back to the app, in their language; or <see langword="null"/>.
    /// </summary>
    public Uri? SignedInUrl { get; init; }

    /// <summary>
    /// Gets what opens the provider's page in the person's browser where the provider can't by itself
    /// (<see cref="IAuthenticationExternalProvider.IsPageOpenedByUi"/>).
    /// </summary>
    public required Action<Uri> OpenPage { get; init; }
}
