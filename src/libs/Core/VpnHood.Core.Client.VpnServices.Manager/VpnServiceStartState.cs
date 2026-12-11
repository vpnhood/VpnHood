using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

// Which start owns the VPN service's state while it initializes: the latest. Under the lock, an older start's end
// comes either before a newer start's Initializing, or after it and leaves the state alone
internal sealed class VpnServiceStartState(VpnServiceStatus status)
{
    // how much earlier than the ask an asked service's word may say it was made: each process's cached clock
    // (FastDateTime) runs up to a second behind
    private static readonly TimeSpan AskedWordClockMargin = TimeSpan.FromSeconds(2);

    private readonly Lock _lock = new();

    // Begin's and End's turns at the status file, one at a time, held across its read and write, so an async lock. The
    // lock above is never held across them, so the sync members never wait for a file
    private readonly AsyncLock _fileLock = new();
    private Scope? _current;

    // when a start that ended before the service's first word had asked the device for the service, which may come up
    // all the same, until it is seen ended or its stop is over, it passes its late limit unclaimed, or a start ends
    // with its service up
    private DateTime? _serviceAskedTime;

    // The open ask's service was seen up, and its stop arranged or under way: the late limit decides that first
    // sighting only, so the ask stays the service's until the stop ends. A start that begins drops it, as its service is
    // its own
    private bool _isServiceAskClaimed;

    // A stop is under way: a sighting meanwhile claims the ask for that stop, which closes it as it ends, and arranges
    // no other. Set and read under the lock, as is the claim, so a sighting either finds the stop under way or arranges
    // one that follows it
    private bool _isStopping;

    // the ask of the last start that ended with its service's word: the device delivers its asks in order, so every
    // ask made before it reached that service, and none of them is left to come
    private DateTime _settledAskTime = DateTime.MinValue;

    public bool IsInitializing {
        get {
            lock (_lock)
                return _current != null;
        }
    }

    // the end of the start that owns the state, if one does: a stop waits for it, so the start has said by then
    // whether it asked the device for the service
    public Task CurrentEnd {
        get {
            lock (_lock)
                return _current?.Ended ?? Task.CompletedTask;
        }
    }

    // A start cancelled while its stop ran takes nothing over. The start owns the state before the file says
    // Initializing: a refresh that reads it then knows a start, not the service, wrote it. An older ask's claim goes:
    // the stop it arranged finds the ask not open, and a look after the start claims the ask again
    public async Task<Scope> Begin(CancellationToken cancellationToken)
    {
        using var lockResult = await _fileLock.LockAsync(cancellationToken).Vhc();
        cancellationToken.ThrowIfCancellationRequested();
        var scope = new Scope(this);
        lock (_lock) {
            _current = scope;
            _isServiceAskClaimed = false;
        }

        try {
            await status.Set(ClientState.Initializing, ex: null).Vhc();
        }
        catch {
            // the caller never gets the scope, whose end would never come: a stop would wait for it until its limit
            lock (_lock) {
                if (ReferenceEquals(_current, scope))
                    _current = null;
            }

            scope.EndUnstarted();
            throw;
        }

        return scope;
    }

    // The time a start that ended before the service's first word had asked the device for the service, or null. It
    // stays past a stop that waited for the word in vain: the service may come up later still
    public DateTime? ServiceAskedTime {
        get {
            lock (_lock)
                return _serviceAskedTime;
        }
    }

    // the service asked for at that time was seen, and has ended or been told to stop; an ask made since stays
    public void CloseServiceAsk(DateTime serviceAskedTime)
    {
        lock (_lock) {
            if (_serviceAskedTime == serviceAskedTime)
                SetServiceAsk(null);
        }
    }

    // Claims the open ask made at that time for the stop of its service, seen up: the late limit closes it no more.
    // True for the first claim with no stop under way, whose caller arranges that stop
    public bool ClaimServiceAsk(DateTime serviceAskedTime)
    {
        lock (_lock) {
            if (_current != null || _serviceAskedTime != serviceAskedTime || _isServiceAskClaimed)
                return false;

            _isServiceAskClaimed = true;
            return !_isStopping;
        }
    }

    // a stop begins, which takes a claim made meanwhile as its own
    public void BeginStop()
    {
        lock (_lock)
            _isStopping = true;
    }

    // That stop ends, and the open ask closes where a sighting claimed it: the claimed service was the one held, which
    // the stop stopped. True where one closed
    public bool EndStop()
    {
        lock (_lock) {
            _isStopping = false;
            if (_serviceAskedTime == null || !_isServiceAskClaimed)
                return false;

            SetServiceAsk(null);
            return true;
        }
    }

