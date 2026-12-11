using VpnHood.AppLogic.Api.WebHost.Listeners;

namespace VpnHood.AppLogic.Test.Tests;

// The web host's watchdog alone, on a target the test holds: one tick at a time
[TestClass]
public class WebHostWatchdogTest
{
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    // The timer's tick is let go while one is under way, a tick asked for waits for its turn and runs once, and a tick
    // that failed leaves the gate to the next
    [TestMethod]
    public async Task A_tick_under_way_lets_the_timers_next_go_and_holds_an_asked_one()
    {
        var target = new TestWatchdogTarget();
        using var watchdog = new WebHostWatchdog(target, Timeout.InfiniteTimeSpan);
        var heldCheck = target.HoldNextCheck();
        var first = watchdog.TryTick(TestCt);
        Assert.AreEqual(1, target.CheckCount);

        await watchdog.TryTick(TestCt);
        var asked = watchdog.Tick(TestCt);
        Assert.AreEqual(1, target.CheckCount, "A tick ran beside the one under way.");
        Assert.IsFalse(asked.IsCompleted);

        heldCheck.SetException(new InvalidOperationException("Test: the check failed."));
        await first.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await asked.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(2, target.CheckCount, "The timer's tick was not let go, or the asked one did not run once.");

        await watchdog.Tick(TestCt).WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(3, target.CheckCount, "A tick that failed left the gate taken.");
    }

    // a watchdog's target whose checks the test counts, and holds
    private sealed class TestWatchdogTarget : IWebHostWatchdogTarget
    {
        private int _checkCount;
        private TaskCompletionSource? _heldCheck;

        public int CheckCount => Volatile.Read(ref _checkCount);

        // the next check waits for the source, and fails where it fails
        public TaskCompletionSource HoldNextCheck()
        {
            var heldCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _heldCheck, heldCheck);
            return heldCheck;
        }

        public Task CheckListeners(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _checkCount);
            return Interlocked.Exchange(ref _heldCheck, null)?.Task ?? Task.CompletedTask;
        }
    }
}
