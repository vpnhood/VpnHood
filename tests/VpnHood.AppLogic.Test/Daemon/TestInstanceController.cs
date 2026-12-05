using VpnHood.AppHosting.Desktop.Daemon.Platform;

namespace VpnHood.AppLogic.Test.Daemon;

// The running instance, as a connection and the reset ask about it: whether it is running, and a stop and a start that
// a test can watch or make fail (StopExitCode)
internal sealed class TestInstanceController : IAppInstanceController
{
    public bool Running { get; set; } = true;
    public int StopExitCode { get; init; }
    public Action? OnStop { get; init; }
    public Action? OnStart { get; init; }
    public int StopCount { get; private set; }
    public int StartCount { get; private set; }
    public Func<bool>? IsRunningFails { get; init; } // true when asking whether it runs should fail now
    public string NotRunningHint => "The test service is not running. Start it with: vhtest service start";

    public Task<bool> IsRunning(CancellationToken cancellationToken) => IsRunningFails?.Invoke() == true
        ? throw new InvalidOperationException("The service manager did not answer.")
        : Task.FromResult(Running);

    public Task Start(bool mayRegister, CancellationToken cancellationToken)
    {
        StartCount++;
        OnStart?.Invoke();
        Running = true;
        return Task.CompletedTask;
    }

    public Task<int> Stop(CancellationToken cancellationToken)
    {
        StopCount++;
        if (StopExitCode == 0) {
            Running = false;
            OnStop?.Invoke();
        }

        return Task.FromResult(StopExitCode);
    }

    public Task<int> Restart(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<int> ShowStatus(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<int> ShowOfflineLog(bool follow, int lines, CancellationToken cancellationToken) => throw new NotSupportedException();
}
