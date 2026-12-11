using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Messaging;

namespace VpnHood.Core.Client;

internal static class ChannelProtocolValidator
{
    // a server's UDP port is of use from its protocol on: an older server's UDP has neither the server-reply bit nor the
    // freshness mark
    public static bool IsUdpChannelOffered(HelloResponse helloResponse) =>
        helloResponse is { UdpPort: > 0, ProtocolVersion: >= UdpDatagram.MinProtocolVersion };

    // what the session can carry its packets on: TCP always, UDP and QUIC where the session has them
    public static IReadOnlyList<ChannelProtocol> GetChannelProtocols(bool isUdpChannelSupported,
        bool isQuicChannelSupported)
    {
        var channelProtocols = new List<ChannelProtocol> { ChannelProtocol.Tcp };
        if (isUdpChannelSupported)
            channelProtocols.Add(ChannelProtocol.Udp);
        if (isQuicChannelSupported)
            channelProtocols.Add(ChannelProtocol.Quic);

        return channelProtocols;
    }

    // the protocol the session takes for the one asked for: TCP where it can not have that one
    public static ChannelProtocol Validate(ChannelProtocol value, SessionInfo sessionInfo, bool isQuicUnreachable) =>
        GetUnavailableReason(value, sessionInfo, isQuicUnreachable) == null ? value : ChannelProtocol.Tcp;

    // why the session can not have the protocol asked for, or null where it can
    public static string? GetUnavailableReason(ChannelProtocol value, SessionInfo sessionInfo, bool isQuicUnreachable)
    {
        return value switch {
            ChannelProtocol.Quic when !sessionInfo.IsQuicChannelSupported => "the session has no QUIC channel",
            ChannelProtocol.Quic when isQuicUnreachable => "QUIC does not reach the server from this network",
            ChannelProtocol.Udp when !sessionInfo.IsUdpChannelSupported => "the session has no UDP channel",
            _ => null
        };
    }
}
