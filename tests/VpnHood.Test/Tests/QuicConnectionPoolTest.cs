using System.Net;
using VpnHood.Core.Client;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

// The QUIC connection pool's own rules, on a QUIC client whose connects the test answers by hand: no network
[TestClass]
public class QuicConnectionPoolTest : TestBase
{
    private static readonly IPEndPoint QuicEndPoint = new(IPAddress.Loopback, 443);
    private static readonly VpnEndPoint VpnEndPoint = new(QuicEndPoint, "localhost", CertificateHash: null, PathBase: null);

    // a request that waited for a handshake that failed fails with it, rather than wait for a handshake of its own
    [TestMethod]
    public async Task A_request_that_waited_for_a_failed_handshake_fails_with_it()
    {
        var quicClient = new ManualQuicClient();
        await using var item = CreateItem(quicClient);
        var first = OpenStream(item, TestCt);
        var second = OpenStream(item, TestCt);
        await VhTestUtil.AssertEqualsWait(1, () => quicClient.ConnectCount, cancellationToken: TestCt);

        quicClient.GetConnect(0).SetException(new IOException("The path refused it."));
        await Assert.ThrowsExactlyAsync<QuicConnectException>(() => first);
        await Assert.ThrowsExactlyAsync<QuicConnectException>(() => second);
        Assert.AreEqual(1, quicClient.ConnectCount);
    }

    // a handshake that its caller gave up leaves its connection for good: a request that waited for it takes another,
    // as a handshake there would make a connection that no pool holds
    [TestMethod]
    public async Task A_request_that_waited_for_a_handshake_given_up_takes_another_connection()
    {
        var quicClient = new ManualQuicClient();
        await using var factory = new QuicStreamConnectionFactory(quicClient, VpnEndPoint, (_, _, _, _) => true) {
            QuicEndPoint = QuicEndPoint
        };
        using var firstCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var first = factory.CreateConnection("first", firstCts.Token);
        var second = factory.CreateConnection("second", TestCt);
        await VhTestUtil.AssertEqualsWait(1, () => quicClient.ConnectCount, cancellationToken: TestCt);

        await firstCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => first);

        // the second request's handshake, on a connection of its own, which the pool holds
        await VhTestUtil.AssertEqualsWait(2, () => quicClient.ConnectCount, cancellationToken: TestCt);
        var quicConnection = new TestQuicConnection();
        quicClient.GetConnect(1).SetResult(quicConnection);
        await using var streamConnection = await second;
        Assert.IsTrue(factory.HasLiveConnection);

        factory.DropConnections();
        await VhTestUtil.AssertEqualsWait(1, () => quicConnection.DisposeCount, cancellationToken: TestCt);
        Assert.IsFalse(factory.HasLiveConnection);
    }

    // a connection that comes up after its pool closed it, as at a network change, is closed by its own connect
    [TestMethod]
    public async Task A_connection_that_comes_up_after_its_pool_closed_it_is_closed()
    {
        var quicClient = new ManualQuicClient();
        var item = CreateItem(quicClient);
        var open = OpenStream(item, TestCt);
        await VhTestUtil.AssertEqualsWait(1, () => quicClient.ConnectCount, cancellationToken: TestCt);

        await item.DisposeAsync();
        var quicConnection = new TestQuicConnection();
        quicClient.GetConnect(0).SetResult(quicConnection);
        await Assert.ThrowsExactlyAsync<QuicConnectionGoneException>(() => open);
        await VhTestUtil.AssertEqualsWait(1, () => quicConnection.DisposeCount, cancellationToken: TestCt);
    }

    private static QuicStreamConnectionItem CreateItem(ManualQuicClient quicClient) => new(quicClient,
        maxStreamsPerConnection: 30, maxLifetimeStreamsPerConnection: 500, QuicEndPoint,
        connectTimeout: TimeSpan.FromSeconds(30), handshakeEnded: (_, _) => { });

    private static Task<IStreamConnection> OpenStream(QuicStreamConnectionItem item,
        CancellationToken cancellationToken) =>
        item.OpenStreamConnection(VpnEndPoint, (_, _, _, _) => true, "test", cancellationToken);
}
