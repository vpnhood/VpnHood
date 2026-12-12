namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

// The one purchase flow the store answers, and the client it was launched on: Play reports every purchase to a client's
// listener, so an answer settles the flow only where it comes from that client. A flow abandoned at its limit is let
// go, so the next purchase begins, on another client, as the abandoned one's listener may still answer it
internal sealed class PurchaseFlowSlot<TClient, TResult> where TClient : class
{
    private readonly Lock _lock = new();
    private TaskCompletionSource<TResult>? _completionSource; // the flow the store answers, until its answer
    private TClient? _client; // the client the flow was launched on

    // A flow on the client, refused where one is unfinished: a second would leave the first caller waiting on a source
    // nothing completes. Completed from the listener's callback: whatever awaits the purchase must not resume inside it
    public TaskCompletionSource<TResult> Begin(TClient client)
    {
        var completionSource = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) {
            if (_completionSource is { Task.IsCompleted: false })
                throw new InvalidOperationException("A purchase is already in progress.");

            _completionSource = completionSource;
            _client = client;
        }

        return completionSource;
    }

    // The flow its caller stopped waiting for, let go; its client must take no other purchase
    public void Abandon(TaskCompletionSource<TResult> completionSource)
    {
        lock (_lock) {
            if (_completionSource != completionSource)
                return;

            _completionSource = null;
            _client = null;
        }

        completionSource.TrySetCanceled();
    }

    // the flow an answer of that client settles, or null where none waits on it, as a retired client's late answer
    public TaskCompletionSource<TResult>? Find(TClient? client)
    {
        lock (_lock)
            return client != null && ReferenceEquals(client, _client) ? _completionSource : null;
    }
}
