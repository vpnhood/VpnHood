using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// Binds and closes run under the host's lock, so a Stop has an order against each; the reads of the addresses, the
// unpacking and the probes wait outside it.
internal class WebHostListeners(Lock hostLock, bool isRemote, bool isAlwaysOn, TimeSpan watchdogInterval,
    WebHostFiles files, WebHostAddresses hostAddresses, WebHostBindings bindings) : IWebHostWatchdogTarget, IDisposable
{
    // a probe's repair that a change overtook looks again, but a start or a resume must end
    private const int MaxProbeLooks = 3;

    // The addresses asked for last, which the bindings may lack, as a listener can die or fail to bind: recovery aims
    // at these, so a gone listener is missed even with none left to notice it
    private IReadOnlyList<IPAddress> _addresses = [];

    // The intent to run, from a start until a Stop, so the watchdog revives no host the screen let go of. Not
    // _addresses: a start with no LAN yet asks for none, and the watchdog must still bind it once an address comes
    private bool _isStartRequested;

    // the Stops so far, so a start that failed asks again only where none came meanwhile
    private int _stopCount;

    // binds, bind attempts, the starts' confirmations and Stops: a follow or a retry applies no read one overtook
    private int _bindCount;

    // Changes of the listeners, the addresses asked for and the host's life, not a start's confirmation: a repair goes
    // by these alone, as a pairing screen's poll confirms every second and would overtake every repair
    private int _changeCount;

    // a lasting bind failure is warned once, not at every tick and resume, until all is served or the host stops
    private bool _isBindFailing;

    private WebHostWatchdog? _watchdog;
    private volatile bool _disposed;

    // a disposed always-on one was still on
    public bool IsActive => !_disposed && (isAlwaysOn || bindings.Urls.Count > 0);

    // Those the listeners are bound on; nothing here touches the network.
    public IReadOnlyList<Uri> Urls => bindings.Urls;

    // for a test
    internal IReadOnlyList<WebServerListener> BoundListeners => bindings.Listeners;

    // After a listener came back, outside the host's lock so UI subscribers can dispatch. The watchdog raises it inside
    // its tick, so a slow subscriber holds off later ticks, and one that waits for a tick waits for itself
    public event EventHandler? Restarted;

    private string Name => isRemote ? "remote" : "local";

    public async Task CheckOnResume(CancellationToken cancellationToken)
    {
        var observation = Observe();
        if (observation.Recovery == WebHostRecovery.RetryStart)
            await Recover(observation, cancellationToken).Vhc();
        else
            await RestartIfUnreachable(cancellationToken).Vhc();
    }

    // The address to load, bound and answering when it returns. A later call is the caller's "unreachable" signal and
    // costs one real connect; the remote host also follows its addresses, which can move under a pairing screen
    public async Task<Uri> EnsureStarted(CancellationToken cancellationToken)
    {
        // The watchdog first, so it retries a start that fails anywhere. A canceled start asks nothing, as nobody
        // waits for it, and a Stop that came meanwhile stands
        var stopCount = ArmWatchdog();
        try {
            return await Start(cancellationToken).Vhc();
        }
        catch {
            lock (hostLock) {
                if (!cancellationToken.IsCancellationRequested && !_disposed && _stopCount == stopCount)
                    _isStartRequested = true;
            }

            throw;
        }
    }

    // the Stops so far, which a failure of the start that arms it compares
    private int ArmWatchdog()
    {
        lock (hostLock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _watchdog ??= new WebHostWatchdog(this, watchdogInterval);
            return _stopCount;
        }
    }

    private async Task<Uri> Start(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The page before the socket, so a failed unpacking is the caller's, not the first request's; a build with no
        // page still serves the API. Only while nothing is bound: a bound host reads its page at the first request,
        // where each poll's start would unpack it again
        if (bindings.Listeners.Count == 0)
            await files.PrepareIndexHtml(cancellationToken).Vhc();

        // after the unpacking, which can be slow: a read from before it closed what a retry had bound on a newer LAN
        var addresses = await hostAddresses.Read().Vhc();
        var wasBound = BindStart(addresses, cancellationToken);
        var reached = wasBound ? await RestartIfUnreachable(cancellationToken).Vhc() : null;

        // overtaken at every look: a listener the check reached, as the first may be one it found dead
        if (reached != null)
            return ReachedUrl(reached) ?? throw new InvalidOperationException("No listener of the web host answered.");

        // none where the check let a listener go and bound nothing, or a Stop came
        return FirstUrl() ?? throw new InvalidOperationException("The web host could not be bound on any address.");
    }

    // under the lock, so a replacement already binding is bound before the address it replaces is given
    private Uri? FirstUrl()
    {
        lock (hostLock)
            return bindings.Urls.FirstOrDefault();
    }

    // under the lock: the address of the first listener a check reached that is still bound
    private Uri? ReachedUrl(IReadOnlyList<WebServerListener> reached)
    {
        lock (hostLock) {
            var listeners = bindings.Listeners;
            for (var i = 0; i < listeners.Count; i++) {
                if (reached.Contains(listeners[i]))
                    return bindings.Urls[i];
            }

            return null;
        }
    }

    // binds addresses not asked for yet, or confirms those asked already; whether the host was bound before
    private bool BindStart(IReadOnlyList<IPAddress> addresses, CancellationToken cancellationToken)
    {
        lock (hostLock) {
            // canceled by now, it binds nothing: nobody waits for it
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            _bindCount++; // a read from before this start is older, whether this start binds or confirms

            // Addresses asked for already are only confirmed, a missing listener left to the watchdog: a pairing
            // screen's poll is a start every second
            var wasBound = bindings.Listeners.Count > 0;
            var isNewAsk = SetAddresses(addresses);
            if (!wasBound || isNewAsk) {
                CountChange();
                bindings.Reconcile(addresses, [], LogLevel.Warning);
            }

            if (IsServing(addresses))
                _isBindFailing = false;

            // a bound host is a wanted one, a Stop during the unpacking or not; a bind that failed asks through the
            // start's failure, which a Stop takes back
            _isStartRequested = true;
            return wasBound;
        }
    }

    // The watchdog's tick: reads the addresses only where its look found something to bring back. Restarted has the
    // page reload what the outage cut and ask for the address again, which follows a moved port or address
    public async Task CheckListeners(CancellationToken cancellationToken)
    {
        var observation = Observe();
        if (observation.Recovery != WebHostRecovery.None)
            await Recover(observation, cancellationToken).Vhc();
    }

    private WebHostObservation Observe()
    {
        lock (hostLock) {
            var listeners = bindings.Listeners;
            var dead = listeners.Where(x => !x.IsListening).ToArray();
            return new WebHostObservation {
                BindCount = _bindCount,
                ChangeCount = _changeCount,
                Listeners = listeners,
                Dead = dead,
                Recovery = ChooseRecovery(listeners, dead)
            };
        }
    }

    // Under the lock. A host nobody asks for is not brought back. An always-on remote host follows the addresses even
    // while its listeners listen, as an address can move under a socket that outlives it; a pairing screen's poll does
    // that for the others
    private WebHostRecovery ChooseRecovery(IReadOnlyList<WebServerListener> listeners,
        IReadOnlyList<WebServerListener> dead)
    {
        if (_disposed || !_isStartRequested)
            return WebHostRecovery.None;

        if (listeners.Count == 0)
            return WebHostRecovery.RetryStart;

        if (isRemote && isAlwaysOn)
            return WebHostRecovery.FollowAddresses;

        return dead.Count > 0 || listeners.Count < _addresses.Count ? WebHostRecovery.Repair : WebHostRecovery.None;
    }

    private async Task Recover(WebHostObservation observation, CancellationToken cancellationToken)
    {
        // canceled meanwhile, a tick ends here: one whose read had nothing to bind returned as a tick that worked
        var present = await hostAddresses.Read().Vhc();
        cancellationToken.ThrowIfCancellationRequested();
        var isRestarted = observation.Recovery switch {
            WebHostRecovery.RetryStart => RetryStart(observation, present, cancellationToken),
            WebHostRecovery.FollowAddresses => FollowAddresses(observation, present, cancellationToken),
            WebHostRecovery.Repair => Repair(observation, observation.Dead, present, cancellationToken) ==
                                      WebHostRepairResult.Restarted,
            _ => throw new InvalidOperationException($"A look found nothing to bring back: {observation.Recovery}.")
        };

        if (isRestarted)
            Restarted?.Invoke(this, EventArgs.Empty);
    }

    // Binds a start that bound nothing on the addresses the device has now, none waiting for the next tick. A Stop or
    // a start since the look ends it, so an old read binds no stale address
    private bool RetryStart(WebHostObservation observation, IReadOnlyList<IPAddress> present,
        CancellationToken cancellationToken)
    {
        if (present.Count == 0)
            return false;

        lock (hostLock) {
            // nothing bound once the caller has gone
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent(observation) || !_isStartRequested)
                return false;

            SetAddresses(present);
            CountChange();
            var failureLevel = _isBindFailing ? LogLevel.Debug : LogLevel.Warning;
            try {
                bindings.Reconcile(present, [], failureLevel);
            }
            catch (Exception ex) {
                VhLogger.Instance.Log(failureLevel, ex,
                    "The {Name} web host could not bind again; it tries at the next tick.", Name);

                _isBindFailing = true;
                return false;
            }

            _isBindFailing = !IsServing(present);
        }

        VhLogger.Instance.LogInformation("The {Name} web host is bound again, on the addresses the device has now.",
            Name);

        return true;
    }

    // A live listener on an address still there stays, so a paired phone stays paired; a dead one goes, the rest are
    // bound. A LAN gone takes the listeners, and RetryStart binds once one is back. Whether a listener came back: one
    // only dropped is no outage to reload after
    private bool FollowAddresses(WebHostObservation observation, IReadOnlyList<IPAddress> present,
        CancellationToken cancellationToken)
    {
        lock (hostLock) {
            // nothing bound once the caller has gone
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsFollowable(observation, present))
                return false;

            if (observation.Dead.Count == 0 && IsBoundOn(present)) {
                SetAddresses(present);
                _isBindFailing = false;
                return false;
            }

            VhLogger.Instance.Log(_isBindFailing ? LogLevel.Debug : LogLevel.Information,
                "The remote web host binds again on the device's addresses. Dead: {Dead}, Addresses: {Addresses}",
                observation.Dead.Count, present.Count);

            SetAddresses(present);
            CountChange();
            if (present.Count == 0) {
                bindings.CloseAll();
                return false;
            }

            var failureLevel = _isBindFailing ? LogLevel.Debug : LogLevel.Warning;
            try {
                return bindings.Reconcile(present, observation.Dead, failureLevel) > 0;
            }
            finally {
                _isBindFailing = !IsServing(present);
            }
        }
    }

    // Only on concrete signals (a resume, a page that failed to connect), never periodically. The probes run outside
    // the lock and apply only where nothing changed since the look, so two overlapping signals rebind once; an
    // overtaken one looks again. The listeners the last look reached where every look was overtaken; null otherwise
    private async Task<IReadOnlyList<WebServerListener>?> RestartIfUnreachable(CancellationToken cancellationToken)
    {
        IReadOnlyList<WebServerListener> reached = [];
        for (var look = 0; look < MaxProbeLooks; look++) {
            var observation = Observe();
            var unreachable = await FindUnreachable(observation.Listeners, cancellationToken).Vhc();
            if (unreachable.Count == 0)
                return null;

            reached = observation.Listeners.Except(unreachable).ToArray();
            var present = await hostAddresses.Read().Vhc();
            var result = Repair(observation, unreachable, present, cancellationToken);
            if (result == WebHostRepairResult.Restarted)
                Restarted?.Invoke(this, EventArgs.Empty);

            if (result != WebHostRepairResult.Overtaken)
                return null;
        }

        return reached;
    }

    private static async Task<IReadOnlyList<WebServerListener>> FindUnreachable(
        IReadOnlyList<WebServerListener> listeners, CancellationToken cancellationToken)
    {
        var unreachable = new List<WebServerListener>();
        foreach (var listener in listeners)
            if (!await listener.IsReachable(cancellationToken).Vhc())
                unreachable.Add(listener);

        return unreachable;
    }

    private WebHostRepairResult Repair(WebHostObservation observation, IReadOnlyList<WebServerListener> lost,
        IReadOnlyList<IPAddress> present, CancellationToken cancellationToken)
    {
        lock (hostLock) {
            // nothing rebound once the caller has gone
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsUnchanged(observation))
                return WebHostRepairResult.Overtaken;

            return RepairLocked(lost, present) ? WebHostRepairResult.Restarted : WebHostRepairResult.Done;
        }
    }

    // The one repair path, under the lock. A gone listener is dropped and bound anew, never restarted in place: what
    // took it down may have taken its port. An address the device no longer has waits in _addresses, as a bind there
    // fails, until a signal finds it back. Whether a listener came back; a host with none goes through RetryStart
    private bool RepairLocked(IReadOnlyList<WebServerListener> lost, IReadOnlyList<IPAddress> present)
    {
        if (!_isStartRequested || _addresses.Count == 0)
            return false;

        var listeners = bindings.Listeners;
        var dead = listeners.Where(lost.Contains).ToArray();
        var alive = listeners.Except(dead).ToArray();
        var wanted = _addresses.Where(present.Contains).ToArray();
        var missing = wanted.Where(x => alive.All(y => !y.Address.Equals(x))).ToArray();
        if (dead.Length == 0 && missing.Length == 0) {
            _isBindFailing = false;
            return false;
        }

        var failureLevel = _isBindFailing ? LogLevel.Debug : LogLevel.Warning;
        VhLogger.Instance.Log(failureLevel,
            "The {Name} web host is short of listeners; binding again. Dead: {Dead}, Alive: {Alive}, Wanted: {Wanted}",
            Name, dead.Length, alive.Length, wanted.Length);

        CountChange();

        // only dead ones, on addresses the device does not have now: nothing can bind until one is back
        if (missing.Length == 0) {
            bindings.RemoveLost(dead);
            _isBindFailing = false;
            return false;
        }

        // Live listeners stay whatever the read says: dropping one that left the LAN is the follow's and a start's,
        // and a stale read would close one that serves, moving the port off the screen's address
        try {
            var addresses = alive.Select(x => x.Address).Concat(missing).ToArray();
            return bindings.Reconcile(addresses, dead, failureLevel) > 0;
        }
        finally {
            _isBindFailing = !IsServing(wanted);
        }
    }

    // under the lock: nothing bound, confirmed, stopped or closed since the look, so its read is the newest
    private bool IsCurrent(WebHostObservation observation)
    {
        return !_disposed && _bindCount == observation.BindCount;
    }

    // under the lock: the listeners and the addresses asked for are as the look saw them, a confirmation or none since
    private bool IsUnchanged(WebHostObservation observation)
    {
        return !_disposed && _changeCount == observation.ChangeCount;
    }

    // Under the lock: nothing since the look, or only confirmations of the very addresses the follow read, which polls
    // make every second and would otherwise keep a freed address unbound
    private bool IsFollowable(WebHostObservation observation, IReadOnlyList<IPAddress> present)
    {
        return IsCurrent(observation) || (IsUnchanged(observation) && present.ToHashSet().SetEquals(_addresses));
    }

    // under the lock, before the listeners or the addresses asked for change, and so before a change that may throw
    private void CountChange()
    {
        _bindCount++;
        _changeCount++;
    }

    // under the lock; whether the addresses are others than those asked for, in whatever order, which is a change
    private bool SetAddresses(IReadOnlyList<IPAddress> addresses)
    {
        var isOther = !addresses.ToHashSet().SetEquals(_addresses);
        if (isOther)
            CountChange();

        _addresses = addresses;
        return isOther;
    }

    private bool IsBoundOn(IReadOnlyList<IPAddress> addresses)
    {
        return addresses.ToHashSet().SetEquals(bindings.Listeners.Select(x => x.Address));
    }

    // every one has a listener, whatever other listeners there are
    private bool IsServing(IReadOnlyList<IPAddress> addresses)
    {
        return addresses.All(x => bindings.Listeners.Any(y => y.Address.Equals(x)));
    }

    // a watchdog's tick when a test asks for it, after the timer's one under way
    internal Task WatchdogTick(CancellationToken cancellationToken)
    {
        return Volatile.Read(ref _watchdog)?.Tick(cancellationToken) ?? Task.CompletedTask;
    }

    // a test's rebind of every listener, as recovery binds a dead one: a new local token, perhaps a new port
    internal void Rebind()
    {
        if (RebindAll())
            Restarted?.Invoke(this, EventArgs.Empty);
    }

    private bool RebindAll()
    {
        lock (hostLock)
            return !_disposed && RepairLocked(bindings.Listeners, _addresses);
    }

    // No early-out on an empty host: one whose rebind bound nothing still wants its addresses, and that intent is what
    // a Stop takes away, before the listeners close
    public void Stop()
    {
        lock (hostLock) {
            if (isAlwaysOn)
                return;

            SetAddresses([]);
            _isStartRequested = false;
            _isBindFailing = false;
            _stopCount++;
            CountChange();
            bindings.CloseAll();
        }
    }

    // Under the lock, so a tick, a resume or a start under way finds the host disposed when it comes back and binds
    // nothing. Nothing here waits for one: a tick may wait for this lock, and a handler of Restarted may be the caller.
    public void Dispose()
    {
        lock (hostLock) {
            if (_disposed)
                return;

            _disposed = true;
            _watchdog?.Dispose();
            CountChange();
            _addresses = [];
            bindings.CloseAll();
        }
    }
}
