using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppHosting.Desktop.Daemon.Updaters;

/// <summary>
/// Provides the service's half of the automatic update's wait for an idle VPN: once a session ended and the app stayed
/// idle for the idle wait, the update the updater downloaded meanwhile goes to the installer, one try per session's end.
/// </summary>
/// <remarks>
/// The wait passes over a connect that disconnects first, as a server switch; a connect within it puts the install off
/// to the next end. Nothing installs at the app's start. It is disposed before the app, whose disconnect at a stop must
/// install nothing.
/// </remarks>
public sealed class IdleUpdateInstaller : IDisposable
{
    /// <summary>The default idle wait, 10 seconds: shorter than always-on's default first pause.</summary>
    public static readonly TimeSpan DefaultIdleWait = TimeSpan.FromSeconds(10);

    private readonly VpnHoodApp _app;
    private readonly DesktopAppUpdaterProvider _updater;
    private readonly TimeSpan _idleWait;
    private readonly Lock _lock = new();
    private CancellationTokenSource? _waitCts;
    private int _takenSessionEndCount; // the app's session ends taken so far: one try for each later one
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="IdleUpdateInstaller"/> class, which follows the app's state.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="updater">The updater.</param>
    /// <param name="idleWait">How long the app must stay idle after a session's end.</param>
    public IdleUpdateInstaller(VpnHoodApp app, DesktopAppUpdaterProvider updater, TimeSpan idleWait)
    {
        _app = app;
        _updater = updater;
        _idleWait = idleWait;
        _takenSessionEndCount = app.SessionEndCount; // nothing installs for a session before this
        app.ConnectionStateChanged += App_ConnectionStateChanged;

        // a session that ended before the handler was on, as its change would have
        FollowState();
    }

    // raised on a thread of its own for each change
    private void App_ConnectionStateChanged(object? sender, EventArgs e)
    {
        FollowState();
    }

    // The state read as it is now. A session's end is the app's own count, as both changes of a session shorter than
    // their delivery read the app idle
    private void FollowState()
    {
        lock (_lock) {
            var connectionState = _app.ConnectionState;
            // the install's own, which ends with this service or leaves the app idle again
            if (_disposed || connectionState == AppConnectionState.Updating)
                return;

            if (connectionState != AppConnectionState.None) {
                CancelWait();
                return;
            }

            // a session's end not taken yet: its wait starts now, over one an earlier end began
            var sessionEndCount = _app.SessionEndCount;
            if (sessionEndCount == _takenSessionEndCount)
                return;

            _takenSessionEndCount = sessionEndCount;
            CancelWait();

            // the connects so far: one begun later, whose state change may come after the wait, or one still under way
            // with the app idle, puts the install off
            _waitCts = new CancellationTokenSource();
            _ = InstallAfterWait(sessionEndCount, _app.ConnectCount, _waitCts);
        }
    }

    private async Task InstallAfterWait(int sessionEndCount, int connectCount, CancellationTokenSource waitCts)
    {
        try {
            await InstallAfterWait(sessionEndCount, connectCount, waitCts.Token).Vhc();
        }
        finally {
            lock (_lock) {
                // the wait's own, unless a connect or a stop has ended it, so the next session's end can wait again
                if (_waitCts == waitCts) {
                    waitCts.Dispose();
                    _waitCts = null;
                }
            }
        }
    }

    private async Task InstallAfterWait(int sessionEndCount, int connectCount, CancellationToken cancellationToken)
    {
        try {
            await Task.Delay(_idleWait, cancellationToken).Vhc();
        }
        catch (OperationCanceledException) {
            return;
        }

        lock (_lock) {
            if (_disposed || cancellationToken.IsCancellationRequested || !IsIdleSince(sessionEndCount, connectCount))
                return;
        }

        // under the wait's token until the installer starts, so a connect or a stop by then puts the install off
        try {
            await _updater.InstallDownloadedUpdate(() => IsIdleSince(sessionEndCount, connectCount), cancellationToken)
                .Vhc();
        }
        catch (OperationCanceledException) {
            // put off
        }
    }

    // The app idle since the session's end the wait is for: no connect begun since, and no later end, whose own wait
    // has its turn, as a connect counted before the wait may have connected and ended since, its changes late
    private bool IsIdleSince(int sessionEndCount, int connectCount)
    {
        return _app.SessionEndCount == sessionEndCount && !_app.IsConnectBegunSince(connectCount) &&
               _app.ConnectionState == AppConnectionState.None;
    }

    // under the lock
    private void CancelWait()
    {
        _waitCts?.Cancel();
        _waitCts?.Dispose();
        _waitCts = null;
    }

    /// <inheritdoc/>
    /// <remarks>It stops following the app's state.</remarks>
    public void Dispose()
    {
        lock (_lock) {
            _disposed = true;
            CancelWait();
        }

        _app.ConnectionStateChanged -= App_ConnectionStateChanged;
    }
}
