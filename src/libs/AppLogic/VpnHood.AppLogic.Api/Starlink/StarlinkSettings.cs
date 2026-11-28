namespace VpnHood.AppLogic.Api.Starlink;

/// <summary>
/// Represents a VPN profile's Starlink relay: the address the connect reaches instead of the server's, as a custom
/// server address would be. A profile with its own custom server address keeps that one, and its relay waits.
/// </summary>
public sealed class StarlinkSettings
{
    /// <summary>Gets or sets whether the profile uses a relay, and where it is.</summary>
    public StarlinkMode Mode { get; set; }

    /// <summary>
    /// Gets or sets the remote relay's address, as an IP address with or without a port; without one, the server's own
    /// port. <see langword="null"/> where none was given.
    /// </summary>
    public string? RemoteAddress { get; set; }

    /// <summary>
    /// Gets or sets the local relay's address, as an IP address with or without a port; without one, the server's own
    /// port. The person's, or the router <see cref="IsAutoFindEnabled"/> found last; <see langword="null"/> where there
    /// is none yet.
    /// </summary>
    public string? LocalAddress { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the app looks for the local relay when the page opens and at each
    /// connect: the router it picked before (<see cref="Router"/>), by its MAC address, at its address of the moment.
    /// With none picked, the page takes the only router that answers and leaves a choice among several to the person,
    /// and a connect takes the first that answers. <see langword="true"/> by default.
    /// </summary>
    public bool IsAutoFindEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the router picked as the local relay, as it last answered: its MAC address finds it again where its
    /// address changed, and the rest names it on the page. <see langword="null"/> where the address was typed in or
    /// nothing is picked.
    /// </summary>
    public MikroTikRouterInfo? Router { get; set; }
}
