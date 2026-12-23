using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

/// <summary>
/// Manages the VPN service from the app's process: starts it with its options, follows its state, and sends it the
/// app's requests.
/// </summary>
/// <remarks>
/// The service runs in a process of its own, as the platform's VPN extension, or, in a head that runs both halves, in
/// the app's own process; it reports its state in a status file in its config folder and in each answer.
/// </remarks>
public class VpnServiceManager : IDisposable
{
    private const int VpnServiceUnreachableThreshold = 1; // unreachable looks before it counts as ended
    private readonly TimeSpan _requestVpnServiceTimeout = TimeSpan.FromSeconds(120).WhenNoDebugger();
    private readonly TimeSpan _startVpnServicePollInterval = TimeSpan.FromMilliseconds(200);

    // how long a stop waits for the start under way, which its caller canceled, to end; a test shortens it
    internal TimeSpan StartEndWaitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    // how long after the ask a stop waits for an asked service's first word, as the stop's caller waits too: one that
    // comes up later is stopped as it comes (AskedServiceLateLimit); a test shortens it
    internal TimeSpan AskedServiceTimeout { get; init; } = TimeSpan.FromSeconds(20);

    // how late an asked service may still come up as the ask's: past it, one is another start's, as from the system's
    // switch, and an ask that came to nothing is dropped; a test shortens it
    internal TimeSpan AskedServiceLateLimit { get; init; } = TimeSpan.FromMinutes(2);

    // the service's Connected shows this late at most; a second hid a faster start
    private readonly TimeSpan _waitForConnectionPollInterval = TimeSpan.FromMilliseconds(200);
    private bool _disposed;

    // each try of a status request, which the service answers at once; a test shortens it
    internal TimeSpan StatusAnswerTimeout { get; init; } = TimeSpan.FromSeconds(5).WhenNoDebugger();

    private readonly TimeSpan _connectionInfoTimeSpan = TimeSpan.FromSeconds(1);
    private readonly IDevice _device;
    private readonly VpnServiceOptionsFile _serviceOptionsFile;
    private readonly VpnServiceStateStore _stateStore;
    private DateTime? _connectionInfoRefreshedTime;
    private readonly VpnServiceRequestChannel _requestChannel;
    private readonly VpnServiceStartGuard _startGuard;
    private readonly AsyncLock _connectionInfoLock = new();
    private readonly AsyncLock _stopLock = new();
    private int _vpnServiceUnreachableCount;
    private CancellationTokenSource _updateConnectionInfoCts = new();

    // A stop ends the requests under way before its disconnect, as one waiting for its answer holds the channel. Each
    // stop makes a new one; an old one is not disposed, as a request may still link to it
    private CancellationTokenSource _requestsCts = new();
    private readonly Job _updateConnectionInfoJob;

    /// <summary>
    /// Occurs when the connection's state, whether its adapter has started, the route of the ad its session waits for,
    /// or which session waits for an ad (<see cref="SessionInfo.LocalSessionId"/> and
    /// <see cref="SessionInfo.SessionId"/>) changes; raised on the thread pool.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>Occurs once a started service took a reconfigure, with its settings.</summary>
    public event EventHandler<ClientReconfigureParams>? Reconfigured;

    /// <summary>Gets the path of the VPN service's log, in its config folder; each start deletes the last one.</summary>
    public string LogFilePath => Path.Combine(_device.VpnServiceConfigFolder, ClientOptions.VpnLogFileName);

    /// <summary>
    /// Initializes a new instance of the <see cref="VpnServiceManager"/> class for a device's VPN service: it makes the
    /// service's config folder, moves the service's old files there, and reads the last status.
    /// </summary>
    /// <param name="device">The device, whose VPN service this manages.</param>
    /// <param name="eventWatcherInterval">
    /// How often to refresh the connection's info in the background, for <see cref="StateChanged"/>, or
    /// <see langword="null"/> for no refresh after the first, which runs at the job runner's next tick.
    /// </param>
    public VpnServiceManager(IDevice device, TimeSpan? eventWatcherInterval)
        : this(device, eventWatcherInterval, watcherJobRunner: null)
    {
    }

    // watcherJobRunner: null for the shared one; a test's may never run, so no refresh lands mid-setup
    internal VpnServiceManager(IDevice device, TimeSpan? eventWatcherInterval, JobRunner? watcherJobRunner)
    {
        // the folders before the channel, the one part that needs a close: a getter that throws leaves nothing open
        var configFolder = device.VpnServiceConfigFolder;
        Directory.CreateDirectory(configFolder);
#pragma warning disable CS0618 // Type or member is obsolete
        VpnServiceFolders.MigrateServiceFiles(device.VpnServiceDataFolder, configFolder);
#pragma warning restore CS0618 // Type or member is obsolete
        _serviceOptionsFile = new VpnServiceOptionsFile(configFolder);
        _device = device;
        _stateStore = new VpnServiceStateStore(configFolder);
        _stateStore.StateChanged += StateStore_StateChanged;
        _requestChannel = new VpnServiceRequestChannel(device.CreateMessageClient(), _stateStore);
        _startGuard = new VpnServiceStartGuard(_stateStore);

        _updateConnectionInfoJob = new Job(UpdateConnectionInfoJob, new JobOptions {
            Interval = eventWatcherInterval ?? TimeSpan.MaxValue,
            Name = nameof(UpdateConnectionInfoJob),
            DueTime = TimeSpan.Zero
        }, watcherJobRunner);
    }

