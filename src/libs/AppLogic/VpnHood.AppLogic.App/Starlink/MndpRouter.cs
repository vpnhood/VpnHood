using System.Net;
using System.Net.NetworkInformation;

namespace VpnHood.AppLogic.App.Starlink;

/// <summary>Represents a MikroTik router as it answered MikroTik's neighbor discovery (MNDP).</summary>
internal sealed class MndpRouter
{
    /// <summary>
    /// Gets the MAC address of the router's interface that answered: what tells two routers apart, also where they share
    /// an address or have none.
    /// </summary>
    public required PhysicalAddress MacAddress { get; init; }

    /// <summary>
    /// Gets the address the answer came from, or <see langword="null"/> where the router has none, as after a reset
    /// with no default configuration, when it answers from 0.0.0.0.
    /// </summary>
    /// <remarks>It is the sender's, not the address the answer names, which may be another interface's.</remarks>
    public required IPAddress? IpAddress { get; init; }

    /// <summary>Gets the router's name, its identity, as <c>MikroTik</c>, or <see langword="null"/> where it gave none.</summary>
    public string? Identity { get; init; }

    /// <summary>Gets the router's model, as <c>RB941-2nD</c>, or <see langword="null"/> where it gave none.</summary>
    public string? Board { get; init; }

    /// <summary>Gets the router's RouterOS version, or <see langword="null"/> where it gave none.</summary>
    public string? Version { get; init; }

    /// <summary>
    /// Gets the name of the router's interface that answered, as <c>bridge</c>, or <see langword="null"/> where it gave
    /// none.
    /// </summary>
    public string? InterfaceName { get; init; }
}
