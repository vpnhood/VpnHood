using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// Every change publishes the listeners once, as they are on its way out, a throw's way too: a host between closing a
// listener and binding its replacement had no address, and a start reading them then said it could not be bound.
// Its changes take the host's lock themselves, which also guards the token a bind writes; reads take none.
internal class WebHostBindings(Lock hostLock, WebHostCreateParams createParams, bool isRemote, WebHostAccess access,
    IWebServerFactory serverFactory)
{
    private volatile IReadOnlyList<WebServerListener> _listeners = []; // replaced whole, never mutated
    private volatile IReadOnlyList<Uri> _urls = [];
    private int _port;

    // A kept listener stays ahead of the new ones, so the address a screen shows first stays first. Read without the
    // lock, which a bind may hold for seconds: each is replaced whole, under it.
    // ReSharper disable InconsistentlySynchronizedField
    public IReadOnlyList<WebServerListener> Listeners => _listeners;
    public IReadOnlyList<Uri> Urls => _urls;
    // ReSharper restore InconsistentlySynchronizedField

    private string Name => isRemote ? "remote" : "local";

    // Binds the host on the addresses, a listener each. A live one whose address is still wanted stays, so a phone
    // paired before its address moved stays paired: the token and the port are the host's, not the listener's. One
    // found dead, or no longer wanted, goes, and the rest are bound. Returns how many it bound; none left at all
    // throws, with the last bind's error.
    public int Reconcile(IReadOnlyList<IPAddress> addresses, IReadOnlyList<WebServerListener> dead,
        LogLevel bindFailureLevel)
    {
        lock (hostLock) {
            var listeners = _listeners.ToList();
            try {
                Close(listeners, _listeners.Where(x => dead.Contains(x) || !addresses.Contains(x.Address)).ToArray());
                var keptCount = listeners.Count;
                var wanted = addresses.Distinct().Where(x => listeners.All(y => !y.Address.Equals(x))).ToArray();
                var lastError = wanted.Length > 0 ? Bind(listeners, wanted, bindFailureLevel) : null;
                if (listeners.Count == 0)
                    throw new InvalidOperationException("The web host could not be bound on any address.", lastError);

                return listeners.Count - keptCount;
            }
            finally {
                Publish(listeners);
            }
        }
    }

    // only those still this host's: one judged a while ago may have been replaced since, on its address and port too
    public void RemoveLost(IReadOnlyList<WebServerListener> dead)
    {
        lock (hostLock) {
            var listeners = _listeners.ToList();
            Close(listeners, _listeners.Where(dead.Contains).ToArray());
            Publish(listeners);
        }
    }

    public void CloseAll()
    {
        lock (hostLock) {
            var listeners = _listeners.ToList();
            Close(listeners, _listeners);
            Publish(listeners);
        }
    }

    // the last bind's error, if any
    private Exception? Bind(List<WebServerListener> listeners, IReadOnlyList<IPAddress> addresses,
        LogLevel failureLevel)
    {
        _port = ResolvePort();
        access.BindToken();
        var lastError = TryBind(listeners, addresses, _port, failureLevel);

        // The configured port is a contract, but a port nothing can take is worse than one a developer
        // has to look up: a TV that can print no address pairs with nobody. So when it is the whole
        // remote side that could not come up, take a free port instead and keep the feature working.
        // Only then - a listener already serving on the pinned port must not be moved under a screen
        // that is showing its address.
        if (!isRemote || listeners.Count > 0)
            return lastError;

        var freePort = FindFreePort(addresses);
        if (freePort == null)
            return lastError;

        VhLogger.Instance.Log(failureLevel, "Remote access could not take port {Port}; using {FreePort} instead.",
            _port, freePort);

        _port = freePort.Value;
        return TryBind(listeners, addresses, _port, failureLevel);
    }

    // An address that vanished between the enumeration and the bind is logged and skipped; the others
    // still serve. Each one that binds is the host's at once.
    private Exception? TryBind(List<WebServerListener> listeners, IReadOnlyList<IPAddress> addresses, int port,
        LogLevel failureLevel)
    {
        Exception? lastError = null;
        foreach (var address in addresses) {
            var listener = new WebServerListener(Name, address, port, serverFactory);
            try {
                listener.Start();
                listeners.Add(listener);
            }
            catch (Exception ex) {
                lastError = ex;
                VhLogger.Instance.Log(failureLevel, ex, "Could not bind the web host on {EndPoint}.",
                    new IPEndPoint(address, port));

                listener.Dispose();
            }
        }

        return lastError;
    }

    // a free port on the first address that has one: one the device lost since it was read has none
    private static int? FindFreePort(IReadOnlyList<IPAddress> addresses)
    {
        foreach (var address in addresses) {
            try {
                return VhUtils.GetFreeTcpEndPoint(address).Port;
            }
            catch (SocketException) {
                // the next address: this one's bind failure is logged already
            }
        }

        return null;
    }

    // The port to bind on now. The local listener is nobody's contract - its address reaches the web
    // view through EnsureStarted - so it asks again on every bind and takes the configured port when it
    // is free, whatever the OS gives when it is not. The remote one is the opposite: the configured
    // port is what a UI developer's dev-server config names, so it is chosen once and then never moves,
    // and a screen showing an address keeps it, across a stop too. Bind alone overrules that, and only
    // when no address at all could take it.
    private int ResolvePort()
    {
        var configuredPort = createParams.WebHostPort;
        if (!isRemote)
            return VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback, configuredPort).Port;

        return _port == 0 ? configuredPort : _port;
    }

    private static void Close(List<WebServerListener> listeners, IReadOnlyList<WebServerListener> closing)
    {
        foreach (var listener in closing) {
            listeners.Remove(listener);
            listener.Dispose();
        }
    }

    private void Publish(IReadOnlyList<WebServerListener> listeners)
    {
        _listeners = listeners.ToArray();
        _urls = listeners.Select(x => access.BuildUrl(x.Address, x.Port)).ToArray();
    }
}
