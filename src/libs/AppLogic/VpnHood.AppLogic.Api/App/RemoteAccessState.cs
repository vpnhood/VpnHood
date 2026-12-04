using System.Net;
using System.Text.Json.Serialization;
using VpnHood.Net.Toolkit.Converters;

namespace VpnHood.AppLogic.Api.App;

/// <summary>
/// Represents whether the app's page and API can be reached from the local network, and how, as the remote access's
/// start and the pairing screen's poll answer it.
/// </summary>
public class RemoteAccessState
{
    /// <summary>Gets a value indicating whether the local network can reach the app now: a pairing screen holds it, or it is always on.</summary>
    public required bool IsActive { get; init; }

    /// <summary>
    /// Gets a value indicating whether the system lets the local network reach the app: <see langword="false"/> while
    /// the person has not allowed it, as Android 17's Nearby devices, so no phone gets an answer at
    /// <see cref="Urls"/>.
    /// </summary>
    public required bool IsLocalNetworkAllowed { get; init; }

    /// <summary>
    /// Gets a value indicating whether the listener is on for the whole run, as in a debug build, with the
    /// <c>/remote-access</c> command, or on a box with no screen, such as a router, so no screen holds it and closing one
    /// changes nothing.
    /// </summary>
    public required bool IsAlwaysOn { get; init; }

    /// <summary>
    /// Gets where a phone can reach the app, best first, each with the pairing token the listener asks for at the first
    /// request (none on a debug build's or the <c>/remote-access</c> command's open door); those of the last start or
    /// refresh, none before a start.
    /// </summary>
    public required IReadOnlyList<Uri> Urls { get; init; }

    /// <summary>
    /// Gets the devices seen on the local network within the last few seconds: a paired page polls every second, so a
    /// closed tab ages out, and two browsers on one phone count once.
    /// </summary>
    [JsonConverter(typeof(ArrayConverter<IPAddress, IPAddressConverter>))]
    public required IPAddress[] ConnectedDevices { get; init; }
}
