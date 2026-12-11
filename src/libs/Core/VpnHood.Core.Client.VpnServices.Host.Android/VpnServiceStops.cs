using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Client.VpnServices.Host.Android;

// When the Android service stops itself. Android counts a start as it is asked for, before the service hears of it, and
// stops the service only for a stop that names the latest start it has counted: a stop names the latest start whose
// work has run, and one Android keeps the service for leaves it to that start, whose work then stops it where it is no
// connect. The host asks to stop once its session has ended with none to follow, but it looks before it asks, so a
// connect handed to it in between may be on its way up, or up already; and a connect's own failure asks before that
// connect is over. So an ask while a connect is under way waits for the connect's end, and an ask goes only where no
// adapter is open: an open one is a newer session's, whose own end asks again. A session's adapter closes with its
// client, before its end is written (AutoDisposeVpnAdapter, the default). Left open: a null-capture session, a debug
// command's, makes no adapter, and the host's own reconnect has none open between the old adapter's close and the new
// one's making, so an older session's late ask in either still stops the service, as every such ask did before. No
// Android type here: the host's tests build it too.
internal sealed class VpnServiceStops(Action<int> stopSelf)
{
    private readonly Lock _lock = new();
    private readonly HashSet<object> _openAdapters = [];
    private int _latestStartId = -1; // -1: no start's work has run, and a stop then stops all
    private int _connectsUnderWay; // handed to the host, not yet ended
    private bool _isAskWaiting; // the host asked while a connect was under way
    private bool _isIdle; // a stop was asked with nothing running, which a start that is no connect asks again

    // A connect start's work, as it hands its connect to the host, which then has something running
    public void BeginConnect(int startId)
    {
        lock (_lock) {
            _latestStartId = startId;
            _connectsUnderWay++;
            _isIdle = false;
        }
    }

    // A connect handed to the host has ended: up; or failed, its end written where it failed before its client was the
    // host's, else on its way; or taken over by a newer one. An ask that waited goes where the last connect left no
    // adapter open; an open one is a session up or ending, whose own end asks
    public void EndConnect()
    {
        lock (_lock) {
            _connectsUnderWay--;
            if (_connectsUnderWay > 0 || !_isAskWaiting)
                return;

            _isAskWaiting = false;
            AskUnderLock();
        }
    }

    // A start's work that is no connect, an unknown action or a disconnect. False where nothing runs: the stop is asked
    // again with this start, as Android kept the service for it, or a binding kept it after a stop, and the start has
    // nothing to act on
    public bool TryBeginOther(int startId)
    {
        lock (_lock) {
            _latestStartId = startId;
            if (!_isIdle)
                return true;

            VhLogger.Instance.LogDebug("A start finds nothing running in the VPN service. StartId: {StartId}", startId);
            Stop();
            return false;
        }
    }

    // a start whose work failed before it reached the host: it stops the service where nothing else runs
    public void Abandon(int startId)
    {
        lock (_lock) {
            _latestStartId = startId;
            AskUnderLock();
        }
    }

    // the host's ask, once its session has ended with none to follow
    public void Ask()
    {
        lock (_lock)
            AskUnderLock();
    }

    // a session's adapter, open until its client closes it: a session up again, as the host's own reconnect brings,
    // has something running, though no connect start came
    public void AddAdapter(object adapter)
    {
        lock (_lock) {
            _openAdapters.Add(adapter);
            _isIdle = false;
        }
    }

    public void RemoveAdapter(object adapter)
    {
        lock (_lock)
            _openAdapters.Remove(adapter);
    }

    private void AskUnderLock()
    {
        if (_connectsUnderWay > 0) {
            VhLogger.Instance.LogDebug("A stop of the VPN service waits for its connects. ConnectsUnderWay: {Count}",
                _connectsUnderWay);
            _isAskWaiting = true;
            return;
        }

        if (_openAdapters.Count > 0) {
            VhLogger.Instance.LogDebug("A stop of the VPN service is left to an open session. OpenAdapters: {Count}",
                _openAdapters.Count);
            return;
        }

        Stop();
    }

    // Android may keep the service, for a start it has counted since, whose work then asks again
    private void Stop()
    {
        VhLogger.Instance.LogDebug("The VPN service stops itself. StartId: {StartId}", _latestStartId);
        _isIdle = true;
        stopSelf(_latestStartId);
    }
}
