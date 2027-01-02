namespace VpnHood.AppLogic.Portal.Dto;

/// <summary>A way in that the portal takes from an app, and what the portal says of it.</summary>
internal class PortalAuthProvider
{
    /// <summary>What the portal calls it as it takes the sign-in.</summary>
    public required string Id { get; init; }

    /// <summary>
    /// For the portal's own page (OpenID Connect): the issuer, exactly as its tokens name it, what the app is called there,
    /// and what to ask for. For Google's own sign-in on the device, the client that it makes the token for.
    /// </summary>
    public string? Issuer { get; init; }
    public string? ClientId { get; init; }
    public string? Scope { get; init; }

    /// <summary>
    /// The identity providers that the page offers to this app, by their IDs in the page's own requests ("google"). With an empty
    /// list the app asks the page for none, as it may have some for others; <see langword="null"/> where the portal doesn't say.
    /// </summary>
    public IReadOnlyList<string>? IdentityProviders { get; init; }

    /// <summary>
    /// Where a computer's browser goes on to once it has brought the page's answer to the app: a page that sends its person
    /// back to the app, in their language.
    /// </summary>
    public Uri? SignedInUrl { get; init; }

    /// <summary>
    /// The page's redirect address for a device that is signed in with the browser of another one, as a TV with a paired phone's
    /// (<see cref="Authentication.RemotePageProvider"/>), or <see langword="null"/> where the page has no way for that.
    /// </summary>
    public Uri? DeviceRedirectUrl { get; init; }
}
