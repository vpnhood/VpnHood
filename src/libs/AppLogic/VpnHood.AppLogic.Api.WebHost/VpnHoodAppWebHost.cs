using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.WebHost.Controllers;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Graphics;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Api.WebHost;

// One host, made twice: the local one binds loopback for the app itself, the remote one binds
// every advertised LAN address for a phone that paired. They serve the same UI and the same API and
// differ only in where they bind, which token they ask for, and who ends them - so what they share
// is everything below, and what differs is the flag. The listener state machine itself is
// WebServerListener, once. Nothing is bound, and nothing is unpacked, until EnsureStarted is called.
// Plain HTTP: no trusted certificate names a LAN address, a self-signed one teaches people to click
// through warnings, and public names resolving to private addresses (Plex's way) need DNS and renewals.
internal class VpnHoodAppWebHost : IAppWebHost
{
    // The pairing: a short token in the QR's address that becomes a cookie on the first hit. Eight
    // characters from an alphabet without 0/O/1/l, since someone may type it from the screen. One per
    // run of the app, like the port: made at the first bind and kept across stop and start, so a phone
    // that paired earlier in this run gets back in without a scan when the screen is opened again (an
    // accidental Back on the TV would otherwise cost a rescan). The screen still decides when anything
    // is reachable at all; only a restart makes a new token, and nothing is persisted, so it never
    // becomes a standing credential for the install.
    private const string PairQueryName = "pair";
    private const string PairCookieName = "vh-pair";
    private const string BearerPrefix = "Bearer ";
    private const string PairAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int PairTokenLength = 8;

    // The local listener's token, made at each bind and carried after "#" (LocalApiToken), which an
    // API call sends back as a bearer header; long, since nobody types it.
    private const int LocalTokenBytes = 32;

    // A box with no screen's sign-in (WebHostCreateParams.Password): a form posted here, and the session it gives as an
    // HttpOnly cookie, kept 400 days, the most a browser keeps one: a router's page is opened now and then, and a sign-in
    // each time would be a chore. The password's next change ends it, which the person can make at any time.
    private const string SignInPath = "/sign-in";
    private const string SessionCookieName = "vh-session";
    private const int SessionCookieMaxAge = 400 * 24 * 60 * 60;
    private const int SignInFormMaxLength = 4096; // a password of 128 characters, form-encoded, with room to spare

    // Where the UI's files are served, by name, out of the same provider the app's own UI reads.
    private const string AssetsPrefix = "assets/";

    // The page's loading screen where the theme names no colours: the page's own dark look.
    private const string DefaultBackgroundColor = "#1b1e3a";
    private const string DefaultBarColor = "#ffffff";

