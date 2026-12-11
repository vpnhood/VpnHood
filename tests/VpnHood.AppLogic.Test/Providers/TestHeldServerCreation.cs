namespace VpnHood.AppLogic.Test.Providers;

// A server's creation that waits for the test's word, as a slow one does, under the host's lock as a bind is
internal class TestHeldServerCreation
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // done once a creation waits here
    public Task Started => _started.Task;

    public void Release()
    {
        _released.TrySetResult();
    }

    public void Wait()
    {
        _started.TrySetResult();
        if (!_released.Task.Wait(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("The test did not let the server's creation go on.");
    }
}
