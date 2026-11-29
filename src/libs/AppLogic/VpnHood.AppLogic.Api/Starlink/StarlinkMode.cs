using System.Text.Json.Serialization;

namespace VpnHood.AppLogic.Api.Starlink;

/// <summary>Specifies whether a VPN profile reaches its server through a Starlink relay, and where that relay is.</summary>
/// <remarks>In JSON it is a name, as the settings keep it; a name this version does not know fails to read.</remarks>
[JsonConverter(typeof(JsonStringEnumConverter<StarlinkMode>))]
public enum StarlinkMode
{
    /// <summary>No relay: the VPN connects to its server directly. The default.</summary>
    Disabled,

    /// <summary>The relay is somewhere else, at the address the person gave (<see cref="StarlinkSettings.RemoteAddress"/>).</summary>
    Remote,

    /// <summary>
    /// The relay is on the device's own network, at the address the person gave (<see cref="StarlinkSettings.LocalAddress"/>),
    /// which the app never changes.
    /// </summary>
    Local,

    /// <summary>
    /// The relay is a MikroTik router on the device's own network that the app finds (<see cref="StarlinkSettings.Router"/>)
    /// when the page opens and at each connect: the router it found before, by its MAC address, at its address of the
    /// moment. With none found before, the page takes the only router that answers and leaves a choice among several to
    /// the person, and a connect takes the first that answers.
    /// </summary>
    LocalAuto
}