    // A file whose name carries a hash of its content: Vite's "name-<8>.ext", the .NET browser build's
    // "name.<10>.ext" (dotnet.native.<hash>.wasm). index.html, main.js and dotnet.js keep their names.
    private static readonly Regex FingerprintRegex = new(@"(-[a-z0-9_-]{8}|\.[a-z0-9]{10})\.[a-z0-9]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PresenceWindow = TimeSpan.FromSeconds(5);

    private readonly WebHostCreateParams _createParams;
    private readonly IAssetProvider _webRoot;
    private readonly IAssetProvider? _uiAssetProvider;
    private readonly bool _isRemote;
    private readonly string _nocache = Environment.TickCount64.ToString();
    private string? _indexHtml;
    private bool _isIndexHtmlMissing;

    // Guards the listeners, their port and token, the advertised addresses and _disposed; each
    // listener locks itself.
    private readonly Lock _lock = new();

    // Presence, not sessions: a paired page polls every second, so an address seen within the window
    // is a device that is on, and a closed tab ages out. Keyed by address, so two browsers on one
    // phone count once. Fed by every request that passed the pairing.
    private readonly ConcurrentDictionary<IPAddress, DateTime> _clients = new();

    private IReadOnlyList<WebServerListener> _listeners = []; // replaced whole, never mutated

    // The sign-in page as made, by its language and whether it says the password was wrong: made again only for a
    // language not seen yet, so a flood of requests reads no files.
    private readonly ConcurrentDictionary<string, string> _signInPages = new();

    // What the last EnsureStarted asked for, which is not what _listeners holds: a listener can die or
    // fail to bind. Recovery aims at this, so a listener that is gone is missed even when nothing is
    // left to notice it. Empty until the first EnsureStarted and again after a Stop.
    private IReadOnlyList<IPAddress> _addresses = [];

    // The intent to run, from a start until a Stop, which is what keeps the watchdog from reviving a host the screen
    // let go of. Not _addresses: a start that bound nothing, as with no LAN yet, asked for none, so it looked like a
    // stopped host, and the watchdog let it be; the watchdog binds it once it has an address.
    private bool _isStartRequested;

    // a retry that fails says so once, until the host binds or stops: the watchdog tries every five seconds
    private bool _isRetryFailing;
    private IReadOnlyList<Uri> _urls = [];
    private Timer? _watchdogTimer;
    private int _port;
    private string? _token; // of this host's kind: the pairing, or the local token (the constants above)
    private bool _disposed;

    // The app's own API object, put on HTTP by the route table: one instance, every transport, so a
    // paired browser and the device's own UI cannot drift apart.
    private VpnHoodApi Api => _createParams.Api;

    // Up for the life of the process whether or not anything asked, and refusing to stop because
    // nothing holds it that could let go. The app decides which host gets it, and this one obeys.
    public bool IsAlwaysOn { get; }

    // Whether a caller must carry this host's token: the pairing, or the local token on an API call.
    // The app's rule, not this host's: false is the developer's open door.
    private bool IsTokenRequired => _createParams.IsTokenRequired;

    // A box with no screen asks for its password in place of a pairing; the developer's open door asks for neither.
    private RemoteAccessPassword? Password => _isRemote && IsTokenRequired ? _createParams.Password : null;
    private bool IsPairingRequired => _isRemote && IsTokenRequired && _createParams.Password == null;

    // Only where a page may legitimately come from somewhere else: a developer's dev server talking to
    // a device. A screen-held pairing keeps the Origin check, since the phone is served that page by
    // this very address.
    private bool AllowAnyOrigin => _isRemote && !IsTokenRequired;

    public bool IsActive => !_disposed && (IsAlwaysOn || _listeners.Count > 0); // a disposed always-on one was still on

    // Those of the last EnsureStarted; nothing here touches the network.
    public IReadOnlyList<Uri> Urls => _urls;

    public IReadOnlyList<IPAddress> ConnectedDevices {
        get {
            var threshold = DateTime.UtcNow - PresenceWindow;
            foreach (var stale in _clients.Where(x => x.Value < threshold).Select(x => x.Key).ToArray())
                _clients.TryRemove(stale, out _);

            return [.. _clients.Keys];
        }
    }

    // Raised after a listener came back, outside any lock so UI subscribers can dispatch. A page
    // loaded from it reloads on it; a phone on a remote listener simply retries.
    public event EventHandler? Restarted;

    internal VpnHoodAppWebHost(WebHostCreateParams createParams, bool isRemote)
    {
        _createParams = createParams;
        _webRoot = createParams.WebRoot;
        _uiAssetProvider = createParams.UiAssetProvider;
        _isRemote = isRemote;

        IsAlwaysOn = createParams.IsAlwaysOn;

        AppUiContext.OnResumed += AppUiContextOnResumed;
        if (isRemote)
            AppUiContext.OnChanged += AppUiContextOnChanged;
    }

    // One real connect per listener on every resume, off the UI thread: iOS suspends the process and
    // can close a socket meanwhile.
    private void AppUiContextOnResumed(object? sender, EventArgs e)
    {
        Task.Run(async () => {
            try {
                // a start that bound nothing binds now if it can, where the resume found no listener to look at
                if (IsStartPending())
                    await RetryStart().Vhc();
                else
                    await RestartIfUnreachable(CancellationToken.None).Vhc();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "The web host's resume check failed.");
            }
        });
    }

    // The activity or window that owned the pairing screen is gone, so the screen is too. Remote only:
    // the local host outlives every UI context, since the next one loads from it.
    private void AppUiContextOnChanged(object? sender, EventArgs e)
    {
        if (AppUiContext.Context == null)
            StopInternal();
    }

    // The address to load, bound and answering by the time it returns. The first call unpacks the UI
    // and binds; a later one is the caller's own "unreachable" signal and costs one real connect. The
    // remote host also follows its addresses, which can move under an open pairing screen.
    public async Task<Uri> EnsureStarted(CancellationToken cancellationToken)
    {
        var addresses = await GetAddresses().Vhc();
        cancellationToken.ThrowIfCancellationRequested();

        // The intent and the watchdog first, so a start that fails, at its unpacking or its bind, is tried again: the
        // watchdog was armed only after a bind that worked. Its retry binds alone, and the page is read at its first
        // request then. A canceled start gives the intent back as it was, as nobody waits for it.
        bool wasRequested;
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            wasRequested = _isStartRequested;
            _isStartRequested = true;
        }

