using System.Diagnostics;
using System.Net;
using VpnHood.Core.Client;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

// Whether QUIC reaches the server, as QuicReachability keeps it, on a QUIC client whose connects the test answers by
// hand: no network
[TestClass]
public class QuicReachabilityTest : TestBase
{
    private static readonly IPEndPoint QuicEndPoint = new(IPAddress.Loopback, 443);
    private static readonly VpnEndPoint VpnEndPoint = new(QuicEndPoint, "localhost", CertificateHash: null, PathBase: null);

    // a QUIC connection that serves streams holds the mark back at the first failed handshake, not at the second
    [TestMethod]
    public async Task A_live_connection_holds_the_mark_back_at_the_first_failed_handshake_only()
    {
        await using var factory = CreateFactory(new ManualQuicClient());
        using var reachability = CreateReachability(factory);
        var networkGeneration = reachability.NetworkGeneration;

        reachability.RecordHandshake(Stopwatch.GetTimestamp(), new IOException("The path refused it."));
        Assert.IsFalse(reachability.TryMark(networkGeneration, hasLiveConnection: true, onMark: () => { }));

        reachability.RecordHandshake(Stopwatch.GetTimestamp(), new IOException("The path refused it again."));
        var isOnMarkCalled = false;
        Assert.IsTrue(reachability.TryMark(networkGeneration, hasLiveConnection: true, onMark: () => isOnMarkCalled = true));
        Assert.IsTrue(reachability.IsUnreachable);
        Assert.IsTrue(isOnMarkCalled);
    }

    // a handshake that gets through starts the count again
    [TestMethod]
    public async Task A_handshake_that_gets_through_starts_the_count_again()
    {
        await using var factory = CreateFactory(new ManualQuicClient());
        using var reachability = CreateReachability(factory);
        var networkGeneration = reachability.NetworkGeneration;

        reachability.RecordHandshake(Stopwatch.GetTimestamp(), new IOException("The path refused it."));
        reachability.RecordHandshake(Stopwatch.GetTimestamp(), error: null);
        reachability.RecordHandshake(Stopwatch.GetTimestamp(), new IOException("The path refused it again."));
        Assert.IsFalse(reachability.TryMark(networkGeneration, hasLiveConnection: true, onMark: () => { }));
    }

    // while marked, a handshake is tried at once and then after a wait; the first that gets through takes the mark back,
    // and its connection stays for the requests
    [TestMethod]
    public async Task A_mark_is_taken_back_by_the_first_handshake_that_gets_through()
    {
        var quicClient = new ManualQuicClient();
        await using var factory = CreateFactory(quicClient);
        using var reachability = CreateReachability(factory, minProbeDelay: TimeSpan.FromMilliseconds(300));
        var changeCount = 0;
        reachability.Changed += (_, _) => Interlocked.Increment(ref changeCount);

        Assert.IsTrue(reachability.TryMark(reachability.NetworkGeneration, hasLiveConnection: false, onMark: () => { }));
        Assert.AreEqual(1, changeCount);

        // the try at once fails; the next comes after the wait
        await VhTestUtil.AssertEqualsWait(1, () => quicClient.ConnectCount, cancellationToken: TestCt);
        var failTime = Stopwatch.GetTimestamp();
        quicClient.GetConnect(0).SetException(new IOException("The path still refuses it."));
        await VhTestUtil.AssertEqualsWait(2, () => quicClient.ConnectCount, cancellationToken: TestCt);
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(250), Stopwatch.GetElapsedTime(failTime));
        Assert.IsTrue(reachability.IsUnreachable);

