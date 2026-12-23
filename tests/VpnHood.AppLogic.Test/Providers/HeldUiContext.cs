using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>
/// A window whose answer to whether it is in front waits for the test, as a connect asks it before it reads the
/// settings.
/// </summary>
internal sealed class HeldUiContext : IUiContext
{
    private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Asked => _asked.Task;
    public void Release() => _release.TrySetResult();

    public async Task<bool> IsActive()
    {
        _asked.TrySetResult();
        await _release.Task;
        return true;
    }

    public Task<bool> IsDestroyed() => Task.FromResult(false);
}