        StartWatchdog();

        // The page before the socket: an unpacking that fails belongs to whoever called EnsureStarted
        // rather than to whichever request happened to arrive first. The first read of index.html is
        // what extracts the page. A build that placed no page still serves the API, which is all the
        // window needs; a request for the page then fails naming the missing file. The miss is looked
        // for, and warned about, once. Only while nothing is bound: a host the watchdog bound after an unpacking that
        // failed reads its page at the first request, where each poll's start unpacked it again.
        if (_indexHtml == null && !_isIndexHtmlMissing && GetListeners().Count == 0) {
            try {
                _indexHtml = await TryReadIndexHtml(cancellationToken).Vhc();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                // it may clear the intent, never set it: a Stop that came meanwhile stands
                lock (_lock)
                    _isStartRequested &= wasRequested;

                throw;
            }
        }

        bool wasBound;
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _isStartRequested = true; // again, as a bound host is a wanted one, a Stop during the unpacking or not
            wasBound = _listeners.Count > 0;
            _addresses = addresses;
            try {
                if (!wasBound || !addresses.ToHashSet().SetEquals(_listeners.Select(x => x.Address))) {
                    BindListeners(addresses);
                    _isRetryFailing = false;
                }
            }
            finally {
                // the listeners as they are, also after a bind that failed: a pairing screen whose LAN went showed
                // the old address, which nothing answered any more
                _urls = _listeners.Select(x => BuildUrl(x.Address)).ToArray();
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
        if (!_isRemote)
            return [IPAddress.Loopback];

        var addresses = await GetLanAddresses().Vhc();
        return Password != null ? NonPublicAddresses(addresses) : addresses;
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
        _port = ResolvePort();
        _token = _isRemote
            ? IsPairingRequired ? _token ?? CreatePairToken() : null
            : CreateLocalToken();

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
        if (_isRemote && kept.Count == 0 && added.Count == 0 && wanted.Length > 0) {
            _port = VhUtils.GetFreeTcpEndPoint(wanted[0]).Port;
            VhLogger.Instance.Log(bindFailureLevel,
                "Remote access could not take port {ConfiguredPort}; using {Port} instead.",
                _createParams.WebHostPort, _port);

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
            var listener = new WebServerListener(_isRemote ? "remote" : "local", address, port,
                () => CreateWebServer(address.ToString(), port));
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
        var configuredPort = _createParams.WebHostPort;
        if (!_isRemote)
            return VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback, configuredPort).Port;

        return _port == 0 ? configuredPort : _port;
    }

    // A browser caches by URL, so a value of this run rides along on the local address and a page
    // it cached in an earlier run is never served again, and the local token rides after "#". A
    // phone gets the pairing token instead, once, from the QR; a developer's listeners ask for none.
    private Uri BuildUrl(IPAddress address)
    {
        var endPoint = new IPEndPoint(address, _port);
        var query = _isRemote
            ? IsPairingRequired ? $"?{PairQueryName}={_token}" : ""
            : $"?nocache={_nocache}{LocalApiToken.Fragment(_token ?? throw new InvalidOperationException("The local listener has no token."))}";

        return new Uri($"http://{endPoint}/{query}");
    }

    private static string CreatePairToken()
    {
        return new string(RandomNumberGenerator.GetItems<char>(PairAlphabet, PairTokenLength));
    }

