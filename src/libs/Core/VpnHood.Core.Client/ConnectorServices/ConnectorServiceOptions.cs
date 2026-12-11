using VpnHood.Net.Toolkit.Net;
using VpnHood.Core.Proxies.Management.Abstractions;

namespace VpnHood.Core.Client.ConnectorServices;

internal class ConnectorServiceOptions
{
    public required VpnEndPoint VpnEndPoint { get; init; }
    public required IProxyConnector? ProxyConnector { get; init; }
    public required IClientSocketFactory SocketFactory { get; init; }
    public required TimeSpan RequestTimeout { get; init; }
    public required bool AllowChannelReuse { get; init; }
    public TransferBufferSize? TcpPacketChannelKernelBufferSize { get; init; }
    public TimeSpan QuicConnectTimeout { get; init; } = QuicStreamConnectionFactory.DefaultConnectTimeout;
}
