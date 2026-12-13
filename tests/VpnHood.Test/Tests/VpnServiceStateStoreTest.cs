using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Core.Client.VpnServices.Manager;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Test.Device;

namespace VpnHood.Test.Tests;

// What the app sees of the VPN service's state, and when it hears of a change
[TestClass]
public class VpnServiceStateStoreTest : TestBase
{
    // a runner that never runs its jobs: no background refresh of a manager comes in the middle of a test
    private static readonly JobRunner IdleJobRunner = new(Timeout.InfiniteTimeSpan);

    private static readonly AdResult ShownAd = new() { AdData = null, IsClicked = false, NetworkName = "Test" };

    // A state an answer brought reached the app only at its next look, which a manager with no background refresh, as
    // the quick-settings tile's, may not make for long. The app hears of it with the answer
    [TestMethod]
    public async Task A_state_an_answer_brings_is_told_at_once()
    {
        var statusFilePath = string.Empty;
        var messageClient = new ScriptedMessageClient((requestType, cancellationToken) =>
            TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken));

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.WaitingForAd, cancellationToken: TestCt);

        // the app's first look, which it hears of
        var firstTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += (_, _) => firstTold.TrySetResult();
        await manager.RefreshState(TestCt);
        await firstTold.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        var connectedTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += (_, _) => {
            if (manager.ConnectionInfo.ClientState == ClientState.Connected)
                connectedTold.TrySetResult();
        };

        // the session takes the app's ad, and the answer tells it connected
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);
        await manager.SetAdOk(localSessionId: null, ShownAd, isRewarded: false, TestCt);
        await connectedTold.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
    }

    // A session the service made in another's place, waiting for its ad in the same state, on the same route and with
    // the same server ID, was no change: the app never heard of it, and never asked for its ad. A waiting session's
    // identity counts
    [TestMethod]
    public async Task A_session_made_in_anothers_place_waiting_on_the_same_route_is_told()
    {
        var statusFilePath = string.Empty;
        var messageClient = new ScriptedMessageClient((requestType, cancellationToken) =>
            TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken));

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);
        var toldCount = 0;
        manager.StateChanged += (_, _) => Interlocked.Increment(ref toldCount);

        // the first session waits for its ad, which the app hears of
        await TestVpnServiceWords.Write(statusFilePath, CreateWaitingWord("first"), TestCt);
        await manager.RefreshState(TestCt);
        await AssertEqualsWait(1, () => Volatile.Read(ref toldCount));

        // the service makes it again, the same in all but its own ID
        await TestVpnServiceWords.Write(statusFilePath, CreateWaitingWord("second"), TestCt);
        await manager.RefreshState(TestCt);
        await AssertEqualsWait(2, () => Volatile.Read(ref toldCount), "The session made again was not told.");
    }

    // a session waiting for its ad, on no route its status tells, by the server's session 1 and its own ID
    private static ConnectionInfo CreateWaitingWord(string localSessionId)
    {
        return new ConnectionInfo {
            ClientState = ClientState.WaitingForAd,
            CreatedTime = DateTime.UtcNow,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            SessionInfo = new SessionInfo {
                SessionId = "1",
                LocalSessionId = localSessionId,
                AccessInfo = null,
                CreatedTime = DateTime.UtcNow,
                IsUdpChannelSupported = true,
                IsQuicChannelSupported = false,
                IsTcpPacketIpV4Supported = true,
                IsTcpPacketIpV6Supported = true,
                IsTcpForwardingSupported = true,
                IsQuicPacketSupported = true,
                IsUdpPacketSupported = true,
                IsLocalNetworkAllowed = false,
                ServerLocationInfo = null,
                IsPremiumSession = false,
                SuppressedTo = SessionSuppressType.None,
                AdRequirement = AdRequirement.Flexible,
                ChannelProtocols = [ChannelProtocol.Tcp],
                AccessKey = null,
                ClientCountry = null,
                DnsConfig = new DnsConfig {
                    DnsSelection = DnsSelection.ServerDns,
                    IsIncludedInVpn = true,
                    IsUserSuppressed = false,
                    DnsServers = [IPAddress.Parse("8.8.8.8")]
                },
                IsTrafficSplitByServer = false,
                IsIpV6SupportedByServer = false,
                ServerVersion = new Version(1, 0, 0),
                ClientPublicIpAddress = IPAddress.Parse("1.2.3.4")
            },
            SessionStatus = null,
            Error = null
        };
    }

    // A canceled start's service that came up as the failed start's cleanup waited for it showed its word before the stop
    // told it to end: the app took it for its session, cleared the start's failure and showed an ad. It is no session of
    // the app's: its word stays the manager's, and the stop ends it all the same
    [TestMethod]
    [DataRow(ClientState.Connected)]
    [DataRow(ClientState.WaitingForAd)]
    public async Task A_service_up_late_as_the_failed_starts_stop_waits_is_stopped_unseen(ClientState lateState)
    {
        // the service takes the stop slowly, the app looking at the state meanwhile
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

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500)
        };

        // what the app sees: the state at each change it hears of, and at each of its looks
        var seenStates = new ConcurrentQueue<ClientState>();
        manager.StateChanged += (_, _) => seenStates.Enqueue(manager.ConnectionInfo.ClientState);

        // the start times out on its service's first word, as on a slow device
        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        // its cleanup waits for the service it asked for, which comes up meanwhile, and tells it to stop; the app looks
        // at the state for longer than a look's cache, so a look of its own reads the file too
        var stop = manager.TryStop();
        await TestVpnServiceWords.Write(statusFilePath, lateState, cancellationToken: TestCt);
        await disconnectAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        for (var i = 0; i < 15; i++) {
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestCt);
        }

        disconnectGate.TrySetResult();
        Assert.IsTrue(await stop.WaitAsync(TimeSpan.FromSeconds(10), TestCt),
            "The stop did not see the end of the service it told.");

        Assert.AreEqual(1, messageClient.Count(nameof(ApiDisconnectRequest)),
            "The service that came up was not told to stop.");

        Assert.DoesNotContain(lateState, seenStates.ToArray(), "The app saw the service that came up late.");
        Assert.AreEqual(ClientState.Disposed, manager.ConnectionInfo.ClientState);
    }

    // A canceled start's service that came up once the failed start's cleanup had stopped waiting for it showed its word
    // at the app's next look, which then had it stopped: the app took it for its session meanwhile. Its word stays the
    // manager's, and it is stopped all the same
    [TestMethod]
    [DataRow(ClientState.Connected)]
    [DataRow(ClientState.WaitingForAd)]
    public async Task A_service_up_late_after_the_failed_starts_stop_is_stopped_unseen(ClientState lateState)
    {
        var statusFilePath = string.Empty;
        var messageClient = new ScriptedMessageClient((requestType, cancellationToken) =>
            TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken));

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceTimeout = TimeSpan.FromMilliseconds(500)
        };

        var seenStates = new ConcurrentQueue<ClientState>();
        manager.StateChanged += (_, _) => seenStates.Enqueue(manager.ConnectionInfo.ClientState);
        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        Assert.IsTrue(await manager.TryStop());

        // the service comes up now, and the app's looks read its word
        await TestVpnServiceWords.Write(statusFilePath, lateState, cancellationToken: TestCt);
        await AssertEqualsWait(1, () => {
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            return messageClient.Count(nameof(ApiDisconnectRequest));
        }, "The service that came up was not told to stop.", timeout: 10_000);

        await AssertEqualsWait(false, () => {
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            return manager.IsStopping;
        }, "The stop of the service that came up did not end.", timeout: 10_000);

        Assert.DoesNotContain(lateState, seenStates.ToArray(), "The app saw the service that came up late.");
        Assert.AreEqual(ClientState.Disposed, manager.ConnectionInfo.ClientState);
    }

    // A service that comes up past the late limit of an ask that came to nothing is another start's, as the system's
    // always-on: the app sees it and hears of it as of any start, and nothing stops it
    [TestMethod]
    public async Task A_service_up_past_its_asks_late_limit_is_shown_and_told()
    {
        var statusFilePath = string.Empty;
        var messageClient = new ScriptedMessageClient((requestType, cancellationToken) =>
            TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken));

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceLateLimit = TimeSpan.FromSeconds(1)
        };

        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        Assert.IsTrue(await manager.TryStop());
        var connectedTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += (_, _) => {
            if (manager.ConnectionInfo.ClientState == ClientState.Connected)
                connectedTold.TrySetResult();
        };

        // the service comes up past the limit, by the manager's cached clock too
        await Task.Delay(TimeSpan.FromSeconds(2.5), TestCt);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);
        await manager.RefreshState(TestCt);

        Assert.AreEqual(ClientState.Connected, manager.ConnectionInfo.ClientState);
        await connectedTold.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        Assert.AreEqual(0, messageClient.Count(nameof(ApiDisconnectRequest)),
            "The service another start brought up was stopped.");
    }

    // A late service seen up just inside its ask's late limit, whose stop took long: a look past the limit closed the
    // ask and showed the service while its stop ran. The limit decides the first sighting only: the ask stays the
    // service's until its stop ends
    [TestMethod]
    public async Task A_service_seen_up_inside_its_asks_late_limit_stays_unseen_through_its_stop()
    {
        // the service takes the stop slowly, and acts on it whatever the request's own end
        var statusFilePath = string.Empty;
        var disconnectAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType != nameof(ApiDisconnectRequest))
                return await TestVpnServiceWords.Play(statusFilePath, requestType, cancellationToken);

            disconnectAsked.TrySetResult();
            await disconnectGate.Task;
            return await TestVpnServiceWords.Play(statusFilePath, requestType, CancellationToken.None);
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        var lateLimit = TimeSpan.FromSeconds(4);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceLateLimit = lateLimit
        };

        var seenStates = new ConcurrentQueue<ClientState>();
        manager.StateChanged += (_, _) => seenStates.Enqueue(manager.ConnectionInfo.ClientState);
        var sinceStart = Stopwatch.StartNew();
        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        Assert.IsTrue(await manager.TryStop());

        // the service comes up inside the limit, and a look sees it; its stop's disconnect waits past the limit, by the
        // manager's cached clock too, the app's looks going on
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);
        await manager.RefreshState(TestCt);
        await disconnectAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        while (sinceStart.Elapsed < lateLimit + TimeSpan.FromSeconds(2.5)) {
            await manager.RefreshState(TestCt);
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestCt);
        }

        disconnectGate.TrySetResult();
        await AssertEqualsWait(false, () => {
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            return manager.IsStopping;
        }, "The stop of the service that came up did not end.", timeout: 10_000);

        Assert.AreEqual(1, messageClient.Count(nameof(ApiDisconnectRequest)),
            "The service that came up was not told to stop once.");

        Assert.DoesNotContain(ClientState.Connected, seenStates.ToArray(),
            "The app saw the service that came up late.");

        Assert.AreEqual(ClientState.Disposed, manager.ConnectionInfo.ClientState);
    }

    // A late service that outlived its stop stayed unseen as its ask closed: a disconnect that read the state after the
    // failed stop took the service for stopped, and the next look showed it up. It shows as its stop fails
    [TestMethod]
    public async Task A_service_up_late_whose_stop_fails_shows_as_its_stop_ends()
    {
        // the service takes the disconnect and goes on: its answers and its file say it is connected
        var messageClient = new ScriptedMessageClient((_, _) =>
            Task.FromResult(TestVpnServiceWords.Answer(TestVpnServiceWords.Create(ClientState.Connected))));

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        var statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceTimeout = TimeSpan.FromSeconds(10)
        };

        var seenStates = new ConcurrentQueue<ClientState>();
        var connectedTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += (_, _) => {
            var clientState = manager.ConnectionInfo.ClientState;
            seenStates.Enqueue(clientState);
            if (clientState == ClientState.Connected)
                connectedTold.TrySetResult();
        };

        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        // the failed start's cleanup waits for the service it asked for, which comes up meanwhile, and stops it; the
        // stop waits 5 seconds for an end that does not come, the app looking meanwhile
        var stop = manager.TryStop();
        await TestVpnServiceWords.Write(statusFilePath, ClientState.Connected, cancellationToken: TestCt);
        await AssertEqualsWait(1, () => messageClient.Count(nameof(ApiDisconnectRequest)),
            "The service that came up was not told to stop.", timeout: 10_000);

        for (var i = 0; i < 10; i++) {
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestCt);
        }

        Assert.DoesNotContain(ClientState.Connected, seenStates.ToArray(),
            "The app saw the service that came up late before its stop failed.");

        // the stop fails, and the service up shows: the app reads it as not stopped
        Assert.IsFalse(await stop.WaitAsync(TimeSpan.FromSeconds(20), TestCt),
            "The stop took the service up for stopped.");

        await connectedTold.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
        Assert.IsTrue(manager.ConnectionInfo.IsStarted(), "The service that outlived its stop did not show.");
    }

    // The service makes its word before it writes its file, and stays ahead where a write fails: a look after an answer
    // that told Connected read the ad's older wait from the file and showed it, and the app showed the ad again, until
    // the look's own answer. An older live word stays unseen, and the answer shows the state
    [TestMethod]
    public async Task A_live_word_older_than_the_one_shown_stays_unseen_until_its_answer()
    {
        var statusAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType == nameof(ApiGetConnectionInfoRequest)) {
                statusAsked.TrySetResult();
                await statusGate.Task.WaitAsync(cancellationToken);
            }

            // the service's own word, connected since it took the ad, which its file does not have
            return TestVpnServiceWords.Answer(TestVpnServiceWords.Create(ClientState.Connected));
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => messageClient
        };

        // the session waits for the app's ad, as the manager reads at its start
        var statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        Directory.CreateDirectory(device.VpnServiceConfigFolder);
        await TestVpnServiceWords.Write(statusFilePath, ClientState.WaitingForAd, cancellationToken: TestCt);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner);

        var seenStates = new ConcurrentQueue<ClientState>();
        var connectedTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += (_, _) => {
            var clientState = manager.ConnectionInfo.ClientState;
            seenStates.Enqueue(clientState);
            if (clientState == ClientState.Connected)
                connectedTold.TrySetResult();
        };

        // the session takes the ad, and the answer tells it connected
        await manager.SetAdOk(localSessionId: null, ShownAd, isRewarded: false, TestCt);
        await connectedTold.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the next look reads the ad's wait from the file, and its status request waits for its answer; the app looks
        seenStates.Clear();
        var refresh = manager.RefreshState(TestCt);
        await statusAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        for (var i = 0; i < 10; i++) {
            seenStates.Enqueue(manager.ConnectionInfo.ClientState);
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestCt);
        }

        statusGate.TrySetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.DoesNotContain(ClientState.WaitingForAd, seenStates.ToArray(), "The app saw the file's older word.");
        Assert.AreEqual(ClientState.Connected, manager.ConnectionInfo.ClientState);
    }

    // A late service whose file writes fail, the file holding an earlier service's live word, which only an answer showed
    // up: the look showed the earlier word, which the app took for a session, dropping the failed start's error, and
    // the answer's word stayed private with nothing to stop the service. Neither shows while the ask is open, and an
    // answer that shows the asked service up has it stopped, as a look's word does
    [TestMethod]
    public async Task A_service_up_late_that_only_an_answer_shows_is_stopped_unseen()
    {
        // the service that came up late, whose answers alone tell its state: a disconnect ends it. Its first answer
        // waits, so the app looks while the look's request is under way
        var serviceState = ClientState.Connected;
        var statusAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType == nameof(ApiGetConnectionInfoRequest) && statusAsked.TrySetResult())
                await statusGate.Task.WaitAsync(cancellationToken);

            var answer = TestVpnServiceWords.Answer(TestVpnServiceWords.Create(serviceState));
            if (requestType == nameof(ApiDisconnectRequest))
                serviceState = ClientState.Disposed;

            return answer;
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        var statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceTimeout = TimeSpan.FromMilliseconds(500)
        };

        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        Assert.IsTrue(await manager.TryStop());

        // what the app sees from the failed start on: the state at each change it hears of, and at each of its looks
        var seenInfos = new ConcurrentQueue<ConnectionInfo>();
        manager.StateChanged += (_, _) => seenInfos.Enqueue(manager.ConnectionInfo);

        // the file holds an earlier service's live word, made before the ask, which a look reads; its status request
        // reaches the service that came up
        var earlierWord = TestVpnServiceWords.Create(ClientState.Connecting,
            createdTime: DateTime.UtcNow - TimeSpan.FromMinutes(1));

        await TestVpnServiceWords.Write(statusFilePath, earlierWord, TestCt);
        var refresh = manager.RefreshState(TestCt);
        await statusAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        for (var i = 0; i < 10; i++) {
            seenInfos.Enqueue(manager.ConnectionInfo);
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestCt);
        }

        statusGate.TrySetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await AssertEqualsWait(1, () => {
            seenInfos.Enqueue(manager.ConnectionInfo);
            return messageClient.Count(nameof(ApiDisconnectRequest));
        }, "The service an answer showed up was not told to stop.", timeout: 10_000);

        await AssertEqualsWait(false, () => {
            seenInfos.Enqueue(manager.ConnectionInfo);
            return manager.IsStopping;
        }, "The stop of the service that came up did not end.", timeout: 10_000);

        AssertNoLiveState(seenInfos);
        Assert.AreEqual(ClientState.Disposed, manager.ConnectionInfo.ClientState);
    }

    // A late service that only answers, first seen in an answer to a stop the app made, whose look at the file had
    // found no word of it: beside a stop, the answer claimed nothing, so past the ask's late limit a look showed the
    // service while the stop still ran, and a stop that failed kept it unseen. The stop takes the sighting as its own
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_service_up_late_first_seen_by_a_stop_under_way_is_that_stops(bool isServiceEnded)
    {
        // the service that came up late, whose answers alone tell its state: it ends once the test says, or never. The
        // first status request waits until a stop ends it
        var serviceEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageClient = new ScriptedMessageClient(async (requestType, cancellationToken) => {
            if (requestType == nameof(ApiGetConnectionInfoRequest) && statusAsked.TrySetResult())
                await Task.Delay(Timeout.Infinite, cancellationToken);

            var serviceState = serviceEnd.Task.IsCompleted ? ClientState.Disposed : ClientState.Connected;
            return TestVpnServiceWords.Answer(TestVpnServiceWords.Create(serviceState));
        });

        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            StartsService = false,
            MessageClientFactory = () => messageClient
        };

        var statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        var lateLimit = TimeSpan.FromSeconds(2.5);
        using var manager = new VpnServiceManager(device, eventWatcherInterval: null, IdleJobRunner) {
            StartVpnServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceTimeout = TimeSpan.FromMilliseconds(500),
            AskedServiceLateLimit = lateLimit
        };

        var sinceStart = Stopwatch.StartNew();
        await Assert.ThrowsAsync<VpnServiceTimeoutException>(() => manager.Start(uiContext: null,
            new VpnServiceOptions { ClientOptions = TestHelper.CreateClientOptions() }, TestCt));

        // what the app sees from the failed start on
        var seenInfos = new ConcurrentQueue<ConnectionInfo>();
        manager.StateChanged += (_, _) => seenInfos.Enqueue(manager.ConnectionInfo);

        // the file holds an earlier service's live word, made before the ask, which a look reads; its status request
        // waits, and the app's stop finds no word of the asked service in the file
        var earlierWord = TestVpnServiceWords.Create(ClientState.Connecting,
            createdTime: DateTime.UtcNow - TimeSpan.FromMinutes(1));

        await TestVpnServiceWords.Write(statusFilePath, earlierWord, TestCt);
        var refresh = manager.RefreshState(TestCt);
        await statusAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the stop's disconnect is answered by the service that came up, its first sighting; the stop waits for its end
        // past the ask's late limit, the app looking meanwhile
        var stop = manager.TryStop();
        await AssertEqualsWait(1, () => messageClient.Count(nameof(ApiDisconnectRequest)),
            "The stop sent no disconnect.", timeout: 10_000);

        while (sinceStart.Elapsed < lateLimit + TimeSpan.FromSeconds(1)) {
            seenInfos.Enqueue(manager.ConnectionInfo);
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestCt);
        }

        Assert.IsFalse(stop.IsCompleted, "The stop ended before the late limit.");
        AssertNoLiveState(seenInfos);

        // the service ends, or outlives the stop, which shows it then
        if (isServiceEnded)
            serviceEnd.TrySetResult();

        Assert.AreEqual(isServiceEnded, await stop.WaitAsync(TimeSpan.FromSeconds(20), TestCt));
        await refresh.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(1, messageClient.Count(nameof(ApiDisconnectRequest)),
            "The service was told to stop more than once.");

        if (isServiceEnded) {
            AssertNoLiveState(seenInfos);
            Assert.AreEqual(ClientState.Disposed, manager.ConnectionInfo.ClientState);
        }
        else
            Assert.IsTrue(manager.ConnectionInfo.IsStarted(), "The service that outlived its stop did not show.");
    }

    // the app saw no state of a service up, the late one's nor an earlier one's
    private static void AssertNoLiveState(IEnumerable<ConnectionInfo> seenInfos)
    {
        var liveStates = seenInfos.Where(x => x.IsStarted()).Select(x => x.ClientState).ToArray();
        Assert.IsEmpty(liveStates, $"The app saw a service up: {string.Join(", ", liveStates)}.");
    }
}
