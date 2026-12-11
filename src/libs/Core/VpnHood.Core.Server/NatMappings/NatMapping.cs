using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.NatMappings;

/// <summary>
/// Represents a connection that a NAT gave a source of the host: the address and port it leaves the host by in place of
/// the source inside.
/// </summary>
/// <param name="Protocol">The connection's protocol: <see cref="IpProtocol.Tcp"/> or <see cref="IpProtocol.Udp"/>.</param>
/// <param name="SourceEndPoint">The source inside the NAT, a session's virtual IP and its port.</param>
/// <param name="MappedEndPoint">The source the NAT gave the connection: the host's address and the port it leaves the host by.</param>
/// <param name="DestinationEndPoint">The connection's destination.</param>
/// <param name="CreatedTime">When the mapping was seen, in UTC: when the NAT made it, or a moment after.</param>
public readonly record struct NatMapping(
    IpProtocol Protocol,
    IpEndPointValue SourceEndPoint,
    IpEndPointValue MappedEndPoint,
    IpEndPointValue DestinationEndPoint,
    DateTime CreatedTime);
