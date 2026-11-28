using System.Net;
using System.Text.Json.Serialization;
using VpnHood.Net.Toolkit.Converters;

namespace VpnHood.AppLogic.Api.Starlink;

/// <summary>Represents a MikroTik router that answered on the device's local network (<see cref="IStarlinkApi.FindRouters"/>).</summary>
public sealed class MikroTikRouterInfo
{
    /// <summary>
    /// Gets the MAC address of the router's interface that answered, as <c>AA:BB:CC:DD:EE:FF</c>: what tells two routers
    /// apart, also where they share an address or have none.
    /// </summary>
    public required string MacAddress { get; init; }

    /// <summary>
    /// Gets the address the router answered from, or <see langword="null"/> where it has none, as after a reset with no
    /// default configuration.
    /// </summary>
    [JsonConverter(typeof(IPAddressConverter))]
    public required IPAddress? IpAddress { get; init; }

    /// <summary>Gets the router's name, its identity, as <c>MikroTik</c>, or <see langword="null"/> where it gave none.</summary>
    public required string? Identity { get; init; }

    /// <summary>Gets the router's model, as <c>RB941-2nD</c>, or <see langword="null"/> where it gave none.</summary>
    public required string? Board { get; init; }

    /// <summary>Gets the router's RouterOS version, or <see langword="null"/> where it gave none.</summary>
    public required string? Version { get; init; }

    /// <summary>
    /// Gets the name of the router's interface that answered, as <c>bridge</c>, or <see langword="null"/> where it gave
    /// none.
    /// </summary>
    public required string? InterfaceName { get; init; }
}