    private static string CreateLocalToken()
    {
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(LocalTokenBytes));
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
            _isRemote ? "remote" : "local", dead.Length, alive.Length, wanted.Length);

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
            _urls = _listeners.Select(x => BuildUrl(x.Address)).ToArray();
        }

        return true;
    }

    // Watchdog: each listener's own state, which costs no network; the device's addresses are read
    // only while one it wants has no live listener, to see whether it is back. Tell the caller, so
    // assets interrupted by the outage are loaded again even when the main document had already
    // finished loading - and so a caller asks for the address again, which is how it follows a moved
    // port.
    private async Task RestartIfDown()
    {
        try {
            if (IsStartPending()) {
                await RetryStart().Vhc();
                return;
            }

            var lost = FindLostListeners();
            if (lost == null)
                return;

            var present = await GetAddresses().Vhc();
            bool restarted;
            lock (_lock)
                restarted = RebindListeners(lost, present);

            if (restarted)
                Restarted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The web host's watchdog failed.");
        }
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
                    _isRemote ? "remote" : "local");

                _isRetryFailing = true;
                return;
            }
            finally {
                _urls = _listeners.Select(x => BuildUrl(x.Address)).ToArray();
            }

            _isRetryFailing = false;
        }

        VhLogger.Instance.LogInformation("The {Name} web host is bound again, on the addresses the device has now.",
            _isRemote ? "remote" : "local");

        Restarted?.Invoke(this, EventArgs.Empty);
    }

    // The listeners that stopped, or null while every address this host wants has a live one
    private IReadOnlyList<WebServerListener>? FindLostListeners()
    {
        lock (_lock) {
            var lost = _listeners.Where(x => !x.IsListening).ToArray();
            var isShort = lost.Length > 0 || _listeners.Count < _addresses.Count;
            return !_disposed && _addresses.Count > 0 && isShort ? lost : null;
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

    // A remote caller stopping this is cutting its own line, and that is deliberate: it is the "unpair
    // this device" button, and the phone finding the connection gone is the confirmation. A stopped
    // host is not revived by a poll - the caller checks IsActive first - only by an explicit start.
    public Task Stop(CancellationToken cancellationToken)
    {
        _ = cancellationToken; // dropping listeners is synchronous and cannot be abandoned half-way
        StopInternal();
        return Task.CompletedTask;
    }

    // No early-out on an empty listener list: a host whose last rebind bound nothing still wants its
    // addresses, and it is exactly that intent Stop has to take away. Clearing _isStartRequested and
    // _addresses is what ends recovery; disposing an empty list costs nothing.
    private void StopInternal()
    {
        lock (_lock) {
            if (IsAlwaysOn)
                return;

            foreach (var listener in _listeners)
                listener.Dispose();

            _listeners = [];
            _addresses = [];
            _urls = [];
            _isStartRequested = false;
            _isRetryFailing = false;
        }
    }

    public void Dispose()
    {
        AppUiContext.OnResumed -= AppUiContextOnResumed;
        AppUiContext.OnChanged -= AppUiContextOnChanged;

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

    // Watson's pre-routing hook, on every listener. Two checks stand in front of every request, the
    // app's own page included, because CORS governs READING a reply and not sending one: a page on
    // any site can post to an address it guesses, and without these the routes that take their
    // parameters in the query string (connect, disconnect, the intents that open OS settings) would be
    // obeyed while the browser merely hid the answer.
    //
    // 1. Host must name the address this listener bound to. DNS rebinding walks a real browser here
    //    under a stranger's name, and the page then reads replies as same-origin. "localhost" is
    //    allowed on a loopback listener, since the dev server dials it by that name and no one else
    //    can point that name at this machine.
    // 2. An Origin, when it is there, must be one we allow - which includes the pages this server
    //    itself served. A cross-site request always carries its real Origin, so this is the line
    //    between the app's own UI and any other tab.
    //
    // A loopback call to the API must also carry the local token, which the API's routes check
    // themselves (RefuseWithoutLocalToken), so no path reaches a route without it.
    //
    // A remote request must also carry the pairing, unless a developer holds the port open. The same
    // token, three ways: in the query once, from the QR, which becomes an HttpOnly cookie for a
    // browser; that cookie afterwards; or a bearer header, for a native client that runs no cookie jar
    // and wants no redirect. The cookie is SameSite=Lax, not Strict: the phone arrives by a navigation
    // from a camera or scanner app, and Strict can be withheld on the redirect that follows, which
    // would hand the hint page to someone who just scanned correctly. Lax still withholds the cookie
    // from a cross-site POST or XHR, and the Origin gate above covers the rest. A header cannot be sent
    // cross-site without a preflight this server refuses, so it needs no such care. Only a request that
    // passed all of it counts as presence, so a scanner is never "connected".
    private async Task<bool> OnPreRouting(HttpContextBase ctx, string boundHost)
    {
        var hostHeader = ctx.Request.RetrieveHeaderValue("Host");
        if (!IsExpectedHost(hostHeader, boundHost)) {
            await ctx.SendPlainText("This address is not one the device is listening on.", (int)HttpStatusCode.Forbidden).Vhc();
            return true;
        }

        var origin = ctx.Request.Headers.Get("Origin");
        if (!string.IsNullOrEmpty(origin) && !CorsMiddleware.IsAllowedOrigin(origin, hostHeader, AllowAnyOrigin)) {
            await ctx.SendPlainText("A page on another site cannot use this API.", (int)HttpStatusCode.Forbidden).Vhc();
            return true;
        }

        if (!ctx.IsRemote())
            return false;

        if (Password is { } password) {
            if (await RefuseWithoutPassword(ctx, password).Vhc())
                return true;
        }
        else if (IsTokenRequired) {
            var pairToken = _token;
            if (ctx.Request.QuerystringExists(PairQueryName) && TokenEquals(ctx.Request.RetrieveQueryValue(PairQueryName), pairToken)) {
                ctx.Response.StatusCode = (int)HttpStatusCode.Found;
                ctx.Response.Headers.Add("Set-Cookie", $"{PairCookieName}={pairToken}; Path=/; HttpOnly; SameSite=Lax");
                ctx.Response.Headers.Add("Location", "/");
                await ctx.Response.Send(ctx.Token).Vhc();
                return true;
            }

            if (!TokenEquals(ctx.GetCookie(PairCookieName), pairToken) && !TokenEquals(GetBearerToken(ctx), pairToken)) {
                await ctx.SendPlainText("Scan the code on the TV, or type the full address shown under it.", (int)HttpStatusCode.Unauthorized).Vhc();
                return true;
            }
        }

        if (IPAddress.TryParse(ctx.Request.Source.IpAddress, out var ipAddress))
            _clients[ipAddress] = DateTime.UtcNow;

        return false;
    }

    // A box with no screen (WebHostCreateParams.Password): open until a password is set, then a browser signs in once and
    // keeps its session. The UI's files stay open, as the sign-in page draws the app's logo from them, and they hold
    // nothing of the person's. A call of the page's own is refused, never answered with the sign-in page, which only a
    // navigation shows. True when it answered.
    private async Task<bool> RefuseWithoutPassword(HttpContextBase ctx, RemoteAccessPassword password)
    {
        if (!password.IsSet || password.IsSession(ctx.GetCookie(SessionCookieName)))
            return false;

        // the UI's files, read only, by the path as routing serves them
        var method = ctx.Request.Method;
        if (method is WatsonWebserver.Core.HttpMethod.GET or WatsonWebserver.Core.HttpMethod.HEAD &&
            ctx.Request.Url.Uri.LocalPath.StartsWith("/" + AssetsPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var path = ctx.Request.Url.RawWithoutQuery;

        if (method == WatsonWebserver.Core.HttpMethod.POST &&
            path.Equals(SignInPath, StringComparison.OrdinalIgnoreCase)) {
            await SignIn(ctx, password).Vhc();
            return true;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) {
            await ctx.SendPlainText("Sign in to this page first.", (int)HttpStatusCode.Unauthorized).Vhc();
            return true;
        }

        await SendSignInPage(ctx, isWrongPassword: false).Vhc();
        return true;
    }

    // The sign-in form's post: a right password gets the session and a 303 to the page, which the browser follows with a
    // GET, so a reload never posts the password again; a wrong one gets the page again, saying so.
    private async Task SignIn(HttpContextBase ctx, RemoteAccessPassword password)
    {
        var form = ctx.Request.ContentLength is > 0 and <= SignInFormMaxLength ? ctx.Request.DataAsString : "";
        var session = await password.SignIn(ReadFormValue(form, "password") ?? "", ctx.Token).Vhc();
        if (session == null) {
            await SendSignInPage(ctx, isWrongPassword: true).Vhc();
            return;
        }

        ctx.Response.StatusCode = (int)HttpStatusCode.SeeOther;
        ctx.Response.Headers.Add("Set-Cookie",
            $"{SessionCookieName}={session}; Path=/; Max-Age={SessionCookieMaxAge}; HttpOnly; SameSite=Lax");
        ctx.Response.Headers.Add("Location", "/");
        await ctx.Response.Send(ctx.Token).Vhc();
    }

    // A field of the form a browser posted, application/x-www-form-urlencoded, or null where it has none
    private static string? ReadFormValue(string form, string name)
    {
        foreach (var pair in form.Split('&')) {
            var separator = pair.IndexOf('=');
            var key = separator < 0 ? pair : pair[..separator];
            if (Uri.UnescapeDataString(key.Replace('+', ' ')) == name)
                return separator < 0 ? "" : Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
        }

        return null;
    }

    // The page a browser that has not signed in gets, in the app's language and look, as index.html is given its name,
    // logo and colours; 401, as it answers a request that lacked the session
    private async Task SendSignInPage(HttpContextBase ctx, bool isWrongPassword)
    {
        var culture = CultureInfo.GetCultureInfo((await Api.App.GetState(ctx.Token).Vhc()).CurrentUiCultureInfo.Code);
        var key = $"{culture.Name}|{isWrongPassword}";
        var html = _signInPages.TryGetValue(key, out var made)
            ? made
            : _signInPages.GetOrAdd(key, await CreateSignInPage(culture, isWrongPassword, ctx.Token).Vhc());

        ctx.Response.StatusCode = (int)HttpStatusCode.Unauthorized;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        await ctx.Response.Send(html, ctx.Token).Vhc();
    }

    private async Task<string> CreateSignInPage(CultureInfo culture, bool isWrongPassword,
        CancellationToken cancellationToken)
    {
        using var english = await ReadWords("en", cancellationToken).Vhc();
        using var local = await ReadWords(culture.Name, cancellationToken).Vhc() ??
                          await ReadWords(culture.TwoLetterISOLanguageName, cancellationToken).Vhc();
        var (backgroundColor, accentColor) = await ReadThemeColors(cancellationToken).Vhc();
        return SignInPage.Create(new SignInPageWords {
                Description = Word(local, english, "REMOTE_ACCESS_SIGN_IN_DESC"),
                Password = Word(local, english, "PASSWORD"),
                SignIn = Word(local, english, "SIGN_IN"),
                WrongPassword = Word(local, english, "WRONG_PASSWORD"),
                ForgotPassword = Word(local, english, "REMOTE_ACCESS_FORGOT_PASSWORD")
            },
            appName: _createParams.AppName, logoUrl: LogoUrl, backgroundColor: backgroundColor, accentColor: accentColor,
            language: local != null ? culture.Name : "en",
            isRightToLeft: local != null && culture.TextInfo.IsRightToLeft, isWrongPassword: isWrongPassword);
    }

    // A culture's words, as the UI reads them from its files (locales/<culture>.json), or null where it has none
    private async Task<JsonDocument?> ReadWords(string cultureName, CancellationToken cancellationToken)
    {
        await using var stream = _uiAssetProvider != null
            ? await _uiAssetProvider.TryOpenReadAsync($"locales/{cultureName}.json", cancellationToken).Vhc()
            : null;
        return stream != null
            ? await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).Vhc()
            : null;
    }

    // the culture's word, else English's, as the UI falls back; the key where neither has it
    private static string Word(JsonDocument? local, JsonDocument? english, string key)
    {
        return ReadWord(local, key) ?? ReadWord(english, key) ?? key;
    }

    private static string? ReadWord(JsonDocument? words, string key)
    {
        return words != null && words.RootElement.TryGetProperty(key, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    // The API routes' guard (ApiRouteMapper): a loopback call carries the local token as a bearer
    // header, never as a cookie, which ignores ports - any local user listening on another loopback
    // port could be sent one. The promotion image needs none: the app downloads it from its server, and
    // it holds nothing secret. A remote call passed its pairing in OnPreRouting. True when it refused.
    private async Task<bool> RefuseWithoutLocalToken(HttpContextBase ctx)
    {
        if (ctx.IsRemote() || !IsTokenRequired || TokenEquals(GetBearerToken(ctx), _token) ||
            ctx.Request.Url.RawWithoutQuery.Equals(AppController.PromotionImagePath, StringComparison.OrdinalIgnoreCase))
            return false;

        await ctx.SendPlainText("The API needs the app's token, sent as a bearer header.",
            (int)HttpStatusCode.Unauthorized).Vhc();
        return true;
    }

    // The name the browser asked for, which is the Host header and nothing else: Watson's own
    // destination fields describe the listener, so they would agree with themselves whatever the
    // browser believed.
    private static bool IsExpectedHost(string? hostHeader, string boundHost)
    {
        var hostname = StripPort(hostHeader);
        if (hostname == null)
            return false;

        if (string.Equals(hostname, boundHost, StringComparison.OrdinalIgnoreCase))
            return true;

        // A loopback listener answers to its name too: the dev server's VITE_API_BASE_URL says
        // localhost, and that name reaches no one else's machine.
        return string.Equals(hostname, "localhost", StringComparison.OrdinalIgnoreCase) &&
               IPAddress.TryParse(boundHost, out var address) && IPAddress.IsLoopback(address);
    }

    private static string? StripPort(string? hostHeader)
    {
        if (string.IsNullOrEmpty(hostHeader))
            return null;

        // IPv6 arrives bracketed, "[::1]:9090", so the port is the colon after the bracket
        var closingBracket = hostHeader.LastIndexOf(']');
        var portSeparator = hostHeader.LastIndexOf(':');
        var hostname = portSeparator > 0 && portSeparator > closingBracket ? hostHeader[..portSeparator] : hostHeader;
        return hostname.Length > 1 && hostname[0] == '[' && hostname[^1] == ']' ? hostname[1..^1] : hostname;
    }

    private static string? GetBearerToken(HttpContextBase ctx)
    {
        var authorization = ctx.Request.Headers.Get("Authorization");
        return authorization != null && authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
            ? authorization[BearerPrefix.Length..].Trim()
            : null;
    }

    private static bool TokenEquals(string? presented, string? expected)
    {
        return presented != null && expected != null &&
               CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(presented), System.Text.Encoding.UTF8.GetBytes(expected));
    }

    private WebserverLite CreateWebServer(string host, int port)
    {
        var settings = new WebserverSettings(host, port);

        // Watson adds "Access-Control-Allow-Origin: *" and friends to every response that did not set
        // them itself. CorsMiddleware decides per origin, and "no header" is one of its answers.
        foreach (var header in new[] { "Access-Control-Allow-Origin", "Access-Control-Allow-Methods", "Access-Control-Allow-Headers" })
            settings.Headers.DefaultHeaders.Remove(header);

        var server = new WebserverLite(settings, DefaultRoute);
        server.Routes.PreRouting = ctx => OnPreRouting(ctx, host);

        // Every path of the contract, through its controller - CORS is handled centrally in the route mapper
        server
            .AddRouteMapper(AllowAnyOrigin, RefuseWithoutLocalToken)
            .AddApi(Api);

        return server;
    }

    private static bool IsFingerprinted(string localPath)
    {
        return FingerprintRegex.IsMatch(Path.GetFileName(localPath));
    }

    private async Task DefaultRoute(HttpContextBase context)
    {
        // Add CORS centrally for default route
        CorsMiddleware.AddCors(context, AllowAnyOrigin);

        if (context.Request.Url.RawWithoutQuery.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) {
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            await context.Response.Send(context.Token).Vhc();
            return;
        }

        // LocalPath is unescaped and normalized (no ".."), and a provider takes it as an asset path
        var localPath = context.Request.Url.Uri.LocalPath.TrimStart('/');

        // The UI's files - images, flags, fonts, documents, the words as locales/<culture>.json - by
        // name, out of the same provider the app's own UI reads; a paired phone's page has nothing
        // placed and fetches them from here. A miss is a miss, never the page: the page's own asset
        // provider takes 404 as "no such asset", which is how it asks for a fallback.
        if (localPath.StartsWith(AssetsPrefix, StringComparison.OrdinalIgnoreCase)) {
            await using var asset = _uiAssetProvider != null
                ? await _uiAssetProvider.TryOpenReadAsync(localPath[AssetsPrefix.Length..], context.Token).Vhc()
                : null;
            if (asset == null) {
                context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                await context.Response.Send(context.Token).Vhc();
                return;
            }

            await Send(context, localPath, asset, isFingerprinted: false).Vhc();
            return;
        }

        // index.html by its name is the page the root gets: the file as it lies is the template, which left the
        // app's name, logo and colours unfilled
        if (localPath.Equals("index.html", StringComparison.OrdinalIgnoreCase)) {
            await SendIndexHtml(context).Vhc();
            return;
        }

        // The page's own file, for this device and a paired one alike; any other path is
        // the UI's to route, and gets index.html.
        await using var file = await _webRoot.TryOpenReadAsync(localPath, context.Token).Vhc();
        if (file != null) {
            await Send(context, localPath, file, IsFingerprinted(localPath)).Vhc();
            return;
        }

        // the page as published holds its files compressed, as name.gz (_publish.ps1)
        await using var compressed = await _webRoot.TryOpenReadAsync(localPath + ".gz", context.Token).Vhc();
        if (compressed != null) {
            await SendCompressed(context, localPath, compressed, IsFingerprinted(localPath)).Vhc();
            return;
        }

        await SendIndexHtml(context).Vhc();
    }

    private async Task SendIndexHtml(HttpContextBase context)
    {
        // the charset said here too: a page without its own meta would garble a non-ASCII app name
        context.Response.ContentType = "text/html; charset=utf-8";
        // kept once read: a host bound after its start's unpacking failed reads the page here
        _indexHtml ??= await ReadIndexHtml(context.Token).Vhc();
        await context.Response.Send(_indexHtml, context.Token).Vhc();
    }

    private static async Task Send(HttpContextBase context, string name, Stream stream, bool isFingerprinted)
    {
        context.Response.ContentType = MimeTypeUtils.GetContentType(name);
        // A file whose name carries a hash of its content is a version and can be kept for good; any
        // other name is stable across versions and must be asked for again each time.
        context.Response.Headers["Cache-Control"] = isFingerprinted
            ? "public, max-age=31536000, immutable"
            : "no-cache";
        var memoryStream = new MemoryStream();
        await stream.CopyToAsync(memoryStream, context.Token).Vhc();
        await context.Response.Send(memoryStream.ToArray(), context.Token).Vhc();
    }

    // Sent as it lies, with Content-Encoding, to a browser that takes gzip - every one does, where
    // brotli goes only over HTTPS and this host is plain HTTP - and unpacked here for one that does not.
    private static async Task SendCompressed(HttpContextBase context, string name, Stream gzip, bool isFingerprinted)
    {
        context.Response.Headers["Vary"] = "Accept-Encoding";
        if (AcceptsGzip(context.Request)) {
            context.Response.Headers["Content-Encoding"] = "gzip";
            await Send(context, name, gzip, isFingerprinted).Vhc();
            return;
        }

        await using var unpacked = new GZipStream(gzip, CompressionMode.Decompress);
        await Send(context, name, unpacked, isFingerprinted).Vhc();
    }

    // gzip by name, with a quality above 0: "gzip;q=0" refuses it, which the name alone took for a yes
    private static bool AcceptsGzip(HttpRequestBase request)
    {
        var acceptEncoding = request.Headers.Get("Accept-Encoding");
        return acceptEncoding != null && acceptEncoding.Split(',').Any(x =>
            StringWithQualityHeaderValue.TryParse(x.Trim(), out var encoding) &&
            encoding.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) &&
            encoding.Quality is not 0);
    }

    private async Task<string?> TryReadIndexHtml(CancellationToken cancellationToken)
    {
        try {
            return await ReadIndexHtml(cancellationToken).Vhc();
        }
        catch (AssetNotFoundException ex) {
            // the message names the missing file; the stack would only show the asset provider
            VhLogger.Instance.LogWarning("The web host has no page to serve, only its API. Reason: {Reason}",
                ex.Message);
            _isIndexHtmlMissing = true;
            return null;
        }
    }

    // The one file every unmatched path falls back to, so the UI can route itself. The page is every
    // app's, so the app's name, logo and colours go into it here ({appName}, {logoUrl},
    // {backgroundColor}, {barColor}): the tab and the loading screen show them before any of the page
    // has run.
    private async Task<string> ReadIndexHtml(CancellationToken cancellationToken)
    {
        await using var stream = await _webRoot.OpenReadAsync("index.html", cancellationToken).Vhc();
        using var reader = new StreamReader(stream);
        var html = await reader.ReadToEndAsync(cancellationToken).Vhc();
        var (backgroundColor, barColor) = await ReadThemeColors(cancellationToken).Vhc();
        return html
            .Replace("{appName}", WebUtility.HtmlEncode(_createParams.AppName))
            .Replace("{logoUrl}", WebUtility.HtmlEncode(LogoUrl))
            .Replace("{backgroundColor}", backgroundColor)
            .Replace("{barColor}", barColor);
    }

    // the app's logo, served from the UI's files
    private string LogoUrl => "/" + AssetsPrefix + string.Join('/',
        _createParams.LogoAssetPath.TrimStart('/').Split('/').Select(Uri.EscapeDataString));

    // The loading screen's colours: the theme's window background and progress bar, from
    // themes/<theme>/manifest.json in the UI's files, which ThemeColors reads for the native chrome.
    // A manifest that cannot be read is logged and the page keeps its own look, as the chrome does.
    private async Task<(string Background, string Bar)> ReadThemeColors(CancellationToken cancellationToken)
    {
        try {
            await using var stream = _uiAssetProvider != null
                ? await _uiAssetProvider.TryOpenReadAsync($"themes/{_createParams.UiTheme}/manifest.json",
                    cancellationToken).Vhc()
                : null;
            if (stream == null)
                return (DefaultBackgroundColor, DefaultBarColor);

            using var manifest = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).Vhc();
            return (ReadColor(manifest, "windowBackground") ?? DefaultBackgroundColor,
                ReadColor(manifest, "progressBar") ?? DefaultBarColor);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) {
            VhLogger.Instance.LogError(ex, "Could not read the theme's colours for the page's loading screen.");
            return (DefaultBackgroundColor, DefaultBarColor);
        }
    }

    // as CSS, #rrggbbaa, whichever form the manifest gives
    private static string? ReadColor(JsonDocument manifest, string name)
    {
        return manifest.RootElement.TryGetProperty("colors", out var colors) &&
               colors.TryGetProperty(name, out var value) &&
               VhColor.TryParse(value.GetString(), out var color)
            ? $"#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}"
            : null;
    }
}
