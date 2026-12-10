using VpnHood.Core.Client.Abstractions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

// Which start owns the VPN service's state while it initializes: the latest. Under the lock, an older start's end
// comes either before a newer start's Initializing, or after it and leaves the state alone
internal sealed class VpnServiceStartState(VpnServiceStatus status)
{
    private readonly Lock _lock = new();

    // Begin's and End's turns at the status file, one at a time, held across its read and write, so an async lock. The
    // lock above is never held across them, so the sync members never wait for a file
    private readonly AsyncLock _fileLock = new();
    private Scope? _current;

    // when a start that ended before the service's first word had asked the device for the service, which may come up
    // all the same, until its word is seen and told to stop, or a start ends with its service up
    private DateTime? _serviceAskedTime;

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
    // Initializing: a refresh that reads it then knows a start, not the service, wrote it
    public async Task<Scope> Begin(CancellationToken cancellationToken)
    {
        using var lockResult = await _fileLock.LockAsync(cancellationToken).Vhc();
        cancellationToken.ThrowIfCancellationRequested();
        var scope = new Scope(this);
        lock (_lock)
            _current = scope;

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

    // the service asked for at that time was seen, and is told to stop; an ask made since stays
    public void CloseServiceAsk(DateTime serviceAskedTime)
    {
        lock (_lock) {
            if (_serviceAskedTime == serviceAskedTime)
                _serviceAskedTime = null;
        }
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
                _serviceAskedTime = serviceAskedTime;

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
                    _serviceAskedTime = null;
                    _settledAskTime = scope.ServiceAskedTime ?? FastDateTime.UtcNow;
                }

                _current = null;
            }
        }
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
