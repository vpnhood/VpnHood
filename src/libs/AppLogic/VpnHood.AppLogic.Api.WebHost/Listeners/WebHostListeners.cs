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
    // A probe's repair that something passed looks again, a few times: only a real change passes it, and a start or a
    // resume must end.
    private const int MaxProbeLooks = 3;

    // What was asked for last, by a start or by a recovery that read the LAN, which is not what the bindings hold: a
    // listener can die or fail to bind. Recovery aims at this, so a listener that is gone is missed even when nothing
    // is left to notice it. Empty until the first EnsureStarted and again after a Stop.
    private IReadOnlyList<IPAddress> _addresses = [];

    // The intent to run, from a start's bind or failure until a Stop, which is what keeps the watchdog from reviving a
    // host the screen let go of. Not _addresses: a start that bound nothing, as with no LAN yet, asked for none, so it
    // looked like a stopped host, and the watchdog let it be; the watchdog binds it once it has an address.
    private bool _isStartRequested;

    // the Stops so far, so a start that failed asks again only where none came meanwhile
    private int _stopCount;

    // The binds and bind attempts, the starts' confirmations of the addresses, and the Stops so far: a read of the
    // addresses that one of them passed meanwhile is older than it, and a follow or a retry does not apply it.
    private int _bindCount;

    // The changes of the listeners, of the addresses asked for and of the host's life, which a start that only confirms
    // makes none of. A repair goes by these alone: a pairing screen's poll confirms every second, and a repair whose
    // read one passed was dropped at every tick, leaving a listener down for good.
    private int _changeCount;

    // A recovery's bind that leaves an address unbound says so once, until every address wanted is served or the host
    // stops: a resume and every tick bind again, and a failure that lasts was warned at each.
    private bool _isBindFailing;

    private WebHostWatchdog? _watchdog;
    private volatile bool _disposed;

    // a disposed always-on one was still on
    public bool IsActive => !_disposed && (isAlwaysOn || bindings.Urls.Count > 0);

    // Those the listeners are bound on; nothing here touches the network.
    public IReadOnlyList<Uri> Urls => bindings.Urls;

    // for a test
    internal IReadOnlyList<WebServerListener> BoundListeners => bindings.Listeners;

    // Raised after a listener came back, outside the host's lock so UI subscribers can dispatch; a page loaded from it
    // reloads on it, a phone on a remote listener simply retries. The watchdog's is raised inside its tick, so a slow
    // subscriber holds off the ticks after it, and one that waits for a tick waits for itself.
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

    // The address to load, bound and answering by the time it returns. The first call unpacks the UI
    // and binds; a later one is the caller's own "unreachable" signal and costs one real connect. The
    // remote host also follows its addresses, which can move under an open pairing screen.
    public async Task<Uri> EnsureStarted(CancellationToken cancellationToken)
    {
        // The watchdog first, so a start that fails, at its address read, its unpacking or its bind, is tried again:
        // the watchdog was armed only after a bind that worked. Its retry binds alone, and the page is read at its
        // first request then. A canceled start asks nothing, as nobody waits for it, and a Stop that came meanwhile
        // stands.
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

        // The page before the socket: an unpacking that fails belongs to whoever called EnsureStarted
        // rather than to whichever request happened to arrive first. The first read of index.html is
        // what extracts the page. A build that placed no page still serves the API, which is all the
        // window needs; a request for the page then fails naming the missing file. The miss is looked
        // for, and warned about, once. Only while nothing is bound: a host the watchdog bound after an unpacking that
        // failed reads its page at the first request, where each poll's start unpacked it again.
        if (bindings.Listeners.Count == 0)
            await files.PrepareIndexHtml(cancellationToken).Vhc();

        // after the unpacking, which can be slow: a read from before it closed what a retry had bound on a newer LAN
        var addresses = await hostAddresses.Read().Vhc();
        var wasBound = BindStart(addresses, cancellationToken);
        var reached = wasBound ? await RestartIfUnreachable(cancellationToken).Vhc() : null;

        // a check that changes passed at every look gives a listener it reached, as the first may be one it found dead
        if (reached != null)
            return ReachedUrl(reached) ?? throw new InvalidOperationException("No listener of the web host answered.");

        // none where the check let a listener go and bound nothing, or a Stop came: the first of none threw
        // IndexOutOfRangeException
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

    // A start's bind of addresses not asked for yet, or its confirmation of those asked already; whether the host was
    // bound before it.
    private bool BindStart(IReadOnlyList<IPAddress> addresses, CancellationToken cancellationToken)
    {
        lock (hostLock) {
            // canceled by now, it binds nothing: nobody waits for it
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            _bindCount++; // a read from before this start is older, whether this start binds or confirms

            // Addresses asked for already are confirmed, a listener they lack left to the watchdog's repair: a pairing
            // screen's poll is a start, and bound them again every second, warning of a failure that lasts each time.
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

    // The watchdog's tick, which reads the device's addresses only where its look found something to bring back. The
    // caller is told when a listener came back, so assets the outage interrupted are loaded again even where the main
    // document had loaded - and so it asks for the address again, which is how it follows a moved port or address.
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

    // Under the lock. A host nobody asks for is not brought back: a start whose bind failed after a Stop left its
    // addresses. A bound always-on remote host follows the device's addresses even while its listeners listen: an
    // address can move under a listener whose socket outlives it. A host a pairing screen holds follows them through
    // the screen's poll.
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

    // The bind of a start that bound nothing, on the addresses the device has now; none yet waits for the next tick. A
    // stop or a start in between ends it: a read from before a Stop bound yesterday's address for a start that failed
    // after it.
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

    // The device's addresses as they are, as EnsureStarted takes them: a live listener on an address still there
    // stays, so a phone paired on it stays paired; a dead one goes, and the rest are bound. A LAN that is gone takes
    // the listeners, whose addresses nothing answers, and RetryStart binds the host once one is back. Whether a
    // listener came back: one only dropped is no outage for a caller to reload after.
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

    // Only on concrete signals (a resume, a page that failed to connect), never periodically. The probes await, so
    // they run outside the lock, and what they found is applied only where nothing changed since the look, to the very
    // listeners they judged: two overlapping signals rebind once, not twice. One that a change passed looks again, as
    // what it judged may have changed, and its caller wants listeners that answer. A cancel ends the check. Where a
    // change passed every look, the listeners the last one reached; null where one settled.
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

    // The one repair path, under the lock. A listener that is gone is dropped and bound again, never restarted where it
    // stood: whatever took it down may have taken its port with it, and the bindings alone may pick another one - they
    // also retry an address that failed to bind last time, since _addresses says what should be up. An address the
    // device no longer has (not in present) waits: a bind there fails every time, and _addresses keeps it, so the first
    // signal that finds it back binds it. Whether a listener came back. A wanted host with no listener at all goes
    // through RetryStart instead.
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

        // The live listeners stay, whatever the read says of their addresses: dropping one that left the LAN is the
        // follow's and a start's. A read older than a poll's closed one that served, and with none left, the bind took
        // a free port, so the address on the screen answered nothing for the host's life.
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

    // Under the lock: a follow's read is older than nothing since the look, or only than confirmations of the very
    // addresses it read, which it contradicts in nothing. Dropped for those, a follow left an address that came free
    // unbound for as long as polls went on confirming.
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

    // Every listener bound again, as recovery binds a dead one - a new local token, perhaps a new
    // port: a test's way to a rebind, on the addresses as they were asked for.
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

    // No early-out on an empty host: a host whose last rebind bound nothing still wants its
    // addresses, and it is exactly that intent Stop has to take away. Clearing _isStartRequested and
    // _addresses is what ends recovery, so they go first; closing no listener costs nothing.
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
