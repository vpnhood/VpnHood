using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using VpnHood.Net.Quic.Abstractions;
using VpnHood.Net.Toolkit.Sockets;

namespace VpnHood.Test.Providers;

// A test socket factory that blocks the client's way to its server as a network would: its QUIC connects fail at once,
// as where the path refuses UDP, or hang until cancelled, as where it drops UDP; and its TCP connects fail, as where
// the whole network is down, or wait until released
public class QuicBlockingSocketFactory : TestSocketFactory
{
    private readonly ManualResetEventSlim _tcpConnectsReleased = new(true);
    public volatile bool FailQuicConnects; // connects begun from now on fail at once
    public int FailNextQuicConnects; // this many connects from now on fail at once, as FailQuicConnects does
    public volatile bool HoldQuicConnects; // connects begun from now on hang until cancelled
    public volatile bool FailTcpConnects;
    public int FailedQuicConnectCount;
    public int HeldQuicConnectCount;
    public int QuicConnectCount; // the connects made
    public int QuicStreamOpenCount; // the streams those connections opened: a request or a channel on QUIC
    public int FailedTcpConnectCount;
    public int HeldTcpConnectCount;
    public TimeSpan? LastQuicHoldTime; // how long the last held QUIC connect waited for its cancel

    // TCP connects begun from now on wait, their thread blocked, until ReleaseTcpConnects
    public void HoldTcpConnects() => _tcpConnectsReleased.Reset();
    public void ReleaseTcpConnects() => _tcpConnectsReleased.Set();

    public override TcpClient CreateTcpClient(IPEndPoint ipEndPoint, TcpClientOptions? options = null)
    {
        if (FailTcpConnects) {
            Interlocked.Increment(ref FailedTcpConnectCount);
            throw new SocketException((int)SocketError.NetworkUnreachable);
        }

        if (!_tcpConnectsReleased.IsSet) {
            Interlocked.Increment(ref HeldTcpConnectCount);
            if (!_tcpConnectsReleased.Wait(TimeSpan.FromSeconds(60)))
                throw new TimeoutException("The test never released its TCP connects.");
        }

        return base.CreateTcpClient(ipEndPoint, options);
    }

    public override IQuicClient CreateClient() => new BlockingQuicClient(base.CreateClient(), this);

    private sealed class BlockingQuicClient(IQuicClient quicClient, QuicBlockingSocketFactory owner) : IQuicClient
    {
        public async ValueTask<IQuicConnection> ConnectAsync(QuicClientConnectOptions options,
            CancellationToken cancellationToken)
        {
            if (owner.FailQuicConnects || Interlocked.Decrement(ref owner.FailNextQuicConnects) >= 0) {
                Interlocked.Increment(ref owner.FailedQuicConnectCount);
                throw new IOException("The test's network refuses QUIC.");
            }

            if (owner.HoldQuicConnects) {
                Interlocked.Increment(ref owner.HeldQuicConnectCount);
                var holdStartTime = Stopwatch.GetTimestamp();
                try {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                finally {
                    owner.LastQuicHoldTime = Stopwatch.GetElapsedTime(holdStartTime);
                }
            }

            var connection = await quicClient.ConnectAsync(options, cancellationToken);
            Interlocked.Increment(ref owner.QuicConnectCount);
            return new CountingQuicConnection(connection, owner);
        }
    }

    private sealed class CountingQuicConnection(IQuicConnection connection, QuicBlockingSocketFactory owner)
        : IQuicConnection
    {
        public IPEndPoint LocalEndPoint => connection.LocalEndPoint;
        public IPEndPoint RemoteEndPoint => connection.RemoteEndPoint;

        public ValueTask<Stream> OpenOutboundStreamAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref owner.QuicStreamOpenCount);
            return connection.OpenOutboundStreamAsync(cancellationToken);
        }

        public ValueTask<Stream> AcceptInboundStreamAsync(CancellationToken cancellationToken) =>
            connection.AcceptInboundStreamAsync(cancellationToken);

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
