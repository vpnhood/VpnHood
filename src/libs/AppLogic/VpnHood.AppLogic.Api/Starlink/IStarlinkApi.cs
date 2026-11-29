namespace VpnHood.AppLogic.Api.Starlink;

/// <summary>
/// Represents the app's API for the Starlink relay: each VPN profile's relay, which the connect reaches instead of the
/// server, and the search for a MikroTik router on the device's network to be that relay. The app acts on them while
/// the <c>/starlink</c> debug command is set.
/// </summary>
/// <remarks>A failure comes as <see cref="IAppApi"/> describes, in process and over HTTP.</remarks>
public interface IStarlinkApi
{
    /// <summary>Gets a VPN profile's relay.</summary>
    /// <param name="vpnProfileId">The VPN profile's ID.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the relay; the defaults, no relay, where the profile has none.</returns>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// Over HTTP, the app failed with an exception of a type the transport does not rebuild, which
    /// <see cref="VpnHood.Net.Toolkit.ApiClients.ApiException.ExceptionTypeName"/> names, or answered with an error
    /// it does not name.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled: over HTTP always, in process where the call honours it.
    /// </exception>
    Task<StarlinkSettings> GetSettings(Guid vpnProfileId, CancellationToken cancellationToken);

    /// <summary>Sets a VPN profile's relay, for its next connect.</summary>
    /// <param name="vpnProfileId">The VPN profile's ID.</param>
    /// <param name="settings">The relay as it is to be.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the relay as saved, its addresses trimmed.</returns>
    /// <exception cref="ArgumentException">An address is not an IP address with or without a port.</exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// Over HTTP, the app failed with an exception of a type the transport does not rebuild, which
    /// <see cref="VpnHood.Net.Toolkit.ApiClients.ApiException.ExceptionTypeName"/> names, or answered with an error
    /// it does not name.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled: over HTTP always, in process where the call honours it.
    /// </exception>
    Task<StarlinkSettings> UpdateSettings(Guid vpnProfileId, StarlinkSettings settings,
        CancellationToken cancellationToken);

    /// <summary>
    /// Finds the MikroTik routers on the device's network with MikroTik's neighbor discovery (MNDP), listening for a few
    /// seconds. Where the profile's local relay has Auto Find on, it takes the router picked before at its address of the
    /// moment, or with none picked, the only one that answered, and saves it; with several, the choice is the person's.
    /// </summary>
    /// <param name="vpnProfileId">The VPN profile's ID.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is the routers that answered and the profile's relay after the search. A router answers on
    /// its LAN alone, and where the system keeps the app off the local network, as Android 17 until Nearby devices is
    /// allowed, nothing answers.
    /// </returns>
    /// <exception cref="System.Net.Sockets.SocketException">
    /// The device's port for the discovery, UDP 5678, could not be opened.
    /// </exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// Over HTTP, the app failed with an exception of a type the transport does not rebuild, which
    /// <see cref="VpnHood.Net.Toolkit.ApiClients.ApiException.ExceptionTypeName"/> names, or answered with an error
    /// it does not name.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled: over HTTP always, in process where the call honours it.
    /// </exception>
    Task<StarlinkFindResult> FindRouters(Guid vpnProfileId, CancellationToken cancellationToken);

    /// <summary>
    /// Checks whether the device reaches a VPN profile's relay: a TCP connection to its address, on the server's port
    /// where the address names none, within a few seconds. A refused connection counts as reached, as the network got
    /// there; a wait that runs out or a network with no way there does not.
    /// </summary>
    /// <param name="vpnProfileId">The VPN profile's ID.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is <see langword="true"/> where the relay was reached; <see langword="false"/> where it was
    /// not, or where the profile has no relay address.
    /// </returns>
    /// <exception cref="VpnHood.Net.Toolkit.Exceptions.NotExistsException">No VPN profile has <paramref name="vpnProfileId"/>.</exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// Over HTTP, the app failed with an exception of a type the transport does not rebuild, which
    /// <see cref="VpnHood.Net.Toolkit.ApiClients.ApiException.ExceptionTypeName"/> names, or answered with an error
    /// it does not name.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled: over HTTP always, in process where the call honours it.
    /// </exception>
    Task<bool> IsRelayReachable(Guid vpnProfileId, CancellationToken cancellationToken);
}
