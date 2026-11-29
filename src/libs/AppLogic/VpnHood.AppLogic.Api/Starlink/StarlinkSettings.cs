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
    /// Gets or sets the remote relay's address (<see cref="StarlinkMode.Remote"/>), as an IP address with or without a
    /// port; without one, the server's own port. <see langword="null"/> where none was given.
    /// </summary>
    public string? RemoteAddress { get; set; }

    /// <summary>
    /// Gets or sets the local relay's address the person gave (<see cref="StarlinkMode.Local"/>), as an IP address with or
    /// without a port; without one, the server's own port. <see langword="null"/> where none was given.
    /// </summary>
    public string? LocalAddress { get; set; }

    /// <summary>
    /// Gets or sets the router the app found as the local relay (<see cref="StarlinkMode.LocalAuto"/>), as it last
    /// answered: its IP address is the relay's, its MAC address finds it again where that address changed, and the rest
    /// names it on the page. <see langword="null"/> where none was found yet.
    /// </summary>
    public MikroTikRouterInfo? Router { get; set; }
}
