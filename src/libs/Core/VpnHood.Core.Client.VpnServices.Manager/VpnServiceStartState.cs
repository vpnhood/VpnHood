using VpnHood.Core.Client.Abstractions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

// Which start owns the VPN service's state while it initializes: the latest. Under the lock, an older start's end
// comes either before a newer start's Initializing, or after it and leaves the state alone
internal sealed class VpnServiceStartState(VpnServiceStatus status)
{
    private readonly Lock _lock = new();
    private Scope? _current;

    // when a start that ended before the service's first word had asked the device for the service, which may come up
    // all the same, until a stop takes it
    private DateTime? _serviceAskedTime;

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

    // a start cancelled while its stop ran takes nothing over
    public Scope Begin(CancellationToken cancellationToken)
    {
        lock (_lock) {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = new Scope(this);
            status.Set(ClientState.Initializing);
            _current = scope;
            return scope;
        }
    }

    // The time a start that ended before the service's first word had asked the device for the service, or null; once,
    // for the stop that tells the service, should it come up
    public DateTime? TakeServiceAskedTime()
    {
        lock (_lock) {
            var serviceAskedTime = _serviceAskedTime;
            _serviceAskedTime = null;
            return serviceAskedTime;
        }
    }

    private void End(Scope scope, Exception? error)
    {
        lock (_lock) {
            if (!ReferenceEquals(_current, scope))
                return; // a newer start owns the state

            // The service has given no word, so it looks not running: Disposed where the file still holds the start's
            // own Initializing, which carries no time. A word of the service's own, its first Initializing say, stays:
            // the service is up, and a stop finds it started. Where the device was asked for the service, it may still
            // come up and connect, whatever the file showed this read, so a stop waits for its word and tells it
            if (error != null) {
                if (status.TryRead() is { ClientState: ClientState.Initializing, CreatedTime: null })
                    status.Set(ClientState.Disposed, error);

                _serviceAskedTime = scope.ServiceAskedTime;
            }

            _current = null;
        }
    }

    // one start's hold on the state: it keeps the start's failure for its end, and when it asked the device for the
    // service
    public sealed class Scope(VpnServiceStartState owner) : IDisposable
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception? _error;

        public DateTime? ServiceAskedTime { get; private set; }
        public Task Ended => _ended.Task;

        public void MarkServiceAsked() => ServiceAskedTime = FastDateTime.UtcNow;

        // the device refused to start the service, which then never comes
        public void ClearServiceAsked() => ServiceAskedTime = null;

        public void Fail(Exception error) => _error = error;

        public void Dispose()
        {
            try {
                owner.End(this, _error);
            }
            finally {
                _ended.TrySetResult();
            }
        }
    }
}
