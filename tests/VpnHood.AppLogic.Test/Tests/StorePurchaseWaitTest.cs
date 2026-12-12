using VpnHood.AppLogic.Stores.AppStore.Billing;
using VpnHood.AppLogic.Stores.MicrosoftStore;

namespace VpnHood.AppLogic.Test.Tests;

// The stores' waits for their payment dialogs, whose native halves need a Store or an Apple device: the Microsoft
// Store's dialog queued to the window's thread, and Apple's sheet held to its deadline.
[TestClass]
public class StorePurchaseWaitTest : TestAppBase
{
    private int _launchCount;

    private Task<string> LaunchDialog(Task<string> answer)
    {
        _launchCount++;
        return answer;
    }

    // The test's own watchdog, which a wait left hanging fails with a timeout, never with a cancel the test asserts
    private static Task<T> Watch<T>(Task<T> task)
    {
        return task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // A cancel while the window's thread was busy reached a dialog that had not opened yet, which then opened with no
    // one waiting for it
    [TestMethod]
    public async Task A_cancel_while_the_purchase_is_queued_keeps_its_dialog_shut()
    {
        using var callerCancellationTokenSource = new CancellationTokenSource();
        using var deadlineCancellationTokenSource = new CancellationTokenSource();
        var dialog = new QueuedStoreDialog<string>(callerCancellationTokenSource.Token,
            deadlineCancellationTokenSource.Token);

        var queue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = dialog.Wait(queue.Task);

        await callerCancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(wait));

        // the window's thread reaches the launch afterwards
        queue.SetResult(dialog.TryLaunch(() => LaunchDialog(Task.FromResult("purchased"))));
        Assert.AreEqual(0, _launchCount);
    }

    // a dialog opened as its caller went still delivers the person's payment
    [TestMethod]
    public async Task A_cancel_after_the_launch_still_delivers_the_purchase()
    {
        using var callerCancellationTokenSource = new CancellationTokenSource();
        using var deadlineCancellationTokenSource = new CancellationTokenSource();
        var dialog = new QueuedStoreDialog<string>(callerCancellationTokenSource.Token,
            deadlineCancellationTokenSource.Token);

        var queue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = dialog.Wait(queue.Task);

        queue.SetResult(dialog.TryLaunch(() => LaunchDialog(answer.Task)));
        await callerCancellationTokenSource.CancelAsync();
        answer.SetResult("purchased");

        Assert.AreEqual("purchased", await Watch(wait));
        Assert.AreEqual(1, _launchCount);
    }

    // a caller that left just before the window's thread ran the launch: the launch's own look at the token
    [TestMethod]
    public async Task A_launch_after_the_callers_cancel_opens_nothing()
    {
        using var callerCancellationTokenSource = new CancellationTokenSource();
        using var deadlineCancellationTokenSource = new CancellationTokenSource();
        var dialog = new QueuedStoreDialog<string>(callerCancellationTokenSource.Token,
            deadlineCancellationTokenSource.Token);

        var queue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await callerCancellationTokenSource.CancelAsync();

        queue.SetResult(dialog.TryLaunch(() => LaunchDialog(Task.FromResult("purchased"))));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(dialog.Wait(queue.Task)));
        Assert.AreEqual(0, _launchCount);
    }

    // A deadline that ended before its waiter had run, the window's thread then reaching the launch first, opened the
    // dialog: the launch read only the caller's token
    [TestMethod]
    public async Task An_expired_deadline_prevents_the_launch_before_the_waiter_resumes()
    {
        using var deadlineCancellationTokenSource = new CancellationTokenSource();
        var dialog = new QueuedStoreDialog<string>(CancellationToken.None, deadlineCancellationTokenSource.Token);
        var queue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await deadlineCancellationTokenSource.CancelAsync();

        // the window's thread runs the launch before anything has waited
        queue.SetResult(dialog.TryLaunch(() => LaunchDialog(Task.FromResult("purchased"))));
        Assert.AreEqual(0, _launchCount, "the dialog opened after its deadline");
        await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(dialog.Wait(queue.Task)));
    }

    // A dialog whose launch was claimed, its window's thread never handing it over, held the purchase past its
    // deadline, for good: that wait had no limit
    [TestMethod]
    public async Task A_claimed_launch_whose_dispatcher_never_returns_still_times_out()
    {
        using var callerCancellationTokenSource = new CancellationTokenSource();
        using var deadlineCancellationTokenSource = new CancellationTokenSource();
        var dialog = new QueuedStoreDialog<string>(callerCancellationTokenSource.Token,
            deadlineCancellationTokenSource.Token);

        // the window's thread claims the launch and never hands the dialog over
        var queue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = dialog.Wait(queue.Task);
        var neverAnswered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsNotNull(dialog.TryLaunch(() => LaunchDialog(neverAnswered.Task)));

        // the caller goes, which a launched dialog outlives, then the deadline ends it
        await callerCancellationTokenSource.CancelAsync();
        await deadlineCancellationTokenSource.CancelAsync();
        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(wait));
        Assert.AreEqual(deadlineCancellationTokenSource.Token, exception.CancellationToken);
    }

    // a window's thread that never runs the launch, and a dialog that never answers, both end at the dialog's deadline
    [TestMethod]
    public async Task A_purchase_ends_at_its_dialogs_deadline()
    {
        using var deadlineCancellationTokenSource = new CancellationTokenSource();
        var dialog = new QueuedStoreDialog<string>(CancellationToken.None, deadlineCancellationTokenSource.Token);
        var queue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = dialog.Wait(queue.Task);
        await deadlineCancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(wait));
        queue.SetResult(dialog.TryLaunch(() => LaunchDialog(Task.FromResult("purchased"))));
        Assert.AreEqual(0, _launchCount, "the dialog opened after its deadline");

        using var launchedDeadlineCancellationTokenSource = new CancellationTokenSource();
        var launchedDialog = new QueuedStoreDialog<string>(CancellationToken.None,
            launchedDeadlineCancellationTokenSource.Token);

        var launchedQueue = new TaskCompletionSource<Task<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverAnswered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        launchedQueue.SetResult(launchedDialog.TryLaunch(() => LaunchDialog(neverAnswered.Task)));
        var launchedWait = launchedDialog.Wait(launchedQueue.Task);

        await launchedDeadlineCancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(launchedWait));
    }

    // A StoreKit bridge that ignored its token held Apple's purchase past the sheet's deadline, for good
    [TestMethod]
    public async Task A_sheet_whose_bridge_ignores_its_token_ends_at_its_deadline()
    {
        var sheet = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sheetCancellationTokenSource = new CancellationTokenSource();
        var wait = PaymentSheetWait.WaitAsync(sheet.Task, sheetCancellationTokenSource.Token);

        await sheetCancellationTokenSource.CancelAsync();
        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(wait));
        Assert.AreEqual(sheetCancellationTokenSource.Token, exception.CancellationToken);

        // its late failure is observed and logged, not left to the finalizer
        sheet.SetException(new InvalidOperationException("Test: StoreKit failed after the deadline."));
    }
}
