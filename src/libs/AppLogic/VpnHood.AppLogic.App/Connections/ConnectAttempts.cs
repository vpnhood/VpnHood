using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App.Connections;

// The app's connects, each numbered as it begins: the latest owns the connecting state, the app's error and its last
// connect, and an older one, which the newer one cancels, leaves the app to it. A disconnect cancels the one let in
// last, and a person's also refuses those begun before it that still wait to be let in.
internal sealed class ConnectAttempts(AppPersistState persistState)
{
    // One at a time: a connect's number, let-in, writes and end, and a disconnect's cancel and an ad's extension, so
    // those two never call on a source an end disposed. The counts are read without it
    private readonly Lock _lock = new();
    private int _connectNumber; // the latest connect's
    private int _refusedNumber; // the latest connect's as a person last disconnected, not let in any more
    private int _runningCount; // the connects begun and not yet ended
    private int _settingsRevision; // one more at each reconfigure's start
    private volatile bool _isConnecting; // the latest connect was let in and has not ended
    private Attempt? _active; // the connect let in last, until its end

    public int ConnectCount => Volatile.Read(ref _connectNumber);
    public bool IsConnecting => _isConnecting;

    // a connect has begun since the count was read, or one begun before still runs, as one that waits for a disconnect
    public bool IsBegunSince(int connectCount)
    {
        return Volatile.Read(ref _runningCount) > 0 || Volatile.Read(ref _connectNumber) != connectCount;
    }

    // Counted at once, before any check of the connect's own. Numbered under the lock an older connect is let in and
    // writes under, so those come before it or not at all: one let in before is seen connecting, and disconnected
    public Attempt Begin()
    {
        Interlocked.Increment(ref _runningCount);
        lock (_lock)
            return new Attempt(this, Interlocked.Increment(ref _connectNumber));
    }

    // A reconfigure begins, with the settings as its turn finds them: a connect that read them before sends it again
    // once started, as its start may have written the older ones over it
    public void MarkReconfigure()
    {
        Interlocked.Increment(ref _settingsRevision);
    }

    // A disconnect's. The lock covers the call, which turns the source canceled, not its callbacks, which run after on
    // the thread pool: an end may dispose the source first and drop them, losing nothing, as the only one is the
    // connect's linked source's, which the connect disposes before its end
    public Task CancelActive()
    {
        lock (_lock)
            return _active?.Cancel() ?? Task.CompletedTask;
    }

    // A person's disconnect's: a connect that still waits, for a disconnect under way say, has nothing yet to cancel
    public void RefuseWaiting()
    {
        lock (_lock)
            _refusedNumber = _connectNumber;
    }

    // an ad the session waits for may outlast a connect's own time
    public void ExtendActiveTimeout(TimeSpan timeout)
    {
        lock (_lock)
            _active?.ExtendTimeout(timeout);
    }

    private bool IsCurrent(Attempt attempt)
    {
        return attempt.Number == Volatile.Read(ref _connectNumber);
    }

    private void ThrowIfNotCurrent(Attempt attempt)
    {
        if (!IsCurrent(attempt))
            throw new UserCanceledException("A newer connect has begun.");
    }

    private void Activate(Attempt attempt)
    {
        lock (_lock) {
            ThrowIfNotCurrent(attempt);
            if (attempt.Number == _refusedNumber)
                throw new UserCanceledException("A disconnect came before the connect started.");

            _active = attempt;
            _isConnecting = true;
        }
    }

    private void ClearLastError(Attempt attempt, ApiError? serviceError)
    {
        lock (_lock) {
            if (IsCurrent(attempt))
                persistState.ClearLastError(serviceError);
        }
    }

    private void RecordRequest(Attempt attempt, ConnectRequest request, bool isDiagnose)
    {
        lock (_lock) {
            ThrowIfNotCurrent(attempt);
            persistState.LastClearedError = null; // it is a new connection
            persistState.HasDiagnoseRequested = isDiagnose;
            persistState.ConnectRequestTime = DateTime.UtcNow;
            persistState.LastConnect = new LastConnect { Request = request };
        }
    }