    // Whether the word was made before the open ask, by more than the processes' cached clocks may differ, while no
    // start owns the state: an earlier service's, left in the file, which tells nothing of the asked one
    public bool IsBeforeOpenAsk(ConnectionInfo connectionInfo)
    {
        lock (_lock) {
            return _current == null && _serviceAskedTime is { } serviceAskedTime &&
                   connectionInfo.CreatedTime != null && !IsAskedServiceWord(serviceAskedTime, connectionInfo);
        }
    }

    // Whether the ask made at that time is still the open one, with no start owning the state: a start begun since has
    // closed it or made one of its own, and its service is its own
    public bool IsServiceAskOpen(DateTime serviceAskedTime)
    {
        lock (_lock)
            return _current == null && _serviceAskedTime == serviceAskedTime;
    }

    // The open ask a service's word counts for, as looked at at observedTime, while no start owns the state; else null.
    // Past the late limit an unclaimed ask counts for nothing and is closed: a service that comes up later is another
    // start's, the system's own or a person's from its switch
    public DateTime? FindServiceAsk(ConnectionInfo connectionInfo, DateTime observedTime, TimeSpan lateLimit)
    {
        lock (_lock) {
            if (_current != null || _serviceAskedTime is not { } serviceAskedTime)
                return null;

            if (!_isServiceAskClaimed && observedTime - serviceAskedTime > lateLimit) {
                SetServiceAsk(null);
                return null;
            }

            return IsAskedServiceWord(serviceAskedTime, connectionInfo) ? serviceAskedTime : null;
        }
    }

    // A word the service asked for at that time may have given: one with no time is the manager's own, and one older
    // than the ask, by more than the processes' cached clocks may differ, an earlier service's left in the file
    public static bool IsAskedServiceWord(DateTime serviceAskedTime, ConnectionInfo connectionInfo)
    {
        return connectionInfo.CreatedTime is { } createdTime && createdTime >= serviceAskedTime - AskedWordClockMargin;
    }

    // No token: a start's end always records how it ended. Its own until the file has its end: a refresh meanwhile
    // would take the start's Initializing for the service's
    private async Task End(Scope scope, Exception? error)
    {
        using var lockResult = await _fileLock.LockAsync(CancellationToken.None).Vhc();
        lock (_lock) {
            // An ask is the device's, whoever owns the state: a failed start's, made after the last one a service's word
            // settled, may still bring the service up, though a newer start took the state and failed before its own
            if (error != null && scope.ServiceAskedTime is { } serviceAskedTime && serviceAskedTime > _settledAskTime &&
                (_serviceAskedTime is not { } keptAskedTime || serviceAskedTime > keptAskedTime))
                SetServiceAsk(serviceAskedTime);

            if (!ReferenceEquals(_current, scope))
                return; // a newer start owns the state
        }

        // The service has given no word, so it looks not running: Disposed where the file still holds the start's
        // own Initializing, which carries no time. A word of the service's own, its first Initializing say, stays:
        // the service is up, and a stop finds it started. Where the device was asked for the service, it may still
        // come up and connect, whatever the file showed this read, so a stop waits for its word and tells it. The
        // state is the start's end even where the file's write fails, which the caller hears of
        try {
            if (error != null &&
                await status.TryRead(CancellationToken.None).Vhc() is
                    { ClientState: ClientState.Initializing, CreatedTime: null })
                await status.Set(ClientState.Disposed, error).Vhc();
        }
        finally {
            // a start that ended with its service's word has the one service there is, which every earlier ask reached
            lock (_lock) {
                if (error == null) {
                    SetServiceAsk(null);
                    _settledAskTime = scope.ServiceAskedTime ?? FastDateTime.UtcNow;
                }

                _current = null;
            }
        }
    }

    // a new ask, or none, which no sighting has claimed yet; under the lock
    private void SetServiceAsk(DateTime? serviceAskedTime)
    {
        _serviceAskedTime = serviceAskedTime;
        _isServiceAskClaimed = false;
    }

    // one start's hold on the state: it keeps the start's failure for its end, and when it asked the device for the
    // service
    public sealed class Scope(VpnServiceStartState owner) : IAsyncDisposable
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception? _error;

        public DateTime? ServiceAskedTime { get; private set; }
        public Task Ended => _ended.Task;

        public void MarkServiceAsked() => ServiceAskedTime = FastDateTime.UtcNow;

        // the device refused to start the service, which then never comes
        public void ClearServiceAsked() => ServiceAskedTime = null;

        public void Fail(Exception error) => _error = error;

        // a scope whose start never began: no end to record
        internal void EndUnstarted() => _ended.TrySetResult();

        public async ValueTask DisposeAsync()
        {
            try {
                await owner.End(this, _error).Vhc();
            }
            finally {
                _ended.TrySetResult();
            }
        }
    }
}
