using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Tunneling;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Client.ConnectorServices;

// Whether QUIC reaches the server from this network. A request whose QUIC connect fails takes TCP in its place
// (ConnectorService.CreateQuicConnection); where TCP then connects, the network is what keeps QUIC from the server, and
// QUIC is marked unreachable: the requests take TCP. A QUIC connection that serves streams holds the mark back at the
// first failed handshake, as one may fail where QUIC works, but not at the second in a row. The handshakes are counted
// as they end, each once, by the factory's report, not by the requests that waited for them.
// While marked and wanted, a probe, a handshake off the requests' path, runs at once and then at waits that double;
// one that gets through takes the mark back, so a mark a network's own outage made, or a path that carries QUIC again,
// does not keep the session on TCP for good. A network change keeps the mark and probes at once: a network that carries
// QUIC gets it back in a handshake's time, and one that does not costs no wait. One probe at a time: a new one cancels
// the one before. The changes come by Changed, the mark's and its taking back.
internal sealed class QuicReachability(
    Func<CancellationToken, Task> probeConnect,
    TimeSpan connectTimeout,
    TimeSpan minProbeDelay,
    TimeSpan maxProbeDelay) : IDisposable
{
    private readonly Lock _lock = new();
    // canceled by the close and never disposed, so a probe that starts after the close finds it canceled
    private readonly CancellationTokenSource _disposeCts = new();
    private CancellationTokenSource? _probeCts; // the probe running
    private int _networkGeneration;
    private long _networkChangeTime; // a handshake begun before it counts no more
    private bool _isUnreachable;
    private bool _isWanted = true; // the session asks for QUIC
    private int _failureCount; // handshakes failed in a row
    private long _lastFailureTime; // the last one's end (Stopwatch), for the requests that come right after it

    public static TimeSpan DefaultMinProbeDelay { get; } = TimeSpan.FromMinutes(1);
    public static TimeSpan DefaultMaxProbeDelay { get; } = TimeSpan.FromMinutes(30);

    public event EventHandler? Changed;

    public bool IsUnreachable {
        get {
            lock (_lock)
                return _isUnreachable;
        }
    }

    // a request takes it before its QUIC connect: what it finds marks only the network it began on
    public int NetworkGeneration {
        get {
            lock (_lock)
                return _networkGeneration;
        }
    }

    // a handshake failed this short while ago: a request that needs one takes TCP at once, rather than wait out another
    public bool IsRecentFailure {
        get {
            lock (_lock)
                return _lastFailureTime != 0 && Stopwatch.GetElapsedTime(_lastFailureTime) < connectTimeout;
        }
    }

    // A handshake's end, as the factory reports it, once each: error is null where it got through. One begun on the
    // network before counts no more
    public void RecordHandshake(long startTime, Exception? error)
    {
        lock (_lock) {
            if (startTime < _networkChangeTime)
                return;

            if (error == null) {
                ResetFailures();
                return;
            }

            _failureCount++;
            _lastFailureTime = Stopwatch.GetTimestamp();
        }
    }

    // TCP reached the server where QUIC did not: true where this marks QUIC unreachable. onMark runs under the lock, so
    // what it drops goes with the mark, never after a network change that came between
    public bool TryMark(int networkGeneration, bool hasLiveConnection, Action onMark)
    {
        lock (_lock) {
            if (_isUnreachable || networkGeneration != _networkGeneration || (hasLiveConnection && _failureCount < 2))
                return false;

            _isUnreachable = true;
            onMark();
            if (_isWanted)
                StartProbe();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // Before the old network's connections go: what the requests found counts no more, and the probe running stops, as
    // its handshake is the old network's
    public void NetworkChanging()
    {
        lock (_lock) {
            _networkGeneration++;
            _networkChangeTime = Stopwatch.GetTimestamp();
            ResetFailures();
            StopProbe();
        }
    }

    // After the old network's connections went: a mark is tried on the new network at once
    public void NetworkChanged()
    {
        lock (_lock) {
            if (_isUnreachable && _isWanted)
                StartProbe();
        }
    }

    // whether the session asks for QUIC: a probe runs only while it does, and at once where it asks again
    public void SetWanted(bool isWanted)
    {
        lock (_lock) {
            if (_isWanted == isWanted)
                return;

            _isWanted = isWanted;
            if (!isWanted)
                StopProbe();
            else if (_isUnreachable)
                StartProbe();
        }
    }

    // under the lock
    private void ResetFailures()
    {
        _failureCount = 0;
        _lastFailureTime = 0;
    }

    // under the lock: the probe before goes, and this one runs on its own token
    private void StartProbe()
    {
        StopProbe();
        var probeCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        _probeCts = probeCts;
        _ = Probe(_networkGeneration, probeCts);
    }

    // under the lock
    private void StopProbe()
    {
        _probeCts?.TryCancel();
        _probeCts = null;
    }

    // a handshake on a connection of its own, at once and then at waits that double, until one gets through, or the
    // probe is stopped; the connection it makes stays in the pool for the requests
    private async Task Probe(int networkGeneration, CancellationTokenSource probeCts)
    {
        try {
            await Task.Yield(); // off the starter's lock
            if (await TryProbe(networkGeneration, probeCts.Token).Vhc()) {
                VhLogger.Instance.LogInformation(GeneralEventId.Request,
                    "QUIC reaches the server again. The requests take QUIC.");
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        finally {
            // no longer the probe running, under the lock StopProbe cancels under, so none cancels it after its close
            lock (_lock) {
                if (_probeCts == probeCts)
                    _probeCts = null;
            }

            probeCts.Dispose();
        }
    }

    // true where a handshake got through and took the mark back
    private async Task<bool> TryProbe(int networkGeneration, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.Zero;
        while (true) {
            try {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken).Vhc();

                await probeConnect(cancellationToken).Vhc();
                lock (_lock) {
                    if (cancellationToken.IsCancellationRequested || !_isUnreachable ||
                        networkGeneration != _networkGeneration)
                        return false;

                    _isUnreachable = false;
                    ResetFailures();
                    return true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                return false;
            }
            catch (Exception ex) {
                VhLogger.Instance.LogDebug(GeneralEventId.Request, ex,
                    "QUIC does not reach the server yet. Trying again in a while...");
            }

            delay = delay == TimeSpan.Zero
                ? minProbeDelay
                : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, maxProbeDelay.Ticks));
        }
    }

    public void Dispose()
    {
        lock (_lock)
            StopProbe();

        _disposeCts.TryCancel();
    }
}
