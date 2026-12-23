using System.Reflection;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Connections;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// The app's connects, a newer one taking over from an older one: only the latest clears the connecting state, writes
// the app's error and sorts its failure, and each keeps its own cancel, time and reconfigure mark.
[TestClass]
public class ConnectAttemptsTest : TestAppBase
{
    // A connect was numbered outside the lock an older one was let in under: the older one passed its check, the newer
    // one found the app idle, so it left the older one running, and both were let in. The newer one is numbered either
    // before the older one's let-in, which then refuses it, or after it, and finds the older one connecting
    [TestMethod]
    public async Task A_connect_that_begins_as_an_older_one_is_let_in_finds_it_connecting()
    {
        var attempts = CreateAttempts();
        var older = attempts.Begin();

        // the attempts' own lock, held here as the older one's let-in holds it from its check to the connecting state;
        // Lock is reentrant, so the let-in runs inside this hold
        var attemptsLock = typeof(ConnectAttempts)
            .GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance)?
            .GetValue(attempts) as Lock ?? throw new InvalidOperationException("The attempts' lock was not found.");

        // the newer connect begins, and looks whether the app is connecting, as its idle check does
        ConnectAttempts.Attempt? newer = null;
        var isOlderSeenConnecting = false;
        var newerThread = new Thread(() => {
            newer = attempts.Begin();
            isOlderSeenConnecting = attempts.IsConnecting;
        });

        lock (attemptsLock) {
            newerThread.Start();
            WaitParkedOrDone(newerThread);
            Assert.AreEqual(older.Number, attempts.ConnectCount, "A newer connect was numbered during the let-in.");
            older.Activate();
        }

        Assert.IsTrue(newerThread.Join(TimeSpan.FromSeconds(10)), "The newer connect did not begin.");
        Assert.IsTrue(isOlderSeenConnecting, "The newer connect found the app idle, and left the older one running.");