    /// <summary>
    /// Gets the connection's info as last known; reading it starts a refresh in the background, at most one a second.
    /// </summary>
    /// <remarks>
    /// A service a failed start asked for, coming up within 2 minutes of the ask, is no session of the app's: its live
    /// state shows only if the manager fails to stop it. Within those 2 minutes, an earlier service's live state left
    /// in the status file does not show either.
    /// </remarks>
    public ConnectionInfo ConnectionInfo {
        get {
            _ = TryRefreshConnectionInfo(false, CancellationToken.None);
            return _stateStore.PublishedConnectionInfo;
        }
    }

    // the word the manager acts on, a private one too; reading it starts a refresh, as ConnectionInfo does
    private ConnectionInfo HeldConnectionInfo {
        get {
            _ = TryRefreshConnectionInfo(false, CancellationToken.None);
            return _stateStore.ConnectionInfo;
        }
    }

    /// <summary>
    /// Gets a value indicating whether a start is under way or the connection is started
    /// (<see cref="VpnHood.Core.Client.VpnServices.Abstractions.ConnectionInfo.IsStarted"/>).
    /// </summary>
    public bool IsStarted => _startGuard.IsInitializing || ConnectionInfo.IsStarted();

    /// <summary>
    /// Starts the VPN service with options, after it tries to stop the old one, started or still disconnecting, and
    /// waits until it is connected.
    /// </summary>
    /// <param name="uiContext">
    /// The caller's window, which asks the person for the VPN permission where the OS needs that (Android), or
    /// <see langword="null"/> where it has none, and then a missing permission fails.
    /// </param>
    /// <param name="serviceOptions">The options, which it saves for the service to read.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service is connected.</returns>
    /// <remarks>
    /// Stopping the old service may take 10 seconds, as in <see cref="TryStop"/>; the OS's permission may take 2 minutes;
    /// once the device has started the service, the service has the device's time
    /// (<see cref="IDevice.StartVpnServiceTimeout"/>) to say it is up; the connect itself has no time limit here.
    /// Under a debugger, both limits become the debugger's timeout, a day by default. With
    /// <see cref="ClientOptions.UseNullCapture"/>, no permission is asked.
    /// </remarks>
    /// <exception cref="VpnServiceTimeoutException">
    /// The service did not say it is up in the device's time (<see cref="IDevice.StartVpnServiceTimeout"/>).
    /// </exception>
    /// <exception cref="VpnServiceException">The service ended without a connection, and without an error.</exception>
    /// <exception cref="IOException">
    /// The options could not be saved, as where the service still holds the file after 2 seconds.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="Exception">
    /// The connect failed: the service's error, as <see cref="ClientExceptionConverter"/> makes it; or the device's,
    /// where it could not ask for the permission or start the service, as Android's <see cref="TimeoutException"/> for a
    /// prompt not answered in time.
    /// </exception>
    public async Task Start(IUiContext? uiContext, VpnServiceOptions serviceOptions, CancellationToken cancellationToken)
    {
        // in any state, not only IsStarted: an older start's end, and an old session's teardown (Disconnecting, which
        // IsStarted leaves out), come first
        await TryStop().Vhc();

        await InitializeVpnService(uiContext, serviceOptions, cancellationToken).Vhc();

        await WaitForConnection(cancellationToken).Vhc();
    }

    // The start owns the state until the service has written its own, or the start has failed
    private async Task InitializeVpnService(IUiContext? uiContext, VpnServiceOptions serviceOptions,
        CancellationToken cancellationToken)
    {
        var clientOptions = serviceOptions.ClientOptions;

        await using var startScope = await _startGuard.Begin(cancellationToken).Vhc();
        try {
            _vpnServiceUnreachableCount = 0;
            await _updateConnectionInfoCts.TryCancelAsync().Vhc();
            _updateConnectionInfoCts.Dispose();
            _updateConnectionInfoCts = new CancellationTokenSource();

            await _serviceOptionsFile.Write(serviceOptions, cancellationToken).Vhc();

            VhLogger.Instance.LogInformation("Requesting VpnService...");
            if (!clientOptions.UseNullCapture)
                await _device.RequestVpnService(uiContext, _requestVpnServiceTimeout,
                    cancellationToken).Vhc();

            // From the ask on, the service may come up however this start ends, a canceled ask too; a device that
            // refused it throws, and nothing comes. A cancel before the ask asks nothing, so a stop waits for none
            VhLogger.Instance.LogInformation("Starting VpnService...");
            VhUtils.TryDeleteFile(LogFilePath); // remove previous service log
            cancellationToken.ThrowIfCancellationRequested();
            startScope.MarkServiceAsked();
            try {
                await _device.StartVpnService(cancellationToken).Vhc();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) {
                startScope.ClearServiceAsked();
                throw;
            }

            await WaitForVpnService(cancellationToken).Vhc();
        }
        catch (Exception ex) {
            startScope.Fail(ex);
            throw;
        }
    }

    /// <summary>
    /// Gets a value indicating whether a connect has left options the VPN service can start from.
    /// </summary>
    public bool IsConfigured => _serviceOptionsFile.Exists;

    /// <summary>
    /// Deletes the saved options, so a start without the app fails, as before the first connect, rather than reach a
    /// server the app no longer has.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the options are gone.</returns>
    /// <exception cref="IOException">
    /// The file could not be reached, as where the service still holds it after 2 seconds.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be deleted.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task ClearConfiguration(CancellationToken cancellationToken)
    {
        return ClearConfiguration(() => true, cancellationToken);
    }

