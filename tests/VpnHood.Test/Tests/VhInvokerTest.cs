using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

[TestClass]
public class VhInvokerTest : TestBase
{
    [TestMethod]
    public void A_failure_is_logged_at_the_level_given()
    {
        var message = TestLogCapture.Instance.CreateMessage();

        VhInvoker.TryInvoke("fail on purpose", LogLevel.Warning, () => throw new IOException(message));

        CollectionAssert.AreEqual(new[] { LogLevel.Warning }, TestLogCapture.Instance.GetLevels(message).ToArray());
    }

    [TestMethod]
    public async Task A_cancellation_is_logged_at_Debug_whatever_the_level_given()
    {
        var message = TestLogCapture.Instance.CreateMessage();

        await VhInvoker.TryInvokeAsync("be cancelled on purpose", LogLevel.Error,
            () => Task.FromException(new OperationCanceledException(message)));

        CollectionAssert.AreEqual(new[] { LogLevel.Debug }, TestLogCapture.Instance.GetLevels(message).ToArray());
    }

    [TestMethod]
    public async Task A_wait_ends_at_its_token_and_a_failure_of_the_call_after_it_is_logged()
    {
        // a call that ignores the token, as a platform's may; its continuations run inline, so the log is synchronous
        var callName = TestLogCapture.Instance.CreateMessage();
        var call = new TaskCompletionSource<int>();
        using var cancellationTokenSource = new CancellationTokenSource();

        var wait = VhInvoker.WaitAsync(call.Task, callName, cancellationTokenSource.Token);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => wait);

        call.SetException(new IOException("The call failed after its caller stopped waiting."));
        Assert.IsTrue(TestLogCapture.Instance.GetWarnings().Any(x => x.Contains(callName, StringComparison.Ordinal)),
            "The late failure was not logged.");
    }

    [TestMethod]
    public async Task A_wait_gives_the_calls_result_and_its_own_failure()
    {
        Assert.AreEqual(7, await VhInvoker.WaitAsync(Task.FromResult(7), "answer", CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() =>
            VhInvoker.WaitAsync(Task.FromException(new IOException("failed")), "fail", CancellationToken.None));
    }
}
