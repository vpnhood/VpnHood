using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

// one start's hold on the state: it keeps the start's failure for its end, and when it asked the device for the
// service
internal sealed class VpnServiceStartScope(VpnServiceStartGuard guard) : IAsyncDisposable
{
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Exception? _error;

    public DateTime? ServiceAskedTime { get; private set; }
    public Task Ended => _ended.Task;

    public void MarkServiceAsked() => ServiceAskedTime = FastDateTime.UtcNow;

    // the device refused to start the service, which then never comes
    public void ClearServiceAsked() => ServiceAskedTime = null;

    public void Fail(Exception error) => _error = error;

    // a scope whose start never began: no end to record
    internal void EndUnstarted() => _ended.TrySetResult();

    public async ValueTask DisposeAsync()
    {
        try {
            await guard.End(this, _error).Vhc();
        }
        finally {
            _ended.TrySetResult();
        }
    }
}