    /// <summary>
    /// Deletes the saved options, as <see cref="ClearConfiguration(CancellationToken)"/> does, where a condition holds as
    /// its turn comes.
    /// </summary>
    /// <param name="condition">
    /// Whether to delete them, looked at with no start's save under way, so options a start saved since the caller's own
    /// look are kept. It must not wait for such a save.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the options are gone, or kept.</returns>
    /// <exception cref="IOException">
    /// The file could not be reached, as where the service still holds it after 2 seconds.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be deleted.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task ClearConfiguration(Func<bool> condition, CancellationToken cancellationToken)
    {
        return _serviceOptionsFile.Delete(condition, cancellationToken);
    }

    /// <summary>
    /// Starts the VPN service with its saved options, unchanged, as always-on does, and waits until it is connected.
    /// </summary>
    /// <param name="uiContext">The caller's window, as <see cref="Start"/> takes it.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service is connected.</returns>
    /// <remarks>Check <see cref="IsConfigured"/> first; the rest is as <see cref="Start"/>.</remarks>
    /// <exception cref="InvalidOperationException">There are no saved options, or they cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">The manager is disposed.</exception>
    /// <exception cref="VpnServiceTimeoutException">
    /// The service did not say it is up in the device's time (<see cref="IDevice.StartVpnServiceTimeout"/>).
    /// </exception>
    /// <exception cref="VpnServiceException">The service ended without a connection, and without an error.</exception>
    /// <exception cref="IOException">
    /// The options could not be saved again, as where the service still holds the file after 2 seconds.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="Exception">
    /// The connect failed: the service's error, as <see cref="ClientExceptionConverter"/> makes it; or the device's,
    /// where it could not ask for the permission or start the service.
    /// </exception>
    public async Task StartFromLastConfig(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var serviceOptions = await _serviceOptionsFile.TryRead(cancellationToken).Vhc() ??
                             throw new InvalidOperationException("There is no previous VPN configuration to start from.");
        await Start(uiContext, serviceOptions, cancellationToken).Vhc();
    }


    private async Task WaitForVpnService(CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogInformation("Waiting for VpnService to start...");
        var timeout = _device.StartVpnServiceTimeout.WhenNoDebugger();
        using var timeoutCts = new CancellationTokenSource(timeout);

        try {
            using var localCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            // the file itself: a refresh that cannot reach the service yet would set the state to Disposed
            var connectionInfo = await _stateStore.TryRead(localCts.Token).Vhc();

            while (connectionInfo == null ||
                   connectionInfo.ClientState is ClientState.None or ClientState.Initializing) {
                await Task.Delay(_startVpnServicePollInterval, localCts.Token).Vhc();
                connectionInfo = await _stateStore.TryRead(localCts.Token).Vhc();
            }

            _stateStore.AcceptFile(connectionInfo);
            VhLogger.Instance.LogInformation(
                "VpnService has started. ConnectionState: {ConnectionState}",
                connectionInfo.ClientState);
        }
        catch (Exception ex) when (timeoutCts.IsCancellationRequested) {
            var serviceTimeoutException = new VpnServiceTimeoutException(
                $"Could not start the VpnService in {timeout.TotalSeconds} seconds.", ex) {
                TimeoutDuration = timeout
            };
            throw serviceTimeoutException;
        }
    }

    private async Task WaitForConnection(CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogInformation("Waiting for VpnService to establish a connection ...");
        while (true) {
            // awaited: ConnectionInfo refreshes in the background and may give a stale state for one more poll
            var connectionInfo = await TryRefreshConnectionInfo(force: true, cancellationToken).Vhc();

            if (connectionInfo.Error != null)
                throw ClientExceptionConverter.ApiErrorToException(connectionInfo.Error) ??
                      connectionInfo.Error.ToException();

            // ended with no error: the service's own end, which may follow a Connected this poll missed
            if (connectionInfo.ClientState is ClientState.Disposed or ClientState.Disconnecting)
                throw new VpnServiceException("VpnService could not establish any connection.");

            if (connectionInfo.ClientState == ClientState.Connected)
                break;

            cancellationToken.ThrowIfCancellationRequested();

            try {
                await Task.Delay(_waitForConnectionPollInterval, cancellationToken).Vhc();
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested) {
                // one more look before ThrowIfCancellationRequested, so a connect done meanwhile still counts
            }
        }

        VhLogger.Instance.LogDebug("The VpnService has established a connection.");
    }

    /// <summary>
    /// Refreshes the connection's info now: from the service's status file, and from its answer while it is started.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task that completes once the info is refreshed. Where the service cannot be reached, or does not answer in 10
    /// seconds, its info becomes <see cref="ClientState.Disposed"/>, or <see cref="ClientState.None"/> while a stop
    /// runs, unless the status file holds the service's own end, which it takes, or cannot be read, which leaves the
    /// info to the next refresh; any other failure is logged, and the last info stays.
    /// </returns>
    public Task RefreshState(CancellationToken cancellationToken) =>
        TryRefreshConnectionInfo(true, cancellationToken);

    private async Task<ConnectionInfo> TryRefreshConnectionInfo(bool force, CancellationToken cancellationToken)
    {
        try {
            return await RefreshConnectionInfo(force, isStopWait: false, cancellationToken).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not update connection info.");
            return _stateStore.ConnectionInfo;
        }
    }

