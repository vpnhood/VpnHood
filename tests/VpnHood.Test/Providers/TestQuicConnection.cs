using System.Net;
using VpnHood.Net.Quic.Abstractions;

namespace VpnHood.Test.Providers;

// A QUIC connection that reaches no one: its streams are memory streams, and it counts its closes
public sealed class TestQuicConnection : IQuicConnection
{
    public int DisposeCount;
    public IPEndPoint LocalEndPoint { get; } = new(IPAddress.Loopback, 1);
    public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 2);

    public ValueTask<Stream> OpenOutboundStreamAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<Stream>(new MemoryStream());

    public ValueTask<Stream> AcceptInboundStreamAsync(CancellationToken cancellationToken) =>
        ValueTask.FromException<Stream>(new NotSupportedException());

    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref DisposeCount);
        return ValueTask.CompletedTask;
    }
}
