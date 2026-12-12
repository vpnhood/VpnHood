using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppHosting.Desktop.Abstractions;

namespace VpnHood.AppUi.Test.Providers;

// A UI that records the launches it is asked for, in the order they start, each held until the test ends it; a key
// named "fails" fails at once.
internal sealed class LaunchRecordingUi : VpnHoodAvaloniaAppBase
{
    public const string QuickLaunchName = "quick-launch";
    private readonly Dictionary<string, TaskCompletionSource> _ends = [];
    private readonly List<string> _started = [];

    public IReadOnlyList<string> Started {
        get {
            lock (_started)
                return _started.ToArray();
        }
    }

    public void End(string launch)
    {
        lock (_started)
            _ends[launch].SetResult();
    }

    public override Task ImportAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        return accessKey == "fails"
            ? throw new InvalidOperationException("The test's import fails.")
            : Start(accessKey);
    }

    public override Task QuickLaunch(CancellationToken cancellationToken)
    {
        return Start(QuickLaunchName);
    }

    private Task Start(string launch)
    {
        lock (_started) {
            _started.Add(launch);
            var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ends[launch] = end;
            return end.Task;
        }
    }

    public override DesktopWindowFitOptions WindowFit => throw new NotSupportedException();
    public override bool IsTvUi => false;
    public override IDesktopStrings DesktopStrings => throw new NotSupportedException();
    protected override Control CreateMainView() => throw new NotSupportedException();

    public override Task ImportAccessKeyFile(IStorageFile file, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