    // isStopWait: the stop's own look after its disconnect, the one for which a service it cannot reach has ended; any
    // other look may have failed for a moment
    private async Task<ConnectionInfo> RefreshConnectionInfo(bool force, bool isStopWait,
        CancellationToken cancellationToken)
    {
        if (_disposed)
            return _stateStore.ConnectionInfo;

        // a refresh is under way already
        if (!force && _connectionInfoLock.IsLocked)
            return _stateStore.ConnectionInfo;

        // a new start's cancel ends this refresh too
        using var updateCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _updateConnectionInfoCts.Token);
        using var scopeLock = await _connectionInfoLock.LockAsync(updateCts.Token).Vhc();

        if (!force && FastDateTime.UtcNow - _connectionInfoRefreshedTime < _connectionInfoTimeSpan)
            return _stateStore.ConnectionInfo;

        // During a start a working state in the file is this service's, as the start wrote Initializing there, and the
        // service may write it long before the start ends (Windows' plug-in dial returns once its channel is up). A
        // Disposed may be an older service's: left to the start. No request: a failed one would end the start's state
        if (_startGuard.IsInitializing) {
            if (await _stateStore.TryRead(cancellationToken).Vhc() is { } serviceInfo &&
                (serviceInfo.ClientState is not (ClientState.None or ClientState.Initializing or ClientState.Disposed) ||
                 isStopWait && IsNotOlderServiceWord(serviceInfo)))
                _stateStore.AcceptFile(serviceInfo);

            _connectionInfoRefreshedTime = FastDateTime.UtcNow;
            return _stateStore.ConnectionInfo;
        }

        // The file first, which the service writes at each change. A request only for a started session with no error,
        // or a status the start could not read, which the service's answer tells; none once a start has begun, as a
        // failed one would set Disposed
        var fileInfo = await _stateStore.TryRead(cancellationToken).Vhc();
        AcceptLook(fileInfo);
        _connectionInfoRefreshedTime = FastDateTime.UtcNow;
        if (_startGuard.IsInitializing || _stateStore.ConnectionInfo.Error != null ||
            !(_stateStore.ConnectionInfo.IsStarted() || _stateStore.IsStatusUnread))
            return _stateStore.ConnectionInfo;

        try {
            await SendGetConnectionInfo(updateCts.Token).Vhc();
            _vpnServiceUnreachableCount = 0;
        }
        catch (Exception ex) when (_updateConnectionInfoCts.IsCancellationRequested) {
            // it is a dead request from previous session
            VhLogger.Instance.LogWarning(ex, "Previous UpdateConnection Info has been ignored due to the new service.");
        }
        catch (Exception) when (_startGuard.IsInitializing) {
            throw; // a start owns the state: no log, and no state set
        }
        catch (VpnServiceNotReadyException ex) when (_stopLock.IsLocked && !isStopWait) {
            // not the stop's look, whose own looks decide the end: the channel file may be unreadable for a moment
            VhLogger.Instance.LogDebug(ex, "A status request found the service not ready while a stop is under way.");
        }
        catch (VpnServiceNotReadyException ex) {
            // the service's own end in the file stays, and a file that cannot be read leaves the state to the next look
            if (_stateStore.ConnectionInfo.ClientState != ClientState.Disposed) {
                VhLogger.Instance.LogDebug(ex, "Could not update connection info.");
                await _stateStore.TryResolveLostChannel(ClientState.Disposed,
                    _stateStore.ConnectionInfo.Error?.ToException()).Vhc();
            }
        }
        catch (VpnServiceUnreachableException) when (isStopWait) {
            // the stop's own look, after its disconnect: a service it cannot reach has ended, by its own end in the
            // file where it left one
            await _stateStore.TryResolveLostChannel(ClientState.None, ex: null).Vhc();
        }
        catch (VpnServiceUnreachableException ex) when (_stopLock.IsLocked) {
            // not the stop's look: its failure tells nothing of the disconnect, whose own looks decide the end
            VhLogger.Instance.LogDebug(ex, "A status request failed while a stop is under way.");
        }
        catch (OperationCanceledException ex) when (_stopLock.IsLocked && !cancellationToken.IsCancellationRequested) {
            // a stop ends each request under way before its disconnect: no word of the service's state
            VhLogger.Instance.LogDebug(ex, "A stop ended a status request.");
        }
        catch (VpnServiceUnreachableException ex) {
            VhLogger.Instance.LogError(ex, "VpnService is unreachable.");

            _vpnServiceUnreachableCount++;

            // from the threshold on, as an end that could not be resolved, its file unread, leaves the state started
            if (_vpnServiceUnreachableCount >= VpnServiceUnreachableThreshold)
                await _stateStore.TryResolveLostChannel(ClientState.Disposed, ex).Vhc();

            if (_vpnServiceUnreachableCount == 1)
                VhLogger.Instance.LogError(ex, "Could not update connection info.");
        }
        catch (Exception ex) {
            _vpnServiceUnreachableCount = 0;
            VhLogger.Instance.LogError(ex, "Could not update connection info.");
        }

