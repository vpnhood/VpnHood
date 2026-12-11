using Microsoft.Extensions.Logging;
using VpnHood.Core.Tunneling;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.NatMappings;

/// <summary>
/// Watches the host's NAT for new connections from the networks it is given, such as a VPN adapter's virtual IPs, and
/// tells the source each one was given, so the track log can name the source port a connection left the host by.
/// </summary>
/// <remarks>
/// <para>
/// A watcher is made stopped, and may be started and stopped many times; each start runs the watch on a thread of its
/// own. A platform's watcher supplies only <see cref="Watch"/>, how it reads its NAT. A watch that fails is logged and
/// starts again after <see cref="RetryDelay"/>, until a stop; a failure that repeats is logged once, until a mapping
/// shows the watch works.
/// </para>
/// <para>
/// The track log shows where the watch covered the NAT: <c>NatWatch On</c> when a watch begins to see it,
/// <c>NatWatch Off</c> when that watch ends, and <c>NatWatch Lost</c> when it found that mappings were lost, which may
/// have begun before that line. Between On and Off a platform may still miss a mapping, as its remarks say.
/// </para>
/// <para>
/// <see cref="MappingAdded"/>'s handlers run on the watch's thread, one at a time; a slow handler holds back the
/// mappings after it, and one that throws is logged.
/// </para>
/// </remarks>
/// <param name="sourceNetworks">The networks inside the NAT whose connections are told.</param>
public abstract class NatMappingWatcher(IReadOnlyList<IpNetwork> sourceNetworks) : IDisposable
{
    // the run of the watch on this thread, which its markers name: each run has a thread of its own
    [ThreadStatic] private static NatWatchRun? _threadRun;

    private readonly Lock _lock = new();
    private NatWatchRun? _activeRun;
    private string? _lastFailureMessage;
    private bool _disposed;

    /// <summary>
    /// Occurs when the NAT maps a new connection from a watched network, while the watch is on.
    /// </summary>
    public event EventHandler<NatMapping>? MappingAdded;

    /// <summary>
    /// Gets a value indicating whether the watch is on, also while it waits to start again after a failure.
    /// </summary>
    public bool IsStarted {
        get {
            lock (_lock)
                return _activeRun != null;
        }
    }

    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Starts the watch, which runs on a thread of its own. A call while it is on does nothing.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The watcher is disposed.</exception>
    public void Start()
    {
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_activeRun != null)
                return;