        // the event comes right after the mark goes, on the probe's own thread
        quicClient.GetConnect(1).SetResult(new TestQuicConnection());
        await VhTestUtil.AssertEqualsWait(false, () => reachability.IsUnreachable, cancellationToken: TestCt);
        await VhTestUtil.AssertEqualsWait(2, () => Volatile.Read(ref changeCount), cancellationToken: TestCt);
        Assert.IsTrue(factory.HasLiveConnection);
    }

    // a network change stops the old network's probe, keeps the mark, and tries a handshake at once, without the wait
    [TestMethod]
    public async Task A_network_change_keeps_the_mark_and_tries_a_handshake_at_once()
    {
        var quicClient = new ManualQuicClient();
        await using var factory = CreateFactory(quicClient);
        using var reachability = CreateReachability(factory);
        Assert.IsTrue(reachability.TryMark(reachability.NetworkGeneration, hasLiveConnection: false, onMark: () => { }));
        await VhTestUtil.AssertEqualsWait(1, () => quicClient.ConnectCount, cancellationToken: TestCt);

        reachability.NetworkChanging();
        await VhTestUtil.AssertEqualsWait(1, () => Volatile.Read(ref quicClient.CanceledCount), cancellationToken: TestCt);
        reachability.NetworkChanged();
        Assert.IsTrue(reachability.IsUnreachable);
        await VhTestUtil.AssertEqualsWait(2, () => quicClient.ConnectCount, cancellationToken: TestCt);

        quicClient.GetConnect(1).SetResult(new TestQuicConnection());
        await VhTestUtil.AssertEqualsWait(false, () => reachability.IsUnreachable, cancellationToken: TestCt);
    }

    // a probe runs only while the session asks for QUIC: it stops where TCP or UDP is chosen, and starts again at once
    // where QUIC is chosen again
    [TestMethod]
    public async Task A_probe_runs_only_while_QUIC_is_asked_for()
    {
        var quicClient = new ManualQuicClient();
        await using var factory = CreateFactory(quicClient);
        using var reachability = CreateReachability(factory);
        Assert.IsTrue(reachability.TryMark(reachability.NetworkGeneration, hasLiveConnection: false, onMark: () => { }));
        await VhTestUtil.AssertEqualsWait(1, () => quicClient.ConnectCount, cancellationToken: TestCt);

        reachability.SetWanted(false);
        await VhTestUtil.AssertEqualsWait(1, () => Volatile.Read(ref quicClient.CanceledCount), cancellationToken: TestCt);

        reachability.SetWanted(true);
        await VhTestUtil.AssertEqualsWait(2, () => quicClient.ConnectCount, cancellationToken: TestCt);
        quicClient.GetConnect(1).SetResult(new TestQuicConnection());
        await VhTestUtil.AssertEqualsWait(false, () => reachability.IsUnreachable, cancellationToken: TestCt);
    }

    // right after a failed handshake, a request that needs one takes TCP at once, for the handshake limit's time
    [TestMethod]
    public async Task A_request_right_after_a_failed_handshake_takes_TCP_at_once()
    {
        await using var factory = CreateFactory(new ManualQuicClient());
        using var reachability = CreateReachability(factory, connectTimeout: TimeSpan.FromMilliseconds(500));
        Assert.IsFalse(reachability.IsRecentFailure);

        reachability.RecordHandshake(Stopwatch.GetTimestamp(), new IOException("The path refused it."));
        Assert.IsTrue(reachability.IsRecentFailure);
        await VhTestUtil.AssertEqualsWait(false, () => reachability.IsRecentFailure, cancellationToken: TestCt);
    }

    // a handshake begun on the old network, and a request's finding there, count no more on the new one
    [TestMethod]
    public async Task A_failure_from_the_old_network_counts_no_more()
    {
        await using var factory = CreateFactory(new ManualQuicClient());
        using var reachability = CreateReachability(factory);
        var oldNetworkGeneration = reachability.NetworkGeneration;
        var oldHandshakeStartTime = Stopwatch.GetTimestamp();
        reachability.NetworkChanging();
        reachability.NetworkChanged();

        reachability.RecordHandshake(oldHandshakeStartTime, new IOException("The path refused it."));
        Assert.IsFalse(reachability.IsRecentFailure);
        Assert.IsFalse(reachability.TryMark(oldNetworkGeneration, hasLiveConnection: false, onMark: () => { }));
        Assert.IsFalse(reachability.IsUnreachable);
    }

    private static QuicStreamConnectionFactory CreateFactory(ManualQuicClient quicClient) =>
        new(quicClient, VpnEndPoint, (_, _, _, _) => true) { QuicEndPoint = QuicEndPoint };

    private static QuicReachability CreateReachability(QuicStreamConnectionFactory factory,
        TimeSpan? connectTimeout = null, TimeSpan? minProbeDelay = null) =>
        new(factory.ConnectNew, connectTimeout ?? TimeSpan.FromSeconds(30), minProbeDelay ?? TimeSpan.FromMinutes(1),
            maxProbeDelay: TimeSpan.FromMinutes(30));
}
