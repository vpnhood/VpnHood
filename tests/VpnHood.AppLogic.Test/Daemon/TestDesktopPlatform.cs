using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VpnHood.AppLogic.App;
using VpnHood.AppHosting.Desktop;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.AppHosting.Desktop.Platform;
using VpnHood.Core.Common.Exceptions;

namespace VpnHood.AppLogic.Test.Daemon;

// The platform, as far as a connection or the daemon asks it: its parts, and whether whoever runs this
// may use the app. It has no logs, and the test is its service manager: it stops the daemon, and ends
// the time the stop leaves the app's graceful close (QuickCloseToken).
internal sealed class TestDesktopPlatform : IDesktopPlatform
{
    public bool IsUserAdministrator { get; init; } = true;
    public CancellationToken QuickCloseToken { get; init; }

    public IAppDesktopPaths Paths { get; init; } = new TestDesktopPaths();
    public IAppInstanceController Instance { get; init; } = new TestInstanceController();
    public IDaemonChannel Channel { get; init; } = new TestDaemonChannel();
    public ILoopbackPeerCheck PeerCheck { get; } = new TestLoopbackPeerCheck();
    public IDesktopSession DesktopSession { get; } = new TestDesktopSession();
    public IAppInstanceSetup? InstanceSetup => null;
    public IAppDaemonHostFactory DaemonHostFactory { get; init; } = new TestDaemonHostFactory();

    // Set when a maintenance command found the service's lock held, which a test waits for before it lets go
    public TaskCompletionSource ServiceLockRefused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsAdministrator() => IsUserAdministrator;
    public string? GetServiceStoragePath() => Directory.Exists(Paths.StoragePath) ? Paths.StoragePath : null;

    public IDisposable TakeServiceLock()
    {
        try {
            return InstanceLockFile.Take(Paths.StoragePath, Paths.AppId);
        }
        catch (AnotherInstanceIsRunningException) {
            ServiceLockRefused.TrySetResult();
            throw;
        }
    }

    public ILoggerProvider CreateConsoleLoggerProvider() => NullLoggerProvider.Instance;
    public ILoggerProvider CreateSystemLogLoggerProvider() => throw new NotSupportedException();

    public Task<int> HostDaemon(DaemonRun run, CancellationToken cancellationToken) =>
        run(cancellationToken, QuickCloseToken);

    public Task StartUiAgain(bool startHidden, CancellationToken cancellationToken) =>
        throw new NotSupportedException();


    public Task<int> RunKillSwitchOffScript(string scriptPath, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public string? GetFirewallCommand(int port) => null;
}