        // so the newer one disconnects the older one, and is let in after it
        await attempts.CancelActive();
        Assert.IsTrue(older.IsCanceled);
        var newerAttempt = newer ?? throw new InvalidOperationException("The newer connect has no attempt.");
        newerAttempt.Activate();
        Assert.IsFalse(older.End());
        Assert.IsTrue(newerAttempt.End());
    }

    // A person's disconnect found nothing to cancel of a connect that still waited to be let in, which connected after it
    [TestMethod]
    public void A_persons_disconnect_refuses_the_connects_begun_before_it_alone()
    {
        var attempts = CreateAttempts();
        var waiting = attempts.Begin();
        attempts.RefuseWaiting();
        Assert.ThrowsExactly<UserCanceledException>(waiting.Activate);
        Assert.IsFalse(attempts.IsConnecting);
        Assert.IsTrue(waiting.End());

        // one begun after it is let in
        var next = attempts.Begin();
        next.Activate();
        Assert.IsTrue(attempts.IsConnecting);
        Assert.IsTrue(next.End());
    }

    // An older connect's write after its failure, its error say, could come after a newer connect had begun, and take
    // that one's state. A connect writes only while it is the latest, checked with the write
    [TestMethod]
    public void An_older_connect_writes_nothing_once_a_newer_one_has_begun()
    {
        var storageProvider = new HookStorageProvider();
        var persistState = CreatePersistState(storageProvider);
        var attempts = new ConnectAttempts(persistState);
        var older = attempts.Begin();
        older.Activate();

        // a newer connect that begins during the latest one's write waits for it
        ConnectAttempts.Attempt? newer = null;
        var newerThread = new Thread(() => newer = attempts.Begin());
        storageProvider.OnWrite = () => {
            newerThread.Start();
            WaitParkedOrDone(newerThread);
            Assert.AreEqual(older.Number, attempts.ConnectCount, "A connect was numbered during an older one's write.");
        };

        older.RecordFailure(new TimeoutException("The older connect failed."));
        Assert.AreEqual("The older connect failed.", persistState.LastError?.Message,
            "The latest connect's failure was not written.");

        Assert.IsTrue(newerThread.Join(TimeSpan.FromSeconds(10)), "The newer connect did not begin.");

        // the older one, no longer the latest, writes nothing: neither a failure nor a clear
        older.RecordFailure(new TimeoutException("The older connect failed again."));
        older.ClearLastError(serviceError: null);
        Assert.AreEqual("The older connect failed.", persistState.LastError?.Message,
            "An older connect wrote after a newer one began.");

        var newerAttempt = newer ?? throw new InvalidOperationException("The newer connect has no attempt.");
        Assert.IsFalse(older.End());
        Assert.IsTrue(newerAttempt.End());
    }

    // A connect let in just before a newer one began cleared the app's error at its opening, after the newer one had
    // failed: that failure was gone. The opening clears it only while the connect is the latest
    [TestMethod]
    public void An_older_connect_that_opens_late_leaves_a_newer_ones_failure()
    {
        var persistState = CreatePersistState();
        var attempts = new ConnectAttempts(persistState);
        var older = attempts.Begin();
        older.Activate();

        // the older one waits after its let-in, and a newer one begins, opens and fails
        var newer = attempts.Begin();
        newer.Activate();
        newer.ClearLastError(serviceError: null);
        newer.RecordFailure(new TimeoutException("The newer connect failed."));

        // the older one opens now
        older.ClearLastError(serviceError: null);
        Assert.AreEqual("The newer connect failed.", persistState.LastError?.Message,
            "The older connect's opening cleared the newer one's failure.");

        Assert.IsFalse(older.End());
        Assert.IsTrue(newer.End());
    }

    // A connect that came up just as a newer one took over marked the newer one's record: a trial that then failed read
    // as one that had connected, and its error offered no diagnosis
    [TestMethod]
    public void An_older_connect_that_comes_up_late_leaves_a_newer_ones_record()
    {
        var persistState = CreatePersistState();
        var attempts = new ConnectAttempts(persistState);
        var olderRequest = CreateRequest(ConnectPlanId.Normal);
        var older = attempts.Begin();
        older.Activate();
        older.RecordRequest(olderRequest, isDiagnose: true);
        Assert.AreEqual(new LastConnect { Request = olderRequest }, persistState.LastConnect);
        Assert.IsTrue(persistState.HasDiagnoseRequested);

        var newerRequest = CreateRequest(ConnectPlanId.PremiumByTrial);
        var newer = attempts.Begin();
        newer.Activate();
        newer.RecordRequest(newerRequest, isDiagnose: false);
        var requestTime = persistState.ConnectRequestTime;

        // it goes no further than its own opening either, as the log and the server's choice come next
        older.MarkConnected();
        Assert.ThrowsExactly<UserCanceledException>(() => older.RecordRequest(olderRequest, isDiagnose: true));
        Assert.AreEqual(new LastConnect { Request = newerRequest }, persistState.LastConnect);
        Assert.IsFalse(persistState.HasDiagnoseRequested);
        Assert.AreEqual(requestTime, persistState.ConnectRequestTime);

        // the latest one's own
        newer.MarkConnected();
        Assert.AreEqual(new LastConnect { Request = newerRequest, HasConnected = true }, persistState.LastConnect);
        Assert.IsFalse(older.End());
        Assert.IsTrue(newer.End());
    }

    // An older connect, one its caller tries again, failed while it was the latest, and cleared the app's error once
    // its disconnect was over: a newer connect that began meanwhile had failed by then, and its error was gone
    [TestMethod]
    public async Task An_older_connect_that_fails_as_a_newer_one_begins_leaves_the_newer_ones_error_alone()
    {
        // the service the test plays, which takes its stop slowly
        var statusFilePath = string.Empty;
        var disconnectAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType == nameof(ApiDisconnectRequest)) {
                disconnectAsked.TrySetResult();
                await disconnectGate.Task;
            }

            return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);
        });

        using var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        await using var app = TestAppHelper.CreateClientApp(device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());

        // the older connect reaches its service, which is connecting, and its caller gives up: it disconnects
        using var olderCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var olderConnect = app.Connect(AppUiContext.Context,
            new ConnectOptions { VpnProfileId = vpnProfile.VpnProfileId, IsRetried = true }, olderCts.Token);

        await AssertEqualsWait(1, () => device.StartVpnServiceCount, "the older connect's ask for the service",
            timeout: 30_000);

        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connecting, cancellationToken: TestCt);
        await olderCts.CancelAsync();
        await disconnectAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // a newer connect begins meanwhile, waits for that disconnect, and fails, as its caller gives up too
        using var newerCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var newerConnect = app.Connect(AppUiContext.Context,
            new ConnectOptions { VpnProfileId = vpnProfile.VpnProfileId }, newerCts.Token);

        await newerCts.CancelAsync();
        await AssertEqualsWait(true, () => app.State.LastError != null, "the newer connect's error");

        // the older connect's disconnect ends after the newer connect's failure
        disconnectGate.TrySetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => olderConnect);
        var newerError = await Assert.ThrowsAsync<OperationCanceledException>(() => newerConnect);
        Assert.AreEqual(newerError.Message, app.State.LastError?.Message,
            "The older connect cleared the newer one's error.");
    }

    [TestMethod]
    public void An_older_connect_that_fails_after_a_newer_one_began_leaves_the_state_to_it()
    {
        var attempts = CreateAttempts();
        var older = attempts.Begin();
        older.Activate();
        var newer = attempts.Begin();

        Assert.IsFalse(older.End(), "Only the latest connect sorts its failure.");
        Assert.IsTrue(attempts.IsConnecting, "The newer connect owns the state.");

        newer.Activate();
        Assert.IsTrue(newer.End());
        Assert.IsFalse(attempts.IsConnecting);
    }

    [TestMethod]
    public void A_connect_a_newer_one_passed_while_it_waited_is_not_let_in()
    {
        var attempts = CreateAttempts();
        var older = attempts.Begin();
        var newer = attempts.Begin();

        Assert.ThrowsExactly<UserCanceledException>(older.Activate);
        Assert.IsFalse(attempts.IsConnecting);
        Assert.IsFalse(older.End());

        newer.Activate();
        Assert.IsTrue(attempts.IsConnecting);
        Assert.IsTrue(newer.End());
    }

    [TestMethod]
    public void A_connect_waiting_for_a_disconnect_counts_as_begun_while_the_app_looks_idle()
    {
        var attempts = CreateAttempts();
        var connectCount = attempts.ConnectCount;
        var attempt = attempts.Begin();

        // begun, not let in yet: no connecting state, though an idle install still sees it
        Assert.IsFalse(attempts.IsConnecting);
        Assert.IsTrue(attempts.IsBegunSince(connectCount));

        Assert.IsTrue(attempt.End());
        Assert.IsFalse(attempt.End(), "A second end does nothing.");
        Assert.IsFalse(attempts.IsBegunSince(attempts.ConnectCount));

        // counted once: the next connect still runs
        var next = attempts.Begin();
        Assert.IsTrue(attempts.IsBegunSince(attempts.ConnectCount));
        next.End();
    }

    [TestMethod]
    public async Task A_disconnect_cancels_the_connect_let_in_last_and_an_ad_extends_its_time()
    {
        var attempts = CreateAttempts();
        var attempt = attempts.Begin();
        attempt.Activate();
        var timeoutToken = attempt.StartTimeout(TimeSpan.FromMilliseconds(300));

        // an ad the session waits for: the connect's time grows
        attempts.ExtendActiveTimeout(TimeSpan.FromMinutes(15));
        await Task.Delay(TimeSpan.FromMilliseconds(600), TestCt);
        Assert.IsFalse(timeoutToken.IsCancellationRequested);

        // a disconnect: canceled, not timed out
        await attempts.CancelActive();
        Assert.IsTrue(attempt.CancellationToken.IsCancellationRequested);
        Assert.IsTrue(attempt.IsCanceled);
        Assert.IsFalse(attempt.IsTimedOut);
        attempt.End();

        // once it has ended, a disconnect and an ad find no connect
        await attempts.CancelActive();
        attempts.ExtendActiveTimeout(TimeSpan.FromMinutes(15));
    }

    [TestMethod]
    public async Task A_connect_times_out_by_its_own_time_and_not_another_ones()
    {
        var attempts = CreateAttempts();
        var older = attempts.Begin();
        older.Activate();
        older.StartTimeout(TimeSpan.FromMilliseconds(50));
        var newer = attempts.Begin();
        newer.StartTimeout(TimeSpan.FromMinutes(15));

        await AssertEqualsWait(true, () => older.IsTimedOut, "the older connect's time");
        Assert.IsFalse(older.IsCanceled);
        Assert.IsFalse(newer.IsTimedOut);
        older.End();
        newer.End();
    }

    [TestMethod]
    public void An_older_connect_that_reads_the_settings_late_leaves_a_newer_ones_reconfigure_to_it()
    {
        var attempts = CreateAttempts();
        var older = attempts.Begin();
        var newer = attempts.Begin();
        newer.MarkSettingsRead();
        attempts.MarkReconfigure();
        older.MarkSettingsRead();

        Assert.IsTrue(newer.IsReconfiguredSinceSettingsRead);
        Assert.IsFalse(older.IsReconfiguredSinceSettingsRead);
        older.End();
        newer.End();
    }

    // a thread parked at a lock, or done where it took none
    private static void WaitParkedOrDone(Thread thread)
    {
        Assert.IsTrue(SpinWait.SpinUntil(
                () => (thread.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0,
                TimeSpan.FromSeconds(10)),
            "The thread neither waited nor ended.");
    }

    private static ConnectRequest CreateRequest(ConnectPlanId planId)
    {
        return new ConnectRequest { VpnProfileId = Guid.CreateVersion7(), ServerLocation = null, PlanId = planId };
    }

    private ConnectAttempts CreateAttempts()
    {
        return new ConnectAttempts(CreatePersistState());
    }

    // the app's persisted state, in a folder of the test's own
    private AppPersistState CreatePersistState(IStorageProvider? storageProvider = null)
    {
        var folderPath = Path.Combine(TestAppHelper.WorkingPath, "AppPersistState_" + Guid.CreateVersion7());
        return AppPersistState.Load(new Storage(storageProvider ?? new FileSystemStorageProvider(), folderPath));
    }

    // files on disk; its hook runs at its first write, inside it
    private sealed class HookStorageProvider : IStorageProvider
    {
        private readonly FileSystemStorageProvider _fileSystem = new();

        public Action? OnWrite { get; set; }

        public string? Read(string filePath) => _fileSystem.Read(filePath);

        public void Write(string filePath, string content)
        {
            var onWrite = OnWrite;
            OnWrite = null;
            onWrite?.Invoke();
            _fileSystem.Write(filePath, content);
        }

        public void Delete(string filePath) => _fileSystem.Delete(filePath);

        public string GetSignature(string filePath) => _fileSystem.GetSignature(filePath);
    }
}