        _connectionInfoRefreshedTime = FastDateTime.UtcNow;
        return _stateStore.ConnectionInfo;
    }

    // Under the refresh's lock. A word showing up the service a failed start asked for stays private and has it
    // stopped, as it is no session of the app's. Only an end closes the ask, not a teardown, and none beside a stop,
    // whose own looks decide
    private void AcceptLook(ConnectionInfo? fileInfo)
    {
        if (fileInfo == null) {
            _stateStore.AcceptFileBeforeAnswer(null);
            return;
        }

        if (_startGuard.FindServiceAsk(fileInfo, FastDateTime.UtcNow, AskedServiceLateLimit) is not { } serviceAskedTime) {
            // A live word older than the open ask is an earlier service's: shown, the app would take it for a session
            // and drop the failed start's error. Held, so the status request still goes, and may find the asked service
            if (fileInfo.IsStarted() && _startGuard.IsBeforeOpenAsk(fileInfo))
                _stateStore.AcceptPrivate(fileInfo);
            else
                _stateStore.AcceptFileBeforeAnswer(fileInfo);

            return;
        }

        if (!fileInfo.IsStarted()) {
            _stateStore.AcceptFile(fileInfo);
            if (fileInfo.ClientState is ClientState.None or ClientState.Disposed && !_stopLock.IsLocked)
                _startGuard.CloseServiceAsk(serviceAskedTime);

            return;
        }

        _stateStore.AcceptPrivate(fileInfo);
        ArrangeAskedServiceStop(serviceAskedTime);
    }

    // The first sighting of the asked service claims the ask, so its late limit no longer closes it, and arranges the
    // service's one stop; a stop under way takes the claim (EndStop)
    private void ArrangeAskedServiceStop(DateTime serviceAskedTime)
    {
        if (_startGuard.ClaimServiceAsk(serviceAskedTime))
            _ = Task.Run(() => TryStopLateAskedService(serviceAskedTime), CancellationToken.None);
    }

    // Only where the ask is still open at the stop's turn: a newer start closes it or makes its own, and the service it
    // brings is its own
    private async Task TryStopLateAskedService(DateTime serviceAskedTime)
    {
        using var scopeLock = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        if (!_startGuard.IsServiceAskOpen(serviceAskedTime))
            return;

        VhLogger.Instance.LogInformation("The VpnService a start asked for came up after the start. Stopping it...");
        _startGuard.BeginStop();
        try {
            EndStop(await StopAskedService(serviceAskedTime, timeout: null).Vhc());
        }
        catch {
            EndStop(isStopped: false);
            throw;
        }
    }

    // the open ask whose service the word shows up, which is no session of the app's; null where the app may see it
    private DateTime? FindAskOfServiceUp(ConnectionInfo connectionInfo)
    {
        return connectionInfo.IsStarted()
            ? _startGuard.FindServiceAsk(connectionInfo, FastDateTime.UtcNow, AskedServiceLateLimit)
            : null;
    }

    // A status request changes nothing, so a failed one goes once more, as one failure marks the service gone: the
    // message client resends no request whose connection failed, and an answer may be lost (Android) or late after a
    // freeze; a dead service fails at once. Each try has a time of its own, as a poll whose answer never came held its
    // locks, froze the state shown and kept a disconnect from being sent
    private async Task SendGetConnectionInfo(CancellationToken cancellationToken)
    {
        // one token for both tries, so a stop that ended the first ends the second too
        var requestsToken = _requestsCts.Token;
        try {
            await SendRequest(new ApiGetConnectionInfoRequest(), StatusAnswerTimeout, requestsToken,
                cancellationToken).Vhc();
        }
        catch (VpnServiceUnreachableException ex) when (!cancellationToken.IsCancellationRequested &&
                                                         !requestsToken.IsCancellationRequested) {
            VhLogger.Instance.LogDebug(ex, "VpnService did not answer a status request. Asking once more...");
            await SendRequest(new ApiGetConnectionInfoRequest(), StatusAnswerTimeout, requestsToken,
                cancellationToken).Vhc();
        }
    }

    private Task SendRequest(IApiRequest request, CancellationToken cancellationToken)
    {
        return SendRequest(request, Timeout.InfiniteTimeSpan, _requestsCts.Token, cancellationToken);
    }

    // requestsToken: a stop's end of the requests under way, none for its own. The answer's state is taken before its
    // error is thrown, as a failed request's answer still tells it, and may be the only word of an asked service up
    private async Task SendRequest(IApiRequest request, TimeSpan answerTimeout, CancellationToken requestsToken,
        CancellationToken cancellationToken)
    {
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestsToken);
        var response = await _requestChannel.Send(request, answerTimeout, requestCts.Token).Vhc();
        var askOfServiceUp = FindAskOfServiceUp(response.ConnectionInfo);
        if (_stateStore.TryAcceptReply(response.ConnectionInfo, isPrivate: askOfServiceUp != null)) {
            _connectionInfoRefreshedTime = FastDateTime.UtcNow;
            if (askOfServiceUp is { } serviceAskedTime)
                ArrangeAskedServiceStop(serviceAskedTime);
        }

        if (response.ApiError != null) {
            throw ClientExceptionConverter.ApiErrorToException(response.ApiError) ?? response.ApiError.ToException();
        }
    }

    /// <summary>Gets a value indicating whether a stop is under way.</summary>
    public bool IsStopping => _stopLock.IsLocked;

    /// <summary>
    /// Asks the VPN service to disconnect, if it is started, and waits until it says it has ended, which it does once it
    /// has let go of its resources, or can no longer be reached, which counts as its end.
    /// </summary>
    /// <param name="timeout">
    /// How long the request to disconnect may take, or <see langword="null"/> for 5 seconds; the wait for the end
    /// takes up to 5 seconds more.
    /// </param>
    /// <returns>
    /// A task whose result is <see langword="true"/> if the service has ended, or had, by its word or as it can no longer
    /// be reached, or has said no word yet; otherwise, <see langword="false"/>, which it logs, a service that can no
    /// longer be reached included where its status file cannot be read, as its end there, a revoke's say, would be
    /// lost.
    /// </returns>
    /// <remarks>
    /// It throws only for a bad timeout; a second call waits for the one under way. Requests under way end first, and
    /// those that come before the disconnect, as one may hold the channel past its time; the wait's 5 seconds start
    /// once the disconnect request has ended. A start under way, which its caller cancels, has up to 5 seconds to end;
    /// one that goes on, its service silent so far, leaves nothing to stop. After a start that ended before its service
    /// was up, that service may still come up: the stop waits up to 20 seconds from the ask and disconnects it. One
    /// that comes up later is stopped once the manager reads its state within 2 minutes of the ask, a person's start
    /// from the system's switch then too; read after them, as after the app slept, it is taken for another start's.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeout"/> is negative, other than infinite, or too long.
    /// </exception>
    public async Task<bool> TryStop(TimeSpan? timeout = null)
    {
        // no token: a start runs this first, and a stop must run to its end
        using var scopeLock = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        _startGuard.BeginStop();
        try {
            var isStopped = await StopUnderLock(timeout).Vhc();
            EndStop(isStopped);
            return isStopped;
        }
        catch {
            EndStop(isStopped: false);
            throw;
        }
    }

    // A claimed ask closes with the stop. A service that outlives a failed stop is published: kept private, it would
    // read as stopped to a disconnect that checks the state afterwards
    private void EndStop(bool isStopped)
    {
        if (_startGuard.EndStop() && !isStopped)
            _stateStore.PublishHeld();
    }

    private async Task<bool> StopUnderLock(TimeSpan? timeout)
    {
        // the start under way, which its caller canceled, ends first: its end tells whether it asked for the service;
        // one that does not end soon goes on beside the stop
        try {
            await _startGuard.CurrentEnd.WaitAsync(StartEndWaitTimeout).Vhc();
        }
        catch (TimeoutException) {
            VhLogger.Instance.LogDebug("A start of the VpnService goes on beside its stop.");
        }

        // A start that ended before the service's first word left its own Disposed, but the service may still come up:
        // the stop waits a while for its word, and stops it. With no word the ask stays, and a refresh that reads a
        // later word stops that service
        if (_startGuard.ServiceAskedTime is { } serviceAskedTime &&
            await WaitForAskedService(serviceAskedTime).Vhc() is { } serviceInfo) {
            if (FindAskOfServiceUp(serviceInfo) is { } askOfServiceUp) {
                _stateStore.AcceptPrivate(serviceInfo);
                return await StopAskedService(askOfServiceUp, timeout).Vhc();
            }

            _stateStore.AcceptFile(serviceInfo);
            _startGuard.CloseServiceAsk(serviceAskedTime);
        }

        return await StopHeldService(timeout).Vhc();
    }

    // claimed, so the ask outlives its late limit and the service's live words stay private until EndStop
    private Task<bool> StopAskedService(DateTime serviceAskedTime, TimeSpan? timeout)
    {
        _startGuard.ClaimServiceAsk(serviceAskedTime);
        return StopHeldService(timeout);
    }

    // the service whose word the manager holds, a private one too
    private async Task<bool> StopHeldService(TimeSpan? timeout)
    {
        // Disconnecting is not stopped: the client still releases its resources (filter dbs, adapter)
        var connectionInfo = HeldConnectionInfo;
        if (connectionInfo.ClientState is ClientState.None or ClientState.Disposed ||
            await IsServiceSilentOrEndedBesideStart(connectionInfo).Vhc())
            return true;

        using var stopTimeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));

        // The requests under way end first, and none that comes takes the channel before the disconnect: a late or lost
        // answer (Android) held it past its time. The disconnect is no request a stop ends
        var requestsCts = _requestsCts;
        try {
            await requestsCts.TryCancelAsync().Vhc();
            VhLogger.Instance.LogDebug("Sending disconnect request...");
            await SendRequest(new ApiDisconnectRequest(), Timeout.InfiniteTimeSpan, CancellationToken.None,
                stopTimeoutCts.Token).Vhc();
        }
        catch (Exception ex) when (ex is VpnServiceNotReadyException { InnerException: null } ||
                                   ex is VpnServiceUnreachableException unreachable && IsChannelRefused(unreachable)) {
            // A channel gone or refusing is a service ended, as one that died in its teardown, its Disconnecting left
            // in the file for good; each channel tells it so (TCP: its file missing). Not a failed read of that file,
            // nor a connection cut after the request, which the service may have taken: the wait below reads that end.
            // Its own end in the file stays, a revoke's say; one the file may hold but cannot be read leaves the stop
            // unresolved
            VhLogger.Instance.LogDebug(ex, "The VpnService's channel is gone, so it has ended.");
            if (await _stateStore.TryResolveLostChannel(ClientState.None, ex: null).Vhc())
                return true;

            VhLogger.Instance.LogError(ex,
                "Could not stop the VpnService: its channel is gone, but its status cannot be read.");

            return false;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not send disconnect request. ClientState: {ClientState}",
                HeldConnectionInfo.ClientState);
        }
        finally {
            // the requests after the disconnect go again, the wait's below first; none after the manager's close
            if (!_disposed)
                _requestsCts = new CancellationTokenSource();
        }

        // Until an end, which the host writes once the client has let its resources go: returning at Disconnecting lets
        // the next connect race the teardown (a split db still open). Its own deadline, as the request's may be used up
        VhLogger.Instance.LogDebug("Waiting for VpnService to stop.");
        using var waitTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            while (HeldConnectionInfo.ClientState is not (ClientState.None or ClientState.Disposed)) {
                // the manager's close (the app's quick close) ends the wait: nothing refreshes the state after it
                ObjectDisposedException.ThrowIf(_disposed, this);
                await RefreshConnectionInfo(true, isStopWait: true, waitTimeoutCts.Token).Vhc();
                await Task.Delay(200, waitTimeoutCts.Token).Vhc();
            }

            VhLogger.Instance.LogDebug("VpnService has been stopped.");
            return true;
        }
        catch (Exception ex) when (_disposed) {
            VhLogger.Instance.LogDebug(ex, "Stopped waiting for the VpnService: its manager has closed.");
            return false;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not stop the VpnService.");
            return false;
        }
    }

    // The asked service's first word, never the manager's own (no time) or an earlier service's; null where none came
    // within AskedServiceTimeout of the ask, or the manager closed
    private async Task<ConnectionInfo?> WaitForAskedService(DateTime serviceAskedTime)
    {
        VhLogger.Instance.LogDebug("Waiting for the VpnService a start asked for, to stop it.");

        // the deadline ends a read under way too
        var deadline = serviceAskedTime + AskedServiceTimeout;
        var remaining = deadline - FastDateTime.UtcNow;
        using var deadlineCts = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        try {
            while (!_disposed && FastDateTime.UtcNow < deadline) {
                if (await _stateStore.TryRead(deadlineCts.Token).Vhc() is { } serviceInfo &&
                    VpnServiceStartGuard.IsAskedServiceWord(serviceAskedTime, serviceInfo))
                    return serviceInfo;

                await Task.Delay(_startVpnServicePollInterval, deadlineCts.Token).Vhc();
            }
        }
        catch (OperationCanceledException) when (deadlineCts.IsCancellationRequested) {
            // the deadline
        }

        return null;
    }

    // A start beside the stop holds its own Initializing until the service's word, which the start's looks skip, so
    // the stop reads the file itself. No word: nothing is up, and the start keeps its ask. A word: the stop takes it,
    // so the service's answer and end replace it
    private async Task<bool> IsServiceSilentOrEndedBesideStart(ConnectionInfo connectionInfo)
    {
        if (!_startGuard.IsInitializing ||
            connectionInfo is not { ClientState: ClientState.Initializing, CreatedTime: null })
            return false;

        if (await TryReadStatusNow().Vhc() is not { CreatedTime: not null } serviceWord)
            return true;

        _stateStore.AcceptFile(serviceWord);
        return serviceWord.ClientState is ClientState.None or ClientState.Disposed;
    }

    // the service's word, no older than the one the state holds, during a start: the stop's own look takes its end
    private bool IsNotOlderServiceWord(ConnectionInfo serviceInfo)
    {
        return serviceInfo.CreatedTime is { } createdTime && _stateStore.ConnectionInfo.CreatedTime is { } heldTime &&
               createdTime >= heldTime;
    }

    // a connect the service's channel refused, which the TCP channel tells by its socket's error
    private static bool IsChannelRefused(VpnServiceUnreachableException ex)
    {
        return ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused };
    }

    // the status file as it is now, or null where it cannot be read in a moment: a stop throws nothing of its reads
    private async Task<ConnectionInfo?> TryReadStatusNow()
    {
        using var readTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try {
            return await _stateStore.TryRead(readTimeoutCts.Token).Vhc();
        }
        catch (OperationCanceledException) when (readTimeoutCts.IsCancellationRequested) {
            return null;
        }
    }

    // the status's change, told as the manager's
    private void StateStore_StateChanged(object? sender, EventArgs e)
    {
        StateChanged?.Invoke(this, e);
    }

    /// <summary>
    /// Saves options made again from the app's settings, connected or not, for a later start without the app, where a
    /// connect has saved options before (<see cref="IsConfigured"/>); then, where the service is started, sends it at
    /// once the part a session takes live.
    /// </summary>
    /// <param name="serviceOptions">
    /// The options; the saved plan and always-on mark are kept (<see cref="VpnServiceOptionsFile.Update"/>).
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service took them, or they are saved where it is not started.</returns>
    /// <remarks>
    /// A start that is still bringing the service up takes them from the saved options, so a request that cannot reach
    /// the service then is no error.
    /// </remarks>
    /// <exception cref="Exception">The service refused them: its error, as <see cref="ClientExceptionConverter"/> makes it.</exception>
    /// <exception cref="VpnServiceNotReadyException">The service cannot take requests.</exception>
    /// <exception cref="VpnServiceUnreachableException">The service cannot be reached.</exception>
    /// <exception cref="IOException">
    /// The saved options could not be read or written, as where the service still holds the file after 2 seconds.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or a stop (<see cref="TryStop"/>) ended the request.
    /// </exception>
    public async Task Reconfigure(VpnServiceOptions serviceOptions, CancellationToken cancellationToken)
    {
        await _serviceOptionsFile.Update(serviceOptions, cancellationToken).Vhc();
        if (!IsStarted)
            return;

        var clientOptions = serviceOptions.ClientOptions;
        var reconfigureParams = new ClientReconfigureParams {
            DropQuic = clientOptions.DropQuic,
            DropUdp = clientOptions.DropUdp,
            UseTcpForwarding = clientOptions.UseTcpForwarding,
            AllowAnonymousTracker = clientOptions.AllowAnonymousTracker,
            ChannelProtocol = clientOptions.ChannelProtocol,
            UnroutedIpMode = clientOptions.UnroutedIpMode,
            UnsupportedIpV6Mode = clientOptions.UnsupportedIpV6Mode,
            UseKillSwitch = clientOptions.UseKillSwitch,
            ProxyOptions = serviceOptions.ProxyOptions ?? new ProxyOptions()
        };

        try {
            await SendRequest(new ApiReconfigureRequest { Params = reconfigureParams }, cancellationToken).Vhc();
            Reconfigured?.Invoke(this, reconfigureParams);
        }
        catch (Exception ex) when (_startGuard.IsInitializing &&
                                   ex is VpnServiceNotReadyException or VpnServiceUnreachableException) {
            // A starting service whose channel is not open yet (no file, or an ended service's on Windows) reads its
            // options after it opens the channel, so it starts with these, saved above
            VhLogger.Instance.LogDebug(ex, "The VPN service starts with the reconfigure: its channel is not up yet.");
        }
    }

    /// <summary>
    /// Tells the VPN service the app is about to show the ad the session requires, so the session waits for it.
    /// </summary>
    /// <param name="localSessionId">
    /// The session the ad is for (<see cref="SessionInfo.LocalSessionId"/>), which the service refuses the request for
    /// where it is no longer its session; or <see langword="null"/> for the session of the moment.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service took it.</returns>
    /// <exception cref="Exception">The service refused it: its error, as <see cref="ClientExceptionConverter"/> makes it.</exception>
    /// <exception cref="VpnServiceNotReadyException">The service cannot take requests.</exception>
    /// <exception cref="VpnServiceUnreachableException">The service cannot be reached.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or a stop (<see cref="TryStop"/>) ended the request.
    /// </exception>
    public Task SetWaitForAd(string? localSessionId, CancellationToken cancellationToken)
    {
        return SendRequest(new ApiSetWaitForAdRequest { LocalSessionId = localSessionId }, cancellationToken);
    }

    /// <summary>Tells the VPN service the ad the session waits for was shown.</summary>
    /// <param name="localSessionId">
    /// The session the ad is for (<see cref="SessionInfo.LocalSessionId"/>), which the service refuses the request for
    /// where it is no longer its session, or where a rewarded ad's session waits for no ad; or <see langword="null"/>
    /// for the session of the moment.
    /// </param>
    /// <param name="adResult">The ad's result.</param>
    /// <param name="isRewarded">
    /// <see langword="true"/> if it was a rewarded ad, whose data the service sends the server where it has any.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service took it.</returns>
    /// <exception cref="Exception">The service refused it: its error, as <see cref="ClientExceptionConverter"/> makes it.</exception>
    /// <exception cref="VpnServiceNotReadyException">The service cannot take requests.</exception>
    /// <exception cref="VpnServiceUnreachableException">The service cannot be reached.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or a stop (<see cref="TryStop"/>) ended the request.
    /// </exception>
    public Task SetAdOk(string? localSessionId, AdResult adResult, bool isRewarded,
        CancellationToken cancellationToken)
    {
        return SendRequest(
            new ApiSetAdOkRequest {
                AdResult = adResult,
                IsRewarded = isRewarded,
                LocalSessionId = localSessionId
            },
            cancellationToken);
    }

    /// <summary>
    /// Tells the VPN service the ad the session waits for could not be shown on its route: the session moves to its next
    /// route at once, where one is left and <paramref name="tryNextRoute"/> is <see langword="true"/>, which the
    /// connection's info shows once this returns (<see cref="SessionStatus.AdRoute"/>), or else ends its wait.
    /// </summary>
    /// <param name="localSessionId">
    /// The session the ad is for (<see cref="SessionInfo.LocalSessionId"/>), which the service refuses the request for
    /// where it is no longer its session; or <see langword="null"/> for the session of the moment.
    /// </param>
    /// <param name="ex">The error the ad failed with.</param>
    /// <param name="tryNextRoute"><see langword="false"/> for a failure no route helps, as an ad blocker's.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service took it.</returns>
    /// <exception cref="Exception">The service refused it: its error, as <see cref="ClientExceptionConverter"/> makes it.</exception>
    /// <exception cref="VpnServiceNotReadyException">The service cannot take requests.</exception>
    /// <exception cref="VpnServiceUnreachableException">The service cannot be reached.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or a stop (<see cref="TryStop"/>) ended the request.
    /// </exception>
    public Task SetAdFailed(string? localSessionId, Exception ex, bool tryNextRoute,
        CancellationToken cancellationToken)
    {
        return SendRequest(new ApiAdFailedRequest {
            ApiError = ex.ToApiError(),
            TryNextRoute = tryNextRoute,
            LocalSessionId = localSessionId
        }, cancellationToken);
    }

    private async ValueTask UpdateConnectionInfoJob(CancellationToken cancellationToken)
    {
        await RefreshConnectionInfo(false, isStopWait: false, cancellationToken).Vhc();
    }

    /// <summary>Stops following the VPN service, which goes on running until it is stopped.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // The service keeps running. The requests under way end, a stop's disconnect too, which with no time set (iOS)
        // would wait on after the close
        _updateConnectionInfoJob.Dispose();
        _updateConnectionInfoCts.TryCancel();
        _updateConnectionInfoCts.Dispose();
        _requestChannel.Dispose();
    }
}
