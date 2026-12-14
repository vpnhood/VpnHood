using System.Net;
using VpnHood.Net.Toolkit.Net;
using System.Security.Cryptography.X509Certificates;

namespace VpnHood.Core.Server;

internal class ServerHostConfiguration
{
    public required IReadOnlyList<IPEndPoint> TcpEndPoints { get; init; } = [];
    public required IReadOnlyList<IPEndPoint> UdpEndPoints { get; init; } = [];
    public required IReadOnlyList<IPEndPoint> QuicEndPoints { get; init; } = [];
    public required IPAddress[]? DnsServers { get; init; }
    public required X509Certificate2[] Certificates { get; init; } = [];
    public required TransferBufferSize? UdpChannelBufferSize { get; init; }
    public required string? SpeedTestKey { get; init; }
}