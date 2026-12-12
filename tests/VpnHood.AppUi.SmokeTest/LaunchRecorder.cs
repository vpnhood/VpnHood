namespace VpnHood.AppUi.SmokeTest;

// The launches the API was asked for, in the order they started, and their ends.
public class LaunchRecorder
{
    private readonly Lock _lock = new();
    private readonly List<string> _started = [];
    private readonly Dictionary<string, TaskCompletionSource> _ends = [];

    public IReadOnlyList<string> Started {
        get {
            lock (_lock)
                return _started.ToArray();
        }
    }

    public Task Start(string launch)
    {
        lock (_lock) {
            _started.Add(launch);
            var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ends[launch] = end;
            return end.Task;
        }
    }

    public void End(string launch)
    {
        lock (_lock)
            _ends[launch].SetResult();
    }
}
