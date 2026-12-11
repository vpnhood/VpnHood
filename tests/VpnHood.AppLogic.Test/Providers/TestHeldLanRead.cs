using System.Net;

namespace VpnHood.AppLogic.Test.Providers;

// A read of the LAN that waits for the test's word, as a slow one does
internal class TestHeldLanRead
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<IReadOnlyList<IPAddress>> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // done once a read waits here
    public Task Started => _started.Task;

    public void Release(IReadOnlyList<IPAddress> addresses)
    {
        _result.SetResult(addresses);
    }

    public Task<IReadOnlyList<IPAddress>> Read()
    {
        _started.TrySetResult();
        return _result.Task;
    }
}
