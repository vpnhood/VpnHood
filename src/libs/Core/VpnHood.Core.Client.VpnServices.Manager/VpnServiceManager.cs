using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Streams;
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
    private const int VpnServiceUnreachableThreshold = 1; // after this count we stop the service
    private readonly TimeSpan _requestVpnServiceTimeout = TimeSpan.FromSeconds(120).WhenNoDebugger();
    private readonly TimeSpan _startVpnServicePollInterval = TimeSpan.FromMilliseconds(200);

    // how long a started service has to give its first word; a test shortens it
    internal TimeSpan StartVpnServiceTimeout { get; init; } = TimeSpan.FromSeconds(20).WhenNoDebugger();

    // how long a stop waits for a start under way to end, which a caller that stops has canceled; a test shortens it
    internal TimeSpan StartEndWaitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    // how long after the ask a stop waits for an asked service's first word: the start's own time for it, but no
    // debugger's, as the stop's caller waits too; a test shortens it
    internal TimeSpan AskedServiceTimeout { get; init; } = TimeSpan.FromSeconds(20);

    // how much earlier than the ask an asked service's word may say it was made: each process's cached clock
    // (FastDateTime) runs up to a second behind
    private static readonly TimeSpan AskedWordClockMargin = TimeSpan.FromSeconds(2);

    // how late a device may still bring up a service it was asked for: past it, a service that comes up is another
    // start's, the system's own or a person's from the system's switch, and an ask that came to nothing, as one a cancel
    // ended in the device's call before the system had it, is dropped; a test shortens it
    internal TimeSpan AskedServiceLateLimit { get; init; } = TimeSpan.FromMinutes(2);

    // the service's Connected shows this late at most; a second hid a faster start
    private readonly TimeSpan _waitForConnectionPollInterval = TimeSpan.FromMilliseconds(200);
    private bool _disposed;

    // how long the service has to answer a status request, which it does at once, at each of its two tries; a test
    // shortens it
    internal TimeSpan StatusAnswerTimeout { get; init; } = TimeSpan.FromSeconds(5).WhenNoDebugger();

    private readonly TimeSpan _connectionInfoTimeSpan = TimeSpan.FromSeconds(1);
    private readonly IDevice _device;
    private readonly VpnServiceOptionsFile _serviceOptionsFile;
    private readonly VpnServiceStatus _status;
    private DateTime? _connectionInfoRefreshedTime;
    private readonly IMessageClient _messageClient;
    private readonly VpnServiceStartState _startState;
    private int _vpnServiceUnreachableCount;
    private CancellationTokenSource _updateConnectionInfoCts = new();

    // The requests under way, which a stop ends before its disconnect: one that waits for its answer holds the channel
    // the disconnect needs. Each stop makes a new one for the requests after it; an old one is not disposed, as a
    // request that took it may still link to it
    private CancellationTokenSource _requestsCts = new();

    // the manager's life, which every request ends with, a stop's disconnect too
    private readonly CancellationTokenSource _disposeCts = new();
    private ConnectionInfo? _lastConnectionInfo;
    private readonly Job _updateConnectionInfoJob;

    /// <summary>
    /// Occurs when the connection's state, or whether its adapter has started, changes; raised on the thread pool.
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

    // watcherJobRunner: the runner of the background refresh, or null for the shared one that fits its interval; a
    // test's runner may never run it, so no refresh comes in the middle of what the test sets up
    internal VpnServiceManager(IDevice device, TimeSpan? eventWatcherInterval, JobRunner? watcherJobRunner)
    {
        // the device's folders read before the channel is made, the one part here that needs a close: a getter that
        // throws then leaves nothing open
        var configFolder = device.VpnServiceConfigFolder;
        Directory.CreateDirectory(configFolder);
#pragma warning disable CS0618 // Type or member is obsolete
        VpnServiceFolders.MigrateServiceFiles(device.VpnServiceDataFolder, configFolder);
#pragma warning restore CS0618 // Type or member is obsolete
        _serviceOptionsFile = new VpnServiceOptionsFile(configFolder);
        _device = device;
        _messageClient = device.CreateMessageClient();
        _status = new VpnServiceStatus(configFolder);
        _startState = new VpnServiceStartState(_status);

        _updateConnectionInfoJob = new Job(UpdateConnectionInfoJob, new JobOptions {
            Interval = eventWatcherInterval ?? TimeSpan.MaxValue,
            Name = nameof(UpdateConnectionInfoJob),
            DueTime = TimeSpan.Zero
        }, watcherJobRunner);
    }

    /// <summary>
    /// Gets the connection's info as last known; reading it starts a refresh in the background, at most one a second.
    /// </summary>
    public ConnectionInfo ConnectionInfo {
        get {
            _ = TryRefreshConnectionInfo(false, CancellationToken.None);
            return _status.ConnectionInfo;
        }
    }

    /// <summary>
    /// Gets a value indicating whether a start is under way or the connection is started
    /// (<see cref="VpnHood.Core.Client.VpnServices.Abstractions.ConnectionInfo.IsStarted"/>).
    /// </summary>
    public bool IsStarted => _startState.IsInitializing || ConnectionInfo.IsStarted();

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
    /// once the device has started the service, the service has 20 seconds to say it is up; the connect itself has no
    /// time limit here. Under a debugger, both limits become the debugger's timeout, a day by default. With
    /// <see cref="ClientOptions.UseNullCapture"/>, no permission is asked.
    /// </remarks>
    /// <exception cref="VpnServiceTimeoutException">The service did not say it is up in 20 seconds.</exception>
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
        // before the start, in any state: the stop waits for an older start's Disposed, which it writes only while it
        // owns the state, and for an old session's teardown, which Disconnecting shows and IsStarted leaves out
        await TryStop().Vhc();

        await InitializeVpnService(uiContext, serviceOptions, cancellationToken).Vhc();

        // wait for connection or error
        await WaitForConnection(cancellationToken).Vhc();
    }

    // The start owns the state until the service has written its own, or the start has failed
    private async Task InitializeVpnService(IUiContext? uiContext, VpnServiceOptions serviceOptions,
        CancellationToken cancellationToken)
    {
        var clientOptions = serviceOptions.ClientOptions;

        await using var startScope = await _startState.Begin(cancellationToken).Vhc();
        try {
            _vpnServiceUnreachableCount = 0;
            await _updateConnectionInfoCts.TryCancelAsync().Vhc();
            _updateConnectionInfoCts.Dispose();
            _updateConnectionInfoCts = new CancellationTokenSource();

            // save vpn config
            await _serviceOptionsFile.Write(serviceOptions, cancellationToken).Vhc();

            // prepare vpn service
            VhLogger.Instance.LogInformation("Requesting VpnService...");
            if (!clientOptions.UseNullCapture)
                await _device.RequestVpnService(uiContext, _requestVpnServiceTimeout,
                    cancellationToken).Vhc();

            // start vpn service. From the ask on, the service may come up whatever this start's end: a cancel of the
            // ask too, which the device may have passed on. A device that refused it says so, and nothing comes. A
            // cancel that came before asks nothing, so a stop waits for no service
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

            // wait for vpn service to start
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
        return _serviceOptionsFile.Delete(cancellationToken);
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
    /// <exception cref="VpnServiceTimeoutException">The service did not say it is up in 20 seconds.</exception>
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

        // load the last configuration and start the service
        var serviceOptions = await _serviceOptionsFile.TryRead(cancellationToken).Vhc() ??
                             throw new InvalidOperationException("There is no previous VPN configuration to start from.");
        await Start(uiContext, serviceOptions, cancellationToken).Vhc();
    }


    private async Task WaitForVpnService(CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogInformation("Waiting for VpnService to start...");
        using var timeoutCts = new CancellationTokenSource(StartVpnServiceTimeout);

        try {
            using var localCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            // directly read file because UpdateConnection will set the state to disposed if it could not connect to the service
            // UpdateConnection will fail due to it cancellation 
            var connectionInfo = await _status.TryRead(localCts.Token).Vhc();

            // wait for vpn service to start
            while (connectionInfo == null ||
                   connectionInfo.ClientState is ClientState.None or ClientState.Initializing) {
                await Task.Delay(_startVpnServicePollInterval, localCts.Token).Vhc();
                connectionInfo = await _status.TryRead(localCts.Token).Vhc();
            }

            _status.ConnectionInfo = connectionInfo;
            VhLogger.Instance.LogInformation(
                "VpnService has started. ConnectionState: {ConnectionState}",
                connectionInfo.ClientState);
        }
        catch (Exception ex) when (timeoutCts.IsCancellationRequested) {
            var serviceTimeoutException = new VpnServiceTimeoutException(
                $"Could not start the VpnService in {StartVpnServiceTimeout.TotalSeconds} seconds.", ex) {
                TimeoutDuration = StartVpnServiceTimeout
            };
            throw serviceTimeoutException;
        }
    }

    private async Task WaitForConnection(CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogInformation("Waiting for VpnService to establish a connection ...");
        while (true) {
            // refresh and wait for the result; the ConnectionInfo property refreshes in fire-and-forget
            // fashion and may return a stale state for an extra poll cycle
            var connectionInfo = await TryRefreshConnectionInfo(force: true, cancellationToken).Vhc();

            // check for error
            if (connectionInfo.Error != null)
                throw ClientExceptionConverter.ApiErrorToException(connectionInfo.Error) ??
                      connectionInfo.Error.ToException();

            // the service ended with no error: the service's own end, as one after the connect is; the app
            // may have shown Connected before this poll saw it
            if (connectionInfo.ClientState is ClientState.Disposed or ClientState.Disconnecting)
                throw new VpnServiceException("VpnService could not establish any connection.");

            if (connectionInfo.ClientState == ClientState.Connected)
                break;

            // Throw immediately if cancellation is already requested
            cancellationToken.ThrowIfCancellationRequested();

            // wait for a while before checking the state again
            try {
                await Task.Delay(_waitForConnectionPollInterval, cancellationToken).Vhc();
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested) {
                // continue to check the state again as ThrowIfCancellationRequested will throw after checking the state
                // It helps test with short timeout process the connection established event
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
    /// seconds, its info becomes <see cref="ClientState.Disposed"/>, or <see cref="ClientState.None"/> while a stop runs;
    /// any other failure is logged, and the last info stays.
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
            return _status.ConnectionInfo;
        }
    }

    private readonly AsyncLock _connectionInfoLock = new();

    // isStopWait: a look of a stop's wait for the end, after its disconnect, the one look whose service it cannot reach
    // has ended; a look before the stop, as a poll it found under way, may have failed for a moment
    private async Task<ConnectionInfo> RefreshConnectionInfo(bool force, bool isStopWait,
        CancellationToken cancellationToken)
    {
        if (_disposed)
            return _status.ConnectionInfo;

        // if it is locked, we are already updating the connection info
        if (!force && _connectionInfoLock.IsLocked)
            return _status.ConnectionInfo;

        // build a new token source to cancel the previous request
        using var updateCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _updateConnectionInfoCts.Token);
        using var scopeLock = await _connectionInfoLock.LockAsync(updateCts.Token).Vhc();

        // read from cache if not expired
        if (!force && FastDateTime.UtcNow - _connectionInfoRefreshedTime < _connectionInfoTimeSpan)
            return _status.ConnectionInfo;

        // A start owns the state until the service has written its own, which the service may do long before the start
        // ends: Windows' VPN plug-in dial returns only once the channel is up, its session finding and connecting to the
        // server meanwhile. The start wrote Initializing to the file, so a state of a service at work there is this
        // service's; a Disposed may be an older one's, should the start's write have failed, and is left to the start's
        // end. No request: a failed one would end the start's state.
        if (_startState.IsInitializing) {
            if (await _status.TryRead(cancellationToken).Vhc() is { } serviceInfo &&
                (serviceInfo.ClientState is not (ClientState.None or ClientState.Initializing or ClientState.Disposed) ||
                 isStopWait && IsNotOlderServiceWord(serviceInfo))) {
                _status.ConnectionInfo = serviceInfo;
                CheckForEvents();
            }

            _connectionInfoRefreshedTime = FastDateTime.UtcNow;
            return _status.ConnectionInfo;
        }

        // update from file to make sure there is no error
        // VpnClient always update the file when ConnectionState changes
        // Should send request if service is in initializing state, because SendRequest will set the state to disposed if failed
        var fileInfo = await _status.TryRead(cancellationToken).Vhc();
        _status.ConnectionInfo = fileInfo ?? _status.ConnectionInfo;
        _connectionInfoRefreshedTime = FastDateTime.UtcNow;
        if (fileInfo != null)
            StopLateAskedService(fileInfo);
        if (_startState.IsInitializing || _status.ConnectionInfo.Error != null || !_status.ConnectionInfo.IsStarted()) {
            CheckForEvents();
            return _status.ConnectionInfo;
        }

        // connect to the server and get the connection info
        try {
            await SendGetConnectionInfo(updateCts.Token).Vhc();
            _vpnServiceUnreachableCount = 0; // reset the count if we successfully get the connection info
        }
        catch (Exception ex) when (_updateConnectionInfoCts.IsCancellationRequested) {
            // it is a dead request from previous session
            VhLogger.Instance.LogWarning(ex, "Previous UpdateConnection Info has been ignored due to the new service.");
        }
        catch (Exception) when (_startState.IsInitializing) {
            throw; // initializing state, discard any log or setting new connection info
        }
        catch (VpnServiceNotReadyException ex) when (_stopLock.IsLocked && !isStopWait) {
            // a look the stop did not make, as one whose channel file could not be read for a moment: the stop's own
            // looks decide the end
            VhLogger.Instance.LogDebug(ex, "A status request found the service not ready while a stop is under way.");
        }
        catch (VpnServiceNotReadyException ex) {
            if (_status.ConnectionInfo.ClientState != ClientState.Disposed) {
                VhLogger.Instance.LogDebug(ex, "Could not update connection info.");
                await _status.Set(ClientState.Disposed, _status.ConnectionInfo.Error?.ToException()).Vhc();
            }
        }
        catch (VpnServiceUnreachableException) when (isStopWait) {
            // the stop's own look, after its disconnect: a service it cannot reach has ended
            await _status.Set(ClientState.None, ex: null).Vhc();
        }
        catch (VpnServiceUnreachableException ex) when (_stopLock.IsLocked) {
            // a look the stop did not make, whose failure tells nothing of its disconnect: its own looks decide the end
            VhLogger.Instance.LogDebug(ex, "A status request failed while a stop is under way.");
        }
        catch (OperationCanceledException ex) when (_stopLock.IsLocked && !cancellationToken.IsCancellationRequested) {
            // a stop ended it, as it ends each request under way before its disconnect: no word of the service's state
            VhLogger.Instance.LogDebug(ex, "A stop ended a status request.");
        }
        catch (VpnServiceUnreachableException ex) {
            VhLogger.Instance.LogError(ex, "VpnService is unreachable.");

            // increment the count to stop the service if it is unreachable for too long
            _vpnServiceUnreachableCount++;

            // update connection info and set error
            if (_vpnServiceUnreachableCount == VpnServiceUnreachableThreshold)
                await _status.Set(ClientState.Disposed, ex).Vhc();

            // report it first time
            if (_vpnServiceUnreachableCount == 1)
                VhLogger.Instance.LogError(ex, "Could not update connection info.");
        }
        catch (Exception ex) {
            _vpnServiceUnreachableCount = 0; // reset the count if it is not VpnServiceUnreachableException
            VhLogger.Instance.LogError(ex, "Could not update connection info.");
        }

        CheckForEvents();
        _connectionInfoRefreshedTime = FastDateTime.UtcNow;
        return _status.ConnectionInfo;
    }

    // The service a start asked for, whose word came after the stop's wait for it, or with no stop since the start
    // ended before it: stopped, as that stop would have, unless it ended by itself; one still tearing down is left to
    // end. Not a word older than the ask, an earlier service's left in the file, by more than the two processes' cached
    // clocks may differ. Under the refresh's lock; the stop runs beside it, as its own looks take that lock
    private void StopLateAskedService(ConnectionInfo serviceInfo)
    {
        if (_startState.IsInitializing || _startState.ServiceAskedTime is not { } serviceAskedTime)
            return;

        if (FastDateTime.UtcNow - serviceAskedTime > AskedServiceLateLimit) {
            _startState.CloseServiceAsk(serviceAskedTime);
            return;
        }

        if (serviceInfo.CreatedTime is not { } createdTime || createdTime < serviceAskedTime - AskedWordClockMargin ||
            _stopLock.IsLocked)
            return;

        if (serviceInfo.ClientState is ClientState.None or ClientState.Disposed)
            _startState.CloseServiceAsk(serviceAskedTime);
        else if (serviceInfo.IsStarted())
            _ = Task.Run(() => TryStopLateAskedService(serviceAskedTime), CancellationToken.None);
    }

    // At the stop's turn, where the ask is still the one whose service was seen and no start has begun: a newer start
    // that began meanwhile has closed it, or made one of its own, and its service is its own
    private async Task TryStopLateAskedService(DateTime serviceAskedTime)
    {
        using var scopeLock = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        if (_startState.IsInitializing || _startState.ServiceAskedTime != serviceAskedTime)
            return;

        VhLogger.Instance.LogInformation("The VpnService a start asked for came up after the start. Stopping it...");
        _startState.CloseServiceAsk(serviceAskedTime);
        await StopUnderLock(timeout: null).Vhc();
    }

    // A status request changes nothing in the service, so one that failed goes once more, as one failure shows the
    // service gone: its connection failed, maybe after the service took it, which the message client sends no request
    // again for; or its answer did not come in time, as one Android lost, or one that came late for an app frozen
    // meanwhile, whose timer ran out at the thaw beside the answer. A dead service fails the request at once. Each
    // answer has a time of its own, as nobody waits for the poll, whose answer that never came held its locks, froze
    // the state shown and kept a disconnect from being sent
    private async Task SendGetConnectionInfo(CancellationToken cancellationToken)
    {
        // both tries are the requests a stop finds under way, so a stop that ended the first ends the second too
        var requestsToken = _requestsCts.Token;
        try {
            await SendRequest<object>(new ApiGetConnectionInfoRequest(), StatusAnswerTimeout, cancellationToken,
                requestsToken).Vhc();
        }
        catch (VpnServiceUnreachableException ex) when (!cancellationToken.IsCancellationRequested &&
                                                         !requestsToken.IsCancellationRequested) {
            VhLogger.Instance.LogDebug(ex, "VpnService did not answer a status request. Asking once more...");
            await SendRequest<object>(new ApiGetConnectionInfoRequest(), StatusAnswerTimeout, cancellationToken,
                requestsToken).Vhc();
        }
    }

    private Task SendRequest(IApiRequest request, CancellationToken cancellationToken)
    {
        return SendRequest<object>(request, cancellationToken);
    }

    private Task<T?> SendRequest<T>(IApiRequest request, CancellationToken cancellationToken)
    {
        return SendRequest<T>(request, answerTimeout: Timeout.InfiniteTimeSpan, cancellationToken);
    }

    private Task<T?> SendRequest<T>(IApiRequest request, TimeSpan answerTimeout, CancellationToken cancellationToken)
    {
        return SendRequest<T>(request, answerTimeout, cancellationToken, _requestsCts.Token);
    }

    // requestsToken: the stop's end of the requests under way, which the request is one of; none for the stop's own
    private async Task<T?> SendRequest<T>(IApiRequest request, TimeSpan answerTimeout,
        CancellationToken cancellationToken, CancellationToken requestsToken)
    {
        var response = await SendRequestCore<T>(request, answerTimeout, cancellationToken, requestsToken).Vhc();

        // the answer's info where it is no older than the one held. The manager's own, as a start's Initializing, has no
        // time, so an answer never replaces it: during a start it may be an older service's; the status file does
        if (response.ConnectionInfo.CreatedTime >= _status.ConnectionInfo.CreatedTime) {
            _status.ConnectionInfo = response.ConnectionInfo;
            _connectionInfoRefreshedTime = FastDateTime.UtcNow;
        }

        // convert to error. 
        if (response.ApiError != null) {
            throw ClientExceptionConverter.ApiErrorToException(response.ApiError) ?? response.ApiError.ToException();
        }

        return response.Result;
    }

    private readonly AsyncLock _sendRequestLock = new();

    // answerTimeout: the answer's time from its send, not counting the wait for the request before it. A stop ends the
    // request, wherever it is, and so does the manager's close
    private async Task<ApiResponse<T>> SendRequestCore<T>(IApiRequest request, TimeSpan answerTimeout,
        CancellationToken cancellationToken, CancellationToken requestsToken)
    {
        using var requestCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestsToken, _disposeCts.Token);

        // we have only one message client, so we need to lock it
        // VpnService should not have long-running requests, so it is ok to lock it
        using var scopeLock = await _sendRequestLock.LockAsync(requestCts.Token).Vhc();

        // a state with an error takes no request, but a stop's disconnect, which a service still up must get: a
        // session's Disconnecting carries its error, and a live state a stop's reason
        var connectionInfo = _status.ConnectionInfo;
        if (connectionInfo.Error != null && request is not ApiDisconnectRequest)
            throw new VpnServiceNotReadyException("VpnService is not ready.");

        // build the request blob: [len][requestType][len][requestBody] (StreamUtils framing)
        using var requestStream = new MemoryStream();
        await StreamUtils.WriteObjectAsync(requestStream, request.GetType().Name, requestCts.Token).Vhc();
        await StreamUtils.WriteObjectAsync(requestStream, request, requestCts.Token).Vhc();

        // send via the transport; connection reuse and reconnection are handled by the message client
        var responseBuffer = await SendMessage(requestStream.ToArray(), answerTimeout, requestCts.Token).Vhc();

        // the response is raw ApiResponse JSON bytes (no framing)
        return JsonSerializer.Deserialize<ApiResponse<T>>(responseBuffer.Span)
               ?? throw new VpnServiceUnreachableException("VpnService returned an empty response.");
    }

    // One not answered in its time reads as unreachable, with a TimeoutException inside. One that fails as it is ended,
    // as by a connection its end cut, reads as ended, not as the service gone, which a stop would take for its end
    private async Task<Memory<byte>> SendMessage(Memory<byte> request, TimeSpan answerTimeout,
        CancellationToken cancellationToken)
    {
        using var answerTimeoutCts = new CancellationTokenSource(answerTimeout);
        using var answerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, answerTimeoutCts.Token);
        try {
            return await _messageClient.SendAsync(request, answerCts.Token).Vhc();
        }
        catch (OperationCanceledException ex) when (answerTimeoutCts.IsCancellationRequested &&
                                                    !cancellationToken.IsCancellationRequested) {
            throw new VpnServiceUnreachableException(
                $"VpnService did not answer in {answerTimeout.TotalSeconds} seconds.",
                new TimeoutException(ex.Message, ex));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cancellationToken.IsCancellationRequested) {
            throw new OperationCanceledException("The request was ended as it failed.", ex, cancellationToken);
        }
    }

    /// <summary>Gets a value indicating whether a stop is under way.</summary>
    public bool IsStopping => _stopLock.IsLocked;
    private readonly AsyncLock _stopLock = new();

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
    /// be reached, or has said no word yet; otherwise, <see langword="false"/>, which it logs.
    /// </returns>
    /// <remarks>
    /// It throws only for a bad timeout, and a second call while one runs waits for it. The requests under way end
    /// first, and the ones that come until the disconnect is sent, as one may hold the channel to the service past the
    /// request's time. The wait's 5 seconds start once the request has ended, also where the request used up its whole
    /// time. A start under way ends first, as its caller cancels it, for up to 5 seconds; one that goes on beside the
    /// stop, its service silent so far, leaves nothing to stop. After a start that ended before the service said it is
    /// up, as a canceled one, the service the device was asked for may still come up and connect: the stop first waits
    /// for its word, up to the start's 20 seconds from the ask, and then disconnects it; one that comes up later still
    /// is stopped once the manager reads its word, within 2 minutes of the ask: a word the manager reads later, as after
    /// the app slept, is taken for another start's, as a person's from the system's switch, which a word within them
    /// may be too.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeout"/> is negative, other than infinite, or too long.
    /// </exception>
    public async Task<bool> TryStop(TimeSpan? timeout = null)
    {
        // Initialize cll this method, so it must be finished to make sure the service is not interrupted
        using var scopeLock = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        return await StopUnderLock(timeout).Vhc();
    }

    private async Task<bool> StopUnderLock(TimeSpan? timeout)
    {
        // A start under way ends first, as its caller has canceled it, a disconnect does: its end tells whether it
        // asked the device for the service. One that does not end soon goes on beside the stop
        try {
            await _startState.CurrentEnd.WaitAsync(StartEndWaitTimeout).Vhc();
        }
        catch (TimeoutException) {
            VhLogger.Instance.LogDebug("A start of the VpnService goes on beside its stop.");
        }

        // A start that ended before the service's first word, a canceled one say, left its own Disposed, and the
        // service it asked the device for may still come up and connect: the stop waits for its word, within the
        // start's time for it, and tells it as any service started. Where the word does not come, the ask stays,
        // and the refresh that reads a later word stops that service
        if (_startState.ServiceAskedTime is { } serviceAskedTime && await WaitForAskedService(serviceAskedTime).Vhc())
            _startState.CloseServiceAsk(serviceAskedTime);

        // stop the service. Disconnecting does NOT count as stopped: the client is still closing its
        // session and releasing its resources (filter dbs, adapter) until it reaches a terminal state
        var connectionInfo = ConnectionInfo;
        if (connectionInfo.ClientState is ClientState.None or ClientState.Disposed ||
            await IsServiceSilentOrEndedBesideStart(connectionInfo).Vhc())
            return true;

        using var stopTimeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));

        // The disconnect is sent once the requests under way have let the channel go, and no request that comes before
        // it takes the channel: a status request answered late, within its time, or one whose answer Android lost,
        // held it past the request's time. The disconnect is no request a stop ends
        var requestsCts = _requestsCts;
        try {
            await requestsCts.TryCancelAsync().Vhc();
            VhLogger.Instance.LogDebug("Sending disconnect request...");
            await SendRequest<object>(new ApiDisconnectRequest(), Timeout.InfiniteTimeSpan, stopTimeoutCts.Token,
                CancellationToken.None).Vhc();
        }
        catch (Exception ex) when (ex is VpnServiceNotReadyException { InnerException: null } ||
                                   ex is VpnServiceUnreachableException unreachable && IsChannelRefused(unreachable)) {
            // The service's channel is gone or refuses the connect: the service has ended, as one that died in its
            // teardown, whose Disconnecting stays in the file, which no look would see change. Each channel tells a
            // gone service so: Android's, iOS's and the Store edition's end, TCP's file missing. Not a failed read of
            // that file, nor a connection cut after its request, which a service may have taken, and whose end the
            // wait below reads
            VhLogger.Instance.LogDebug(ex, "The VpnService's channel is gone, so it has ended.");
            await SetEndedByLostChannel().Vhc();
            return true;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not send disconnect request. ClientState: {ClientState}",
                ConnectionInfo.ClientState);
        }
        finally {
            // the requests after the disconnect go again, the wait's below first; none after the manager's close
            if (!_disposed)
                _requestsCts = new CancellationTokenSource();
        }

        // wait for the service to reach a terminal state; the VpnServiceHost publishes Disposed after the
        // client has fully released its resources. Returning on Disconnecting would let the next connect
        // race the teardown (e.g. rebuild a split-ip db still held open by the disposing client).
        // a deadline of its own: the request may have used up its own, where the service did not answer in time
        VhLogger.Instance.LogDebug("Waiting for VpnService to stop.");
        using var waitTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            while (ConnectionInfo.ClientState is not (ClientState.None or ClientState.Disposed)) {
                // the manager's close, which the app's quick close may run while its graceful one waits here,
                // ends the wait: nothing refreshes the state after it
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

    // Until the asked service's first word, which the manager's own never is, as they carry no time, nor an earlier
    // service's left in the file, or the start's time for it from the ask; the manager's close ends the wait. Whether the
    // word came
    private async Task<bool> WaitForAskedService(DateTime serviceAskedTime)
    {
        VhLogger.Instance.LogDebug("Waiting for the VpnService a start asked for, to stop it.");

        // the deadline ends a read under way too
        var deadline = serviceAskedTime + AskedServiceTimeout;
        var remaining = deadline - FastDateTime.UtcNow;
        using var deadlineCts = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        try {
            while (!_disposed && FastDateTime.UtcNow < deadline) {
                if (await _status.TryRead(deadlineCts.Token).Vhc() is { CreatedTime: { } createdTime } serviceInfo &&
                    createdTime >= serviceAskedTime - AskedWordClockMargin) {
                    _status.ConnectionInfo = serviceInfo;
                    return true;
                }

                await Task.Delay(_startVpnServicePollInterval, deadlineCts.Token).Vhc();
            }
        }
        catch (OperationCanceledException) when (deadlineCts.IsCancellationRequested) {
            // the deadline
        }

        return false;
    }

    // A start that goes on beside the stop: the state is the start's own Initializing until the service's word, its
    // first Initializing say, which the start's looks leave aside, so the stop reads the file itself. No word: nothing is
    // up yet, and the start's end keeps its ask, should it ask the device. A word: the stop takes it, so the service's
    // answer and its end, which its own looks then take, replace it
    private async Task<bool> IsServiceSilentOrEndedBesideStart(ConnectionInfo connectionInfo)
    {
        if (!_startState.IsInitializing ||
            connectionInfo is not { ClientState: ClientState.Initializing, CreatedTime: null })
            return false;

        if (await TryReadStatusNow().Vhc() is not { CreatedTime: not null } serviceWord)
            return true;

        _status.ConnectionInfo = serviceWord;
        return serviceWord.ClientState is ClientState.None or ClientState.Disposed;
    }

    // the service's word, no older than the one the state holds, during a start: the stop's own look takes its end
    private bool IsNotOlderServiceWord(ConnectionInfo serviceInfo)
    {
        return serviceInfo.CreatedTime is { } createdTime && _status.ConnectionInfo.CreatedTime is { } heldTime &&
               createdTime >= heldTime;
    }

    // a connect the service's channel refused, which the TCP channel tells by its socket's error
    private static bool IsChannelRefused(VpnServiceUnreachableException ex)
    {
        return ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused };
    }

    // the service's own last word where it ended so, a revoke's reason say; else None, as a stop's look writes
    private async Task SetEndedByLostChannel()
    {
        if (await TryReadStatusNow().Vhc() is
            { CreatedTime: not null, ClientState: ClientState.None or ClientState.Disposed } endWord)
            _status.ConnectionInfo = endWord;
        else
            await _status.Set(ClientState.None, ex: null).Vhc();
    }

    // the status file as it is now, or null where it cannot be read in a moment: a stop throws nothing of its reads
    private async Task<ConnectionInfo?> TryReadStatusNow()
    {
        using var readTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try {
            return await _status.TryRead(readTimeoutCts.Token).Vhc();
        }
        catch (OperationCanceledException) when (readTimeoutCts.IsCancellationRequested) {
            return null;
        }
    }

    private void CheckForEvents()
    {
        var connectionInfo = _status.ConnectionInfo;
        
        // check if the state has changed
        // an ad that moved to its next route keeps the state: the app shows it again from that route's networks
        if (_lastConnectionInfo?.ClientState != connectionInfo.ClientState ||
            _lastConnectionInfo.SessionStatus?.IsAdapterStarted != connectionInfo.SessionStatus?.IsAdapterStarted ||
            _lastConnectionInfo.SessionStatus?.AdRoute != connectionInfo.SessionStatus?.AdRoute) {
            VhLogger.Instance.LogDebug("The VpnService state has been changed. {OldSate} => {NewState}",
                _lastConnectionInfo?.ClientState, connectionInfo.ClientState);

            Task.Run(() => StateChanged?.Invoke(this, EventArgs.Empty), CancellationToken.None);
        }

        _lastConnectionInfo = connectionInfo;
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
        catch (Exception ex) when (_startState.IsInitializing &&
                                   ex is VpnServiceNotReadyException or VpnServiceUnreachableException) {
            // A start still bringing its service up, whose channel is not open yet: no file, or an ended
            // service's, which a VPN host its service's job ended leaves (Windows). The service reads its
            // options after it opens the channel, so it starts with these, saved above.
            VhLogger.Instance.LogDebug(ex, "The VPN service starts with the reconfigure: its channel is not up yet.");
        }
    }

    /// <summary>
    /// Tells the VPN service the app is about to show the ad the session requires, so the session waits for it.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the service took it.</returns>
    /// <exception cref="Exception">The service refused it: its error, as <see cref="ClientExceptionConverter"/> makes it.</exception>
    /// <exception cref="VpnServiceNotReadyException">The service cannot take requests.</exception>
    /// <exception cref="VpnServiceUnreachableException">The service cannot be reached.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or a stop (<see cref="TryStop"/>) ended the request.
    /// </exception>
    public Task SetWaitForAd(CancellationToken cancellationToken)
    {
        return SendRequest(new ApiSetWaitForAdRequest(), cancellationToken);
    }

    /// <summary>Tells the VPN service the ad the session waits for was shown.</summary>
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
    public Task SetAdOk(AdResult adResult, bool isRewarded, CancellationToken cancellationToken)
    {
        return SendRequest(
            new ApiSetAdOkRequest {
                AdResult = adResult,
                IsRewarded = isRewarded
            },
            cancellationToken);
    }

    /// <summary>
    /// Tells the VPN service the ad the session waits for could not be shown on its route: the session moves to its next
    /// route at once, where one is left and <paramref name="tryNextRoute"/> is <see langword="true"/>, which the
    /// connection's info shows once this returns (<see cref="SessionStatus.AdRoute"/>), or else ends its wait.
    /// </summary>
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
    public Task SetAdFailed(Exception ex, bool tryNextRoute, CancellationToken cancellationToken)
    {
        return SendRequest(new ApiAdFailedRequest {
            ApiError = ex.ToApiError(),
            TryNextRoute = tryNextRoute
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

        // do not stop the service, lets service keep running until user explicitly stop it. The requests under way end, a
        // stop's disconnect too, as one whose caller set no time, as on iOS, would wait on after the close
        _updateConnectionInfoJob.Dispose();
        _updateConnectionInfoCts.TryCancel();
        _updateConnectionInfoCts.Dispose();
        _disposeCts.TryCancel();
        _disposeCts.Dispose();
        _messageClient.Dispose();
    }
}