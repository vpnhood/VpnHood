namespace VpnHood.Core.Server;

internal class SessionLocalData
{
    public required ulong SessionId { get; init; }
    public required int ProtocolVersion { get; init; }
    public required VirtualIpBundle VirtualIps { get; init; }

    // the terms its hello agreed, which its recovery keeps, as its client goes by them; a record from before they were
    // kept has none, and its recovery takes the policy's
    public bool? AllowTcpPacket { get; init; }
    public bool? AllowTcpForwarding { get; init; }
    public bool? StartPadding { get; init; }
}