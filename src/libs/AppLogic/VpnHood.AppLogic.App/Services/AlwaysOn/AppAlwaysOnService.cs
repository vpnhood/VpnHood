using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using ClientState = VpnHood.Core.Client.Abstractions.ClientState;

namespace VpnHood.AppLogic.App.Services.AlwaysOn;

// Always on where the app keeps it itself (AlwaysOnSupport.App: a desktop's service, which starts at
// boot). It connects at the app's start, before anyone signs in, and sorts why a session ended, whichever
// connect began it: a failure to reach a working server, or a VPN adapter that stopped on its own, is tried
// again after a pause that grows, and anything else stops it - a refused key, a used-up quota, a plan that
// does not allow it, an error nobody thought of - and so does a person's disconnect. A stop by an error stands
// until a person connects, the plan changes or the service restarts. A person's disconnect stands across the
// service's restarts too, an update's say, until a person connects or the device boots again
// (AppPersistState.PersonDisconnectBootId). A revoke, another app taking the tunnel, stands across a boot as well
// (AppPersistState.IsVpnServiceRevoked), or two apps with always on would take the tunnel from each other in turn.
// Its own connect gives way to anything that came after it chose to connect, so it never undoes a person's
// connect or disconnect.
internal sealed class AppAlwaysOnService : IDisposable
{
    private static readonly TimeSpan MaxRetryPause = TimeSpan.FromDays(49); // under Task.Delay's most, 49.7 days
    private readonly VpnHoodApp _app;
    private readonly AppAlwaysOnOptions _options;
    private readonly TimeSpan[] _retryPauses; // the head's, as they were at the start
    private readonly AppPersistState _persistState;
    private readonly string? _bootId; // the device's boot, null where it is not known
    private readonly Lock _lock = new();
    private CancellationTokenSource _retryCts = new();
    private int _connectNumber; // the latest connect's, whichever began it
    private bool _isConnecting; // the latest connect has not ended
    private Plan? _connectPlan; // the plan the latest connect tries
    private DateTime? _sessionTime; // when the latest connect's session came up, until its end is sorted
    private int _retryCount;
    private AlwaysOnStatus _status = AlwaysOnStatus.On;
    private DateTime? _retryTime;
    private ApiError? _error;
    private Plan? _stoppedPlan;
    private int _startDecisionNumber; // one more at each connect, person's disconnect, switch-off and close
    private Task _startDecision = Task.CompletedTask; // the start's decision, which may wait for a teardown
    private bool _disposed;

    // throws ArgumentException for no pauses, or a negative one, which a retry would meet only at its first failure
    public AppAlwaysOnService(VpnHoodApp app, AppAlwaysOnOptions options, AppPersistState persistState, string? bootId)
    {
        _retryPauses = [.. options.RetryPauses];
        ValidateRetryPauses(_retryPauses);
        _app = app;
        _options = options;
        _persistState = persistState;
        _bootId = bootId;
        app.VpnProfileService.Changed += VpnProfileService_Changed;
    }

    // At least one pause, none negative and none past the longest a delay takes (Task.Delay's), which a retry would
    // meet only at its first failure
    public static void ValidateRetryPauses(IReadOnlyList<TimeSpan> retryPauses)
    {
        if (retryPauses.Count == 0 || retryPauses.Any(x => x < TimeSpan.Zero || x > MaxRetryPause))
            throw new ArgumentException(
                $"{nameof(AppAlwaysOnOptions.RetryPauses)} must hold at least one pause, none negative and none " +
                $"longer than {MaxRetryPause.TotalDays:0} days.", nameof(retryPauses));
    }

    private bool IsSupported => _app.Descriptor.AlwaysOnSupport == AlwaysOnSupport.App;
    private bool IsOn => IsSupported && _app.UserSettings.AlwaysOn;

    public AlwaysOnState? State {
        get {
            if (!IsSupported)
                return null;

            lock (_lock) {
                var isOn = IsOn;
                return new AlwaysOnState {
                    Status = isOn ? _status : AlwaysOnStatus.Off,
                    RetryTime = isOn ? _retryTime : null,
                    Error = isOn ? _error : null
                };
            }
        }
    }

