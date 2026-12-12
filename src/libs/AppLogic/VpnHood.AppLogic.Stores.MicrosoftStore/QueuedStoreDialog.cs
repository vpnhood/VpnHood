using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Stores.MicrosoftStore;

// One Store dialog queued to the window's thread, which opens it or not in one step: the caller's cancel, or the
// deadline, ends it only while it waits in the queue, and then it never opens; once it is open the person may pay, so
// only its answer or its deadline ends the wait. A cancel left to the queue's own wait could open the dialog after its
// caller had gone, and the launch reads both tokens itself, as one may end before its waiter has run. deadlineToken:
// the dialog's own limit, which also bounds the window thread's handoff of a dialog it opened
internal sealed class QueuedStoreDialog<T>(CancellationToken cancellationToken, CancellationToken deadlineToken)
{
    private const int Pending = 0;
    private const int Ended = 1;
    private const int Launched = 2;
    private int _state;

    // On the window's thread: the dialog's operation, started unless its wait has ended, or its caller or deadline has
    // gone; null where it is not
    public Task<T>? TryLaunch(Func<Task<T>> startDialog)
    {
        if (cancellationToken.IsCancellationRequested || deadlineToken.IsCancellationRequested)
            TryEndWait();

        return Interlocked.CompareExchange(ref _state, Launched, Pending) == Pending ? startDialog() : null;
    }

    // The dialog's answer. queueTask: the queue's run of TryLaunch, whose failure, as a window gone, is the wait's
    public async Task<T> Wait(Task<Task<T>?> queueTask)
    {
        var dialogTask = await WaitLaunch(queueTask).Vhc();
        return await dialogTask.WaitAsync(deadlineToken).Vhc();
    }

    private async Task<Task<T>> WaitLaunch(Task<Task<T>?> queueTask)
    {
        using var linkedCancellationTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadlineToken);

        Task<T>? dialogTask;
        try {
            dialogTask = await queueTask.WaitAsync(linkedCancellationTokenSource.Token).Vhc();
        }
        catch (OperationCanceledException) when (linkedCancellationTokenSource.IsCancellationRequested) {
            // ended before its launch, the dialog never opens; launched as the wait ended, the person may pay, and the
            // window's thread hands the dialog over at once, within the deadline: one that never does ends at it
            if (TryEndWait())
                throw;

            dialogTask = await queueTask.WaitAsync(deadlineToken).Vhc();
        }

        return dialogTask ?? throw new OperationCanceledException(cancellationToken);
    }

    private bool TryEndWait()
    {
        return Interlocked.CompareExchange(ref _state, Ended, Pending) == Pending;
    }
}