            var run = new NatWatchRun();
            var thread = new Thread(() => Run(run)) {
                IsBackground = true,
                Name = "NatMappingWatcher"
            };
            _activeRun = run;
            thread.Start();
        }
    }

    /// <summary>
    /// Stops the watch, without waiting for its thread; from then on it marks nothing, and tells only a mapping it was
    /// already telling. A call while it is off does nothing.
    /// </summary>
    public void Stop()
    {
        lock (_lock) {
            var run = _activeRun;
            if (run == null)
                return;

            // stopped before its Off is marked, so a log that fails leaves it stopped; marked under the lock, so a later
            // start's On comes after it. The run's thread disposes its token's source, as it may still wait on it
            _activeRun = null;
            run.CancellationTokenSource.Cancel();
            MarkOff(run);
        }
    }

    /// <summary>
    /// Watches the NAT on the watcher's thread until the token is canceled: calls <see cref="OnWatchStarted"/> once it
    /// sees the NAT, <see cref="OnMappingAdded"/> for each new mapping and <see cref="OnMappingsLost"/> for a loss.
    /// </summary>
    /// <remarks>It may block, but should see a cancel within a second. An exception ends this watch.</remarks>
    /// <param name="cancellationToken">The token that ends the watch, at a stop or a disposal.</param>
    protected abstract void Watch(CancellationToken cancellationToken);

    /// <summary>
    /// Marks the track log where the watch begins to see the NAT.
    /// </summary>
    protected void OnWatchStarted()
    {
        lock (_lock) {
            var run = _threadRun;
            if (run == null || run != _activeRun || run.IsOn)
                return;

            run.IsOn = true;
            VhLogger.Instance.LogInformation(GeneralEventId.Track, "NatWatch\tOn");
        }
    }

    /// <summary>
    /// Marks the track log where the watch found that mappings were lost, and warns.
    /// </summary>
    /// <param name="reason">Why they were lost, for the warning.</param>
    protected void OnMappingsLost(string reason)
    {
        lock (_lock) {
            if (_threadRun == null || _threadRun != _activeRun)
                return;

            VhLogger.Instance.LogInformation(GeneralEventId.Track, "NatWatch\tLost");
        }

        VhLogger.Instance.LogWarning("The NAT mapping watch lost mappings, which the track log does not have. {Reason}",
            reason);
    }

    /// <summary>
    /// Raises <see cref="MappingAdded"/> for a mapping of a connection from a watched network that the NAT translated,
    /// and skips any other, or any after a stop.
    /// </summary>
    /// <param name="mapping">The mapping, of any source.</param>
    /// <param name="cancellationToken">The watch's token, which a stop cancels.</param>
    protected void OnMappingAdded(NatMapping mapping, CancellationToken cancellationToken)
    {
        // a connection the NAT left as it was, as one to the host itself, has no other source to tell
        if (cancellationToken.IsCancellationRequested || mapping.MappedEndPoint == mapping.SourceEndPoint ||
            !IsInSourceNetworks(mapping.SourceEndPoint.AddressValue))
            return;

        if (Volatile.Read(ref _lastFailureMessage) != null)
            lock (_lock)
                _lastFailureMessage = null;

        try {
            MappingAdded?.Invoke(this, mapping);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "A handler of a NAT mapping failed.");
        }
    }

    private bool IsInSourceNetworks(IpAddressValue address)
    {
        foreach (var network in sourceNetworks)
            if (network.Contains(address))
                return true;

        return false;
    }

    // Configure runs only when the configuration changes, so a failed watch starts itself again
    private void Run(NatWatchRun run)
    {
        _threadRun = run;
        var cancellationToken = run.CancellationTokenSource.Token;
        try {
            while (!cancellationToken.IsCancellationRequested) {
                RunWatch(run, cancellationToken);
                lock (_lock) {
                    if (run == _activeRun)
                        MarkOff(run);
                }

                cancellationToken.WaitHandle.WaitOne(RetryDelay);
            }
        }
        finally {
            lock (_lock) {
                if (_activeRun == run)
                    _activeRun = null;
            }

            run.CancellationTokenSource.Dispose();
        }
    }

    private void RunWatch(NatWatchRun run, CancellationToken cancellationToken)
    {
        try {
            Watch(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the stop
        }
        catch (Exception ex) {
            LogFailure(run, ex);
        }
    }

    // under the lock
    private static void MarkOff(NatWatchRun run)
    {
        if (!run.IsOn)
            return;

        run.IsOn = false;
        VhLogger.Instance.LogInformation(GeneralEventId.Track, "NatWatch\tOff");
    }

    // a watch the OS refuses fails the same way at each try, so it is said once; a stopped run's failure is not the
    // watch's, which may run well meanwhile
    private void LogFailure(NatWatchRun run, Exception ex)
    {
        bool isRepeated;
        lock (_lock) {
            if (run != _activeRun) {
                VhLogger.Instance.LogDebug(ex, "A stopped NAT mapping watch failed.");
                return;
            }

            isRepeated = ex.Message == _lastFailureMessage;
            _lastFailureMessage = ex.Message;
        }

        VhLogger.Instance.Log(isRepeated ? LogLevel.Debug : LogLevel.Error, ex,
            "The NAT mapping watch failed, so the track log has no source port for the NAT's connections until it " +
            "starts again.");
    }

    /// <summary>
    /// Stops the watch and makes the watcher unusable.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
            _disposed = true;

        Stop();
        GC.SuppressFinalize(this);
    }
}