    // The app's start: connect, unless an earlier stop stands. The VPN service's last word comes first: a revoke whose end
    // came after the app before this one had closed was never seen, and stands all the same. A teardown still under
    // way, the one before this app's, or a status the manager could not read, which it holds as one, is resolved first
    public void Start(ConnectionInfo lastWord)
    {
        lock (_lock) {
            NoteRevoke(lastWord);
            if (!IsOn || _disposed)
                return;

            if (StopForEarlierStop())
                return;

            if (lastWord.ClientState is ClientState.Disconnecting) {
                // on the thread pool, as the manager's stop goes on its own locks, not under this one
                VhLogger.Instance.LogInformation("Always on waits for the VPN service's teardown to end.");
                var decisionNumber = _startDecisionNumber;
                _startDecision = Task.Run(() => DecideAfterTeardown(decisionNumber));
                return;
            }
        }

        VhLogger.Instance.LogInformation("Always on connects at the start.");
        _ = Connect(CancellationToken.None);
    }

    // for tests: whether the start's decision waits for the teardown it found, its pause after a stop that did not end
    // it included
    internal bool IsStartWaiting {
        get {
            lock (_lock)
                return !_startDecision.IsCompleted;
        }
    }

    // The start's one decision once the manager has resolved the teardown it found, by its own bounded stop, a dead
    // service's by its lost channel, from the word that results: a revoke stands. The stop takes the app's connect and
    // disconnect turn, and only while the decision is still the start's: a connect, a person's disconnect, the switch
    // turned off or the app's close has taken it over, and the session that came after it is not stopped. A teardown
    // the stop could not resolve fails as a connect's would, visibly, and after the pause the same decision is made
    // again, as the end may come meanwhile, with a revoke
    private async Task DecideAfterTeardown(int decisionNumber)
    {
        await _options.StartDecisionGate.Vhc();
        var endWord = await TryResolveTeardown(decisionNumber).Vhc();
        lock (_lock) {
            if (decisionNumber != _startDecisionNumber || !IsOn || _disposed)
                return;

            if (endWord == null) {
                var pause = BeginWait(
                    new TimeoutException("The VPN service's last session did not end in time.").ToApiError());

                _startDecision = DecideAgainAfter(pause, decisionNumber, _retryCts.Token);
                return;
            }

            NoteRevoke(endWord);
            if (StopForEarlierStop())
                return;
        }

        VhLogger.Instance.LogInformation("Always on connects once the VPN service's teardown has ended.");
        _ = Connect(CancellationToken.None);
    }

    // The stop of the teardown the start found, in the app's connect and disconnect turn and only while the decision is
    // still the start's: the word that results, or null where the stop did not end the teardown, failed, or was not
    // made
    private async Task<ConnectionInfo?> TryResolveTeardown(int decisionNumber)
    {
        try {
            using var turn = await _app.LockConnectionTurn().Vhc();
            return IsStartDecisionCurrent(decisionNumber) ? await _app.ResolveServiceTeardown().Vhc() : null;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not resolve the VPN service's teardown.");
            return null;
        }
    }

    // whether the start's decision numbered so is still the start's: a connect, a person's disconnect, the switch
    // turned off or the app's close takes it over
    private bool IsStartDecisionCurrent(int decisionNumber)
    {
        lock (_lock)
            return decisionNumber == _startDecisionNumber && IsOn && !_disposed;
    }

