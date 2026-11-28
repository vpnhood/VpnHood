using System.Net;

namespace VpnHood.AppLogic.App.Starlink;

/// <summary>Represents where <see cref="MndpDiscovery"/> listens and asks, and for how long.</summary>
internal sealed class MndpOptions
{
    /// <summary>The port MNDP speaks on, 5678.</summary>
    public const int DefaultPort = 5678;

    /// <summary>
    /// Gets the port to listen on, <see cref="DefaultPort"/> by default: a router answers with a broadcast to that port,
    /// not to the port that asked. The port is shared, as WinBox may hold it too. Zero takes a free port, which hears
    /// only an answer sent straight back.
    /// </summary>
    public int Port { get; init; } = DefaultPort;

    /// <summary>Gets where the request goes, the IPv4 broadcast on <see cref="DefaultPort"/> by default.</summary>
    public IPEndPoint RequestEndPoint { get; init; } = new(IPAddress.Broadcast, DefaultPort);

    /// <summary>Gets how long the discovery listens, three seconds by default.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Gets how often the request goes out while the discovery listens, every second by default, as a broadcast may be
    /// lost on Wi-Fi.
    /// </summary>
    public TimeSpan RequestInterval { get; init; } = TimeSpan.FromSeconds(1);
}
