using System.Threading.Channels;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Core.Client.VpnServices.Manager;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Test.Device;

namespace VpnHood.Test.Tests;

// The manager's one channel to the VPN service: a request at a time, the guard of a state with an error, and how a
// caller's cancel, a stop's end and a transport's failure read
[TestClass]
public class VpnServiceRequestChannelTest : TestBase
{
    // a runner that never runs its jobs: no background refresh of a manager comes in the middle of a test
    private static readonly JobRunner IdleJobRunner = new(Timeout.InfiniteTimeSpan);

    private static readonly AdResult ShownAd = new() { AdData = null, IsClicked = false, NetworkName = "Test" };

    // One request goes to the service at a time, and an answer's time starts at its own send: a status request that
    // waited its turn behind a slow request past its own time is no request the service left unanswered
    [TestMethod]
    public async Task A_request_queued_behind_a_slow_one_has_its_whole_answer_time()
    {
        var statusFilePath = string.Empty;
        var slowAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType == nameof(ApiSetWaitForAdRequest)) {
                slowAsked.TrySetResult();
                await slowGate.Task;
            }

            return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StatusAnswerTimeout = TimeSpan.FromSeconds(1)
        };

        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);

        // the slow request holds the channel past the status request's time, which waits its turn
        var slowRequest = manager.SetWaitForAd(localSessionId: null, TestCt);
        await slowAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var refresh = manager.RefreshState(TestCt);
        await Task.Delay(TimeSpan.FromSeconds(2), TestCt);
        Assert.HasCount(1, messageClient.RequestTypes, "A request went beside the one under way.");

        slowGate.TrySetResult();
        await slowRequest.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await refresh.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(1, messageClient.Count(nameof(ApiGetConnectionInfoRequest)),
            "The status request was taken for unanswered, and asked once more.");

        Assert.AreEqual(ClientState.Connected, manager.ConnectionInfo.ClientState,
            "The status request was taken for the service gone.");
    }

    // A state with an error takes no request but a disconnect, which the request reads at its turn: one that waited
    // behind a slow request as the session took its error is refused unsent
    [TestMethod]
    public async Task A_request_queued_as_the_state_takes_an_error_is_refused_unsent()
    {
        var statusFilePath = string.Empty;
        var slowAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType == nameof(ApiSetWaitForAdRequest)) {
                slowAsked.TrySetResult();
                await slowGate.Task;
            }

            return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);
        await manager.RefreshState(TestCt);

        var slowRequest = manager.SetWaitForAd(localSessionId: null, TestCt);
        await slowAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var queuedRequest = manager.SetAdOk(localSessionId: null, ShownAd, isRewarded: false, TestCt);

        // the session ends with an error meanwhile, which a look reads
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Disconnecting,
            new TimeoutException("the network's").ToApiError(), TestCt);

        await manager.RefreshState(TestCt);

        slowGate.TrySetResult();
        await slowRequest.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await Assert.ThrowsAsync<VpnServiceNotReadyException>(() => queuedRequest);
        Assert.AreEqual(0, messageClient.Count(nameof(ApiSetAdOkRequest)), "The request went with an error in the state.");
    }

    // A stop's disconnect goes through a state with an error, as a service still up must get it: one that waited behind
    // a request its stop could not end, as the session took its error, goes at its turn
    [TestMethod]
    public async Task A_disconnect_queued_as_the_state_takes_an_error_still_goes()
    {
        var statusFilePath = string.Empty;
        var slowAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType != nameof(ApiSetWaitForAdRequest))
                return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);

            // a transport that heeds no end of its request: the stop that ends it leaves it holding the channel
            await using var registration = cancellationToken.Register(() => slowEnded.TrySetResult());
            slowAsked.TrySetResult();
            await slowGate.Task;
            return await TestVpnServiceWords.Play(statusFilePath, requestType, CancellationToken.None);
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);
        await manager.RefreshState(TestCt);

        var slowRequest = manager.SetWaitForAd(localSessionId: null, TestCt);
        await slowAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the stop ends the requests under way, and its disconnect waits its turn behind the slow one
        var stop = manager.TryStop();
        await slowEnded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the session ends with an error meanwhile, which a look reads
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Disconnecting,
            new TimeoutException("the network's").ToApiError(), TestCt);

        await manager.RefreshState(TestCt);

        slowGate.TrySetResult();
        Assert.IsTrue(await stop.WaitAsync(TimeSpan.FromSeconds(10), TestCt),
            "The stop did not see the end of the service it told.");

        Assert.AreEqual(1, messageClient.Count(nameof(ApiDisconnectRequest)),
            "The disconnect was kept from a service whose state has an error.");

        await slowRequest.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    // A request its caller ended as its transport failed, as with a connection the end cut, read as the service gone: a
    // status request's end showed the running service as gone. It reads as ended, the transport's failure inside
    [TestMethod]
    public async Task A_request_ended_as_its_transport_fails_reads_as_ended()
    {
        var statusFilePath = string.Empty;
        var requestsWaiting = Channel.CreateUnbounded<string>();
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            await requestsWaiting.Writer.WriteAsync(requestType, CancellationToken.None);
            try {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException ex) {
                throw new VpnServiceUnreachableException("VpnService connection failed before its answer.",
                    new IOException("The connection was cut.", ex));
            }

            return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);

        // an app's request
        using var requestCts = new CancellationTokenSource();
        var request = manager.SetWaitForAd(localSessionId: null, requestCts.Token);
        await requestsWaiting.Reader.ReadAsync(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await requestCts.CancelAsync();
        var ex = await Assert.ThrowsAsync<OperationCanceledException>(() => request);
        Assert.IsInstanceOfType<VpnServiceUnreachableException>(ex.InnerException, "The transport's failure was lost.");

        // a status request, which leaves the running service as it is
        using var refreshCts = new CancellationTokenSource();
        var refresh = manager.RefreshState(refreshCts.Token);
        await requestsWaiting.Reader.ReadAsync(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await refreshCts.CancelAsync();
        await refresh.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(1, messageClient.Count(nameof(ApiGetConnectionInfoRequest)),
            "The ended status request was asked once more.");

        Assert.AreEqual(ClientState.Connected, manager.ConnectionInfo.ClientState,
            "The ended status request was taken for the service gone.");
    }

    // A status request's two tries are both requests a stop ends: the one more try after the first failed, as its
    // connection was cut, waited its turn behind another request as a stop came, and would read the service's state
    // beside the stop's disconnect. The stop ends it too
    [TestMethod]
    public async Task A_stop_between_a_status_requests_two_tries_ends_the_second()
    {
        var statusFilePath = string.Empty;
        var statusWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            switch (requestType) {
                case nameof(ApiGetConnectionInfoRequest):
                    // the connection is cut after the service took the request
                    statusWaiting.TrySetResult();
                    await statusGate.Task;
                    throw new VpnServiceUnreachableException("VpnService connection failed before its answer.",
                        new IOException("The connection failed after the request was taken."));

                case nameof(ApiSetWaitForAdRequest):
                    otherTaken.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    break;
            }

            return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);

        var refresh = manager.RefreshState(TestCt);
        await statusWaiting.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var otherRequest = manager.SetWaitForAd(localSessionId: null, TestCt);

        // the first try fails, the other request takes the channel, and the second try waits its turn behind it
        statusGate.TrySetResult();
        await otherTaken.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var stop = manager.TryStop();

        await Assert.ThrowsAsync<OperationCanceledException>(() => otherRequest);
        Assert.IsTrue(await stop.WaitAsync(TimeSpan.FromSeconds(10), TestCt),
            "The stop did not see the end of the service it told.");

        await refresh.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(1, messageClient.Count(nameof(ApiGetConnectionInfoRequest)),
            "The second try went beside the stop.");
    }

    // An answer that carries its request's error still brings the service's word, as the session's end at an ad's
    // failure on its last route: the app reads it as the error reaches it
    [TestMethod]
    public async Task An_answer_with_an_error_brings_its_word_before_the_error()
    {
        var statusFilePath = string.Empty;
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) =>
            requestType == nameof(ApiAdFailedRequest)
                ? TestVpnServiceWords.Answer(TestVpnServiceWords.Create(ClientState.Disconnecting),
                    new InvalidOperationException("The ad failed on the session's last route.").ToApiError())
                : await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken));

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.WaitingForAd, cancellationToken: TestCt);
        await manager.RefreshState(TestCt);
        Assert.AreEqual(ClientState.WaitingForAd, manager.ConnectionInfo.ClientState);

        await Assert.ThrowsAsync<Exception>(() =>
            manager.SetAdFailed(localSessionId: null, new Exception("No ad to show."), tryNextRoute: true, TestCt));

        Assert.AreEqual(ClientState.Disconnecting, manager.ConnectionInfo.ClientState,
            "The answer's word was lost with its error.");
    }
}