    // The start's decision made again after its pause. A connect, a disconnect or the switch turned off since cancels
    // it, and one that comes after the pause takes the decision over. It yields as RetryAfter does
    private async Task DecideAgainAfter(TimeSpan pause, int decisionNumber, CancellationToken cancellationToken)
    {
        try {
            await Task.Delay(pause, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        catch (OperationCanceledException) {
            return;
        }

        await DecideAfterTeardown(decisionNumber).Vhc();
    }

    // A connect begins, a person's or always on's own, with the profile it was given or the current one; the
    // number is EndConnect's. How an older one ends is no longer sorted, and a person's ends whatever stopped
    // always on, the revoke too. Always on's own gives way (null) to what came after it chose to connect - a
    // person's disconnect, the switch turned off - and takes over no connect and no session.
    public int? BeginConnect(bool isAlwaysOn, Guid? vpnProfileId)
    {
        lock (_lock) {
            if (isAlwaysOn && (!IsOn || _disposed || _status == AlwaysOnStatus.Stopped || _isConnecting ||
                               _sessionTime != null)) {
                VhLogger.Instance.LogInformation("Always on's connect gives way to what came after it.");
                return null;
            }

            _connectNumber++;
            _startDecisionNumber++;
            _isConnecting = true;
            _connectPlan = IsSupported ? GetPlan(vpnProfileId) : null;
            _sessionTime = null;
            CancelRetry();
            _status = AlwaysOnStatus.On;
            _retryTime = null;
            _error = null;
            if (!isAlwaysOn) {
                _stoppedPlan = null;
                _retryCount = 0;
                if (IsSupported) {
                    SavePersonDisconnect(null);
                    _persistState.IsVpnServiceRevoked = false;
                    _persistState.VpnServiceRevokeClearedTime = DateTime.UtcNow; // the service's stamps lag behind it
                }
            }

            return _connectNumber;
        }
    }

    // How the connect BeginConnect numbered ended: its session is up, or it failed. The app's own cancel is
    // the canceller's to sort: a person's disconnect stops always on itself, and a newer connect ends its own
    // way; a caller that gave up on its connect is sorted as a failure. lastWord: the VPN service's, once the failed
    // connect's disconnect is over, whose revoke outranks the connect's own failure: a session the app showed
    // before its connect ended may have ended for the server's loss while another app took the tunnel, which only
    // the end carries.
    public void EndConnect(int connectNumber, Exception? exception, ConnectionInfo lastWord)
    {
        lock (_lock) {
            if (connectNumber != _connectNumber)
                return;

            _isConnecting = false;
            if (exception is null) {
                _sessionTime = FastDateTime.UtcNow;
                return;
            }

            if (exception is not UserCanceledException)
                Sort(FindRevoke(lastWord) ?? exception.ToApiError(), sessionWasUp: false);
        }
    }

    // The latest connect's session ended outside a connect and a disconnect: by itself (the server's end,
    // the network's, a revoke), or by the app over an ad it could not show. One that held starts the pauses
    // over, and one that gave no reason stops always on as an error does, not as a person's disconnect.
    public void SessionEnded(ApiError? error)
    {
        lock (_lock) {
            if (_sessionTime is not { } sessionTime)
                return;

            _sessionTime = null;
            if (FastDateTime.UtcNow - sessionTime >= _options.RetryPausesResetTime)
                _retryCount = 0;

            error ??= new VpnServiceException("The VPN service ended the session without a reason.").ToApiError();
            Sort(error, sessionWasUp: true);
        }
    }

    // The end of a session already sorted by its Disconnecting, as one whose teardown outlasted the app's wait, came
    // with a revoke: it stands, and always on stops, as its next try would take the tunnel back from the app that took
    // it; an earlier stop for an error gives way to it, as a change of plan would try that one again. Not once a
    // connect has begun or a session is up: a person's ends the revoke, and always on's own goes on. Nor for a word
    // older than a person's last connect.
    public void RevokedAfterSessionEnd(ConnectionInfo endWord)
    {
        lock (_lock) {
            if (_isConnecting || _sessionTime != null ||
                endWord.CreatedTime < _persistState.VpnServiceRevokeClearedTime || !NoteRevoke(endWord.Error) ||
                _disposed || !IsOn)
                return;

            Stop(endWord.Error, plan: null);
        }
    }

    // The app's own disconnect - a person's, a dispose's, a failed ad's - has ended a session, with the VPN
    // service's last word: another app may have revoked it just before, which the app had not seen yet, and the
    // revoke stands all the same. A word older than a person's last connect is not that: the connect ended its
    // revoke, and one that never started the service left the word behind.
    public void DisconnectEnded(ConnectionInfo lastWord)
    {
        lock (_lock)
            NoteRevoke(lastWord);
    }

    // Under the lock. The service's word's revoke, unless a person's connect has ended it since
    private ApiError? FindRevoke(ConnectionInfo word)
    {
        return word.CreatedTime < _persistState.VpnServiceRevokeClearedTime ||
               word.Error?.Is<VpnServiceRevokedException>() != true
            ? null
            : word.Error;
    }

    // under the lock
    private void NoteRevoke(ConnectionInfo word)
    {
        NoteRevoke(FindRevoke(word));
    }

    // a person's disconnect, which stops always on until a person connects or the device boots again
    public void PersonDisconnecting()
    {
        lock (_lock) {
            _connectNumber++;
            _startDecisionNumber++;
            _isConnecting = false;
            _sessionTime = null;
            if (!IsOn)
                return;

            Stop(error: null, plan: null);
            SavePersonDisconnect(_bootId);
        }
    }

    // Under the lock. The disconnect, or the settings' change, goes on where it cannot be saved, on a full disk say
    private void SavePersonDisconnect(string? bootId)
    {
        VhInvoker.TryInvoke("save the person's disconnect", LogLevel.Warning,
            () => _persistState.PersonDisconnectBootId = bootId);
    }

    // Under the lock, with always on on. A stop from before this start that still stands: a revoke, or a person's
    // disconnect since the device booted. Already stopped where the settings, applied as the app was built, came first
    private bool StopForEarlierStop()
    {
        var isPersonDisconnected = _bootId != null && _persistState.PersonDisconnectBootId == _bootId;
        if (!_persistState.IsVpnServiceRevoked && !isPersonDisconnected)
            return false;

        if (_status == AlwaysOnStatus.Stopped)
            return true;

        if (_persistState.IsVpnServiceRevoked) {
            Stop(new VpnServiceRevokedException().ToApiError(), plan: null);
            return true;
        }

        VhLogger.Instance.LogInformation("Always on stays off: a person disconnected since the device booted.");
        Stop(error: null, plan: null);
        return true;
    }

    // The switch, and which profile is chosen, which may be another plan. Switched off, nothing waits, and a
    // session up stays so; switched on, nothing connects until the next failure or the next start.
    public void ApplySettings()
    {
        lock (_lock) {
            if (!IsSupported || _disposed)
                return;

            if (!_app.UserSettings.AlwaysOn) {
                CancelRetry();
                _startDecisionNumber++;
                _status = AlwaysOnStatus.On;
                _retryTime = null;
                _error = null;
                _stoppedPlan = null;
                _retryCount = 0;
                SavePersonDisconnect(null);
                return;
            }

            StopForEarlierStop();
        }

        TryAfterPlanChange();
    }

    private void VpnProfileService_Changed(object? sender, EventArgs e)
    {
        TryAfterPlanChange();
    }

    private void TryAfterPlanChange()
    {
        lock (_lock) {
            if (!ResumeAfterPlanChange())
                return;
        }

        // off the caller's thread: a settings save may be under way on it
        _ = Task.Run(() => Connect(CancellationToken.None));
    }

    // Under the lock. A stop by an error tries once more under another plan: a key or a code bought, typed or
    // given, or another profile, whether it came after the stop or during the try that stopped.
    private bool ResumeAfterPlanChange()
    {
        if (_disposed || !IsOn || _status != AlwaysOnStatus.Stopped ||
            _stoppedPlan is not { } stoppedPlan || GetPlan() == stoppedPlan)
            return false;

        _status = AlwaysOnStatus.On;
        _error = null;
        _stoppedPlan = null;
        VhLogger.Instance.LogInformation("The plan has changed, so always on tries once more.");
        return true;
    }

    // Under the lock. With always on on, a failure to reach a working server waits its pause, and anything else
    // stops it, under the plan the try had.
    private void Sort(ApiError error, bool sessionWasUp)
    {
        var isRevoke = NoteRevoke(error);
        if (_disposed || !IsOn)
            return;

        if (!IsTriedAgain(error, sessionWasUp)) {
            Stop(error, plan: isRevoke ? null : _connectPlan);
            if (ResumeAfterPlanChange())
                _ = Task.Run(() => Connect(CancellationToken.None));
            return;
        }

        _ = RetryAfter(BeginWait(error), _retryCts.Token);
    }

    // Under the lock. The wait for the next try after a failure, shown with its error: the pause it takes, which grows
    // with each failure
    private TimeSpan BeginWait(ApiError error)
    {
        var pause = _retryPauses[Math.Min(_retryCount, _retryPauses.Length - 1)] * (1 - Random.Shared.NextDouble() / 5);
        _retryCount++;
        _status = AlwaysOnStatus.Waiting;
        _retryTime = FastDateTime.UtcNow + pause;
        _error = error;
        VhLogger.Instance.LogInformation("Always on tries again in {Pause}. Error: {Error}", pause, error.Message);
        return pause;
    }

    // Under the lock. Another app took the tunnel: kept across restarts whether always on is on or not, or two
    // apps with always on would take the tunnel from each other in turn.
    private bool NoteRevoke(ApiError? error)
    {
        if (!IsSupported || error?.Is<VpnServiceRevokedException>() != true)
            return false;

        _persistState.IsVpnServiceRevoked = true;
        return true;
    }

    // Under the lock. A null error is a person's disconnect.
    private void Stop(ApiError? error, Plan? plan)
    {
        CancelRetry();
        _status = AlwaysOnStatus.Stopped;
        _retryTime = null;
        _error = error;
        _stoppedPlan = plan;
        if (IsOn)
            VhLogger.Instance.LogInformation("Always on has stopped. Error: {Error}", error?.Message ?? "none");
    }

    // A failure to reach a working server: no network yet, as at boot; a server, its name or a proxy out of
    // reach; a timeout, a broken connection or handshake, or a connect its caller gave up on; the app's own VPN
    // service out of reach for a while; a session the server or the network ended, or one the server lost,
    // whose access error after the session was up is no refused key (a key it refuses fails the next connect,
    // and an HTTP 401, UnauthorizedAccessException, is one); a server busy or down for maintenance. And the
    // VPN adapter that stopped on its own - its interface disabled or gone, its I/O broken - whose next connect
    // makes a new one; a server that moved from the address its name gave the session, whose next connect looks
    // the name up again; and a network without the server's IP version, whose next connect finds an address the
    // network has. And a connect refused while the app installs its update, whose new version's start
    // connects; one whose install ended without installing is tried again.
    internal static bool IsTriedAgain(ApiError error, bool sessionWasUp)
    {
        if (error.Is<SessionException>() || error.Is<MaintenanceException>())
            return error.Data.GetValueOrDefault(nameof(SessionResponse.ErrorCode)) switch {
                nameof(SessionErrorCode.SessionClosed) or nameof(SessionErrorCode.SessionExpired) or
                    nameof(SessionErrorCode.NoServerAvailable) or nameof(SessionErrorCode.Maintenance) => true,
                nameof(SessionErrorCode.AccessError) => sessionWasUp,
                _ => false
            };

        return error.Is<NoInternetException>() ||
               error.Is<UnreachableServerException>() ||
               error.Is<UnreachableServerLocationException>() ||
               error.Is<UnreachableProxyServerException>() ||
               error.Is<EndPointDiscoveryException>() ||
               error.Is<ConnectionTimeoutException>() ||
               error.Is<SocketException>() ||
               error.Is<TimeoutException>() ||
               error.Is<IOException>() ||
               error.Is<AuthenticationException>() ||
               error.Is<OperationCanceledException>() ||
               error.Is<TaskCanceledException>() ||
               error.Is<VpnServiceUnreachableException>() ||
               error.Is<VpnServiceNotReadyException>() ||
               error.Is<VpnServiceTimeoutException>() ||
               error.Is<VpnAdapterFailedException>() ||
               error.Is<ServerAddressChangedException>() ||
               error.Is<ServerIpVersionUnsupportedException>() ||
               error.Is<AppUpdatingException>();
    }

    private Plan GetPlan(Guid? vpnProfileId = null)
    {
        var profileInfo = vpnProfileId is { } id ? _app.VpnProfileService.FindInfo(id) : _app.CurrentVpnProfileInfo;
        var accessCode = profileInfo != null ? _app.VpnProfileService.FindById(profileInfo.VpnProfileId)?.AccessCode : null;
        return new Plan(profileInfo?.VpnProfileId, profileInfo?.TokenId, accessCode, profileInfo?.IsPremium == true);
    }

    // Begun under the lock, so it yields even for a pause of zero: the connect never runs inside that lock
    private async Task RetryAfter(TimeSpan pause, CancellationToken cancellationToken)
    {
        try {
            await Task.Delay(pause, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        catch (OperationCanceledException) {
            return;
        }

        // a connect or a disconnect since cancelled it; BeginConnect makes it give way to one that comes after this
        if (cancellationToken.IsCancellationRequested)
            return;

        // a connect of its own, not under the retry's token, which its BeginConnect cancels
        await Connect(CancellationToken.None).Vhc();
    }

    // Always on's own connect, with the current profile and no window to ask anyone anything. EndConnect
    // has sorted how it ended, and the app has logged it.
    private async Task Connect(CancellationToken cancellationToken)
    {
        try {
            await _app.Connect(uiContext: null, new ConnectOptions { IsAlwaysOn = true }, cancellationToken).Vhc();
        }
        catch (Exception) {
            // sorted
        }
    }

    // under the lock
    private void CancelRetry()
    {
        _retryCts.TryCancel();
        _retryCts.Dispose();
        _retryCts = new CancellationTokenSource();
    }

    public void Dispose()
    {
        lock (_lock) {
            if (_disposed)
                return;

            _disposed = true;
            _startDecisionNumber++;
            _app.VpnProfileService.Changed -= VpnProfileService_Changed;
            CancelRetry();
        }
    }

    // what a plan change is: another profile, key or code, or the profile's premium coming or going
    private sealed record Plan(Guid? VpnProfileId, string? TokenId, string? AccessCode, bool IsPremium);
}
