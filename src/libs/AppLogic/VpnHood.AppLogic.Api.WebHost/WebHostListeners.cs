using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using WatsonWebserver.Lite;

namespace VpnHood.AppLogic.Api.WebHost;

internal class WebHostListeners(WebHostCreateParams createParams, bool isRemote, WebHostAccess access,
    Func<string, int, WebserverLite> createServer) : IDisposable
{
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(5);

    // Guards the listeners, their port, the addresses asked for, the start's intent and _disposed, and the access's
    // token, which BindToken writes under it; each listener locks itself. A request reads the token without it: a
    // reference, replaced whole.
    private readonly Lock _lock = new();
    private IReadOnlyList<WebServerListener> _listeners = []; // replaced whole, never mutated

    // What the last EnsureStarted asked for, which is not what _listeners holds: a listener can die or
    // fail to bind. Recovery aims at this, so a listener that is gone is missed even when nothing is
    // left to notice it. Empty until the first EnsureStarted and again after a Stop.
    private IReadOnlyList<IPAddress> _addresses = [];

    // The intent to run, from a start's bind or failure until a Stop, which is what keeps the watchdog from reviving a
    // host the screen let go of. Not _addresses: a start that bound nothing, as with no LAN yet, asked for none, so it
    // looked like a stopped host, and the watchdog let it be; the watchdog binds it once it has an address.
    private bool _isStartRequested;

    // the Stops so far, so a start that failed asks again only where none came meanwhile
    private int _stopCount;

    // the binds, the starts' confirmations of the addresses, and the Stops so far: a watchdog's read of the LAN that one
    // of them passed meanwhile is older than it
    private int _bindCount;

    // one watchdog tick at a time: the timer's next one is let go while one reads a slow LAN, which a later one would
    // pass; a test's tick waits for its turn
    private readonly SemaphoreSlim _tickGate = new(1, 1);

    // a retry that fails says so once, until the host binds or stops: the watchdog tries every five seconds
    private bool _isRetryFailing;
    private bool _isWatchdogFailing; // the same for the watchdog's own failure, as a LAN read that keeps failing
    private IReadOnlyList<Uri> _urls = [];
    private Timer? _watchdogTimer;
    private int _port;
    private bool _disposed;

    public bool IsActive => !_disposed && (createParams.IsAlwaysOn || _listeners.Count > 0); // a disposed always-on one was still on

    // Those of the last EnsureStarted; nothing here touches the network.
    public IReadOnlyList<Uri> Urls => _urls;

    // Raised after a listener came back, outside any lock so UI subscribers can dispatch. A page
    // loaded from it reloads on it; a phone on a remote listener simply retries.
    public event EventHandler? Restarted;

    public async Task CheckOnResume()
    {
        if (IsStartPending())
            await RetryStart().Vhc();
        else
            await RestartIfUnreachable(CancellationToken.None).Vhc();
    }

    // The address to load, bound and answering by the time it returns. The first call unpacks the UI
    // and binds; a later one is the caller's own "unreachable" signal and costs one real connect. The
    // remote host also follows its addresses, which can move under an open pairing screen.
    public async Task<Uri> EnsureStarted(WebHostFiles files, CancellationToken cancellationToken)
    {
        // The watchdog first, so a start that fails, at its address read, its unpacking or its bind, is tried again: the
        // watchdog was armed only after a bind that worked. Its retry binds alone, and the page is read at its first
        // request then. A canceled start asks nothing, as nobody waits for it, and a Stop that came meanwhile stands.
        int stopCount;
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            stopCount = _stopCount;
        }

        try {
            StartWatchdog();
            return await Start(files, cancellationToken).Vhc();
        }
        catch {
            // tried again by the watchdog, unless canceled, as nobody waits for it, or a Stop came meanwhile
            lock (_lock) {
                if (!cancellationToken.IsCancellationRequested && !_disposed && _stopCount == stopCount)
                    _isStartRequested = true;
            }

            throw;
        }
    }

    private async Task<Uri> Start(WebHostFiles files, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var addresses = await GetAddresses().Vhc();
        cancellationToken.ThrowIfCancellationRequested();

        // The page before the socket: an unpacking that fails belongs to whoever called EnsureStarted
        // rather than to whichever request happened to arrive first. The first read of index.html is
        // what extracts the page. A build that placed no page still serves the API, which is all the
        // window needs; a request for the page then fails naming the missing file. The miss is looked
        // for, and warned about, once. Only while nothing is bound: a host the watchdog bound after an unpacking that
        // failed reads its page at the first request, where each poll's start unpacked it again.
        if (GetListeners().Count == 0)
            await files.PrepareIndexHtml(cancellationToken).Vhc();

        bool wasBound;
        lock (_lock) {
            // canceled by now, it binds nothing: nobody waits for it
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            _bindCount++; // a watchdog's read from before this start is older, whether this start binds or confirms
            wasBound = _listeners.Count > 0;
            _addresses = addresses;
            try {
                if (!wasBound || !addresses.ToHashSet().SetEquals(_listeners.Select(x => x.Address))) {
                    BindListeners(addresses);
                    _isRetryFailing = false;
                }

                // a bound host is a wanted one, a Stop during the unpacking or not; a bind that failed asks through the
                // start's failure, which a Stop takes back
                _isStartRequested = true;
            }
            finally {
                // the listeners as they are, also after a bind that failed: a pairing screen whose LAN went showed
                // the old address, which nothing answered any more
                _urls = _listeners.Select(x => access.BuildUrl(x.Address, _port)).ToArray();
            }
        }

        if (wasBound)
            await RestartIfUnreachable(cancellationToken).Vhc();

        // none where the check let a listener go and bound nothing, or a Stop came: the first of none threw
        // IndexOutOfRangeException
        return _urls.FirstOrDefault() ??
               throw new InvalidOperationException("The web host could not be bound on any address.");
    }

    // The local host's address never moves, so it is read once. The remote one re-reads every time: a
    // network can change under an open screen. Never 0.0.0.0 - the printed address is the contract, and
    // no VPN's tunnel, the app's own included, may carry a control page: GetLanAddresses knows a tunnel
    // by its type, whatever the app named its adapter. A box with no screen's page, open until its password is
    // set, is never on a public address, as a server's or a router's internet side: it is its network's.
    private async Task<IReadOnlyList<IPAddress>> GetAddresses()
    {
        if (!isRemote)
            return [IPAddress.Loopback];

        var addresses = await GetLanAddresses().Vhc();
        return access.UsesPassword ? NonPublicAddresses(addresses) : addresses;
    }

    internal static IReadOnlyList<IPAddress> NonPublicAddresses(IReadOnlyList<IPAddress> addresses)
    {
        return addresses.Where(x => IpNetwork.NonPublicNetworks.Any(y => y.Contains(x))).ToArray();
    }

    // the device's LAN addresses, which a test gives instead
    internal Func<Task<IReadOnlyList<IPAddress>>> GetLanAddresses { get; set; } =
        () => IPAddressUtil.GetLanAddresses(AddressFamily.InterNetwork);

    // Keeps a listener whose address is still advertised, drops the ones that are not, adds the rest. A
    // phone paired before its address moved stays paired: the token and the port are the host's, not
    // the listener's. Under the lock.
    private void BindListeners(IReadOnlyList<IPAddress> addresses, LogLevel bindFailureLevel = LogLevel.Warning)
    {
        _bindCount++;
        _port = ResolvePort();
        access.BindToken();

        var kept = _listeners.Where(x => addresses.Contains(x.Address)).ToList();
        foreach (var listener in _listeners.Except(kept))
            listener.Dispose();

        // The ones let go leave at once: a bind below that throws, as the free port's lookup on an address the device
        // lost meanwhile, left them in, and the host showed their addresses and took itself for bound.
        _listeners = kept;

        var wanted = addresses.Where(x => kept.All(y => !y.Address.Equals(x))).ToArray();
        var added = TryBind(wanted, _port, bindFailureLevel, out var lastError);

        // The configured port is a contract, but a port nothing can take is worse than one a developer
        // has to look up: a TV that can print no address pairs with nobody. So when it is the whole
        // remote side that could not come up, take a free port instead and keep the feature working.
        // Only then - a listener already serving on the pinned port must not be moved under a screen
        // that is showing its address.
        if (isRemote && kept.Count == 0 && added.Count == 0 && wanted.Length > 0) {
            _port = VhUtils.GetFreeTcpEndPoint(wanted[0]).Port;
            VhLogger.Instance.Log(bindFailureLevel,
                "Remote access could not take port {ConfiguredPort}; using {Port} instead.",
                createParams.WebHostPort, _port);

            added = TryBind(wanted, _port, bindFailureLevel, out lastError);
        }

        _listeners = [.. kept, .. added];
        if (_listeners.Count == 0)
            throw new InvalidOperationException("The web host could not be bound on any address.", lastError);
    }

    // An address that vanished between the enumeration and the bind is logged and skipped; the others
    // still serve. None at all is the caller's problem, not this one's.
    private List<WebServerListener> TryBind(IReadOnlyList<IPAddress> addresses, int port, LogLevel failureLevel,
        out Exception? lastError)
    {
        lastError = null;
        var bound = new List<WebServerListener>();
        foreach (var address in addresses) {
            var listener = new WebServerListener(isRemote ? "remote" : "local", address, port,
                () => createServer(address.ToString(), port));
            try {
                listener.Start();
                bound.Add(listener);
            }
            catch (Exception ex) {
                lastError = ex;
                VhLogger.Instance.Log(failureLevel, ex, "Could not bind the web host on {EndPoint}.",
                    new IPEndPoint(address, port));
                listener.Dispose();
            }
        }

        return bound;
    }

    // The port to bind on now. The local listener is nobody's contract - its address reaches the web
    // view through EnsureStarted - so it asks again on every bind and takes the configured port when it
    // is free, whatever the OS gives when it is not. The remote one is the opposite: the configured
    // port is what a UI developer's dev-server config names, so it is chosen once and then never moves,
    // and a screen showing an address keeps it. BindListeners is the only thing that may overrule that,
    // and only when no address at all could take it.
    private int ResolvePort()
    {
        var configuredPort = createParams.WebHostPort;
        if (!isRemote)
            return VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback, configuredPort).Port;

        return _port == 0 ? configuredPort : _port;
    }

    // Recovery for whichever listeners this host has. Armed at the first EnsureStarted and never
    // disarmed: a host that was stopped wants nothing, so a tick does nothing.
    private void StartWatchdog()
    {
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _watchdogTimer ??= new Timer(state => _ = RestartIfDown(), null, WatchdogInterval, WatchdogInterval);
        }
    }

    // The listeners alive right now. One that was released is not in it, which is what keeps recovery
    // from reviving a host the screen let go of.
    private IReadOnlyList<WebServerListener> GetListeners()
    {
        lock (_lock) {
            return _listeners;
        }
    }

    // The one recovery path. A listener that is gone is dropped and bound again through
    // BindListeners, never restarted where it stood: whatever took it down may have taken its port
    // with it, and BindListeners is the only thing allowed to pick another one - it is also what
    // retries an address that failed to bind last time, since _addresses says what should be up.
    // An address the device no longer has (not in present) waits: a bind there fails every time, and
    // _addresses keeps it, so the first signal that finds it back binds it. Returns whether anything
    // was rebound. Under the lock. A wanted host with no listener at all goes through RetryStart instead.
    private bool RebindListeners(IReadOnlyList<WebServerListener> lost, IReadOnlyList<IPAddress> present)
    {
        if (_disposed || _addresses.Count == 0)
            return false;

        // the signal may have judged listeners this host has already replaced or let go of
        var dead = _listeners.Where(lost.Contains).ToArray();
        var alive = _listeners.Except(dead).ToArray();
        var wanted = _addresses.Where(present.Contains).ToArray();
        if (dead.Length == 0 && wanted.All(x => alive.Any(y => y.Address.Equals(x))))
            return false;

        VhLogger.Instance.LogWarning(
            "The {Name} web host is short of listeners; binding again. Dead: {Dead}, Alive: {Alive}, Wanted: {Wanted}",
            isRemote ? "remote" : "local", dead.Length, alive.Length, wanted.Length);

        _listeners = alive;
        foreach (var listener in dead)
            listener.Dispose();

        // none of its addresses on the device: nothing can bind until one is back
        try {
            if (wanted.Length > 0)
                BindListeners(wanted);
        }
        finally {
            // the listeners as they are, also after a bind that failed, which left the old addresses until a tick
            _urls = _listeners.Select(x => access.BuildUrl(x.Address, _port)).ToArray();
        }

        return true;
    }

    // the timer's watchdog tick, let go while another is under way
    private async Task RestartIfDown()
    {
        if (!_tickGate.Wait(0))
            return;

        await RunTick().Vhc();
    }

    // a tick in its turn, whose failure says so once until a tick works again
    private async Task RunTick()
    {
        try {
            await RestartIfDownCore().Vhc();
            _isWatchdogFailing = false;
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(_isWatchdogFailing ? LogLevel.Debug : LogLevel.Error, ex,
                "The web host's watchdog failed.");
            _isWatchdogFailing = true;
        }
        finally {
            _tickGate.Release();
        }
    }

    // Watchdog: each listener's own state, which costs no network; the device's addresses are read
    // while one it wants has no live listener, to see whether it is back, and by a bound always-on remote
    // host at every tick: an address can move under a listener that still listens, whose socket outlives
    // it. Tell the caller, so assets interrupted by the outage are loaded again even when the main
    // document had already finished loading - and so a caller asks for the address again, which is how it
    // follows a moved port or address.
    private async Task RestartIfDownCore()
    {
        if (IsStartPending()) {
            await RetryStart().Vhc();
            return;
        }

        // A bound always-on remote host takes the LAN as it is, its lost listeners' addresses included: the
        // addresses it asked for before may be gone, and another may have come. A host a pairing screen holds
        // follows the LAN through the screen's poll
        var lost = FindLostListeners();
        var isFollowing = isRemote && createParams.IsAlwaysOn && GetListeners().Count > 0;
        if (lost == null && !isFollowing)
            return;

        int bindCount;
        lock (_lock)
            bindCount = _bindCount;

        var present = await GetAddresses().Vhc();
        bool restarted;
        lock (_lock) {
            if (_bindCount != bindCount)
                return;

            restarted = isFollowing ? FollowAddresses(lost ?? [], present) : RebindListeners(lost ?? [], present);
        }

        if (restarted)
            Restarted?.Invoke(this, EventArgs.Empty);
    }

    // The device's addresses as they are, as EnsureStarted takes them: a live listener on an address still there
    // stays, so a phone paired on it stays paired; a dead one goes, and the rest are bound. A LAN that is gone takes the
    // listeners, whose addresses nothing answers, and RetryStart binds the host once one is back. Under the lock.
    private bool FollowAddresses(IReadOnlyList<WebServerListener> lost, IReadOnlyList<IPAddress> present)
    {
        if (_disposed || _listeners.Count == 0)
            return false;

        var dead = _listeners.Where(lost.Contains).ToArray();
        if (dead.Length == 0 && present.ToHashSet().SetEquals(_listeners.Select(x => x.Address))) {
            _addresses = present;
            return false;
        }

        VhLogger.Instance.LogInformation(
            "The remote web host binds again on the device's addresses. Dead: {Dead}, Addresses: {Addresses}",
            dead.Length, present.Count);
        _listeners = _listeners.Except(dead).ToArray();
        foreach (var listener in dead)
            listener.Dispose();

        _addresses = present;
        try {
            if (present.Count > 0) {
                BindListeners(present);
                _isRetryFailing = false;
            }
            else {
                foreach (var listener in _listeners)
                    listener.Dispose();

                _listeners = [];
            }
        }
        finally {
            _urls = _listeners.Select(x => access.BuildUrl(x.Address, _port)).ToArray();
        }

        // nothing came back where the LAN is gone: no caller is to ask again yet
        return present.Count > 0;
    }

    // a start asked for that has no listener, as one that bound nothing
    private bool IsStartPending()
    {
        lock (_lock)
            return !_disposed && _isStartRequested && _listeners.Count == 0;
    }

    // The bind of a start that bound nothing, on the addresses the device has now; none yet waits for the next tick,
    // and a stop or a start in between ends it.
    private async Task RetryStart()
    {
        var addresses = await GetAddresses().Vhc();
        if (addresses.Count == 0)
            return;

        lock (_lock) {
            if (_disposed || !_isStartRequested || _listeners.Count > 0)
                return;

            _addresses = addresses;
            try {
                BindListeners(addresses, _isRetryFailing ? LogLevel.Debug : LogLevel.Warning);
            }
            catch (Exception ex) {
                VhLogger.Instance.Log(_isRetryFailing ? LogLevel.Debug : LogLevel.Warning, ex,
                    "The {Name} web host could not bind again; it tries at the next tick.",
                    isRemote ? "remote" : "local");

                _isRetryFailing = true;
                return;
            }
            finally {
                _urls = _listeners.Select(x => access.BuildUrl(x.Address, _port)).ToArray();
            }

            _isRetryFailing = false;
        }

        VhLogger.Instance.LogInformation("The {Name} web host is bound again, on the addresses the device has now.",
            isRemote ? "remote" : "local");

        Restarted?.Invoke(this, EventArgs.Empty);
    }

    // The listeners that stopped, or null while every address this host wants has a live one
    private IReadOnlyList<WebServerListener>? FindLostListeners()
    {
        lock (_lock) {
            // a host nobody asks for is not brought back: a start whose bind failed after a Stop left its addresses
            var lost = _listeners.Where(x => !x.IsListening).ToArray();
            var isShort = lost.Length > 0 || _listeners.Count < _addresses.Count;
            return !_disposed && _isStartRequested && _addresses.Count > 0 && isShort ? lost : null;
        }
    }

    // Only on concrete signals (a resume, a page that failed to connect), never periodically. The
    // probes await, so they run outside the lock and the listeners they judged are matched under it:
    // two overlapping signals rebind once, not twice. A cancel ends the check, rebinding nothing.
    private async Task RestartIfUnreachable(CancellationToken cancellationToken)
    {
        var unreachable = new List<WebServerListener>();
        foreach (var listener in GetListeners())
            if (!await listener.IsReachable(cancellationToken).Vhc())
                unreachable.Add(listener);

        if (unreachable.Count == 0)
            return;

        var present = await GetAddresses().Vhc();
        bool restarted;
        lock (_lock) {
            // nothing rebound once the caller has gone
            cancellationToken.ThrowIfCancellationRequested();
            restarted = RebindListeners(unreachable, present);
        }

        if (restarted)
            Restarted?.Invoke(this, EventArgs.Empty);
    }

    // a watchdog's tick when a test asks for it, after the timer's one under way
    internal async Task WatchdogTick()
    {
        await _tickGate.WaitAsync().Vhc();
        await RunTick().Vhc();
    }

    // Every listener bound again, as recovery binds a dead one - a new local token, perhaps a new
    // port: a test's way to a rebind, on the addresses as they were asked for.
    internal void Rebind()
    {
        bool restarted;
        lock (_lock)
            restarted = RebindListeners(_listeners, _addresses);

        if (restarted)
            Restarted?.Invoke(this, EventArgs.Empty);
    }

    // No early-out on an empty listener list: a host whose last rebind bound nothing still wants its
    // addresses, and it is exactly that intent Stop has to take away. Clearing _isStartRequested and
    // _addresses is what ends recovery; disposing an empty list costs nothing.
    public void Stop()
    {
        lock (_lock) {
            if (createParams.IsAlwaysOn)
                return;

            foreach (var listener in _listeners)
                listener.Dispose();

            _listeners = [];
            _addresses = [];
            _urls = [];
            _isStartRequested = false;
            _isRetryFailing = false;
            _stopCount++;
            _bindCount++;
        }
    }

    public void Dispose()
    {
        // Under the lock so a watchdog tick that already fired can't restart a stopped listener.
        lock (_lock) {
            if (_disposed)
                return;

            _disposed = true;
            _watchdogTimer?.Dispose();
            _watchdogTimer = null;
            foreach (var listener in _listeners)
                listener.Dispose();

            _listeners = [];
            _addresses = [];
            _urls = [];
        }
    }
}
