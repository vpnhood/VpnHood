using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Net.Packets;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Test.Device;
using VpnHood.Test.Extensions;

namespace VpnHood.Test.Tests;

[TestClass]
public class VpnAdapterRecoveryTest : TestBase
{
    private static VpnAdapterOptions CreateAdapterOptions(int? mtu = null, string virtualIpNetworkV4 = "10.0.0.1/24")
    {
        return new VpnAdapterOptions {
            SessionName = null,
            VirtualIpNetworkV4 = IpNetwork.Parse(virtualIpNetworkV4),
            IncludeNetworks = [IpNetwork.AllV4],
            DnsServers = [],
            Mtu = mtu
        };
    }

    private static IpPacket BuildPacket()
    {
        return PacketBuilder.BuildUdp(IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.0.0.3"), 1000, 53, new byte[16]);
    }

    private async Task<Exception> WaitForFailed(TestFaultyVpnAdapter adapter, Func<Task> action)
    {
        var failed = new TaskCompletionSource<Exception>();
        adapter.Failed += (_, ex) => failed.TrySetResult(ex);
        await action();
        return await failed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    [TestMethod]
    public async Task Failed_restart_raises_Failed_and_leaves_the_adapter_stopped()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        Assert.IsTrue(adapter.IsStarted);

        // the restart's start fails, so the owner hears it and the adapter stays down
        adapter.FailStart = true;
        var ex = await WaitForFailed(adapter, () =>
            Assert.ThrowsExactlyAsync<IOException>(() => adapter.Restart(TestCt)));
        Assert.IsInstanceOfType<IOException>(ex);
        Assert.IsFalse(adapter.IsStarted);

        // no retry without AutoRestart
        var startCount = adapter.StartCount;
        await Task.Delay(1000, TestCt);
        Assert.AreEqual(startCount, adapter.StartCount);
    }

    [TestMethod]
    public async Task Failed_restart_is_retried_until_it_starts()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: true);
        var failedCount = 0;
        adapter.Failed += (_, _) => failedCount++;
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the restart's start fails, and the adapter retries by itself once the fault is gone
        adapter.FailStart = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => adapter.Restart(TestCt));
        Assert.IsFalse(adapter.IsStarted);
        await AssertEqualsWait(true, () => adapter.StartCount >= 4, timeout: 10000); // two retries: it keeps trying
        adapter.FailStart = false;
        await AssertEqualsWait(2, () => adapter.OpenCount, timeout: 10000);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(0, failedCount);
    }

    [TestMethod]
    public async Task Stop_ends_the_retry()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: true);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        adapter.FailStart = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => adapter.Restart(TestCt));
        await adapter.Stop();
        adapter.FailStart = false;

        // no retry after the owner's stop, and no restart either
        var startCount = adapter.StartCount;
        await Task.Delay(1000, TestCt);
        await adapter.Restart(TestCt);
        Assert.AreEqual(startCount, adapter.StartCount);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Stop_during_a_restart_leaves_the_adapter_stopped()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var failedCount = 0;
        adapter.Failed += (_, _) => failedCount++;
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the owner's stop lands in the restart's pause: the restart ends, nothing starts it again, and
        // the owner is not told of a stop it asked for (a client's disconnect during a network change)
        var restartTask = adapter.Restart(TestCt);
        await AssertEqualsWait(false, () => adapter.IsStarted);
        await adapter.Stop();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => restartTask);
        await Task.Delay(1000, TestCt);
        Assert.IsFalse(adapter.IsStarted);
        Assert.AreEqual(1, adapter.OpenCount);
        Assert.AreEqual(0, failedCount);
    }

    [TestMethod]
    public async Task Owner_failed_start_is_not_retried()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: true);
        var failedCount = 0;
        adapter.Failed += (_, _) => failedCount++;

        // the caller has the exception: nothing to keep started
        adapter.FailStart = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => adapter.Start(CreateAdapterOptions(), TestCt));
        adapter.FailStart = false;
        await Task.Delay(1000, TestCt);
        Assert.AreEqual(1, adapter.StartCount);
        Assert.IsFalse(adapter.IsStarted);
        Assert.AreEqual(0, failedCount);
    }

    [TestMethod]
    public async Task Read_errors_stop_the_adapter_and_raise_Failed()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        var ex = await WaitForFailed(adapter, () => {
            adapter.FailRead = true;
            return Task.CompletedTask;
        });
        Assert.IsInstanceOfType<IOException>(ex);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Read_errors_restart_the_adapter()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: true);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the reader's errors stop the adapter; the retry brings it back once they are gone
        adapter.FailRead = true;
        await AssertEqualsWait(false, () => adapter.IsStarted);
        adapter.FailRead = false;
        await AssertEqualsWait(2, () => adapter.OpenCount, timeout: 10000);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(2, adapter.StartCount);
    }

    [TestMethod]
    public async Task A_failure_of_the_adapters_own_stops_it_and_raises_Failed()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // what the Linux adapter does when a new network's link keeps its DNS domain: the run ends, and the owner
        // hears why, where a log line left the VPN up and leaking
        var failure = new InvalidOperationException("Test: the adapter cannot go on.");
        var ex = await WaitForFailed(adapter, () => adapter.FailRun(failure));
        Assert.AreSame(failure, ex);
        Assert.IsFalse(adapter.IsStarted);
        Assert.IsFalse(adapter.IsAdded);

        // not started: nothing to stop, and no second notice
        await adapter.FailRun(failure);
        Assert.AreEqual(1, adapter.StartCount);
    }

    [TestMethod]
    public async Task A_failure_of_the_adapters_own_restarts_an_adapter_that_keeps_itself_up()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: true);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        await adapter.FailRun(new InvalidOperationException("Test: the adapter cannot go on."));
        Assert.IsFalse(adapter.IsStarted);
        await AssertEqualsWait(2, () => adapter.OpenCount, timeout: 10000);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_failure_found_in_a_run_that_has_ended_leaves_the_next_run_up()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        var firstRunId = adapter.CurrentRunId;
        Assert.AreNotEqual(0, firstRunId);

        // a look that began in the first run comes to its failure after the owner has stopped it and started it
        // again: the failure was the first run's, whose host the new start has looked at anew
        await adapter.Stop();
        await adapter.Start(CreateAdapterOptions(), TestCt);
        Assert.AreNotEqual(firstRunId, adapter.CurrentRunId);
        await adapter.FailRun(new InvalidOperationException("Test: a failure of the first run."), firstRunId);
        Assert.IsTrue(adapter.IsStarted);

        // nor one found while no run was up, as in a start that had not yet brought the adapter up
        await adapter.FailRun(new InvalidOperationException("Test: a failure of no run."), runId: 0);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(2, adapter.StartCount);
    }

    [TestMethod]
    public async Task Stop_waits_for_the_reader()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.HoldReader = true;
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsReaderHeld);

        // the stop waits while the reader is held, and ends once the reader has left
        var stopTask = Task.Run(adapter.Stop, TestCt);
        await Task.Delay(500, TestCt);
        Assert.IsFalse(stopTask.IsCompleted);
        adapter.ReleaseReader();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        Assert.IsTrue(adapter.ReaderEndedAtClose);
        Assert.IsFalse(adapter.WasReadingAtClose);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Reader_stop_does_not_wait_for_itself()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsReading);

        // the read errors stop the adapter on the reader's thread: at once, not after the wait's 5 s
        adapter.FailRead = true;
        var stopwatch = Stopwatch.StartNew();
        await AssertEqualsWait(false, () => adapter.IsStarted, timeout: 3000);
        Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(3));
        Assert.IsTrue(adapter.ReaderEndedAtClose);
        Assert.IsTrue(adapter.WasReadingAtClose);
    }

    [TestMethod]
    public async Task Reader_that_outlived_its_stop_leaves_the_next_run()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.ReaderWaitTimeout = TimeSpan.FromMilliseconds(100);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the reader is held past its stop's wait, and the next run starts beside it
        adapter.HoldReader = true;
        await AssertEqualsWait(true, () => adapter.IsReaderHeld);
        await adapter.Stop();
        Assert.IsFalse(adapter.ReaderEndedAtClose);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(2, () => adapter.ReadingCount);

        // once released, the old reader finds its run retired and leaves; the new one reads on
        adapter.ReleaseReader();
        await AssertEqualsWait(1, () => adapter.ReadingCount);
        await Task.Delay(200, TestCt);
        Assert.AreEqual(1, adapter.ReadingCount);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_reader_retired_while_it_read_hands_nothing_on()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.ReaderWaitTimeout = TimeSpan.FromMilliseconds(100);
        var receivedCount = 0;
        adapter.PacketReceived += (_, ipPacket) => {
            Interlocked.Increment(ref receivedCount);
            ipPacket.Dispose();
        };
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the reader is held in a read, past its stop's wait, and the next run starts beside it
        adapter.HoldRead = true;
        await AssertEqualsWait(true, () => adapter.IsReadHeld);
        await adapter.Stop();
        Assert.IsFalse(adapter.ReaderEndedAtClose);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(2, () => adapter.ReadingCount);

        // The read ends with a packet, in a run that is not its reader's. Handed on, it reached the receivers
        // beside the new run's own reader: a real adapter's late reader may take a packet of the next open
        adapter.ReleaseRead();
        await AssertEqualsWait(1, () => adapter.ReadingCount);
        Assert.AreEqual(0, receivedCount);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Start_overtaken_by_a_stop_starts_no_reader()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { StopAfterOpen = true };

        // the owner's stop lands between the start's open and its reader: the start reports the stop,
        // and no reader runs on the stopped adapter
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            adapter.Start(CreateAdapterOptions(), TestCt));
        await Task.Delay(200, TestCt);
        Assert.AreEqual(0, adapter.ReadingCount);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Start_overtaken_before_its_add_removes_what_it_added(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.StopBeforeAdd = !dispose;
        adapter.DisposeBeforeAdd = dispose;

        // the owner's stop or dispose lands before the start adds the adapter, so it finds nothing; the start
        // adds it anyway, as a step that ignores the token does, then ends before its routes and reports the
        // stop, and what it added goes with it: after a dispose no later start would clear it
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            adapter.Start(CreateAdapterOptions(), TestCt));
        Assert.AreEqual(0, adapter.RouteCount);
        Assert.AreEqual(0, adapter.OpenCount);
        Assert.IsFalse(adapter.IsAdded);
        Assert.AreEqual(0, adapter.ReadingCount);
    }

    [TestMethod]
    public async Task Start_overtaken_at_its_routes_opens_no_device()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { StopAtRoute = true };

        // the owner's stop lands in a route step that ignores the token: the start opens no device after it
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            adapter.Start(CreateAdapterOptions(), TestCt));
        Assert.AreEqual(0, adapter.OpenCount);
        Assert.IsFalse(adapter.IsAdded);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Stop_ends_a_start_under_way_at_its_next_step(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeAdd = true };

        // the owner's stop or dispose cancels the start held before its add, which then adds nothing, rather
        // than adding the rest after the stop until its end finds it stopped
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        if (dispose)
            adapter.Dispose();
        else
            await adapter.Stop();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        Assert.IsFalse(adapter.IsAdded);
        Assert.AreEqual(0, adapter.OpenCount);
    }

    [TestMethod]
    public async Task A_stopped_start_leaves_the_next_run_alone()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeAdd = true, HoldToItsEnd = true };

        // the start holds in a step its cancel never cuts, as a command that runs to its end, past the owner's stop:
        // the owner's next start waits for its end, and its cleanup then leaves that start's run alone
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        await adapter.Stop();
        adapter.HoldBeforeAdd = false;
        var nextStartTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertWaitsForTheStartUnderWay(nextStartTask);

        adapter.ReleaseStart();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        await nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.IsTrue(adapter.IsAdded);
    }

    [TestMethod]
    public async Task A_start_the_next_start_overtook_leaves_its_run_alone()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeAdd = true, HoldToItsEnd = true };

        // as above with no stop between, and the next start on another network: the held start, once its step ends,
        // writes its own gateway, which must not stay as the next run's
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        adapter.HoldBeforeAdd = false;
        var nextStartTask = adapter.Start(CreateAdapterOptions(virtualIpNetworkV4: "10.1.0.1/24"), TestCt);
        await AssertWaitsForTheStartUnderWay(nextStartTask);

        adapter.ReleaseStart();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        await nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.IsTrue(adapter.IsAdded);
        Assert.AreEqual(IPAddress.Parse("10.1.0.1"), adapter.GatewayIpV4);
    }

    [TestMethod]
    public async Task A_start_held_before_it_marks_the_adapter_started_leaves_the_next_run_alone()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldNatCheck = true };
        try {
            // the start holds in its first look at its NAT, before it marks the adapter started, which holds its thread:
            // the owner's next start, with no stop between, waits for it, and it then ends without marking that run
            var startTask = Task.Run(() => adapter.Start(new VpnAdapterOptions {
                SessionName = null,
                VirtualIpNetworkV4 = IpNetwork.Parse("10.0.0.1/24"),
                DnsServers = [],
                UseNat = true
            }, TestCt), TestCt);
            await AssertEqualsWait(true, () => adapter.IsNatCheckHeld);
            var nextStartTask = adapter.Start(CreateAdapterOptions(), TestCt);
            await AssertWaitsForTheStartUnderWay(nextStartTask);

            adapter.ReleaseNatCheck();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
            await nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            Assert.IsTrue(adapter.IsStarted);
            Assert.AreEqual(1, adapter.OpenCount);
        }
        finally {
            // an assertion that failed before the hold was released: the adapter's disposal waits for what the hold keeps
            adapter.ReleaseNatCheck();
        }
    }

    [TestMethod]
    public async Task A_stopped_start_held_in_its_open_starts_no_reader_over_the_next_run()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeOpen = true, HoldToItsEnd = true };

        // the start holds at its open, past the owner's stop: once the open ends, it must end there, where it started
        // its reader over the run of the owner's next start
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        await adapter.Stop();
        adapter.HoldBeforeOpen = false;
        var nextStartTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertWaitsForTheStartUnderWay(nextStartTask);

        adapter.ReleaseStart();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        await nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        await AssertEqualsWait(1, () => adapter.ReadingCount);
    }

    [TestMethod]
    public async Task A_start_the_next_start_overtook_in_its_open_ends_there()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeOpen = true, HoldToItsEnd = true };

        // as above with no stop between: once its open ends, the overtaken start ends there, where it started its
        // reader and reported its run up, for the next start to stop that run at once
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        adapter.HoldBeforeOpen = false;
        var nextStartTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertWaitsForTheStartUnderWay(nextStartTask);

        adapter.ReleaseStart();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        await nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        await AssertEqualsWait(1, () => adapter.ReadingCount);
    }

    [TestMethod]
    public async Task A_start_a_later_start_overtook_as_it_waited_brings_nothing_up()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeAdd = true, HoldToItsEnd = true };

        // Two starts wait for the one under way, and the later one is canceled as it waits. The earlier one, which the
        // later one overtook, ends as it waits: it came up once the held start ended, and its keeping stayed when the
        // later one stopped its run, so a restart brought that run back
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        adapter.HoldBeforeAdd = false;
        var nextStartTask = adapter.Start(CreateAdapterOptions(virtualIpNetworkV4: "10.1.0.1/24"), TestCt);
        using var lastStartCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var lastStartTask = adapter.Start(CreateAdapterOptions(virtualIpNetworkV4: "10.2.0.1/24"), lastStartCts.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        await lastStartCts.CancelAsync();
        adapter.ReleaseStart();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            lastStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        await adapter.Restart(TestCt);
        Assert.IsFalse(adapter.IsStarted);
        Assert.AreEqual(0, adapter.OpenCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Stop_ends_a_start_that_waits_for_its_turn_at_once(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeAdd = true, HoldToItsEnd = true };

        // The owner's stop, or the disposal, while a start waits for the one under way: that start ends at once, where
        // it waited for the held start's end, for as long as a step that runs to its end held it, and after a disposal
        // then went on into the adapter's own code, a look at its NAT
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        adapter.HoldBeforeAdd = false;
        var nextStartTask = adapter.Start(new VpnAdapterOptions {
            SessionName = null,
            VirtualIpNetworkV4 = IpNetwork.Parse("10.0.0.1/24"),
            DnsServers = [],
            UseNat = true
        }, TestCt);
        if (dispose)
            await adapter.DisposeAsync();
        else
            await adapter.Stop();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            nextStartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));

        adapter.ReleaseStart();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        Assert.IsFalse(adapter.IsStarted);
        Assert.AreEqual(0, adapter.NatCheckCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Stop_ends_a_start_that_waits_for_a_teardown_at_once(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) {
            ReaderWaitTimeout = TimeSpan.FromSeconds(30)
        };

        await adapter.Start(CreateAdapterOptions(), TestCt);

        // a failure's teardown holds the stop lock while its close waits for the held reader
        adapter.HoldReader = true;
        await AssertEqualsWait(true, () => adapter.IsReaderHeld);
        var failTask = adapter.FailRun(new InvalidOperationException("Test: the adapter cannot go on."));
        try {
            await AssertEqualsWait(0, () => adapter.CurrentRunId);

            // The next start waits for that lock, to stop what is there. The owner's stop, or the disposal, ends that
            // start at once, where it waited for the teardown's end, and then waits for the teardown itself
            var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
            await Task.Delay(300, TestCt);
            Assert.IsFalse(startTask.IsCompleted);
            var stopTask = dispose ? adapter.DisposeAsync().AsTask() : adapter.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
            Assert.IsFalse(stopTask.IsCompleted);

            // the reader leaves: the teardown ends, and the stop after it finds nothing more to stop
            adapter.ReleaseReader();
            await failTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            await stopTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            Assert.IsFalse(adapter.IsStarted);
            Assert.AreEqual(1, adapter.OpenCount);
        }
        finally {
            adapter.ReleaseReader();
        }
    }

    // a start that came while another was under way waits for its end: it would otherwise be up in far less
    private async Task AssertWaitsForTheStartUnderWay(Task startTask)
    {
        await Task.Delay(300, TestCt);
        Assert.IsFalse(startTask.IsCompleted, "The start did not wait for the start under way.");
    }

    [TestMethod]
    public async Task Restart_leaves_a_start_under_way_alone()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: true) { HoldBeforeAdd = true };

        // an address change whose look began just before the owner's start fires a restart once that start has
        // marked the adapter started: the restart leaves it alone, where its stop would tear the start down
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        var restartTask = adapter.Restart(TestCt);
        adapter.ReleaseStart();
        await restartTask;
        await startTask;
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(1, adapter.StartCount);
    }

    [TestMethod]
    public async Task An_owners_start_during_a_restart_ends_the_restart()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the owner's start lands in the restart's pause: the restart ends there, where it started over the owner's
        // run with the old options once its pause was over
        var restartTask = adapter.Restart(TestCt);
        await AssertEqualsWait(false, () => adapter.IsStarted);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => restartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(2, adapter.StartCount);
        Assert.AreEqual(2, adapter.OpenCount);
    }

    [TestMethod]
    public async Task A_start_canceled_while_it_waits_still_ends_the_run_that_is_there()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { CheckInterface = true };
        await adapter.Start(CreateAdapterOptions(), TestCt);

        try {
            // a look for the interface holds the restart lock, which the owner's next start waits for
            adapter.HoldInterfaceCheck = true;
            var checkTask = Task.Run(adapter.HandleNetworkAvailabilityChanged, TestCt);
            await AssertEqualsWait(true, () => adapter.IsInterfaceCheckHeld);
            using var startCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
            var startTask = adapter.Start(CreateAdapterOptions(), startCts.Token);

            // The start is canceled in that wait. It has taken the run's keeping by then, so it ends the run all the
            // same: left up by the canceled wait, the run had no one to restart it, or to tell of its failure
            await startCts.CancelAsync();
            adapter.ReleaseInterfaceCheck();
            await checkTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
            Assert.IsFalse(adapter.IsStarted);
            Assert.AreEqual(1, adapter.OpenCount);
        }
        finally {
            // an assertion that failed before the hold was released: the adapter's disposal waits for what it keeps
            adapter.ReleaseInterfaceCheck();
        }
    }

    [TestMethod]
    public async Task An_owners_start_on_a_started_adapter_ends_the_run_that_is_there()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(new VpnAdapterOptions {
            SessionName = null,
            VirtualIpNetworkV4 = IpNetwork.Parse("10.0.0.1/24"),
            VirtualIpNetworkV6 = IpNetwork.Parse("fd00::1/64"),
            IncludeNetworks = [IpNetwork.AllV4],
            DnsServers = []
        }, TestCt);
        Assert.IsNotNull(adapter.GatewayIpV6);
        Assert.IsNull(adapter.ReaderEndedAtClose);

        // no stop first, and options without IPv6: the run that is up is closed, its reader waited for, and
        // nothing of it stays under the new run
        await adapter.Start(CreateAdapterOptions(), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(true, adapter.ReaderEndedAtClose);
        Assert.IsNull(adapter.GatewayIpV6);
        Assert.IsNotNull(adapter.GatewayIpV4);
        Assert.AreEqual(2, adapter.OpenCount);
    }

    [TestMethod]
    public async Task A_Started_handler_that_starts_a_started_adapter_leaves_the_others_only_the_new_run()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var firstOptions = CreateAdapterOptions();
        var secondOptions = CreateAdapterOptions();
        Task? secondStart = null;
        var heardOptions = new List<VpnAdapterOptions>(); // what the second subscriber is told, in order

        // the first subscriber answers the first run with a start of its own, with no stop before it, which is
        // still under way when the handler returns
        adapter.Started += (_, options) => {
            if (!ReferenceEquals(options, firstOptions))
                return;

            adapter.HoldBeforeAdd = true;
            secondStart = adapter.Start(secondOptions, TestCt);
        };
        adapter.Started += (_, options) => {
            lock (heardOptions)
                heardOptions.Add(options);
        };

        await adapter.Start(firstOptions, TestCt);
        Assert.IsNotNull(secondStart);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        adapter.ReleaseStart();
        await secondStart.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the second subscriber hears of the run that is up, not of the one its start had ended by its turn
        Assert.AreEqual(1, heardOptions.Count);
        Assert.AreSame(secondOptions, heardOptions[0]);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_packet_sent_while_starting_does_not_wait_out_the_send_backoff()
    {
        // a backoff of ~10 s, which a slow machine cannot pass for
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false, maxPacketSendDelay: TimeSpan.FromSeconds(5)) {
            HoldBeforeAdd = true
        };

        // the start holds before its add, as a restart's does while it sets the device up: the adapter is
        // started, its device not open yet, so the write fails; the packet goes at once, as in a stop
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);
        adapter.SendPacketQueued(BuildPacket());
        await AssertEqualsWait(1L, () => adapter.PacketStat.DroppedPackets, timeout: 2000);
        Assert.AreEqual(0L, adapter.PacketStat.SentPackets); // a drop is no packet sent

        adapter.ReleaseStart();
        await startTask;
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_packet_the_interface_keeps_refusing_is_counted_as_dropped()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false, maxPacketSendDelay: TimeSpan.FromMilliseconds(20));
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the write's retries run out and the packet is given up: a drop, not a packet sent
        adapter.RefuseWrite = true;
        adapter.SendPacketQueued(BuildPacket());
        await AssertEqualsWait(1L, () => adapter.PacketStat.DroppedPackets);
        Assert.AreEqual(0L, adapter.PacketStat.SentPackets);
        Assert.AreEqual(0L, adapter.PacketStat.SentBytes);

        // a packet the interface takes is counted as sent, as before
        adapter.RefuseWrite = false;
        var packet = BuildPacket();
        var packetLength = packet.PacketLength;
        adapter.SendPacketQueued(packet);
        await AssertEqualsWait(1L, () => adapter.PacketStat.SentPackets);
        Assert.AreEqual(packetLength, adapter.PacketStat.SentBytes);
        Assert.AreEqual(1L, adapter.PacketStat.DroppedPackets);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_Started_handler_may_stop_the_adapter_during_a_restart(bool dispose)
    {
        // not in a using: where the handler's stop waits for the restart that raised it, a dispose here would too
        var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        adapter.Started += (_, _) => {
            if (dispose)
                adapter.Dispose();
            else
                adapter.Stop().VhWaitSync();
        };

        // the restart ends, and the handler's stop with it
        await adapter.Restart(TestCt).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsFalse(adapter.IsStarted);
        adapter.Dispose();
    }

    [TestMethod]
    public async Task Started_is_raised_for_the_owners_start_and_for_each_restart()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var startedCount = 0;
        var wasStarted = false;
        adapter.Started += (_, _) => {
            wasStarted = adapter.IsStarted;
            Interlocked.Increment(ref startedCount);
        };

        await adapter.Start(CreateAdapterOptions(), TestCt);
        Assert.AreEqual(1, startedCount);
        Assert.IsTrue(wasStarted);

        await adapter.Restart(TestCt);
        Assert.AreEqual(2, startedCount);
        Assert.IsTrue(wasStarted);
    }

    [TestMethod]
    public async Task A_Started_handler_that_starts_the_adapter_again_leaves_the_others_only_the_new_run()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var firstOptions = CreateAdapterOptions();
        var secondOptions = CreateAdapterOptions();
        Task? secondStart = null;
        var heardOptions = new List<VpnAdapterOptions>(); // what the second subscriber is told, in order

        // the first subscriber answers the first run with a stop and a start of its own, which here completes
        // inside the handler, its own Started with it
        adapter.Started += (_, options) => {
            if (!ReferenceEquals(options, firstOptions))
                return;

            adapter.Stop().VhWaitSync();
            secondStart = adapter.Start(secondOptions, TestCt);
        };
        adapter.Started += (_, options) => heardOptions.Add(options);

        await adapter.Start(firstOptions, TestCt);
        Assert.IsNotNull(secondStart);
        await secondStart.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the second subscriber hears of the run that is up, and not, after it, of the one that was over by its turn
        Assert.AreEqual(1, heardOptions.Count);
        Assert.AreSame(secondOptions, heardOptions[0]);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_failed_Started_handler_does_not_keep_the_notice_from_the_next()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var startedCount = 0;
        adapter.Started += (_, _) => throw new InvalidOperationException("Test: the handler failed.");
        adapter.Started += (_, _) => startedCount++;

        // the failure is logged, not thrown out of the start
        await adapter.Start(CreateAdapterOptions(), TestCt);
        Assert.AreEqual(1, startedCount);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_failed_Failed_handler_does_not_keep_the_notice_from_the_next()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.Failed += (_, _) => throw new InvalidOperationException("Test: the handler failed.");
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the handler's failure is logged, and the next handler hears of the adapter's all the same
        var failure = new InvalidOperationException("Test: the adapter cannot go on.");
        var ex = await WaitForFailed(adapter, () => adapter.FailRun(failure));
        Assert.AreSame(failure, ex);
    }

    [TestMethod]
    public async Task The_Failed_handlers_after_one_that_stops_the_adapter_are_not_told()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var stopped = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failedCount = 0;
        adapter.Failed += (_, _) => stopped.TrySetResult(adapter.Stop());
        adapter.Failed += (_, _) => Interlocked.Increment(ref failedCount);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the first handler's stop answers the failure: the next one must not hear of a run its owner has stopped
        await adapter.FailRun(new InvalidOperationException("Test: the adapter cannot go on."));
        var stopTask = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await stopTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await Task.Delay(300, TestCt);
        Assert.AreEqual(0, failedCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_close_that_fails_does_not_skip_the_removal(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);
        Assert.IsTrue(adapter.IsAdded);

        // the close fails and the interface goes anyway: after a dispose no start comes to remove a leftover
        adapter.FailClose = true;
        if (dispose)
            adapter.Dispose();
        else
            await Assert.ThrowsExactlyAsync<IOException>(adapter.Stop);

        Assert.IsFalse(adapter.IsAdded);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Start_overtaken_by_a_stop_leaves_no_run_state(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.StopBeforeAdd = !dispose;
        adapter.DisposeBeforeAdd = dispose;

        // the stop clears the run's state, and the start, which runs on to its next check, writes some of it
        // again: the gateway of the address it adds. Its own cleanup clears that too
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            adapter.Start(CreateAdapterOptions(), TestCt));
        Assert.IsFalse(adapter.IsStarted);
        Assert.IsNull(adapter.AdapterIpNetworkV4);
        Assert.IsNull(adapter.GatewayIpV4);
    }

    private static VpnAdapterOptions CreateDualStackAdapterOptions(bool routeIpV6)
    {
        return new VpnAdapterOptions {
            SessionName = null,
            VirtualIpNetworkV4 = IpNetwork.Parse("10.0.0.1/24"),
            VirtualIpNetworkV6 = IpNetwork.Parse("fd00::1/64"),
            IncludeNetworks = routeIpV6 ? [IpNetwork.AllV4, IpNetwork.AllV6] : [IpNetwork.AllV4],
            DnsServers = []
        };
    }

    // a host's own addresses: IPv4, and of IPv6 its link's own alone, which reaches nothing beyond the link
    private static IReadOnlyList<IPAddress> CreateHostAddresses(string? ipV6Address = null)
    {
        IPAddress[] hostAddresses = [IPAddress.Parse("192.168.1.10"), IPAddress.Parse("fe80::10")];
        return ipV6Address != null ? [.. hostAddresses, IPAddress.Parse(ipV6Address)] : hostAddresses;
    }

    [TestMethod]
    public async Task An_IPv6_address_the_interface_refuses_leaves_no_IPv6_gateway()
    {
        // a host with no IPv6 address of its own: it has none to leave beside the tunnel
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) {
            FailAddIpV6 = true, HostAddresses = CreateHostAddresses()
        };

        // the run goes on without IPv6, and shows none of it
        await adapter.Start(CreateDualStackAdapterOptions(routeIpV6: true), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.IsNotNull(adapter.GatewayIpV4);
        Assert.IsNull(adapter.AdapterIpNetworkV6);
        Assert.IsNull(adapter.GatewayIpV6);
    }

    // Without its IPv6 address the interface takes no IPv6, so the run makes none of the IPv6 routes it was asked for.
    // On a host with an IPv6 address of its own the start went on all the same, and the host's IPv6 left beside the
    // tunnel while the run showed up. By the address, whatever its routes: a global one, or a local one, which a
    // network that translates it (NPTv6) takes out to the internet
    [TestMethod]
    [DataRow("2001:db8::10")]
    [DataRow("fd12:3456:789a::10")]
    public async Task An_IPv6_address_the_interface_refuses_fails_the_start_on_a_host_with_IPv6(string hostIpV6Address)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) {
            FailAddIpV6 = true, HostAddresses = CreateHostAddresses(hostIpV6Address)
        };

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            adapter.Start(CreateDualStackAdapterOptions(routeIpV6: true), TestCt));
        Assert.IsInstanceOfType<IOException>(ex.InnerException);
        StringAssert.Contains(ex.Message, "IPv6");
        Assert.IsFalse(adapter.IsStarted);
        Assert.IsFalse(adapter.IsAdded);

        // a run asked for no IPv6 routes, as a server's, has none to take: it goes on without IPv6
        await adapter.Start(CreateDualStackAdapterOptions(routeIpV6: false), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.IsNull(adapter.GatewayIpV6);
    }

    // A run that goes on without IPv6, on a host that had none: the host gets an IPv6 address, as by moving to another
    // network, which the run cannot take. It ends there and tells its owner, as its start had failed on such a host
    [TestMethod]
    public async Task A_run_whose_interface_refused_IPv6_ends_when_the_host_gets_IPv6()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) {
            FailAddIpV6 = true, HostAddresses = CreateHostAddresses()
        };
        await adapter.Start(CreateDualStackAdapterOptions(routeIpV6: true), TestCt);
        Assert.IsTrue(adapter.IsStarted);

        // the system tells of the new address, as it tells of every change of the host's addresses
        adapter.HostAddresses = CreateHostAddresses("2001:db8::10");
        var ex = await WaitForFailed(adapter, () => {
            adapter.HandleNetworkAddressChanged();
            return Task.CompletedTask;
        });
        Assert.IsInstanceOfType<InvalidOperationException>(ex);
        StringAssert.Contains(ex.Message, "IPv6");
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_run_asked_for_no_IPv6_routes_stays_up_when_the_host_gets_IPv6()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) {
            FailAddIpV6 = true, HostAddresses = CreateHostAddresses()
        };
        var failedCount = 0;
        adapter.Failed += (_, _) => failedCount++;
        await adapter.Start(CreateDualStackAdapterOptions(routeIpV6: false), TestCt);

        // as a server's run: it takes none of the host's IPv6 into the tunnel, so none of it is left beside it
        adapter.HostAddresses = CreateHostAddresses("2001:db8::10");
        adapter.HandleNetworkAddressChanged();
        await Task.Delay(500, TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(0, failedCount);
    }

    // The owner's stop lands while its start still waits for what is there to end: the stop ends the start's keeping,
    // its own from its call, which ends the start's wait at once, and the stop ends what is there itself. Made only
    // after that wait, the keeping was out of the stop's reach: the stop canceled the one before it, found nothing to
    // stop and returned, and the start then brought the adapter up after it
    [TestMethod]
    public async Task A_stop_while_a_start_waits_for_what_is_there_ends_the_start()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { CheckInterface = true };
        await adapter.Start(CreateAdapterOptions(), TestCt);

        try {
            // a look for the interface holds the restart lock, which the owner's next start waits for
            adapter.HoldInterfaceCheck = true;
            var checkTask = Task.Run(adapter.HandleNetworkAvailabilityChanged, TestCt);
            await AssertEqualsWait(true, () => adapter.IsInterfaceCheckHeld);

            var startTask = adapter.Start(CreateAdapterOptions(), TestCt);

            // the stop lands in the start's wait: the start ends at once, while the look still holds the lock, and the
            // stop waits for the lock itself
            var stopTask = adapter.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
            Assert.IsFalse(stopTask.IsCompleted);
            Assert.IsTrue(adapter.IsStarted);

            // the look ends: the stop ends the run that is there
            adapter.ReleaseInterfaceCheck();
            await checkTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            await stopTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            Assert.IsFalse(adapter.IsStarted);
            Assert.AreEqual(1, adapter.OpenCount);
        }
        finally {
            // an assertion that failed before the hold was released: the adapter's disposal waits for what the hold keeps
            adapter.ReleaseInterfaceCheck();
        }
    }

    [TestMethod]
    public async Task A_run_without_an_MTU_does_not_read_with_the_last_runs()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(mtu: 1400), TestCt);
        await AssertEqualsWait(1400, () => adapter.ReadBufferSize);

        // the next run sets no MTU, so its interface has the system's: the reader's buffer holds any packet again
        await adapter.Stop();
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(0xFFFF, () => adapter.ReadBufferSize);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize] // holds every thread of the process's pool for a moment
    public async Task Failed_is_not_raised_once_the_owner_has_stopped_the_adapter(bool dispose)
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        var failedCount = 0;
        adapter.Failed += (_, _) => Interlocked.Increment(ref failedCount);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // Failed is raised by a pool task, queued as the adapter stops on its own. The pool is held, so that task
        // still waits when the owner's stop begins: nothing here may await until the pool is released
        var poolRelease = HoldThePool();

        ThreadStart ownersStop = dispose ? adapter.Dispose : () => adapter.Stop().VhWaitSync();
        var stopThread = new Thread(ownersStop);
        try {
            // ten read errors: the reader, on its own thread, stops the adapter and queues Failed. It queues it
            // before it ends, so its end tells that the task waits
            adapter.FailRead = true;
            Assert.IsTrue(SpinWait.SpinUntil(() => !adapter.IsStarted && Volatile.Read(ref adapter.ReadingCount) == 0,
                TimeSpan.FromSeconds(5)));

            // the owner's stop has begun once it waits, as the disposal needs the pool too, or once it has ended, as a
            // stop that finds the adapter stopped awaits nothing
            stopThread.Start();
            Assert.IsTrue(SpinWait.SpinUntil(
                () => stopThread.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin) || !stopThread.IsAlive,
                TimeSpan.FromSeconds(5)));
        }
        finally {
            poolRelease.Set();
        }

        Assert.IsTrue(stopThread.Join(TimeSpan.FromSeconds(10)));
        await WaitForThePoolsQueue();
        Assert.AreEqual(0, failedCount);
    }

    [TestMethod]
    [DoNotParallelize] // holds every thread of the process's pool for a moment
    public async Task Failed_of_a_run_is_not_raised_in_the_owners_next_run()
    {
        // the restart's stop waits for no reader, so it ends at once with the pool held: an await finished at once
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { ReaderWaitTimeout = TimeSpan.Zero };
        var failedCount = 0;
        adapter.Failed += (_, _) => Interlocked.Increment(ref failedCount);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // as above: the first run's Failed waits in the held pool, and nothing here may await until it is released
        var poolRelease = HoldThePool();

        Task restartTask;
        try {
            adapter.FailRead = true;
            Assert.IsTrue(SpinWait.SpinUntil(() => !adapter.IsStarted && Volatile.Read(ref adapter.ReadingCount) == 0,
                TimeSpan.FromSeconds(5)));

            // the owner starts it again, with no stop between; and that run is down for a moment, in a restart
            // of its own, when the first run's task gets its turn
            adapter.FailRead = false;
            var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
            Assert.IsTrue(startTask.IsCompletedSuccessfully);
            restartTask = adapter.Restart(TestCt);
            Assert.IsFalse(restartTask.IsCompleted);
            Assert.IsFalse(adapter.IsStarted);
        }
        finally {
            poolRelease.Set();
        }

        // the owner of the run that is restarting never hears of the failure it answered with a new start
        await WaitForThePoolsQueue();
        Assert.AreEqual(0, failedCount);
        await restartTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(0, failedCount);
    }

    // Holds every thread of the process's pool until the gate opens, which the test's finally does. Each work item
    // waits with no token, as a cancel would throw in a raw pool callback and end the test host; and the gate is never
    // disposed, as a work item still queued when a test fails waits on it
    private static ManualResetEventSlim HoldThePool()
    {
        var release = new ManualResetEventSlim(false);
        for (var i = 0; i < 2048; i++)
            ThreadPool.UnsafeQueueUserWorkItem(gate => gate.Wait(), release, preferLocal: false);

        return release;
    }

    // what waited in the held pool has run: its queue is empty, and what it ran last has had its moment
    private async Task WaitForThePoolsQueue()
    {
        await AssertEqualsWait(0L, () => ThreadPool.PendingWorkItemCount);
        await Task.Delay(300, TestCt);
    }

    [TestMethod]
    public async Task Write_errors_during_a_start_do_not_end_it()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false) { HoldBeforeAdd = true, FailWrite = true };
        var failedCount = 0;
        adapter.Failed += (_, _) => Interlocked.Increment(ref failedCount);
        var startTask = adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(true, () => adapter.IsStartHeld);

        // more write errors in a row than stop a run, each in a batch of its own. There is no run yet: the start
        // has no device to write to, and its sender's errors are not a run's
        for (var i = 1; i <= 12; i++) {
            adapter.SendPacketQueued(BuildPacket());
            await AssertEqualsWait((long)i, () => adapter.PacketStat.DroppedPackets);
        }

        adapter.FailWrite = false;
        adapter.ReleaseStart();
        await startTask.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsTrue(adapter.IsStarted);
        Assert.AreEqual(0, failedCount);
    }

    [TestMethod]
    public async Task A_null_adapters_reader_ends_with_its_run()
    {
        using var adapter = new ReaderCountingNullVpnAdapter();
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(1, () => adapter.WaitCount);
        Assert.AreEqual(1, adapter.ReaderCount);

        // the reader waits for a packet that never comes: the stop releases it, where it stayed until disposal
        await adapter.Stop();
        await AssertEqualsWait(0, () => adapter.ReaderCount);

        // the next run's reader waits again, rather than spinning on a wait already released
        await adapter.Start(CreateAdapterOptions(), TestCt);
        await AssertEqualsWait(2, () => adapter.WaitCount);
        await Task.Delay(200, TestCt);
        Assert.AreEqual(2, adapter.WaitCount);
        Assert.AreEqual(1, adapter.ReaderCount);
    }

    [TestMethod]
    public async Task An_adapter_disposes_a_written_packet_whatever_its_settings_say()
    {
        using var adapter = new CopyingVpnAdapter();
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // nothing takes a packet on from an adapter: its transport disposes it
        var packet = BuildPacket();
        adapter.SendPacketQueued(packet);
        await AssertEqualsWait(1L, () => adapter.PacketStat.SentPackets);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = packet.Buffer);
    }

    [TestMethod]
    public async Task Stop_waits_for_the_sender()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // a packet whose write is held: the stop waits for its batch, and ends once the batch has
        adapter.HoldSender = true;
        adapter.SendPacketQueued(BuildPacket());
        await AssertEqualsWait(true, () => adapter.IsSenderHeld);
        var stopTask = Task.Run(adapter.Stop, TestCt);
        await Task.Delay(500, TestCt);
        Assert.IsFalse(stopTask.IsCompleted);
        adapter.ReleaseSender();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        Assert.IsTrue(adapter.SenderEndedAtClose);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Sender_stop_does_not_wait_for_itself()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the write errors stop the adapter on the sender's thread: at once, not after the wait's 5 s.
        // One packet per batch: each is sent before the next is queued
        adapter.FailWrite = true;
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 30 && adapter.IsStarted; i++) {
            adapter.SendPacketQueued(BuildPacket());
            var spinWait = new SpinWait();
            while (adapter.QueueLength > 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(3)) // a stalled sender fails, not hangs
                spinWait.SpinOnce(sleep1Threshold: -1);
        }
        await AssertEqualsWait(false, () => adapter.IsStarted, timeout: 3000);
        Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(3));
        Assert.IsTrue(adapter.SenderEndedAtClose);
    }

    [TestMethod]
    public async Task Write_errors_stop_the_adapter_though_the_reader_polls_between_them()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // a write that keeps failing, slower than the reader's 20 ms polls: the reader's quiet polls
        // between the failures are no success of the sender's
        var ex = await WaitForFailed(adapter, async () => {
            adapter.FailWrite = true;
            for (var i = 0; i < 15 && adapter.IsStarted; i++) {
                adapter.SendPacketQueued(BuildPacket());
                await Task.Delay(60, TestCt);
            }
        });
        Assert.IsInstanceOfType<IOException>(ex);
        Assert.IsFalse(adapter.IsStarted);
    }

    [TestMethod]
    public async Task A_packet_whose_write_fails_is_its_own_drop()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // the sender is held in one packet's write, so the three queued behind it go out as one batch
        adapter.HoldSender = true;
        adapter.SendPacketQueued(BuildPacket());
        await AssertEqualsWait(true, () => adapter.IsSenderHeld);
        var failingPacket = BuildPacket();
        adapter.FailingPacket = failingPacket;
        adapter.SendPacketQueued(BuildPacket());
        adapter.SendPacketQueued(failingPacket);
        adapter.SendPacketQueued(BuildPacket());
        adapter.ReleaseSender();

        // The second of the three is the batch's one drop. Its failure used to end the batch: the first, though
        // written, counted as dropped with it, and the third was never tried
        await AssertEqualsWait(3L, () => adapter.PacketStat.SentPackets);
        Assert.AreEqual(1L, adapter.PacketStat.DroppedPackets);
        Assert.AreEqual(4, adapter.WriteCount);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Ten_failed_writes_in_one_batch_stop_the_adapter()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // twelve packets wait behind a held write, and go out as one batch whose writes all fail
        adapter.HoldSender = true;
        adapter.SendPacketQueued(BuildPacket());
        await AssertEqualsWait(true, () => adapter.IsSenderHeld);
        for (var i = 0; i < 12; i++)
            adapter.SendPacketQueued(BuildPacket());

        adapter.FailWrite = true;
        adapter.ReleaseSender();

        // the tenth failure stops the adapter, and the two packets behind it go with the run, unwritten
        await AssertEqualsWait(false, () => adapter.IsStarted);
        await AssertEqualsWait(12L, () => adapter.PacketStat.DroppedPackets);
        Assert.AreEqual(1L, adapter.PacketStat.SentPackets);
        Assert.AreEqual(11, adapter.WriteCount);
    }

    [TestMethod]
    public async Task A_batch_cut_by_a_stop_does_not_go_on_into_the_next_run()
    {
        using var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        adapter.SenderWaitTimeout = TimeSpan.FromMilliseconds(100);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // three packets wait behind a held write, and go out as one batch, which holds in its first packet
        adapter.HoldSender = true;
        adapter.SendPacketQueued(BuildPacket());
        await AssertEqualsWait(true, () => adapter.IsSenderHeld);
        var heldPacket = BuildPacket();
        adapter.HeldPacket = heldPacket;
        adapter.SendPacketQueued(heldPacket);
        adapter.SendPacketQueued(BuildPacket());
        adapter.SendPacketQueued(BuildPacket());
        adapter.ReleaseSender();
        await AssertEqualsWait(true, () => adapter.IsPacketHeld);

        // a stop that does not wait the batch out, as the sender's own on its errors, and the next run is up
        // before the batch goes on
        await adapter.Stop();
        Assert.IsFalse(adapter.SenderEndedAtClose);
        await adapter.Start(CreateAdapterOptions(), TestCt);

        // The batch's other two packets were sent to the run that is over, and go with it: written on, they
        // reached the new run's interface
        adapter.ReleaseHeldPacket();
        await AssertEqualsWait(2L, () => adapter.PacketStat.DroppedPackets);
        Assert.AreEqual(2, adapter.WriteCount);
        Assert.IsTrue(adapter.IsStarted);
    }

    [TestMethod]
    public async Task Client_ends_its_session_when_its_adapter_fails()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        var adapter = new TestFaultyVpnAdapter(autoRestart: false);
        await using var client = await TestHelper.CreateClient(token, vpnAdapter: adapter);
        await client.WaitForState(ClientState.Connected, TestCt);

        // the adapter's restart fails, and the session ends with the error instead of staying connected
        adapter.FailStart = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => adapter.Restart(TestCt));
        await client.WaitForState(ClientState.Disposed, TestCt);
        var ex = client.LastException;
        Assert.IsInstanceOfType<VpnAdapterFailedException>(ex);
        Assert.IsInstanceOfType<IOException>(ex.InnerException);
        StringAssert.Contains(ex.Message, "adapter");
    }

    [TestMethod]
    public void A_rotated_temporary_IPv6_address_is_no_network_change()
    {
        IPAddress[] addresses = [
            IPAddress.Parse("192.168.1.10"), IPAddress.Parse("2001:db8:1:2:aaaa::1"), IPAddress.Parse("fe80::1%5")
        ];

        // the OS adds a temporary address within the prefix, and later drops the old one
        Assert.IsTrue(TunVpnAdapter.IsSameNetworks(addresses, [.. addresses, IPAddress.Parse("2001:db8:1:2:bbbb::2")]));
        Assert.IsTrue(TunVpnAdapter.IsSameNetworks(addresses, [
            IPAddress.Parse("192.168.1.10"), IPAddress.Parse("2001:db8:1:2:bbbb::2"), IPAddress.Parse("fe80::1%5")
        ]));

        // a new IPv4 address, or a new IPv6 prefix, is a new network
        Assert.IsFalse(TunVpnAdapter.IsSameNetworks(addresses, [
            IPAddress.Parse("192.168.1.11"), IPAddress.Parse("2001:db8:1:2:aaaa::1"), IPAddress.Parse("fe80::1%5")
        ]));
        Assert.IsFalse(TunVpnAdapter.IsSameNetworks(addresses, [
            IPAddress.Parse("192.168.1.10"), IPAddress.Parse("2001:db8:1:3:aaaa::1"), IPAddress.Parse("fe80::1%5")
        ]));
    }

    [TestMethod]
    public async Task An_adapter_that_was_never_disposed_is_collected()
    {
        // nothing of the process's own may hold an adapter its owner dropped: held, its finalizer never runs, and
        // its handlers answer every change of the host's network for the process's life. The pool holds it until
        // its send loop has begun to wait for packets, so the collection is tried for a while
        var adapter = CreateDroppedAdapter();
        await AssertEqualsWait(false, () => {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return IsAlive(adapter);
        }, timeout: 10000);
    }

    // not inlined, as the one below: a reference left in the caller's frame would hold the adapter
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsAlive(WeakReference<NullVpnAdapter> adapter)
    {
        return adapter.TryGetTarget(out _);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<NullVpnAdapter> CreateDroppedAdapter()
    {
        return new WeakReference<NullVpnAdapter>(new NullVpnAdapter(blocking: false));
    }

    // as a platform adapter: its write copies the packet's bytes out and disposes nothing
    private sealed class CopyingVpnAdapter() : NullVpnAdapter(new VpnAdapterSettings {
        AdapterName = "CopyingAdapter",
        Blocking = false
    })
    {
        protected override bool WritePacket(IpPacket ipPacket)
        {
            return true;
        }
    }

    // a null adapter whose readers and their waits are counted
    private sealed class ReaderCountingNullVpnAdapter() : NullVpnAdapter(blocking: false)
    {
        public int ReaderCount;
        public int WaitCount;

        protected override void StartReadingPackets()
        {
            Interlocked.Increment(ref ReaderCount);
            try {
                base.StartReadingPackets();
            }
            finally {
                Interlocked.Decrement(ref ReaderCount);
            }
        }

        protected override void WaitForTunRead()
        {
            Interlocked.Increment(ref WaitCount);
            base.WaitForTunRead();
        }
    }
}
