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
    /// The relay is a MikroTik router on the device's own network, at the address the person gave or the app found
    /// (<see cref="StarlinkSettings.LocalAddress"/>).
    /// </summary>
    Local
}