    private void MarkConnected(Attempt attempt)
    {
        lock (_lock) {
            if (IsCurrent(attempt) && persistState.LastConnect is { } lastConnect)
                persistState.LastConnect = lastConnect with { HasConnected = true };
        }
    }

    private void RecordFailure(Attempt attempt, ApiError error)
    {
        lock (_lock) {
            if (IsCurrent(attempt))
                persistState.LastError = error;
        }
    }

    private bool End(Attempt attempt)
    {
        Interlocked.Decrement(ref _runningCount);
        lock (_lock) {
            if (ReferenceEquals(_active, attempt))
                _active = null;

            attempt.DisposeSources();
            if (!IsCurrent(attempt))
                return false;

            _isConnecting = false;
            return true;
        }
    }

    // One connect, from its begin to its end, which it counts once. Its cancel, apart from its caller's, is a
    // disconnect's or a newer connect's; its time is its own
    public sealed class Attempt(ConnectAttempts owner, int number)
    {
        private readonly CancellationTokenSource _cancelCts = new();
        private readonly CancellationTokenSource _timeoutCts = new();
        private int _settingsRevision;
        private bool _isEnded;

        public int Number => number;
        public bool IsCurrent => owner.IsCurrent(this);
        public CancellationToken CancellationToken => _cancelCts.Token;
        public bool IsCanceled => _cancelCts.IsCancellationRequested;
        public bool IsTimedOut => _timeoutCts.IsCancellationRequested;

        // a reconfigure began after the settings were read, which the start may have written the older ones over
        public bool IsReconfiguredSinceSettingsRead =>
            Volatile.Read(ref owner._settingsRevision) != _settingsRevision;

        // Let in once a disconnect under way has ended. A newer connect begun meanwhile takes over, and a person's
        // disconnect meanwhile ends it: this one throws UserCanceledException
        public void Activate()
        {
            owner.Activate(this);
        }

        public CancellationToken StartTimeout(TimeSpan timeout)
        {
            _timeoutCts.CancelAfter(timeout);
            return _timeoutCts.Token;
        }

        // The settings are read from here on. Each attempt keeps its own mark: an older one that reads them late leaves
        // a newer one's reconfigure to it
        public void MarkSettingsRead()
        {
            _settingsRevision = Volatile.Read(ref owner._settingsRevision);
        }

        // The app's error goes, as the app's own clear takes it, only while this is the latest connect: checked with the
        // write, as a newer connect may begin meanwhile, whose error is its own. serviceError: the VPN service's, cleared
        // with it
        public void ClearLastError(ApiError? serviceError)
        {
            owner.ClearLastError(this, serviceError);
        }

        // What it asks for is the app's last connect from here on. Throws as Activate does once a newer connect has
        // begun, as this one would go on to open the log and select its server over the newer one's
        public void RecordRequest(ConnectRequest request, bool isDiagnose)
        {
            owner.RecordRequest(this, request, isDiagnose);
        }

        // its session came up, written only while this is the latest connect, as ClearLastError
        public void MarkConnected()
        {
            owner.MarkConnected(this);
        }

        // its failure becomes the app's error, only while this is the latest connect, as ClearLastError
        public void RecordFailure(Exception ex)
        {
            owner.RecordFailure(this, ex.ToApiError());
        }

        // Whether this was the latest connect at its end, which alone clears the connecting state and sorts its
        // failure. A second call does nothing
        public bool End()
        {
            return !Interlocked.Exchange(ref _isEnded, true) && owner.End(this);
        }

        internal Task Cancel()
        {
            return _cancelCts.TryCancelAsync();
        }

        internal void ExtendTimeout(TimeSpan timeout)
        {
            _timeoutCts.CancelAfter(timeout);
        }

        internal void DisposeSources()
        {
            _cancelCts.Dispose();
            _timeoutCts.Dispose();
        }
    }
}
